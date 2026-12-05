@echo off
setlocal
title SSMP updater - JadeWithinInk/SSMP GitHub Releases
where pwsh >nul 2>nul
if %errorlevel%==0 (
    pwsh -NoProfile -ExecutionPolicy Bypass -File "%~dp0update.ps1" %*
) else (
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0update.ps1" %*
)
set "updateStatus=%errorlevel%"
echo.
pause
exit /b %updateStatus%
