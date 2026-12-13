# Sicherung Stufe 3 (Verschlüsselung je Ziel) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Je Ziel lässt sich die Ablageart „verschlüsselt“ wählen; ein Lauf sichert alle Quellen des Auftrags als einen Stand in ein restic-Repository (lokal, Netz, Dropbox, OneDrive, Google Drive), mit Kennwort je Auftrag, Notfallblatt, Bestätigung, „Vorhandene Sicherung verbinden“ und Kennwortwechsel.

**Architecture:** Ein dritter Laufweg `ResticRunner` neben `RunTimeTravel` und `MirrorRunner`, eingehängt in `BackupRunner.RunLocked`. Was gesichert wird, bestimmt weiter `BackupRunner.ScanSources`; restic bekommt die fertige Dateiliste. Zähler, Probelauf und „gelöscht“ kommen aus dem lokalen Stand (`letzter.tsv.gz`, `ChangeSet.Diff`) wie bei den anderen Ablagearten, nicht aus der Ausgabe von restic. Cloud-Ziele erreicht restic über das mitgelieferte rclone mit der verschlüsselten Konfiguration des Programms. Kennwort, Repository-Kennung und Marke werden erst mit dem Speichern des Auftrags abgelegt.

**Tech Stack:** .NET 10 WinForms (bestehend), System.Text.Json, DPAPI (`ProtectedData`), rclone 1.76.0, **restic** (neu, `tools\restic.exe`, Version siehe Task 1), xUnit (bestehend).

**Spec:** `docs/superpowers/specs/2026-12-11-sicherung-stufe-3-verschluesselung-design.md` (freigegeben 2026-12-12). Grundlagen: `docs/superpowers/specs/2026-12-08-sicherung-und-synchronisation-design.md` (AN-12, AN-62), `docs/superpowers/specs/2026-12-09-sicherung-oberflaeche-cloud-design.md`, `docs/superpowers/plans/2026-12-10-offene-punkte-nach-stufe-2.md`.

## Global Constraints

- Stufe 3 ist **nur Sichern**: kein Wiederherstellen in der Oberfläche, keine Aufbewahrung (`forget`/`prune`), keine Schattenkopie, kein `check`, keine Vergleichsansicht für verschlüsselte Ziele. Keine ausgegrauten Platzhalter dafür.
- **Nichts Lesbares am verschlüsselten Ziel:** kein Protokoll, keine Verwaltungsdatei, kein Auftragsname. Der Zielordner enthält nur das restic-Repository.
- **Kennwort nie** in `jobs.json`, Protokollen, Meldungen, Argumenten, `CallLog` oder Zwischendateien. An restic nur über die Umgebung des Kindprozesses (`RESTIC_PASSWORD`, beim Schlüsseltausch zusätzlich eine zweite Variable, siehe Task 4).
- restic startet für Cloud-Ziele **nur** `BackupPaths.Rclone` mit `RcloneConfig.FilePath` und `RcloneConfig.Password()`; fremde `RESTIC_*`- und `RCLONE_*`-Variablen des Benutzers werden aus der Umgebung des Kindprozesses entfernt.
- Kein Lauf in ein verschlüsseltes Ziel ohne bestätigtes Notfallblatt – Oberfläche, Warteschlange und `--cli job` gleich.
- Ein Repository wird nur angelegt, wenn der Zielordner leer ist und das Ziel noch keine gemerkte Kennung hat. Sonst nie still neu anlegen.
- Stände tragen die Marke `csam-<Auftragskennung>` (bzw. die beim Verbinden übernommene) und den echten Rechnernamen (kein `--host`).
- Zwischenspeicher von restic: `%LOCALAPPDATA%\CSS ArchiveManager\restic-cache` (nicht im wandernden Profil); in Tests übersteuerbar.
- `--cli job` Rückgabewerte: bestehende unverändert; **neu** 19 Notfallblatt nicht bestätigt, 20 Kennwort fehlt oder passt nicht, 21 Sicherung am Ziel fehlt oder ist eine andere. Reihenfolge bei mehreren Zielen: 16 > 17 > 18 > 20 > 21 > 19 > 14 > 15 > 13 > 0. Rückgabewert 4 auch, wenn der Auftrag ein verschlüsseltes Ziel hat und `restic.exe` fehlt.
- Jede Stelle, die heute „Spiegel, sonst Zeitreise“ unterscheidet, behandelt `StoreMode.Encrypted` ausdrücklich (`switch` ohne stillen `default`-Zeitreise-Zweig).
- Neue Kernklassen (`Restic`, `ResticErrors`, `ResticRepo`, `ResticRunner`, `JobSecret`, `EmergencySheet`, `PasswordChange`) in eigenen Dateien ohne `System.Windows.Forms`. DPAPI nur in `JobSecret` (und wie bisher `RcloneConfig`, `Ai.cs`); Job-Objekt nur in `ChildJob`.
- Alle sichtbaren Texte über `L.T`/`L.F`; danach `tools\lang.ps1`, neue Nummern in `lang\en.txt`, technische Zeichenketten in `lang\skip.txt`. Das Notfallblatt erscheint in der Sprache der Oberfläche.
- Tests und exe nie vom Netzlaufwerk: `powershell -File tools\test.ps1`. Bildschirmfotos nur über `SaveShot`, nie `CopyFromScreen`.
- Zeilenenden beibehalten: `MainForm.cs`, `Dialogs.cs`, `lang\*.txt` CRLF (nur Edit/PowerShell, nie `sed -i`); `src\Backup*.cs`, neue `.cs` und Tests LF.
- Öffentliches Repository: keine persönlichen Namen, Pfade, Kontonamen; `tools\*.exe` nicht einchecken.
- Arbeiten im Worktree `%USERPROFILE%\cssam-worktrees\sicherung-stufe-3` (Zweig `sicherung-stufe-3` von `main`), git dort mit `GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0=safe.directory GIT_CONFIG_VALUE_0=<pfad>`; globale Git-Konfiguration nicht ändern. Commits mit `git commit -F <Datei>`, Schlusszeile `Co-Authored-By: Claude Fable 5.2 <noreply@anthropic.com>`. Kein Push, kein Merge, kein Tag ohne ausdrückliches OK des Autors.
- Version am Ende in der csproj auf `1.9.0`.

## Review Focus

1. **Leere Dateiliste** (Quelle leer oder alles ausgeschlossen): Lauf endet mit einer verständlichen Meldung bzw. einem leeren Stand, nie mit einer rohen restic-Fehlermeldung oder Ausnahme → Test in Task 5.
2. **Datei verschwindet zwischen Einlesen und Sichern** (steht in der Liste, ist weg): Stand wird angelegt, Lauf „mit Warnungen“, die Datei ist genannt → Test in Task 5.
3. **Ungewöhnliche Namen in der Dateiliste**: Umlaute, Leerzeichen/Punkt am Ende, eckige Klammern, `*`-ähnliche Vollbreite-Zeichen, Pfad über 260 Zeichen – jede Datei landet im Stand (Liste wird wörtlich, nicht als Muster gelesen) → Test in Task 5.
4. **Eingegebenes Kennwort mit Sonderzeichen** (Umlaute, Anführungszeichen, `%`, `$`, Leerzeichen innen): Lauf, Verbinden und die Befehle des Notfallblatts funktionieren; Leerzeichen am Anfang/Ende lehnt die Eingabe ab → Tests in Task 3 und Task 6.
5. **Programmpfad mit Leerzeichen** (z. B. `C:\Program Files\…\tools\rclone.exe`): restic startet das mitgelieferte rclone trotzdem → Test in Task 2.
6. **Zwei Quellen mit gleichem Ordnernamen** (`C:\a\Docs`, `D:\b\Docs`): beide vollständig im Stand, Zähler stimmen → Test in Task 5.

---

### Task 1: restic bereitstellen und Annahmen festnageln

**Files:**
- Modify: `tools/get-tools.ps1`, `build.cmd` (nur Meldungstext), `src/BackupJob.cs` (`BackupPaths`), `README.md` (Abschnitt Werkzeuge)
- Modify: überall, wo `rclone.exe` für Veröffentlichung/Release mitgenommen wird (`grep -rn "rclone.exe" --include=*.csproj --include=*.ps1 --include=*.cmd --include=*.md .`) – restic gleich behandeln
- Test: `tests/ArchiveManager.Tests/ToolsTests.cs`, neu `tests/ArchiveManager.Tests/ResticProbeTests.cs`

**Interfaces:**
- Produces: `BackupPaths.Restic` (Vorgabe `<exe-Ordner>\tools\restic.exe`), `BackupPaths.ResticOverride`, `BackupPaths.ResticCache` (Vorgabe `%LOCALAPPDATA%\CSS ArchiveManager\restic-cache`), `BackupPaths.ResticCacheOverride`.

