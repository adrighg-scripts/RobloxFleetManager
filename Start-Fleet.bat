@echo off
setlocal
cd /d "%~dp0"

if exist ".\bin\Release\net10.0-windows\RobloxFleetManager.exe" (
    start "" ".\bin\Release\net10.0-windows\RobloxFleetManager.exe"
    exit /b 0
)

echo Building Roblox Fleet Studio (Release)...
dotnet build RobloxFleetManager.csproj -c Release
if errorlevel 1 (
    echo.
    echo Build failed. Make sure .NET 10 SDK is installed: https://dotnet.microsoft.com/download
    pause
    exit /b 1
)

start "" ".\bin\Release\net10.0-windows\RobloxFleetManager.exe"
