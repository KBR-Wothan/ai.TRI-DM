# Plan: CSS ArchiveManager in ai.TRI DM zusammenführen (früh, vor Stand 5)

Stand: 2026-12-13. Grundlage: ai.TRI-DM `main` 2256cba (Version 0.4.0, Stand 4.1, Stufen A–F, Bereichsleiste) und
CSS-ArchiveManager `main` cb7f60d (Version 1.8.2). **Nur Plan, noch keine Umsetzung.** Geprüft durch ein unabhängiges Gutachten gegen beide Codebasen; dessen Korrekturen
(U1a, Dateizuordnung, Entropien, Charakterisierungstests) sind eingearbeitet, ebenso die Entscheidungen des Autors vom
2026-12-13 (Abschnitt 6).

**Entscheidung des Autors (2026-12-13):** Der ArchiveManager zieht **früh** um, also nicht erst nach Stand 5 wie im Konzept
(Abschnitt 6: Stände 6 „Prüfen“ und 7 „Sichern“). Dieser Plan ersetzt dort die Reihenfolge; die übrigen Festlegungen aus
Konzept 5.9 und 6 (Datenübernahme ohne Änderung der Originale, Zielformate unverändert, Repo-Löschung nur nach Bestätigung)
gelten weiter.

---

## 1. Befund: Wie weit liegen die Codebasen auseinander?

