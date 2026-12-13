# Sprachwerkzeug fuer CSS ArchiveManager.
#   tools\lang.ps1            sammelt alle Texte aus src\*.cs nach lang\de.txt (Nummern bleiben stabil) und prueft die Sprachdateien
#   tools\lang.ps1 -List      zeigt zusaetzlich alle Nummern, die in mindestens einer Sprache noch fehlen
# Format der Sprachdateien: "Nummer<TAB>Text" je Zeile, Text in C#-Schreibweise (\n, \", \\).
# lang\skip.txt: Nummern, die nicht uebersetzt werden (technische Zeichenketten), eine je Zeile.
param([switch]$List)

$root = Split-Path -Parent $PSScriptRoot
$langDir = Join-Path $root 'lang'
if (-not (Test-Path $langDir)) { New-Item -ItemType Directory $langDir | Out-Null }
$utf8 = New-Object System.Text.UTF8Encoding($false)

# --- 1. Zeichenketten aus dem Quelltext sammeln (Kommentare, @"..." und Zeichenliterale ueberspringen) ---
$tok = [regex]'(?<c>//[^\n]*)|(?<v>@"(?:[^"]|"")*")|(?<ch>''(?:[^''\\]|\\.)+'')|(?<s>"(?:[^"\\\r\n]|\\.)*")'
$found = New-Object System.Collections.Generic.List[string]
foreach ($f in Get-ChildItem (Join-Path $root 'src') -Filter *.cs | Sort-Object Name) {
    $text = [IO.File]::ReadAllText($f.FullName, [Text.Encoding]::UTF8)
    $cur = $null; $lastEnd = -1
    foreach ($m in $tok.Matches($text)) {
        if (-not $m.Groups['s'].Success) { continue }
        $body = $m.Value.Substring(1, $m.Value.Length - 2)
        # "a" + "b" (nur durch + getrennt) ist zur Laufzeit ein Text
        if ($cur -ne $null -and $text.Substring($lastEnd, $m.Index - $lastEnd) -match '^\s*\+\s*$') { $cur += $body }
        else { if ($cur -ne $null) { $found.Add($cur) }; $cur = $body }
        $lastEnd = $m.Index + $m.Length
    }
    if ($cur -ne $null) { $found.Add($cur) }
}
# nur Texte mit mindestens zwei aufeinanderfolgenden Buchstaben
$seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
$keys = @($found | Where-Object { $_ -match '\p{L}{2}' -and $seen.Add($_) })

# --- 2. lang\de.txt fortschreiben: vorhandene Nummern behalten, neue anhaengen ---
function Read-Lang($file) {
    $d = New-Object 'System.Collections.Generic.SortedDictionary[int,string]'
    if (Test-Path $file) {
        foreach ($line in [IO.File]::ReadAllLines($file, [Text.Encoding]::UTF8)) {
            # Nummer, genau ein Trennzeichen (Tab oder Leerzeichen), dann der Text
            $m = [regex]::Match($line, '^(\d+)[\t ](.*)$')
            if ($m.Success) { $d[[int]$m.Groups[1].Value] = $m.Groups[2].Value }
        }
    }
    return $d
}
$deFile = Join-Path $langDir 'de.txt'
$old = Read-Lang $deFile
$byText = New-Object System.Collections.Hashtable ([StringComparer]::Ordinal); $max = 0
foreach ($k in $old.Keys) { $byText[$old[$k]] = $k; if ($k -gt $max) { $max = $k } }
$out = New-Object System.Collections.Generic.List[string]
$ids = New-Object System.Collections.Generic.List[int]
$new = 0
foreach ($k in $keys) {
    if ($byText.ContainsKey($k)) { $id = $byText[$k] } else { $max++; $id = $max; $new++ }
    $ids.Add($id); $out.Add("$id`t$k")
}
$gone = @($old.Keys | Where-Object { -not $ids.Contains($_) })
[IO.File]::WriteAllLines($deFile, ($out | Sort-Object { [int]($_.Split("`t")[0]) }), $utf8)
"de.txt: $($keys.Count) Texte, $new neu, $($gone.Count) entfallen"

# --- 3. Sprachdateien pruefen ---
$skip = @{}
$skipFile = Join-Path $langDir 'skip.txt'
if (Test-Path $skipFile) { foreach ($l in [IO.File]::ReadAllLines($skipFile)) { $n = 0; if ([int]::TryParse(($l -split '\s')[0], [ref]$n)) { $skip[$n] = $true } } }
$de = Read-Lang $deFile
$ph = [regex]'\{\d\}'
$missingAny = @{}
# seit Version 1.4 nur Deutsch und Englisch (lang\legacy.txt ist keine Sprachdatei, sondern nur fuer alte Ergebnisdateien)
foreach ($code in 'en') {
    $file = Join-Path $langDir "$code.txt"
    $tr = Read-Lang $file
    $missing = @($de.Keys | Where-Object { -not $skip.ContainsKey($_) -and -not $tr.ContainsKey($_) })
    $extra = @($tr.Keys | Where-Object { -not $de.ContainsKey($_) })
    $bad = @()
    foreach ($k in $tr.Keys) {
        if (-not $de.ContainsKey($k)) { continue }
        $a = ($ph.Matches($de[$k]) | ForEach-Object { $_.Value } | Sort-Object -Unique) -join ''
        $b = ($ph.Matches($tr[$k]) | ForEach-Object { $_.Value } | Sort-Object -Unique) -join ''
        if ($a -ne $b) { $bad += $k }
    }
    foreach ($m in $missing) { $missingAny[$m] = $true }
    "{0}: {1} uebersetzt, {2} fehlen, {3} ueberzaehlig, {4} mit falschen Platzhaltern {5}" -f $code, $tr.Count, $missing.Count, $extra.Count, $bad.Count, ($bad -join ',')
    if ($extra.Count -gt 0) { "   ueberzaehlig: " + ($extra -join ',') }
}
if ($List) { foreach ($k in ($missingAny.Keys | Sort-Object)) { "$k`t$($de[$k])" } }
