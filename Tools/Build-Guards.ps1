param([Parameter(Mandatory)][string]$HostDir,[switch]$Studio,[switch]$Prism,[switch]$ModelOnly)
$ErrorActionPreference='Stop'
$vc=& "$([Environment]::GetFolderPath('ProgramFilesX86'))/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find 'VC\Auxiliary\Build\vcvars64.bat' | Select-Object -First 1
if(!$vc){throw 'Missing x64 toolchain'}
Push-Location $hostDir
try {
    if($ModelOnly) {
        & $env:ComSpec /d /c "call ""$vc"" >nul && cl /nologo /std:c++17 /EHsc /MT /W4 /WX /O2 /guard:cf /Fe:ModelGuard.exe ""$PSScriptRoot\..\Sandbox\ModelGuard.cpp"" userenv.lib advapi32.lib ole32.lib /link /WX /DYNAMICBASE /NXCOMPAT /guard:cf"
        if($LASTEXITCODE){throw 'Blender guard failed'}
        return
    }
    & $env:ComSpec /d /c "call ""$vc"" >nul && cl /nologo /std:c++17 /EHsc /MT /W4 /WX /O2 /guard:cf /Fe:CompileGuard.exe ..\..\..\Sandbox\CompileGuard.cpp userenv.lib advapi32.lib ole32.lib /link /WX /DYNAMICBASE /NXCOMPAT /guard:cf"
    if($LASTEXITCODE){throw 'Compiler guard failed'}
    if($Studio) {
        $define=if($Prism){'/DMODLAB_PRISM'}else{''}
        & $env:ComSpec /d /c "call ""$vc"" >nul && cl /nologo /std:c++17 /EHsc /MT /W4 /WX /O2 /guard:cf /DMODLAB_STANDARD_CONTAINER $define /Fe:RenderGuard.exe ..\..\..\Sandbox\RenderGuard.cpp userenv.lib advapi32.lib ole32.lib /link /WX /DYNAMICBASE /NXCOMPAT /guard:cf"
        if($LASTEXITCODE){throw 'Render guard failed'}
    }
} finally {Pop-Location}
