# Abkürzungsliste und Ideenspeicher – Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Die Abkürzungsliste wird im Programm gepflegt (zentral und direkt aus den Umbenennungs-Vorschlägen), samt der Wörter, die beim Kürzen ersatzlos wegfallen dürfen; die KI-Rückfrage wird einstellbar, und ein Ideenspeicher schlägt aus allen eingelesenen Ordnern lohnende Abkürzungen vor.

**Architecture:** Neue Klasse `Abbr` (src/Abbr.cs) verwaltet die Liste in der ini und ersetzt `Rules.LoadAbbr`; neue Fenster in src/AbbrForm.cs. Das Vorschlagsfenster bekommt eine Neuberechnung über einen vom Aufrufer gelieferten Plan. Schritt 2 ergänzt `WordStats` (src/Words.cs), das bei jedem Speichern einer Befundliste die Wörter zählt. Getestet wird wie im Projekt üblich über die exe selbst: neue Selbsttests `--cli selftest <Bereich>` (Exit-Code = Anzahl Fehler) und Bildschirmfotos `--shot`.

**Tech Stack:** .NET 10 WinForms, C# (latest), offizielles Anthropic-SDK (vorhanden), keine neuen Pakete.

**Spec:** `docs/superpowers/specs/2026-12-08-abkuerzungen-im-programm-design.md`

## Global Constraints

- Quelltext nur in `src\*.cs` (wird von der csproj automatisch erfasst); keine neuen NuGet-Pakete.
- Alle sichtbaren Texte deutsch im Quelltext über `L.T`/`L.F`. Nach jeder Task: `tools\lang.ps1` ausführen, jede neue Nummer in `lang\en.txt` übersetzen, technische Zeichenketten (Schlüsselnamen, Testmodi, Dateinamen) in `lang\skip.txt`. Endstand jeder Task: „en: … 0 fehlen, 0 ueberzaehlig“.
- Die exe nie vom Netzlaufwerk starten; getestet wird eine Kopie unter `$env:TEMP\cssam-test\app`. Keine Bildschirmaufnahme mit CopyFromScreen – nur die vorhandene `SaveShot`.
- ini-Schlüssel genau so: `Abkuerzungen`, `AbkuerzungenAus`, `AbkuerzungenIdeen`, `AbkuerzungenGespeichert`, `KIRueckfrage`.
- Rückfrage vor dem Senden an Claude ab Werk **an** (`KIRueckfrage` fehlt = an).
- Wörter zum Weglassen = Eintrag mit leerer Kurzform (Art „weglassen“). Sie greifen nur beim Kürzen zu langer Namen, im bisherigen Füllwort-Schritt (nach den Wörtern aus dem Ordnernamen), nur als ganze Wörter und nur, wenn der Name danach noch mindestens 6 Zeichen hat. Ab Werk die 18 bisherigen Füllwörter.
- Alte Datei heißt nach der Übernahme `abkuerzungen (übernommen).txt`; Übernahme nur, wenn `AbkuerzungenGespeichert` fehlt; kein Umbenennen, solange `Settings.ReadOnly` gilt.
- Ideenspeicher: Wörter ab 8 Buchstaben, reine Zahlen und Datumsangaben nicht; je Name und Wort einmal; Groß-/Kleinschreibung egal; Sortierung „davon zu lang“ absteigend, dann „Namen“ absteigend.
- Überlappung: Nur der größere Ordner zählt; ein neu eingelesener Unterordner eines gezählten Ordners ändert nichts. Präfixvergleich immer mit abschließendem `\`.
- Zähldaten und Entscheidungen des Ideenspeichers unter `%LOCALAPPDATA%\CSS ArchiveManager\Woerter` (überschreibbar durch Umgebungsvariable `CSSAM_DATA` für Tests); nie in den Programmordner, nie ins Repo.
- Version: Schritt 1 endet mit `<Version>1.6.0</Version>`, Schritt 2 mit `1.6.1` (nur in der csproj).
- Commit-Nachrichten per Datei/Heredoc, letzte Zeile `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Nie ini, CSV oder Nutzerdaten committen.

## Werkzeuge (in jeder Task gleich)