- [ ] **Step 1: Version wählen.** Die aktuelle stabile restic-Version von `https://github.com/restic/restic/releases` (mindestens 0.17.1). Zip `restic_<Version>_windows_amd64.zip`, SHA-256 aus der `SHA256SUMS` desselben Releases. Lizenztext (BSD-2, Datei `LICENSE` des getaggten Stands) nach `tools\licenses\restic-LICENSE.txt`, ebenfalls mit fester Prüfsumme.
- [ ] **Step 2:** `get-tools.ps1` um restic ergänzen, gleiches Muster wie rclone (feste Version, Prüfsumme vor dem Entpacken, „bereits vorhanden“ über `restic version`). Die exe im Zip heißt `restic_<Version>_windows_amd64.exe` → als `tools\restic.exe` ablegen.
- [ ] **Step 3: Failing tests** in `ResticProbeTests.cs` – sie halten fest, worauf sich die folgenden Tasks stützen (gegen ein lokales Repository in `TestDir`; Kennwort über `RESTIC_PASSWORD`):
  - `Init_ThenCatConfig_ReturnsId`: `init` → `cat config` liefert JSON mit nicht leerem `id`.
  - `WrongPassword_ExitCode12`, `MissingRepo_ExitCode10`.
  - `Backup_FilesFromRaw_TakesNamesLiterally`: Datei `[a]*.txt` und `b .txt` (NUL-getrennte Liste) → beide im Stand (`ls latest --json`).
  - `Backup_MissingListedFile_ExitCode3_SnapshotCreated`.
  - `Backup_Json_SummaryHasSnapshotIdAndDataAdded`: letzte Zeile `message_type == "summary"`, Felder `snapshot_id`, `data_added`.
  - `Backup_Json_StatusHasBytesDoneTotalBytes`.
  - `KeyAdd_NewPasswordFromSecondSource_BothOpen` und `KeyRemove_OldNoLongerOpens` (welcher Schalter das neue Kennwort ohne Datei und ohne Argument übergibt, entscheidet dieser Test; Ergebnis im Kopfkommentar von `ResticRepo` festhalten).
  - `Snapshots_Json_FilterByTag`.
  - `Unlock_RemovesOnlyStale`: frische Sperrdatei eines anderen Rechnernamens bleibt.
  - `ToolsTests`: `Restic_VersionMatchesGetTools`, `Restic_LicensePresent` (wie die rclone-Fälle dort).
- [ ] **Step 4:** `powershell -File tools\get-tools.ps1`, dann `powershell -File tools\test.ps1` → Probe-Tests grün. Weicht ein Verhalten ab (anderer Rückgabewert, anderes Feld), den Test an das wirkliche Verhalten anpassen **und** die Abweichung oben in dieser Plandatei unter „Abweichungen“ notieren; spätere Tasks richten sich danach.
- [ ] **Step 5:** Commit „Sicherung: restic mitliefern, Verhalten festgehalten“.

### Task 2: Kindprozess-Baum und restic-Aufruf

**Files:**
- Modify: `src/ChildJob.cs`
- Create: `src/Restic.cs`, `src/ResticErrors.cs`
- Test: `tests/ArchiveManager.Tests/BeforeStage3Tests.cs` (ChildJob), neu `tests/ArchiveManager.Tests/ResticTests.cs`

**Interfaces:**
- Produces:
  - `ChildJob(bool includeChildren = false)`; `public static readonly ChildJob Tree = new ChildJob(true);` (nur `KillOnJobClose`, Enkel gehören dazu). `Shared` bleibt wie es ist.
  - `public sealed class ResticResult { public int ExitCode; public string StdOut = ""; public List<string> Errors; public List<string> FailedPaths; public long DataAdded; public string SnapshotId; public List<string> Args; }` (`ExitCode == -1`: abgebrochen)
  - `public sealed class Restic { public static Restic For(BackupTarget t, string password); public ResticResult Run(IList<string> args, Progress p); public readonly Dictionary<string,string> ExtraEnv; public readonly List<string> CallLog; internal Func<ResticResult, ResticResult> AfterRun; public static string RepoAddress(BackupTarget t); }` – `RepoAddress`: lokal/Netz der Pfad, Cloud `rclone:<Remote>:<Path>`.
  - `public enum ResticProblem { None, WrongPassword, NoRepository, Locked, Incomplete, Cancelled }`
  - `public static class ResticErrors { public static ResticProblem Classify(ResticResult r); public static RcloneProblem Transport(ResticResult r); public static string Text(ResticProblem p); public static string Detail(ResticResult r); }` – `Transport` reicht die Fehlertexte an `RcloneErrors.Classify(IEnumerable<string>)` weiter (Anmeldung abgelaufen, Speicher voll, gesperrt, nicht erreichbar).

- [ ] **Step 1: Failing tests:**
  - `ChildJob_Tree_KillsGrandchild`: `cmd /c ping -n 60 127.0.0.1` an `new ChildJob(true)` binden, `Dispose()` → auch `ping` ist beendet. Gegenprobe mit `new ChildJob(false)`: `ping` lebt (danach aufräumen).
  - `Run_PasswordOnlyInEnvironment`: nach einem Aufruf enthält weder `CallLog` noch `ResticResult.Args` das Kennwort.
  - `Run_DropsForeignResticAndRcloneVariables`: Testprozess setzt `RESTIC_REPOSITORY` und `RCLONE_CONFIG` auf Unsinn → Aufruf arbeitet trotzdem mit dem übergebenen Repository.
  - `Run_CloudViaLocalTypeRemote_Works`: verschlüsselte `rclone.conf` mit einem Remote vom Typ `local` (Hilfen aus `RemoteRunTests`), Ziel `Kind = Dropbox, Remote = <name>` → `init` und `cat config` gelingen.
  - `Run_RcloneInPathWithSpaces_Works`: `BackupPaths.RcloneOverride` auf eine Kopie von rclone unter `…\mit leer zeichen\rclone.exe`.
  - `Run_Cancel_KillsResticAndItsRclone`: `Progress.Cancel` während `backup` gegen das Cloud-Ersatzziel → `ExitCode == -1`, kein `restic`/`rclone`-Kindprozess mit diesem Repository bleibt.
  - `Run_RemoteNameMaskedInErrors`: Fehlertext nennt den Kontonamen bzw. „Cloud-Konto“, nie den Remote-Namen (`Rclone.Mask`).
  - `Classify_ExitCodes`: 12 → `WrongPassword`, 10 → `NoRepository`, 11 → `Locked`, 3 → `Incomplete`, -1 → `Cancelled`.
- [ ] **Step 2:** `tools\test.ps1` → neue Tests scheitern.
- [ ] **Step 3:** Umsetzen. `Restic.Run`: feste Zusätze `--json`, `--cache-dir <BackupPaths.ResticCache>`, `-r <RepoAddress>`, bei Cloud `-o rclone.program=<BackupPaths.Rclone>`; Umgebung: alle `RESTIC_*`/`RCLONE_*` entfernen, dann `RESTIC_PASSWORD`, bei Cloud `RCLONE_CONFIG`, `RCLONE_CONFIG_PASS`, zuletzt `ExtraEnv`. Prozess an `ChildJob.Tree` binden; Abbruch mit `Kill(true)`. stdout zeilenweise als JSON auswerten: `status` → `p.Stats(bytes_done, total_bytes, files_done)`, `error` → `Errors`/`FailedPaths`, `summary` → `DataAdded`, `SnapshotId`; alles andere sammelt `StdOut`.
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Sicherung: restic-Aufruf und Kindprozess-Baum“.

### Task 3: Datenmodell und Kennwortablage

**Files:**
- Modify: `src/BackupJob.cs`, `src/BackupStatus.cs` (`ModeText`), `src/JobForm.cs` (`ModeText`, `RemoveNote`), `src/BackupLog.cs` (`WriteTarget`), `src/JobCheck.cs`, `src/TargetCompare.cs`, `src/TargetWizard.cs` (nur die `mode ==`-Stellen)
- Create: `src/JobSecret.cs`
- Test: `tests/ArchiveManager.Tests/JobStoreTests.cs`, `BeforeStage3Tests.cs` (`Clone_CopiesEveryField_Deeply`), neu `tests/ArchiveManager.Tests/JobSecretTests.cs`

**Interfaces:**
- Produces:
  - `public enum StoreMode { TimeTravel, Mirror, Encrypted }`
  - `BackupTarget` zusätzlich: `public bool SheetConfirmed;` · `public string OldKeyId = "";` (Schlüssel, der nach einem Kennwortwechsel noch zu entfernen ist) · `[JsonIgnore] public string PendingRepoId, PendingTag;` (vom Assistenten beim Verbinden gesetzt, beim Speichern abgelegt)
  - `BackupJob` zusätzlich: `[JsonIgnore] public string PendingPassword;` · `[JsonIgnore] public bool HasEncrypted { get; }`
  - `public static class JobSecret { public static string Read(string jobId); public static bool Lost(string jobId); public static void Write(string jobId, string password); public static void Delete(string jobId); public static string Generate(); public static string EntryError(string password); public static void ApplyPending(BackupJob job); }`
    - Datei `<DataDir>\kennwort\<jobId>.pass`, DPAPI `CurrentUser`, Entropie `"CSS ArchiveManager restic"`, atomar geschrieben. `Read`: `null`, wenn die Datei fehlt oder sich nicht entschlüsseln lässt; ein Lesefehler (gesperrt, Zugriff verweigert) wirft – wie `RcloneConfig.ReadPassword`.
    - `Generate`: 6 Gruppen zu 5 Zeichen aus `ABCDEFGHJKLMNPQRSTUVWXYZ23456789`, mit `-` verbunden (150 Bit), aus `RandomNumberGenerator`.
    - `EntryError`: Text bei weniger als 12 Zeichen, bei Leerraum am Anfang/Ende, bei Steuerzeichen; sonst `null`.
    - `ApplyPending`: schreibt `PendingPassword` (falls gesetzt) und leert das Feld. Task 4 ergänzt: je Ziel `PendingRepoId`/`PendingTag` über `ResticRepo.WriteBinding` ablegen und leeren (Test dort: `ApplyPending_WritesBinding_ClearsFields`).
  - `BackupStatus.ModeText(StoreMode)` und `JobForm.ModeText` liefern für `Encrypted` `L.T("verschlüsselt")`.
  - `BackupLog.WriteTarget` gibt für `Encrypted` `null` zurück. `JobCheck.HasTimeTravel` bleibt genau „TimeTravel“. `TargetCompare.TargetDir`/`Place`/`Run` werfen für `Encrypted` `NotSupportedException` (die Oberfläche bietet den Vergleich dort nicht an, Task 9).

