# Signaturschluessel fuer Updates aus dem Programm (ECDSA P-256, Windows-Schluesselspeicher des angemeldeten Benutzers).
#   tools\release-key.ps1          legt den Schluessel an (falls es ihn noch nicht gibt) und traegt seinen oeffentlichen Teil in
#                                  src\Aitri.Core\Updates\release-keys.txt ein (danach einchecken: erst die naechste Version vertraut ihm)
#   tools\release-key.ps1 -Show    zeigt nur den oeffentlichen Schluessel
# Der private Schluessel ist nicht exportierbar und durch ein Kennwort geschuetzt (Windows fragt beim Anlegen und bei jeder Signatur danach).
# Er verlaesst den Rechner nie; geht er verloren, gibt es fuer die Nutzer einmal kein Update aus dem Programm (dann von Hand installieren
# und mit einem neuen Schluessel weiter). tools\release.ps1 signiert damit das Manifest jedes Release.
param([switch]$Show)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'release-key-common.ps1')

$key = Open-ReleaseKey
if (-not $key) {
    if ($Show) { Write-Host "Es gibt noch keinen Schluessel '$ReleaseKeyName'."; exit 1 }
    $p = New-Object Security.Cryptography.CngKeyCreationParameters
    $p.ExportPolicy = [Security.Cryptography.CngExportPolicies]::None
    $p.KeyUsage = [Security.Cryptography.CngKeyUsages]::Signing
    $p.KeyCreationOptions = [Security.Cryptography.CngKeyCreationOptions]::None
    $p.UIPolicy = New-Object Security.Cryptography.CngUIPolicy(
        [Security.Cryptography.CngUIProtectionLevels]::ForceHighProtection, 'ai.TRI Release', 'Signaturschluessel fuer ai.TRI-Updates')
    $key = [Security.Cryptography.CngKey]::Create([Security.Cryptography.CngAlgorithm]::ECDsaP256, $ReleaseKeyName, $p)
    Write-Host "Schluessel '$ReleaseKeyName' angelegt (nicht exportierbar, mit Kennwort)."
}
try {
    $pub = Get-ReleasePublicKey $key
} finally { $key.Dispose() }
Write-Host "Oeffentlicher Schluessel: $pub"
if ($Show) { exit 0 }

$file = Join-Path $root 'src\Aitri.Core\Updates\release-keys.txt'
$utf8 = New-Object Text.UTF8Encoding($false)
$text = [IO.File]::ReadAllText($file, $utf8)
if ($text -match [regex]::Escape($pub)) {
    Write-Host 'Steht schon in release-keys.txt.'
} else {
    if (-not $text.EndsWith("`n")) { $text += "`r`n" }
    $text += "$pub  # $ReleaseKeyName, $(Get-Date -Format 'yyyy-MM-dd')`r`n"
    [IO.File]::WriteAllText($file, $text, $utf8)
    Write-Host 'In src\Aitri.Core\Updates\release-keys.txt eingetragen - bitte einchecken.'
}
