#requires -Version 7.2
# Restrict cleanup to known build outputs. Never remove a whole host, project or job.
param([switch]$Apply)
$ErrorActionPreference='Stop'
. "$PSScriptRoot/ReleaseState.ps1"
$lock=Enter-ReleaseLock
try {
    $state=Read-ReleaseState
    $protected=@($state.current,$state.previous,$state.pending,'Aurora')
    $targets=@()
    foreach($dir in Get-ChildItem -LiteralPath $artifactRoot -Directory) {
        $name=$dir.Name
        if($name -match '^App-(\d+\.\d+\.\d+)$'){
            if($Matches[1] -in $protected -or [version]$Matches[1] -ge [version]$state.current){continue}
        }elseif($name -notmatch '^(Live|Direct|Scenes|Art|Sky|Studio|Nova|Tide|Surge|Prism|Delta|M[234](\.1)?|S[12]|ModelSmoke[A-Za-z0-9-]*|Direct-check-[a-f0-9-]{36})$'){
            if($name -match '^(Live|Direct|Scenes|Nova|Tide|Surge|Prism|Delta|Aurora)-build-[a-f0-9-]{36}$|^A-[a-f0-9]{8}$'){
                if([IO.Directory]::Exists((Get-ArtifactPath "$name/Game/Library"))){continue}
                if(Test-Path -LiteralPath (Get-ArtifactPath "$name/build.log")){
                    if(Select-String -LiteralPath (Get-ArtifactPath "$name/build.log") -SimpleMatch MODLAB_LIVE_READY -Quiet){
                        $targets+="$name/Player"
                    }
                }
            }
            continue
        }
        foreach($part in 'Host/preview','Host/compiler','Local/ModLab','Local/runtime','Client/ModLab','Client/runtime',
          'Client-Parallel/ModLab','Client-Parallel/runtime','Local-Parallel/ModLab','Local-Parallel/runtime','GPU'){
            $targets+="$name/$part"
        }
        if($name -like 'ModelSmoke*' -and !(Get-Process -Name Unity -ErrorAction SilentlyContinue)){$targets+="$name/EditMode/Library"}
        if($name -notlike 'App-*'){$targets+="$name/ModLab-$name-Win64.zip","$name/ModLab-$name-Parallel-Win64.zip"}
        elseif($name -match '^App-(.+)$'){$targets+="Delivery/ModLab-$($Matches[1])-Win64.zip","Delivery/ModLab-Server-$($Matches[1])-Win64.zip"}
    }
    $total=0L
    foreach($relative in $targets) {
        $path=Get-ArtifactPath $relative
        if(!(Test-Path -LiteralPath $path)){continue}
        try {
            if([IO.Directory]::Exists($path)){
                $size=Measure-ArtifactTree $relative
                if([IO.Directory]::EnumerateFiles($path,'*','AllDirectories').Where({
                    [IO.Path]::GetFileName($_) -match '^(checkpoint|request|recipe|paired|manifest)\.json$|\.blend$|\.pk8$|\.pfx$|\.device$|^gameplay\.logic$'
                },'First').Count){throw 'Persistent file'}
            }elseif($relative.EndsWith('.zip')){$size=(Get-Item -LiteralPath $path).Length}
            else {continue}
        } catch {Write-Warning "Kept $relative. $($_.Exception.Message)";continue}
        if($Apply){
            $scope=(Get-ArtifactPath ($relative.Split('/')[0]))+'\'
            $busy=Get-Process ModHost,ModLab,ModLabManager,RenderGuard,CompileGuard,ModLabSandbox,ScriptCompiler -ErrorAction SilentlyContinue |
                Where-Object {!$_.Path -or $_.Path.StartsWith($scope,[StringComparison]::OrdinalIgnoreCase)}
            if($busy){Write-Warning "Kept active $relative";continue}
            if((Get-ArtifactPath $relative) -cne $path){throw 'Path changed'}
            if([IO.Directory]::Exists($path)){[IO.Directory]::Delete($path,$true)}
            else{[IO.File]::Delete($path)}
        }
        $total+=$size
        '{0,8:N1} MiB {1}' -f ($size/1MB),$relative
    }
    'Apply={0}   {1:N2} GiB' -f $Apply.IsPresent,($total/1GB)
}finally{$lock.Dispose()}
