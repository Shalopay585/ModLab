#requires -Version 7.2
param([Parameter(Mandatory)][string]$Version)
$ErrorActionPreference='Stop'
. "$PSScriptRoot/ReleaseState.ps1"
$app=Get-AppFolder $Version
$null=New-Item -ItemType Directory -Force "$artifactRoot/Delivery"
$zip=Get-ArtifactPath "Delivery/ModLab-Server-$Version-Win64.zip"
if(Test-Path $zip){throw "Release already exists: $zip"}
$runtime=Split-Path (Get-Command dotnet.exe).Source
$entries=@{}
function Add-ServerFile([string]$Source,[string]$Name){
    $item=Get-Item -LiteralPath $Source
    if($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
       $Name -match '(^|/)(state|private|logs|\.git)/|(^|/)(cli|claude|blender|invite)\.txt$|\.\.|(^/)|:|\.(key|device|pdb|pfx|der|pk8|log|package|mdb|obj|lib|exp|zip)$'){
        throw "Invalid server entry $Name"
    }
    $entries.Add("ModLab-Server/$Name",$item.FullName)
}
foreach($file in 'ModHost.exe','ModHost.dll','ModHost.deps.json','ModHost.runtimeconfig.json','Mono.Cecil.dll','Microsoft.CodeAnalysis.dll','Microsoft.CodeAnalysis.CSharp.dll','CompileGuard.exe','RenderGuard.exe','ModelGuard.exe','ModLabReconstruction.exe','nvngx_dlss.dll','nvngx_dlssd.dll','NVIDIA-DLSS-LICENSE.txt','fixture/strafe.logic'){
    Add-ServerFile "$app/Host/$file" "Host/$file"
}
foreach($tree in 'author','compiler','preview'){
    $null=Measure-ArtifactTree "App-$Version/Host/$tree"
    foreach($file in Get-ChildItem "$app/Host/$tree" -Recurse -File -Force){
        $name=[IO.Path]::GetRelativePath("$app/Host",$file.FullName).Replace('\','/')
        if($name -match '^author/(cli.txt|claude.txt|blender.txt|modules.zip)$|\.(obj|exp|lib|pdb|mdb)$'){continue}
        if($tree -eq 'author' -and $name -notmatch '^author/((game/)?[\w.-]+(\.schema\.json|\.cs|\.py|\.md)|Level\.txt|version\.txt|refs/[\w.]+\.dll)$'){throw "Unexpected author file $name"}
        Add-ServerFile $file.FullName "Host/$name"
    }
}
foreach($part in 'host/fxr','shared/Microsoft.NETCore.App','shared/Microsoft.AspNetCore.App'){
    $v=Get-ChildItem "$runtime/$part" -Directory -Filter '10.0.*'|Sort-Object {[version]$_.Name} -Descending|Select-Object -First 1
    if(!$v){throw "Missing .NET runtime $part"}
    foreach($file in Get-ChildItem $v.FullName -Recurse -File){
        Add-ServerFile $file.FullName ('runtime/'+[IO.Path]::GetRelativePath($runtime,$file.FullName).Replace('\','/'))
    }
}
foreach($file in 'dotnet.exe','LICENSE.txt','ThirdPartyNotices.txt'){Add-ServerFile "$runtime/$file" "runtime/$file"}
foreach($file in 'Stage-ModelLibraries.ps1','Start-Server.ps1'){Add-ServerFile "$PSScriptRoot/$file" "Tools/$file"}
Add-ServerFile "$PSScriptRoot/Start-Server.cmd" 'Start-Server.cmd'
Add-ServerFile "$app/version.txt" 'Host/portable'
# Bind every immutable server file to the matching client's embedded publisher.
$hashes=[ordered]@{}
foreach($name in $entries.Keys|Sort-Object){
    $hashes[$name.Substring('ModLab-Server/'.Length)]=(Get-FileHash -LiteralPath $entries[$name]).Hash
}
$manifest=[Text.Encoding]::UTF8.GetBytes((@{format='ModLab private server 1';release=$Version;files=$hashes}|ConvertTo-Json -Compress))
$key=[Security.Cryptography.RSA]::Create()
try {
    $read=0
    $key.ImportPkcs8PrivateKey([IO.File]::ReadAllBytes("$app/private/publisher.pk8"),[ref]$read)
    $signature=$key.SignData($manifest,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pss)
}finally{$key.Dispose()}
[IO.File]::WriteAllBytes("$app/server.json",$manifest)
[IO.File]::WriteAllBytes("$app/server.sig",$signature)
Add-ServerFile "$app/server.json" 'server.json'
Add-ServerFile "$app/server.sig" 'server.sig'
$tmp="$zip.$([guid]::NewGuid()).partial"
$writer=[IO.Compression.ZipFile]::Open($tmp,'Create')
try {
    foreach($name in $entries.Keys|Sort-Object){
        $path=$entries[$name]
        if($name -like '*/Host/*'){
            $bytes=[IO.File]::ReadAllBytes($path)
            $pattern='(?i)'+[regex]::Escape($env:USERPROFILE.Replace('\','/'))+'|'+[regex]::Escape((Split-Path $PSScriptRoot).Replace('\','/'))+'|BEGIN (RSA )?PRIVATE KEY|ML4\|[0-9.]+\|'
            if([Text.Encoding]::ASCII.GetString($bytes).Replace('\','/') -match $pattern -or
               [Text.Encoding]::Unicode.GetString($bytes).Replace('\','/') -match $pattern){throw "Check private material in $name"}
        }
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($writer,$path,$name,'Optimal')|Out-Null
    }
}finally{$writer.Dispose()}
$reader=[IO.Compression.ZipFile]::OpenRead($tmp)
try {
    if($reader.Entries.Count -ne $entries.Count){throw 'Incomplete server archive'}
    foreach($entry in $reader.Entries){
        $stream=$entry.Open()
        try{$hash=Get-StreamDigest $stream}finally{$stream.Dispose()}
        if($hash -ne (Get-FileHash -LiteralPath $entries[$entry.FullName]).Hash){throw 'Changed server entry'}
    }
}finally{$reader.Dispose()}
[IO.File]::Move($tmp,$zip)
"Verified $($entries.Count) Windows server files in $zip"
