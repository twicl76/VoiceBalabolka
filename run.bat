@echo off
chcp 65001 >nul
dotnet run --project "%~dp0VoiceBalabolka.csproj"
if errorlevel 1 pause
