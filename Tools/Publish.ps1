#requires -Version 7.2
[CmdletBinding()]
param([string]$Version,[string]$Notes='Maintenance update',[switch]$RebuildPlayer,[switch]$StageOnly,[switch]$FinishPlayer)
$ErrorActionPreference='Stop'
. "$PSScriptRoot/ReleaseState.ps1"
function Get-PlayerInputs {
    # The runtime compatibility hash intentionally excludes editor tooling.
    # Keep an independent key for safe incremental player reuse.
    $files=@('Server/Discovery.cs','Tools/Build-Traversal.ps1')
    $files+=Get-ChildItem ModLab/Assets -File -Recurse -Force | Where-Object {
        $_.Extension -eq '.meta' -or $_.FullName -match '\\Editor\\'
    } | ForEach-Object {[IO.Path]::GetRelativePath($PWD.Path,$_.FullName)}
    $lines=foreach($file in $files | Sort-Object){$file+' '+(Get-FileHash -LiteralPath $file).Hash}
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes(($lines -join '|'))))
}
function Test-ReleaseHost {
    if([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners().Port -contains 48741){throw 'Isolated check port already in use.'}
    $check="$out/Checks/DirectChecks.exe"
    dotnet publish Tools/DirectChecks -c Release -o "$out/Checks" --nologo -p:NuGetAudit=false -p:CheckLocal=True "-p:Direct=$out" "-p:Publisher=$out/publisher.der" "-p:ModLabRelease=$Version" -p:DebugType=None
    if($LASTEXITCODE){throw 'Compatibility harness failed to build.'}
    & "$out/Host/ModHost.exe" --check-iteration
    if($LASTEXITCODE){throw 'Worker checks failed.'}
    if(Test-Path -LiteralPath "$out/Host/author/blender.txt"){
        & "$PSScriptRoot/ModelChecks/Guard.ps1" -Folder "artifacts/App-$Version"
    }
    $proc=Start-Process -FilePath "$out/Host/ModHost.exe" -ArgumentList '--check-local' -WorkingDirectory "$out/Host" -WindowStyle Hidden -PassThru -RedirectStandardOutput "$out/logs/release-check.log" -RedirectStandardError "$out/logs/release-error.log"
    try{
        for($i=0;$i -lt 100;$i++){
            if($proc.HasExited){throw 'Isolated host failed to start.'}
            if([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners().Port -contains 48741){break}
            Start-Sleep -Milliseconds 150
        }
        & $check --check-release
        if($LASTEXITCODE){throw 'Release pairing check failed.'}
    }finally{
        # This dedicated test host accepts no real jobs.
        if(!$proc.HasExited){$proc.Kill();$proc.WaitForExit()}
    }
    $reviews="$PSScriptRoot/LocalReviews.psd1"
    if(!(Test-Path -LiteralPath $reviews)){return}
    $samples=Import-PowerShellDataFile -LiteralPath $reviews
    foreach($name in $samples.Keys){
        $path=Get-ArtifactPath "Aurora/$name.package"
        if(!(Test-Path -LiteralPath $path)){continue}
        & $check --check-import $path $samples[$name]
        if($LASTEXITCODE){throw "Review compatibility for $name before publishing."}
    }
}
function Remove-PublishScratch([string]$Path) {
    $relative=[IO.Path]::GetRelativePath($artifactRoot,$Path).Replace('\','/')
    if($relative -notin "App-$Version/Client","App-$Version/player-copy","App-$Version/GPU" -and $relative -notmatch '^A-[a-f0-9]{8}/(Game/Library|Player)$'){throw "Unexpected scratch directory $relative"}
    $null=Measure-ArtifactTree $relative
    [IO.Directory]::Delete((Get-ArtifactPath $relative),$true)
}
Push-Location (Split-Path $PSScriptRoot)
try{
    New-Item -ItemType Directory -Force $artifactRoot|Out-Null
    $buildLock=[IO.File]::Open((Get-ArtifactPath 'publish.lock'),'OpenOrCreate','ReadWrite','None')
    $state=Read-ReleaseState
    if($state.pending){throw 'A verified update is waiting to be selected. Run ModLab.cmd first.'}
    if(!$Version){
        $last=[version]$state.latest
        $Version=if($state.latest -eq '0.0.0'){'0.1.0'}else{"$($last.Major).$($last.Minor).$($last.Build+1)"}
    }
    if($Version -cnotmatch $releasePattern -or [version]$Version -le [version]$state.latest){throw 'Use a new, higher major.minor.patch version.'}
    $out=Get-AppFolder $Version
    $archive=Get-ClientZip $Version
    if($FinishPlayer) {
        if($RebuildPlayer -or (Test-Path $archive) -or (Test-Path "$out/release.json") -or
            (Test-Path "$out/Local") -or (Test-Path "$out/Client")){throw 'Expected an unpublished Unity-only build.'}
        $staged=[IO.Path]::GetFullPath([IO.File]::ReadAllText("$out/player.txt").Trim())
        $relative=[IO.Path]::GetRelativePath($artifactRoot,$staged).Replace('\','/')
        if($relative -cnotmatch '^A-[a-f0-9]{8}/Player$' -or $staged -cne (Get-ArtifactPath $relative)){throw 'Unexpected player path.'}
        $null=Measure-ArtifactTree $relative
        $isolated=Split-Path $staged
        if(!(Test-Path "$staged/ModLab.exe") -or !(Select-String -LiteralPath "$isolated/build.log" -SimpleMatch MODLAB_LIVE_READY -Quiet)){
            throw 'Unity player packaging is incomplete.'
        }
        $stagedGame=[IO.File]::ReadAllText("$isolated/Game/Assets/ModLab/Resources/BuildVersion.txt").Trim()
        $stagedRoutes=(Get-FileHash "$out/GeneratedRoutes.cs").Hash
    }elseif((Test-Path -LiteralPath $out) -or (Test-Path -LiteralPath $archive)){throw "v$Version already has files. Choose a new version to avoid overwriting them."}
    $base=Get-AppFolder $state.current
    $first=$state.latest -eq '0.0.0' -and !(Test-Path "$base/publisher.der") -and !(Test-Path (Get-ArtifactPath 'app.json'))
    if(!$first){Confirm-App $state.current -Full}
    "Building ModLab v$Version alongside $($state.current)"
    & ./Tools/Prepare-Live.ps1 -Release $Version
    $game=[IO.File]::ReadAllText("$out/version.txt").Trim()
    $inputs=Get-PlayerInputs
    $reuse=!$first -and !$RebuildPlayer -and $game -ceq [IO.File]::ReadAllText("$base/version.txt").Trim() -and
           (Get-FileHash "$base/GeneratedRoutes.cs").Hash -eq (Get-FileHash "$out/GeneratedRoutes.cs").Hash
    if($first){$reuse=$false}elseif($state.current -ceq 'Aurora'){
        # Bootstrap only from the known Aurora player and its original editor inputs.
        git diff --quiet ffeddac -- ModLab/Assets Server/Discovery.cs Tools/Build-Traversal.ps1
        $reuse=$reuse -and !$LASTEXITCODE -and !(git ls-files --others --exclude-standard -- ModLab/Assets)
    }else{
        $reuse=$reuse -and $inputs -eq (Get-Content "$base/release.json" -Raw|ConvertFrom-Json).inputs
    }
    if($FinishPlayer){
        if($stagedGame -cne $game -or (Get-FileHash "$out/GeneratedRoutes.cs").Hash -ne $stagedRoutes){throw 'Staged player inputs changed.'}
        $reuse=$false
    }elseif($reuse){
        "Reusing unchanged Unity player $($game.Substring(0,8))"
        $source="$out/player-copy"
        $null=Measure-ArtifactTree "$(Split-Path -Leaf $base)/Host/preview"
        Copy-Item -LiteralPath "$base/Host/preview" -Destination $source -Recurse
        Copy-Item -LiteralPath "$base/Level.txt" -Destination $out
        Copy-Item -LiteralPath "$base/Level.txt" -Destination "$out/Host/author"
        [IO.File]::WriteAllText("$out/player.txt",$source)
    }
    & ./Tools/Build-Live.ps1 -Release $Version -Both -Prepared -StageOnly:($reuse -or $FinishPlayer)
    if(!$first -and (Get-FileHash "$out/publisher.der").Hash -ne (Get-FileHash "$base/publisher.der").Hash){throw 'Mod signing identity changed.'}
    & ./Tools/Package-Live.ps1 -Release $Version
    $zip=Get-ArtifactPath "App-$Version/ModLab-App-$Version-Win64.zip"
    if([Reflection.AssemblyName]::GetAssemblyName("$out/Client/ModLabManager.dll").Version.ToString(3) -ne $Version){throw 'Wrong client version.'}
    Test-ReleaseHost
    & "$PSScriptRoot/Package-Server.ps1" -Version $Version
    $meta=[ordered]@{version=$Version;game=$game;inputs=$inputs;notes=$Notes;utc=[DateTime]::UtcNow.ToString('o')
        client=(Get-FileHash -LiteralPath $zip).Hash;runtime=(Get-ReleaseFingerprint $out)}
    [IO.File]::WriteAllText("$out/release.json",($meta|ConvertTo-Json))
    [void][IO.Directory]::CreateDirectory((Get-ArtifactPath 'Delivery'))
    [IO.File]::Move($zip,$archive)
    Confirm-App $Version -Full
    Remove-PublishScratch "$out/Client"
    Remove-PublishScratch "$out/GPU"
    $source=[IO.File]::ReadAllText("$out/player.txt")
    Remove-PublishScratch $source
    if(!$reuse){Remove-PublishScratch (Join-Path (Split-Path $source) 'Game/Library')}
    [IO.File]::WriteAllText("$out/player.txt","$out/Host/preview")
    $lock=Enter-ReleaseLock
    try{
        $current=Read-ReleaseState
        if($state.current -ne $current.current -or $current.pending){throw 'Selection changed during build. The running app is unchanged.'}
        if($first){$current.current=$Version}else{$current.pending=$Version}
        $current.latest=$Version
        Write-ReleaseState $current
    }finally{$lock.Dispose()}
    "Verified v$Version. Client archive $archive"
    if(!$StageOnly -and !$first){
        try{Assert-ModLabIdle}catch{"Update ready. Close the game and server after jobs finish. ModLab.cmd will switch on next launch.";return}
        Switch-ModLab
    }
}finally{
    if($buildLock){$buildLock.Dispose()}
    Pop-Location
}
