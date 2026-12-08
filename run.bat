@echo off
setlocal
dotnet run --project "%~dp0VoiceBalabolka.csproj"
if errorlevel 1 pause
