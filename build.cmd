@echo off
rem Baut den portablen Ordner publish\ai.TRI (framework-abhaengig, ReadyToRun). Voraussetzung: .NET 10 SDK.
rem   build.cmd           Arbeitsstand (mit Debug-Dateien)
rem   build.cmd release   Release-Paket aus dem eingecheckten Stand: ohne Debug-Dateien, Pfade neutral, geprueft auf
rem                       Benutzername und Build-Pfade, Zip publish\ai.TRI-<Version>-win-x64.zip mit SHA-256 (tools\release.ps1)
rem Nach Textaenderungen vorher tools\lang.ps1 ausfuehren.
setlocal
cd /d "%~dp0"
if /i "%~1"=="release" (
  powershell -NoProfile -File tools\release.ps1
  if errorlevel 1 exit /b 1
  exit /b 0
)
dotnet publish src\ai.TRI -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o publish\ai.TRI
if errorlevel 1 (echo BUILD FEHLGESCHLAGEN & exit /b 1)
echo OK: %~dp0publish\ai.TRI\ai.TRI.exe
