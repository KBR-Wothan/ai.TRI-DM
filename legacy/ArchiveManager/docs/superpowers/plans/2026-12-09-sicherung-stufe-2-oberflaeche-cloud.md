# Sicherung Stufe 2 (Oberfläche, Cloud-Ziele, Spiegel) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Aufträge lassen sich vollständig über die Oberfläche anlegen, bearbeiten, ausführen und verfolgen; Ziele dürfen lokal, Netz, Dropbox, OneDrive oder Google Drive sein, jeweils mit Ablageart „mit Zeitreise“ oder „Spiegel“. Eine Vergleichsansicht zeigt Quelle und Ziel nebeneinander und holt einzelne Dateien vom Ziel.

**Architecture:** Der Sicherungskern aus Stufe 1 greift nur noch über eine Zielzugriffs-Schicht (`TargetFs`, alles über rclone) aufs Ziel zu; Cloud-Konten sind rclone-Remotes in einer verschlüsselten `rclone.conf`. Ein Spiegel-Lauf (`MirrorRunner`) ergänzt den Zeitreise-Lauf. Die Oberfläche (Bereich „Sichern“, Auftragsfenster, Zielassistent) startet Läufe über eine Warteschlange, die je Windows-Benutzer immer nur einen Lauf ausführt.

**Tech Stack:** .NET 10 WinForms (bestehend), System.Text.Json, System.Security.Cryptography.ProtectedData (DPAPI, schon genutzt in `src/Ai.cs`), rclone 1.76.0 (`tools\rclone.exe`), xUnit (bestehend).

**Spec:** `docs/superpowers/specs/2026-12-09-sicherung-oberflaeche-cloud-design.md` (freigegeben 2026-12-09), Grundlage `docs/superpowers/specs/2026-12-08-sicherung-und-synchronisation-design.md` (Katalog AN-xx).

## Global Constraints

