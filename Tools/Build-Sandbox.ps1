[CmdletBinding()]
param([string]$Release,[switch]$Direct, [switch]$Aurora,[switch]$Delta,[switch]$Prism,[switch]$Surge,[switch]$Tide,[switch]$Nova,[switch]$Studio,[switch]$Sky,[switch]$Art,[switch]$Scenes, [switch]$Live, [switch]$Supervisor, [switch]$StagePlayer, [string]$PlayerBuild, [ValidateSet('Standard','LPAC')] [string]$Container = 'Standard')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$standard = $Container -eq 'Standard'
$define = if ($standard) { '/DMODLAB_STANDARD_CONTAINER' } else { '' }
$out = if ($standard) { Join-Path $root 'artifacts/S1.3' } else { Join-Path $root 'artifacts/S1.2' }
if ($Supervisor) {
    if (!$standard) { throw 'S2 requires the tested standard profile.' }
    $out = Join-Path $root 'artifacts/S2'
}
if ($Live) {
    if (!$Supervisor) { throw 'Live requires the supervisor' }
    $out=Join-Path $root 'artifacts/Live'
}
if ($Direct) { $out=Join-Path $root 'artifacts/Direct' }
if ($Scenes) { $out=Join-Path $root 'artifacts/Scenes' }
if ($Art) { $out=Join-Path $root 'artifacts/Art' }
if ($Sky) { $out=Join-Path $root 'artifacts/Sky' }
if ($Studio) { $out=Join-Path $root 'artifacts/Studio' }
if ($Nova) { $out=Join-Path $root 'artifacts/Nova' }
if ($Release) {
    if(!$Aurora -or $Release -notmatch '^\d{1,4}\.\d{1,4}\.\d{1,4}$'){throw 'Invalid release'}
    $out=Join-Path $root "artifacts/App-$Release"
}
elseif ($Aurora) { $out=Join-Path $root 'artifacts/Aurora' }
elseif ($Delta) { $out=Join-Path $root 'artifacts/Delta' }
elseif ($Prism) { $out=Join-Path $root 'artifacts/Prism' }
elseif ($Surge) { $out=Join-Path $root 'artifacts/Surge' }
elseif ($Tide) { $out=Join-Path $root 'artifacts/Tide' }
if ($PlayerBuild) {
    $PlayerBuild = (Resolve-Path -LiteralPath $PlayerBuild).Path
    if ($Supervisor -and (Test-Path "$out/ModLab")) { throw 'S2 already staged. Omit -PlayerBuild to reuse or archive the prior S2 directory.' }
    if (Test-Path "$out/ModLab") { $out += "-$([guid]::NewGuid())" }
}
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vc = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find 'VC\Auxiliary\Build\vcvars64.bat' | Select-Object -First 1
if (!$vc) { throw 'Missing Visual C++ x64 tools' }
New-Item -ItemType Directory -Path $out -Force | Out-Null
Push-Location $out
try {
    & $env:ComSpec /d /c "call ""$vc"" >nul && cl /nologo /std:c++17 /EHsc /MT /W4 /WX /O2 /guard:cf $define /Fe:ModLabSandbox.exe ..\..\Sandbox\Launcher.cpp userenv.lib advapi32.lib ole32.lib ws2_32.lib delayimp.lib /link /WX /DELAYLOAD:ole32.dll /DELAYLOAD:userenv.dll /DELAYLOAD:dbghelp.dll /DYNAMICBASE /NXCOMPAT /guard:cf"
    if ($LASTEXITCODE) { throw 'Sandbox compile failed' }
    if ($Supervisor) {
        if ($Prism) { $define+=' /DMODLAB_PRISM' }
        & $env:ComSpec /d /c "call ""$vc"" >nul && cl /nologo /std:c++17 /EHsc /MT /W4 /WX /O2 /LD /guard:cf $define /DMODLAB_SUPERVISOR /Fe:ModLabGuard.dll ..\..\Sandbox\Launcher.cpp userenv.lib advapi32.lib ole32.lib ws2_32.lib /link /WX /DYNAMICBASE /NXCOMPAT /guard:cf"
        if ($LASTEXITCODE) { throw 'Supervisor guard compile failed' }
    }
    & .\ModLabSandbox.exe --test
    if ($LASTEXITCODE) { throw 'Containment check failed. Do not run the player.' }
    if ($StagePlayer) {
        if ($PlayerBuild) {
            $dest = New-Item -ItemType Directory -Path "$out/ModLab"
            # The job allows exactly one process. Unity's out-of-process crash reporter cannot run.
            foreach ($part in 'ModLab.exe','ModLab_Data','MonoBleedingEdge','D3D12','UnityPlayer.dll') {
                $item = Get-Item -LiteralPath "$PlayerBuild/$part"
                if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked player component' }
                Copy-Item -LiteralPath $item.FullName -Destination $dest.FullName -Recurse
            }
        }
        $files = Get-ChildItem -LiteralPath "$out/ModLab" -Recurse -File -Force
        foreach ($file in $files) {
            if ($file.Name -match 'UnityCrashHandler|ModHost|ModLabRunner|local-host|\.device$|\.pfx$') { throw 'Unexpected helper or profile' }
            if ($PlayerBuild) {
                $name = [IO.Path]::GetRelativePath("$out/ModLab", $file.FullName)
                if ((Get-FileHash -LiteralPath "$PlayerBuild/$name").Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) {
                    throw "Player mismatch $name"
                }
            }
        }
        $assembly = [IO.File]::ReadAllBytes("$out/ModLab/ModLab_Data/Managed/Assembly-CSharp.dll")
        $strings = [Text.Encoding]::Unicode.GetString($assembly) + [Text.Encoding]::Unicode.GetString($assembly,1,$assembly.Length-1)
        $marker = if ($Live) { 'Live supervised playground ready.' } elseif ($Supervisor) { 'S2 supervised playground ready.' } else { 'S1.2 playground and temporary profiles ready.' }
        if (!$strings.Contains($marker) -or !$strings.Contains('MODLAB_SCRATCH')) {
            throw 'Unexpected offline assembly. Run Build-SandboxPlayer.ps1.'
        }
        "Checked $($files.Count) offline player files"
        & .\ModLabSandbox.exe --check-stage
        if ($LASTEXITCODE) { throw 'Staged player permissions failed' }
        if ($Supervisor) { return }
        Copy-Item "$root/Sandbox/Test-Player.cmd" $out
        & .\ModLabSandbox.exe --test-trace
        if ($LASTEXITCODE) { throw 'Native diagnostic check failed' }
        Copy-Item "$root/Sandbox/Diagnose-Player.cmd" $out
        "Owner test $out/Test-Player.cmd"
        "Owner native diagnostics $out/Diagnose-Player.cmd"
    }
} finally { Pop-Location }
