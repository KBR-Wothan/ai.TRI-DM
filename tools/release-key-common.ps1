# Gemeinsame Teile von release-key.ps1 und release.ps1 (Signatur der Updates, ECDSA P-256).
$ReleaseKeyName = 'ai.TRI Release 1'

# Der Schluessel aus dem Windows-Schluesselspeicher des Benutzers; $null, wenn es ihn nicht gibt.
function Open-ReleaseKey {
    if (-not [Security.Cryptography.CngKey]::Exists($ReleaseKeyName)) { return $null }
    return [Security.Cryptography.CngKey]::Open($ReleaseKeyName)
}

# Oeffentlicher Teil als Base64 von X||Y (je 32 Bytes) - das Format von release-keys.txt.
# ECCPUBLICBLOB: 4 Bytes Kennung, 4 Bytes Laenge, dann X und Y.
function Get-ReleasePublicKey([Security.Cryptography.CngKey]$key) {
    $blob = $key.Export([Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob)
    if ($blob.Length -ne 72) { throw "Unerwartete Schluessellaenge $($blob.Length)." }
    return [Convert]::ToBase64String($blob, 8, 64)
}

# Signatur ueber Bytes: 64 Bytes r||s (IEEE P1363), SHA-256.
function New-ReleaseSignature([Security.Cryptography.CngKey]$key, [byte[]]$data) {
    $ec = New-Object Security.Cryptography.ECDsaCng($key)
    try {
        $sig = $ec.SignData($data, [Security.Cryptography.HashAlgorithmName]::SHA256)
        if ($sig.Length -ne 64) { throw "Unerwartete Signaturlaenge $($sig.Length)." }
        # Gegenprobe mit dem oeffentlichen Teil allein
        $pubBlob = $key.Export([Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob)
        $pubKey = [Security.Cryptography.CngKey]::Import($pubBlob, [Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob)
        $check = New-Object Security.Cryptography.ECDsaCng($pubKey)
        try {
            if (-not $check.VerifyData($data, $sig, [Security.Cryptography.HashAlgorithmName]::SHA256)) { throw 'Gegenprobe der Signatur fehlgeschlagen.' }
        } finally { $check.Dispose(); $pubKey.Dispose() }
        return $sig
    } finally { $ec.Dispose() }
}