Bauen:
```powershell
$env:Path = [Environment]::GetEnvironmentVariable("Path","Machine") + ";" + [Environment]::GetEnvironmentVariable("Path","User")
dotnet publish "CSS ArchiveManager.csproj" -c Release -o publish
```
Testkopie und Selbsttest (`<bereich>` z. B. `abbr`):
```powershell
$T = "$env:TEMP\cssam-test"; New-Item -ItemType Directory -Force "$T\app" | Out-Null
Copy-Item "publish\CSS ArchiveManager.exe" "$T\app\" -Force
$p = Start-Process "$T\app\CSS ArchiveManager.exe" -ArgumentList @("--cli","selftest","<bereich>","csv=`"$T\<bereich>.txt`"") -PassThru -Wait
"Fehler: $($p.ExitCode)"; Get-Content "$T\<bereich>.txt"
```
Erwartet bei Erfolg: `Fehler: 0`, Datei enthält nur `OK`-Zeilen.

## Review Focus

1. **Selbst gepflegte alte Datei mit Ausreißern** (BOM, Kommentare, Zeilen ohne `=`, Kurzform nicht kürzer, doppelte Langform): Die Übernahme behält alle gültigen Zeilen (bei Doppelten die erste) und lässt die übrigen still weg – Test in Task 1.
2. **Alle Einträge gelöscht:** Nach dem Speichern und Neustart bleibt die Liste leer und füllt sich nicht wieder mit den Abkürzungen ab Werk – Test in Task 1.
3. **Sonderzeichen in Lang- oder Kurzform** (`C++ Projekt`, `$1`, Klammern): Ersetzt wird wörtlich, kein Regex-Effekt – Test in Task 1.
4. **Neuberechnung bei gefilterter Liste, von Hand geänderten und abgehakten Zeilen:** Alle Vorschläge (nicht nur die angezeigten) werden neu berechnet; Handänderungen, Häkchen und Handzeilen, die in der neuen Planung fehlen, bleiben – Test in Task 4.
5. **Ordnernamen mit gemeinsamem Anfang** (`…\Kunde` und `…\Kunden`): Gelten nicht als überlappend – Test in Task 6.

---

## Schritt 1 – Abkürzungsliste (Version 1.6.0)

### Task 1: Liste in der ini, Übernahme der alten Datei, Selbsttest-Rahmen

**Files:**
- Create: `src/Abbr.cs`, `src/SelfTest.cs`
- Modify: `src/Rules.cs:251` (`Fillers` entfällt), `:335-393` (`ShortenCore`: Einträge mit leerer Kurzform im Füllwort-Schritt statt im Abkürzungsschritt), `:395-457` (Tabelle ab Werk bekommt die 18 Füllwörter als `Wort=`, `LoadAbbr` entfällt), `src/Program.cs:15` und `:114`, `src/MainForm.cs:85,529,1876,2323,2525` (Feld `abbr` entfällt, überall `Abbr.Active()` zum Zeitpunkt der Planung), `.gitignore`
- Test: `src/SelfTest.cs` Bereich `abbr`

**Interfaces:**
- Produces:
  - `enum AbbrSource { Factory, FactoryChanged, Own, Idea }`
  - `sealed class AbbrEntry { string Long; string Short; bool On = true; AbbrSource Source; bool Omit => Short.Length == 0; int Saves => Long.Length - Short.Length; }`
  - `static class Abbr`: `List<AbbrEntry> Defaults()` (35 abkürzen + 18 weglassen), `void Init(string exeDir)`, `List<AbbrEntry> Load()`, `void Save(List<AbbrEntry> list)`, `List<KeyValuePair<string,string>> Active()` (eingeschaltete beider Arten, weglassen mit leerem Wert, längste Langform zuerst, bei gleicher Länge Listenreihenfolge), `string Check(List<AbbrEntry> list, AbbrEntry e)` (null = gültig, sonst übersetzte Meldung), `List<AbbrEntry> ParseText(string text)`, `string ToText(List<AbbrEntry> list)` (nur eingeschaltete), `void Import(List<AbbrEntry> list, List<AbbrEntry> incoming, out int added, out int changed)`, `int RestoreDefaults(List<AbbrEntry> list)`
  - `static class SelfTest`: `int Run(string area, string outFile)`; Hilfen `Check(bool ok, string what)`; jeder Bereich setzt zuerst `L.Init("de")` und `Settings.Load(<eigener Temp-Ordner>)`.
  - `Rules.DefaultAbbr` wird `internal`.

- [ ] **Step 1: Selbsttest-Rahmen und Bereich `abbr` schreiben** (`SelfTest.Run` schreibt je Prüfung `OK <was>` oder `FEHLER <was>` in outFile, Rückgabe = Anzahl FEHLER; `Program.Cli`: `if (fn == "selftest") return SelfTest.Run(a[2], csv);` vor `keycheck`). Prüfungen:
  - `Abbr.Defaults().Count == 53`, davon 18 mit `Omit` (u. a. `der`, `für`, `of`), enthält `Zusammenfassung → Zsfg`.
  - Ohne ini-Liste und ohne Datei: `Init(tmp)` → 53 Einträge, alle `Factory`, `AbkuerzungenGespeichert` gesetzt.
  - Neuer tmp mit `abkuerzungen.txt` (UTF-8 mit BOM): `# Kommentar`, `Zusammenfassung=Zsfg`, `Wirtschaftsprüfung=WP`, `kaputt ohne Gleich`, `Lang=Länger`, `wirtschaftsprüfung=WPG`, `C++ Projekt=CPP`, `Kostenstelle=$1`, `GmbH=` → `Init(tmp)`: genau 23 Einträge (5 aus der Datei + 18 weglassen ab Werk); `Zusammenfassung` ist `Factory`, `Wirtschaftsprüfung=WP` ist `Own`, `GmbH` ist `Own` mit `Omit`; Datei heißt jetzt `abkuerzungen (übernommen).txt`, `abkuerzungen.txt` fehlt.
  - Nach `Save` und `Settings.Load(tmp)` ist `GmbH` weiterhin `Omit`, `der` weiterhin `Factory`.
  - Weglassen nur beim Kürzen und nie unter 6 Zeichen (mit `Active()` der Liste ab Werk plus `GmbH=`, `hard = false`): `Shorten("GmbH Akte", 40, …)` == `GmbH Akte`; `Shorten("Angebot der Firma GmbH Nord", 20, …)` enthält kein `GmbH`, das Protokoll nennt `Füllwort weggelassen: GmbH`; `Shorten("Ab und Zu", 4, …)` == `Ab und Zu`; `Shorten("Order Wanderer Liste", 10, …)` == `Order Wanderer Liste` (nur ganze Wörter).
  - Danach neue `abkuerzungen.txt` anlegen, `Settings.Load(tmp); Abbr.Init(tmp)` → wird nicht übernommen, Datei bleibt.
  - `Save(new List<AbbrEntry>())`, `Settings.Load(tmp)` → `Load().Count == 0`.
  - `Check`: `Projekt/Proj` gültig; `Projekt/Projekte`, `A/B → x`, `x=y → x`, doppelte `Zusammenfassung` (andere Schreibweise) ungültig; `GmbH → ""` gültig.
  - `ParseText(ToText(list))` ergibt dieselben Lang-/Kurzformen.
  - `Import`: Liste `{A=1}`, eingehend `{A=2, B=3}` → added 1, changed 1, `A` hat Kurzform `2`.
  - `RestoreDefaults` nach Löschen von `Projekt`, Ändern `Rechnung→Rechn`, Ausschalten `Bericht`, Löschen von `und` → Rückgabe 4; danach 53 `Factory`-Einträge mit Original-Kurzformen, alle an.
  - `Rules.Shorten("Kosten C++ Projekt Übersicht", 20, "", Active-Liste mit `C++ Projekt=CPP`, true)` enthält `CPP`; mit `Kostenstelle=$1` wird aus `Kostenstelle Nord Süd West Ost` ein Name mit `$1`.
