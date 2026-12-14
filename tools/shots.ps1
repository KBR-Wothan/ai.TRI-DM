# Bildschirmfotos (hell/dunkel, deutsch/englisch) ueber das kopflose Rendern - nie eine Bildschirmaufnahme: Hauptfenster, Betrachter
# (Text, Hex, Bild), Mehrfach-Umbenennen (Konflikte, Muster aus Sprache), Namen aus dem Inhalt, Absenderliste, KI-Einstellungen,
# Rueckfrage vor dem Senden, Rueckgaengig-Verlauf, Rechtsklickmenues, Info, Loeschdialog mit Namen; dazu aus Zwischenstand 3.1:
# Pfadleiste mit Zurueck/Vor/Hoch und Tabs mit x, Filterzeile, Markierung in Akzentfarbe und in Rot, Kopierdialog, endgueltig loeschen
# (Gefahr-Knopf), Einstellungen mit der Gruppe "Anpassen", leere Favoriten, leerer Ordner, Fenster in Mindestbreite; aus Stand 3:
# Belegeingang-Fenster, Job-Fenster (oben, Benennung, KI), Vorautorisierung, Meldung am Infobereich; aus Stand 4: Suchdialog, Suchergebnis
# mit Kopf- und Lueckenzeile, Lueckenliste, flache Ansicht, Vergleichsoptionen, Vergleichsansicht, Vorschau des Angleichens, Gruppe "Suche";
# aus Stand 4.1: Zusammenfassen, Ordner aufraeumen (Startdialog, Vorschau), Fehler erklaeren; aus Stand 5: zip-Tab, Packen, Entpacken,
# Ergebnis der Pruefsummen, eigene Uebersicht und ihr Formular, Planfenster, Einstellungen "KI-Programme (MCP)", MCP-Verlauf.
#   tools\shots.ps1                 Bilder nach %TEMP%\aitri-shots
#   tools\shots.ps1 -Out <Ordner>   Bilder in diesen Ordner
# Spiegelt wie tools\test.ps1 in einen lokalen Ordner (AITRI_BUILD_DIR, sonst %LOCALAPPDATA%\Temp\aitri-build) und fuehrt dort nur die
# ShotTests aus (AITRI_SHOTS = Zielordner).
param([string]$Out = (Join-Path $env:TEMP 'aitri-shots'))

$ErrorActionPreference = 'Stop'
# Namen der Ansichten wie in tests\ai.TRI.Tests\ShotTests.cs; je Ansicht <Name>-<light|dark>-<de|en>.png
$views = 'main', 'viewer-text', 'viewer-hex', 'viewer-image', 'rename', 'rename-content', 'senders', 'ki-settings', 'ki-usage', 'ki-consent', 'undo-history', 'menu-row', 'menu-empty', 'menu-tab', 'info', 'delete-names',
    'pathbar-tabs', 'filter-line', 'mark-accent', 'mark-red', 'copy-dialog', 'delete-danger', 'settings-hub', 'favorites-empty', 'empty-folder', 'narrow-window',
    'inbox', 'job', 'job-naming', 'job-ki', 'preauth', 'notification',
    'search-dialog', 'search-result', 'search-gaps', 'flat-view', 'compare-options', 'compare', 'sync-preview', 'settings-search',
    'ki-summary', 'ki-organize-start', 'ki-organize-preview', 'ki-explain',
    'zip-tab', 'pack-dialog', 'unpack-dialog', 'checksum-result', 'overview-custom', 'overview-editor', 'plan-window', 'mcp-settings', 'mcp-history'
function Get-Shots([string]$dir) {
    foreach ($v in $views) {
        foreach ($theme in 'light', 'dark') { foreach ($lang in 'de', 'en') { Get-Item (Join-Path $dir "$v-$theme-$lang.png") -ErrorAction SilentlyContinue } }
    }
}
$root = Split-Path -Parent $PSScriptRoot
$dst = if ($env:AITRI_BUILD_DIR) { $env:AITRI_BUILD_DIR } else { Join-Path $env:LOCALAPPDATA 'Temp\aitri-build' }
New-Item -ItemType Directory -Force -Path $dst | Out-Null
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$Out = (Resolve-Path $Out).Path
Get-Shots $Out | Remove-Item

# assets\logo: Programmsymbol und Titelleistenzeichen, im csproj von dort verlinkt
foreach ($d in 'src', 'tests', 'tools', 'assets\logo') {
    robocopy (Join-Path $root $d) (Join-Path $dst $d) /MIR /XD bin obj /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { Write-Host "robocopy $d fehlgeschlagen ($LASTEXITCODE)"; exit 1 }
}
foreach ($f in 'Directory.Build.props', 'README.md') {
    Copy-Item (Join-Path $root $f) $dst -Force
}

# die Lueckenliste zeigt "Text erkennen" nur mit Tesseract (wie tools\test.ps1: aus der Kopie)
$env:AITRI_TESSERACT_DIR = Join-Path $dst 'tools\tesseract'
$env:AITRI_SHOTS = $Out
try {
    dotnet test (Join-Path $dst 'tests\ai.TRI.Tests\ai.TRI.Tests.csproj') -c Debug -nologo --filter 'FullyQualifiedName~Aitri.Tests.ShotTests'
    $code = $LASTEXITCODE
} finally { Remove-Item Env:AITRI_SHOTS }
if ($code -ne 0) { exit $code }
Get-Shots $Out | ForEach-Object { '{0}  {1:N0} Byte' -f $_.FullName, $_.Length }
