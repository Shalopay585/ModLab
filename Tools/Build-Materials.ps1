param([Parameter(Mandatory)][string]$Output,[switch]$CheckHardware,[switch]$Prism,[switch]$CheckReconstruction,[switch]$CheckDX12,[switch]$RTXPT)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$version=((Get-Content "$root/ModLab/ProjectSettings/ProjectVersion.txt")[0] -split ' ')[1]
$pluginAPI="C:/Program Files/Unity/Hub/Editor/$version/Editor/Data/PluginAPI"
if(!(Test-Path "$pluginAPI/IUnityGraphicsD3D12.h")){throw 'Unity DX12 plugin headers missing'}
$vc=& "$([Environment]::GetFolderPath('ProgramFilesX86'))/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find 'VC\Auxiliary\Build\vcvars64.bat' | Select-Object -First 1
if(!$vc){throw 'Missing x64 toolchain'}
Push-Location (New-Item -ItemType Directory -Force -Path $Output)
try {
    $pt=''
    if($RTXPT) {
        & "$PSScriptRoot/Get-RTXPT.ps1" -Output $PWD.Path
        & $env:ComSpec /d /c "call ""$vc"" >nul && dxc /nologo /T cs_6_5 /E main /I . /Fh RTXPTKernel.h /Vn RTXPTKernel ""$root\Sandbox\RTXPT.hlsl"""
        if($LASTEXITCODE){throw 'RTXPT IntroSample build failed'}
        $pt='/DMODLAB_RTXPT'
    }
    $ngx=''
    if($Prism -or $CheckReconstruction) {
        $sdk=& "$PSScriptRoot/Get-DLSS.ps1"
        $ngx="advapi32.lib user32.lib /DMODLAB_NGX /I""$sdk\include"" ""$sdk\lib\Windows_x86_64\x64\nvsdk_ngx_s.lib"""
        foreach($dll in 'nvngx_dlss.dll','nvngx_dlssd.dll') {
            Copy-Item -LiteralPath "$sdk/lib/Windows_x86_64/rel/$dll" -Destination . -Force
        }
        Copy-Item -LiteralPath "$sdk/LICENSE.txt" -Destination ./NVIDIA-DLSS-LICENSE.txt -Force
        & $env:ComSpec /d /c "call ""$vc"" >nul && fxc /nologo /T cs_5_0 /E main /Fh ReconstructionCS.h /Vn UnpackReconstruction ""$root\Sandbox\Reconstruction.hlsl"""
        if($LASTEXITCODE){throw 'Guide conversion build failed'}
        & $env:ComSpec /d /c "call ""$vc"" >nul && cl /nologo /std:c++17 /EHsc /MT /W4 /WX /O2 /guard:cf $ngx /Fe:ModLabReconstruction.exe ""$root\Sandbox\ReconstructionWorker.cpp"" d3d12.lib dxgi.lib /link /WX /DYNAMICBASE /NXCOMPAT /guard:cf"
        if($LASTEXITCODE){throw 'NGX worker build failed'}
        $ngx='/DMODLAB_NGX'
    }
    & $env:ComSpec /d /c "call ""$vc"" >nul && fxc /nologo /T vs_5_0 /E main /Fh MaterialVertex.h /Vn Fullscreen ""$root\Sandbox\MaterialVertex.hlsl"" && fxc /nologo /T cs_5_0 /E main /Fh GraphArgs.h /Vn BuildGraphArgs ""$root\Sandbox\GraphArgs.hlsl"" && dxc /nologo /T cs_6_5 /E main /Fh PathKernel.h /Vn PathKernel ""$root\Sandbox\HardwarePath.hlsl"" && cl /nologo /std:c++17 /EHsc /MT /W4 /WX /O2 /LD /guard:cf /I. /I""$pluginAPI"" /DMODLAB_DX12 $pt $ngx /Fe:ModLabMaterials.dll ""$root\Sandbox\MaterialGPU.cpp"" d3d11.lib d3d12.lib /link /WX /DYNAMICBASE /NXCOMPAT /guard:cf"
    if($LASTEXITCODE){throw 'Material plug-in build failed'}
    $bridge=if($CheckDX12){"/DMODLAB_DX12 /I""$pluginAPI"""}else{""}
    if($CheckReconstruction) {
        & $env:ComSpec /d /c "call ""$vc"" >nul && cl /nologo /std:c++17 /EHsc /MT /O2 /I. $bridge $ngx /Fe:ReconstructionCheck.exe ""$root\Tools\Check-Reconstruction.cpp"" d3d11.lib d3d12.lib d3dcompiler.lib && cl /nologo /std:c++17 /EHsc /MT /O2 /Fe:ReconstructionGuardCheck.exe ""$root\Tools\Check-ReconstructionGuard.cpp"" userenv.lib advapi32.lib ole32.lib && ReconstructionGuardCheck.exe ""$root\Compiler\View.hlsl"""
        if($LASTEXITCODE){throw "NGX fixture failed ($LASTEXITCODE)"}
    }
    if($CheckHardware) {
        & $env:ComSpec /d /c "call ""$vc"" >nul && cl /nologo /std:c++17 /EHsc /MT /O2 /I. $bridge $pt /Fe:HardwareCheck.exe ""$root\Tools\Check-Hardware.cpp"" d3d11.lib d3d12.lib && HardwareCheck.exe"
        if($LASTEXITCODE){throw "DXR interop check failed ($LASTEXITCODE)"}
    }
} finally { Pop-Location }
