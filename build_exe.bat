@echo off
setlocal
dotnet publish "%~dp0VoiceBalabolka.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=false -o "%~dp0publish"
if errorlevel 1 (
    echo.
    echo Build failed.
    pause
    exit /b 1
)
echo.
echo Build complete: %~dp0publish\VoiceBalabolka.exe
pause