| | ai.TRI DM | CSS ArchiveManager |
|---|---|---|
| Oberfläche | Avalonia 12.2 (plattformübergreifend, kopflos testbar) | WinForms |
| Ziel | `net10.0` (Kern), Windows-Teil gekapselt in `Aitri.Platform.Windows` | `net10.0-windows`, ein Projekt |
| Aufbau | 9 Projekte (Core, Index, Ki, Documents, Pdf, Platform.Windows, …) | 1 Projekt, 48 Dateien in `src\` |
| Umfang | ~76.000 Zeilen C#, ~1.800 Tests | ~24.000 Zeilen C#, 393 Tests |
| Nullable / Usings | `enable` / explizit | `disable` / explizit |
| Namensraum | `Aitri` | `ToxArchiv` |
| KI | `Aitri.Ki` (Anbieter-Schnittstelle, KiGate, Monatslimit, Nachfrage) | `Ai.cs` direkt an Claude (Anthropic 13.18) |
| Sprachen | `L` + `lang\de.txt`/`en.txt`, Nummern per `tools\lang.ps1` | **dasselbe Verfahren** (gleiche Klasse `L`, gleiches Format) |
| Geheimnisse | `ISecretStore` → `WinSecretStore` (DPAPI, Entropie `ai.TRI:<Name>`) | DPAPI direkt: KI-Schlüssel `Ai.cs` (Entropie `CSS ArchiveManager`), `rclone.pass` `RcloneConfig.cs` (Entropie `CSS ArchiveManager rclone`) |
| Aufträge | `JobDefinition`/`JobStore` (je Job eine JSON), `JobScheduler`, `JobHost`, `RunLock` je Job, Infobereich, Kommandozeile `--job` | `jobs.json`, `BackupQueue`, `RunLock` = `<DataDir>\sicherung.lock` (ein Lauf je Benutzer über alle Prozesse), **kein** Zeitplaner, Kommandozeile `--cli job` und Prüf-Befehle (`toxic`, `repair`, `undo`, `manifest`, `verify` …) in `Program.cs` |
| Werkzeuge | `tools\get-tools.ps1` lädt Tesseract | `tools\get-tools.ps1` lädt rclone |
| Auslieferung | portabler Ordner/Zip (`release.ps1`) | eine exe (`PublishSingleFile`), INI neben der exe |

**Gute Nachricht:** Der Sicherungskern ist wie im Konzept verlangt **oberflächenfrei**. Von 48 Dateien hängen nur 15 an WinForms
(rund 10.900 Zeilen: `MainForm`, `MainForm.Shots`, `Ui`, `Frame`, `AbbrForm`, `BackupView`, `RunViews`, `ViewSwitch`, `CompareForm`,
`TargetWizard`, `JobForm`, `LoginForm`, `AccountsForm`, `Dialogs`, `Program`). Die übrigen ~13.200 Zeilen (Audit/Prüfen-Engine, Regeln, Inhaltsprüfung, Verweise, Abkürzungen, Ideenspeicher, Sicherungskern, rclone)
haben keinen WinForms-Bezug (ein Wächtertest `CoreFiles_DoNotUseWindowsForms` sichert das schon; er wird als Architekturtest übernommen).

**Aber:** Sicherungs- und Prüfkern sind **nicht** sauber getrennt. Der Sicherungskern nutzt Helfer aus dem Prüfteil: `Engine.Sha256Hex`
(in `Content.cs`, aus `BackupRun`, `MirrorRun`), `Rules.JunkReason`/`Key`/`NameProblems` (`BackupExclude`, `TargetSetup`, `TargetCompare`),
`Fmt`, `Progress`, `FsEntry` aus `Model.cs`, dazu `L` (`Lang.cs`) und `Native`. Diese gemeinsame Basis muss zuerst heraus (U1a).

**Was den Umzug trotzdem aufwendig macht (Kopplungen im oberflächenfreien Teil):**

1. **`Native.*`** (Windows-API, lange Pfade): 200+ Aufrufe, vor allem in `Engine` (61), `Refs` (31), `Model` (21), `TargetCompare` (20),
   `TargetFs` (11), `Content` (10). ai.TRI hat dafür `IFileSystem` + `WinFileSystem`.
2. **`Settings` / `AppPaths`** (INI neben der exe, `%APPDATA%\CSS ArchiveManager`) in `Cache`, `Words`, `Ai`, `Abbr`. ai.TRI hat
   `SettingsStore`/`SettingsLocation` (portabel/APPDATA).
3. **Zwei Auftragsmodelle** (siehe Tabelle). Das ist die größte fachliche Naht.
4. **Gleichnamige Typen** mit anderer Bedeutung: `L`, `JobStore`, `RunLock`, `FileItem`, `RunResult`.
5. **Doppelte Funktion schon vorhanden:** `Rules.RepairName` ↔ `NameRepair` (schon in Stand 3 umgezogen); Zurücknehmen-CSV (`Csv`, `Engine.Undo`)
   ↔ `UndoJournal` (JSONL); `ChildJob` (Job-Objekte) ↔ `WinProcessLauncher`; `Native` ↔ `WinFileSystem` (Stand 1); `TargetCompare` ↔ `FolderCompare` (Konzept: `TargetCompare` bleibt, nur die Ansicht wird geteilt);
   `MirrorRun` (rclone, Ziel = Lesekopie) ↔ `SyncJob` (Angleichen zweier lokaler Ordner mit Vorschau und Rückgängig).
6. **Tests:** Die 393 ArchiveManager-Tests sind `net10.0-windows` + WinForms und laufen heute in keiner Cloud-Sitzung. Sie decken
   fast nur den **Sicherungskern** ab; Engine, Rules, Refs und Content werden nur über den eingebauten Selbsttest (`SelfTest.cs`,
   `--cli selftest`) geprüft. Viele Sicherungstests brauchen `tools\rclone.exe` (auch lokale Ziele laufen über rclone) und Windows-Pfade –
   unter Linux laufen sie nur, wenn `get-tools` auch rclone für Linux lädt.

---

## 2. Grundsätze

- **Erst Kern, dann Oberfläche** (Vorschlag aus dem Chat): Bibliothek mit Tests zuerst, Oberflächen danach.
- **Der ArchiveManager wird nicht produktiv genutzt** (Autor, 2026-12-13). Er wird ab U0 eingefroren, es gibt keinen Parallelbetrieb und
  keine Datenübernahme außer optional Abkürzungen/Ideenspeicher (U6).
  Die offenen Punkte aus `2026-12-10-offene-punkte-nach-stufe-2.md` (Stufe 3) werden **nicht** mehr im ArchiveManager gebaut,
  sondern in ai.TRI DM.
- **Formate an den Zielen ändern sich nicht** (`aktuell`/`versionen`/`_archivemanager`, `_ArchiveManager-Spiegel.txt`). Das ist
  kein Muss mehr für Altbestände, kostet aber nichts (die Tests prüfen es) und spart eine Formatdiskussion.
- **Jeder Schritt ist ein eigener PR** mit Tests; die Oberfläche eines Bereichs kommt zusammen mit der Funktion (Konzept-Regel
  „jede Funktion mit ihrer Oberfläche“) – Ausnahme: U1a/U1/U2 sind reine Bibliotheksschritte ohne sichtbare Änderung.
- Funktionen werden in die **Bereichsleiste** (seit PR #17) eingehängt: „Daten verteilen“ und „Resilienz“ sind schon da und
  zeigen heute „kommt noch“.

---

## 3. Schritte

Aufwand in **Arbeitsblöcken** (ein Block ≈ eine konzentrierte Umsetzungssitzung samt Tests, so wie heute je Stufe A–F) plus
Prüfzeit des Autors unter Windows. Größen: S ≈ 1 Block, M ≈ 2–3, L ≈ 4–6.

### U0 – Vorbereitung (S)
- ArchiveManager: Tag `v1.8.2`, README-Hinweis „wird in ai.TRI DM überführt, nur noch Fehlerbehebungen“.
- **Geschichte mitnehmen (entschieden):** den ArchiveManager mit `git filter-repo --to-subdirectory-filter` in einen Zweig holen und
  in ai.TRI-DM zusammenführen (`--allow-unrelated-histories`), statt Dateien nur zu kopieren. Dann bleibt `git blame`/`log` für
  jede Zeile erhalten (nach dem Verschieben in neue Projekte mit `git log --follow`; Herkunft zusätzlich per Tag `archivemanager-v1.8.2`). 
- Ordner im neuen Repo: `legacy/ArchiveManager/` (unveränderter Stand, wird nicht gebaut) als Quelle für die folgenden Schritte;
  er wird mit U6 gelöscht (geschehen mit 0.8.0; die Geschichte bleibt über die Tags `archivemanager-*`).

### U1a – Kern als Bibliothek übernehmen (S) – erledigt 2026-12-13
**Geändert bei der Umsetzung:** Ein Probe-Build zeigte, dass die 32 oberflächenfreien Dateien des ArchiveManagers (beide Kerne samt
`Model`, `Rules`, `Native`, `Lang`) **zusammen ohne jede Änderung** unter `net10.0` kompilieren. Statt einzelne Helfer herauszulösen,
zieht deshalb der ganze Kern auf einmal um; die Anbindung an ai.TRI geschieht danach innerhalb der Bibliothek (U1/U2). Das ist
kleiner und sicherer als der ursprüngliche Zuschnitt.
- Projekt `src/Aitri.Resilienz` (`net10.0`, `Nullable`/`ImplicitUsings` aus, `[SupportedOSPlatform("windows")]`), Namensraum
  `ToxArchiv` → `Aitri.Resilienz`; Dateien per `git mv` aus `legacy/ArchiveManager/src` (Geschichte mit `git log --follow`).
  **Noch ohne Verweis auf `Aitri.Core`**: eigene Sprachdateien (`src/Aitri.Resilienz/lang`, von `tools/lang.ps1` ausgenommen), eigenes
  `Native`, eigene `Settings`/`AppPaths`. Gleichnamige Typen (`JobStore`, `RunLock`, `FileItem`, `L` …) stören so nicht.
- Einzige Codeänderung: `JobForm.RemoveNote` (Logik in einem Fenster) → `JobCheck.RemoveNote`.
- Tests: `tests/Aitri.Resilienz.Tests` (390 Testmethoden, xunit 2; `SplitTests` entfällt, WinForms). Nur unter Windows (`IsTestProject` sonst
  aus – der Kern ruft die Windows-API direkt auf). Wächtertest prüft jetzt die **ganze** Bibliothek auf Oberflächenfreiheit.
- `tools/get-rclone.ps1` (aus dem ArchiveManager) lädt rclone 1.76.0 nach `tools\rclone.exe`; `get-tools.ps1` ruft es auf.
  Ins Programmpaket kommt rclone erst mit U4 (erledigt in U4 Teil 1).
- Verschoben nach U1/U2: Umstellung auf `L` von ai.TRI (Sprachdateien zusammenführen), `Native` → `WinFileSystem`, Umbenennen
  gleichnamiger Typen (nötig erst, sobald ai.TRI-Code beide Namensräume nutzt).

### U1 – Prüfkern anbinden (L)
Zu Beginn (für beide Kerne, weil sie dieselben Helfer nutzen): `L` von ai.TRI statt eigener Sprachdateien (de/en zusammenführen,
`lang.ps1`-Ausnahme entfernen), `Native` auf `WinFileSystem` abbilden, gleichnamige Typen umbenennen (`JobStore` → `BackupJobStore`,
`RunLock` → `BackupRunLock`, `RunResult` → `BackupResult`, `FileItem` → `ScanItem`), Verweis auf `Aitri.Core`.
*Stand U1 Teil 2:* erledigt – Verweis auf `Aitri.Core`, `Aitri.L` mit `Canon`, 825 Texte nach `src/Aitri.Core/lang`
(475 übersetzt aus dem ArchiveManager, 350 technisch/skip), `lang.ps1`-Ausnahme entfernt; zusätzlich umbenannt:
`CompareState` → `TargetCompareState`, `Proposal` → `RenameProposal`.
*Entscheidung U1:* `Native` bleibt vorerst – es liefert Win32-Fehlercodes, Zugriffsprüfung (`CheckAccess`), Reparse-Tags und
Schreibtest, die `IFileSystem` nicht kennt; ein Umbau auf Ausnahmen ändert ~160 Aufrufstellen ohne Nutzen für den Anwender.
Abbilden, wo die Oberfläche (U3) `IFileSystem` braucht.

Dateien: `Engine`, `Rules` (ohne `RepairName` → `NameRepair`), `Content`, `Refs`, `Abbr`, `Words`, `Cache`, Rest von `Model.cs`,
die Prüf-Befehle der Kommandozeile aus `Program.cs` (`toxic`, `deep`, `repair`, `names`, `paths`, `undo`, `dups`, `refs`, `manifest`,
`verify`, `empty`, `wordcount`, `keycheck`).
- **Zuerst Charakterisierungstests**: `SelfTest.cs` (611 Zeilen) in xUnit überführen und Engine/Rules/Refs/Content mit Testordnern
  festhalten – **vor** jedem Umbau. Ohne das ist „Tests bleiben grün“ für den Prüfkern wertlos.
  *Stand U1 Teil 1:* `SelfTest.cs` liegt als `tests/Aitri.Resilienz.Tests/SelfTestChecks.cs` vor, je Bereich (words, ai, merge,
  abbr) ein xUnit-Fall (`SelfTestTests`). Fenster-Logik, die der Selbsttest brauchte, steht jetzt oberflächenfrei in
  `Proposals`/`AbbrEdit` (`src/Aitri.Resilienz/Proposals.cs`); die zwei WinForms-Fensterprüfungen kommen mit U3 zurück.
- `Settings`/`AppPaths` → `SettingsStore`/`SettingsLocation` (Sektion „Prüfen“); Ideenspeicher in den ai.TRI-Datenordner.
  *Stand U1 Teil 4:* alle Daten im Einstellungsordner von ai.TRI (`ResilienzPaths`: `Pruefen\`, `Sicherung\`, `resilienz.ini`;
  portabel wie ai.TRI, Anwendung setzt `ResilienzPaths.SettingsDir` in U3). Das ini-Format bleibt vorerst – die Umstellung auf
  `SettingsStore` (JSON) gehört zum Einstellungsfenster in U3. Übernahme alter Namen (`CSS Archivschleuse`, `ToxischesArchiv`)
  entfällt; Produktname in Protokollen, Hinweisdateien und Texten jetzt „ai.TRI“.
- `Ai.cs` **entfällt**: Kürzen mit KI über `Aitri.Ki` (KiGate, Monatslimit, Nachfrage, ein Schlüssel – Konzept 5.7a); neue `KiFeature`
  „Namen kürzen“, Tests mit dem nachgebauten Anbieter.
  *Stand U1 Teil 3:* erledigt – `NameKi` (Ai.cs) baut `KiRequest`s für `KiFeature.ShortenNames` (`KiData.Names`, Aufwand medium) und
  sendet über `KiService`; eigener Schlüssel (`KISchluessel`), Modellwahl, `KIRueckfrage` und das Anthropic-Paket entfallen;
  Tests `NameKiTests` (laufen auch unter Linux).
- `Content`: PDF-Teil (schon in Stand 3 übernommen) nicht doppelt halten – auf `Aitri.Documents` zeigen.
  *Entscheidung U1:* bleibt – `Content` prüft nur Anfangs-/Endbytes (u. a. `/Encrypt` im PDF-Trailer) und braucht keinen
  abgeschotteten Leseprozess; ein Umweg über `Aitri.Documents`/`Aitri.Pdf` wäre bei tausenden Dateien deutlich langsamer.
- „Zurücknehmen“ (*verschoben nach U3*, weil es an „Rückgängig“ der Oberfläche hängt): neue Änderungen ins `UndoJournal`; der **CSV-Leser (`Csv`, `Engine.Undo`) bleibt** für alte Ergebnisdateien
  (~~mit `legacy.txt`~~ – entfällt: der ArchiveManager war nie produktiv, Ergebnisdateien in fr/uk/pl/sr/es/it gibt es nicht;
  `L.Canon` in `Aitri.L` deckt de/en ab).

### U2 – Sicherungskern anbinden (M)
Dateien: `Backup*.cs` (inkl. `MoveJournal` in `BackupIndex.cs`), `TargetFs`, `TargetSetup`, `TargetCompare`, `Rclone*.cs`, `RcloneErrors`,
`MirrorRun`, `RunHistory`, `JobCheck`, `CloudLogin`, `RunLock`, `BackupQueue`, der `--cli job`-Teil (`BackupCli`).
*Stand 2026-12-14 (nach U1):* U2 schrumpft auf Entscheidungen; der Kern ist seit U1a/U1 übernommen, Datenordner und Sprachtexte
hängen an ai.TRI. Bewusst **nicht** umgebaut:
- `ChildJob` bleibt: `IProcessLauncher` verwirft die Fehlerausgabe und kennt keine Umgebungsvariablen – rclone schreibt sein
  JSON-Protokoll auf stderr und braucht `RCLONE_CONFIG_PASS` sowie das Entfernen fremder `RCLONE_*`-Variablen. Ein Ausbau des
  abgeschotteten Launchers wäre mehr Risiko als Nutzen; das Job-Objekt (beenden beim Programmende) ist in `ChildJob` schon da.
- `rclone.pass` bleibt eigene Datei: `ISecretStore.Get` liefert bei Lesefehler und Verlust gleichermaßen null; `RcloneConfig`
  muss beides unterscheiden („verloren“ setzt die Konten zurück, ein gesperrter Lesezugriff darf das nie). Der Leser für die alte
  Entropie entfällt (nie produktiv). Zusammenlegen mit `secrets.dat`, wenn `ISecretStore` Lesefehler meldet.
- Ins Programmpaket (build.cmd, release.ps1, THIRD-PARTY-NOTICES) kommt rclone mit U4, wie in `tools/get-rclone.ps1` vermerkt.
- `ChildJob` **entfällt**: rclone-Prozesse über `WinProcessLauncher` (Job-Objekte gibt es dort schon).
- DPAPI (`RcloneConfig`): über `ISecretStore`; zusätzlich Leser für die alte Entropie `CSS ArchiveManager rclone`.
- rclone: `tools/get-tools.ps1` lädt zusätzlich rclone (Windows; **Linux-Fassung für Cloud-Tests**), Prüfsumme wie bisher; `build.cmd`
  legt es nach `tools\rclone.exe`; `ToolPaths` kennt es; `THIRD-PARTY-NOTICES.md` ergänzen (rclone, MIT).
- Tests: alle Sicherungstests (`Run*`, `Mirror*`, `Queue*`, `Rclone*`, `TargetFs*`, `TargetSetup*`, `Compare*`, `Exclude*`, `Index*`,
  `JobCheck*`, `JobStore*`, `RunLock*`, `ScanDiff*`, `FullRun*`, `RemoteRun*`, `Progress*`, `Tools*`, `Cli*`, `BeforeStage3*`,
  `BackupView*` – Letzterer prüft `BackupStatus`). `SplitTests` entfallen (WinForms). **Abnahme: unter Windows bleiben alle bisher
  grünen Tests grün**; in der Cloud die, die mit Linux-rclone laufen.
- Datenordner: von Anfang an der ai.TRI-Einstellungsort (Unterordner `Sicherung\`), **nicht** `%APPDATA%\CSS ArchiveManager` – der
  ArchiveManager wird nicht produktiv genutzt, ein Parallelbetrieb entfällt.

### U3 – Oberfläche „Resilienz › Prüfen“ (L)
- Audit, Prüfen, Bereinigen, Umbenennen/Kürzen mit Abkürzungsliste und KI, Nachweis (Prüfsummenliste), Zurücknehmen – als
  Befehle auf dem aktiven Panel („Prüfen: Audit dieses Ordners“), Ergebnisliste mit „In Dateien zeigen“ (Konzept 5.2a).
- Abkürzungsfenster und Ideenspeicher (~1.000 Zeilen WinForms) in Avalonia.
- Befehle in Befehlspalette und Bereichsleiste (`check.*`), Prüfliste `docs/Pruefliste-Pruefen.md`, kopflose Bildschirmfotos
  (hell/dunkel, de/en) statt `MainForm.Shots`.
- **Stand Teil 1 (Audit lesen):** Archivziele und abgeleitete Grenzwerte im Kern (`ArchiveTargets`), Prüfen einer Auswahl
  (`CheckRun`: jeder gewählte Ordner zählt ab sich selbst, einzelne Dateien je Elternordner nur mit eigenen Befunden), Befehle
  `check.audit` (Auswahl, **Rechtsklickmenü einer Zeile** – Vorgabe des Urhebers 2026-12-14: ein oder mehrere markierte Ordner/Dateien) und
  `check.auditFolder` (Ordner des Tabs, Rechtsklick auf freie Fläche), Bereichsleiste Resilienz, Prüffenster (Ziele mit Hinweisen,
  Grenzwerte, „Ablage unter“, abbrechbares Einlesen, Kategorie-Filter, In Dateien zeigen, CSV). Ziele/Grenzwerte in `resilienz.ini`.
- **Stand Teil 2 (Bereinigen, Umbenennen, Kürzen):** Kern `CheckActions` (Datenmüll, Reparatur, Kürzen je geprüftem Teil, Schritte
  fürs Journal), Prüffenster mit „Bereinigen …“ (Quarantäne `Pruefen\Quarantaene\<Zeitpunkt>`), „Namen reparieren …“,
  „Namen kürzen …“, „Pfade kürzen …“, Vorschlagsfenster (abwählen, „Neu“ bearbeiten), optional KI über `NameKi`/`KiService`.
  Jede Aktion ist **ein** Schritt im `UndoJournal` (Rückgängig im Hauptfenster). **Abkürzungen (Entscheidung des Urhebers 2026-12-14):**
  kein eigenes Abkürzungsfenster; die 35 Werks-Abkürzungen werden einmalig in die globale Benennung (Begriffe) übernommen, eigene
  Einträge bleiben; Füllwörter ohne Kurzform bleiben fest im Kürzen. Platzhalter „Bereinigen, Umbenennen, Kürzen“ in der
  Bereichsleiste entfällt.
- **Stand Teil 3 (Nachweis, gespeicherte Befundliste):** `CheckProof` (Inhalt prüfen: Kennwort/verschlüsselt/beschädigt/falscher Typ;
  Prüfsummenliste erstellen und vergleichen, Pfade ab dem gemeinsamen Ordner der Auswahl) im Menü „Weitere Prüfungen“. `CheckRun`
  speichert jede eingelesene Ordnerliste (`ScanCache`); beim Öffnen einer reinen Ordnerauswahl erscheint sie sofort mit Stand-Zeile, F5
  liest neu. Geänderte Grenzwerte/Ziele bewerten ohne neues Einlesen neu (`CheckRun.Reevaluate`). Eigene Änderungen von ai.TRI
  (`OwnChanges`) verwerfen die Listen der betroffenen Ordner.
- **Stand Teil 4:** „Bereinigen“ erfasst zusätzlich leere Ordner (`ExecEmptyDirs`, rückt bis unter den Prüfordner nach) und
  inhaltlich gleiche Dateien (`CheckProof.Duplicates`; je Gruppe bleibt immer eine – ohne Auswahl die mit dem kürzesten Pfad,
  `CheckActions.DupsToRemove`). „Verweise auf Dateien auflisten“ (`CheckProof.References`) liest nur. Untere Knopfleiste bricht um.
  Bewusst nicht übernommen: eigenes Gruppenfenster für Dubletten (die Auswahl in der Befundliste ersetzt es), Verschieben übergroßer
  Dateien (Dateimanager F6), Verweise reparieren (schreibt in Dokumente; Rückgängig dafür fehlt im Journal) – bei Bedarf später.
  Damit ist U3 funktional abgeschlossen; offen bleibt der Windows-Testlauf.

### U4 – „Daten verteilen“: Ziele, Konten, Spiegeln, ein Auftragsmodell (L)
Hier entsteht alles, was Spiegeln **und** später Sichern brauchen:
- **Ein Auftragsmodell:** Spiegel werden eine `JobDefinition`-Art (`spiegeln`), mit Zeitplan, Nachholen, Infobereich-Betrieb, Laufsperre
  und Job-Ordner aus Stand 3. `BackupQueue` geht in `JobHost` auf; „je Benutzer nur ein rclone-Lauf zugleich“ bleibt als Sperre über
  alle Spiegel- und Sicherungsjobs (Last, Bandbreite).
- **Ziel-Assistent** (größtes Einzelstück, ~1.000 Zeilen WinForms), Verbundene Konten, Cloud-Anmeldung im Browser, Google-Client-ID.
- Auftragsliste mit Zustand je Ziel, Jetzt ausführen / Probelauf / Abgleichlauf, Verlauf, Protokolle, Ziel öffnen; Läufe in der
  gemeinsamen `QueueBar`.
- Bereich „Daten verteilen“ bündelt **Angleichen** (vorhandener `SyncJob`, Stand 4) und **Spiegeln** (`MirrorRun`); Befehle `mirror.*`.
- Kommandozeile: auf das vorhandene `--job` abbilden; `--cli job <Name|Id> [ziel=] [full=1] [dryrun=1] [data=] [lang=]` bleibt als
  Alias, **Rückgabewerte (u. a. 3, 4, 5, 13, 14, 15) unverändert** – Abnahme über die übernommenen `CliTests`.
- Prüfliste `docs/Pruefliste-Verteilen.md` mit echten Konten (Dropbox, OneDrive, Google Drive, NAS).

**Stand U4 Teil 1 (Kern, 2026-12-15):** Job-Art `spiegeln` (`MirrorJob` in Aitri.Core: Quellen, Ziele mit fester Id, Art lokal/Netz/
Dropbox/OneDrive/Google Drive, Konto, Ausschlüsse, Ballast, Prüfsumme, Online-Dateien) und `MirrorJobRunner` in Aitri.Resilienz: je Ziel
ein Lauf von `BackupRunner` in der Ablageart „Spiegel“ (Sperre je Benutzer, Zielbindung, erst löschen, dann kopieren), dazu wie jeder Job
Laufsperre, CSV-Protokoll und Zustand im Job-Ordner; ausführliches Protokoll und Verlauf weiter im Datenordner `Sicherung`. Ergebnis über
alle Ziele: alle gut → Done, Warnungen oder ein Teil gelungen → DoneWithErrors, keines → Failed (nur nicht erreichbare Ziele zählen nicht
als Termin) bzw. Busy. Zielprüfung sieht die Ziele aller Spiegel-Jobs (`BackupJobStore.OtherJobs`). Eingebunden in `JobHost` (Fenster,
Infobereich, `--job`, Zeitplan), nur unter Windows. rclone liegt jetzt im Paket (`tools\rclone.exe`, build.cmd, release.ps1,
THIRD-PARTY-NOTICES). `BackupQueue` bleibt vorerst (UI-Teil). Noch offen: Oberfläche (Job-Fenster, Liste im Bereich, Probelauf,
Abgleichlauf, Verlauf), Ziel-Assistent/Konten, `--cli job`-Alias, Prüfliste.

**Stand U4 Teil 2 (Oberfläche, 2026-12-15):** Befehle `mirror.open` („Spiegeln …“) und `mirror.new` im Menü „Daten verteilen“ und in der
Palette (nur Windows). Fenster „Spiegeln (Daten verteilen)“: Liste der Spiegel-Jobs mit letztem Lauf und Zeitplan, Stand je Ziel aus dem
Verlauf, Neu/Bearbeiten (`MirrorJobDialog`: Quellen, Ordner- und Cloud-Ziele aus vorhandenen Konten, Ausschlüsse, Ballast, Prüfsumme,
Online-Dateien, Zeitplan), Jetzt ausführen (Warteschlange bzw. Infobereich, gemeinsamer Startweg `InboxCommands.StartRunAsync`),
Probelauf (abbrechbar, zeigt geplante Änderungen je Ziel), Löschen (`JobStore.Delete`, Zielordner bleiben), Protokoll und Zielordner
öffnen. Speichern prüft Ziele mit `JobCheck.Validate` gegen alle Spiegel-Jobs. Noch offen: Ziel-Assistent/Konten anlegen (Cloud-Ziele
gehen erst mit eingerichteten Konten), Abgleichlauf, `--cli job`-Alias, `docs/Pruefliste-Verteilen.md`.

**Stand U4 Teil 3 (Konten, Abgleich, Kommandozeile, 2026-12-15):** Fenster „Cloud-Konten“ (aus „Spiegeln“ und dem Job-Dialog, Knopf
„Konten …“): Liste, Neu (Ziel-Assistent `MirrorAccountDialog` über `CloudLogin`: Anbieter, Name, bei Google wahlweise eigene Client-ID;
Browser-Anmeldung, Rückfragen von rclone im Fenster, Abbrechen entfernt ein halb angelegtes Konto), Neu anmelden, Abmelden (nur ohne
Ziele, `TargetSetup.SignOut`). „Abgleichlauf“ im Spiegelfenster: `MirrorJobRunner.RequestFull` legt die Abgleich-Markierung je Ziel an,
dann ein normaler Lauf; die Liste zeigt einen wartenden Abgleich. Kommandozeile `ai.TRI.exe --cli job <Name|Id> [ziel=] [full=1]
[dryrun=1] [lang=]` (`CommandLineCli`): Spiegel-Jobs über `MirrorJobRunner.Run(…, MirrorRunRequest, …)` mit Laufsperre, Protokoll und
Zustand (Probelauf ohne Zustand); andere Namen gehen an `BackupCli` (jobs.json, `data=`). Rückgabewerte wie im ArchiveManager.
Prüfliste `docs/Pruefliste-Verteilen.md`. U4 ist damit funktional fertig; offen nur die Windows-Prüfungen.

### U5 – „Resilienz › Sichern“ (M) – erledigt (0.8.0)
**Erledigt mit 0.8.0 (Stand 8, `docs/superpowers/specs/2026-12-16-stand-8-sichern-design.md`):** Job-Art `sichern` auf der gemeinsamen
Basis `TargetJob` (Fenster „Resilienz › Daten sichern“, derselbe Job-Dialog wie Spiegeln); je Ziel Zeitreise (aktueller Stand plus
`versionen`) oder verschlüsselt mit restic samt Notfallblatt, „Kennwort ändern …“ und „Wiederherstellen …“; Zielvergleich als Tab mit
„Kopie holen“ (F5); Sichern nach Zeitplan und beim Anstecken des Laufwerks; `--cli job` für Spiegeln und Sichern (`jobs.json` wird
nicht mehr gelesen). Prüfliste `docs/Pruefliste-Sichern.md`. Ursprünglicher Plan:
- Sichern mit Zeitreise als weitere `JobDefinition`-Art (`sichern`) auf Basis von U4 (Ziele, Konten, Auftragsliste sind schon da).
- **Vergleichsansicht** Quelle ↔ Ziel als Tab im Bereich „Dateien“ (Konzept 5.2a), `TargetCompare` als Kern, vorhandene `CompareView`
  als Darstellung; „Kopie holen“ = F5.
- **Neu, war im ArchiveManager offen:** Sicherung nach Zeitplan (kommt aus dem Job-Modell) und beim Anstecken eines Laufwerks.
- Prüfliste `docs/Pruefliste-Sichern.md`.

### U6 – Übernahme und Ablösung (S) – erledigt (0.8.0)
**Erledigt mit 0.8.0:** Befehl `resilienz.importLegacy` „Aus dem CSS ArchiveManager übernehmen …“ (nur Befehlspalette, Bereich
Resilienz): fragt nach der `CSS ArchiveManager.ini`, übernimmt die eigenen Abkürzungen (nicht ab Werk, nicht ausgeschaltet, mit Kurzform)
als Begriffe nach Einstellungen → Benennung, wenn die Langform dort fehlt, und kopiert den Ideenspeicher aus
`%LOCALAPPDATA%\CSS ArchiveManager\Woerter` nach `Pruefen\Woerter` im Einstellungsort (vorhandene Dateien bleiben). Originale bleiben
unverändert, Wiederholen schadet nicht. `legacy/ArchiveManager/` ist gelöscht (Geschichte über die Tags `archivemanager-*`); Konzept
5.9 und 6 sind auf „erledigt“ gesetzt. Ursprünglicher Plan:
- Der ArchiveManager wird **nicht produktiv genutzt** (Autor, 2026-12-13): kein Parallelbetrieb, keine Übernahme von Aufträgen, Ständen
  oder Verläufen. Optional und klein: einmalig die **Abkürzungsliste** aus `CSS ArchiveManager.ini` (Pfad abfragen) und den
  **Ideenspeicher** aus `%LOCALAPPDATA%\CSS ArchiveManager\Woerter` einlesen, falls dort etwas Gepflegtes liegt.
- `legacy/ArchiveManager/` löschen, Konzept 5.9/6 auf „erledigt“ setzen.
- **Repository `CSS-ArchiveManager` löschen** (Entscheidung des Autors, 2026-12-13) – erst **nach ausdrücklicher Bestätigung** im
  Moment der Löschung, weil nicht umkehrbar. Voraussetzung: Geschichte ist per U0 im ai.TRI-DM-Repo, Tag `archivemanager-v1.8.2` gesetzt.

**Summe:** etwa 15–21 Arbeitsblöcke plus Prüfungen unter Windows. Oberflächen in der Reihenfolge des Autors: **Prüfen, Verteilen,
Sichern**. U1 und U2 können nach U1a parallel laufen; U3 braucht U1, U4 braucht U2 (und sinnvollerweise U3), U5 braucht U4, U6 kommt zuletzt.

```
U0 ── U1a ─┬─ U1 Prüfkern ──── U3 Prüfen ─┐
           └─ U2 Sicherungskern ──────────┴─ U4 Verteilen ── U5 Sichern ── U6 Ablösung
