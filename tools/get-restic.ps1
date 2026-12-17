# Stellt restic.exe in tools\ bereit (aufgerufen von tools\get-tools.ps1). Uebernommen aus dem CSS ArchiveManager (tools\get-tools.ps1, v1.9.0).
# Gebraucht fuer verschluesselte Ziele von "Sichern" (Kern Aitri.Resilienz; BackupPaths.Restic: <Programmordner>\tools\restic.exe) und
# seine Tests (TestEnv.RepoRoot\tools\restic.exe); im Programmpaket (build.cmd, release.ps1; THIRD-PARTY-NOTICES.md).
# Version und Pruefsummen stehen fest im Skript: Die Zip-Datei wird vor dem Entpacken per SHA-256 geprueft; bei Abweichung Abbruch,
# nichts wird ersetzt. Ist restic.exe schon da und meldet "restic <Version> ...", wird nichts geladen.
# Die Lizenz liegt eingecheckt in licenses\restic-LICENSE.txt (BSD 2-Clause, aus dem getaggten Stand v<Version>, nicht aus dem Zip:
# das Zip enthaelt nur die exe). Sie wird nur geladen, wenn die Datei fehlt oder ihre Pruefsumme nicht stimmt.
# Bei neuer restic-Version: Zip-Pruefsumme aus der SHA256SUMS des Releases (https://github.com/restic/restic/releases) und
# Pruefsumme der LICENSE des getaggten Stands uebernehmen; Version auch in THIRD-PARTY-NOTICES.md und tests\...\ToolsTests.cs.
$ErrorActionPreference = 'Stop'
$ResticVersion       = '0.20.0'
$ResticZipSha256     = 'bba9061c3dce081701ab353ec8cb73a78be73b71a538aad560f2d1067602b7fe'
$ResticLicenseSha256 = '6f08a01a9fab5b24e139a09f15cc24a73087c7bc09e3bacf099fdf2d767bf897'

$tools = $PSScriptRoot
$exe = Join-Path $tools 'restic.exe'
$lic = Join-Path (Split-Path -Parent $tools) 'licenses\restic-LICENSE.txt'

# Ohne Get-FileHash: aus PowerShell 7 heraus gestartet findet Windows PowerShell das Cmdlet nicht
function Get-Sha256([string]$path) {
    $sha = [Security.Cryptography.SHA256]::Create()
    $fs = [IO.File]::OpenRead($path)
    try { return (-join ($sha.ComputeHash($fs) | ForEach-Object { $_.ToString('x2') })) } finally { $fs.Dispose(); $sha.Dispose() }
}

$exeOk = $false
if (Test-Path $exe) {
    $first = (& $exe version 2>$null | Select-Object -First 1)
    if ($first -like "restic $ResticVersion *") { $exeOk = $true }
}
$licOk = (Test-Path $lic) -and ((Get-Sha256 $lic) -eq $ResticLicenseSha256)
if ($exeOk -and $licOk) { Write-Host "restic $ResticVersion ist bereits vorhanden."; exit 0 }

$tmp = Join-Path ([IO.Path]::GetTempPath()) ("aitri-restic-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp | Out-Null
try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 -bor [Net.SecurityProtocolType]::Tls13
    if (-not $licOk) {
        $licTmp = Join-Path $tmp 'LICENSE'
        Write-Host "Lade restic-Lizenz $ResticVersion ..."
        Invoke-WebRequest -Uri "https://raw.githubusercontent.com/restic/restic/v$ResticVersion/LICENSE" -OutFile $licTmp -UseBasicParsing
        $hash = Get-Sha256 $licTmp
        if ($hash -ne $ResticLicenseSha256) {
            Write-Host "PRUEFSUMME FALSCH (restic-Lizenz): erwartet $ResticLicenseSha256, erhalten $hash"
            exit 1
        }
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $lic) | Out-Null
        Copy-Item $licTmp $lic -Force
    }
    if (-not $exeOk) {
        $name = "restic_${ResticVersion}_windows_amd64"
        $zip = Join-Path $tmp "$name.zip"
        Write-Host "Lade restic $ResticVersion ..."
        Invoke-WebRequest -Uri "https://github.com/restic/restic/releases/download/v$ResticVersion/$name.zip" -OutFile $zip -UseBasicParsing
        $hash = Get-Sha256 $zip
        if ($hash -ne $ResticZipSha256) {
            Write-Host "PRUEFSUMME FALSCH (restic): erwartet $ResticZipSha256, erhalten $hash"
            exit 1
        }
        $out = Join-Path $tmp 'entpackt'
        # Ohne Expand-Archive: aus PowerShell 7 heraus gestartet laedt Windows PowerShell sonst die falsche Modulversion
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $out)
        # Die exe im Zip heisst restic_<Version>_windows_amd64.exe
        Copy-Item (Join-Path $out "$name.exe") $exe -Force
        Write-Host "OK: $exe"
    }
    exit 0
} catch {
    Write-Host "FEHLER: $_"
    exit 1
} finally {
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
}
