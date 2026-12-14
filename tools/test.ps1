# Fuehrt die Tests aus einer lokalen Kopie aus (nie direkt vom Netzlaufwerk).
#   tools\test.ps1              alle Testprojekte unter tests\*.Tests
#   tools\test.ps1 Core         nur Projekte, deren Name den Text enthaelt
param([string]$Filter = '')

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dst = if ($env:AITRI_BUILD_DIR) { $env:AITRI_BUILD_DIR } else { Join-Path $env:LOCALAPPDATA 'Temp\aitri-build' }
# Werkzeuge (Tesseract) zuerst laden bzw. pruefen; ein Fehler dort bricht die Tests ab
& (Join-Path $PSScriptRoot 'get-tools.ps1')
if ($LASTEXITCODE -ne 0) { exit 1 }
New-Item -ItemType Directory -Force -Path $dst | Out-Null

# assets\logo: Programmsymbol und Titelleistenzeichen, im csproj von dort verlinkt
foreach ($d in 'src', 'tests', 'tools', 'docs', 'assets\logo') {
    # bin/obj nicht spiegeln und beim Spiegeln nicht loeschen
    robocopy (Join-Path $root $d) (Join-Path $dst $d) /MIR /XD bin obj /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { Write-Host "robocopy $d fehlgeschlagen ($LASTEXITCODE)"; exit 1 }
}
foreach ($f in 'Directory.Build.props', 'README.md') {
    Copy-Item (Join-Path $root $f) $dst -Force
}

# die Tests finden Tesseract in der Kopie (ToolPaths: AITRI_TESSERACT_DIR hat Vorrang)
$env:AITRI_TESSERACT_DIR = Join-Path $dst 'tools\tesseract'

Push-Location $dst
$failed = 0
try {
    foreach ($p in Get-ChildItem (Join-Path $dst 'tests') -Directory -Filter '*.Tests' | Where-Object { $_.Name -like "*$Filter*" } | Sort-Object Name) {
        # Testprojekt ohne Testklassen (noch leer): xUnit v3 hat dann keinen Einstiegspunkt, also auslassen
        if (-not (Get-ChildItem $p.FullName -Filter *.cs -Recurse | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' })) { Write-Host "$($p.Name): keine Tests, uebersprungen"; continue }
        dotnet test (Join-Path $p.FullName ($p.Name + '.csproj')) -c Debug -nologo
        if ($LASTEXITCODE -ne 0) { $failed = $LASTEXITCODE }
    }
} finally { Pop-Location }
exit $failed
