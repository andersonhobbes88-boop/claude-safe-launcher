@echo off
rem Restore daily network (fallback launcher)
set HERE=%~dp0
powershell -NoProfile -ExecutionPolicy Bypass -File "%HERE%recover-network.ps1" -Force
echo.
pause
