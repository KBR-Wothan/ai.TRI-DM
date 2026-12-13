# Plan: CSS ArchiveManager in ai.TRI DM zusammenführen (früh, vor Stand 5)

Stand: 2026-12-13. Grundlage: ai.TRI-DM `main` 2256cba (Version 0.4.0, Stand 4.1, Stufen A–F, Bereichsleiste) und
CSS-ArchiveManager `main` cb7f60d (Version 1.8.2). **Nur Plan, noch keine Umsetzung.** Geprüft durch ein unabhängiges Gutachten gegen beide Codebasen; dessen Korrekturen
(U1a, Dateizuordnung, Entropien, gemeinsamer Datenordner, Charakterisierungstests) sind eingearbeitet.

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
- **Der ArchiveManager bleibt bis zur Ablösung lauffähig**, bekommt aber ab U0 nur noch Fehlerbehebungen (Einfrieren).
  Die offenen Punkte aus `2026-12-10-offene-punkte-nach-stufe-2.md` (Stufe 3) werden **nicht** mehr im ArchiveManager gebaut,
  sondern in ai.TRI DM.
- **Formate an den Zielen ändern sich nicht** (`aktuell`/`versionen`/`_archivemanager`, `_ArchiveManager-Spiegel.txt`). Eine mit
  dem ArchiveManager angelegte Sicherung muss ai.TRI DM ohne Umbau weiterführen können – und umgekehrt, solange beide Programme
  in Gebrauch sind.
- **Jeder Schritt ist ein eigener PR** mit Tests; die Oberfläche eines Bereichs kommt zusammen mit der Funktion (Konzept-Regel
  „jede Funktion mit ihrer Oberfläche“) – Ausnahme: U1/U2 sind reine Bibliotheksschritte ohne sichtbare Änderung.