- Arbeitsregel: Jede Funktion kommt mit ihrer Oberfläche; **keine ausgegrauten Platzhalter** für Funktionen, die es noch nicht gibt.
- Zielarten: Lokal, Netz, Dropbox, OneDrive (privat und geschäftlich), Google Drive. Ablagearten: „mit Zeitreise“ (Stufe-1-Format) und „Spiegel“. Verschlüsselung gibt es in dieser Stufe nicht.
- Feste, sprachunabhängige Namen am Ziel: Zeitreise `aktuell`, `versionen`, `_archivemanager` (unverändert aus Stufe 1); Spiegel `<Ziel>\<Quellname>\…` und genau eine Verwaltungsdatei `_ArchiveManager-Spiegel.txt`.
- Jeder Zugriff aufs Ziel geht über rclone (`TargetFs`), auch bei lokalen und UNC-Zielen. Keine rclone-Aufrufe je Datei.
- `--local-encoding None` bleibt (gilt nur für lokale Quellen/Ziele); Cloud-Backends behalten ihre Standardkodierung.
- Zeittoleranz 2 s (`BackupRunner.SameVersion`) gilt weiter.
- `<DataDir>\rclone.conf` wird verschlüsselt, sobald es ein Cloud-Remote enthält. Kennwort: zufällig, per DPAPI (`DataProtectionScope.CurrentUser`) in `<DataDir>\rclone.pass`. An rclone **nur** per Umgebungsvariable `RCLONE_CONFIG_PASS`, nie als Argument; immer `--ask-password=false`.
- Je Windows-Benutzer läuft nur ein Lauf gleichzeitig – Oberfläche und `--cli job` zusammen (Sperrdatei `<DataDir>\sicherung.lock`, siehe Task 5).
- `--cli job` Rückgabewerte: 0 ok, 3 Auftrag/Ziel unbekannt, 4 rclone fehlt, 5 jobs.json unlesbar, 13 Warnungen/Fehler, 14 Ziel nicht erreichbar, **neu** 15 Lauf läuft bereits, 16 Anmeldung abgelaufen oder fehlt, 17 Speicher beim Anbieter voll, 18 vom Unternehmen gesperrt. Mehrere Ziele: der wichtigste Wert in der Reihenfolge 16 > 17 > 18 > 14 > 15 > 13 > 0.
- Datenordner `%APPDATA%\CSS ArchiveManager` (`BackupPaths.DataDir`; in Tests `DataDirOverride`). Nie Pfade, Kontonamen oder Daten des Users ins öffentliche Repo (AN-96).
- Alle sichtbaren Texte über `L.T`/`L.F`, danach `tools\lang.ps1`, neue Nummern in `lang\en.txt`, technische Zeichenketten in `lang\skip.txt` (AN-94). Fehlertexte von rclone: bekannte übersetzt (Task 3), sonst im Original.
- Bildschirmfotos nur per `SaveShot` (DrawToBitmap/PrintWindow auf eigene Fenster), **nie CopyFromScreen**. Shot-Modi der Sicherung nur mit Test-Datenordner (`data=…`, Task 10).
- Tests und exe nie vom Netzlaufwerk starten: `tools\test.ps1`, exe vorher in einen lokalen Ordner kopieren.
- Zeilenenden beibehalten: `MainForm.cs`, `Dialogs.cs`, `lang\*.txt` sind CRLF (nur mit Edit/PowerShell ändern, nie `sed -i`); `src\Backup*.cs`, neue `.cs`-Dateien und Tests LF.
- Version am Ende in der csproj auf `1.8.0` (einzige Quelle der Versionsnummer).
- **Späterer Umzug in das gemeinsame Programm** (Avalonia, siehe Konzept des gemeinsamen Programms „AI.tri datamanager“, `docs/superpowers/specs/2026-12-09-dateimanager-design.md` im Projekt des Dateimanagers, Abschnitt 6): Alle neuen Kernklassen (Tasks 1–7 sowie `TargetSetup`, `JobCheck`, `BackupStatus`, `TargetCompare`) in eigenen Dateien ohne `System.Windows.Forms`-Bezug; Fenster (`TargetWizard`, `AccountsForm`, `JobForm`, `BackupView`, `RunViews`, `CompareForm`) enthalten nur Darstellung und Weiterleitung. Windows-Aufrufe nur über `Native.cs`/`NetPath`; DPAPI nur in `RcloneConfig.Password()` (und wie bisher in `Ai.cs`). Prüfen: `grep -l "System.Windows.Forms" src/<Kernklassen>` findet nichts.
- Arbeiten im Worktree `%USERPROFILE%\cssam-worktrees\sicherung-stufe-2` (Zweig `sicherung-stufe-2`), git dort mit `GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0=safe.directory GIT_CONFIG_VALUE_0=<pfad>`; globale Git-Konfiguration nicht ändern. Commits mit `git commit -F <Datei>`, Schlusszeile `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Kein Push und kein Merge ohne ausdrückliches OK des Users.

## Review Focus

1. **Dateinamen, die der Anbieter nicht erlaubt** (Leerzeichen/Punkt am Ende, sehr lange Namen) auf einem Ziel mit Umkodierung: werden übertragen, der Index führt den Originalnamen, ein zweiter Lauf ohne Änderung meldet 0 neu / 0 geändert → Test in Task 4.
2. **Anmeldung läuft mitten im Lauf ab** (nach dem Versionieren, vor dem Kopieren): Lauf endet als „Anmeldung abgelaufen“, nichts geht verloren, nach erneuter Anmeldung setzt der nächste Lauf fort → Test in Task 5.
3. **Netzlaufwerk-Buchstabe nicht verbunden bzw. Ziel abgezogen**: klare Meldung „Ziel nicht erreichbar“, lokaler Stand unverändert, neue Ziele werden als UNC gespeichert → Test in Task 8 (UNC-Umschreibung) und vorhandener Stufe-1-Test (nicht erreichbar).
4. **Ziel liegt in einer Quelle** (Quelle `D:\Daten`, Ziel `D:\Daten\Sicherung`) oder dasselbe Ziel in zwei Aufträgen: Speichern wird abgelehnt → Test in Task 9.
5. **Cloud-Anmeldung abgebrochen** (Browser geschlossen, Fenster abgebrochen): rclone-Prozess beendet, kein halbes Remote in der Konfiguration, kein Konto in `konten.json` → Test in Task 2.
6. **„Kopie holen“ in einen heiklen Ordner** (in einer Quelle, im Ziel, Ordner mit gleichnamigen Dateien): abgelehnt bzw. neue Namen mit „ (2)“, nichts überschrieben, Quelle und Ziel unverändert → Test in Task 11.

---

### Task 1: Datenmodell – Quellen mit festem Namen, Zielart, Ablageart

**Files:**
- Modify: `src/BackupJob.cs`
- Modify: `src/BackupRun.cs` (`ScanSources`: gespeicherte Namen statt `SourceScan.SourceName` zur Laufzeit)
- Modify: `src/BackupLog.cs` (nur wo `job.Sources` als Text benutzt wird)
- Test: `tests/ArchiveManager.Tests/JobStoreTests.cs`, `tests/ArchiveManager.Tests/RunTests.cs`

**Interfaces:**
- Produces:
  - `public enum TargetKind { Local, Network, Dropbox, OneDrive, GoogleDrive }`
  - `public enum StoreMode { TimeTravel, Mirror }` (Ablageart; Stufe 3 ergänzt `Encrypted`)
  - `public class BackupSource { public string Path = ""; public string Name = ""; }`
  - `BackupTarget` zusätzlich: `public TargetKind Kind = TargetKind.Local; public string Remote = ""; public StoreMode Mode = StoreMode.TimeTravel;` – `Path` = absoluter lokaler/UNC-Pfad, bei Cloud der Ordner beim Anbieter mit `/`, ohne führendes `/`. `[JsonIgnore] public bool IsCloud => Kind is Dropbox or OneDrive or GoogleDrive;`
  - `BackupJob.Sources` wird `List<BackupSource>`; `BackupJob.Format` entfällt (unbekannte JSON-Schlüssel werden ignoriert). `public BackupSource AddSource(string path)` vergibt den Namen mit `SourceScan.SourceName(path, <Namen der vorhandenen Quellen>)` und ändert vorhandene Namen nie.
  - `JobStore.Load()` liest alte Dateien: `Sources` als Textliste (eigener `JsonConverter` für `List<BackupSource>`), danach `JobStore.Normalize(BackupJob)`: leere Namen in Listenreihenfolge vergeben (gleiches Ergebnis wie Stufe 1 zur Laufzeit); Ziele mit `Kind == Local` und UNC-Pfad oder Netzlaufwerk-Buchstabe → `Network` (Pfad und Id bleiben unverändert).

- [ ] **Step 1: Failing tests** in `JobStoreTests.cs`:
  - `Load_OldSourcesAsStrings_AssignsNamesLikeStage1`: `jobs.json` mit `"Sources": ["C:\\a\\Docs", "D:\\b\\Docs"]` → Namen `Docs`, `Docs (2)`.
  - `Load_OldTarget_Unc_BecomesNetwork_PathAndIdUnchanged`: Ziel `{ "Id":"t1","Path":"\\\\srv\\f\\z" }` → `Kind == Network`, `Path` und `Id` gleich, `Mode == TimeTravel`.
  - `SaveLoad_RoundTrip_KeepsNamesKindRemoteMode` (Cloud-Ziel `Kind=Dropbox, Remote="dropbox-1a2b3c4d", Path="Archiv/Sich", Mode=Mirror`).
  - `AddSource_AfterRemovingOther_KeepsExistingNames`: Quellen `C:\a\Docs`, `D:\b\Docs` → erste entfernen → `AddSource("E:\\Docs")` liefert `Docs`, die verbleibende heißt weiter `Docs (2)`.
  - In `RunTests.cs`: `Run_UsesStoredSourceName`: Quelle mit `Name = "Eigen"` → nach dem Lauf liegt die Datei unter `aktuell\Eigen\…`.
- [ ] **Step 2:** `powershell -File tools\test.ps1` → die neuen Tests scheitern (Kompilierfehler zählt).
- [ ] **Step 3:** Modell, Converter, `Normalize`, `AddSource` umsetzen; `ScanSources` nimmt `s.Name`. Den bisherigen `Readme_JobsJsonExample_Deserializes`-Test grün halten (alte Textliste bleibt lesbar). Netzlaufwerk-Erkennung über `DriveInfo.DriveType == Network` (wie `src/Model.cs:378`).
- [ ] **Step 4:** `tools\test.ps1` → alle Tests grün.
- [ ] **Step 5:** Commit „Sicherung: Quellen mit festem Namen, Zielart und Ablageart“.

### Task 2: rclone-Konfiguration – Kennwort, Verschlüsselung, Konten, Einrichtung

**Files:**
- Create: `src/RcloneConfig.cs`
- Modify: `src/Rclone.cs` (Kennwort-Umgebungsvariable, `--ask-password=false`, Info-Zeilen mit Objekt sammeln)
- Test: `tests/ArchiveManager.Tests/RcloneConfigTests.cs`, Aufzeichnungen unter `tests/ArchiveManager.Tests/Data/` (JSON-Fragen von rclone)

**Interfaces:**
- Consumes: `BackupPaths.DataDir`, `BackupPaths.Rclone`, `TargetKind` (Task 1).
- Produces:
  - `Rclone(string exe, string configFile, string configPass = null)`; `public static Rclone ForUser()` = `new Rclone(BackupPaths.Rclone, RcloneConfig.FilePath, RcloneConfig.Password())`. Ist `configPass` gesetzt, bekommt der Prozess `RCLONE_CONFIG_PASS`; jeder Aufruf erhält `--ask-password=false`. Für Tests: `public List<string> CallLog` (je Aufruf eine Zeile, Argumente mit Leerzeichen verbunden) und `public int Calls => CallLog.Count`.
  - `RcloneResult.Actions : List<KeyValuePair<string,string>>` – Info-Zeilen mit `object` (Objekt, Meldung), z. B. „Copied (new)“, „Deleted“ (für Task 6).
  - `public static class RcloneConfig { string FilePath; string Password(); bool PasswordLost(); bool IsEncrypted(); void EnsureEncrypted(); List<string> Remotes(); void Delete(string remote); ConfigStep Begin(string remote, string type, IDictionary<string,string> preset, Progress p); ConfigStep Continue(string remote, ConfigStep last, string result, Progress p); ConfigStep Reconnect(string remote, Progress p); }` – `Password()` erzeugt beim ersten Aufruf 32 Zufallsbytes (Base64) und speichert sie DPAPI-geschützt in `<DataDir>\rclone.pass`; liefert `null`, wenn die Datei da ist, aber nicht entschlüsselt werden kann (`PasswordLost()` dann `true`).
  - `public sealed class ConfigStep { public bool Done; public string State, Name, Help, Default, Error; public bool Exclusive, IsPassword, Required; public List<KeyValuePair<string,string>> Examples; }` (aus rclones `--non-interactive`-JSON: `State`, `Option.Name/Help/Default/Examples/Exclusive/IsPassword/Required`, `Error`; `Done`, wenn rclone keine Frage mehr liefert).
  - `public sealed class Account { public string Remote, Name; public TargetKind Kind; }`, `public static class AccountStore { List<Account> Load(); void Save(List<Account>); string NewRemoteName(TargetKind k); }` – Datei `<DataDir>\konten.json`; Remote-Namen `dropbox-<8 hex>`, `onedrive-<8 hex>`, `drive-<8 hex>`.

- [ ] **Step 1: Failing tests:**
  - `Password_IsCreatedOnce_AndStoredProtected`: zweimal `Password()` → gleicher Wert; Datei `rclone.pass` enthält den Wert nicht im Klartext.
  - `EnsureEncrypted_ConfigWithAliasRemote_IsEncrypted_AndReadableWithPassword`: Remote `t` vom Typ `alias` über `Begin`/`Continue` anlegen (ohne Browser) → `EnsureEncrypted()` → `rclone.conf` enthält `RCLONE_ENCRYPT_V0` und nicht `alias`; `Remotes()` enthält `t`.
  - `Password_Undecryptable_ReturnsNull_PasswordLost`: `rclone.pass` mit Müll überschreiben → `Password() == null`, `PasswordLost() == true`.
  - `ConfigStep_Parses_RecordedOneDriveQuestion`: aufgezeichnetes JSON (`Data/onedrive-config_type.json`) → `Name == "config_type"`, `Examples` nicht leer, `Exclusive`.
  - `Begin_Cancelled_LeavesNoRemote`: `Begin("dropbox-test", "dropbox", …)`, erste Frage nicht beantworten, Abbruch-Pfad (`Delete`) → `Remotes()` enthält `dropbox-test` nicht. (Review Focus 5)
  - `AccountStore_RoundTrip_AndRemoteNamePattern` (`^dropbox-[0-9a-f]{8}$`).
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen. Wie das Kennwort beim ersten Verschlüsseln an `rclone config encryption set` gelangt, mit rclone 1.76.0 ausprobieren (z. B. `--password-command` mit einem Befehl, der das Kennwort aus einer nur dem Kindprozess gesetzten Umgebungsvariable ausgibt) – **nie als Argument**; Entscheidung als Kommentar in `RcloneConfig.EnsureEncrypted`. `Begin` = `rclone config create <remote> <type> <preset…> --non-interactive`, `Continue` = `… --continue --state <State> --result <result>`; Browser-Anmeldung startet rclone selbst (blockiert bis zum Ende; Abbruch über `Progress.Cancel` beendet den Prozess). `Reconnect` = erneute Anmeldung für ein vorhandenes Remote (Mechanismus mit 1.76.0 prüfen, z. B. `config reconnect` bzw. `config update … --non-interactive`).
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „rclone: verschlüsselte Konfiguration, Konten, Einrichtung ohne Konsole“.

### Task 3: Fehlerarten von rclone, Ergebnisse, Rückgabewerte

**Files:**
- Create: `src/RcloneErrors.cs`
- Modify: `src/BackupRun.cs` (nur `RunResult` erweitern), `src/BackupLog.cs` (`ResultText`, `BackupCli.ExitCode`)
- Test: `tests/ArchiveManager.Tests/RcloneErrorsTests.cs`, `tests/ArchiveManager.Tests/CliTests.cs`

**Interfaces:**
- Produces:
  - `public enum RcloneProblem { None, AuthExpired, QuotaFull, Blocked, Unreachable }`
  - `public static class RcloneErrors { public static RcloneProblem Classify(IEnumerable<string> messages); public static string Text(RcloneProblem p, TargetKind k); }` – prüft nur den Meldungsteil (ohne `object: `-Präfix), Groß-/Kleinschreibung egal. Startmenge der Muster: Anmeldung `invalid_grant`, `token expired`, `expired_access_token`, `invalid_access_token`, `couldn't fetch token`, `InvalidAuthenticationToken`; Speicher `insufficient_space`, `insufficientStorage`, `storageQuotaExceeded`, `quotaExceeded`, `quota exceeded`; Firma `AADSTS65001`, `AADSTS50105`, `AADSTS53003`, `admin consent`/`admin_consent`; nicht erreichbar `no such host`, `connection refused`, `network is unreachable`, `i/o timeout`, `directory not found`. Texte z. B. „Anmeldung bei Dropbox abgelaufen – bitte neu anmelden.“
  - `RunResult` zusätzlich: `AuthExpired, AuthMissing, QuotaFull, Blocked, AlreadyRunning`.
  - `public static int BackupCli.ExitCode(IEnumerable<RunResult> results)` nach den Global Constraints.

