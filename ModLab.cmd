@echo off
setlocal
cd /d "%~dp0" || exit /b 1
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -File "%~dp0Tools\ModLab.ps1" Launch
if errorlevel 1 (
    echo Use ModLab Updates.cmd to verify or roll back the release.
    pause
    exit /b 1
)
