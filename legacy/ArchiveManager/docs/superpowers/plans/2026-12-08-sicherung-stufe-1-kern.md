# Sicherung Stufe 1 (Kern) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Ein Sicherungsjob überträgt einen oder mehrere Quellordner im normalen Format (lesbare Dateien + Versionsordner + Zeitreise-Index) per rclone auf ein lokales Ziel oder eine Netzwerkfreigabe; Start über `--cli job <Name>`, Protokoll je Lauf.

**Architecture:** Neue Dateien `src/Backup*.cs` neben dem bestehenden Code (Namespace `ToxArchiv`). Das Programm liest die Quelle selbst (wie das Audit über `Native.List`), vergleicht mit dem lokal gespeicherten Index des letzten Laufs und lässt rclone nur die Änderungen verschieben (Versionieren) und kopieren. Ein Abgleichlauf (`full=1`, oder wenn kein lokaler Index existiert) nutzt `rclone sync --backup-dir`. Am Ziel liegen Stands-Index und Verschiebe-Journal je Lauf als unveränderliche Dateien.

**Tech Stack:** .NET 10 WinForms-exe (bestehend), System.Text.Json, rclone.exe (mitgeliefert, nicht im Git), xUnit-Testprojekt (neu).

**Spec:** `docs/superpowers/specs/2026-12-08-sicherung-und-synchronisation-design.md` – Stufe 1 aus Abschnitt 7. Umgesetzte Anforderungen: AN-01 (ohne Auslöser/Regeln/Geheimnisse), AN-02, AN-03 (nur lokale Ordner/Laufwerke und UNC), AN-05, AN-06 (Teil normales Format), AN-10, AN-11, AN-13 (Fortsetzen), AN-14 (zweistufig), AN-71, AN-80 (Protokoll, ohne Anzeige im Fenster), AN-92 (`job`), AN-93, AN-94, AN-95 (nur rclone), AN-96.

**Nicht in Stufe 1** (spätere Stufen): Oberfläche „Prüfen | Sichern“ und Job-Dialog (Stufe 2 mit dem Ziel-Assistenten – bis dahin wird `jobs.json` von Hand bzw. per Test angelegt), Cloud-Ziele, Vorprüfung mit dem Audit (AN-07, Stufe 2), restic, Infobereich, Wiederherstellen, Massenänderungsschutz, Prüfung, Regeln, E-Mail.

## Global Constraints

