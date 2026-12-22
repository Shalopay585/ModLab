param([string]$Release,[switch]$Direct,[switch]$Aurora,[switch]$Delta,[switch]$Prism,[switch]$Surge,[switch]$Tide,[switch]$Nova,[switch]$Studio,[switch]$Sky,[switch]$Art,[switch]$Scenes,[switch]$SideBySide)
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot)
try {
    . "$PSScriptRoot/LiveProfile.ps1"
    $out=(Resolve-Path "artifacts/$mode").Path
    $suffix=if($SideBySide){'-Parallel'}else{''}
    $client=(Resolve-Path "$out/Client$suffix").Path
    $data="$client/ModLab/ModLab_Data"
    $bytes=[IO.File]::ReadAllBytes("$data/Managed/Assembly-CSharp.dll")
    # The unsigned game assembly includes an absolute CodeView PDB path even for release builds.
    # Retain the filename and all debug identifiers. Work on a separate distribution copy only.
    $scratch=New-Item -ItemType Directory -Path "$out/package-$([guid]::NewGuid())"
    $assembly=Join-Path $scratch 'Assembly-CSharp.dll'
    $reader=[Reflection.PortableExecutable.PEReader]::new([IO.MemoryStream]::new($bytes))
    try {
        if($reader.PEHeaders.CorHeader.Flags -ne 'ILOnly' -or $reader.PEHeaders.PEHeader.CheckSum -or
           $reader.PEHeaders.PEHeader.CertificateTableDirectory.Size) {throw 'Review signed assembly'}
        foreach($record in $reader.ReadDebugDirectory()) {
            if($record.Type -ne 'CodeView') {continue}
            $path=$reader.ReadCodeViewDebugDirectoryData($record).Path
            if([IO.Path]::GetFileName($path) -ne 'Assembly-CSharp.pdb') {throw 'Unexpected debug path'}
            $offset=$record.DataPointer+24
            $size=$record.DataSize-24
            if([Text.Encoding]::UTF8.GetString($bytes,$offset,$size).TrimEnd([char]0) -cne $path) {throw 'Unexpected CodeView layout'}
            [Array]::Clear($bytes,$offset,$size)
            [Text.Encoding]::UTF8.GetBytes('Assembly-CSharp.pdb').CopyTo($bytes,$offset)
        }
    } finally {$reader.Dispose()}
    [IO.File]::WriteAllBytes($assembly,$bytes)
    if([Reflection.AssemblyName]::GetAssemblyName($assembly).Name -ne 'Assembly-CSharp') {throw 'Invalid game assembly'}
    $components=@('ModLab','ModLabManager.exe','ModLabManager.dll','ModLabManager.runtimeconfig.json','ModLabManager.deps.json','ModLabGuard.dll','ModLabSandbox.exe','runtime')
    if($Aurora){$components+=@('NVIDIA-RTXPT-LICENSE.txt','NVIDIA-Donut-LICENSE.txt')}
    if($Release -and [version]$Release -ge [version]'0.2.0'){$components+=@('NVIDIA-SHARC-LICENSE.txt','NVIDIA-RTXDI-Library-LICENSE.txt')}
    if($Prism){$components+=@('ModLabReconstruction.exe','nvngx_dlss.dll','nvngx_dlssd.dll','NVIDIA-DLSS-LICENSE.txt')}
    $files=foreach($item in $components) {
        $entry=Get-Item -LiteralPath "$client/$item"
        if($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) {throw 'Linked entry'}
        if($entry.PSIsContainer) {
            Get-ChildItem -LiteralPath $entry.FullName -Recurse -Force | ForEach-Object {
                if($_.Attributes -band [IO.FileAttributes]::ReparsePoint) {throw 'Linked file'}
                if(!$_.PSIsContainer) {$_}
            }
        } else {$entry}
    }
    $zip="$out/ModLab-$mode$suffix-Win64.zip"
    $tmp=$zip+'.'+[guid]::NewGuid()+'.partial'
    $archive=[IO.Compression.ZipFile]::Open($tmp,'Create')
    try {
        foreach($file in $files) {
            $name=[IO.Path]::GetRelativePath($client,$file.FullName).Replace('\','/')
            if($name -match 'DoNotShip|ModHost|Codex|CodeAnalysis|Mono\.Cecil|local-host|invite\.txt|paired\.json|\.pfx$|\.(cs|md|key|pdb|mdb|log|device|ps1|cmd)$|(^|/)(state|private|author)/') {throw "Unexpected file $name"}
            $source=if($name -eq 'ModLab/ModLab_Data/Managed/Assembly-CSharp.dll') {$assembly} else {$file.FullName}
            $buf=[IO.File]::ReadAllBytes($source)
            $pattern='(?i)'+[regex]::Escape($PWD.Path.Replace('\','/'))+'|'+[regex]::Escape($env:USERPROFILE.Replace('\','/'))+'|local-host\.txt|ModHost\.exe|ML4\|[0-9.]+\||DEVICE\|[0-9.]+\||BEGIN PRIVATE KEY'
            if([Text.Encoding]::ASCII.GetString($buf).Replace('\','/') -match $pattern -or
                [Text.Encoding]::Unicode.GetString($buf).Replace('\','/') -match $pattern -or
                ($buf.Length -gt 1 -and [Text.Encoding]::Unicode.GetString($buf,1,$buf.Length-1).Replace('\','/') -match $pattern)) {throw "Private marker in $name"}
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$source,"ModLab/$name",'Optimal') | Out-Null
        }
    } finally {$archive.Dispose()}
    $read=[IO.Compression.ZipFile]::OpenRead($tmp)
    try {
        if($read.Entries.Count -ne $files.Count) {throw 'Missing files'}
        foreach($entry in $read.Entries) {
            $stream=$entry.Open()
            try {$hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))}
            finally {$stream.Dispose()}
            $src=Join-Path $client $entry.FullName.Substring(7)
            if($entry.FullName -eq "ModLab/ModLab/ModLab_Data/Managed/Assembly-CSharp.dll") {$src=$assembly}
            if($hash -ne (Get-FileHash -LiteralPath $src).Hash) {throw "Different bytes for $src"}
        }
    } finally {$read.Dispose()}
    if($SideBySide) {
        foreach($dll in "$out/Local$suffix/ModLab/ModLab_Data/Managed/Assembly-CSharp.dll","$data/Managed/Assembly-CSharp.dll","$out/Host/compiler/refs/Assembly-CSharp.dll") {
            if((Get-FileHash $dll).Hash -ne (Get-FileHash $assembly).Hash){throw 'Mismatched player or compiler reference'}
        }
    } elseif($Direct) {
        # Apply the same sanitized debug path to each locally staged copy as to the ZIP.
        $staged=@("$out/Local/ModLab/ModLab_Data/Managed/Assembly-CSharp.dll","$data/Managed/Assembly-CSharp.dll","$out/Host/compiler/refs/Assembly-CSharp.dll")
        if($Studio){$staged+="$out/Host/preview/ModLab_Data/Managed/Assembly-CSharp.dll"}
        foreach($dll in $staged) {
            if((Get-FileHash $dll).Hash -ne (Get-FileHash "$data/Managed/Assembly-CSharp.dll").Hash) {throw "Staged assembly differs: $dll"}
        }
        foreach($dll in $staged) {
            Copy-Item -LiteralPath $assembly -Destination $dll -Force
        }
    }
    [IO.File]::Move($tmp,$zip,$true)
    "Verified $($files.Count) files in $zip"
    Get-Item $zip | Select-Object FullName,Length
    "SHA256 $((Get-FileHash $zip).Hash)"
} finally {Pop-Location}