```

**Einordnung in die Stände (entschieden):** U0–U6 kommen **vor Stand 5** (MCP-Server, Eigenschaften, Terminal, Explorer-Menü) und
laufen als eigene Reihe „U“ (wie die Stufen A–F); Stand 5 behält seine Nummer, damit die vorhandenen Verweise stimmen. Die Konzeptabschnitte 5.9 und 6 werden bei U0 angepasst.

---

## 4. Risiken

| Risiko | Wirkung | Gegenmaßnahme |
|---|---|---|
| Prüfkern ohne Unit-Tests | Umbau bricht Audit/Umbenennen/Zurücknehmen unbemerkt | Charakterisierungstests vor dem Umbau (U2) |
| Avalonia-Oberfläche des Ziel-Assistenten (Browser-Anmeldung, Google-Client-ID) | höchster Einzelaufwand, Windows-Eigenheiten | als eigener Teilschritt in U4, früh mit echten Konten prüfen |
| Repo-Löschung vor vollständiger Übernahme der Geschichte | Verlust von Historie und Begründungen | U0 nimmt die Geschichte mit; Löschung erst in U6 nach Bestätigung |
| `Native` bleibt Windows-gebunden | Kern nicht auf Mac/Linux lauffähig | bewusst in Kauf genommen; Umbau auf `IFileSystem` erst, wenn Mac ansteht |
| Nullable `disable` im neuen Projekt | Warnungsflut beim späteren Einschalten | dateiweise einschalten, wenn eine Datei ohnehin angefasst wird |
| Tests in der Cloud: ~300 Windows-abhängige ai.TRI-Tests laufen unter Linux nicht; UI-Suite > 30 min | Fehler fallen erst unter Windows auf | `tools\test.ps1` unter Windows je U-Schritt ist Pflicht; in der Cloud nur betroffene Klassen gegen `main` vergleichen |
| Begriffskollisionen (zwei „Jobs“, zwei „Vergleiche“, zwei „Spiegel“) | Verwirrung in Oberfläche und Code | Begriffe festlegen (Abschnitt 5) und in `lang` vereinheitlichen |
| Sprachdateien zusammenführen (AM de/en 1.981/1.452, ai.TRI 2.809/2.460 Zeilen) | doppelte/abweichende Übersetzungen | gleiches Verfahren; `lang.ps1` meldet Doppelte; Abweichungen einmal von Hand klären |
| Früher Umzug bindet Kraft, die sonst in Stand 5 ginge | MCP-Server kommt später | bewusste Entscheidung des Autors; U1a/U1/U2 sind ohne sichtbaren Nutzen – zügig zu U3 kommen |

---

## 5. Vorschläge zum Zielbild (Bereiche „Daten verteilen“ und „Resilienz“)

Das Zielbild des Urhebers trennt **Daten verteilen** (prüfen und spiegeln, uni-/bidirektional, verschlüsselt oder nicht) von **Resilienz**
(Prüfen, Sichern, Archivieren WORM, Wiederherstellen). Das passt gut zum Code – mit einer klaren Begriffstrennung:

| Bereich | Funktion | Herkunft | Bedeutung |
|---|---|---|---|
| Daten verteilen | **Angleichen** | ai.TRI `SyncJob` (Stand 4) | zwei Ordner einmalig mit Vorschau angleichen, rückgängig machbar |
| Daten verteilen | **Spiegeln** (einseitig) | ArchiveManager `MirrorRun` | Ziel = genaue Lesekopie, als Job mit Zeitplan; **keine Sicherung** |
| Daten verteilen | **Abgleichen in beide Richtungen** | neu (rclone `bisync`) | mit Konfliktanzeige; im Sicherungskonzept schon als Job-Eigenschaft „Richtung“ angelegt (~4–7 PT laut damaliger Schätzung) |
| Resilienz | **Prüfen** | ArchiveManager Audit/Prüfen/Bereinigen/Nachweis | Ordner und Dateien validieren |
| Resilienz | **Sichern** | ArchiveManager „mit Zeitreise“ | aktueller Stand + ältere Fassungen |
| Resilienz | **Archivieren (WORM)** | neu | S3 Object Lock (AWS, Backblaze B2, Hetzner) – im Sicherungskonzept (AN-65) schon als Muss beschrieben |
| Resilienz | **Wiederherstellen** | teilweise da („Kopie holen“) | neu: ganzer Ordner/Stand zu einem Zeitpunkt, an Originalort oder anderswo |

Eigene Vorschläge:
1. **„Verschlüsselt“ als Eigenschaft des Ziels, nicht als eigener Bereich.** rclone `crypt` (Namen und Inhalte, Format bleibt
   dateibasiert; die Namen am Ziel ändern sich – eigene Format-Version im Ziel-Vermerk, Vergleichsansicht über `cryptcheck`) passt zu Spiegeln **und** Sichern mit einer Einstellung. Das im Sicherungskonzept genannte restic-Format nur für
   Sichern prüfen – es ist besser (Dedup, Kompression), aber ein zweites Werkzeug und nicht dateiweise lesbar. Empfehlung: zuerst
   rclone `crypt`, restic später, wenn Speicherplatz drückt. Pflicht dazu: **Notfallblatt** (Kennwort, Wiederherstellungsweg),
   sonst ist eine verschlüsselte Sicherung bei Verlust des Rechners wertlos.
   > **Korrektur (0.8.0): gilt nicht** – Verschlüsselung nur für Sichern, mit restic (Stand 8, S3); Spiegel-Ziele lassen sich nicht
   > verschlüsseln. Das Notfallblatt gehört dazu (Spec `docs/superpowers/specs/2026-12-16-stand-8-sichern-design.md`).
2. **Prüfen gehört in beide Richtungen:** nicht nur Quellen auditieren, sondern **Sicherungen regelmäßig prüfen** (rclone `check`
   bzw. `cryptcheck`, Stichproben mit Prüfsumme, „letzte erfolgreiche Wiederherstellungsprobe“). Ein Backup ohne Probe-Restore ist
   eine Vermutung – als Job-Art „Sicherung prüfen“ mit Zeitplan, Ergebnis in „Ziele & Aufgaben“ als Aufgabe bei Abweichung.
3. **Resilienz-Übersicht** als Kachel im Bereich „Wissen“: je Datenbestand Schutzstufe (ungeschützt / gespiegelt / gesichert /
   WORM / offline), letzte Sicherung, letzte Prüfung, letzte Probe-Wiederherstellung – rot, wenn eine Frist überschritten ist.
   Passt zu deinem ISMS/BCM-Blick (RPO/RTO je Bestand) und nutzt die vorhandenen Übersichten und Aufgabenregeln (Stufe B).
4. **Belege × Resilienz:** das Beleg-Archiv (`Belegdaten.db` + Archivordner) als vorkonfigurierter Sicherungsauftrag mit WORM-Ziel
   anbieten – das sind die Daten mit Aufbewahrungspflicht (GoBD 8/10 Jahre). WORM-Frist aus dem Belegtyp ableiten ist ein
   späterer Schritt.
5. **Archivieren ≠ Sichern deutlich machen:** Archiv = abgeschlossene Bestände, unveränderlich, mit Frist und Nachweis
   (Prüfsummenliste aus „Nachweis“ gleich mitschreiben); danach darf die Quelle aufgeräumt werden. Sichern = laufender Bestand.

Diese Vorschläge sind **nicht** Teil von U0–U6; sie bauen darauf auf und kämen als eigene Stufen danach.

---

## 6. Entscheidungen

Entschieden (2026-12-13):
- **Parallelbetrieb:** entfällt – der ArchiveManager wird nicht produktiv genutzt.
- **Reihenfolge der Oberflächen:** Prüfen, Verteilen, Sichern.
- **Altes Repository:** am Ende löschen, nach ausdrücklicher Bestätigung im Moment der Löschung.
- **Zählung:** Reihe „U0–U6“ vor Stand 5.
- **Geschichte:** wird mitgenommen – die Git-Historie des Repos `CSS-ArchiveManager` kommt in U0 per `git filter-repo` in das Repo
  `ai.TRI-DM` (Tag `archivemanager-v1.8.2`), bevor das alte Repo gelöscht wird.

Keine Entscheidung mehr offen; Umsetzung beginnt mit U0 nach Freigabe dieses Plans.
