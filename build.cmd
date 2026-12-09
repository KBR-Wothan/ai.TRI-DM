@echo off
rem Baut den portablen Ordner publish\AI.tri (framework-abhaengig, ReadyToRun). Voraussetzung: .NET 10 SDK.
rem Nach Textaenderungen vorher tools\lang.ps1 ausfuehren.
setlocal
cd /d "%~dp0"
dotnet publish src\AI.tri -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o publish\AI.tri
if errorlevel 1 (echo BUILD FEHLGESCHLAGEN & exit /b 1)
echo OK: %~dp0publish\AI.tri\AI.tri.exe
