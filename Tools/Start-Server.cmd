@echo off
setlocal
cd /d "%~dp0" || exit /b 1
where pwsh.exe >nul 2>nul || (echo Install PowerShell 7.2 or later first. & pause & exit /b 1)
pwsh.exe -NoProfile -File "%~dp0Tools\Start-Server.ps1"
if errorlevel 1 pause
