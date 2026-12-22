@echo off
setlocal
cd /d "%~dp0Host" || exit /b 1
echo Join your private Radmin VPN network first. Keep this window open while sharing.
echo If a local server is already running, close the local player and wait for its job to finish first.
if exist "..\pending-policy\Install.ps1" (
    powershell.exe -NoProfile -NonInteractive -File "..\pending-policy\Install.ps1" -Install
    if errorlevel 1 (
        pause
        exit /b 1
    )
)
ModHost.exe --share "Radmin VPN"
if errorlevel 1 pause
