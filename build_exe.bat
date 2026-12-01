@echo off
chcp 65001 >nul
dotnet publish "%~dp0VoiceBalabolka.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o "%~dp0publish"
if errorlevel 1 (
    pause
    exit /b 1
)
echo.
echo 빌드 완료: %~dp0publish\VoiceBalabolka.exe
pause