- [ ] **Step 1: Failing tests:**
  - `SaveLoad_RoundTrip_EncryptedTarget_KeepsConfirmedAndOldKeyId`; `Save_NeverWritesPendingFields`: `jobs.json` enthält weder `PendingPassword` noch dessen Wert.
  - `Clone_CopiesEveryField_Deeply` deckt die neuen Felder, auch die `[JsonIgnore]`-Felder.
  - `JobSecret_WriteRead_RoundTrip` (Kennwort `Ä "x" %PATH% $1 a`); `Read_MissingFile_Null`; `Read_Garbage_Null_AndLost`; `File_DoesNotContainPasswordInClear`.
  - `Generate_Format`: Muster `^([A-HJ-NP-Z2-9]{5}-){5}[A-HJ-NP-Z2-9]{5}$`, zwei Aufrufe verschieden.
  - `EntryError_Cases`: `"kurz"` → Text; `" abcdefghijkl"` → Text; `"abcdefghijkl"` → `null`.
  - `ModeText_Encrypted`; `WriteTarget_Encrypted_ReturnsNull_WritesNothing`.
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen. Alle Fundstellen von `StoreMode.` durchgehen (`grep -rn "StoreMode\." src`) und jede als `switch` mit ausdrücklichem `Encrypted`-Fall schreiben.
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Sicherung: Ablageart verschlüsselt im Datenmodell, Kennwortablage“.

### Task 4: Repository – Erkennen, Anlegen, Öffnen, Bindung, Schlüssel

**Files:**
- Create: `src/ResticRepo.cs`
- Test: neu `tests/ArchiveManager.Tests/ResticRepoTests.cs`

**Interfaces:**
- Consumes: `Restic`, `ResticErrors`, `TargetFs` (`Check`, `List`), `BackupRunner.OpenTarget`, `BackupPaths.TargetState`.
- Produces:
  - `public enum RepoPlace { Empty, Repository, Foreign, Unreachable }`
  - `public sealed class RepoBinding { public string RepoId = ""; public string Tag = ""; }`
  - `public sealed class RepoInfo { public int Snapshots; public DateTime? Last; }`
  - `public static class ResticRepo`:
    - `RepoPlace Probe(BackupTarget t, Progress p, out string message)` – über `TargetFs`: Ordner leer → `Empty`; enthält Datei `config` **und** Ordner `keys` → `Repository`; alles andere (auch `aktuell`, `versionen`, `_archivemanager`, `_ArchiveManager-Spiegel.txt`) → `Foreign` mit Text; nicht erreichbar → `Unreachable` mit dem Text aus `TargetCheck`.
    - `string Init(BackupTarget t, string password, Progress p)` → Kennung; wirft `ResticException` (trägt `ResticProblem` und `RcloneProblem`).
    - `string Open(BackupTarget t, string password, Progress p)` → Kennung (`cat config`); wirft `ResticException`.
    - `List<string> Tags(BackupTarget t, string password, Progress p)` – verschiedene Marken `csam-*` der vorhandenen Stände.
    - `RepoInfo Info(BackupTarget t, string password, string tag, Progress p)`
    - `string AddKey(BackupTarget t, string password, string newPassword, Progress p)` → Kennung des neuen Schlüssels; `string CurrentKey(BackupTarget t, string password, Progress p)`; `void RemoveKey(BackupTarget t, string password, string keyId, Progress p)`.
    - `void Unlock(BackupTarget t, string password, Progress p)` (nur veraltete Sperren).
    - `RepoBinding ReadBinding(string jobId, string targetId)` / `void WriteBinding(string jobId, string targetId, RepoBinding b)` – Datei `<TargetState>\repo.txt` (Zeile 1 Kennung, Zeile 2 Marke), atomar. `ReadBinding` liefert `null`, wenn die Datei fehlt.
    - `string DefaultTag(BackupJob job)` → `"csam-" + job.Id`.
  - `public sealed class ResticException : Exception { public ResticProblem Problem; public RcloneProblem Transport; }`

- [ ] **Step 1: Failing tests** (lokales Ziel, wo nicht anders gesagt):
  - `Probe_EmptyFolder_Empty`; `Probe_AfterInit_Repository`; `Probe_TimeTravelFolder_Foreign`; `Probe_MirrorMarker_Foreign`; `Probe_FolderWithOneForeignFile_Foreign`; `Probe_MissingFolder_Unreachable`.
  - `Init_ReturnsId_OpenReturnsSameId`; `Open_WrongPassword_ThrowsWrongPassword`; `Open_NoRepo_ThrowsNoRepository`.
  - `Tags_TwoJobsInOneRepo_ReturnsBoth`; `Info_CountsOnlyOwnTag`.
  - `AddKey_ThenOpenWithNew_Works_OldStillWorks`; `RemoveKey_OldNoLongerOpens`; `AddKey_NewPasswordNotInCallLog`.
  - `Binding_WriteRead_RoundTrip`; `ReadBinding_Missing_Null`; `ApplyPending_WritesBinding_ClearsFields` (`JobSecret.ApplyPending`, siehe Task 3).
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen (Schlüsseltausch so, wie es `ResticProbeTests` in Task 1 festgestellt hat).
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Sicherung: restic-Repository erkennen, anlegen, binden“.

### Task 5: Der verschlüsselte Lauf

**Files:**
- Create: `src/ResticRun.cs`
- Modify: `src/BackupRun.cs` (`RunResult`, `RunReport`, `RunLocked`: Verzweigung; Prüfungen vor dem Ziel), `src/BackupLog.cs` (`ResultText`, `Format`, `BackupCli.Run`, `ExitCode`), `src/BackupStatus.cs` (`TargetStatus`, `Of`, `Rank`, `Symbol`, `Text`, `IsError`, `Counts`), `src/RunHistory.cs` (falls `RunEntry` Ergebnisse abbildet)
- Test: neu `tests/ArchiveManager.Tests/EncryptedRunTests.cs`; `CliTests.cs`, `BackupViewTests.cs`

**Interfaces:**
- Consumes: Task 2–4; `BackupRunner.ScanSources(job, lastFiles, p, warnings, keepsState)`, `ReadLast`, `ChangeSet.Diff`, `Count`, `Plan`, `WriteLocalAtomic`, `LastFile`.
- Produces:
  - `RunResult` zusätzlich: `SheetMissing, PasswordMissing, RepoMismatch`. `BackupLog.ResultText`: „Notfallblatt nicht bestätigt“, „Kennwort fehlt oder passt nicht“, „Sicherung am Ziel fehlt oder ist eine andere“.
  - `RunReport` zusätzlich: `public string Snapshot; public int Snapshots;`
  - `TargetStatus` zusätzlich: `SheetMissing, PasswordMissing, RepoMismatch` (alle `IsError`, Rang zwischen `AuthMissing` und `Failed`). `BackupStatus.Of(BackupTarget t, …)`: ein verschlüsseltes Ziel ohne `SheetConfirmed` ist `SheetMissing`, eines mit `JobSecret.Lost(job.Id)` ist `PasswordMissing` – auch ohne vorherigen Lauf. Dafür bekommt `Of` den Auftrag: neue Überladung `Of(BackupJob job, BackupTarget t, RunEntry lastReal, bool running, bool waiting, bool passwordLost)`; Aufrufer umstellen.
  - `internal static class ResticRunner { internal static void Run(BackupJob job, BackupTarget target, TargetFs fs, string state, RunOptions o, Progress p, RunReport rep); internal static RepoInfo LastInfo(string jobId, string targetId); }` – `LastInfo` liest `<TargetState>\staende.txt` (Anzahl, Zeit des letzten Stands), geschrieben am Ende jedes erfolgreichen Laufs.
  - `RunResult` setzt `ResticRunner` über eine neue Ausnahme `BackupRunner.RunStopped(RunResult result, string message)`, die `RunLocked` fängt (`rep.Errors.Add`, `rep.Result = result`).

**Ablauf von `ResticRunner.Run`** (die Reihenfolge ist Teil der Entscheidung):
1. `!target.SheetConfirmed` → `SheetMissing`. Kennwort aus `JobSecret.Read(job.Id)`; `null` → `PasswordMissing`.
2. Quellen lesen: `ScanSources(job, last.Files, p, warnings, keepsState: false)`. Ist eine Quelle nicht `Readable` → `Failed` mit `L.F("Quelle nicht erreichbar: {0}. Ein verschlüsselter Stand muss vollständig sein – die Quelle wieder erreichbar machen oder in einen eigenen Auftrag legen.", root)`; nichts weiter anfassen. Nicht lesbare Unterordner bleiben Warnungen.
3. `ChangeSet.Diff` gegen `letzter.tsv.gz`, `Count`, bei Probelauf `Plan`.
4. Bindung: `ReadBinding` vorhanden → `Probe`/`Open` und Kennung vergleichen; fehlt das Repository oder ist es ein anderes → `RepoMismatch`. Keine Bindung: `Probe == Empty` → im echten Lauf `Init` + `WriteBinding(DefaultTag)`; im Probelauf nichts anlegen. `Probe == Repository` ohne Bindung → `Open` mit dem Kennwort des Auftrags; passt es, Bindung übernehmen (abgebrochener erster Lauf), sonst `PasswordMissing`. `Foreign` → `Failed` mit dem Text aus `Probe`.
5. Probelauf endet hier (nichts geschrieben, auch `letzter.tsv.gz` nicht).
6. `target.OldKeyId` gesetzt → `RemoveKey` versuchen; bei Erfolg im gespeicherten Auftrag leeren (`JobStore`), sonst Warnung.
7. `Unlock`, dann `backup --files-from-raw <state>\liste.bin --tag <Marke>` (bei `o.Full` zusätzlich `--force`). Die Liste: absolute Pfade aller Einträge aus `sc.Now`, NUL-getrennt, UTF-8; nach dem Aufruf löschen. Leere Liste: kein restic-Aufruf, Warnung `L.T("Keine Dateien zu sichern – es wurde kein Stand angelegt.")`.
8. Ergebnis: Rückgabewert 0 → fertig; 3 → Warnungen je `FailedPaths`; -1 → `OperationCanceledException`; 12 → `PasswordMissing`; 11 → `Failed` „Sicherung wird gerade von einem anderen Rechner benutzt“; sonst `ResticErrors.Transport` → `RunFailed` mit dem `RcloneProblem` (Anmeldung, Speicher, gesperrt, nicht erreichbar), andernfalls `Failed` mit `ResticErrors.Detail`.
9. Nach Rückgabewert 0 oder 3: `rep.Snapshot`, `rep.Bytes = DataAdded`, `letzter.tsv.gz` aus `sc.Now` (ohne die gescheiterten Pfade) atomar schreiben, `Info` holen → `rep.Snapshots`, `staende.txt` schreiben. Scheitert `Info`, bleibt der Lauf erfolgreich (Warnung).