- [ ] **Step 2: Bauen schlägt fehl** (Abbr fehlt) – erwartet: Compilerfehler `Abbr` nicht gefunden.
- [ ] **Step 3: `src/Abbr.cs` umsetzen.** ini-Format: `Abkuerzungen` = Einträge `Langform=Kurzform`, getrennt durch `|`; `AbkuerzungenAus` und `AbkuerzungenIdeen` = Langformen, getrennt durch `|`; `AbkuerzungenGespeichert=1`. `Factory`/`FactoryChanged` ergibt sich beim Laden aus dem Vergleich mit `Defaults()` (Langform ohne Groß-/Kleinschreibung, Kurzform genau). `Init` ruft `Program.Main` direkt nach `Settings.Load` auf (für GUI und CLI); bei der Übernahme der alten Datei kommen die 18 weglassen-Einträge ab Werk dazu, sofern ihre Langform nicht schon in der Datei steht. `Rules.LoadAbbr` und `Rules.Fillers` entfernen, alle Aufrufer auf `Abbr.Active()` umstellen. In `ShortenCore` überspringt die Abkürzungsschleife Einträge mit leerem Wert; der Füllwort-Schritt läuft über genau diese Einträge (gleiche Regeln wie bisher: ganze Wörter, Ergebnis mindestens 6 Zeichen, Protokoll `Füllwort weggelassen: {0}`). Die Signaturen von `Rules.Shorten` bleiben.
- [ ] **Step 4: Selbsttest `abbr`** (Werkzeuge) – erwartet `Fehler: 0`. Zusätzlich `--cli names <Testordner mit langen Namen> maxname=40 plan=1 csv=…` liefert wie vor der Änderung Abkürzungen (z. B. `Zsfg`).
- [ ] **Step 5: Repo:** `git rm --cached abkuerzungen.txt`; `abkuerzungen*.txt` in `.gitignore` (Abschnitt „Einstellungen und Laufzeitdaten“). lang.ps1, Übersetzungen, Commit.

