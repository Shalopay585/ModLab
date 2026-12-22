@echo off
setlocal
cd /d "%~dp0Host" || exit /b 1
"..\runtime\dotnet.exe" ModHost.dll --standalone
if errorlevel 1 pause