- [ ] **Step 1: Failing tests** in `EncryptedRunTests.cs` (Hilfsmethode `NewJob(...)` legt Auftrag mit bestätigtem verschlüsseltem Ziel und gespeichertem Kennwort an; „Stand lesen“ = `restic ls latest --json`):
  - `FirstRun_CreatesRepo_OneSnapshotWithAllSources`; `SecondRun_ChangesAndDeletes_CountsAndSnapshot` (1 neu, 1 geändert, 1 gelöscht → `New==1, Changed==1, Deleted==1`, gelöschte Datei fehlt im neuen Stand, ist im ersten noch da).
  - `SameFilesAsTimeTravel`: derselbe Auftrag (Ausschlüsse `*.tmp`, Datenmüll, ein Unterordner ausgeschlossen) einmal mit Zeitreise-Ziel, einmal verschlüsselt → Dateimenge unter `aktuell` == Dateimenge im Stand.
  - `OnlineFiles_SkippedLikeOtherModes` (über `BackupRunner.TestLister`, wie die vorhandenen Online-Tests).
  - `TwoSourcesSameFolderName_BothInSnapshot`.
  - `OddNames_AllInSnapshot`: `ä ö.txt`, `[x] y.txt`, `ende .txt`, `ende.`, `＊？.txt`, Pfad mit 300 Zeichen.
  - `EmptySource_NoSnapshot_Warning_NoException`.
  - `ListedFileVanishes_Warning_SnapshotCreated` (Datei über `BackupRunner.TestAfterCall`-ähnlichen Haken vor dem restic-Aufruf löschen; dafür `ResticRunner.TestBeforeBackup` als `internal static Action`).
  - `WholeSourceMissing_Failed_NoSnapshot_NothingAtTarget`; `UnreadableSubfolder_Warning_SnapshotCreated`.
  - `DryRun_FirstTime_PlansEverything_TargetStaysEmpty`; `DryRun_AfterRun_PlansOnlyChanges_NoNewSnapshot`.
  - `Unconfirmed_SheetMissing_NothingTouched`; `NoPassword_PasswordMissing`; `WrongPassword_PasswordMissing`.
  - `RepoGone_RepoMismatch_NotRecreated`; `OtherRepoAtPlace_RepoMismatch`; `ForeignFolder_Failed`.
  - `FirstRunAbortedAfterInit_NextRunContinues`.
  - `Cancel_ThenRunAgain_Completes`.
  - `Full_ForcesReread` (`CallLog` enthält `--force`).
  - `NoClearText_AtTarget`: nach dem Lauf rekursiv über den Zielordner – kein Dateiname und kein Dateiinhalt enthält Auftragsname, Quellpfad oder einen Quelldateinamen.
  - `NoPassword_Anywhere`: Kennwort steht weder in `jobs.json`, im lokalen Protokoll, in `verlauf.tsv`, in `Restic.CallLog` noch in einer Datei unter `TargetState`.
  - `Cloud_ViaLocalTypeRemote_RunWorks` (Kette restic → rclone → verschlüsselte Konfiguration).
  - `OldKeyId_RemovedOnNextRun_ClearedInStoredJob`.
  - `CliTests`: `ExitCode_NewResults` (19/20/21 und die Reihenfolge aus Global Constraints); `Cli_EncryptedTarget_ResticMissing_Returns4`.
  - `BackupViewTests`: `Status_UnconfirmedEncryptedTarget_SheetMissing`, `Status_LostPassword_PasswordMissing`.
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen. In `RunLocked` nach `OpenTarget`/`Check`: `switch (target.Mode)` mit den drei Wegen. `BackupCli.Run` und die Warteschlange rufen `BackupLog.WriteTarget` weiter auf (liefert `null`).
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Sicherung: Lauf in ein verschlüsseltes Ziel“.

### Task 6: Notfallblatt

**Files:**
- Create: `src/EmergencySheet.cs`
- Test: neu `tests/ArchiveManager.Tests/EmergencySheetTests.cs`

**Interfaces:**
- Produces:
  - `public static class EmergencySheet { public static string Html(BackupJob job, string password, IEnumerable<Account> accounts, DateTime now); public static List<string> RestoreCommands(BackupTarget t, string restoreDir); public static void Save(string path, string html); public static string ResticVersion(); }`
  - `RestoreCommands` liefert die wörtlichen Befehle für ein Ziel: `restic -r "<Adresse>" snapshots` und `restic -r "<Adresse>" restore latest --target "<Ordner>"`. Adresse lokal/Netz: der Pfad; Cloud: `rclone:<Anzeigename-Platzhalter>:<Ordner>` mit dem erklärenden Satz, dass der Name beim Einrichten von rclone (`rclone config`) frei gewählt wird. Das Blatt nennt **nie** den internen Remote-Namen und keine Anmeldedaten.
  - Inhalt von `Html`: Auftragsname, Datum, Kennwort (Festbreitenschrift; erzeugte Kennwörter in ihren Gruppen), je verschlüsseltem Ziel Art (`TargetSetup.KindText`), Konto-Anzeigename, Ordner, restic-Version, Kurzanleitung in vier Schritten (restic laden von `https://restic.net`; bei Cloud rclone laden und anmelden; Stände auflisten; letzten Stand in einen leeren Ordner zurückholen), Hinweis „Dieses Blatt nicht nur in einem Ordner ablegen, der allein in diese verschlüsselte Sicherung geht“. Eigenständiges HTML ohne fremde Dateien, Druckformat A4, alle Werte HTML-kodiert. `Save` schreibt UTF-8 mit BOM, atomar, ohne Zwischendatei außerhalb des Zielordners der Datei.

- [ ] **Step 1: Failing tests:**
  - `Html_ContainsPasswordJobNameTargetsVersion`; `Html_EscapesMarkup` (Auftragsname `<b>&"`); `Html_NeverContainsRemoteName`; `Html_ListsOnlyEncryptedTargets`.
  - `Html_English_WhenLanguageEnglish`.
  - `RestoreCommands_Local_ExecutedLiterally_RestoreEqualsSource`: Lauf aus Task 5, dann die Befehle über `cmd /c` mit `RESTIC_PASSWORD` ausführen (nur `restic` durch `BackupPaths.Restic` ersetzt) → zurückgeholter Baum gleicht der Quelle Datei für Datei (Inhalt).
  - `RestoreCommands_PathWithSpacesAndUmlauts_Works`; `RestoreCommands_PasswordWithSpecialChars_Works` (Kennwort `Ä "x" %PATH% $1 a`).
  - `Save_WritesOnlyTheChosenFile` (kein weiterer Dateirest im Ordner und im Temp-Ordner des Tests).
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen.
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Sicherung: Notfallblatt“.

### Task 7: Kennwort ändern (Kern)

**Files:**
- Create: `src/PasswordChange.cs`
- Test: neu `tests/ArchiveManager.Tests/PasswordChangeTests.cs`

**Interfaces:**
- Consumes: `ResticRepo`, `JobSecret`, `JobStore`, `BackupStatus.QueuedOf`, `RunLock`.
- Produces:
  - `public static class PasswordChange { public static string Blocker(BackupJob stored, IEnumerable<QueueItem> queue); public static void Run(string jobId, string newPassword, Progress p); internal static Action<int, BackupTarget> TestHook; }`
  - `Blocker`: Text, wenn ein Lauf dieses Auftrags läuft oder wartet oder `RunLock.IsHeld()`; sonst `null`.
  - `Run` arbeitet auf dem **gespeicherten** Auftrag (`JobStore.Load`) und speichert ihn selbst:
    1. Altes Kennwort lesen (fehlt → `InvalidOperationException` mit Text). Für jedes verschlüsselte Ziel mit Bindung `Open` (Erreichbarkeit); scheitert eines → Ausnahme, die das Ziel nennt; nichts geändert. Ziele ohne Bindung (noch nie gelaufen) zählen nicht.
    2. Für jedes Ziel `CurrentKey` merken, dann `AddKey`. Scheitert eines → an den schon erweiterten Zielen den neuen Schlüssel wieder entfernen, Ausnahme; nichts geändert.
    3. `JobSecret.Write(jobId, newPassword)`; in `jobs.json` je verschlüsseltem Ziel `SheetConfirmed = false` und `OldKeyId = <gemerkter Schlüssel>`; speichern.
    4. Für jedes Ziel `RemoveKey(OldKeyId)`; bei Erfolg `OldKeyId = ""` und speichern; bei Misserfolg bleibt `OldKeyId` stehen (Task 5 holt es nach), keine Ausnahme.
  - `TestHook(step, target)` wird vor jedem Zielschritt aufgerufen (Schritt 1–4) und darf werfen.

- [ ] **Step 1: Failing tests** (Auftrag mit zwei verschlüsselten lokalen Zielen, beide einmal gelaufen):
  - `Run_AllGood_NewOpensBoth_OldOpensNone_UnconfirmedBoth_OldKeyIdEmpty`.
  - `Run_TargetUnreachable_NothingChanged_MessageNamesTarget`.
  - `Run_AddKeyFailsOnSecond_FirstRolledBack_OldPasswordStillStored`.
  - `Run_RemoveFailsOnSecond_NewPasswordStored_OldKeyIdKeptOnSecond`.
  - `Run_TargetNeverRun_Ignored`.
  - `Blocker_QueuedRun_Text`; `Blocker_Idle_Null`.
  - `Run_NewPasswordNotInJobsJson`.
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen.
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Sicherung: Kennwort eines Auftrags ändern“.

