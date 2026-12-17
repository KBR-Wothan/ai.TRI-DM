# Release-Paket (build.cmd release):
#   1. nur aus dem eingecheckten Stand (git status muss leer sein)
#   2. dotnet publish wie build.cmd, aber ohne Debug-Dateien, deterministisch, Quellpfade neutral (PathMap -> C:\src)
#   3. Lizenzen, Anleitung und Tesseract (tools\tesseract, aus tools\get-tools.ps1) in den Ordner (Links der Anleitung auf Dateien, die nur im Repository liegen, -> GitHub),
#      Debug-Dateien der Fremdbibliotheken (*.pdb) entfernen; jede Datei muss eine eigene sein oder in THIRD-PARTY-NOTICES.md stehen
#   4. jede Datei auf Benutzername, Rechnername, Build-Pfade und UNC-Pfade pruefen - ein Fund bricht ab (ohne Zip)
#   5. Zip publish\ai.TRI-<Version>-win-x64.zip (Ordner ai.TRI, Zeitstempel = Zeit des Commits) und SHA-256
#   6. Manifest publish\ai.TRI-<Version>-win-x64.manifest.json (Version, Name, Groesse, SHA-256 des Zips) mit Signatur (.sig, ECDSA P-256
#      mit dem Schluessel aus tools\release-key.ps1) - die Grundlage der Updates aus dem Programm. Ist noch gar kein Schluessel
#      eingerichtet (release-keys.txt ohne Schluesselzeile und kein lokaler Schluessel), entfaellt das Manifest mit einem Hinweis.
# Liegt das Repository auf einem Laufwerk eines anderen Besitzers (Netzlaufwerk), verlangt git safe.directory: dann mit
# GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0=safe.directory GIT_CONFIG_VALUE_0=<Pfad> aufrufen (die Einstellung bleibt nur fuer diesen Lauf).
$ErrorActionPreference = 'Stop'
# jeder unerwartete Fehler bricht mit Exit 1 ab (sonst meldete build.cmd trotz Fehler Erfolg)
trap {
    Write-Host "RELEASE ABGEBROCHEN: $_"
    exit 1
}
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

function Stop-Release([string]$message) {
    Write-Host "RELEASE ABGEBROCHEN: $message"
    exit 1
}

