# Helpers for the local build and maintenance commands. Never traverse links.
$artifactRoot=[IO.Path]::GetFullPath((Join-Path (Split-Path $PSScriptRoot) 'artifacts'))
function Get-ArtifactPath([string]$Relative) {
    if(!$Relative -or [IO.Path]::IsPathRooted($Relative) -or $Relative -match '(^|[\\/])\.{1,2}([\\/]|$)|:'){throw "Invalid artifact path $Relative"}
    $absolute=[IO.Path]::GetFullPath((Join-Path $artifactRoot $Relative))
    if(!$absolute.StartsWith($artifactRoot+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Outside artifacts'}
    $current=$artifactRoot
    foreach($part in @('')+($Relative -split '[\\/]')) {
        if($part){$current=Join-Path $current $part}
        if((Test-Path -LiteralPath $current) -and ((Get-Item -Force -LiteralPath $current).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw "Linked artifact $current"}
    }
    $absolute
}
function Measure-ArtifactTree([string]$Relative) {
    $folder=[IO.DirectoryInfo]::new((Get-ArtifactPath $Relative))
    if(!$folder.Exists){throw "Missing $Relative"}
    $options=[IO.EnumerationOptions]::new()
    $options.IgnoreInaccessible=$false
    $options.AttributesToSkip=0
    $options.RecurseSubdirectories=$true
    $bytes=0L
    foreach($entry in $folder.EnumerateFileSystemInfos('*',$options)){
        if($entry.Attributes -band [IO.FileAttributes]::ReparsePoint){throw "Linked entry in $Relative"}
        if($entry.Name -match '^(owner\.key|publisher\.pk8|running\.lock|paired\.device|library\.json|\.git)$|\.package$'){throw "Persistent data in $Relative"}
        if($entry -is [IO.FileInfo]){$bytes+=$entry.Length}
    }
    $bytes
}
function Assert-ModLabIdle {
    $running=Get-Process -Name ModHost,ModLab,ModLabManager,RenderGuard,CompileGuard,ModLabSandbox -ErrorAction SilentlyContinue
    if($running){throw 'ModLab is in use. Finish jobs and close the game and server first. No process was stopped.'}
    $lock=Get-ArtifactPath 'Direct/Host/state/running.lock'
    if(Test-Path -LiteralPath $lock){
        try{[IO.File]::Open($lock,'Open','Read','None').Dispose()}catch{throw 'The shared History is busy. Retry after the host finishes.'}
    }
}