### Task 8: Zielassistent – verschlüsselt, Kennwort, Notfallblatt, Verbinden

**Files:**
- Modify: `src/TargetWizard.cs` (Seite `Mode`: dritte Wahl; `Next`/`Back`/`GoTo`: neue Seiten; `ForShot`), `src/TargetSetup.cs`
- Create: `src/TargetWizardSecret.cs` (`partial class TargetWizard`: Seiten `Secret` und `Sheet`) – `TargetWizard` wird dafür `partial`
- Test: `tests/ArchiveManager.Tests/TargetSetupTests.cs`

**Interfaces:**
- Consumes: `ResticRepo.Probe/Open/Tags`, `JobSecret.Generate/EntryError/Read`, `EmergencySheet`.
- Produces (Kern, in `TargetSetup`, ohne Oberfläche):
  - `public enum SecretStep { None, Create, Connect }`
  - `public static SecretStep SecretNeeded(BackupJob job, RepoPlace place)` – `Empty` + Auftrag hat schon ein Kennwort (`PendingPassword` oder gespeichert) → `None`; `Empty` ohne Kennwort → `Create`; `Repository` → `Connect`.
  - `public static string ConnectCheck(BackupJob job, BackupTarget t, string typedPassword, Progress p, out List<string> tags)` – `null` bei Erfolg (setzt `t.PendingRepoId`; hat der Auftrag noch kein Kennwort, `job.PendingPassword = typedPassword`); sonst Text. Hat der Auftrag schon ein Kennwort und es öffnet das Repository nicht → `L.T("Diese Sicherung hat ein anderes Kennwort als der Auftrag. Bitte einen eigenen Auftrag für sie anlegen.")`.
  - `public static string ModeBlocker(RepoPlace place, StoreMode mode, string probeMessage)` – `Encrypted` braucht `Empty` oder `Repository`; `Foreign` → Text „Bitte einen leeren Ordner wählen“.
- Seitenfolge bei „verschlüsselt“: … `Mode` → `Test` (prüft Erreichbarkeit **und** `Probe`) → `Secret` (nur wenn `SecretNeeded != None`) → `Sheet` → Speichern.
  - `Secret`/`Create`: Wahl „Kennwort erzeugen (empfohlen)“ / „Eigenes Kennwort eingeben“ (zweimal, `EntryError`, Gleichheit).
  - `Secret`/`Connect`: Kennwortfeld, Satz „Verbinden ist für den Wechsel auf einen neuen Rechner gedacht. Zwei Rechner dürfen nicht nebeneinander in dieselbe Sicherung schreiben.“ Liefert `ConnectCheck` mehrere Marken, Auswahl „Welche Sicherung fortsetzen?“ → `t.PendingTag`; genau eine → übernehmen; keine → `ResticRepo.DefaultTag`.
  - `Sheet`: Knöpfe „Notfallblatt speichern …“ (`SaveFileDialog`, Vorgabe `Notfallblatt <Auftragsname>.html`) und „Öffnen“ (erst nach dem Speichern); Haken „Ich habe das Notfallblatt gedruckt oder sicher abgelegt“ (bei `Connect`: „Ich habe das Notfallblatt noch“, Speichern des Blatts dann freiwillig). „Fertig“ geht auch ohne Haken; dann `SheetConfirmed = false` und der Satz „Ohne Bestätigung wird dieses Ziel nicht gesichert.“
  - Seite `Mode`: `rbEncrypted` „Verschlüsselt“ mit dem Text „Am Ziel ist nichts lesbar – weder Inhalte noch Namen. Zurück kommt man vorerst nur mit dem Notfallblatt und dem Programm restic.“ Der Hinweis für Cloud-Ziele im normalen Format (AN-64) lautet neu: „Der Anbieter kann die Dateien lesen. Für vertrauliche Daten die Ablageart ‚Verschlüsselt‘ wählen.“
  - Alle Kennwortfelder (auch die vorhandenen verborgenen Felder für Client-Geheimnisse) werden beim Verlassen der Seite und beim Schließen geleert.
  - `ForShot`: Modi `verschluesselt`, `kennwort`, `verbinden`, `blatt` (mit Test-Datenordner).

- [ ] **Step 1: Failing tests** in `TargetSetupTests.cs`: `SecretNeeded_Cases` (alle Kombinationen oben); `ConnectCheck_RightPassword_SetsPendingRepoIdAndPassword`; `ConnectCheck_WrongPassword_Text_NothingSet`; `ConnectCheck_JobHasOtherPassword_Refused`; `ConnectCheck_ReturnsTagsOfRepo`; `ModeBlocker_ForeignFolder_Text`, `ModeBlocker_TimeTravelIntoRepo_Text` (Zeitreise oder Spiegel in einen Ordner mit Repository wird ebenfalls abgelehnt).
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Kern und Seiten umsetzen. Der Assistent schreibt nichts in den Datenordner und nichts ans Ziel (kein `Init`, kein `JobSecret.Write`).
- [ ] **Step 4:** `tools\test.ps1` → grün; Bildschirmfotos der vier Shot-Modi über `--shot` aus einer lokalen Kopie der exe erzeugen und ansehen (Texte nicht abgeschnitten, Reihenfolge der Seiten).
- [ ] **Step 5:** Commit „Sicherung: Zielassistent mit Ablageart verschlüsselt“.

### Task 9: Auftragsfenster und Übersicht

**Files:**
- Modify: `src/JobForm.cs`, `src/BackupView.cs`, `src/BackupStatus.cs`, `src/TargetSetup.cs`, ggf. `src/CompareForm.cs`/Aufrufer der Vergleichsansicht
- Test: `tests/ArchiveManager.Tests/BackupViewTests.cs`, `JobCheckTests.cs`, `TargetSetupTests.cs`

**Interfaces:**
- Consumes: `JobSecret.ApplyPending`, `PasswordChange`, `EmergencySheet`, `ResticRunner.LastInfo`, `ResticRepo.Open`.
- Produces:
  - `JobForm.Save()`: nach `JobStore.Save` → `JobSecret.ApplyPending(job)`.
  - `JobForm` bekommt `bool dirty` (jede Änderung an Feldern, Quellen, Zielen setzt es); `FormClosing` ohne `DialogResult.OK` und mit `dirty` fragt „Änderungen verwerfen?“ (Ja/Nein, Vorgabe Nein). Gilt für X und „Abbrechen“.
  - Zielzeile eines verschlüsselten Ziels: Ablageart „verschlüsselt“; Knöpfe (nur wenn ein verschlüsseltes Ziel gewählt ist): **„Notfallblatt …“** (neu erzeugen und speichern; danach Haken-Dialog; setzt `SheetConfirmed`), **„Kennwort ändern …“**, **„Kennwort eingeben …“** (nur wenn `JobSecret.Lost`), **„Ort ändern …“**.
  - `BackupStatus.EncryptedActions(BackupJob job, BackupTarget t, bool dirty, IEnumerable<QueueItem> queue)` → welche der vier Aktionen möglich sind und, wenn nicht, warum (Text). „Kennwort ändern“ ist bei `dirty` gesperrt mit „Bitte zuerst speichern.“ und bei `PasswordChange.Blocker != null` mit dessen Text.
  - „Kennwort ändern“: Dialog (erzeugen/eingeben wie Task 8) → `PasswordChange.Run` mit Fortschritt → danach Auftragsfenster aus dem gespeicherten Auftrag neu füllen, Notfallblatt-Dialog öffnen. Fehler als Meldung, nichts geändert.
  - „Kennwort eingeben“ (`TargetSetup.EnterPassword(BackupJob job, string typed, Progress p)`): prüft gegen jedes gebundene verschlüsselte Ziel (`Open` + Kennungsvergleich); passt es bei allen erreichbaren und bei mindestens einem → `JobSecret.Write`; sonst Text.
  - „Ort ändern“ (`TargetSetup.MoveCheck(BackupJob job, BackupTarget t, BackupTarget newPlace, Progress p)`): `null`, wenn am neuen Ort ein Repository mit derselben Kennung liegt und das Kennwort passt → `Path`/`Kind`/`Remote` übernehmen, `SheetConfirmed = false`; sonst „Dort liegt nicht diese Sicherung. Für einen anderen Ort bitte ein neues Ziel anlegen.“ Die Ortswahl nutzt die Seiten `Kind`/`Place`/`Account`/`Folder` des Assistenten (neuer Einstieg `TargetWizard.PickPlace(BackupJob job, BackupTarget current)`).
  - Ablageart ändern: Es gibt weiterhin keinen Weg dafür; ein Hinweistext unter der Zielliste sagt: „Die Ablageart eines Ziels lässt sich nicht ändern. Dafür ein neues Ziel anlegen und das alte entfernen.“ `JobCheck.Validate` lehnt einen Auftrag ab, dessen gespeichertes Ziel (gleiche `Id`) eine andere `Mode` hat als im Fenster (`L.T("Die Ablageart eines Ziels lässt sich nicht ändern.")`) – Schutz gegen von Hand geänderte Dateien und künftige Oberflächen.
  - Ziel/Auftrag entfernen: `JobForm.RemoveNote` und `BackupStatus.DeleteJob`-Rückfrage nennen bei verschlüsselten Zielen: „Die Sicherung am Ziel bleibt liegen und ist nur noch mit dem Notfallblatt lesbar.“ `BackupStatus.DeleteJob` löscht danach `JobSecret.Delete(jobId)`.
  - Auftrag umbenennen: Bestätigung bleibt; nach dem Speichern Angebot „Notfallblatt mit dem neuen Namen erzeugen?“.
  - Übersicht (`BackupView`): Zielzeile zeigt bei `Encrypted` „verschlüsselt · N Stände, zuletzt <Datum>“ aus `ResticRunner.LastInfo`; Status `SheetMissing` mit Knopf/Link „Notfallblatt bestätigen“ (öffnet das Auftragsfenster auf dem Ziel), `PasswordMissing` mit „Kennwort eingeben“. Vergleichsansicht: Menüpunkt/Knopf für verschlüsselte Ziele nicht vorhanden; stattdessen eine Zeile „Verschlüsselte Ziele lassen sich nicht vergleichen – der Inhalt ist nur mit dem Kennwort lesbar (siehe Notfallblatt).“ „Ziel öffnen“ (`BackupStatus.OpenTarget`): lokal/Netz öffnet den Ordner mit dem Hinweis „Hier liegen nur verschlüsselte Datenblöcke.“
  - Option „Prüfsummen“ im Auftragsfenster: Zusatz „(wirkt nicht bei verschlüsselten Zielen – dort wird immer der Inhalt verglichen)“, sichtbar, wenn der Auftrag ein verschlüsseltes Ziel hat.

