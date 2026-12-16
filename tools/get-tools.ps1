# Laedt die mitgelieferten Werkzeuge: rclone (tools\get-rclone.ps1 -> tools\rclone.exe), restic (tools\get-restic.ps1 -> tools\restic.exe) und Tesseract fuer den Belegeingang
# (tools\tesseract).
#   tools\get-tools.ps1
# Tesseract wird nicht im Repository abgelegt, sondern aus der Werkzeug-Release geladen (gebaut von
# .github\workflows\build-tesseract.yml, getrennt von den ai.TRI-Versionen). Die Werte unten sind fest:
#   Tag      tools-tesseract-5.5.5-r2
#   Zip      tesseract-5.5.5-win-x64.zip
#   Adresse  https://github.com/KBR-Wothan/ai.TRI-DM/releases/download/tools-tesseract-5.5.5-r2/tesseract-5.5.5-win-x64.zip
#   SHA-256  25c82373563cc03c94b91b9e2434c786dbe9ab730fb2559c28c835514f0f6603
# Ablauf: passt tools\tesseract\VERSION.txt zum Tag -> "bereits vorhanden", nichts geladen. Sonst: in den Temp-Ordner laden,
# SHA-256 pruefen (Abweichung -> Abbruch, nichts ersetzt), nach tools\tesseract.neu entpacken (.NET, kein 7-Zip), kurz pruefen
# (--version, --list-langs mit --tessdata-dir), dann den alten Ordner ersetzen. Keine Administratorrechte noetig.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

# rclone (Kern Aitri.Resilienz, aus dem frueheren ArchiveManager) nach tools\rclone.exe; vor Tesseract, weil dieser Teil frueh endet
& (Join-Path $PSScriptRoot 'get-rclone.ps1')
if ($LASTEXITCODE -ne 0) { Write-Host 'WERKZEUGE ABGEBROCHEN: rclone'; exit 1 }
# restic (verschluesselte Ziele von Sichern, Kern Aitri.Resilienz) nach tools\restic.exe, Lizenz licenses\restic-LICENSE.txt
& (Join-Path $PSScriptRoot 'get-restic.ps1')
if ($LASTEXITCODE -ne 0) { Write-Host 'WERKZEUGE ABGEBROCHEN: restic'; exit 1 }

$tag = 'tools-tesseract-5.5.5-r2'
$zipName = 'tesseract-5.5.5-win-x64.zip'
$url = "https://github.com/KBR-Wothan/ai.TRI-DM/releases/download/$tag/$zipName"
$expectedSha = '25c82373563cc03c94b91b9e2434c786dbe9ab730fb2559c28c835514f0f6603'

$dir = Join-Path $root 'tools\tesseract'
$neu = Join-Path $root 'tools\tesseract.neu'
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('aitri-get-tools-' + [Guid]::NewGuid().ToString('N'))

function Stop-Tools([string]$message) {
    Write-Host "WERKZEUGE ABGEBROCHEN: $message"
    exit 1
}

# VERSION.txt der Release beginnt mit "Tag: <tag>"
$versionFile = Join-Path $dir 'VERSION.txt'
if ((Test-Path $versionFile) -and (Test-Path (Join-Path $dir 'tesseract.exe'))) {
    $firstLine = (Get-Content -LiteralPath $versionFile -TotalCount 1)
    if ($firstLine -eq "Tag: $tag") {
        Write-Host "Tesseract $tag bereits vorhanden: $dir"
        exit 0
    }
}

try {
    New-Item -ItemType Directory -Force -Path $tmp | Out-Null
    $zipPath = Join-Path $tmp $zipName
    Write-Host "Lade $url"
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -Uri $url -OutFile $zipPath -UseBasicParsing

    $sha = [Security.Cryptography.SHA256]::Create()
    $fs = [IO.File]::OpenRead($zipPath)
    try { $actual = -join ($sha.ComputeHash($fs) | ForEach-Object { $_.ToString('x2') }) } finally { $fs.Dispose(); $sha.Dispose() }
    if ($actual -ne $expectedSha) { Stop-Tools "SHA-256 stimmt nicht ($actual statt $expectedSha); nichts ersetzt." }
    Write-Host "SHA-256 geprueft: $actual"

    if (Test-Path $neu) { Remove-Item $neu -Recurse -Force }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($zipPath, $neu)

    $exe = Join-Path $neu 'tesseract.exe'
    if (-not (Test-Path $exe)) { Stop-Tools 'tesseract.exe fehlt im Paket.' }
    $tessdata = Join-Path $neu 'tessdata'
    # Tesseract meldet auf stderr; Windows PowerShell 5.1 machte daraus bei 'Stop' einen Abbruch
    $ErrorActionPreference = 'Continue'
    $version = (& $exe --version 2>&1 | Out-String)
    if ($LASTEXITCODE -ne 0 -or $version -notmatch 'tesseract') { Stop-Tools "tesseract --version schlug fehl: $version" }
    Write-Host ($version -split "`r?`n" | Select-Object -First 1)
    $langs = (& $exe --list-langs --tessdata-dir $tessdata 2>&1 | Out-String)
    if ($LASTEXITCODE -ne 0) { Stop-Tools "tesseract --list-langs schlug fehl: $langs" }
    $found = @($langs -split "`r?`n" | ForEach-Object { $_.Trim() })
    foreach ($l in 'deu', 'eng', 'osd') {
        if ($found -notcontains $l) { Stop-Tools "Sprache $l fehlt: $langs" }
    }
    $ErrorActionPreference = 'Stop'
    Write-Host 'Sprachen: deu, eng, osd vorhanden.'

    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    Move-Item -LiteralPath $neu -Destination $dir
    Write-Host "Tesseract $tag bereit: $dir"
} catch {
    Stop-Tools "$_"
} finally {
    if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }
    if (Test-Path $neu) { Remove-Item $neu -Recurse -Force -ErrorAction SilentlyContinue }
}
