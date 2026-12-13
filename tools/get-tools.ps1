# Stellt rclone.exe und restic.exe in tools\ bereit (wird von build.cmd aufgerufen).
# Version und Pruefsumme stehen fest im Skript: Die Zip-Datei wird vor dem Entpacken per SHA-256 geprueft.
# Bei neuer rclone-Version beide Werte aus https://downloads.rclone.org/v<Version>/SHA256SUMS uebernehmen.
# Bei neuer restic-Version Zip-Pruefsumme aus der SHA256SUMS des Releases (https://github.com/restic/restic/releases)
# und Pruefsumme der LICENSE-Datei des getaggten Stands uebernehmen.
$ErrorActionPreference = 'Stop'
$RcloneVersion   = '1.76.0'
$RcloneZipSha256 = '8b4fd2737ade4e70c057ef4a49deb7cffe94b0fb9d7587c189d149823f21a1dc'
$ResticVersion   = '0.20.0'
$ResticZipSha256 = 'bba9061c3dce081701ab353ec8cb73a78be73b71a538aad560f2d1067602b7fe'
$ResticLicenseSha256 = '6f08a01a9fab5b24e139a09f15cc24a73087c7bc09e3bacf099fdf2d767bf897'

$tools = $PSScriptRoot

# Ohne Get-FileHash: aus PowerShell 7 heraus gestartet findet Windows PowerShell das Cmdlet nicht
function Get-Sha256([string]$path) {
    $sha = [Security.Cryptography.SHA256]::Create()
    $fs = [IO.File]::OpenRead($path)
    try { return (-join ($sha.ComputeHash($fs) | ForEach-Object { $_.ToString('x2') })) } finally { $fs.Dispose(); $sha.Dispose() }
}

function Install-Rclone {
    $exe = Join-Path $tools 'rclone.exe'
    if (Test-Path $exe) {
        $first = (& $exe version 2>$null | Select-Object -First 1)
        if ($first -eq "rclone v$RcloneVersion") { Write-Host "rclone v$RcloneVersion ist bereits vorhanden."; return $true }
    }

    $tmp = Join-Path ([IO.Path]::GetTempPath()) ("cssam-rclone-" + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tmp | Out-Null
    try {
        $name = "rclone-v$RcloneVersion-windows-amd64"
        $zip = Join-Path $tmp "$name.zip"
        Write-Host "Lade rclone v$RcloneVersion ..."
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 -bor [Net.SecurityProtocolType]::Tls13
        Invoke-WebRequest -Uri "https://downloads.rclone.org/v$RcloneVersion/$name.zip" -OutFile $zip -UseBasicParsing
        $hash = Get-Sha256 $zip
        if ($hash -ne $RcloneZipSha256) {
            Write-Host "PRUEFSUMME FALSCH: erwartet $RcloneZipSha256, erhalten $hash"
            return $false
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
        return $true
    } catch {
        Write-Host "FEHLER: $_"
        return $false
    } finally {
        Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Install-Restic {
    $exe = Join-Path $tools 'restic.exe'
    $lic = Join-Path $tools 'licenses\restic-LICENSE.txt'
    if ((Test-Path $exe) -and (Test-Path $lic)) {
        $first = (& $exe version 2>$null | Select-Object -First 1)
        if ($first -like "restic $ResticVersion *") { Write-Host "restic $ResticVersion ist bereits vorhanden."; return $true }
    }

    $tmp = Join-Path ([IO.Path]::GetTempPath()) ("cssam-restic-" + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tmp | Out-Null
    try {
        $name = "restic_${ResticVersion}_windows_amd64"
        $zip = Join-Path $tmp "$name.zip"
        $licTmp = Join-Path $tmp 'LICENSE'
        Write-Host "Lade restic $ResticVersion ..."
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 -bor [Net.SecurityProtocolType]::Tls13
        Invoke-WebRequest -Uri "https://github.com/restic/restic/releases/download/v$ResticVersion/$name.zip" -OutFile $zip -UseBasicParsing
        Invoke-WebRequest -Uri "https://raw.githubusercontent.com/restic/restic/v$ResticVersion/LICENSE" -OutFile $licTmp -UseBasicParsing
        $hash = Get-Sha256 $zip
        if ($hash -ne $ResticZipSha256) {
            Write-Host "PRUEFSUMME FALSCH (restic): erwartet $ResticZipSha256, erhalten $hash"
            return $false
        }
        $hash = Get-Sha256 $licTmp
        if ($hash -ne $ResticLicenseSha256) {
            Write-Host "PRUEFSUMME FALSCH (restic-Lizenz): erwartet $ResticLicenseSha256, erhalten $hash"
            return $false
        }
        $out = Join-Path $tmp 'entpackt'
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $out)
        New-Item -ItemType Directory -Force -Path (Join-Path $tools 'licenses') | Out-Null
        # Die exe im Zip heisst restic_<Version>_windows_amd64.exe
        Copy-Item (Join-Path $out "$name.exe") $exe -Force
        Copy-Item $licTmp $lic -Force
        Write-Host "OK: $exe"
        return $true
    } catch {
        Write-Host "FEHLER: $_"
        return $false
    } finally {
        Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
    }
}

$okRclone = Install-Rclone
$okRestic = Install-Restic
if ($okRclone -and $okRestic) { exit 0 } else { exit 1 }