### Task 2: KI bekommt die Liste, Rückfrage ist einstellbar

**Files:**
- Modify: `src/Ai.cs:140-150` (Anweisung), `:173-200` (`Shorten`), `src/MainForm.cs:1876-1900` (Rückfrage), `src/Dialogs.cs:111-150` (Gruppe KI) und `:360-380` (`Apply`), `src/Program.cs:157` (Aufruf)
- Test: `src/SelfTest.cs` Bereich `ai`

**Interfaces:**
- Consumes: `Abbr.Active()`
- Produces: `Claude.AskFirst` (bool, liest `KIRueckfrage`, Vorgabe true); `Claude.Shorten(AiNames ai, string noteLanguage, List<KeyValuePair<string,string>> abbr, Progress p)`; `internal static string Claude.ShortenInput(IEnumerable<AiNames.Item> items, string noteLanguage, List<KeyValuePair<string,string>> abbr)`.

- [ ] **Step 1: Bereich `ai` schreiben:** `ShortenInput` mit Liste `{Zusammenfassung=Zsfg, GmbH=""}` erzeugt JSON mit `"abbreviations":[{"long":"Zusammenfassung","short":"Zsfg"},{"long":"GmbH","short":""}]`; mit leerer Liste fehlt `abbreviations`; `Claude.AskFirst` ist true ohne Schlüssel, false nach `Settings.Set("KIRueckfrage", false)`; die Anweisung enthält das Wort `abbreviations`.
- [ ] **Step 2: Bauen schlägt fehl** – erwartet: `ShortenInput`/`AskFirst` fehlen.
- [ ] **Step 3: Umsetzen.** Anweisung bekommt genau eine Zeile: `- If "abbreviations" are given, use exactly these short forms for these words wherever they occur; an empty short form means the word may be dropped.` Zahnrad, Gruppe „KI-Kürzung (Claude)“: Ankreuzfeld „Vor dem Senden an Claude nachfragen“ (Hinweis: „An: Vor jeder Übertragung an Claude fragt das Programm nach. Aus: Es sendet ohne Rückfrage und nennt in der Statuszeile, was gesendet wurde. Gilt für alle, die das Programm aus diesem Ordner starten.“), gespeichert in `Apply`. Rückfrage in MainForm nur bei `AskFirst`; sonst direkt senden und danach Statuszeile `L.F("{0} Namen an Claude gesendet (ohne Rückfrage, einstellbar unter dem Zahnrad).", n)`. Rückfragetext ergänzt „sowie die eingeschalteten Abkürzungen“.
- [ ] **Step 4: Selbsttest `ai`** – `Fehler: 0`. Bildschirmfoto `--shot <Ordner> <png> de settings`: Ankreuzfeld sichtbar und angehakt.
- [ ] **Step 5:** lang.ps1, Übersetzungen, Commit.

### Task 3: Fenster „Abkürzungen“ und seine Zugänge

**Files:**
- Create: `src/AbbrForm.cs` (Klasse `AbbrForm`)
- Modify: `src/Dialogs.cs` (neue Gruppe „Abkürzungen“ nach „Vorgaben“), `src/MainForm.cs:1204-1220` (Link „Abkürzungen…“ in ③, sichtbar bei `Fn.Names`/`Fn.Paths`), `src/MainForm.cs` Testmodus-Verteiler (neue Modi `abbr`, `abbr-try`)

**Interfaces:**
- Consumes: alle `Abbr`-Methoden aus Task 1; `Rules.Shorten(..., ShortenLog)`.
- Produces: `AbbrForm(int maxName)` (arbeitet auf einer Kopie von `Abbr.Load()`, „Speichern“ → `Abbr.Save`, `DialogResult.OK`); `bool AbbrForm.Saved`; Testhilfen `internal void TestTry(string name, int max)`, `internal string Dump()` (Zeilenzahl, Ausprobieren-Ergebnis). Die Registerkarten heißen „Liste“ und (ab Task 8) „Ideen“.