- [ ] **Step 1: Failing tests:**
  - `EncryptedActions_Dirty_ChangePasswordBlocked`; `EncryptedActions_QueuedRun_ChangePasswordBlocked`; `EncryptedActions_PasswordLost_OffersEnter`.
  - `EnterPassword_Right_Stored`; `EnterPassword_Wrong_Text_NotStored`.
  - `MoveCheck_SameRepoMoved_Accepts_Unconfirms`; `MoveCheck_OtherRepo_Refused`; `MoveCheck_EmptyFolder_Refused`.
  - `Validate_ModeChangedForStoredTarget_Refused`.
  - `RemoveNote_EncryptedTarget_MentionsSheet`; `DeleteJob_DeletesSecret`.
  - `OpenTarget_Encrypted_Local_OpensFolderWithHint`.
  - `Save_AppliesPending_PasswordReadableAfterSave`; `DiscardedForm_LeavesNoSecretNoBindingNothingAtTarget` (Kernweg ohne Fenster: Assistenten-Kern aufrufen, nicht speichern → `JobSecret.Read == null`, `ReadBinding == null`, Zielordner leer).
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen.
- [ ] **Step 4:** `tools\test.ps1` → grün; Shot-Modi für Auftragsfenster und Übersicht mit einem verschlüsselten Ziel erzeugen und ansehen.
- [ ] **Step 5:** Commit „Sicherung: verschlüsselte Ziele im Auftragsfenster und in der Übersicht“.

### Task 10: Offene Punkte aus Stufe 2, die diese Stufe berührt

**Files:**
- Modify: `src/RcloneConfig.cs` (`Remotes`, `TryRemotes`), `src/BackupRun.cs` (`OpenTarget`), `src/BackupStatus.cs` (`LoginLost`), `lang/en.txt`
- Test: `tests/ArchiveManager.Tests/RcloneConfigTests.cs`, `RemoteRunTests.cs`

**Interfaces:**
- Produces: `RcloneConfig.Remotes()` wirft bei einem rclone-Fehler (`RcloneConfigException` mit dem Detailtext) statt eine leere Liste zu liefern; `TryRemotes()` bleibt die Fassung ohne Ausnahme für die Anzeige. `OpenTarget` liefert bei dieser Ausnahme nicht `null` („Anmeldung fehlt“), sondern lässt sie durch → `RunLocked` meldet `Failed` mit dem Text „Die Konten ließen sich gerade nicht lesen: {0}“.

- [ ] **Step 1: Failing tests:** `Remotes_RcloneFails_Throws` (rclone-Pfad auf eine nicht startbare Datei); `Run_RemotesUnreadable_IsFailed_NotAuthMissing`; `Run_RemoteReallyMissing_StillAuthMissing`.
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen; alle Aufrufer von `Remotes()` prüfen (`grep -rn "Remotes()" src`). In `lang\en.txt` „ - “ zwischen Satzteilen durch „ – “ ersetzen (nur in den englischen Texten, nicht in Schlüsseln; mit PowerShell, CRLF erhalten).
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Sicherung: rclone-Fehler nicht als fehlende Anmeldung melden; Gedankenstriche“.

### Task 11: RCLONE_CONFIG_PASS bei der Anmeldung (abtrennbar)

Dieser Task hält die Stufe nicht auf. Lässt er sich nicht belegen, bleibt der Punkt offen und wird in Task 12 dokumentiert.

**Files:**
- Modify: `src/RcloneConfig.cs`, `src/Rclone.cs`, `src/CloudLogin.cs`
- Create: `docs/Pruefliste-Anmeldung-Kennwort.md`
- Test: `tests/ArchiveManager.Tests/RcloneConfigTests.cs`

- [ ] **Step 1: Feststellen** (Test `PasswordCommand_ChildEnvironment`): Schreibt rclone das Kennwort, das es über `--password-command` gelesen hat, danach selbst als `RCLONE_CONFIG_PASS` in seine Umgebung? rclone ohne `RCLONE_CONFIG_PASS` mit `--password-command` gegen die verschlüsselte Konfiguration starten und dabei einen Kindprozess von rclone erzeugen lassen, der seine eigene Umgebung in eine Datei schreibt (z. B. restic mit `-o rclone.program=<Skript>` ist kein Kind von rclone – geeignet ist ein rclone-Aufruf, der selbst einen Befehl startet; welcher, klärt der Umsetzer anhand der rclone-Dokumentation zu 1.76.0). Das Ergebnis unter „Abweichungen“ festhalten.
- [ ] **Step 2a (wenn nein):** Weg (b): `Rclone` übergibt das Kennwort bei der Anmeldung (`RcloneConfig.Begin/Continue/Reconnect`) über `--password-command`, das es aus einer einmaligen benannten Pipe liest; `RCLONE_CONFIG_PASS` wird in diesen Aufrufen nicht gesetzt. Test: `Login_Calls_HaveNoConfigPassInEnvironment`.
- [ ] **Step 2b (wenn ja):** Weg (a): Token mit `rclone authorize <typ> --auth-no-open-browser` in einem Aufruf **ohne** Konfigurationskennwort holen, die gemeldete Adresse öffnet das Programm selbst, Token über `Continue` als Antwort auf `config_token`. Tests mit aufgezeichneten Ausgaben in `tests/ArchiveManager.Tests/Data`.
- [ ] **Step 3:** `docs/Pruefliste-Anmeldung-Kennwort.md` schreiben: je Anbieter anmelden, neu anmelden, abbrechen; mit dem Process Explorer (oder `Get-CimInstance Win32_Process`) prüfen, dass der gestartete Browser `RCLONE_CONFIG_PASS` nicht in seiner Umgebung hat. Die echte Anmeldung macht der Autor.
- [ ] **Step 4:** `tools\test.ps1` → grün. Commit „Sicherung: Konfigurationskennwort nicht an den Browser vererben“ – oder, wenn nicht belegbar, kein Codecommit, nur der Befund für Task 12.

### Task 12: Abschluss

**Files:**
- Modify: `lang/de.txt`, `lang/en.txt`, `lang/skip.txt`, `README.md`, `CSS ArchiveManager.csproj` (`<Version>1.9.0</Version>`), `docs/superpowers/plans/2026-12-10-offene-punkte-nach-stufe-2.md` (erledigte Punkte kennzeichnen)
- Create: `docs/Pruefliste-Verschluesselte-Ziele.md`, `docs/superpowers/plans/2026-12-12-offene-punkte-nach-stufe-3.md`

- [ ] **Step 1:** `powershell -File tools\lang.ps1`; neue Nummern in `lang\en.txt` übersetzen; technische Zeichenketten (restic-Schalter, `csam-`, Dateinamen) in `lang\skip.txt`. Prüfen: kein deutscher Text in der englischen Oberfläche der neuen Seiten (Shot-Modi mit `en`).
- [ ] **Step 2:** `grep -l "System.Windows.Forms" src/Restic.cs src/ResticErrors.cs src/ResticRepo.cs src/ResticRun.cs src/JobSecret.cs src/EmergencySheet.cs src/PasswordChange.cs` → findet nichts.
- [ ] **Step 3:** README: Ablageart „verschlüsselt“ (was am Ziel liegt, Notfallblatt, Zurückholen nur per restic-Kommandozeile bis zur Wiederherstellen-Stufe, Verbinden = Rechnerwechsel, ganze Quelle nicht erreichbar → kein Stand), neue Rückgabewerte 19/20/21, restic unter „Mitgelieferte Werkzeuge“ mit Lizenz.
- [ ] **Step 4:** `docs/Pruefliste-Verschluesselte-Ziele.md` für den Autor: je Anbieter (Dropbox, OneDrive, Google Drive) verschlüsseltes Ziel einrichten; erster und zweiter Lauf; Abbrechen und Fortsetzen; im Web beim Anbieter nachsehen, dass nichts lesbar ist; nach dem Notfallblatt auf der Kommandozeile zurückholen; Auftrag löschen und „Vorhandene Sicherung verbinden“; Kennwort ändern und altes Kennwort prüfen (öffnet nicht mehr); lokales Ziel auf USB-Laufwerk abziehen mitten im Lauf.
- [ ] **Step 5:** `2026-12-12-offene-punkte-nach-stufe-3.md`: alles, was die Prüfungen dieser Stufe zurückgestellt haben, plus die unveränderten Punkte aus der Stufe-2-Liste, plus der Befund aus Task 11.
- [ ] **Step 6:** Version `1.9.0`; `powershell -File tools\test.ps1` → alle Tests grün; `build.cmd` → exe gebaut; exe in einen lokalen Ordner kopieren und `--cli job` gegen einen Testauftrag mit verschlüsseltem lokalem Ziel (`data=<Testordner>`) → Rückgabewert 0, Stand vorhanden.
- [ ] **Step 7:** Commit „Version 1.9.0: Verschlüsselung je Ziel“. Kein Push, kein Merge, kein Tag ohne OK des Autors.

---

## Abweichungen

Festgehalten in Task 1 (restic 0.20.0 unter Windows, `ResticProbeTests`). Spätere Tasks richten sich danach.

