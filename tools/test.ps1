# Fuehrt die Tests aus einer lokalen Kopie aus (nie direkt vom Netzlaufwerk).
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dst = Join-Path $env:LOCALAPPDATA 'Temp\cssam-build'
New-Item -ItemType Directory -Force -Path $dst | Out-Null

foreach ($d in 'src', 'lang', 'tests', 'tools') {
    # bin/obj der Testprojekte nicht spiegeln und beim Spiegeln nicht loeschen
    robocopy (Join-Path $root $d) (Join-Path $dst $d) /MIR /XD bin obj /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { Write-Host "robocopy $d fehlgeschlagen ($LASTEXITCODE)"; exit 1 }
}
Copy-Item (Join-Path $root 'CSS ArchiveManager.csproj') $dst -Force
Copy-Item (Join-Path $root 'README.md') $dst -Force

Push-Location $dst
try {
    dotnet test tests\ArchiveManager.Tests -c Debug -nologo
    exit $LASTEXITCODE
} finally { Pop-Location }
