param([string]$Release,[switch]$Direct,[switch]$Aurora,[switch]$Delta,[switch]$Prism,[switch]$Surge,[switch]$Tide,[switch]$Nova,[switch]$Studio,[switch]$Sky,[switch]$Art,[switch]$Scenes)
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot)
try {
    . "$PSScriptRoot/LiveProfile.ps1"
    $out=(New-Item -ItemType Directory -Force "artifacts/$mode").FullName
    if(Get-Process -Name ModHost -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq "$out\Host\ModHost.exe" }) {
        throw 'Stop the target host before updating the build version.'
    }
    $sources=Get-ChildItem ModLab/Assets,ModLab/Packages,ModLab/ProjectSettings -Recurse -File |
        Where-Object { $_.Name -notlike '*.meta' -and $_.FullName -notmatch '\\Editor\\' } | Sort-Object FullName
    $lines=foreach($source in $sources) { [IO.Path]::GetRelativePath($PWD.Path,$source.FullName)+' '+(Get-FileHash $source.FullName).Hash }
    if($Direct) {$lines+='direct-v1'}
    if($Sky){$lines+='sky-baked-v1'}
    if($Studio){$lines+='studio-v1'}
    if($Tide){$lines+='tide-v1'}
    if($Prism){$lines+='prism-ngx-v1'}
    if($Delta){
        $lines+='delta-gpu1'
        foreach($file in 'Compiler/GraphCompiler.cs','Sandbox/GraphPass.h','Sandbox/GraphArgs.hlsl','Sandbox/MaterialGPU.cpp'){
            $lines+=$file+' '+(Get-FileHash $file).Hash
        }
    }
    if($Aurora){
        $lines+='aurora-d3d12-v1'
        foreach($file in 'Sandbox/UnityDX12.h','Sandbox/HardwarePath.h','Sandbox/HardwarePath.hlsl','Sandbox/RTXPT.hlsl','Tools/Get-RTXPT.ps1'){
            $lines+=$file+' '+(Get-FileHash $file).Hash
        }
    }
    $version=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes(($lines -join "|"))))
    [IO.File]::WriteAllText("$out/version.txt",$version)
    & ./Tools/Prepare.ps1 -Output "artifacts/$mode"
    $src=New-Item -ItemType Directory -Path "$out/routes-$([guid]::NewGuid())"
    Copy-Item ModLab/Assets/Gameplay/*.cs $src
    $weave=if($Direct){'--weave-direct'}else{'--weave'}
    & "$out/Host/ModHost.exe" $weave $src.FullName
    if($LASTEXITCODE){throw 'Gameplay instrumentation failed'}
    Copy-Item "$src/GeneratedRoutes.cs" $out -Force
    $src.FullName | Set-Content "$out/routes.txt"
} finally { Pop-Location }