**Version:** restic **0.20.0** (`tools\restic.exe`, geladen von `github.com/restic/restic/releases`, Zip und `LICENSE` per fester SHA-256 in `tools\get-tools.ps1` geprüft). `restic version` meldet `restic 0.20.0 compiled with go1.27.4 on windows/amd64`.

**Neues Kennwort bei `key add` / `key passwd` (Task 4):** Es gibt nur `--new-password-file <Datei>` (und `--new-insecure-no-password`); keine Umgebungsvariable dafür. Ohne `--new-password-file` und ohne Terminal liest restic das neue Kennwort **aus der Standardeingabe des Kindprozesses**: genau **eine Zeile** `neues Kennwort\n` (UTF-8 ohne Bom). Es fragt dann **nicht** nach einer Wiederholung, eine zweite Zeile wird ignoriert (Eingabe `a\nb\n` ergab das Kennwort `a`). Das alte Kennwort kommt weiter über `RESTIC_PASSWORD`. Es braucht also weder Datei noch Argument noch zweite Umgebungsvariable: Task 4 schreibt statt der „zweiten Variable“ das neue Kennwort auf die umgeleitete Standardeingabe und schließt sie. Getestet mit Umlaut, Anführungszeichen, `$`, `%PATH%` und Leerzeichen im neuen Kennwort (`KeyAdd_NewPasswordFromSecondSource_BothOpen`, `KeyRemove_OldNoLongerOpens`). `key passwd` verhält sich genauso (neuer Schlüssel, alter wird entfernt, neues Kennwort öffnet, altes liefert 12). `key remove <Id>` geht nur mit einem anderen Schlüssel als dem gerade benutzten; die Kennung des alten steht in `key list --json` (`current: true` beim Öffnen mit dem alten Kennwort).

**JSON-Feldnamen:**
- `backup --json`, Zeilen mit `message_type`: `status` (Felder `percent_done`, `total_files`, `total_bytes`, `bytes_done`, `current_files`; ohne Terminal nur, wenn die Umgebungsvariable `RESTIC_PROGRESS_FPS` gesetzt ist, z. B. `10`; ohne sie gibt es praktisch keine Statuszeilen) und `summary` (letzte Zeile bei Erfolg und bei Rückgabewert 3: `snapshot_id`, `files_new`, `files_changed`, `files_unmodified`, `data_added`, `data_added_packed`, `total_files_processed`, `total_bytes_processed`, `total_duration`, `backup_start`, `backup_end`, …).
- Bei Rückgabewert 3 steht nach `summary` zusätzlich `{"message_type":"exit_error","code":3,"message":"Warning: at least one source file could not be read"}`; die Namen der fehlenden Dateien stehen auf **Standardfehler** als Klartext (`<Pfad> does not exist, skipping`), nicht als JSON.
- `snapshots --json`: je Stand `id`, `time`, `hostname`, `tags`, `paths`, `summary`; `--tag csam-x` filtert, keine Treffer ergibt `[]` mit Rückgabewert 0. `hostname` ist der echte Rechnername in der Schreibweise des Systems (nicht unbedingt in der Schreibweise von `Environment.MachineName`): beim Vergleich Groß/Klein ignorieren.
- `cat config`: JSON mit `id` (64 Hex-Zeichen), `version`, `chunker_polynomial`. `ls latest --json`: erste Zeile Stand (`struct_type: snapshot`), danach Knoten mit `type` (`file`/`dir`), `name`, `path`.

**Rückgabewerte wie angenommen:** falsches Kennwort 12, Repository fehlt 10, fehlende Datei in der Liste 3 (Stand wird trotzdem angelegt).

