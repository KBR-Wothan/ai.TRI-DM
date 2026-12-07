@echo off
rem Baut "CSS ArchiveManager.exe" mit dem in Windows enthaltenen Compiler (.NET Framework 4.x) - keine Installation noetig.
rem Die Sprachdateien aus lang\ werden in die exe eingebettet. Nach Textaenderungen vorher tools\lang.ps1 ausfuehren.
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
set RES=
for %%L in (de en fr uk pl sr es it) do if exist "%~dp0lang\%%L.txt" call set RES=%%RES%% "/resource:%~dp0lang\%%L.txt,lang.%%L.txt"
"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 /out:"%~dp0CSS ArchiveManager.exe" ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Xml.dll /r:System.IO.Compression.dll %RES% "%~dp0src\*.cs"
if errorlevel 1 (echo BUILD FEHLGESCHLAGEN & exit /b 1)
echo OK: %~dp0CSS ArchiveManager.exe