- Ziel-Ablage fest: `aktuell/<Quelle>/…`, `versionen/<JJJJ-MM-TT_HHMMSS>/<Quelle>/…`, `_archivemanager/staende/<Stempel>.tsv.gz`, `_archivemanager/verschoben/<Stempel>.tsv`, `_archivemanager/protokolle/<Stempel>.txt`, `LIESMICH.txt` (AN-10). Die Namen `aktuell`, `versionen`, `_archivemanager` sind sprachunabhängig und ändern sich nie.
- Stempel = Ortszeit des Laufbeginns, Format `yyyy-MM-dd_HHmmss`.
- Job- und Laufdaten im Benutzer-Datenordner `%APPDATA%\CSS ArchiveManager` (Spec AN-30, Entscheidung Konzept); in Tests über `BackupPaths.DataDirOverride` bzw. CLI `data=<Ordner>` umlenkbar. **Nie** im Projekt-/exe-Ordner (öffentliches Repo, AN-96).
- rclone.exe liegt in `tools\rclone.exe` neben der exe, wird vom Build geladen und per SHA-256 geprüft, ist per `.gitignore` ausgeschlossen (AN-95). rclone wird immer mit eigener, leerer Konfigurationsdatei `--config <DataDir>\rclone.conf` gestartet.
- Alle sichtbaren Texte über `L.T`/`L.F` (Deutsch als Schlüssel), danach `tools\lang.ps1`, neue Nummern in `lang\en.txt`, technische Zeichenketten (rclone-Argumente, Dateinamen) in `lang\skip.txt` (AN-94).
- Tests und die exe nie direkt vom Netzlaufwerk ausführen, sondern aus einer lokalen Kopie (`tools\test.ps1`, Task 1).
- Version am Ende in der csproj auf `1.6.0` erhöhen (einzige Quelle der Versionsnummer).
- Commit-Nachrichten mit `git commit -F <Datei>`, Schlusszeile `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.

## Review Focus

1. **Lange Pfade und Sonderzeichen** (> 260 Zeichen, `[`, `{`, `#`, `*`-ähnliche Zeichen, Emoji, Leerzeichen am Namensende): werden übertragen, versioniert und im Index exakt geführt → Test in Task 7.
2. **Gesperrte Datei in der Quelle** (anderes Programm hält sie exklusiv offen): Lauf endet mit Warnung, alle anderen Dateien sind übertragen, der neue Index führt für diese Datei den **alten** Eintrag (bzw. keinen, wenn neu) – beim nächsten Lauf wird sie erneut versucht → Test in Task 7.
3. **Ziel nicht erreichbar** (USB abgezogen, Freigabe fehlt): Lauf bricht vor jeder Änderung ab, lokaler Index unverändert, Rückgabe 14, verständliche Meldung im Protokoll → Test in Task 9.
4. **Nur Groß-/Kleinschreibung geändert** (`Rechnung.pdf` → `rechnung.pdf`): Das Ziel trägt danach die neue Schreibweise, die alte steht im Versionsordner → Test in Task 4 (Diff) und Task 7 (Lauf).
5. **Abbruch mitten im Lauf** (nach dem Versionieren, vor dem Kopieren): Der nächste Lauf läuft fehlerfrei durch, nichts geht verloren, das Journal verzeichnet jede verschobene Version genau einmal → Test in Task 7.

---

### Task 1: Testprojekt, rclone-Bereitstellung, Testskript

**Files:**
- Create: `tests/ArchiveManager.Tests/ArchiveManager.Tests.csproj`, `tests/ArchiveManager.Tests/ToolsTests.cs`, `tests/ArchiveManager.Tests/TestDir.cs`
- Create: `tools/get-tools.ps1`, `tools/test.ps1`
- Modify: `build.cmd` (vor `dotnet publish`: `powershell -ExecutionPolicy Bypass -File tools\get-tools.ps1`, bei Fehler abbrechen; nach dem Kopieren der exe nichts weiter)
- Modify: `.gitignore` (ergänzen: `tools/*.exe`, `tools/licenses/`, `tests/**/bin/`, `tests/**/obj/`)
- Modify: `CSS ArchiveManager.csproj` (nichts aus `tests\` kompilieren – ist durch `src\*.cs` schon gegeben; prüfen)

**Interfaces:**
- Produces: `TestDir : IDisposable` (legt unter `%TEMP%\cssam-tests\<Guid>` einen Ordner an, `string Path`, `string Make(string rel, string content, DateTime? mtime = null)`, löscht beim Dispose); `BackupPaths.Rclone` (Task 2) wird in `ToolsTests` noch nicht genutzt – hier direkt `tools\rclone.exe` relativ zum Repo-Wurzelordner (`TestEnv.RepoRoot`, aus dem Pfad der Test-dll nach oben gesucht bis `CSS ArchiveManager.csproj`).

- [ ] **Step 1:** `tools/get-tools.ps1` schreiben: Version und SHA-256 als Konstanten oben im Skript (`$RcloneVersion`, `$RcloneZipSha256`) – die aktuelle stabile rclone-Version von rclone.org eintragen und die Prüfsumme aus deren `SHA256SUMS` übernehmen. Lädt `https://downloads.rclone.org/v<ver>/rclone-v<ver>-windows-amd64.zip` nur, wenn `tools\rclone.exe` fehlt oder `rclone version` eine andere Version meldet; prüft die Zip-Prüfsumme (bei Abweichung Abbruch mit Exit 1, nichts entpacken); entpackt in ein frisches Temp-Verzeichnis und kopiert nur `rclone.exe` nach `tools\` sowie die Lizenz nach `tools\licenses\rclone-LICENSE.txt`.
- [ ] **Step 2:** `tools/test.ps1` schreiben: spiegelt `src`, `lang`, `tests`, `tools`, `CSS ArchiveManager.csproj` per `robocopy /MIR` nach `%LOCALAPPDATA%\Temp\cssam-build` und führt dort `dotnet test tests\ArchiveManager.Tests -c Debug` aus; gibt dessen Exit-Code zurück.
- [ ] **Step 3:** Testprojekt anlegen (`net10.0-windows`, `UseWindowsForms` true, `ProjectReference` auf `..\..\CSS ArchiveManager.csproj`; PackageReferences **direkt in die csproj schreiben**, nicht `dotnet add package`: `Microsoft.NET.Test.Sdk`, `xunit`, `xunit.runner.visualstudio` in aktuellen stabilen Versionen). Ein Test:

```csharp
[Fact] public void Rclone_IsProvided_AndRuns()
{
    string exe = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
    Assert.True(File.Exists(exe));
    var r = RunProcess(exe, "version");   // Hilfsfunktion in TestDir.cs
    Assert.Equal(0, r.ExitCode);
    Assert.StartsWith("rclone v", r.StdOut);
}
```

- [ ] **Step 4:** `powershell -File tools\get-tools.ps1` ausführen → Exit 0, `tools\rclone.exe` vorhanden; ein zweiter Aufruf lädt nichts erneut.
- [ ] **Step 5:** `powershell -File tools\test.ps1` → 1 Test bestanden.
- [ ] **Step 6:** `git status` zeigt **kein** `rclone.exe`; Commit „Testprojekt und rclone-Bereitstellung“.

### Task 2: Job-Modell und Ablage

**Files:**
- Create: `src/BackupJob.cs`
- Test: `tests/ArchiveManager.Tests/JobStoreTests.cs`

**Interfaces:**
- Produces:
  - `public enum BackupFormat { Files, Restic }`, `public enum BackupDirection { OneWay }`
  - `public class BackupTarget { public string Id; public string Name; public string Path; }` (Path = lokaler Pfad oder UNC; Id = kurze Guid, stabil)
  - `public class BackupJob { public string Id; public string Name; public List<string> Sources; public List<BackupTarget> Targets; public BackupFormat Format = Files; public BackupDirection Direction = OneWay; public List<string> Excludes; public bool ExcludeJunk = true; public bool DownloadOnline = false; public bool Hash = true; public bool Active = true; }`
  - `public static class JobStore { public static List<BackupJob> Load(); public static void Save(List<BackupJob> jobs); public static BackupJob Find(string nameOrId); }` – Datei `<DataDir>\jobs.json`, UTF-8, eingerückt; fehlende Datei = leere Liste; Speichern atomar (temporäre Datei, dann ersetzen).
  - `public static class BackupPaths { public static string DataDirOverride; public static string DataDir { get; } /* Override oder %APPDATA%\CSS ArchiveManager, wird angelegt */ public static string Rclone { get; } /* <Application.StartupPath>\tools\rclone.exe; in Tests über RcloneOverride */ public static string RcloneOverride; public static string TargetState(string jobId, string targetId); /* <DataDir>\stand\<jobId>\<targetId>, wird angelegt */ }`

- [ ] **Step 1:** Tests schreiben: `SaveLoad_RoundTrip` (Job mit 2 Quellen, 2 Zielen, Excludes → Speichern, Laden, alle Felder gleich); `Load_MissingFile_ReturnsEmpty`; `Find_ByNameIgnoresCase_AndById`; `DataDir_UsesOverride`.
- [ ] **Step 2:** `tools\test.ps1` → FAIL (Typen fehlen).
- [ ] **Step 3:** `src/BackupJob.cs` implementieren (System.Text.Json, `IncludeFields = true`, Enums als Text).
- [ ] **Step 4:** `tools\test.ps1` → PASS.
- [ ] **Step 5:** Commit „Sicherung: Job-Modell und Ablage“.

### Task 3: Ausschlussregeln und rclone-Filter

**Files:**
- Create: `src/BackupExclude.cs`
- Test: `tests/ArchiveManager.Tests/ExcludeTests.cs`

**Interfaces:**
- Produces: `public sealed class ExcludeRules { public ExcludeRules(IEnumerable<string> patterns, bool junk, string quarantineDir); public bool Matches(string rel, bool isDir, string fullPath); public List<string> ToRcloneFilter(IEnumerable<string> exactRelPaths); public static string Escape(string rel); }`
- Regeln (festgelegt): `rel` mit `/` als Trenner, ohne führenden `/`. Muster ohne `/` gelten für den Namen auf jeder Ebene (`*.tmp`, `Thumbs.db`); Muster mit `/` am Ende sind Ordner (`Temp/` schließt den Ordner samt Inhalt aus, auf jeder Ebene); Muster mit `/` in der Mitte gelten relativ zur Quellwurzel. `*` und `?` wie gewohnt, ohne Groß-/Kleinschreibung. `junk=true` nimmt alles aus, wofür `Rules.JunkReason(name, isDir) != null`. Ein Eintrag, dessen `fullPath` dem Quarantäne-Ordner entspricht oder darin liegt, ist immer ausgeschlossen.
- `ToRcloneFilter` erzeugt Zeilen im rclone-Filterformat: für jedes Muster die gleichwertige `- `-Regel (`*.tmp` → `- *.tmp`, `Temp/` → `- Temp/**`, `a/b/` → `- /a/b/**`), für jeden exakten Pfad `- /` + `Escape(rel)`, am Ende nichts weiter (alles andere ist eingeschlossen). `Escape` setzt `\` vor `\ [ ] { } * ? `.

- [ ] **Step 1:** Tests: `Name_Pattern_AnyLevel` (`*.tmp` trifft `a/b/x.TMP`), `Folder_Pattern` (`Temp/` trifft Ordner `x/Temp` und nicht Datei `Temp`), `Rooted_Pattern` (`a/b/` trifft `a/b`, nicht `x/a/b`), `Junk_Uses_Rules` (`Thumbs.db` ausgeschlossen bei junk=true, eingeschlossen bei false), `Quarantine_AlwaysExcluded`, `Escape_SpecialChars` (`Escape("a[1]/{x}*?.pdf") == @"a\[1\]/\{x\}\*\?.pdf"`), `Filter_Lines` (genaue Zeilen für die drei Mustertypen + einen exakten Pfad).
- [ ] **Step 2:** FAIL. **Step 3:** implementieren. **Step 4:** PASS.
- [ ] **Step 5:** Commit „Sicherung: Ausschlussregeln“.

### Task 4: Quelle einlesen und Änderungen ermitteln

**Files:**
- Create: `src/BackupScan.cs`
- Test: `tests/ArchiveManager.Tests/ScanDiffTests.cs`

**Interfaces:**
- Consumes: `ExcludeRules` (Task 3), `Native.List`, `FsEntry.IsCloudPlaceholder`, `FsEntry.IsLink`
- Produces:
  - `public sealed class IndexEntry { public string Rel; public long Size; public long WriteTime; public string Hash; public bool Online; }` (Rel = `<Quellname>/<Pfad>` mit `/`; WriteTime = FILETIME UTC; Hash = `"sha256:<hex>"` oder leer)
  - `public static class SourceScan { public static List<IndexEntry> Scan(string sourceRoot, string sourceName, ExcludeRules rules, bool downloadOnline, Progress p, List<string> warnings); public static string SourceName(string sourceRoot, IEnumerable<string> taken); }` – nur Dateien (Ordner werden nicht geführt), Verknüpfungen/Reparse-Links übersprungen; Platzhalter: `Online = true`, nicht gelesen. Lesefehler eines Ordners → Warnung, weiter. `SourceName` = letzter Ordnername, bei Kollision `Name (2)`, `Name (3)` …
  - `public sealed class ChangeSet { public List<IndexEntry> New, Changed, Deleted, Online, Unchanged; public static ChangeSet Diff(IReadOnlyDictionary<string, IndexEntry> last, List<IndexEntry> now); }`
- Diff-Regeln: Schlüssel ohne Groß-/Kleinschreibung. Online-Einträge der Quelle → `Online` (nie New/Changed); hat `last` einen Eintrag, wird er unverändert weitergeführt. Gleicher Schlüssel, aber andere Schreibweise des Rel → `Changed` (alte Schreibweise wird versioniert). Größe oder WriteTime anders → `Changed`. In `last`, aber nicht in `now` → `Deleted`.

- [ ] **Step 1:** Tests: `Scan_ListsFiles_WithRelPaths` (drei Dateien in zwei Ebenen → Rel `Q/a.txt`, `Q/sub/b.txt` …), `Scan_SkipsExcluded`, `Scan_MarksPlaceholder_Online` (Attribut 0x400000 per `File.SetAttributes` nicht setzbar → über eine interne Überladung `Scan(..., Func<string, List<FsEntry>> lister)` mit gefälschtem Eintrag testen), `SourceName_Collision`, `Diff_New_Changed_Deleted`, `Diff_CaseOnlyRename_IsChanged`, `Diff_Online_KeepsLastEntry_NotDeleted`.
- [ ] **Step 2:** FAIL. **Step 3:** implementieren (rekursiv mit `Native.List`, Ordnerpfade über `Native.Join`). **Step 4:** PASS.
- [ ] **Step 5:** Commit „Sicherung: Quelle einlesen und Änderungen ermitteln“.

### Task 5: Stands-Index, Verschiebe-Journal, Zeitreise-Auflösung

**Files:**
- Create: `src/BackupIndex.cs`
- Test: `tests/ArchiveManager.Tests/IndexTests.cs`

**Interfaces:**
- Consumes: `IndexEntry` (Task 4)
- Produces:
  - `public sealed class StateIndex { public string Stamp; public Dictionary<string, IndexEntry> Files /* OrdinalIgnoreCase */; public void Write(Stream s); public static StateIndex Read(Stream s); }` – gzip-TSV, erste Zeile `#CSAM-STAND 1\t<Stamp>`, dann `Rel\tSize\tWriteTime\tHash\tOnline(0/1)`; Tabs/Zeilenumbrüche in Rel sind unter Windows unmöglich, trotzdem beim Schreiben ablehnen (Exception).
  - `public sealed class MoveRecord { public string Stamp; public string Rel; public long Size; public long WriteTime; }`; `public static class MoveJournal { public static void Write(Stream s, IEnumerable<MoveRecord> recs); public static List<MoveRecord> Read(Stream s); }` – TSV, Kopfzeile `#CSAM-VERSCHOBEN 1`.
  - `public static class TimeTravel { public static string Locate(StateIndex state, string rel, IEnumerable<MoveRecord> moves); }` → `null` (nicht im Stand), `"aktuell/<Rel>"` oder `"versionen/<MoveStamp>/<Rel>"`.
- Algorithmus `Locate` (bestimmt die Zeitreise, AN-11): Eintrag E aus `state.Files[rel]`; gesucht sind Journal-Einträge mit gleichem Rel (ohne Groß-/Kleinschreibung), gleicher Size, gleicher WriteTime und `Stamp > state.Stamp` (Ordinal-Vergleich der Stempel); gibt es einen, gilt der mit dem kleinsten Stamp → Versionsordner (mit der Schreibweise des Journal-Eintrags); sonst `aktuell`. Die Identitätsprüfung über Größe und Zeit verhindert, dass eine Version einer fremden Geschichte (Ersatzziel, Spec AN-52) getroffen wird.

- [ ] **Step 1:** Tests: `StateIndex_RoundTrip`, `Journal_RoundTrip`, `Locate_Unchanged_IsCurrent`, `Locate_ChangedLater_IsVersionFolder` (Stand T1 mit v1; Journal T2 verschiebt v1 → `versionen/T2/…`), `Locate_IgnoresForeignVersion` (Journal T2 enthält gleiche Rel mit anderer Size → weiter `aktuell` bzw. der passende spätere Eintrag), `Locate_PicksEarliestMatching`, `Locate_NotInState_ReturnsNull`.
- [ ] **Step 2:** FAIL. **Step 3:** implementieren. **Step 4:** PASS.
- [ ] **Step 5:** Commit „Sicherung: Index, Journal, Zeitreise“.

### Task 6: rclone-Aufruf

**Files:**
- Create: `src/Rclone.cs`
- Test: `tests/ArchiveManager.Tests/RcloneTests.cs`

**Interfaces:**
- Consumes: `BackupPaths.Rclone`, `BackupPaths.DataDir`, `Progress`
- Produces: `public sealed class RcloneResult { public int ExitCode; public List<string> Errors; public List<string> FailedRel; public long Bytes; public long Transfers; }`; `public sealed class Rclone { public Rclone(string exe, string configFile); public RcloneResult Run(IList<string> args, Progress p); }`
- Verhalten: hängt immer `--config <configFile> --use-json-log --log-level INFO --stats 2s --stats-log-level NOTICE` an; liest stderr zeilenweise als JSON; `level=error` → `Errors` (Text) und, wenn ein `object`-Feld vorhanden ist, `FailedRel`; `stats`-Objekte → `Bytes`, `Transfers`, und `p.Text` mit „{0} von {1} übertragen“. `p.Cancel` → Prozess beenden (Kill des Prozessbaums), ExitCode dann `-1`. Argumente einzeln über `ProcessStartInfo.ArgumentList` (keine Zeichenketten-Verkettung).

- [ ] **Step 1:** Tests (lokale Ordner, echtes rclone): `Copy_TwoFiles_ReportsTransfers` (`copy src dst` → ExitCode 0, Transfers 2, Dateien vorhanden), `Error_IsCollected` (Quelle existiert nicht → ExitCode ≠ 0, `Errors` nicht leer), `Cancel_KillsProcess` (großer Kopiervorgang mit `--bwlimit 1k`, nach 1 s `Cancel` → ExitCode -1 innerhalb von 5 s).
- [ ] **Step 2:** FAIL. **Step 3:** implementieren. **Step 4:** PASS.
- [ ] **Step 5:** Commit „Sicherung: rclone-Aufruf“.

### Task 7: Regulärer Lauf ins normale Format

**Files:**
- Create: `src/BackupRun.cs`
- Test: `tests/ArchiveManager.Tests/RunTests.cs`

**Interfaces:**
- Consumes: Tasks 2–6
- Produces:
  - `public sealed class RunOptions { public bool Full; public bool DryRun; public DateTime Now = DateTime.Now; /* nur für Tests: */ public string FailAfter; }` (`FailAfter = "move"` bricht nach dem Versionieren mit Exception ab – Testhaken für Review Focus 5)
  - `public sealed class RunReport { public string JobName, TargetName, Stamp; public DateTime Start, End; public int New, Changed, Versioned, Deleted, Skipped, Online; public long Bytes; public List<string> Warnings, Errors; public bool Full, DryRun; public RunResult Result; }`; `public enum RunResult { Ok, Warnings, Failed, TargetUnreachable }`
  - `public static class BackupRunner { public static RunReport Run(BackupJob job, BackupTarget target, RunOptions o, Progress p); }`
  - `public static class TargetLayout { public const string Current = "aktuell", Versions = "versionen", Meta = "_archivemanager"; }`
- Ablauf regulärer Lauf (festgelegt):
  1. Ziel prüfen (`Native.CanWriteDir` auf `target.Path`); nein → `TargetUnreachable`, sonst nichts tun.
  2. Lokalen letzten Index `<TargetState>\letzter.tsv.gz` laden; fehlt er → Abgleichlauf (Task 8).
  3. Liegt `<TargetState>\offen.tsv` vor (abgebrochener Lauf), dessen Stempel übernehmen und dessen Verschiebeliste als „schon verschoben, falls nicht mehr in `aktuell`“ behandeln.
  4. Alle Quellen einlesen, `ChangeSet.Diff`.
  5. Verschiebeliste (Changed + Deleted, Rel in der **alten** Schreibweise) **vor** dem Verschieben nach `offen.tsv` schreiben; dann pro Quelle `rclone move <Ziel>/aktuell/<Q> <Ziel>/versionen/<Stempel>/<Q> --files-from-raw <Liste> --no-traverse`. Einträge, die in `aktuell` fehlen und in `offen.tsv` stehen, gelten als erledigt.
  6. Pro Quelle `rclone copy <Quellordner> <Ziel>/aktuell/<Q> --files-from-raw <Liste New+Changed> --no-traverse`; bei `Hash` die SHA-256 dieser Dateien selbst berechnen (vorhandene Hash-Routine aus `Content.cs` wiederverwenden bzw. dorthin auslagern).
  7. Neuen Index bilden: Unchanged + Online (mit altem Eintrag) + erfolgreich kopierte New/Changed; für Dateien in `FailedRel` den alten Eintrag behalten (New ohne alten Eintrag weglassen) und als Warnung melden.
  8. Auf das Ziel schreiben: `_archivemanager/staende/<Stempel>.tsv.gz`, `_archivemanager/verschoben/<Stempel>.tsv` (nur wenn etwas verschoben wurde), `LIESMICH.txt` (falls fehlend; Text Deutsch und Englisch, siehe Spec AN-71: Aufbau der Ordner und Wiederherstellen per Explorer – „aktuellen Stand aus `aktuell` kopieren, ältere Versionen liegen in `versionen/<Datum>`; welche Datei zu welchem Stand gehörte, steht in `_archivemanager/staende`“). Erst danach lokal `letzter.tsv.gz` ersetzen und `offen.tsv` löschen.
  9. `DryRun`: Schritte 1–4, Zählwerte und Listen in den Bericht, nichts verschieben/kopieren/schreiben.

- [ ] **Step 1:** Tests (alle mit `TestDir`, Quelle und Ziel lokal, `BackupPaths.DataDirOverride` auf Testordner):
  - `FirstRun_CopiesAll_WritesIndexAndReadme`
  - `SecondRun_ChangedFile_IsVersioned` (Datei ändern, Lauf 2 → `aktuell` neu, `versionen/<T2>/…` alt, Journal 1 Eintrag, `TimeTravel.Locate(stand T1, rel, journal) == "versionen/<T2>/…"`)
  - `DeletedFile_MovesToVersions`
  - `TwoSources_GetOwnSubfolders`
  - `LongPath_And_SpecialChars_RoundTrip` (Review Focus 1: Pfad > 300 Zeichen und Name `a[1] {b} #ü😀 .pdf`, zwei Läufe mit Änderung)
  - `LockedSourceFile_KeepsOldEntry_Warns` (Review Focus 2: `FileShare.None` offen halten)
  - `CaseOnlyRename_TargetGetsNewCase` (Review Focus 4)
  - `Abort_AfterMove_NextRunCompletes` (Review Focus 5: `FailAfter="move"`, dann normaler Lauf → Ergebnis Ok, Ziel entspricht der Quelle, Journal ohne doppelte Einträge)
  - `DryRun_ChangesNothing`
- [ ] **Step 2:** FAIL. **Step 3:** implementieren. **Step 4:** PASS.
- [ ] **Step 5:** Commit „Sicherung: regulärer Lauf ins normale Format“.

### Task 8: Abgleichlauf

**Files:**
- Modify: `src/BackupRun.cs`
- Test: `tests/ArchiveManager.Tests/FullRunTests.cs`

**Interfaces:**
- Consumes: Task 7 (`BackupRunner.Run` mit `o.Full = true` oder fehlendem lokalem Index)
- Ablauf (festgelegt): pro Quelle Filterdatei aus `ExcludeRules.ToRcloneFilter(<Rel der Online-Einträge und der beim Einlesen übersprungenen Dateien, ohne Quellpräfix>)` schreiben; `rclone sync <Quellordner> <Ziel>/aktuell/<Q> --backup-dir <Ziel>/versionen/<Stempel>/<Q> --filter-from <Datei>` (ohne `--delete-excluded`, damit ausgeschlossene Platzhalter am Ziel bleiben, Spec AN-06). Danach Journal aus `rclone lsjson -R --files-only <Ziel>/versionen/<Stempel>` bilden (Size, ModTime → FILETIME). Index aus dem Einlesen der Quelle; Hash aus dem alten lokalen Index übernehmen, wenn Size und WriteTime gleich sind, sonst neu berechnen (bei `Hash = true`). Schreiben wie Task 7 Schritt 8.

- [ ] **Step 1:** Tests: `Full_DetectsTargetDrift` (Datei in `aktuell` von Hand gelöscht → regulärer Lauf merkt es nicht, Abgleichlauf stellt sie wieder her), `Full_WithoutLocalIndex_Works` (lokalen Datenordner leeren, Lauf → Ok, Index vollständig), `Full_And_Regular_SameResult` (zwei identische Ausgangslagen, einmal regulär, einmal Abgleich → gleicher Inhalt von `aktuell`, gleiche Rel-Menge im Index, gleiche Dateien in `versionen`), `Full_KeepsOnlinePlaceholdersAtTarget`.
- [ ] **Step 2:** FAIL. **Step 3:** implementieren. **Step 4:** PASS.
- [ ] **Step 5:** Commit „Sicherung: Abgleichlauf“.

### Task 9: Protokoll, Kommandozeile, Sprachen, Version

**Files:**
- Create: `src/BackupLog.cs`
- Modify: `src/Program.cs` (in `Cli` vor dem Scanner-Zweig: `if (fn == "job") return BackupCli.Run(a[2], kv);`; `Main`: `--cli job` braucht nur 3 Argumente – Bedingung `args.Length >= 3` gilt schon)
- Modify: `lang/en.txt`, `lang/skip.txt`, `CSS ArchiveManager.csproj` (`<Version>1.6.0</Version>`), `README.md` (Abschnitt „Sichern (Vorschau, Kommandozeile)“: `jobs.json`-Beispiel ohne echte Pfade, Aufruf)
- Test: `tests/ArchiveManager.Tests/CliTests.cs`

**Interfaces:**
- Consumes: Tasks 2, 7, 8
- Produces: `public static class BackupLog { public static string Format(RunReport r); public static string WriteLocal(RunReport r); /* <DataDir>\protokolle\<jobId>\<Stempel>.txt */ }`; `public static class BackupCli { public static int Run(string jobName, IDictionary<string, string> kv); }`
- Protokolltext (über `L.T`/`L.F`): Job, Ziel, Beginn, Ende, Dauer, Art (regulär/Abgleich/Probelauf), Zählwerte neu/geändert/versioniert/gelöscht/übersprungen/nur online, Datenmenge, Warnungen, Fehler, Ergebnis. Kopie nach `_archivemanager/protokolle/<Stempel>.txt` am Ziel (außer bei Probelauf und unerreichbarem Ziel).
- CLI: `--cli job <Name|Id> [ziel=<Name|Id>] [full=1] [dryrun=1] [data=<Ordner>] [lang=de|en]`; ohne `ziel` alle Ziele nacheinander. Rückgabe: 0 = alle Ok, 13 = mindestens ein Ziel mit Warnungen/Fehlern, 14 = mindestens ein Ziel nicht erreichbar (hat Vorrang vor 13), 3 = Job nicht gefunden, 4 = rclone fehlt. Ausgabe der Protokollpfade auf stdout.

- [ ] **Step 1:** Tests: `Cli_UnknownJob_Returns3`, `Cli_RunsAllTargets_Returns0_WritesLogs` (Job mit zwei lokalen Zielen), `Cli_UnreachableTarget_Returns14_IndexUnchanged` (Review Focus 3: Zielpfad auf nicht vorhandenes Laufwerk/UNC), `Log_ContainsCounts` (deutsch und mit `lang=en` englisch).
- [ ] **Step 2:** FAIL. **Step 3:** implementieren. **Step 4:** PASS.
- [ ] **Step 5:** `tools\lang.ps1` ausführen; neue Nummern in `lang\en.txt` übersetzen; technische Zeichenketten (rclone-Argumente, `aktuell`, `versionen`, Dateinamen, Kopfzeilen `#CSAM-…`) in `lang\skip.txt`; `tools\lang.ps1 -List` meldet nichts Fehlendes.
- [ ] **Step 6:** `build.cmd` → OK; exe in den Scratchpad kopieren (samt `tools\rclone.exe`) und dort `"CSS ArchiveManager.exe" --cli job Test data=<Testordner>` mit einem kleinen Testjob ausführen → Rückgabe 0, Protokoll lesbar; Hauptfenster startet unverändert (`--shot` mit einem Testordner wie bisher).
- [ ] **Step 7:** Commit „Sicherung Stufe 1: Protokoll und Kommandozeile, Version 1.6.0“; push.