# --- 1. sauberer Stand ---
$status = git status --porcelain
if ($LASTEXITCODE -ne 0) { Stop-Release 'git status ist nicht moeglich (siehe oben).' }
if ($status) {
    $status | ForEach-Object { Write-Host "  $_" }
    Stop-Release 'Es gibt nicht eingecheckte Aenderungen. Ein Release entsteht nur aus dem eingecheckten Stand.'
}
$commit = git log -1 --format=%H
$commitTime = [DateTimeOffset]::FromUnixTimeSeconds([long](git log -1 --format=%ct))
[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = @($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
if (-not $version) { Stop-Release 'Keine <Version> in Directory.Build.props.' }
Write-Host "Release $version aus Commit $commit"

# --- 2. bauen (frisch: alte Release-Zwischenstaende weg, damit PathMap ueberall wirkt) ---
$out = Join-Path $root 'publish\ai.TRI'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
foreach ($p in Get-ChildItem (Join-Path $root 'src') -Directory) {
    foreach ($d in 'bin\Release', 'obj\Release') {
        $x = Join-Path $p.FullName $d
        if (Test-Path $x) { Remove-Item $x -Recurse -Force }
    }
}
dotnet publish src\ai.TRI -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true `
    -p:DebugType=none -p:DebugSymbols=false -p:Deterministic=true -p:ContinuousIntegrationBuild=true `
    "-p:PathMap=$root=C:\src" -o $out
if ($LASTEXITCODE -ne 0) { Stop-Release 'dotnet publish fehlgeschlagen.' }

# --- 3. Lizenzen, Anleitung; keine Debug-Dateien ---
Get-ChildItem $out -Recurse -Filter *.pdb | Remove-Item
foreach ($f in 'LICENSE', 'THIRD-PARTY-NOTICES.md') { Copy-Item (Join-Path $root $f) $out }
Copy-Item (Join-Path $root 'licenses') (Join-Path $out 'licenses') -Recurse
# Tesseract (Werkzeug fuer den Belegeingang, Fremdbestandteil: tools\tesseract mit tessdata, licenses, VERSION.txt) ins Paket nach
# tools\tesseract. Vor 3b, damit jede Datei dort in THIRD-PARTY-NOTICES.md stehen muss; vor 4, damit sie mitgeprueft wird.
& (Join-Path $root 'tools\get-tools.ps1')
if ($LASTEXITCODE -ne 0) { Stop-Release 'get-tools.ps1 fehlgeschlagen (rclone, restic oder Tesseract fehlt).' }
Copy-Item (Join-Path $root 'tools\tesseract') (Join-Path $out 'tools\tesseract') -Recurse
# rclone (Daten verteilen/Sichern, Kern Aitri.Resilienz; BackupPaths.Rclone: <Programmordner>\tools\rclone.exe), ebenfalls aus get-tools.ps1
Copy-Item (Join-Path $root 'tools\rclone.exe') (Join-Path $out 'tools\rclone.exe')
# restic (verschluesselte Ziele von Sichern, Kern Aitri.Resilienz; BackupPaths.Restic: <Programmordner>\tools\restic.exe), ebenfalls aus get-tools.ps1
Copy-Item (Join-Path $root 'tools\restic.exe') (Join-Path $out 'tools\restic.exe')
# README im Paket: relative Links auf Dateien, die nicht im Paket liegen (docs/...), zeigen auf dieselbe Datei im Repository auf
# GitHub; Links auf mitgelieferte Dateien (LICENSE, THIRD-PARTY-NOTICES.md) bleiben relativ.
$repoUrl = 'https://github.com/KBR-Wothan/ai.TRI-DM/blob/main/'
$utf8 = New-Object Text.UTF8Encoding($false)
$readme = [IO.File]::ReadAllText((Join-Path $root 'README.md'), $utf8)
$readme = [regex]::Replace($readme, '\]\(([^)\s#]+)(#[^)\s]*)?\)', [Text.RegularExpressions.MatchEvaluator] {
    param($m)
    $target = $m.Groups[1].Value
    if ($target -match '^[a-z][a-z0-9+.\-]*:') { return $m.Value }          # https:, mailto: ...
    if (Test-Path (Join-Path $out $target)) { return $m.Value }            # liegt im Paket
    return '](' + $repoUrl + $target + $m.Groups[2].Value + ')'
})
[IO.File]::WriteAllText((Join-Path $out 'README.md'), $readme, $utf8)

# --- 3b. Inhalt: jede Datei ist eine eigene oder steht in THIRD-PARTY-NOTICES.md ---
# Eine neue Fremdbibliothek (auch eine, die ein Paket nebenbei mitbringt) bricht den Bau ab, bis sie dort mit Lizenz eingetragen ist.
$ownFiles = 'ai.TRI.exe', 'ai.TRI.dll', 'Aitri.Core.dll', 'Aitri.Ki.dll', 'Aitri.Documents.dll', 'Aitri.Index.dll', 'Aitri.Mcp.dll', 'Aitri.Platform.Windows.dll', 'Aitri.Resilienz.dll', 'ai.TRI.deps.json',
    'ai.TRI.runtimeconfig.json',
    # Leseprozess (Dokumente werden in einem eigenen Prozess gelesen)
    'aitri-docreader.exe', 'aitri-docreader.dll', 'aitri-docreader.deps.json', 'aitri-docreader.runtimeconfig.json',
    # Hilfsprozess der Updates aus dem Programm (tauscht die Programmdateien aus, startet neu, springt notfalls zurueck)
    'aitri-updater.exe', 'aitri-updater.dll', 'aitri-updater.deps.json', 'aitri-updater.runtimeconfig.json',
    # PDF-Hilfsprozess des Belegeingangs (PDFs werden nur in diesem eigenen Prozess geprueft)
    'Aitri.Pdf.dll', 'aitri-pdftool.exe', 'aitri-pdftool.dll', 'aitri-pdftool.deps.json', 'aitri-pdftool.runtimeconfig.json',
    'LICENSE', 'README.md', 'THIRD-PARTY-NOTICES.md'
$noticesText = [IO.File]::ReadAllText((Join-Path $out 'THIRD-PARTY-NOTICES.md'), $utf8)
$unlisted = @(foreach ($file in Get-ChildItem $out -Recurse -File) {
    $rel = $file.FullName.Substring($out.Length + 1).Replace('\', '/')
    if ($ownFiles -ccontains $rel) { continue }
    # als ganzer Name: "Base.dll" zaehlt nicht als genannt, nur weil "Avalonia.Base.dll" dasteht
    if (-not [regex]::IsMatch($noticesText, '(?<![\w.\-/])' + [regex]::Escape($rel) + '(?![\w.\-])')) { $rel }
})
if ($unlisted.Count -gt 0) {
    $unlisted | ForEach-Object { Write-Host "  NICHT IN THIRD-PARTY-NOTICES.md: $_" }
    Stop-Release "$($unlisted.Count) ausgelieferte Datei(en) sind weder eigene noch in THIRD-PARTY-NOTICES.md genannt (mit Paket und Lizenz eintragen)."
}
Write-Host "Inhalt: $(@(Get-ChildItem $out -Recurse -File).Count) Dateien, alle eigene oder in THIRD-PARTY-NOTICES.md genannt."

# --- 4. Pruefung auf Benutzername, Rechnername, Build- und UNC-Pfade ---
# Jede Datei als Bytes; gesucht wird in UTF-8/ASCII und UTF-16LE, ohne Gross-/Kleinschreibung. Ausgegeben wird nie der Name selbst.
$latin1 = [Text.Encoding]::GetEncoding(28591)
function Get-Variants([string]$text) {
    foreach ($enc in [Text.Encoding]::UTF8, [Text.Encoding]::Unicode) { $latin1.GetString($enc.GetBytes($text)).ToLowerInvariant() }
}
$needles = New-Object System.Collections.Generic.List[object]
function Add-Needle([string]$label, [string]$text) {
    foreach ($v in Get-Variants $text) { $needles.Add([pscustomobject]@{ Label = $label; Text = $v }) }
}
if ($env:USERNAME.Length -lt 3) { Stop-Release 'Der Benutzername ist zu kurz fuer eine sinnvolle Pruefung - bitte von Hand pruefen.' }
Add-Needle 'Benutzername' $env:USERNAME
if ($env:COMPUTERNAME.Length -lt 3) { Stop-Release 'Der Rechnername ist zu kurz fuer eine sinnvolle Pruefung - bitte von Hand pruefen.' }
Add-Needle 'Rechnername' $env:COMPUTERNAME
Add-Needle 'C:\Users\' 'C:\Users\'
Add-Needle 'C:/Users/' 'C:/Users/'
Add-Needle 'Repository-Pfad' $root
Add-Needle 'Repository-Pfad' ($root -replace '\\', '/')
# "V:\" ist nur 3 Zeichen lang und kaeme in grossen Binaerdateien zufaellig vor: gesucht wird ein Pfad, also V:\ oder V:/ mit
# mindestens drei Pfadzeichen dahinter und ohne Buchstaben/Ziffer davor (je Kodierung)
$vPatterns = @(
    [regex]'(?<![a-z0-9])v:[\\/][a-z0-9 _.\-]{3}',
    [regex]'(?<![a-z0-9]\x00)v\x00:\x00[\\/]\x00(?:[a-z0-9 _.\-]\x00){3}'
)
# UNC-Pfad irgendeines Rechners (\\Rechner\Freigabe, z. B. ein Build vom Netzlaufwerk ohne Laufwerksbuchstaben): zwei Backslashes,
# ein Rechnername, ein Backslash, mindestens zwei Zeichen der Freigabe; nicht \\?\ und \\.\ (je Kodierung)
$uncPatterns = @(
    [regex]'(?<![\\a-z0-9])\\\\[a-z0-9][a-z0-9_\-]{0,62}\\[a-z0-9 _.$\-]{2}',
    [regex]'(?<!(?:[\\a-z0-9])\x00)\\\x00\\\x00[a-z0-9]\x00(?:[a-z0-9_\-]\x00){0,62}\\\x00(?:[a-z0-9 _.$\-]\x00){2}'
)
# Beispiel-Freigaben aus der eingebauten Hilfe von rclone (tools\rclone.exe, "rclone mount"): keine echten Rechner, deshalb vor der
# UNC-Pruefung herausgenommen - nur genau diese Texte, Benutzername, Rechnername und Build-Pfade werden weiter ueberall gesucht
$uncExamples = @(foreach ($e in '\\server\share', '\\cloud\remote') { Get-Variants $e })
$files = @(Get-ChildItem $out -Recurse -File)
$hits = 0
foreach ($file in $files) {
    $hay = $latin1.GetString([IO.File]::ReadAllBytes($file.FullName)).ToLowerInvariant()
    $rel = $file.FullName.Substring($out.Length + 1)
    $found = @($needles | Where-Object { $hay.Contains($_.Text) } | ForEach-Object { $_.Label })
    if ($vPatterns | Where-Object { $_.IsMatch($hay) }) { $found += 'V:\' }
    $hayUnc = $hay
    foreach ($e in $uncExamples) { $hayUnc = $hayUnc.Replace($e, '') }
    if ($uncPatterns | Where-Object { $_.IsMatch($hayUnc) }) { $found += 'UNC-Pfad' }
    foreach ($label in ($found | Sort-Object -Unique)) { Write-Host "  FUND: $label in $rel"; $hits++ }
}
if ($hits -gt 0) { Stop-Release "$hits Fund(e) von Benutzername, Rechnername oder Build-Pfaden im Paket." }
Write-Host "Pruefung: $($files.Count) Dateien ohne Benutzername, Rechnername, Build- und UNC-Pfade."

# --- 5. Zip und SHA-256 ---
Add-Type -AssemblyName System.IO.Compression
$zipPath = Join-Path $root "publish\ai.TRI-$version-win-x64.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath }
$stream = [IO.File]::Open($zipPath, [IO.FileMode]::CreateNew)
try {
    $zip = New-Object IO.Compression.ZipArchive($stream, [IO.Compression.ZipArchiveMode]::Create)
    try {
        [string[]]$entries = $files | ForEach-Object { $_.FullName.Substring($out.Length + 1).Replace('\', '/') }
        [Array]::Sort($entries, [StringComparer]::Ordinal)
        foreach ($name in $entries) {
            $entry = $zip.CreateEntry("ai.TRI/$name", [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = $commitTime
            $w = $entry.Open()
            try { $bytes = [IO.File]::ReadAllBytes((Join-Path $out $name)); $w.Write($bytes, 0, $bytes.Length) } finally { $w.Dispose() }
        }
    } finally { $zip.Dispose() }
} finally { $stream.Dispose() }
# SHA-256 ueber .NET: Get-FileHash fehlt in Windows PowerShell, wenn es aus PowerShell 7 heraus gestartet wird (Modulpfad)
$sha = [Security.Cryptography.SHA256]::Create()
$zs = [IO.File]::OpenRead($zipPath)
try { $hash = -join ($sha.ComputeHash($zs) | ForEach-Object { $_.ToString('x2') }) } finally { $zs.Dispose(); $sha.Dispose() }
$zipName = Split-Path $zipPath -Leaf
[IO.File]::WriteAllText("$zipPath.sha256", "$hash  $zipName`n", (New-Object Text.UTF8Encoding($false)))
Write-Host ''
Write-Host "OK: publish\$zipName ($('{0:N0}' -f (Get-Item $zipPath).Length) Byte)"
Write-Host "SHA-256: $hash"

# --- 6. Manifest fuer Updates aus dem Programm, signiert (tools\release-key.ps1) ---
# Das Programm bietet ein Update nur an, wenn die Signatur zu einem Schluessel in src\Aitri.Core\Updates\release-keys.txt passt.
# Noch kein Schluessel eingerichtet (release-keys.txt ohne Schluesselzeile UND kein lokaler Schluessel): Kein Programm kann ein
# Update pruefen, also entsteht das Release ohne Manifest. Steht dagegen ein Schluessel in release-keys.txt, ist das Manifest
# Pflicht: fehlt der lokale Schluessel oder passt er nicht, bricht das Release ab (sonst bekaemen die Nutzer ein Update ohne Pruefung).
. (Join-Path $PSScriptRoot 'release-key-common.ps1')
$keysText = [IO.File]::ReadAllText((Join-Path $root 'src\Aitri.Core\Updates\release-keys.txt'), $utf8)
# Schluesselzeile: jede Zeile, die nach Entfernen des Kommentars (#) nicht leer ist - auch eine ungueltige zaehlt (im Zweifel abbrechen)
$keyLines = @($keysText -split "`n" | ForEach-Object { ($_ -replace '#.*$', '').Trim() } | Where-Object { $_ })
$key = Open-ReleaseKey
if (-not $key -and $keyLines.Count -eq 0) {
    foreach ($old in "publish\ai.TRI-$version-win-x64.manifest.json", "publish\ai.TRI-$version-win-x64.manifest.json.sig") {
        $p = Join-Path $root $old
        if (Test-Path $p) { Remove-Item $p }
    }
    Write-Host ''
    Write-Host 'HINWEIS: kein Signaturschluessel eingerichtet - Release ohne Update-Manifest; Updates aus dem Programm erst nach tools\release-key.ps1'
    Write-Host 'Zum Release hochladen: Zip und .sha256'
    exit 0
}
if (-not $key) { Stop-Release "Kein Signaturschluessel '$ReleaseKeyName', aber release-keys.txt enthaelt einen Schluessel - ohne ihn koennten die Nutzer das Update nicht pruefen (Schluessel wiederherstellen oder tools\release-key.ps1)." }
try {
    $pub = Get-ReleasePublicKey $key
    if ($keysText -notmatch [regex]::Escape($pub)) {
        Stop-Release 'Der Signaturschluessel steht nicht in src\Aitri.Core\Updates\release-keys.txt - die Nutzer koennten das Update nicht pruefen.'
    }
    $size = (Get-Item $zipPath).Length
    $manifest = '{"product":"ai.TRI","rid":"win-x64","version":"' + $version + '","file":"' + $zipName + '","size":' + $size + ',"sha256":"' + $hash + '"}'
    $manifestPath = Join-Path $root "publish\ai.TRI-$version-win-x64.manifest.json"
    [IO.File]::WriteAllText($manifestPath, $manifest, $utf8)
    Write-Host 'Signatur des Manifests (Windows fragt nach dem Kennwort des Schluessels) ...'
    $sig = New-ReleaseSignature $key ([IO.File]::ReadAllBytes($manifestPath))
    [IO.File]::WriteAllText("$manifestPath.sig", [Convert]::ToBase64String($sig) + "`n", $utf8)
} finally { $key.Dispose() }
Write-Host "OK: publish\$(Split-Path $manifestPath -Leaf) und .sig"
Write-Host 'Zum Release hochladen: Zip, .sha256, .manifest.json und .manifest.json.sig'