**Abweichungen von den Annahmen:**
1. **`unlock` räumt unter Windows keine Sperre eines abgebrochenen Laufs sofort ab.** Ein hart beendeter `backup` (Prozess weg, Sperrdatei noch im Repository) bleibt nach `unlock` bestehen; beobachtet wurde keine Prüfung, ob der Prozess noch lebt, sondern nur das Alter (veraltet erst nach 30 Minuten ohne Auffrischung). Die Sperre eines laufenden Laufs bleibt ebenfalls (Rückgabewert 0). Nur `unlock --remove-all` entfernt sie sofort, löscht aber auch die Sperren laufender Läufe. `Unlock_RemovesOnlyStale` prüft deshalb: laufender Lauf und frisch abgebrochener Lauf bleiben nach `unlock`, `--remove-all` räumt weg. Eine frische Sperre eines **anderen Rechnernamens** lässt sich ohne Fälschung nicht erzeugen (der Rechnername der Sperre kommt aus dem Betriebssystem, `--host` betrifft nur Stände); sie gilt wie jede frische Sperre und bleibt. Folge für Task 5: nach einem Abbruch nicht auf `unlock` vertrauen; ein Wiederholungslauf muss mit einer noch vorhandenen Sperre (Rückgabewert 11) rechnen.
2. **`*` im Dateinamen:** Unter Windows ist `*` kein gültiger Dateiname; `Backup_FilesFromRaw_TakesNamesLiterally` nimmt deshalb `[a]＊.txt` (Vollbreite-Stern U+FF0A), `b .txt` und `Übung äöü.txt`; alle landen wörtlich im Stand, eine nicht aufgeführte Datei im selben Ordner nicht. (Ein Name mit echtem `*` in der Liste führt zu „cannot be accessed, skipping“ → Rückgabewert 3.)
3. **Fortschritt nur mit `RESTIC_PROGRESS_FPS`** (siehe oben); ohne Terminal und ohne diese Variable bleibt `status` aus.
4. Hinweis: `--files-from-raw` (NUL-getrennt, wörtlich) und `--files-from-verbatim` (zeilenweise, wörtlich) gibt es in 0.20.0 beide; Task 5 nimmt `--files-from-raw`.
5. **`-o rclone.program=…` unter Windows (Task 2):** restic liest den Wert als CSV-Feld und zerlegt das Programm danach wie eine Shell-Zeile. Ein Pfad mit Rückwärts-Schrägstrichen (`C:\…\rclone.exe`) wird zu `C:` zerhackt („exec: "C:": executable file not found“), ein Leerzeichen im Pfad trennt ihn ebenfalls. Es geht mit Schrägstrichen vorwärts und dem Pfad in Anführungszeichen, im CSV-Feld verdoppelt: `"rclone.program=""C:/Pfad mit Leerzeichen/rclone.exe"""` (`Restic.ProgramOption`). Getestet mit und ohne Leerzeichen im Pfad. `rclone` selbst bekommt Konfiguration und Kennwort über `RCLONE_CONFIG`/`RCLONE_CONFIG_PASS` der Umgebung, die an das Kind von restic weitergereicht wird.
6. **Fehlermeldungen:** restic schreibt beim Einrichten über rclone `Fatal: Fatal: create repository at rclone:<Remote>:<Pfad> failed: …` auf Standardfehler; der Remote-Name steht also in der Adresse und wird in `Restic.Run` durch den Kontonamen (`Rclone.Mask`) ersetzt. Bei Rückgabewert 3 stehen die nicht lesbaren Dateien als `<Pfad> does not exist, skipping` auf Standardfehler (Klartext, kein JSON).
7. **Sperren (Task 4, restic 0.20.0):** `list locks` gibt je Sperre eine Kennung aus, `cat lock <Kennung>` JSON mit `time`, `exclusive`, `hostname`, `username`, `pid`. `ResticRepo.Unlock` braucht beides nicht mehr (siehe 8.).
8. **Korrektur zu 1. – `Unlock` ist das gewöhnliche `unlock`:** Es entfernt die Sperre eines hart beendeten Laufs **sofort**, wenn der Prozess nicht mehr existiert (beobachtet: `Restic.Run` mit Abbruch = `Kill(true)`, danach `unlock` → Sperre weg, Rückgabewert 0), und lässt die Sperre eines lebenden Laufs liegen (`Unlock_LiveLock_Kept`: der Lauf endet danach normal). `ResticRepo.Unlock` ruft deshalb nur `unlock` auf, nie `--remove-all` (es löschte auch die Sperre eines lebenden restic, z. B. einer von Hand gestarteten Wiederherstellung). Bleibt eine Sperre bestehen, arbeitet ein anderes restic am Repository; der Lauf meldet dann „gesperrt“ (`ResticProblem.Locked`). Die Beobachtung aus Task 1 (`Unlock_RemovesOnlyStale`: Sperre bleibt nach hartem Abbruch) ist ungeklärt, wahrscheinlich hielt der Test das `Process`-Objekt offen.
9. **Grundlage (parent) beim Sichern mit Dateiliste (Task 5):** restic wählt den vorigen Stand als Grundlage nach `--group-by`, Vorgabe `host,paths`. Mit `--files-from-raw` sind die `paths` eines Stands die einzelnen Dateien der Liste: Kommt eine Datei hinzu oder fällt eine weg, findet restic keinen vorigen Stand und liest **jede** Datei neu (beobachtet: zweiter Lauf mit einer Datei mehr meldet `files_new` für alle). Mit `--group-by host,tags` (die Marke ist je Auftrag) ist der letzte Stand des Auftrags auf diesem Rechner die Grundlage (`files_unmodified` für die unveränderten). `ResticRunner` sichert deshalb mit `--group-by host,tags`. Die `paths` eines Stands enthalten trotzdem alle Dateien der Liste (Größe der Stand-Metadaten wächst mit der Dateizahl).
10. **Namen mit Punkt oder Leerzeichen am Ende (Task 5):** restic 0.20.0 kann unter Windows eine Datei wie `ende.` oder `ende ` nicht lesen – weder mit dem gewöhnlichen Pfad noch mit Vorsatz `\\?\` in der Liste: `<Pfad> does not exist, skipping`, Rückgabewert 3 (der Stand wird ohne sie angelegt). Der Lauf meldet solche Dateien als Warnung mit Namen und Hinweis und nimmt sie nicht in `letzter.tsv.gz` auf (der nächste Lauf versucht es erneut). Pfade über 260 Zeichen, Umlaute, `[x]`, `ende .txt` und Vollbreite-Zeichen gehen ohne Vorsatz.
11. **Nur-online-Dateien (Task 5, Nachtrag):** Ein Platzhalter (Datei liegt nur in der Cloud) steht nicht in der Dateiliste – ihn zu lesen lüde ihn herunter. Anders als bei Zeitreise und Spiegel, wo die früher gesicherte Fassung in `aktuell` bzw. am Ziel liegen bleibt, fehlt er deshalb im neuen Stand („latest“); ältere Stände enthalten ihn weiter, soweit er früher gesichert wurde. Der Lauf meldet das als Warnung („{0} Dateien sind nur online vorhanden und fehlen in diesem Stand …“) und endet „mit Warnungen“.
12. **Anzahl der Stände lokal (Task 5, Nachtrag):** Weil jeder Stand alle Dateien der Liste als `paths` trägt, wächst `snapshots --json` mit Dateien × Ständen. Der Lauf zählt deshalb in `staende.txt` lokal weiter (vorige Zahl + 1) und fragt `snapshots` nur, wenn es keine lokale Zahl gibt und das Repository nicht in diesem Lauf angelegt wurde.
13. **Zu 1./8. geklärt (Task 5, Nachtrag):** Eine exklusive Sperre (z. B. `check --read-data`, gebremst) lässt `backup` mit Rückgabewert 11 scheitern; der Lauf meldet „… von einem anderen Programm oder Rechner benutzt“ (auch wenn schon `unlock`, Öffnen oder Schlüssel an der Sperre scheitern). Nach hartem Beenden räumt `unlock` die Sperre nur ab, wenn kein Handle auf den beendeten Prozess mehr offen ist: Hält der Starter das `Process`-Objekt noch (PowerShell `$p` ohne `Dispose`), bleibt sie (beobachtet); nach `Dispose` ist sie mit dem nächsten `unlock` weg. Unmittelbar nach dem Beenden kann es einen Moment dauern.
14. **Wiederherstellen unter Windows (Task 6, restic 0.20.0):** `restore latest --target <Ordner>` legt den **vollen ursprünglichen Pfad** unter dem Ziel an: aus `C:\Daten\Bilder\a.jpg` wird `<Ordner>\C\Daten\Bilder\a.jpg` (Laufwerksbuchstabe ohne Doppelpunkt als Ordner). Liegen die Quellen unter `C:\Users`, endet `restore` mit Rückgabewert **1** und `Fatal: There were 1 errors` nach `ignoring error for \C\Users: failed to restore timestamp … Zugriff verweigert`: `C:\Users` ist schreibgeschützt (`dr-xr-xr-x` im Stand), restic setzt das Attribut vor dem Änderungsdatum. Alle Dateien sind trotzdem zurückgeholt. Das Notfallblatt sagt das ausdrücklich; der Test `RestoreCommands_*` lässt genau diese Meldung als einzige zu. Der wiederhergestellte Ordner `<Ziel>\C\Users` bleibt schreibgeschützt (beim Aufräumen Attribute zurücksetzen).
15. **rclone aus dem aktuellen Ordner (Task 6):** restic startet `rclone` nicht aus dem aktuellen Ordner (`cannot implicitly run relative executable rclone.exe found in current directory`), auch wenn es dort liegt. Das Notfallblatt lässt deshalb den Ordner mit `restic.exe`/`rclone.exe` in den `PATH` des Fensters aufnehmen (`set PATH=%PATH%;C:\restic` bzw. PowerShell `$env:PATH += ";C:\restic"`); danach geht `restic` in cmd und PowerShell ohne `.\`.
16. **Kennwort an der Konsole von restic (Task 6, Fix-Runde):** Ob ein Kennwort mit Umlauten, `ß` o. Ä., am Eingabeaufforderungsfenster von restic getippt (Abfrage über `golang.org/x/term`, Bytes in der Eingabe-Codepage der Konsole statt UTF-8) zum gespeicherten UTF-8-Kennwort passt, ist **nicht geprüft**. Deshalb: ein **neues** Kennwort (`JobSecret.EntryError`) besteht nur aus druckbarem ASCII (0x21–0x7E, Leerzeichen innen); `JobSecret.Write`/`Read` und das Verbinden einer vorhandenen Sicherung nehmen weiter jedes Kennwort. Die Tests setzen das Kennwort über `RESTIC_PASSWORD` (UTF-8), nicht über die Konsole.
17. **Marke in den Befehlen des Notfallblatts (Task 6, Fix-Runde):** `restore latest` ohne `--tag` nähme den neuesten Stand des ganzen Repositorys, auch den eines anderen Auftrags. Das Blatt nennt deshalb `snapshots --tag <Marke>` und `restore latest --tag <Marke> --target …` (Marke: vorbereitete, sonst gemerkte, sonst `csam-<Auftragskennung>`).
18. **Konfigurationskennwort und Browser (Task 11, rclone 1.76.0):** rclone setzt `RCLONE_CONFIG_PASS` **nicht** selbst in seine Umgebung, wenn es das Kennwort über `--password-command` gelesen hat. Beleg (`PasswordCommand_ChildEnvironment`): verschlüsselte Konfiguration mit einem sftp-Konto, dessen `ssh`-Befehl ein Skript ist, das seine Umgebung (`set`) in eine Datei schreibt; `rclone lsd <Konto>:` ohne `RCLONE_CONFIG_PASS`, aber mit `--password-command` startet das Skript als Kindprozess von rclone (die Konfiguration war also entschlüsselt) – die Umgebung des Kindes enthält kein `RCLONE_CONFIG_PASS`; Gegenprobe mit `RCLONE_CONFIG_PASS` in der Umgebung von rclone: das Kind hat es. Folge: Weg (b), nicht (a). `Rclone.ForUserLogin()` (nur in `RcloneConfig.Step`, also Begin/Continue/Reconnect) setzt `RCLONE_CONFIG_PASS` nicht, sondern übergibt `--password-command "cmd.exe /d /c type \\.\pipe\cssam-<Zufall>"`; die Pipe gehört dem Benutzer (ACL nur für den aktuellen Benutzer), besteht nur für die Dauer des Aufrufs und liefert das Kennwort ohne Zeilenende. Stolpersteine: `type` öffnet die Pipe zuerst zur Prüfung (diese Verbindung bekommt nichts) und dann zum Lesen; ein Leser, der keine hörende Instanz findet, scheitert mit „Alle Pipeinstanzen sind ausgelastet“. Die Pipe hält deshalb 4 hörende Instanzen bereit und ersetzt jede verbrauchte sofort. Nicht geprüft (kein echtes Konto): dass der Browser die Umgebung von rclone tatsächlich erbt und danach `RCLONE_CONFIG_PASS` fehlt – das prüft der Autor mit `docs/Pruefliste-Anmeldung-Kennwort.md`. Nicht betroffen: restic (`Restic.cs`) setzt `RCLONE_CONFIG_PASS` weiter für sein rclone; dort startet kein Browser.
19. **Schlüsseldateien im Klartext (Korrekturwelle nach der Gesamtprüfung, restic 0.20.0):** `keys/<Kennung>` am Ziel ist **unverschlüsseltes** JSON: `created`, `username` (Windows-Form `RECHNER\benutzer`), `hostname` (Rechnername), dazu `kdf`, `N`, `r`, `p`, `salt` und `data` (verschlüsselt). `restic init` füllt die Namen immer mit Benutzer und Rechner, ohne Schalter dafür. Beleg: `EncryptedRunTests.NoClearText_AtTarget` mit `Environment.UserName`/`Environment.MachineName` als Suchwörtern scheiterte vorher an der Schlüsseldatei. `key add` kennt `--host` und `--user` (Namen des neuen Schlüssels). Mehrere Schlüssel mit **demselben** Kennwort sind möglich; welcher beim Öffnen gilt (`current`), entscheidet restic, mit `--key-hint <Kennung>` (globale Option, auch hinter dem Befehl) zuerst der genannte. `key remove <alt> --key-hint <neu>` entfernt den alten; öffnet der genannte nicht, nimmt restic den alten und lehnt dessen Entfernen ab („refusing to remove key currently used to access repository“, Rückgabewert 1) – ein Repository ohne Schlüssel entsteht so nie. Folge: `ResticRepo.AddKey` übergibt immer `--host csam --user csam`; `ResticRepo.Init` tauscht den init-Schlüssel gleich danach gegen einen neutralen mit demselben Kennwort (hinzufügen, dann mit `--key-hint` den alten entfernen); scheitert das, bleibt das Repository nutzbar und der Lauf warnt. Sperrdateien, `config`, Stände und Index sind verschlüsselt; der Rechnername eines Stands steht nur verschlüsselt im Repository.
20. **`key remove` und die Sperre eines Abbruchs (Korrekturwelle, restic 0.20.0):** `key remove` braucht eine **exklusive** Sperre. Die Sperre eines hart beendeten `backup` (Prozess beendet, Handle geschlossen) blockiert es: Rückgabewert 11, „repository is already locked by PID … the `unlock` command can be used to remove stale locks“ – restic räumt sie beim Sperren nicht selbst ab, obwohl der Prozess fehlt. Nach `unlock` (entfernt sie, Rückgabewert 0) geht `key remove`. (`key add` mit derselben Sperre im Repository: hier nicht gebraucht.) Folge: `ResticRunner.Run` ruft `Unlock` **vor** dem Entfernen des alten Schlüssels, `PasswordChange` ruft in Schritt 1 `Unlock` je erreichbarem Ziel (die Sperre des Programms ist dabei gehalten). Belegt mit `EncryptedRunTests.OldKeyId_AfterStaleLock_RemovedInSameRun` und `PasswordChangeTests.Run_StaleLockAtTarget_OldKeysRemovedAnyway`.
