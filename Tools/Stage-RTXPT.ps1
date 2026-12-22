# Only pinned SDK sources and notices. No upstream executables or scripts.
param([Parameter(Mandatory)][string]$Output,[switch]$Compiler)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$cache=(New-Item -ItemType Directory -Force "$root/artifacts/RTXPT-SDK").FullName
$sdk=(New-Item -ItemType Directory -Force "$Output/Sdk").FullName
function Copy-NvidiaSources([string]$repo,[string]$rev,[string]$sha,[string]$pattern,[string]$prefix,[string]$license) {
    $file="$cache/$repo-$rev.zip"
    if(!(Test-Path -LiteralPath $file)){
        Invoke-WebRequest "https://codeload.github.com/NVIDIA-RTX/$repo/zip/$rev" -OutFile $file -MaximumRetryCount 2
    }
    if((Get-FileHash -LiteralPath $file).Hash -cne $sha){throw "Unverified $repo source archive"}
    $archive=[IO.Compression.ZipFile]::OpenRead($file)
    try{
        foreach($item in $archive.Entries){
            $relative=$item.FullName.Substring($repo.Length+$rev.Length+2)
            if($relative -ceq $license){$target="$Output/NVIDIA-$repo-LICENSE.txt"}
            elseif($relative -cmatch $pattern -and !$relative.Contains('..')){$target="$sdk/$prefix"+$Matches[1]}
            else{continue}
            [IO.Directory]::CreateDirectory((Split-Path $target))|Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($item,$target,$true)
        }
    }finally{$archive.Dispose()}
}
Copy-NvidiaSources RTXPT 303b408ab81790a5051abd7573830b7a4112eb8e 5A1E7808D4D5A551D361A20E4FC8C8AF7E2E63FC06854C8CBE11351F62E7A028 '^Rtxpt/Shaders/(Libraries/NEE-AT/NEEAT(?:Config.h|Shared.hlsli)|PathTracer/PathTracer.hlsli)$' '' LICENSE.txt
Copy-NvidiaSources SHARC 4e21b585c33c83d723ca9a1e11bbb1090d145793 2FCE446623DF71F6CB6217DA300422A0B4CFB7D7DCA92D8111708DC030D60B4C '^include/([\w]+\.h)$' 'SHARC/' License.md
Copy-NvidiaSources RTXDI-Library a14e079c727ed8c4fd3173bd2aea8244c9d9f6d6 F80490B3B3C50C4819194DB531C4B32B254E1B386B86897391C77ADDABA7C139 '^Include/(Rtxdi/[\w/]+\.(?:h|hlsli))$' '' LICENSE.txt
if($Compiler) {
    $vc=& "$([Environment]::GetFolderPath('ProgramFilesX86'))/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find 'VC\Auxiliary\Build\vcvars64.bat' | Select-Object -First 1
    if(!$vc){throw 'Missing native toolchain'}
    Push-Location $Output
    try{
        & $env:ComSpec /d /c "call ""$vc"" >nul && cl /nologo /std:c++17 /EHsc /MT /O2 /LD /guard:cf /Fe:SceneDXC.dll ""$root\Compiler\SceneDXC.cpp"" /link /guard:cf"
        if($LASTEXITCODE){throw 'Scene compiler failed'}
        $bin=Get-ChildItem "${env:ProgramFiles(x86)}/Windows Kits/10/bin/*/x64/dxcompiler.dll"|Sort-Object FullName -Descending|Select-Object -First 1 -ExpandProperty DirectoryName
        Copy-Item "$bin/dxcompiler.dll","$bin/dxil.dll" -Destination . -Force
    }finally{Pop-Location}
}
