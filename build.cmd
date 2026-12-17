@echo off
rem Baut den portablen Ordner publish\ai.TRI (framework-abhaengig, ReadyToRun). Voraussetzung: .NET 10 SDK.
rem   build.cmd           Arbeitsstand (mit Debug-Dateien)
rem   build.cmd release   Release-Paket aus dem eingecheckten Stand: ohne Debug-Dateien, Pfade neutral, geprueft auf
rem                       Benutzer-/Rechnername, Build- und UNC-Pfade, Zip publish\ai.TRI-<Version>-win-x64.zip mit SHA-256
rem                       (tools\release.ps1)
rem Beide Aufrufe sorgen vorher fuer Tesseract (tools\get-tools.ps1; nach tools\tesseract, nicht im Repository).
rem Nach Textaenderungen vorher tools\lang.ps1 ausfuehren. PowerShell laeuft mit -ExecutionPolicy Bypass (sonst verweigert eine
rem strenge Richtlinie das Skript aus dem Repository).
setlocal
cd /d "%~dp0"
rem per goto: ein "exit /b" in einem Klammerblock gaebe unter "cmd /c" den Fehlercode nicht weiter
if /i "%~1"=="release" goto release
rem rclone, restic und Tesseract laden bzw. pruefen: tools\get-tools.ps1 -> tools\rclone.exe, tools\restic.exe, tools\tesseract
powershell -NoProfile -ExecutionPolicy Bypass -File tools\get-tools.ps1
if errorlevel 1 (echo WERKZEUGE FEHLGESCHLAGEN & exit /b 1)
dotnet publish src\ai.TRI -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o publish\ai.TRI
if errorlevel 1 (echo BUILD FEHLGESCHLAGEN & exit /b 1)
rem Tesseract neben das Programm (ToolPaths: <Programmordner>\tools\tesseract); /MIR, damit ein Wechsel der Version nichts Altes hinterlaesst
robocopy tools\tesseract publish\ai.TRI\tools\tesseract /MIR /NFL /NDL /NJH /NJS /NP >nul
if errorlevel 8 (echo TESSERACT KOPIEREN FEHLGESCHLAGEN & exit /b 1)
rem rclone neben das Programm (BackupPaths.Rclone: <Programmordner>\tools\rclone.exe) fuer Daten verteilen/Sichern
copy /y tools\rclone.exe publish\ai.TRI\tools\rclone.exe >nul
if errorlevel 1 (echo RCLONE KOPIEREN FEHLGESCHLAGEN & exit /b 1)
rem restic neben das Programm (BackupPaths.Restic: <Programmordner>\tools\restic.exe) fuer verschluesselte Ziele von Sichern
copy /y tools\restic.exe publish\ai.TRI\tools\restic.exe >nul
if errorlevel 1 (echo RESTIC KOPIEREN FEHLGESCHLAGEN & exit /b 1)
echo OK: %~dp0publish\ai.TRI\ai.TRI.exe
exit /b 0

:release
powershell -NoProfile -ExecutionPolicy Bypass -File tools\release.ps1
exit /b %errorlevel%
