@echo off
rem Baut "CSS ArchiveManager.exe" mit dem .NET SDK (ab Version 10) und legt sie in den Projektordner.
rem Die Sprachdateien aus lang\ werden in die exe eingebettet. Nach Textaenderungen vorher tools\lang.ps1 ausfuehren.
rem Zum Ausfuehren der exe braucht der Rechner die .NET 10 Desktop Runtime.
setlocal
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\get-tools.ps1"
if errorlevel 1 (echo RCLONE- ODER RESTIC-BEREITSTELLUNG FEHLGESCHLAGEN & exit /b 1)
dotnet publish "CSS ArchiveManager.csproj" -c Release -o publish -nologo
if errorlevel 1 (echo BUILD FEHLGESCHLAGEN & exit /b 1)
copy /y "publish\CSS ArchiveManager.exe" "CSS ArchiveManager.exe" >nul
if errorlevel 1 (echo KOPIEREN FEHLGESCHLAGEN - laeuft das Programm noch? & exit /b 1)
echo OK: %~dp0CSS ArchiveManager.exe
