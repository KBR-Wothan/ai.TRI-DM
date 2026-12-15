# Stellt rclone.exe in tools\ bereit (aufgerufen von tools\get-tools.ps1). Uebernommen aus dem CSS ArchiveManager (tools\get-tools.ps1).
# Gebraucht vom Kern Aitri.Resilienz (Sichern/Spiegeln) und seinen Tests (TestEnv.RepoRoot\tools\rclone.exe); seit U4 im Programmpaket
# (build.cmd, release.ps1 -> <Programmordner>\tools\rclone.exe; THIRD-PARTY-NOTICES.md). Neue Version: dort mit anpassen.
# Version und Pruefsumme stehen fest im Skript: Die Zip-Datei wird vor dem Entpacken per SHA-256 geprueft.
# Bei neuer rclone-Version beide Werte aus https://downloads.rclone.org/v<Version>/SHA256SUMS uebernehmen.
$ErrorActionPreference = 'Stop'
$RcloneVersion   = '1.76.0'
$RcloneZipSha256 = '8b4fd2737ade4e70c057ef4a49deb7cffe94b0fb9d7587c189d149823f21a1dc'

$tools = $PSScriptRoot
$exe = Join-Path $tools 'rclone.exe'

if (Test-Path $exe) {
    $first = (& $exe version 2>$null | Select-Object -First 1)
    if ($first -eq "rclone v$RcloneVersion") { Write-Host "rclone v$RcloneVersion ist bereits vorhanden."; exit 0 }
}

$tmp = Join-Path ([IO.Path]::GetTempPath()) ("aitri-rclone-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp | Out-Null
try {
    $name = "rclone-v$RcloneVersion-windows-amd64"
    $zip = Join-Path $tmp "$name.zip"
    Write-Host "Lade rclone v$RcloneVersion ..."
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 -bor [Net.SecurityProtocolType]::Tls13
    Invoke-WebRequest -Uri "https://downloads.rclone.org/v$RcloneVersion/$name.zip" -OutFile $zip -UseBasicParsing
    # Ohne Get-FileHash: aus PowerShell 7 heraus gestartet findet Windows PowerShell das Cmdlet nicht
    $sha = [Security.Cryptography.SHA256]::Create()
    $fs = [IO.File]::OpenRead($zip)
    try { $hash = -join ($sha.ComputeHash($fs) | ForEach-Object { $_.ToString('x2') }) } finally { $fs.Dispose(); $sha.Dispose() }
    if ($hash -ne $RcloneZipSha256) {
        Write-Host "PRUEFSUMME FALSCH: erwartet $RcloneZipSha256, erhalten $hash"
        exit 1
    }
    $out = Join-Path $tmp 'entpackt'
    # Ohne Expand-Archive: aus PowerShell 7 heraus gestartet laedt Windows PowerShell sonst die falsche Modulversion
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $out)
    $dir = Join-Path $out $name
    New-Item -ItemType Directory -Force -Path (Join-Path $tools 'licenses') | Out-Null
    Copy-Item (Join-Path $dir 'rclone.exe') $exe -Force
    # Das Zip enthaelt keine eigene Lizenzdatei; die Lizenzhinweise stehen in README.txt
    Copy-Item (Join-Path $dir 'README.txt') (Join-Path $tools 'licenses\rclone-LICENSE.txt') -Force
    Write-Host "OK: $exe"
} catch {
    Write-Host "FEHLER: $_"
    exit 1
} finally {
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
}
