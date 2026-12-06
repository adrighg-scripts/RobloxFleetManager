@echo off
setlocal
cd /d "%~dp0"

where node >nul 2>nul
if errorlevel 1 (
    echo Node.js is required to host the Remote Web Portal.
    echo Download LTS from: https://nodejs.org/
    pause
    exit /b 1
)

if "%HOST%"=="" set HOST=0.0.0.0
if "%PORT%"=="" set PORT=8798

echo Starting Roblox Fleet Self-Hosted Remote Portal on http://%HOST%:%PORT% ...
echo (You can tunnel this port with Cloudflare Quick Tunnel: cloudflared tunnel --url http://127.0.0.1:%PORT%)
echo.
node server.js
pause