- Funktionen werden in die **Bereichsleiste** (seit PR #17) eingehängt: „Daten verteilen“ und „Resilienz“ sind schon da und
  zeigen heute „kommt noch“.

---

## 3. Schritte

Aufwand in **Arbeitsblöcken** (ein Block ≈ eine konzentrierte Umsetzungssitzung samt Tests, so wie heute je Stufe A–F) plus
Prüfzeit des Autors unter Windows. Größen: S ≈ 1 Block, M ≈ 2–3, L ≈ 4–6.

### U0 – Vorbereitung (S)
- ArchiveManager: Tag `v1.8.2`, README-Hinweis „wird in ai.TRI DM überführt, nur noch Fehlerbehebungen“.
- **Geschichte mitnehmen (Vorschlag):** den ArchiveManager mit `git filter-repo --to-subdirectory-filter` in einen Zweig holen und
  in ai.TRI-DM zusammenführen (`--allow-unrelated-histories`), statt Dateien nur zu kopieren. Dann bleibt `git blame`/`log` für
  jede Zeile erhalten (nach dem Verschieben in neue Projekte mit `git log --follow`; Herkunft zusätzlich per Tag `archivemanager-1.8.2`). Alternative laut Konzept 5.9: Kopie mit Herkunftsvermerk.
- Ordner im neuen Repo: `legacy/ArchiveManager/` (unveränderter Stand, wird nicht gebaut) als Quelle für die folgenden Schritte;
  er wird mit U6 gelöscht.

### U1a – Gemeinsame Basis herauslösen (M)
Voraussetzung für U1 und U2, weil beide Kerne dieselben Helfer nutzen.
- Projekt `Aitri.Resilienz` (`net10.0`, Verweis auf `Aitri.Core` und – nur für Windows – `Aitri.Platform.Windows`), Namensraum
  `Aitri.Resilienz`. Zunächst `<Nullable>disable</Nullable>` im Projekt (so kompiliert der Code unverändert); Nullable dateiweise später.
- Gemeinsam: `Progress`/`ProgressAmounts`, `Fmt`, `FsEntry`/`Scanner`-Grundlagen aus `Model.cs`, `Sha256Hex`, die von der Sicherung
  gebrauchten `Rules`-Teile (`Key`, `JunkReason`, `NameProblems`), `NetPath`.
- `L`: auf das `L` von ai.TRI umstellen (identisches Verfahren). Deutsche Texte in `src/Aitri.Core/lang/de.txt` aufnehmen, englische
  Übersetzungen mitnehmen, `tools/lang.ps1` nummeriert neu. `lang\legacy.txt` und `lang\skip.txt` ziehen mit um.
- `Native`: **kein zweites `Native`.** Die gebrauchten Aufrufe auf `IFileSystem`/`WinFileSystem` (Stand 1 hat `Native.cs` schon dorthin
  gebracht) abbilden; was dort fehlt, in `WinFileSystem` ergänzen. Wo das zu viel Umbau ist, eine schmale Brücke
  `internal static class WinNative` mit `[SupportedOSPlatform("windows")]`, die auf `Aitri.Platform.Windows` zeigt.
- Gleichnamige Typen umbenennen: `JobStore` → `BackupJobStore`, `RunLock` → `BackupRunLock`, `RunResult` → `BackupResult`,
  `FileItem` → `ScanItem`.
- Tests: neues Projekt `tests/Aitri.Resilienz.Tests`; Wächtertest „keine Oberfläche im Kern“ übernehmen.

### U1 – Sicherungskern (M)
Dateien: `Backup*.cs` (inkl. `MoveJournal` in `BackupIndex.cs`), `TargetFs`, `TargetSetup`, `TargetCompare`, `Rclone*.cs`, `RcloneErrors`,
`MirrorRun`, `RunHistory`, `JobCheck`, `CloudLogin`, `RunLock`, `BackupQueue`, der `--cli job`-Teil (`BackupCli`).
- `ChildJob` **entfällt**: rclone-Prozesse über `WinProcessLauncher` (Job-Objekte gibt es dort schon).
- DPAPI (`RcloneConfig`): über `ISecretStore`; zusätzlich Leser für die alte Entropie `CSS ArchiveManager rclone`.
- rclone: `tools/get-tools.ps1` lädt zusätzlich rclone (Windows; **Linux-Fassung für Cloud-Tests**), Prüfsumme wie bisher; `build.cmd`
  legt es nach `tools\rclone.exe`; `ToolPaths` kennt es; `THIRD-PARTY-NOTICES.md` ergänzen (rclone, MIT).
- Tests: alle Sicherungstests (`Run*`, `Mirror*`, `Queue*`, `Rclone*`, `TargetFs*`, `TargetSetup*`, `Compare*`, `Exclude*`, `Index*`,
  `JobCheck*`, `JobStore*`, `RunLock*`, `ScanDiff*`, `FullRun*`, `RemoteRun*`, `Progress*`, `Tools*`, `Cli*`, `BeforeStage3*`,
  `BackupView*` – Letzterer prüft `BackupStatus`). `SplitTests` entfallen (WinForms). **Abnahme: unter Windows bleiben alle bisher
  grünen Tests grün**; in der Cloud die, die mit Linux-rclone laufen.
- **Datenordner bleibt `%APPDATA%\CSS ArchiveManager`** (siehe U5: gemeinsamer Betrieb).

### U2 – Prüfkern (L)
Dateien: `Engine`, `Rules` (ohne `RepairName` → `NameRepair`), `Content`, `Refs`, `Abbr`, `Words`, `Cache`, Rest von `Model.cs`,
die Prüf-Befehle der Kommandozeile aus `Program.cs` (`toxic`, `deep`, `repair`, `names`, `paths`, `undo`, `dups`, `refs`, `manifest`,
`verify`, `empty`, `wordcount`, `keycheck`).
- **Zuerst Charakterisierungstests**: `SelfTest.cs` (611 Zeilen) in xUnit überführen und Engine/Rules/Refs/Content mit Testordnern
  festhalten – **vor** jedem Umbau. Ohne das ist „Tests bleiben grün“ für den Prüfkern wertlos.
- `Settings`/`AppPaths` → `SettingsStore`/`SettingsLocation` (Sektion „Prüfen“); Ideenspeicher in den ai.TRI-Datenordner.
- `Ai.cs` **entfällt**: Kürzen mit KI über `Aitri.Ki` (KiGate, Monatslimit, Nachfrage, ein Schlüssel – Konzept 5.7a); neue `KiFeature`
  „Namen kürzen“, Tests mit dem nachgebauten Anbieter.
- `Content`: PDF-Teil (schon in Stand 3 übernommen) nicht doppelt halten – auf `Aitri.Documents` zeigen.
- „Zurücknehmen“: neue Änderungen ins `UndoJournal`; der **CSV-Leser (`Csv`, `Engine.Undo`) bleibt** für alte Ergebnisdateien
  (mit `legacy.txt`).

### U3 – Oberfläche „Resilienz › Sichern“ und „Daten verteilen › Spiegeln“ (L)
Avalonia statt WinForms, als **Ansicht in einem Tab** bzw. eigene Fenster wie Belegeingang/Übersichten:
- Auftragsliste mit Zustand je Ziel, Jetzt sichern / Probelauf / Abgleichlauf, Verlauf, Protokolle, Ziel öffnen.
- Auftragsfenster, **Ziel-Assistent** (größtes Einzelstück, ~1.000 Zeilen WinForms), Verbundene Konten, Cloud-Anmeldung.
- **Vergleichsansicht** Quelle ↔ Ziel als Tab im Bereich „Dateien“ (Konzept 5.2a), mit `TargetCompare` als Kern und der
  vorhandenen `CompareView` als Darstellung; „Kopie holen“ = F5.
- Warteschlange: Sicherungsläufe erscheinen in der gemeinsamen `QueueBar`.
- Befehle in der Befehlspalette und der Bereichsleiste (`backup.*`, `mirror.*`); Prüfliste `docs/Pruefliste-Sichern.md`.
- Kopflose Bildschirmfotos (hell/dunkel, de/en) statt `MainForm.Shots`.

### U4 – Ein Auftragsmodell (M)
- Sicherungsaufträge werden eine `JobDefinition`-Art (`sichern`), Spiegel eine eigene Art (`spiegeln`). Solange der Datenordner geteilt
  wird (U5), ist die `JobDefinition` nur ein **Verweis per Id auf den Eintrag in `jobs.json`** plus ai.TRI-eigene Felder (Zeitplan) – keine
  zweite Kopie des Auftrags – damit gelten Zeitplan,
  Nachholen, Infobereich-Betrieb, Laufsperre und Job-Ordner (Belegeingang-Konzept: „Sichern übernimmt das Job-Modell“).
- `BackupQueue` geht in `JobHost` auf; die Regel „je Windows-Benutzer nur ein Sicherungslauf“ bleibt als Sperre über alle
  Sicherungsjobs (rclone-Last, Bandbreite).
- **Neu, war im ArchiveManager offen:** Sicherung nach Zeitplan und beim Anstecken eines Laufwerks (Stufe-3-Punkt).
- Kommandozeile: auf das vorhandene `--job` abbilden; `--cli job <Name|Id> [ziel=] [full=1] [dryrun=1] [data=] [lang=]` bleibt als
  Alias, **Rückgabewerte (u. a. 3, 4, 5, 13, 14, 15) unverändert** – Abnahme über die übernommenen `CliTests`. So müssen vorhandene
  Windows-Aufgaben nur den Programmpfad ändern.

### U5 – Gemeinsamer Betrieb und Datenübernahme (M)
**Problem:** Würde ai.TRI DM die Daten des ArchiveManagers kopieren, hätte jedes Programm einen eigenen lokalen Stand je Ziel
(`<DataDir>\stand\…`: `letzter.tsv.gz`, `offen.tsv`, `abgleich.txt`). Abwechselnde Läufe beider Programme arbeiteten dann mit veraltetem
Index. Eine Sperre hilft dagegen nicht, sie verhindert nur Gleichzeitigkeit.

**Lösung (empfohlen):**
- **Bis zur Ablösung arbeiten beide Programme auf demselben Datenordner** `%APPDATA%\CSS ArchiveManager` (Aufträge, Konten, rclone-Konfiguration,
  Stand, Verlauf, Protokolle). Die vorhandene `sicherung.lock` (ein Lauf je Benutzer über alle Prozesse) schützt dann beide ohne
  Änderung am ArchiveManager. Voraussetzung: ai.TRI schreibt `jobs.json` im **gleichen Format** (Felder, die ai.TRI zusätzlich braucht,
  z. B. Zeitplan, in einer eigenen Datei daneben).
- **Erst mit der Ablösung (U6)** zieht der Datenordner einmalig in den ai.TRI-Einstellungsort um (Kopie mit Bericht, Original bleibt).
- Übernahme der übrigen Daten nach Konzept 6: INI (Einstellungen, Abkürzungen) **neben der alten exe – Pfad abfragen**, KI-Schlüssel
  (Entropie `CSS ArchiveManager`), Ideenspeicher aus `%LOCALAPPDATA%\CSS ArchiveManager\Woerter`.
- Prüfliste `docs/Pruefliste-Uebernahme-ArchiveManager.md` mit echten Konten.

### U6 – Oberfläche „Resilienz › Prüfen“ und Ablösung (L)
- Audit, Prüfen, Bereinigen, Umbenennen/Kürzen mit Abkürzungsliste und KI, Nachweis (Prüfsummenliste), Zurücknehmen – als
  Befehle auf dem aktiven Panel („Prüfen: Audit dieses Ordners“), Ergebnisliste mit „In Dateien zeigen“ (Konzept 5.2a).
- Abkürzungsfenster und Ideenspeicher (~1.000 Zeilen WinForms) in Avalonia.
- Danach: Datenordner umziehen (U5), `legacy/ArchiveManager/` löschen, README des alten Repos verweist auf ai.TRI DM,
  **Repository archivieren** (GitHub „Archive“ = nur lesbar). Das weicht bewusst von Konzept 6 („Löschen“) ab; Löschen nur nach
  ausdrücklicher Bestätigung des Autors.

**Summe:** etwa 18–25 Arbeitsblöcke plus Prüfungen unter Windows. U1 und U2 können **nach U1a** parallel laufen;
U3 braucht U1, U4 braucht U3, U5 braucht U4, U6 braucht U2 und U5.

```
U0 ── U1a ─┬─ U1 ── U3 ── U4 ── U5 ─┐
           └─ U2 ───────────────────┴─ U6 (Prüfen-Oberfläche, Ablösung)
```

**Einordnung in die Stände:** U0–U6 kommen **vor Stand 5** (MCP-Server, Eigenschaften, Terminal, Explorer-Menü). Vorschlag:
Stand 5 in der Zählung beibehalten und die Umzugsschritte als eigene Reihe „U“ führen (wie die Stufen A–F), damit die vorhandenen
Verweise auf „Stand 5“ in Plänen und Prüflisten stimmen. Die Konzeptabschnitte 5.9 und 6 werden bei U0 angepasst.

---

## 4. Risiken

| Risiko | Wirkung | Gegenmaßnahme |
|---|---|---|
| Beide Programme sichern dieselben Aufträge | doppelter/veralteter lokaler Stand, falsche Versionen | gemeinsamer Datenordner + vorhandene `sicherung.lock` bis zur Ablösung (U5) |
| Prüfkern ohne Unit-Tests | Umbau bricht Audit/Umbenennen/Zurücknehmen unbemerkt | Charakterisierungstests vor dem Umbau (U2) |
| Übernahme liest DPAPI-Daten nicht (andere Entropie, anderer Benutzer) | Cloud-Konten müssen neu angemeldet werden | Leser für alte Entropie; Fallback „neu anmelden“ mit klarer Meldung |
| Avalonia-Oberfläche des Ziel-Assistenten (Browser-Anmeldung, Google-Client-ID) | höchster Einzelaufwand, Windows-Eigenheiten | als eigener Teilschritt in U3, früh mit echten Konten prüfen |
| `Native` bleibt Windows-gebunden | Kern nicht auf Mac/Linux lauffähig | bewusst in Kauf genommen; Umbau auf `IFileSystem` erst, wenn Mac ansteht |
| Nullable `disable` im neuen Projekt | Warnungsflut beim späteren Einschalten | dateiweise einschalten, wenn eine Datei ohnehin angefasst wird |
| Tests in der Cloud: ~300 Windows-abhängige ai.TRI-Tests laufen unter Linux nicht; UI-Suite > 30 min | Fehler fallen erst unter Windows auf | `tools\test.ps1` unter Windows je U-Schritt ist Pflicht; in der Cloud nur betroffene Klassen gegen `main` vergleichen |
| Begriffskollisionen (zwei „Jobs“, zwei „Vergleiche“, zwei „Spiegel“) | Verwirrung in Oberfläche und Code | Begriffe festlegen (Abschnitt 5) und in `lang` vereinheitlichen |
| Sprachdateien zusammenführen (AM de/en 1.981/1.452, ai.TRI 2.809/2.460 Zeilen) | doppelte/abweichende Übersetzungen | gleiches Verfahren; `lang.ps1` meldet Doppelte; Abweichungen einmal von Hand klären |
| Früher Umzug bindet Kraft, die sonst in Stand 5 ginge | MCP-Server kommt später | bewusste Entscheidung des Autors; U1/U2 sind ohne sichtbaren Nutzen – nicht zu lange davor verweilen |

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

## 6. Offene Entscheidungen für den Autor

1. Geschichte mitnehmen (`filter-repo`, empfohlen) oder Kopie mit Herkunftsvermerk?
2. Parallelbetrieb: beide Programme auf demselben Datenordner bis zur Ablösung (empfohlen) oder sofortige Kopie mit Stilllegen der Aufträge im ArchiveManager?
3. Reihenfolge der Oberflächen: **Sichern zuerst** (empfohlen: täglicher Nutzen, Kern schon sauber getrennt) oder Prüfen zuerst?
4. Altes Repository am Ende archivieren (empfohlen) oder löschen?
5. Zählung: Umzug als Reihe „U0–U6“ vor Stand 5 (empfohlen) oder Stände neu nummerieren?