- [ ] **Step 1: Testmodus schreiben:** `abbr` öffnet `AbbrForm(numName.Value)` und fotografiert; `abbr-try` ruft vorher `TestTry("Zusammenfassung der Besprechung mit der Geschäftsführung", 20)` und schreibt `Dump()` nach `<png>.txt`.
- [ ] **Step 2: Bauen schlägt fehl** – `AbbrForm` fehlt.
- [ ] **Step 3: Fenster umsetzen** wie in der Spec (Spalten An, Art als Auswahl „abkürzen“/„weglassen“ – „weglassen“ leert und sperrt die Kurzform, „abkürzen“ mit leerer Kurzform wird beim Speichern als ungültig markiert –, Langform, Kurzform, spart, Herkunft mit Texten „ab Werk“, „ab Werk, geändert“, „eigene“, „aus Ideenspeicher“; Suchfeld; Neu, Löschen, Importieren…, Exportieren… (Textdatei, UTF-8 mit BOM); Ausprobieren mit Längenfeld; „Abkürzungen ab Werk wiederherstellen“ mit Rückfrage; Speichern prüft alle Zeilen mit `Abbr.Check` und markiert ungültige). Import meldet `L.F("{0} neu, {1} geändert.", added, changed)`. Zahnrad-Gruppe zeigt `L.F("{0} Abkürzungen und {1} Wörter zum Weglassen eingeschaltet", a, o)` und „Bearbeiten…“.
- [ ] **Step 4: Prüfen:** `abbr-try` → `<png>.txt` enthält `53` Zeilen und `Zsfg Bespr mit GF` („der“ fällt über den Eintrag „weglassen · ab Werk“ weg); Bilder `abbr` (de, en) ansehen; `settings` zeigt die neue Gruppe; `fn:Names` zeigt den Link.
- [ ] **Step 5:** lang.ps1, Übersetzungen, Commit.

### Task 4: Abkürzung anlegen im Vorschlagsfenster, Neuberechnung

**Files:**
- Modify: `src/Ui.cs:674-860` (`ProposalForm`), `src/AbbrForm.cs` (neue Klasse `AbbrAddForm`), `src/MainForm.cs:1945` (`ShowRenameProposals` bekommt `Func<List<Proposal>> replan`), `:2523-2560` (`RenameSelected` bekommt optional `replan`, nur beim Aufruf „Dateinamen kürzen“), Testmodus `proposals` (Zusätze `+abbr` und `+omit`)
- Test: `src/SelfTest.cs` Bereich `merge`

**Interfaces:**
- Consumes: `Abbr.Load/Save/Check`, `AbbrForm` (Task 3), `Proposal.Origin/Suggested/SuggestedOrigin` (vorhanden).
- Produces: `Func<List<Proposal>> ProposalForm.Replan` (null = kein Menüpunkt, kein Knopf); `internal static List<Proposal> ProposalForm.Merge(List<Proposal> old, List<Proposal> fresh)`; `internal void ProposalForm.TestAddAbbr(string word, string shortForm)`; `AbbrAddForm(Proposal p, List<Proposal> all)`; `internal static List<string> AbbrAddForm.Words(string name, bool isDir)`; `internal static int AbbrAddForm.Affected(string word, List<Proposal> all, Proposal except)`.

