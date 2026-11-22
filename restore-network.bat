@echo off
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0recover-network.ps1"
echo.
echo See log in %USERPROFILE%\.guardian
pause
