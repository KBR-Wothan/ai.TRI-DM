# Bildschirmfotos des Hauptfensters (hell/dunkel, deutsch/englisch) ueber das kopflose Rendern - nie eine Bildschirmaufnahme.
#   tools\shots.ps1                 Bilder nach %TEMP%\aitri-shots
#   tools\shots.ps1 -Out <Ordner>   Bilder in diesen Ordner
# Spiegelt wie tools\test.ps1 in einen lokalen Ordner und fuehrt dort nur die ShotTests aus (AITRI_SHOTS = Zielordner).
param([string]$Out = (Join-Path $env:TEMP 'aitri-shots'))

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dst = Join-Path $env:LOCALAPPDATA 'Temp\aitri-build'
New-Item -ItemType Directory -Force -Path $dst | Out-Null
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$Out = (Resolve-Path $Out).Path
Get-ChildItem $Out -Filter 'main-*.png' | Remove-Item

foreach ($d in 'src', 'tests', 'tools') {
    robocopy (Join-Path $root $d) (Join-Path $dst $d) /MIR /XD bin obj /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { Write-Host "robocopy $d fehlgeschlagen ($LASTEXITCODE)"; exit 1 }
}
foreach ($f in 'Directory.Build.props', 'README.md') {
    Copy-Item (Join-Path $root $f) $dst -Force
}

$env:AITRI_SHOTS = $Out
try {
    dotnet test (Join-Path $dst 'tests\ai.TRI.Tests\ai.TRI.Tests.csproj') -c Debug -nologo --filter 'FullyQualifiedName~Aitri.Tests.ShotTests'
    $code = $LASTEXITCODE
} finally { Remove-Item Env:AITRI_SHOTS }
if ($code -ne 0) { exit $code }
Get-ChildItem $Out -Filter 'main-*.png' | ForEach-Object { '{0}  {1:N0} Byte' -f $_.FullName, $_.Length }
