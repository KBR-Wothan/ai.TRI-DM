@echo off
rem Baut den portablen Ordner publish\ai.TRI (framework-abhaengig, ReadyToRun). Voraussetzung: .NET 10 SDK.
rem   build.cmd           Arbeitsstand (mit Debug-Dateien)
rem   build.cmd release   Release-Paket aus dem eingecheckten Stand: ohne Debug-Dateien, Pfade neutral, geprueft auf
rem                       Benutzer-/Rechnername, Build- und UNC-Pfade, Zip publish\ai.TRI-<Version>-win-x64.zip mit SHA-256
rem                       (tools\release.ps1)
rem Nach Textaenderungen vorher tools\lang.ps1 ausfuehren. PowerShell laeuft mit -ExecutionPolicy Bypass (sonst verweigert eine
rem strenge Richtlinie das Skript aus dem Repository).
setlocal
cd /d "%~dp0"
rem per goto: ein "exit /b" in einem Klammerblock gaebe unter "cmd /c" den Fehlercode nicht weiter
if /i "%~1"=="release" goto release
dotnet publish src\ai.TRI -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o publish\ai.TRI
if errorlevel 1 (echo BUILD FEHLGESCHLAGEN & exit /b 1)
echo OK: %~dp0publish\ai.TRI\ai.TRI.exe
exit /b 0

:release
powershell -NoProfile -ExecutionPolicy Bypass -File tools\release.ps1
exit /b %errorlevel%
