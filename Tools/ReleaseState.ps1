#requires -Version 5.1
. "$PSScriptRoot/ArtifactFiles.ps1"
$releasePattern='^(0|[1-9][0-9]{0,3})(\.(0|[1-9][0-9]{0,3})){2}$'
function Get-AppFolder([string]$Number) {
    if($Number -ceq 'Aurora'){return Get-ArtifactPath Aurora}
    if($Number -cnotmatch $releasePattern){throw 'Expected a numeric major.minor.patch version.'}
    Get-ArtifactPath "App-$Number"
}
function Get-ClientZip([string]$Number) {
    if($Number -ceq 'Aurora'){return Get-ArtifactPath 'Aurora/ModLab-Aurora-Win64.zip'}
    $null=Get-AppFolder $Number
    Get-ArtifactPath "Delivery/ModLab-$Number-Win64.zip"
}
function Enter-ReleaseLock {
    [IO.File]::Open((Get-ArtifactPath 'app.lock'),'OpenOrCreate','ReadWrite','None')
}
function Read-ReleaseState {
    $file=Get-ArtifactPath 'app.json'
    if(!(Test-Path -LiteralPath $file)){
        return [pscustomobject]@{current='Aurora';previous='';pending='';latest='0.0.0'}
    }
    $state=Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
    $null=Get-AppFolder $state.current
    if($state.latest -cnotmatch $releasePattern){throw 'Invalid version index.'}
    foreach($other in $state.previous,$state.pending){
        if($other){$null=Get-AppFolder $other}
    }
    $state
}
function Write-ReleaseState($State) {
    $path=Get-ArtifactPath 'app.json'
    $tmp=Get-ArtifactPath ("app-"+[guid]::NewGuid().ToString('N')+".tmp")
    [IO.File]::WriteAllText($tmp,($State|ConvertTo-Json -Depth 4))
    if([IO.File]::Exists($path)){
        [IO.File]::Replace($tmp,$path,(Get-ArtifactPath 'app.previous.json'))
    }else{[IO.File]::Move($tmp,$path)}
}
function Get-StreamDigest($Stream) {
    $hasher=[Security.Cryptography.SHA256]::Create()
    try{[BitConverter]::ToString($hasher.ComputeHash($Stream)).Replace('-','')}
    finally{$hasher.Dispose()}
}
function Get-ReleaseFingerprint([string]$Directory) {
    # Only immutable runtime files. Never include History, private keys or live scratch.
    $parts=foreach($file in 'version.txt','publisher.der','Level.txt','GeneratedRoutes.cs'){
        $path=Join-Path $Directory $file
        if((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked build input'}
        $file+' '+(Get-FileHash -LiteralPath $path).Hash
    }
    foreach($tree in 'Local','Host'){
        $stack=[Collections.Generic.Stack[string]]::new()
        $stack.Push((Join-Path $Directory $tree))
        while($stack.Count){
            $dir=$stack.Pop()
            if([IO.File]::GetAttributes($dir) -band [IO.FileAttributes]::ReparsePoint){throw "Link in $dir"}
            foreach($item in [IO.DirectoryInfo]::new($dir).EnumerateFileSystemInfos()){
                $relative=$item.FullName.Substring($Directory.Length+1)
                if($relative -match '^(Host\\(state|private|logs)|Local\\ModLab\.S1\.[a-f0-9-]+(\.log)?)$'){continue}
                if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){throw "Link in $relative"}
                # CompileGuard, RenderGuard and ModelGuard delete these temporary copies while the host runs.
                # Opening one for hashing can prevent cleanup and invalidate an otherwise good job.
                if($item -is [IO.DirectoryInfo] -and $relative -match '^Host\\ModLab\.S1\.[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$'){continue}
                if($item -is [IO.DirectoryInfo]){$stack.Push($item.FullName);continue}
                $stream=$item.OpenRead()
                try{$parts+=$relative+' '+(Get-StreamDigest $stream)}
                finally{$stream.Dispose()}
            }
        }
    }
    [array]::Sort($parts,[StringComparer]::Ordinal)
    Get-StreamDigest ([Text.Encoding]::UTF8.GetBytes(($parts -join "|")))
}
function Confirm-App([string]$Number,[switch]$Full) {
    $app=Get-AppFolder $Number
    $name=Split-Path -Leaf $app
    foreach($file in 'Local/ModLabManager.exe','Local/ModLabManager.dll','Local/ModLab/ModLab.exe','Host/ModHost.exe','Host/ModHost.dll','Host/preview/ModLab.exe','Host/compiler/ScriptCompiler.exe','private/owner.key','private/publisher.pk8','publisher.der','version.txt','Host/author/version.txt'){
        if(!(Test-Path -LiteralPath (Get-ArtifactPath "$name/$file") -PathType Leaf)){throw "Incomplete $name. Missing $file."}
    }
    $game=[IO.File]::ReadAllText("$app/version.txt").Trim()
    if($game -notmatch '^[A-F0-9]{64}$' -or $game -cne [IO.File]::ReadAllText("$app/Host/author/version.txt").Trim()){throw "Game and author differ for $name"}
    if($Number -ceq 'Aurora'){
        if($game -cne 'C667483A9022A9784948EF567E1EEDC872F5E8627376653934D64A7CD5A415B4'){throw 'Unexpected rollback build.'}
        if($Full -and (Get-ReleaseFingerprint $app) -cne '8ABA9D0AFC379762C5EB5E02E7A87AF0F4B098485205305862FACD879BD7AF9E'){throw 'The original Aurora runtime changed.'}
        $zipHash='9E31D5AD4FEA958AAA60B440E11FB740BFD592BDC4B2A676B8FCF38AC5A520C8'
    }else{
        $meta=Get-Content -LiteralPath (Get-ArtifactPath "$name/release.json") -Raw|ConvertFrom-Json
        if($meta.version -cne $Number -or $meta.game -cne $game){throw "Release metadata mismatch for $name"}
        foreach($dll in 'Local/ModLabManager.dll','Host/ModHost.dll'){
            if([Reflection.AssemblyName]::GetAssemblyName("$app/$dll").Version.ToString(3) -ne $Number){throw "Mixed app versions in $name"}
        }
        if($Full -and (Get-ReleaseFingerprint $app) -cne $meta.runtime){throw "Files changed in $name"}
        $zipHash=$meta.client
    }
    if($Full -and (Get-FileHash -LiteralPath (Get-ClientZip $Number)).Hash -cne $zipHash){throw 'Client archive failed verification.'}
}
function Remove-ExpiredApp([string]$Number) {
    # Called under the selection lock after committing a successful update.
    # Do not touch legacy releases or any release containing changed binaries.
    if(!$Number -or $Number -ceq 'Aurora'){return}
    $state=Read-ReleaseState
    if($Number -in $state.current,$state.previous,$state.pending){throw 'This version is still selected.'}
    $app=Get-AppFolder $Number
    Assert-ModLabIdle
    Confirm-App $Number -Full
    if(Get-ChildItem -LiteralPath "$app/Local" -Directory -Force -Filter 'ModLab.S1.*'){throw 'Old session data present.'}
    # Only delete immutable, verified parts. Never recurse over the release or Host.
    $targets=@()
    foreach($item in Get-ChildItem -LiteralPath "$app/Local" -Force){
        if($item.Name -notlike 'ModLab.S1.*'){$targets+="App-$Number/Local/$($item.Name)"}
    }
    foreach($item in Get-ChildItem -LiteralPath "$app/Host" -Force){
        if($item.Name -notin 'state','private','logs' -and $item.Name -notlike 'ModLab.S1.*'){$targets+="App-$Number/Host/$($item.Name)"}
    }
    Assert-ModLabIdle
    foreach($relative in $targets){
        $path=Get-ArtifactPath $relative
        if([IO.Directory]::Exists($path)){[IO.Directory]::Delete($path,$true)}
        else{[IO.File]::Delete($path)}
    }
    [IO.File]::Delete((Get-ClientZip $Number))
    "Retired v$Number binaries. Preserved source, diagnostics, keys and History."
}
function Switch-ModLab([switch]$Rollback,[switch]$KeepCurrent) {
    $lock=Enter-ReleaseLock
    try {
        $state=Read-ReleaseState
        $next=if($Rollback){$state.previous}else{$state.pending}
        if(!$next){throw 'No matching release is available.'}
        if($KeepCurrent){
            Confirm-App $state.current
            $state.pending=''
            Write-ReleaseState $state
            "Kept $($state.current). Update files retained for diagnostics."
            return
        }
        if($Rollback -and $state.pending){throw 'An update is waiting. Finish that switch first.'}
        Assert-ModLabIdle
        Confirm-App $next -Full
        Assert-ModLabIdle
        $expired=$state.previous
        $state.previous=$state.current
        $state.current=$next
        $state.pending=''
        Write-ReleaseState $state
        "Selected ModLab $next"
        if(!$Rollback -and $expired){
            try{Remove-ExpiredApp $expired}
            catch{Write-Warning "Skipped cleanup for $expired. $($_.Exception.Message)"}
        }
    } finally {$lock.Dispose()}
}