- [ ] **Step 1: Bereich `merge` schreiben** (Schlüssel einer Zeile = `Dir` + `\` + `OldName`):
  - alt: A (Von Hand, `Hand.txt`, an), B (Regeln, aus), C (Abgeschnitten, an), E (Von Hand, fehlt in neu); neu: A (`a2`), B (`b2`, an), C (`c2`, Regeln), D (neu) → Ergebnis 5 Zeilen; A = `Hand.txt` und Von Hand; B aus; C = `c2`, Regeln, an; D vorhanden; E unverändert vorhanden.
  - neue Zeile mit `NewName == OldName` → aus, auch wenn sie vorher an war.
  - `Words("Protokoll Abteilungsbesprechung Lagerverwaltung 2024.pdf", false)` = `Abteilungsbesprechung, Lagerverwaltung, Protokoll`.
  - `Affected("Protokoll", alle, except)` zählt nur ganze Wörter, ohne Groß-/Kleinschreibung, ohne die eigene Zeile.
- [ ] **Step 2: Bauen schlägt fehl** – `Merge`/`AbbrAddForm` fehlen.
- [ ] **Step 3: Umsetzen.** Neuberechnung: `grid.EndEdit()`, `Replan()` mit Wartecursor, `Merge` auf die **ganze** Liste (nicht nur die gefilterte Ansicht), Ergebnis in die vorhandene Liste zurückschreiben (`Clear` + `AddRange`, damit der Aufrufer dieselbe Liste ausführt), Filter und Zähler neu anwenden. Rechtsklick-Menü „Abkürzung anlegen…“ (`AbbrAddForm`: Auswahlfeld aus `Words`, eintippbar; Wahl „abkürzen“/„weglassen“; Feld Kurzform, bei „weglassen“ leer und gesperrt; Anzeige `L.F("spart {0} Zeichen · betrifft {1} weitere Vorschläge", …)`; „Anlegen“ prüft mit `Abbr.Check`, fügt als `Own` hinzu, `Abbr.Save`) und Knopf „Abkürzungen…“ (öffnet `AbbrForm`; neu berechnet wird nur bei `Saved`). In MainForm liefert `replan` die Planung mit `Abbr.Active()` zum Aufrufzeitpunkt und dem vorhandenen `AiNames` mit `Collecting = false` (bei abgelehnter KI: null) – nie ein neuer Abruf. Bei „Repariere Namen“ und Verweisen bleibt `Replan` null.
- [ ] **Step 4: Prüfen:** Selbsttest `merge` → `Fehler: 0`. `--shot <t17-Ordner> <png> de proposals:40+abbr`: Testmodus setzt nach der Handänderung den Filter „Pfad/Name enthält“ auf `Sehr langer` (Zeile „Protokoll …“ ist dann nicht sichtbar) und legt `Lagerverwaltung → LV` per `TestAddAbbr` an; `<png>.txt` zeigt bei „Protokoll …“ einen Namen mit `LV` und Herkunft Regeln oder KI, die Handzeile bleibt `Von Hand gekürzt.txt`; Bild zeigt Knopf „Abkürzungen…“. Zweiter Lauf mit `proposals:40+omit`: legt `Abteilungsbesprechung` per `TestAddAbbr(…, "")` als „weglassen“ an; in `<png>.txt` fehlt das Wort bei „Protokoll …“, Herkunft nennt `Füllwort weggelassen: Abteilungsbesprechung`.
- [ ] **Step 5:** lang.ps1, Übersetzungen, Commit.

### Task 5: Texte, Version 1.6.0, Auslieferung Schritt 1

**Files:** `src/Dialogs.cs` (Info-Fenster: Abkürzungsliste mit Wörtern zum Weglassen und Rückfrage-Einstellung, KI-Absatz „nach Rückfrage“ → „je nach Einstellung mit Rückfrage“), `src/MainForm.cs:395-398` (Hinweis „Mit KI kürzen“: Rückfrage je nach Einstellung; gesendet werden zusätzlich die eingeschalteten Abkürzungen), `README.md` (Abschnitt „Abkürzungen“, KI-Absatz entsprechend), `CSS ArchiveManager.csproj` (1.6.0)

- [ ] **Step 1:** Texte ändern, lang.ps1, Übersetzungen (en vollständig).
- [ ] **Step 2:** Alle Selbsttests (`abbr`, `ai`, `merge`) → je `Fehler: 0`; Bildschirmfotos `info`, `abbr`, `proposals:40` (de, en) ansehen.
- [ ] **Step 3:** Commit, Push, exe in den Projektordner kopieren (gesperrt → dem User den Copy-Item-Befehl geben).

## Schritt 2 – Ideenspeicher (Version 1.6.1)

### Task 6: Wörter zählen, je Ordner speichern, Überlappung

**Files:**
- Create: `src/Words.cs`
- Modify: `src/Cache.cs:29-56` (`Folder()` nutzt `AppPaths.Data`; `FileFor` → `internal static string Hash(string root)`), `:59-110` (nach erfolgreichem Speichern `WordStats.Update(o.Root, sc)`), `src/Program.cs` (CLI-Funktion `wordcount <Ordner>`: einlesen und `WordStats.Update`)
- Test: `src/SelfTest.cs` Bereich `words` (setzt `CSSAM_DATA` auf einen eigenen Temp-Ordner, bevor `AppPaths.Data` gelesen wird)

**Interfaces:**
- Produces:
  - `static class AppPaths { string Data { get; } }` (Vorgabe `%LOCALAPPDATA%\CSS ArchiveManager`, sonst `CSSAM_DATA`)
  - `enum IdeaOrigin { None, Manual, Ai }`; `sealed class Idea { string Word; int Names, TooLong; string Draft; IdeaOrigin Origin; bool Rejected; }`; `sealed class FolderInfo { string Root; DateTime Time; int Names; }`
  - `static class WordStats`: `List<string> Tokens(string name, bool isDir)`, `Dictionary<string, Idea> Count(IEnumerable<MetaIndex.Entry> entries, IEnumerable<Rec> recs)`, `void Update(string root, Scanner sc)`, `void Remove(string root)`, `List<FolderInfo> Folders()`, `void FillFromCaches()`, `List<Idea> Ideas(List<AbbrEntry> list, bool showRejected)`, `void Reject(string word, bool on)`, `void SetDraft(string word, string draft, IdeaOrigin origin)`, `void Reload()`
  - `ScanCache.Roots()`: Wurzeln aller gespeicherten Befundlisten (liest nur den Kopf jeder Datei).
- Ablage: `AppPaths.Data\Woerter\<Hash>.words` (je Ordner: Wurzel, Zeit, Anzahl Namen, Zeilen `Wort TAB Namen TAB zu lang`), `AppPaths.Data\Woerter\entscheidungen.txt` (Wort, verworfen, Entwurf, Herkunft). Schreiben unterbleibt bei `Settings.ReadOnly`, Lesen nie. Alle Zugriffe unter einer Sperre (`ScanCache.Save` läuft im Hintergrund).

- [ ] **Step 1: Bereich `words` schreiben:**
  - `Tokens("Lohnsteuerbescheinigung 2024-02-21 Müller Beitragsrechnung.pdf", false)` = `Lohnsteuerbescheinigung, Beitragsrechnung`; `Tokens("Rechnungen rechnungen RECHNUNGEN.txt", false)` = 1 Wort; Zahlen wie `20240221` nie.
  - `Count`: drei Namen, Wort W in Name 1 zweimal und in Name 2 einmal, Name 1 als `P.LongName` gemeldet → W: Names 2, TooLong 1.
  - `Update(R)` zweimal mit denselben Daten → Werte gleich (nicht verdoppelt).
  - Überlappung: `…\Kunde` und `…\Kunden` → beide in `Folders()`; danach `…\Kunde\Sub` → keine Änderung (2 Ordner); danach `…` (Elternordner beider) → 1 Ordner.
  - `Remove(root)` → Wörter nur dieses Ordners verschwinden aus `Ideas`.
  - `Reject` und `SetDraft` überstehen `Reload()`; `Ideas(list, false)` ohne verworfene und ohne Langformen der Liste (ohne Groß-/Kleinschreibung); `Ideas(list, true)` mit verworfenen (`Rejected = true`); Reihenfolge TooLong absteigend, dann Names absteigend.
  - Ende zu Ende: Testordner mit langen Namen anlegen, `Scanner` laufen lassen, `ScanCache.Save` → Wörter erscheinen ohne weiteren Aufruf; Wortdateien löschen, `FillFromCaches()` → wieder da.
  - 200.000 erzeugte Einträge: `Count` unter 3 Sekunden (Stoppuhr).
- [ ] **Step 2: Bauen schlägt fehl** – `WordStats` fehlt.
- [ ] **Step 3: `src/Words.cs` umsetzen; Haken in `ScanCache.Save`.** „zu lang“ = Name eines Eintrags, der in `sc.Recs` mit `P.LongName` oder `P.LongPath` gemeldet ist (nur dieser Name selbst, nicht die Ordner darüber); „Datumsangaben“ = Wörter aus Ziffern und Trennzeichen; Wortgrenzen wie `Rules` (`[^\p{L}\p{N}]`); angezeigt wird die häufigste Schreibweise. `FillFromCaches` läuft beim ersten Öffnen der Ideen nur für Wurzeln ohne Wortdatei.
- [ ] **Step 4: Selbsttest `words`** → `Fehler: 0`.
- [ ] **Step 5:** lang.ps1, Übersetzungen, Commit.

### Task 7: KI-Vorschläge für Wörter

**Files:** Modify `src/Ai.cs` (eigene Anweisung und eigenes Schema für Wörter); Test `src/SelfTest.cs` Bereich `ai` (erweitern)

**Interfaces:**
- Consumes: `Abbr.Active()`, `Abbr.Check`, `Claude.Key()`, `Claude.Model`
- Produces: `internal static string Claude.SuggestInput(IEnumerable<string> words, List<KeyValuePair<string,string>> abbr, string noteLanguage)`; `internal static Dictionary<string, KeyValuePair<string,string>> Claude.ParseSuggestions(string json, ICollection<string> words, List<AbbrEntry> list)` (Wort → Kurzform, Notiz; nur gültige nach `Abbr.Check`); `static string Claude.SuggestAbbr(List<string> words, string noteLanguage, Progress p, out Dictionary<string, KeyValuePair<string,string>> result)` (null = Erfolg, sonst Meldung; Pakete wie beim Kürzen).

- [ ] **Step 1: Tests:** `SuggestInput` enthält `"words"` und `"abbreviations"`; `ParseSuggestions` mit Antwort für `Lohnsteuerbescheinigung → LStB` (gültig), `Beitragsrechnung → Beitragsrechnungen` (länger, verworfen), `Fremdwort → X` (nicht angefragt, verworfen), `Vertragsunterlagen → V/U` (verbotenes Zeichen, verworfen) → genau 1 Ergebnis.
- [ ] **Step 2: Bauen schlägt fehl.**
- [ ] **Step 3: Umsetzen.** Anweisung (englisch, fest): kurze, allgemein verständliche Abkürzung in der Sprache des Worts, vorhandene Abkürzungen als Vorbild für den Stil, Notiz höchstens 60 Zeichen in `note_language`; Schema `{items:[{word, short, note}]}`. Ein echter Abruf ist ohne Schlüssel nicht testbar – im Abschluss so benennen.
- [ ] **Step 4: Selbsttest `ai`** → `Fehler: 0`.
- [ ] **Step 5:** lang.ps1, Übersetzungen, Commit.

### Task 8: Registerkarte „Ideen“, „Gezählte Ordner…“, Auslieferung Schritt 2

**Files:** Modify `src/AbbrForm.cs` (Registerkarte „Ideen“, Klasse `CountedFoldersForm`), `src/MainForm.cs` (Testmodus `abbr-ideas`), `src/Dialogs.cs` (Info-Fenster: Ideenspeicher), `README.md`, `CSS ArchiveManager.csproj` (1.6.1)

**Interfaces:**
- Consumes: `WordStats` (Task 6), `Claude.SuggestAbbr`, `Claude.AskFirst`, `Abbr.Check`
- Produces: Registerkarte „Ideen“ in `AbbrForm`; `CountedFoldersForm()`.

- [ ] **Step 1: Testmodus `abbr-ideas` schreiben:** öffnet `AbbrForm` auf der Registerkarte „Ideen“, fotografiert, schreibt die ersten 10 Ideen (Wort, Namen, zu lang) nach `<png>.txt`.
- [ ] **Step 2: Bauen schlägt fehl** – Registerkarte fehlt.
- [ ] **Step 3: Umsetzen** wie in der Spec. Entscheidungen der Registerkarte (Entwurf, Verwerfen) werden sofort gespeichert; „Übernehmen“ prüft mit `Abbr.Check` gegen die Arbeitskopie der Liste, fügt mit `AbbrSource.Idea` hinzu und blendet das Wort aus; „Weglassen“ tut dasselbe mit leerer Kurzform – gespeichert wird die Liste wie gewohnt mit „Speichern“ (bei „Abbrechen“ erscheint das Wort wieder, sein Entwurf bleibt). „KI-Vorschläge für markierte…“: bei `AskFirst` Rückfrage `L.F("{0} Wörter werden an Claude gesendet – nur die Wörter, keine Namen und keine Pfade.", n)`, sonst Statuszeile im Fenster mit der Anzahl; Ergebnisse als Entwurf mit Herkunft KI. Erstes Öffnen ruft `FillFromCaches` mit Wartecursor.
- [ ] **Step 4: Prüfen:** `$env:CSSAM_DATA="$T\data"`; `--cli wordcount <t17-Ordner>`; dann `--shot <t17-Ordner> <png> de abbr-ideas` (gleiche Umgebungsvariable) → `<png>.txt` nennt Wörter wie `Abteilungsbesprechung` mit Zahlen; Bilder de/en ansehen; Selbsttests `abbr`, `ai`, `merge`, `words` je `Fehler: 0`.
- [ ] **Step 5:** Texte, lang.ps1, Übersetzungen, Version 1.6.1, Commit, Push, exe in den Projektordner (gesperrt → Copy-Item-Befehl an den User).