- [ ] **Step 1: Failing tests:** je Fehlerart ein `Classify`-Test mit einer realistischen rclone-Meldung (z. B. `"couldn't fetch token: invalid_grant: maybe token expired?"` → AuthExpired), `Classify_FileNameContaining401_IsNone` (`"Docs/401.pdf: object not found"` → None), `ExitCode_PicksMostImportant` (`[Warnings, TargetUnreachable, AuthExpired]` → 16; `[Ok, AlreadyRunning]` → 15; `[Ok]` → 0).
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen; `BackupCli.Run` nutzt `ExitCode`. Bestehenden Test `Cli_RunAlreadyRunning_Returns13` erst in Task 5 anpassen (die Sperre entsteht dort).
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Sicherung: Fehlerarten von rclone und Rückgabewerte“.

### Task 4: Zielzugriff über rclone (`TargetFs`)

**Files:**
- Create: `src/TargetFs.cs`
- Test: `tests/ArchiveManager.Tests/TargetFsTests.cs` (+ Helfer `TestRemote` in `TestDir.cs`: legt in einem Test-Datenordner ein `alias`-Remote `t` auf einen Ordner an)

**Interfaces:**
- Consumes: `Rclone`, `RcloneConfig` (Task 2), `RcloneErrors` (Task 3), `BackupTarget` (Task 1).
- Produces:
  - `public sealed class TargetEntry { public string Rel; public long Size; public long WriteTime; /* FILETIME UTC wie Native */ public bool IsDir; public Dictionary<string,string> Hashes; }`
  - `public sealed class TargetCheck { public bool Ok; public RcloneProblem Problem; public string Message; }`
  - `public sealed class TargetFs` mit `TargetFs(BackupTarget t, Rclone rc)`, `string Root`, `bool IsLocal`, `string Address(string rel)` (Rel mit `/`; lokal mit `\` zusammengesetzt, Cloud `remote:pfad/rel`), `TargetCheck Check()` (Wurzel vorhanden und beschreibbar; legt nichts an), `Dictionary<string,TargetEntry> List(string relDir, bool recursive)` (Schlüssel relativ zu `relDir`, `/`, ohne Groß-/Kleinschreibung; fehlender Ordner → leer), `Dictionary<string,TargetEntry> Stat(string relDir, IEnumerable<string> rels)` (**ein** rclone-Aufruf, z. B. `lsjson --files-from-raw`; fehlende fehlen), `bool Exists(string rel)`, `byte[] Read(string rel)` (null = fehlt), `void WriteAtomic(string rel, byte[] data)` (temporärer Name im selben Ordner, dann `moveto`), `void Delete(string rel)`, `void Mkdir(string rel)`, `bool SameContent(string rel, string localFile)` (lokal/UNC exakt, Cloud über gemeinsame Prüfsummenart `lsjson --hash` ↔ `rclone hashsum <art>`; keine gemeinsame → false).
  - Fehler werfen `TargetException : Exception` mit `RcloneProblem Problem`.
  - `public List<string> Duplicates` – Pfade, die eine Auflistung mehrfach geliefert hat (Google Drive erlaubt doppelte Namen); der Lauf macht daraus Warnungen (Task 5). Auswertung in `internal static List<TargetEntry> ParseLsjson(string json, List<string> duplicates)`.

- [ ] **Step 1: Failing tests** – als `[Theory]` über „lokaler Ordner“ und „alias-Remote `t:`“:
  - `WriteAtomic_Read_Exists_Delete_RoundTrip` (auch in noch fehlendem Unterordner).
  - `List_Recursive_ReturnsFilesWithSizeAndTime` (Zeit = gesetzte Änderungszeit, exakt bei lokal).
  - `Stat_ThreeRequested_OneMissing_ReturnsTwo_InOneCall` (`rc.Calls` steigt um 1).
  - `LongPathOver260_And_OddNames_AreListedExactly` (Namen `Ende .txt`, `Punkt.`, `＊Vollbreite.txt`, Pfad > 260 Zeichen).
  - `SameContent_EqualContentOtherTime_True_DifferentContentSameSize_False`.
  - `Check_MissingRoot_NotOk_Unreachable`, `Check_DoesNotCreateRoot`.
  - `ParseLsjson_DuplicateName_ReportedOnce` (aufgezeichnetes `lsjson` mit zweimal `Docs/a.pdf` → ein Eintrag, `duplicates == ["Docs/a.pdf"]`).
  - Review Focus 1: `UploadToEncodingTarget_NameWithTrailingSpace_SecondListMatches` – Ziel mit Umkodierung (lokales Backend mit OneDrive-Kodierung, z. B. Verbindungsparameter `:local,encoding=…:`; Mechanismus beim Umsetzen prüfen) → `List` liefert den Originalnamen.
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** `TargetFs` umsetzen (rclone `lsjson`, `cat`, `rcat` bzw. `copyto`, `moveto`, `deletefile`, `mkdir`, `hashsum`); rclone-Fehler über `RcloneErrors.Classify` in `TargetException` übersetzen.
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Sicherung: Zielzugriff über rclone“.

### Task 5: Zeitreise-Lauf über `TargetFs`, Benutzersperre

**Files:**
- Modify: `src/BackupRun.cs`, `src/BackupLog.cs` (`WriteTarget(RunReport r, BackupTarget t)` über `TargetFs`)
- Create: `src/RunLock.cs`
- Test: `tests/ArchiveManager.Tests/RemoteRunTests.cs`, Anpassungen in `RunTests.cs`, `FullRunTests.cs`, `CliTests.cs`

**Interfaces:**
- Consumes: `TargetFs`, `TargetCheck`, `TargetException` (Task 4), `RunResult`-Erweiterung, `RcloneErrors` (Task 3), `Rclone.ForUser()` (Task 2).
- Produces:
  - `public static class RunLock { public static IDisposable TryAcquire(); public static bool IsHeld(); }` – Sperrdatei `<DataDir>\sicherung.lock` (`FileShare.None`), gilt prozessübergreifend je Benutzer.
  - `BackupRunner.Run(job, target, o, p)` unverändert in der Signatur; holt zuerst `RunLock.TryAcquire()` (sonst `Result = AlreadyRunning`, nichts geändert), prüft das Ziel über `TargetFs.Check()` (`Unreachable` → `TargetUnreachable`, `AuthExpired`/`Blocked` entsprechend, Cloud-Ziel ohne lesbares Kennwort → `AuthMissing`), verzweigt nach `target.Mode` (Mirror → Task 6).
  - `RunFailed` trägt `RcloneProblem`; `Call(...)` klassifiziert unerklärte rclone-Fehler und setzt so `Result` (AuthExpired/QuotaFull/Blocked/TargetUnreachable).
  - Testhaken `internal static Func<RcloneResult, RcloneResult> TestAfterCall` (wird nach jedem rclone-Aufruf des Laufs angewendet).

- [ ] **Step 1: Failing tests** in `RemoteRunTests.cs` (Ziel = alias-Remote `t:ziel`, Ablageart Zeitreise): `FirstRun_TransfersAll_WritesStandAndJobMarker`, `ChangeAndDelete_AreVersioned`, `ResumeAfterFailAfterMove_NothingLost`, `FullRun_FindsFileDeletedAtTarget`, `SecondJobSameTarget_Fails_ChangesNothing`, `DryRun_OnEmptyTarget_WritesNothing` (danach `List("", true)` leer, kein `job.txt`), `UserLockHeld_ReturnsAlreadyRunning_ChangesNothing`, Review Focus 2: `AuthErrorAfterMove_ResultAuthExpired_NextRunResumes` (`TestAfterCall` liefert beim ersten `copy` Exit 1 + `"couldn't fetch token: invalid_grant"`; danach ohne Haken: alle Dateien in `aktuell`, alte Fassungen genau einmal im Journal), `CloudTarget_PasswordLost_ResultAuthMissing` (Ziel `Kind = Dropbox, Remote = "t"` auf das alias-Remote, `rclone.pass` unlesbar gemacht → `AuthMissing`, nichts geändert). In `CliTests.cs`: `Cli_RunAlreadyRunning_Returns13` → `…_Returns15` (Sperre über `RunLock` halten).
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Alle Zielzugriffe in `BackupRunner` (`CanWriteDir`, `GetInfo`, `Exists`, `List`, `ListFiles`, `DeleteFile`, `WriteAtomic` aufs Ziel, `TargetStands`, `CheckOwner`, `NextStamp`, `SameContent`, `Finish`, `Matches`) über `TargetFs`; Einzelprüfungen je Datei durch `Stat`/`List` gebündelt (Regulärer Lauf listet das Ziel nicht vollständig). rclone-Adressen über `TargetFs.Address`. `TargetFs.Duplicates` nach jeder Auflistung als Warnung „Am Ziel gibt es diesen Namen mehrfach: …“ ins Protokoll; der Lauf geht weiter. Lokaler Zustand (`letzter.tsv.gz`, `offen.tsv`, `abgleich.txt`, `lauf.lock`) bleibt Dateisystem.
- [ ] **Step 4:** `tools\test.ps1` → **alle** Tests grün (Stufe-1-Tests unverändert bis auf den Rückgabewert 15). Prüfen: `grep -n "Path.Combine(root\|Native\.\(GetInfo\|Exists\|List\|DeleteFile\|CanWriteDir\)" src/BackupRun.cs` findet nur noch Quellzugriffe.
- [ ] **Step 5:** Commit „Sicherung: Zeitreise-Lauf über Zielzugriff, Sperre je Benutzer“.

### Task 6: Ablageart „Spiegel“

**Files:**
- Create: `src/MirrorRun.cs`
- Modify: `src/BackupRun.cs` (Verzweigung, gemeinsame Teile wie `ScanSources`/`Count`/`Plan` für beide nutzbar machen), `RunReport` (`public int Corrected;`, `public List<string> CorrectedRels`)
- Test: `tests/ArchiveManager.Tests/MirrorTests.cs`

**Interfaces:**
- Consumes: `TargetFs` (Task 4), `RcloneResult.Actions` (Task 2), `RunLock`/`BackupRunner.Run` (Task 5).
- Produces: `internal static class MirrorRunner { internal static void Run(BackupJob job, TargetFs fs, string state, RunOptions o, Progress p, RunReport rep); }`; Verwaltungsdatei-Format (UTF-8, CRLF):
  ```
  #CSAM-MIRROR 1
  <jobId>
  <Auftragsname>
  stand=<Stempel des letzten abgeschlossenen Laufs oder leer>

  <Lesetext Deutsch>

  <Lesetext Englisch>
  ```
  Lesetext (fest, nicht übersetzt): „Automatisch erstellte Kopie (CSS ArchiveManager, Auftrag „<Name>“), Stand <TT.MM.JJJJ HH:mm>. Nur lesen – Änderungen in diesem Ordner werden beim nächsten Abgleich überschrieben.“ / „Automatically created copy (CSS ArchiveManager, job "<name>"), as of <YYYY-MM-DD HH:mm>. Read only – changes in this folder are overwritten by the next full run.“

- [ ] **Step 1: Failing tests** (lokales Ziel und alias-Remote): `FirstRun_CopiesSourcesAsFolders_WritesMarker_NoVersions` (`<Ziel>\Docs\…`, kein `aktuell`/`versionen`/`_archivemanager`), `Regular_NewChangedDeleted_DeletedIsRemovedAtTarget`, `Regular_DoesNotListWholeTarget` (`CallLog` enthält kein rekursives `lsjson` der Zielwurzel), `Full_CorrectsChangedDeletedAndAddedFilesAtTarget_ReportsCorrected`, `Marker_OtherJob_Fails_ChangesNothing`, `Marker_StampMismatch_FallsBackToFullRun`, `DryRun_WritesNothing`, `SecondSourceAddedLater_NoRearrangement`, `RemovedSource_FolderIsRemovedFromMirror` (nur Dateien aus dem letzten Stand, fremde Dateien in der Zielwurzel bleiben), `ExcludedAndOnlineFiles_NotDeletedAtTarget`.
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen: regulär = Vergleich mit lokalem Stand, `rclone copy --files-from-raw --no-traverse` für neu/geändert, `rclone delete --files-from-raw` für gelöscht, Erfolg per `Stat` prüfen; Abgleich = `rclone sync <Quelle> <Ziel>/<Q> --filter-from … --ignore-case --fix-case --retries 1` ohne `--backup-dir`, Korrekturen aus `RcloneResult.Actions` (Objekte, die nicht in `cs.New/Changed/Deleted` stehen); Protokoll **nicht** ans Ziel (`BackupLog.WriteTarget` gibt bei Mirror `null` zurück). Index lokal wie bei Zeitreise (Prüfsummen nach `job.Hash`).
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Sicherung: Ablageart Spiegel“.

### Task 7: Verlauf je Ziel und Warteschlange

**Files:**
- Create: `src/RunHistory.cs`, `src/BackupQueue.cs`
- Modify: `src/BackupLog.cs` (`BackupCli.Run` schreibt Verlauf)
- Test: `tests/ArchiveManager.Tests/QueueTests.cs`, `CliTests.cs`

**Interfaces:**
- Consumes: `BackupRunner.Run`, `RunLock` (Task 5), `BackupLog.WriteLocal/WriteTarget`.
- Produces:
  - `public enum RunKind { Regular, Full, DryRun }`
  - `public sealed class RunEntry { public DateTime Start, End; public RunKind Kind; public RunResult Result; public int New, Changed, Versioned, Deleted, Skipped, Corrected, Warnings, Errors; public string LogPath; }`
  - `public static class RunHistory { void Append(string jobId, string targetId, RunKind kind, RunReport r, string logPath); List<RunEntry> Read(string jobId, string targetId); RunEntry LastReal(string jobId, string targetId); /* letzter Lauf, der weder Probelauf noch AlreadyRunning war */ }` – Datei `<DataDir>\stand\<jobId>\<zielId>\verlauf.tsv`, erste Zeile `#CSAM-VERLAUF 1`, je Lauf eine Tab-getrennte Zeile.
  - `public enum QueueState { Waiting, WaitingForOther, Running }`, `public sealed class QueueItem { public string JobId, TargetId; public RunKind Kind; public QueueState State; }`
  - `public sealed class BackupQueue { event Action Changed; event Action<QueueItem, RunReport> Finished; IReadOnlyList<QueueItem> Items; QueueItem Current; Progress Progress; bool Busy; void Enqueue(BackupJob job, BackupTarget target /* null = alle Ziele nacheinander */, RunKind kind); bool Remove(QueueItem item) /* nur wartende */; void CancelCurrent(); }` – eigener Hintergrund-Thread; vor jedem Lauf warten, solange `RunLock.IsHeld()` (Zustand `WaitingForOther`); danach Lauf, `WriteLocal`, `WriteTarget`, `RunHistory.Append`, `Finished`. Gleicher Auftrag+Ziel+Art doppelt eingereiht → ignoriert. Ereignisse kommen vom Hintergrund-Thread (Oberfläche marshalt selbst).

- [ ] **Step 1: Failing tests:** `History_AppendRead_LastRealSkipsDryRun`, `Queue_TwoJobs_RunOneAfterAnother_NeverOverlap` (über `TestAfterCall` Zeitstempel sammeln), `Queue_DuplicateEnqueue_Ignored`, `Queue_RemoveWaiting_RemovesOnlyWaiting`, `Queue_CancelCurrent_ReportsCancelled_NextItemRuns`, `Queue_WaitsWhileOtherProcessHoldsLock` (Sperre im Test halten, Zustand `WaitingForOther`, nach Freigabe läuft es), `Cli_Job_AppendsHistoryLine`.
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen.
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Sicherung: Verlauf je Ziel und Warteschlange“.

### Task 8: Zielassistent und verbundene Konten

**Files:**
- Create: `src/TargetWizard.cs` (Assistent), `src/AccountsForm.cs` (Verbundene Konten), `src/TargetSetup.cs` (testbare Logik), `src/NetPath.cs`
- Modify: `src/Words.cs` (`WNetGetConnection` nach `NetPath` verschieben und von dort nutzen)
- Modify: `src/MainForm.cs` (nur Shot-Modi `ziel`, `ziel:login`, `konten`)
- Test: `tests/ArchiveManager.Tests/TargetSetupTests.cs`

**Interfaces:**
- Consumes: `RcloneConfig`, `ConfigStep`, `AccountStore`, `Account` (Task 2), `TargetFs` (Task 4), `BackupTarget`/`TargetKind`/`StoreMode` (Task 1).
- Produces:
  - `public static class NetPath { public static string ToUnc(string path); }` – Netzlaufwerk-Buchstabe → `\\Server\Freigabe\…`, sonst unverändert.
  - `public static class TargetSetup { public static TargetCheck Test(BackupTarget t); /* Ordner anlegen falls fehlend, Datei _csam-test-<guid>.tmp schreiben/lesen/löschen, kein job.txt */ public static string AutoAnswer(TargetKind k, ConfigStep s); /* null = Nutzer fragen */ public static string WebUrl(BackupTarget t); }`
  - `public sealed class TargetWizard : Form { public TargetWizard(BackupJob job); public BackupTarget Result; }` – Seiten: Art → Ort → Ablageart → Verbindungstest → Name.
  - `public sealed class AccountsForm : Form` – Liste der Konten mit nutzenden Zielen (über alle Aufträge), „Abmelden“ nur ohne Ziele (`RcloneConfig.Delete` + `AccountStore`), Hinweis „Zugriff zusätzlich beim Anbieter entziehen“.
- Festlegungen für den Assistenten:
  - Lokal/Netz: Ordnerauswahl; Netz zusätzlich UNC-Eingabe; gespeichert wird `NetPath.ToUnc(...)`.
  - Cloud: vorhandenes Konto wählen oder „Neues Konto anmelden“ (Kontoname vorbelegt „Dropbox“, „OneDrive 2“ …). Anmeldung über `RcloneConfig.Begin/Continue`; `AutoAnswer`: `config_is_local` → `true`; Google `scope` → `drive` (oder `drive.file`, wenn beim Umsetzen geprüft und ausreichend), Team-Drive-Fragen → `false`; OneDrive `config_type` → `onedrive`; alle anderen Fragen als Auswahl/Eingabe mit rclones Hilfetext (Englisch erlaubt). Während der Browser-Anmeldung: „Bitte im Browser anmelden …“ + „Abbrechen“ (Abbruch → `RcloneConfig.Delete`, kein Konto). „Erweitert“: eigene Client-ID/-Geheimnis für alle drei (Preset `client_id`, `client_secret`). Google: Hinweis + Schritt-für-Schritt-Anleitung (Link `https://rclone.org/drive/#making-your-own-client-id`; Projekt anlegen, Drive-API aktivieren, Zustimmungsbildschirm „Extern“, **Status „In Produktion“**, Client-ID Typ Desktop).
  - Ordner beim Anbieter: Ordnerbaum über `TargetFs`-Auflistung nur von Ordnern, „Neuer Ordner“.
  - Ablageart: „mit Zeitreise“ (Vorgabe) / „Spiegel“; bei Spiegel Warnung „Ein Spiegel ist keine Sicherung: Was in der Quelle gelöscht oder beschädigt wird, ist nach dem nächsten Lauf auch im Spiegel so.“ und bei Cloud-Spiegel der Tipp „Den Ordner beim Anbieter nur mit Leserechten teilen.“
  - Letzte Seite bei Cloud: „Der Anbieter kann die Dateien lesen.“ (AN-64). Speichern erst nach bestandenem Test.
  - `WebUrl`: lokal/Netz → `null` (Explorer); Dropbox `https://www.dropbox.com/home/<Pfad, je Segment URL-kodiert>`; OneDrive `https://onedrive.live.com/`; Google Drive `https://drive.google.com/drive/my-drive`.

- [ ] **Step 1: Failing tests:** `Test_LocalAndAlias_CreatesFolder_LeavesNoTestFile_NoJobMarker`, `Test_MissingDrive_NotOk_Unreachable`, `ToUnc_LocalPath_Unchanged`, `ToUnc_UncPath_Unchanged`, `AutoAnswer_ConfigIsLocal_True`, `AutoAnswer_OneDriveConfigType_Onedrive`, `AutoAnswer_UnknownQuestion_Null` (aus aufgezeichnetem JSON), `WebUrl_Dropbox_EncodesSegments` (`Archiv/Ä b` → `https://www.dropbox.com/home/Archiv/%C3%84%20b`).
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen; Fenster im vorhandenen Stil (`UiUtil`, `CaptionForm` wo passend). Shot-Modi: `--shot <Ordner> <png> de ziel data=<Testordner>` (Seite „Art“), `ziel:login` (Anmeldeseite im Wartezustand, ohne echten rclone-Aufruf), `konten` (mit Testkonten aus `konten.json` des Testordners).
- [ ] **Step 4:** `tools\test.ps1` → grün; Bildschirmfotos der drei Shot-Modi ansehen (Texte vollständig, nichts abgeschnitten).
- [ ] **Step 5:** Commit „Sicherung: Zielassistent und verbundene Konten“.

### Task 9: Auftragsfenster und Prüfungen beim Speichern

**Files:**
- Create: `src/JobForm.cs`, `src/JobCheck.cs`
- Modify: `src/MainForm.cs` (nur Shot-Modi `auftrag`, `auftrag:neu`)
- Test: `tests/ArchiveManager.Tests/JobCheckTests.cs`

**Interfaces:**
- Consumes: `BackupJob`, `BackupSource`, `AddSource` (Task 1), `TargetWizard` (Task 8), `JobStore`.
- Produces:
  - `public static class JobCheck { public static List<string> Validate(BackupJob job, IEnumerable<BackupJob> others); public static bool HasTimeTravel(BackupJob job); }` – Meldungen (übersetzt): Name leer; Name schon vergeben (ohne Groß-/Kleinschreibung); keine Quelle; kein Ziel; Quelle fehlt; zwei gleiche Quellen; **Ziel in einer Quelle oder Quelle in einem Ziel** (lokal/Netz, kanonisch über `NetPath.ToUnc`, ohne Groß-/Kleinschreibung, mit abschließendem `\` verglichen); **gleiches Ziel in einem anderen Auftrag** (gleiche Art + Remote + Pfad, ohne Groß-/Kleinschreibung).
  - `public sealed class JobForm : Form { public JobForm(BackupJob job /* null = neu */); public BackupJob Result; }` – Felder wie in der Spec-Skizze 5.5 (Name, Quellen mit Ordnername am Ziel, Ziele mit Ablageart und Cloud-Hinweis, Ausschlüsse ein Muster je Zeile, drei Optionen). Ziele: hinzufügen (Assistent), entfernen, umbenennen; Ort/Ablageart eines gespeicherten Ziels nicht änderbar. Dauerhafter Hinweis, wenn `!HasTimeTravel`.
- Festlegung (Abweichung vom Spec-Wortlaut 5.5, Ruling): Der Hinweis beim Entfernen einer Quelle hängt von der Ablageart ab – Zeitreise: „Ihre Dateien werden beim nächsten Lauf am Ziel nach „versionen“ verschoben und bleiben dort erhalten.“; Spiegel: „Ihr Ordner wird beim nächsten Lauf aus dem Spiegel entfernt.“ Grund: So verhält sich der Kern (Stufe 1 versioniert Dateien entfernter Quellen; ein Spiegel ist eine genaue Kopie).

- [ ] **Step 1: Failing tests:** je Prüfregel ein Test, u. a. `TargetInsideSource_Rejected` (Quelle `<tmp>\Daten`, Ziel `<tmp>\Daten\Sicherung`), `SourceInsideTarget_Rejected`, `SimilarPrefixNotInside_Accepted` (`<tmp>\Daten` vs. `<tmp>\Daten2`), `SameTargetInOtherJob_Rejected` (Cloud: gleiches Remote + `archiv/x` vs. `Archiv/X`), `DuplicateNameCaseInsensitive_Rejected`, `ValidJob_NoMessages`.
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen; Shot-Modi `auftrag` (Testauftrag aus `data=`-Ordner mit Zeitreise- und Spiegel-Ziel) und `auftrag:neu`.
- [ ] **Step 4:** `tools\test.ps1` → grün; Bildschirmfotos ansehen.
- [ ] **Step 5:** Commit „Sicherung: Auftragsfenster“.

### Task 10: Bereich „Sichern“ im Hauptfenster

**Files:**
- Create: `src/BackupStatus.cs` (`TargetStatus`, `BackupStatus`, ohne WinForms), `src/BackupView.cs` (Bereich), `src/RunViews.cs` (Fenster „Probelauf“ und Protokoll-Lesefenster)
- Modify: `src/MainForm.cs` (Umschaltung, Einbettung, gemeinsame Statuszeile, gegenseitiger Ausschluss, Schließen-Rückfrage, Shot-Modi), `src/Program.cs` (Shot-Argument `data=<Ordner>` → `BackupPaths.DataDirOverride`)
- Test: `tests/ArchiveManager.Tests/BackupViewTests.cs` (nur die reinen Funktionen)

**Interfaces:**
- Consumes: `BackupQueue`, `RunHistory`, `RunEntry`, `RunKind` (Task 7), `JobForm` (Task 9), `TargetWizard`, `AccountsForm`, `TargetSetup.WebUrl` (Task 8), `RcloneConfig.Reconnect` (Task 2), `JobStore`.
- Produces:
  - `public enum TargetStatus { Never, Ok, Warnings, Failed, AuthExpired, AuthMissing, QuotaFull, Blocked, Unreachable, Running, Waiting }` – jeder mit eigenem Text und Symbol (✔ Ok, ⚠ Warnings, ✖ alle Fehlerzustände, – Never).
  - `public static class BackupStatus { public static TargetStatus Of(RunEntry lastReal, bool running, bool waiting); public static TargetStatus Worst(IEnumerable<TargetStatus> s); }` (Rangfolge für die Auftragszeile: Running > Waiting > AuthExpired = AuthMissing = QuotaFull = Blocked = Failed > Unreachable > Warnings > Never > Ok)
  - `public sealed class BackupView : UserControl` – Auftragsliste zweistufig (Auftrag, darunter Ziele mit Art, Ablageart, Zustand, letztem Lauf, Dauer), Knöpfe „Neu …“, „Bearbeiten …“, „Löschen“, „Jetzt sichern“, „Probelauf“, „Abgleichlauf“, „Ziel öffnen“, „Verbundene Konten …“, je Zeile mit Anmeldefehler „Neu anmelden“; Verlauf des gewählten Ziels mit „Protokoll“; Warteschlange sichtbar, wartende entfernbar.
- Festlegungen:
  - Umschaltung `[ Prüfen | Sichern ]` als oberste Zeile unter der Titelleiste; „Prüfen“ zeigt die bisherigen Bereiche ①②③ und Ergebnisliste unverändert, „Sichern“ den `BackupView`; Statuszeile gemeinsam. Gewählte Ansicht in der ini (`Ansicht` = `pruefen`/`sichern`).
  - Läuft eine Sicherung, starten Prüf-Funktionen nicht und umgekehrt; statt stiller Sperre die Meldung „Eine Sicherung läuft – bitte warten oder abbrechen.“ bzw. „Eine Prüfung läuft – bitte warten oder abbrechen.“
  - Fortschritt/Abbrechen der laufenden Sicherung in der vorhandenen Statuszeile (`BackupQueue.Progress`).
  - Fenster schließen bei laufender oder wartender Sicherung: Rückfrage „Sicherung läuft – abbrechen und beenden?“; bei Ja `CancelCurrent`, Warteschlange leeren, warten bis der Lauf endet, dann schließen.
  - Auftrag löschen: Rückfrage mit Liste der Ziele; löscht Auftrag (`JobStore`) und `<DataDir>\stand\<jobId>`; Meldung, dass die Sicherungen an den Zielen bleiben und die Zielordner an den gelöschten Auftrag gebunden bleiben.
  - Probelauf: nach Ende Fenster mit Zählern und `RunReport.Planned`.
  - Fehlt `tools\rclone.exe`: Hinweis im Bereich statt leerer Liste.
  - „Ziel öffnen“: lokal/Netz `UiUtil.ShowInExplorer` (Zeitreise: `aktuell`), Cloud `TargetSetup.WebUrl` im Standardbrowser.
  - Shot-Modi (immer mit `data=<Testordner>`): `sichern` (Liste mit allen Zuständen aus vorbereitetem Verlauf), `sichern:probelauf`, `sichern:protokoll`.

- [ ] **Step 1: Failing tests:** `Status_NoRun_Never`, `Status_LastRealWarnings_Warnings_DryRunIgnored`, `Status_QuotaFull_IsOwnStatus`, `Status_Running_Overrides`, `Worst_FailedBeatsUnreachableBeatsWarnings`.
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen (MainForm: bestehende Zeilen 0–4 in einen Container für „Prüfen“, neue Zeile für die Umschaltung; `SetBusy`/`RunBg` respektieren den Sicherungszustand).
- [ ] **Step 4:** `tools\test.ps1` → grün; exe lokal bauen und kopieren, Shot-Modi `sichern`, `sichern:probelauf`, `sichern:protokoll`, dazu bestehende Modi `frame` und ohne Modus (Ansicht „Prüfen“ unverändert) fotografieren und ansehen. Ein echter Lauf über die Oberfläche auf einen lokalen Testordner (Testdatenordner, Shot-freier Start der lokalen Kopie) durch den Umsetzer: anlegen, sichern, Probelauf, Abgleichlauf, Abbrechen und Fortsetzen.
- [ ] **Step 5:** Commit „Sicherung: Bereich Sichern im Hauptfenster“.

### Task 11: Vergleichsansicht Quelle ↔ Ziel

**Files:**
- Create: `src/TargetCompare.cs` (testbare Logik), `src/CompareForm.cs` (Fenster mit zwei Panels)
- Modify: `src/BackupView.cs` (Knopf „Vergleichen …“ auf Zielzeilen), `src/MainForm.cs` (nur Shot-Modi `vergleich`, `vergleich:alle`)
- Test: `tests/ArchiveManager.Tests/CompareTests.cs`

**Interfaces:**
- Consumes: `TargetFs`, `TargetEntry`, `TargetException` (Task 4), `SourceScan.Scan`, `ExcludeRules` (wie `BackupRunner.ScanSources`), `RunLock` (Task 5), `BackupQueue.Enqueue` (Task 7), `RcloneConfig.Reconnect` (Task 2), `BackupSource`/`StoreMode` (Task 1).
- Produces:
  - `public enum CompareState { Same, OnlySource, OnlyTarget, Different, Excluded, OnlineOnly }`
  - `public sealed class CompareEntry { public string Name; public bool IsDir; public CompareState State; public long SrcSize, SrcTime, DstSize, DstTime; public int Diffs; /* Ordner: Unterschiede darunter */ }`
  - `public sealed class CompareResult { public DateTime Taken; public int Same, OnlySource, OnlyTarget, Different; public List<string> Warnings; public List<CompareEntry> Dir(string rel); /* Einträge eines Ordners, rel mit '/', "" = Wurzel mit den Quellordnern */ }`
  - `public static class TargetCompare { public static CompareResult Run(BackupJob job, BackupTarget t, Progress p); internal static CompareResult Build(List<IndexEntry> src, List<string> online, List<string> unreadable, Dictionary<string,TargetEntry> dst, ExcludeRules rules); public static string TargetDir(BackupTarget t, BackupSource s); /* Zeitreise "aktuell/<Name>", Spiegel "<Name>" */ public static string CheckFetchDir(BackupJob job, BackupTarget t, string localDir); /* Fehlermeldung oder null */ public static int Fetch(BackupJob job, BackupTarget t, string baseRel, IEnumerable<string> rels, string localDir, Progress p); }`
  - `Run` und `Fetch` holen zuerst `RunLock.TryAcquire()` (sonst `TargetException` mit eigenem Text „Eine Sicherung läuft …“), halten die Sperre bis zum Ende, je Quelle genau **ein** `TargetFs.List(TargetDir(…), true)`.
  - `Fetch`: Dateiliste ab `baseRel`, **ein** rclone-Aufruf (`copy --files-from-raw` in einen temporären Unterordner von `localDir`, danach lokal umbenennen/verschieben mit „ (2)“ bei vorhandenen Namen; nie überschreiben). Rückgabe = Anzahl geholter Dateien.
  - `public sealed class CompareForm : Form { public CompareForm(BackupJob job, BackupTarget t, BackupQueue q); }` – Layout und Tasten wie Spec 5.7; Einlesen in eigenem Thread mit Fortschritt und „Abbrechen“; Liste je Panel im virtuellen Modus.

- [ ] **Step 1: Failing tests** in `CompareTests.cs`:
  - `Build_ClassifiesSameOnlySourceOnlyTargetDifferent` (Größe ungleich → Different; Zeit +1 s → Same; Zeit +3 s → Different).
  - `Build_FolderCountsDiffsBelow` (Ordner `a` mit Unterschied in `a/b/c.txt` → `Diffs == 1` auf `a` und `a/b`).
  - `Build_TargetOnlyExcludedFile_IsExcluded_NotCounted`, `Build_OnlinePlaceholder_IsOnlineOnly_NotCounted`.
  - `Build_UnreadableSourceFolder_TargetEntriesNotOnlyTarget`.
  - `Run_TimeTravel_ComparesAktuell_IgnoresVersionenAndAdmin` und `Run_Mirror_ComparesSourceFolder_IgnoresMarkerFile` (lokales Ziel und alias-Remote `t:` nach einem echten Lauf aus Task 5/6, danach Datei in Quelle ändern → genau 1 Different).
  - `Run_OneListingPerSource` (`rc.Calls` je Quelle +1 für die Zielseite).
  - `Run_WhileLockHeld_Throws_ChangesNothing`, `Run_HoldsLockDuringListing` (über `TestAfterCall`: `RunLock.IsHeld()` während des Aufrufs).
  - `CheckFetchDir_InsideSource_Rejected`, `CheckFetchDir_InsideTarget_Rejected`, `CheckFetchDir_Other_Ok`.
  - `Fetch_ExistingName_GetsSuffix2_NothingOverwritten`, `Fetch_KeepsFolderStructureBelowBase`, `Fetch_SourceAndTargetUnchanged` (Review Focus 6).
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** `TargetCompare` umsetzen; `CompareForm` im vorhandenen Stil (`CaptionForm`, `UiUtil`), beide Panels synchron, Filter „Nur Unterschiede“ (Vorgabe) / „Alle“, Zähler unten, „Kopie holen … F5“ (Ordnerauswahl, `CheckFetchDir`, danach Meldung mit „Im Explorer zeigen“), „Abgleichlauf einreihen“ (`BackupQueue.Enqueue(job, t, RunKind.Full)`), Anmeldefehler mit „Neu anmelden“. `BackupView`: „Vergleichen …“ nur auf Zielzeilen; während einer Sicherung die Meldung aus Task 10 statt Öffnen. Shot-Modi (mit `data=<Testordner>` und vorbereitetem lokalem Ziel): `vergleich` (Unterschiede), `vergleich:alle`.
- [ ] **Step 4:** `tools\test.ps1` → grün; Bildschirmfotos ansehen (beide Panels, Zustände und Zähler vollständig lesbar). Von Hand an der lokalen Kopie: vergleichen, Ordner öffnen/zurück mit Tastatur, Datei holen in einen Ordner mit gleichnamiger Datei.
- [ ] **Step 5:** Commit „Sicherung: Vergleichsansicht Quelle ↔ Ziel“.

### Task 12: Sprachen, Anleitung, Prüfliste, Version

**Files:**
- Modify: `lang\en.txt`, `lang\skip.txt` (über `tools\lang.ps1`), `README.md`, `CSS ArchiveManager.csproj` (`<Version>1.8.0</Version>`)
- Create: `docs/Pruefliste-Cloud-Ziele.md`

- [ ] **Step 1:** `tools\lang.ps1` ausführen; alle neuen Nummern in `lang\en.txt` übersetzen; technische Zeichenketten (rclone-Argumente, Dateinamen, Remote-Typen, URLs) nach `lang\skip.txt`; erneut `lang.ps1` → keine offenen Nummern.
- [ ] **Step 2:** README: Abschnitt „Sichern“ (Bedienung über die Oberfläche, Zielarten, Ablagearten, Hinweis „Spiegel ist keine Sicherung“, Vergleichsansicht mit „Kopie holen“, Datenordner, Kommandozeile mit Rückgabewerten 0–18). Das Beispiel `jobs.json` im neuen Format (Test `Readme_JobsJsonExample_Deserializes` bleibt grün).
- [ ] **Step 3:** `docs/Pruefliste-Cloud-Ziele.md` für den User, je Dropbox/OneDrive/Google Drive: Konto verbinden, Ziel mit Zeitreise und Spiegel einrichten, erster Lauf, Datei ändern/löschen + zweiter Lauf, Probelauf, Abgleichlauf, Abbrechen und Fortsetzen, Zugriff beim Anbieter entziehen → „Anmeldung abgelaufen“ → „Neu anmelden“ → Lauf läuft wieder; „Ziel öffnen“; „Vergleichen …“ (Unterschiede nach Änderung in der Quelle, eine Datei holen); Konto abmelden.
- [ ] **Step 4:** Version 1.8.0; `tools\test.ps1` → alle grün; `build.cmd` (aus lokaler Kopie) → exe; Titelleiste zeigt 1.8.0 (Shot `frame`); Shot-Modi `--shot … en sichern data=…` und `--shot … en vergleich data=…` (englische Oberfläche vollständig übersetzt).
- [ ] **Step 5:** Commit „Sicherung Stufe 2: Sprachen, Anleitung, Prüfliste, Version 1.8.0“.
