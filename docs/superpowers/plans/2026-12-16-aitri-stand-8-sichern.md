# ai.TRI Stand 8 – Sichern – Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Bereich „Resilienz › Daten sichern“: Job-Art „sichern“ mit Zeitreise und verschlüsselten Zielen (restic), Notfallblatt, Kennwortwechsel, Wiederherstellen, Zielvergleich mit „Kopie holen“, Sichern beim Anstecken, Ablösung des ArchiveManagers (U6). Version 0.8.0.

**Architecture:** Spiegeln und Sichern teilen eine Basis `TargetJob` (Aitri.Core) und einen Lauf `TargetJobRunner` (Aitri.Resilienz), der nach Art parametrisiert ist und je Ziel den vorhandenen Sicherungskern (`BackupRunner`, Ablagearten Spiegel / Zeitreise / neu verschlüsselt) aufruft. Die Verschlüsselung ist aus ArchiveManager v1.9.0 übernommen (restic-Kern in Aitri.Resilienz, Geheimnisse hinter `IJobSecrets`, Windows-Fassung in Aitri.Platform.Windows). Die Fenster von „Spiegeln“ werden neutral benannt und mit der Art geöffnet; Verschlüsselung, Wiederherstellen und Zielvergleich kommen als eigene Dialoge bzw. als Adapter zur vorhandenen `CompareView`.

**Tech Stack:** .NET 10, Avalonia 12.2.1, xunit.v3, Avalonia.Headless.XUnit; Werkzeuge rclone 1.76.0 (vorhanden) und neu restic 0.20.0. Keine neuen NuGet-Pakete.

**Spec:** `docs/superpowers/specs/2026-12-16-stand-8-sichern-design.md` (bindend; Nummern S1–S9, U10–U22 und Abschnitte 4.x beziehen sich darauf). Vorlage für übernommenen Code: Tag `archivemanager-v1.9.0`, nur lesen (`git show archivemanager-v1.9.0:<Pfad>`, Unterschiede `git diff 96bac97 archivemanager-v1.9.0 --stat`).

## Global Constraints

- Version `0.8.0` (einzige Quelle `<Version>` in `Directory.Build.props`), erst in Task 16.
- **Jobs immer änderbar:** jede beim Einrichten gewählte Einstellung eines Jobs und eines Ziels ist später im Job-Dialog änderbar; das Kennwort über „Kennwort ändern …“ (`PasswordChange`). Wechsel zwischen verschlüsselt und unverschlüsselt bei einem vorhandenen Ziel = neues Ziel (U12). Beim Speichern sagt der Dialog, was eine Änderung mit Vorhandenem macht (Spec 4.2, Tabelle).
- **Mac-Portierbarkeit:** Modelle, Befehle, Fenster in `Aitri.Core` bzw. `ai.TRI` gegen Schnittstellen (`IJobSecrets`, `IVolumeWatcher`, `ITargetJobHost`, `IBackupHost`, `ITargetCompareSource`); Windows-Code nur in `Aitri.Platform.Windows` und `Aitri.Resilienz`. Kein P/Invoke außerhalb dieser beiden Projekte; neues P/Invoke nur in `Aitri.Platform.Windows` (Ausnahme: `ChildJob.Tree` neben dem vorhandenen `ChildJob`).
- **Kompatibilität:** Job-Dateien aus 0.7.2 (`"art": "spiegeln"`) werden unverändert gelesen und mit denselben Feldnamen geschrieben; Befehls-Ids `mirror.open`, `mirror.new` bleiben; neue Aufzählungswerte (`TargetOutcome`, `BackupResult`, `RunReason`, `StoreMode`) nur am Ende.
- **Texte:**
  - nur über `L.T`/`L.F`, deutsch im Quelltext; danach `tools\lang.ps1`, englische Übersetzung in `src/Aitri.Core/lang/en.txt`;
  - neue Nummern liegen über der höchsten auf `main` (5013); `tools\lang.ps1 -List` meldet 0/0 fehlende;
  - Zugriffstasten je Fenster eindeutig; jedes Eingabefeld und jeder Knopf ohne sichtbaren Text hat `AutomationProperties.Name`;
  - HTML, CSS und Befehle des Notfallblatts als `@"…"` (nicht übersetzt).
- **Anti-Freeze:** kein Datei-, Netz-, rclone- oder restic-Aufruf auf dem UI-Thread; jedes Fenster sperrt während einer Aktion seine Knöpfe und bleibt bedienbar (Abbrechen).
- **Kein Herunterladen** zur Laufzeit und in Tests. restic kommt nur über `tools\get-tools.ps1` (Bauzeit). `tools\rclone.exe` und `tools\restic.exe` müssen vor jedem Testlauf im Worktree liegen; lädt `tools\test.ps1` etwas herunter, anhalten und melden.
- **Tests:**
  - nur über `tools\test.ps1 [Filter]` mit `AITRI_BUILD_DIR=%LOCALAPPDATA%\Temp\aitri-build-8`; nie vom Netzlaufwerk starten;
  - kopfloser Test für jedes neue und jedes geänderte Fenster;
  - Tests, die die Sperre je Benutzer oder statische Testhaken des Kerns berühren, gehören zur Sammlung „BackupPaths“ (nicht parallel);
  - kein Netz, keine echten Cloud-Konten, keine echten KI-Anfragen.
- **Öffentliches Repository:** keine Personennamen außer dem Urheber, wie er in `LICENSE` steht; keine Benutzer- oder Rechnernamen, keine Pfade aus einem Benutzerprofil und keine Pfade auf dem Netzlaufwerk V; neutrale Testdaten; keine echten Archivbeispiele; keine unsichtbaren Zeichen als Literal (immer `\uXXXX`).
- **git:**
  - jeder Aufruf mit `GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0=safe.directory GIT_CONFIG_VALUE_0=*`;
  - Autor und Committer `cyberknud <336146832+KBR-Wothan@users.noreply.github.com>` über `GIT_AUTHOR_*`/`GIT_COMMITTER_*`;
  - `git commit -F <Datei>`, nach einer Leerzeile letzte Zeile `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`;
  - git-Konfiguration nie ändern; kein Push; ein Commit je Task.

## Review Focus

1. **Kennwort verloren oder auf diesem Rechner nicht lesbar, Notfallblatt nie bestätigt:**
   - Erwartet: kein Lauf in das verschlüsselte Ziel aus keinem Weg (Fenster, Zeitplan, Anstecken, `--job`, `--cli`), restic wird gar nicht gestartet, klare Meldung mit Weg „Kennwort eingeben“ bzw. „Notfallblatt bestätigen“; „nicht lesbar“ (anderer Benutzer) wird nie als „fehlt“ behandelt und nie überschrieben.
   - Tests: `Secrets_OtherEntropy_Unreadable` (Task 5), `Encrypted_SheetNotConfirmed_NeverRuns_AllReasons`, `Encrypted_PasswordMissingOrUnreadable_NoRestic` (Task 7).
2. **Laufwerk angesteckt, während ein anderer Lauf die Sperre je Benutzer hält:**
   - Erwartet: der Lauf geht nicht verloren – Wiederholung alle 60 s, solange das Laufwerk da ist, nach 30 min eine Meldung; abgezogenes Laufwerk beendet still; zweimaliges Anstecken in 2 min löst einmal aus.
   - Tests: `ArrivalRetry_BusyThenFree_RunsOnce`, `ArrivalRetry_DriveGone_StopsSilently`, `ArrivalRetry_30Min_Expired`, `ArrivalRetry_Debounce_SameRootOnceIn2Min` (Task 13).
3. **Wiederherstellen in einen nicht leeren Ordner** (auch: Ordner füllt sich zwischen Prüfung und Start):
   - Erwartet: abgelehnt mit Grund, nichts überschrieben, restic nicht gestartet.
   - Tests: `Restore_NonEmptyFolder_Refused`, `Restore_FolderFilledBeforeStart_Refused` (Task 11).
4. **Job oder Ziel umbenannt, bearbeitet oder entfernt, während ein Lauf, ein Vergleich oder ein Kennwortwechsel läuft:**
   - Erwartet: der laufende Lauf arbeitet auf seinem Stand und schreibt Verlauf und Zustand unter Id bzw. Ordner des Jobs; Umbenennen eines laufenden Jobs wird abgelehnt (vorhanden); Vergleich und „Kopie holen“ lesen Job und Ziel vor jedem Schritt neu und lehnen ein entferntes Ziel ab; Kennwortwechsel während eines Laufs wird abgelehnt.
   - Tests: `Run_TargetRenamedDuringRun_HistoryById` (Task 3), `PasswordChange_WhileRunning_Refused` (Task 8), `Source_TargetRemovedMeanwhile_Refused` (Task 12).
5. **Sehr große `versionen`, Ziel voll:**
   - Erwartet: `QuotaFull` („Ziel voll“, `--cli` 17) mit Hinweis auf `versionen`; ist der Platz schon vorher zu klein, ändert der Lauf nichts; bricht er mitten im Kopieren ab, setzt der nächste Lauf fort, halbe Dateien werden entfernt.
   - Tests: `TimeTravel_DiskFull_QuotaFull_NextRunContinues`, `TimeTravel_FreeSpaceTooSmall_NothingChanged` (Task 3).

---

### Task 1: Neutrale Namen und gemeinsame Basis `TargetJob` (Umbau ohne Verhaltensänderung)

**Files:**
- Create: `src/Aitri.Core/Jobs/TargetJob.cs`
- Modify: `src/Aitri.Core/Jobs/MirrorJob.cs`, `src/Aitri.Core/Jobs/RunResult.cs` (Dokumentation), alle Verwender
- Rename (`git mv`): `src/Aitri.Resilienz/MirrorJobRunner.cs` → `TargetJobRunner.cs`; `src/ai.TRI/Distribute/` → `src/ai.TRI/TargetJobs/` mit `IMirrorHost.cs` → `ITargetJobHost.cs`, `MirrorWindow.cs` → `TargetJobWindow.cs`, `MirrorJobDialog.cs` → `TargetJobDialog.cs`, `MirrorConfirmDialog.cs` → `TargetConfirmDialog.cs`, `MirrorAccountDialog.cs` → `AccountDialog.cs`, `MirrorAccountsWindow.cs` → `AccountsWindow.cs`; `src/ai.TRI/UiHost.Mirror.cs` → `UiHost.TargetJobs.cs`; `tests/Aitri.Resilienz.Tests/MirrorJobRunnerTests.cs` → `TargetJobRunnerTests.cs`
- Test: `tests/Aitri.Core.Tests/MirrorJobTests.cs`

**Interfaces:**
- Produces (Aitri.Core):
  ```csharp
  public sealed class JobSource { public string Path = ""; public string Name = ""; }
  public enum JobTargetKind { Local, Network, Dropbox, OneDrive, GoogleDrive }
  public sealed class JobTarget { Id, Name, Kind, Path, Remote, Confirmed; [JsonIgnore] bool IsCloud }   // Felder wie MirrorTarget
  public abstract class TargetJob : JobDefinition {
      public List<JobSource> Sources; public List<JobTarget> Targets; public List<string> Excludes;
      public bool ExcludeJunk = true, Hash = true, DownloadOnline;
      public virtual string? Problem(); public static string DisplayName(JobTarget t); public static string DisplayName(string name, string path);
      public virtual string Fingerprint(JobTarget t);          // MirrorJob: unverändert (Art|Konto|Ort + Quellen)
      public virtual bool NeedsConfirmation(JobTarget t);      // TargetJob/MirrorJob: true
      public bool IsConfirmed(JobTarget t);                     // !NeedsConfirmation(t) || Confirmed == Fingerprint(t)
      public IReadOnlyList<JobTarget> Unconfirmed(); public bool Confirm(string targetId, string fingerprint);
      public TargetJob CloneJob();                              // tiefe Kopie über die Job-Datei-Form
  }
  public sealed class MirrorJob : TargetJob { public MirrorJob Clone(); }
  ```
- Produces (Umbenennungen, Signaturen sonst gleich, `MirrorJob` → `TargetJob` wo der Typ nur durchgereicht wird): `TargetJobRunner` (vorerst ein Konstruktor `(JobStore, Func<DateTime>?)`, `Kind = "spiegeln"`), `ITargetJobHost`, `TargetJobWindow`, `TargetJobDialog`, `TargetConfirmDialog`, `AccountDialog`, `AccountsWindow`, `TargetPreview`, `TargetRunState`, `CloudAccount`, `IAccountLogin`, `AccountLoginPhase`. `UiHost.OpenMirrorAsync` bleibt.

- [ ] **Step 1: Failing test** `MirrorJob_File072_ReadsAndWritesSameFields`: eine Job-Datei im Format von 0.7.2 als Literal (`"art": "spiegeln"`, zwei Quellen, ein lokales und ein Cloud-Ziel mit `Confirmed`, Ausschlüsse, Zeitplan) → `JobStore.Get` liefert `MirrorJob` mit allen Werten; erneut gespeichert enthält die Datei dieselbe Menge an Eigenschaftsnamen auf jeder Ebene und dieselben Werte; `IsConfirmed` des bestätigten Ziels bleibt `true`. Der Test greift auf `JobSource`/`JobTarget` zu (kompiliert noch nicht).
- [ ] **Step 2:** `tools\test.ps1 Core` → Build-Fehler wegen fehlender Typen.
- [ ] **Step 3:** Basis herauslösen, umbenennen (`git mv`, dann Typnamen), alle Verwender und Tests anpassen. Keine Logik ändern; Texte unverändert. `tools\lang.ps1` (Nummern dürfen sich nicht ändern).
- [ ] **Step 4:** `tools\test.ps1` (alle Projekte) grün, insbesondere `MirrorUiTests`, `TargetJobRunnerTests`, `CommandLineCliTests`, `JobChannelTests`.
- [ ] **Step 5:** Commit „Spiegeln: neutrale Namen und gemeinsame Basis TargetJob“.

### Task 2: Job-Art „sichern“ im Modell

**Files:**
- Create: `src/Aitri.Core/Jobs/BackupJobDefinition.cs`, `tests/Aitri.Core.Tests/BackupJobDefinitionTests.cs`
- Modify: `src/Aitri.Core/Jobs/TargetJob.cs` (`Store`), `src/Aitri.Core/Jobs/JobDefinition.cs` (`[JsonDerivedType(typeof(BackupJobDefinition), @"sichern")]`), `src/Aitri.Core/Jobs/MirrorJob.cs` (`Problem`), `src/Aitri.Core/Jobs/IJobRunner.cs` (`RunReason.DriveArrived`), `src/Aitri.Core/Jobs/AutostartPolicy.cs`

**Interfaces:**
- Produces:
  ```csharp
  public enum TargetStore { TimeTravel, Encrypted }
  // in JobTarget:
  [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public TargetStore Store;
  public sealed class BackupJobDefinition : TargetJob {
      public const string Art = @"sichern";
      public bool RunOnDriveArrival;
      public string SecretStamp = "";
      [JsonIgnore] public bool HasEncrypted { get; }
      public static string NewSecretStamp();            // 16 Hex-Zeichen klein, RandomNumberGenerator
      public new BackupJobDefinition Clone();
      // overrides: Needs, SwitchUnattendedOff, Problem, NeedsConfirmation (nur Encrypted), Fingerprint (Spec 4.2)
  }
  public enum RunReason { Manual, Schedule, AppStart, Logon, CommandLine, DriveArrived }   // Text: „beim Anstecken“
  ```
- Festlegung Fingerabdruck verschlüsselt: erste 16 Hex-Zeichen (klein) von SHA-256 über UTF-8 von `Encrypted|<Kind>|<Konto nur bei Cloud>|<Ort>|<SecretStamp>`, Ort wie in `MirrorJob.Fingerprint` vereinheitlicht.

- [ ] **Step 1: Failing tests:**
  - `Backup_TimeTravelTarget_AlwaysConfirmed`: neues Zeitreise-Ziel, `Confirmed` leer → `IsConfirmed == true`, `Unconfirmed()` leer.
  - `Backup_Encrypted_Fingerprint`: unabhängig von Quellen und Job-Name; ändert sich mit `SecretStamp`, Ort, Konto (Cloud); ein bestätigtes Ziel ist nach `SecretStamp = NewSecretStamp()` unbestätigt.
  - `Backup_RoundTrip_ArtSichern`: gespeichert mit `"art": "sichern"`, `RunOnDriveArrival`, `SecretStamp`; ein Zeitreise-Ziel ohne Eigenschaft `Store`, ein verschlüsseltes mit `"Store": "Encrypted"`; Spiegel-Jobs schreiben nie `Store`.
  - `Mirror_EncryptedTarget_Problem` → „Spiegel-Ziele lassen sich nicht verschlüsseln.“
  - `Backup_DriveArrivalWithoutLocalTarget_Problem`, `Backup_EncryptedWithoutStamp_Problem` (Texte aus Spec 4.2).
  - `Backup_SwitchUnattendedOff_ClearsDriveArrival` (Rückgabe `true`), `Backup_Needs_ScheduledWhenDriveArrival`.
  - `Autostart_DriveArrivalJob_CountsAsScheduled`.
  - `RunReason_DriveArrived_Text` == „beim Anstecken“; `JobChannel` liest und schreibt `DriveArrived`.
- [ ] **Step 2:** `tools\test.ps1 Core` → Tests scheitern.
- [ ] **Step 3:** Umsetzen in den genannten Dateien; `Normalize` setzt `SecretStamp ??= ""`.
- [ ] **Step 4:** `tools\test.ps1 Core` grün.
- [ ] **Step 5:** Commit „Sichern: Job-Art sichern im Modell“.

### Task 3: Lauf „sichern“ mit Zeitreise, Ziel voll

**Files:**
- Modify: `src/Aitri.Resilienz/TargetJobRunner.cs`, `src/Aitri.Resilienz/BackupRun.cs`, `src/Aitri.Resilienz/BackupLog.cs` (Text für `QuotaFull` am lokalen Ziel), `src/ai.TRI/Headless.cs`
- Test: `tests/Aitri.Resilienz.Tests/TargetJobRunnerTests.cs`, `tests/Aitri.Resilienz.Tests/RunTests.cs`, `tests/ai.TRI.Tests/CommandLineJobTests.cs`

**Interfaces:**
- Consumes: `TargetJob`, `BackupJobDefinition`, `TargetStore` (Task 1–2).
- Produces:
  ```csharp
  public const string TargetJobRunner.MirrorKind = @"spiegeln", BackupKind = @"sichern";
  public TargetJobRunner(JobStore store, string kind, Func<DateTime>? utcNow = null);   // Task 5 ergänzt IJobSecrets? secrets als dritten Parameter
  public static BackupJob ToBackupJob(TargetJob j);          // Spiegel → StoreMode.Mirror, Zeitreise → StoreMode.TimeTravel
  public static string NotConfirmedText(TargetJob job, JobTarget t);
  public static void Register(JobStore store);               // Ziele aller TargetJobs
  internal static Func<string, long?> BackupRunner.FreeBytes;   // freier Platz eines lokalen/UNC-Pfads, null = unbekannt (Tests ersetzbar)
  ```
- Festlegungen: `RunOptions.FailAfter = "diskfull"` (nur Tests) wirft beim Kopieren `IOException` mit HResult `0x80070070`. Fehlerabbildung: HResult `0x80070070` oder `0x80070027` → `BackupResult.QuotaFull` mit dem Text aus Spec 4.3. Vorabprüfung vor dem ersten Verschieben/Kopieren bei lokalen und Netzzielen: `FreeBytes(Zielwurzel) < zu kopierende Bytes + 64 MB` → `QuotaFull`, nichts am Ziel geändert. Zeitreise-Ziele schreiben nach dem Lauf `BackupLog.WriteTarget`.

- [ ] **Step 1: Failing tests:**
  - `Backup_TimeTravel_NewTarget_RunsUnattended`: Job „sichern“, Ziel nie bestätigt, `RunReason.Schedule` → `Ok`; `aktuell\<Quelle>` vorhanden; nach Ändern und Löschen einer Quelldatei liegt die alte Fassung unter `versionen`.
  - `Backup_TimeTravel_WritesTargetLog` (Protokoll unter `_archivemanager\protokolle`); `Mirror_WritesNoTargetLog`.
  - `Runner_WrongKind_InvalidJob`: Runner `sichern` mit `MirrorJob` → `InvalidJob`, umgekehrt ebenso.
  - `Register_SeesTargetsOfBothKinds`: Sicherungsziel im Ordner eines Spiegelziels → `Failed` mit Konfliktgrund.
  - `TimeTravel_DiskFull_QuotaFull_NextRunContinues` (Review 5): `FailAfter = "diskfull"` → Ergebnis `QuotaFull`, Text nennt `versionen`; nächster Lauf ohne Haken → `Ok`, keine Datei mit `.csam-partial` am Ziel, Inhalt von `aktuell` gleich der Quelle.
  - `TimeTravel_FreeSpaceTooSmall_NothingChanged` (Review 5): `FreeBytes` liefert 1 → `QuotaFull`, Zielordner danach byte-gleich wie vorher (rekursive Liste mit Größen).
  - `Run_TargetRenamedDuringRun_HistoryById` (Review 4): während der Runner wartet (Testhaken vor dem ersten Ziel), wird das Ziel im `JobStore` umbenannt; der Lauf endet `Ok`, der Verlauf steht unter der Ziel-Id, die Job-Datei hat danach den neuen Namen.
  - `Headless_RegistersBothKinds` (`CommandLineJobTests`): `--job` startet einen Sicherungs-Job.
- [ ] **Step 2:** `tools\test.ps1 Resilienz` und `tools\test.ps1 ai.TRI` → Tests scheitern.
- [ ] **Step 3:** Umsetzen; `Headless` registriert `new TargetJobRunner(jobs, MirrorKind)` und `new TargetJobRunner(jobs, BackupKind, …)`.
- [ ] **Step 4:** beide Filter grün.
- [ ] **Step 5:** Commit „Sichern: Lauf mit Zeitreise, Ziel voll“.

### Task 4: restic als mitgeliefertes Werkzeug

**Files:**
- Create: `tools/get-restic.ps1`, `licenses/restic-LICENSE.txt` (aus dem geprüften Zip, einmalig von `get-restic.ps1` abgelegt und eingecheckt)
- Modify: `tools/get-tools.ps1` (nach rclone `get-restic.ps1`), `build.cmd`, `tools/release.ps1`, `THIRD-PARTY-NOTICES.md`, `src/Aitri.Resilienz/BackupJob.cs` (`BackupPaths.Restic`, `ResticOverride`)
- Test: `tests/Aitri.Resilienz.Tests/ToolsTests.cs`

**Interfaces:**
- Produces: `public static string BackupPaths.Restic` (`<AppContext.BaseDirectory>\tools\restic.exe`, sonst `ResticOverride`), `public static string BackupPaths.ResticOverride`.
- Festlegungen (Spec 4.4): Version `0.20.0`, Zip `restic_0.20.0_windows_amd64.zip` von `https://github.com/restic/restic/releases/download/v0.20.0/`, Zip-SHA-256 `bba9061c3dce081701ab353ec8cb73a78be73b71a538aad560f2d1067602b7fe`, Lizenz-SHA-256 `6f08a01a9fab5b24e139a09f15cc24a73087c7bc09e3bacf099fdf2d767bf897`. Vorhanden mit „restic 0.20.0 …“ → nichts laden. Abweichende Prüfsumme → Abbruch, nichts ersetzt. Aufbau wie `get-rclone.ps1` (Temp-Ordner, Entpacken mit .NET).

- [ ] **Step 1: Failing tests:**
  - `Restic_Present_Version0200`: `tools\restic.exe version` beginnt mit `restic 0.20.0`.
  - `GetRestic_PinsVersionAndSha`: Skripttext enthält `0.20.0` und beide SHA-256-Werte.
  - `Notices_ListRestic`: `THIRD-PARTY-NOTICES.md` enthält `| restic (0.20.0) | tools/restic.exe |` und `licenses/restic-LICENSE.txt` existiert mit der Lizenz-SHA-256.
  - `BackupPaths_Restic_ProgramFolder`.
- [ ] **Step 2:** `tools\test.ps1 Resilienz` → scheitern.
- [ ] **Step 3:** Skripte und Dateien anlegen; **einmal** `powershell -NoProfile -ExecutionPolicy Bypass -File tools\get-tools.ps1` ausführen (Bauzeit) → Ausgabe nennt restic 0.20.0. `release.ps1`: restic in den Paketordner, Prüfung „alle Dateien in THIRD-PARTY-NOTICES“ und Suche nach persönlichen Angaben müssen mit `restic.exe` bestehen (Ausnahmen nur für nachweislich eingebaute Beispieltexte, wie bei rclone).
- [ ] **Step 4:** `tools\test.ps1 Resilienz` grün; ein zweiter Aufruf von `get-tools.ps1` meldet „bereits vorhanden“.
- [ ] **Step 5:** Commit „Sichern: restic 0.20.0 als Werkzeug (get-restic, Paket, Lizenz)“.

### Task 5: Kennwort je Job (`IJobSecrets`, `WinJobSecrets`, `JobPasswords`)

**Files:**
- Create: `src/Aitri.Core/Jobs/IJobSecrets.cs`, `src/Aitri.Core/Jobs/JobPasswords.cs`, `src/Aitri.Platform.Windows/WinJobSecrets.cs`, `tests/Aitri.Core.Tests/JobPasswordsTests.cs`, `tests/Aitri.Platform.Windows.Tests/JobSecretsTests.cs`
- Modify: `src/Aitri.Core/Commands/AppServices.cs` (`IJobSecrets? JobSecrets`), Aufbau in `src/ai.TRI/Startup.cs` und `src/ai.TRI/Headless.cs` (Ordner `ResilienzPaths.Backup\kennwort`; nur Windows), `src/Aitri.Resilienz/TargetJobRunner.cs` (Konstruktor `TargetJobRunner(JobStore store, string kind, IJobSecrets? secrets, Func<DateTime>? utcNow = null)`; die Fassung „sichern“ bekommt die Instanz, „spiegeln“ null)

**Interfaces:**
- Produces:
  ```csharp
  public enum SecretState { Ok, Missing, Unreadable }
  public sealed record JobSecret(SecretState State, string? Value);
  public interface IJobSecrets {
      JobSecret Read(Guid jobId);              // IOException bei Lesefehler (gesperrt, Zugriff)
      void Write(Guid jobId, string password); // atomar; IOException
      void Delete(Guid jobId);                 // fehlt: nichts
  }
  public static class JobPasswords {
      public const string Alphabet = @"ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
      public static string Generate();          // 6 Gruppen à 5, mit '-' verbunden
      public static string? EntryError(string password);
  }
  public sealed class WinJobSecrets(string dir) : IJobSecrets   // <dir>\<JobId:N>.pass, DPAPI CurrentUser, Entropie UTF-8 "ai.TRI job password:" + JobId:N
  ```

- [ ] **Step 1: Failing tests:**
  - `Generate_SixGroupsOfFive_AlphabetOnly`: Muster `^[A-Z2-9]{5}(-[A-Z2-9]{5}){5}$`, nur Zeichen aus `Alphabet`; 1.000 Aufrufe ohne Doppelte.
  - `EntryError_Rules`: 11 Zeichen → Fehler; Leerzeichen am Rand → Fehler; Umlaut oder `\u0007` → Fehler; `abcdefghijk1` → null.
  - `Secrets_WriteRead_Ok`, `Secrets_NoFile_Missing`, `Secrets_GarbageFile_Unreadable`.
  - `Secrets_OtherEntropy_Unreadable` (Review 1): Datei mit DPAPI und der Entropie des ArchiveManagers geschrieben → `Unreadable`, nicht `Missing`; Datei unverändert.
  - `Secrets_LockedFile_IOException` (Datei exklusiv geöffnet).
  - `Secrets_Write_AtomicNoTemp_NoPlaintext`: nach `Write` nur die `.pass`-Datei im Ordner; ihr Inhalt enthält das Kennwort weder als UTF-8 noch als UTF-16.
- [ ] **Step 2:** `tools\test.ps1 Core` und `tools\test.ps1 Platform` → scheitern.
- [ ] **Step 3:** Umsetzen.
- [ ] **Step 4:** beide grün.
- [ ] **Step 5:** Commit „Sichern: Kennwort je Job über IJobSecrets (DPAPI)“.

### Task 6: restic-Kern (`Restic`, `ResticErrors`, `ResticRepo`, `ChildJob.Tree`)

**Files:**
- Create: `src/Aitri.Resilienz/Restic.cs`, `src/Aitri.Resilienz/ResticErrors.cs`, `src/Aitri.Resilienz/ResticRepo.cs`, `tests/Aitri.Resilienz.Tests/ResticTests.cs`, `tests/Aitri.Resilienz.Tests/ResticRepoTests.cs`
- Modify: `src/Aitri.Resilienz/ChildJob.cs` (Konstruktor `includeChildren`, `ChildJob.Tree`)
- Vorlage: `archivemanager-v1.9.0:src/{Restic,ResticErrors,ResticRepo,ChildJob}.cs` und `tests/ArchiveManager.Tests/{ResticTests,ResticRepoTests,ResticProbeTests}.cs`

**Interfaces:**
- Produces (wie v1.9.0, Namensraum `Aitri.Resilienz`):
  ```csharp
  public sealed class ResticResult { int ExitCode; string StdOut; List<string> Errors; List<string> FailedPaths; long DataAdded; string SnapshotId; List<string> Args; }
  public sealed class Restic { static Restic For(BackupTarget t, string password); static string RepoAddress(BackupTarget t);
      ResticResult Run(IList<string> args, Progress p, string? stdin = null); Dictionary<string,string> ExtraEnv; List<string> CallLog; }
  public enum ResticProblem { None, WrongPassword, NoRepository, Locked, Incomplete, Cancelled, NotStarted }
  public static class ResticErrors { Classify, Transport, Text, Detail }
  public enum RepoPlace { Empty, Repository, Foreign, Unreachable }
  public sealed class RepoBinding { string RepoId; string Tag; }   public sealed class RepoInfo { int Snapshots; DateTime? Last; }
  public static class ResticRepo { DefaultTag(BackupJob job); Probe(...); Init(...); ReadBinding(jobId, targetId); WriteBinding(...);
      Tags(...); AddKey(...); RemoveKey(...); Keys(...); OpenCheck(BackupTarget t, string password, Progress p) }
  public static readonly ChildJob ChildJob.Tree;
  ```
- Abweichungen von v1.9.0: `DefaultTag` = `aitri-` + erste 16 Hex-Zeichen von `job.Id`; Zwischenspeicher `--cache-dir %LOCALAPPDATA%\ai.TRI\restic-cache`; Bindung in `BackupPaths.TargetState(jobId, targetId)\repo.txt`; Umgebung nach Spec 4.4.

- [ ] **Step 1: Failing tests:** die drei Testklassen aus v1.9.0 übernehmen (Namensraum, Pfade über `TestDir`, `BackupPaths.ResticOverride` auf `TestEnv.RepoRoot\tools\restic.exe`), dazu:
  - `Env_StripsInherited_PasswordOnlyInEnv`: im Elternprozess gesetzte `RESTIC_REPOSITORY`, `RESTIC_PASSWORD_FILE`, `RCLONE_CONFIG_PASS` fehlen in der Umgebung des Kindes (Testhaken auf die Startinfo); `CallLog`, `Args`, `Errors`, `StdOut` enthalten das Kennwort nie.
  - `DefaultTag_AitriPrefix` (`aitri-` + 16 Hex).
  - `Cancel_KillsResticAndItsRclone`: Cloud-Ziel über ein rclone-Konto vom lokalen Typ, Abbruch während `backup` → nach höchstens 5 s kein Prozess von restic oder rclone aus diesem Aufruf mehr.
  - `CacheDir_UnderLocalAppData`.
- [ ] **Step 2:** `tools\test.ps1 Resilienz` → scheitern.
- [ ] **Step 3:** Übernehmen und anpassen.
- [ ] **Step 4:** `tools\test.ps1 Resilienz` grün.
- [ ] **Step 5:** Commit „Sichern: restic-Kern aus ArchiveManager v1.9.0“.

### Task 7: Lauf in ein verschlüsseltes Ziel

**Files:**
- Create: `src/Aitri.Resilienz/ResticRun.cs` (`ResticRunner`), `tests/Aitri.Resilienz.Tests/EncryptedRunTests.cs`
- Modify: `src/Aitri.Resilienz/BackupJob.cs` (`StoreMode.Encrypted`), `src/Aitri.Resilienz/BackupRun.cs` (`RunOptions.Password`, Verzweigung, `BackupResult.PasswordMissing`, `RepoMismatch`), `src/Aitri.Resilienz/TargetJobRunner.cs`, `src/Aitri.Core/Jobs/RunResult.cs`, `src/Aitri.Core/Jobs/JobChannel.cs`, `src/Aitri.Resilienz/BackupLog.cs`/`BackupStatus.cs` (Texte, `ModeText` behandelt `Encrypted` ausdrücklich), `tests/Aitri.Core.Tests/JobChannelTests.cs`
- Vorlage: `archivemanager-v1.9.0:src/ResticRun.cs`, `tests/ArchiveManager.Tests/EncryptedRunTests.cs`

**Interfaces:**
- Consumes: `IJobSecrets` (Task 5), restic-Kern (Task 6), `BackupJobDefinition.NeedsConfirmation` (Task 2).
- Produces:
  ```csharp
  public enum StoreMode { TimeTravel, Mirror, Encrypted }
  public enum BackupResult { Ok, Warnings, Failed, TargetUnreachable, AuthExpired, AuthMissing, QuotaFull, Blocked, AlreadyRunning, PasswordMissing, RepoMismatch }
  public enum TargetOutcome { Ok, Warnings, Failed, Unreachable, AuthExpired, AuthMissing, QuotaFull, Blocked, AlreadyRunning, NotConfirmed, Cancelled, PasswordMissing, RepoMismatch }
  public string? RunOptions.Password;                    // nie protokolliert
  public static RepoInfo? ResticRunner.LastInfo(string jobId, string targetId);   // aus staende.txt, ohne restic (öffentlich für das Fenster, Task 9)
  ```
- Festlegungen: Der Runner prüft je verschlüsseltem Ziel in dieser Reihenfolge: bestätigt (sonst `NotConfirmed`, Text Spec 4.3) → restic vorhanden (sonst `Failed` „restic fehlt: {0}“) → Kennwort `Ok` (sonst `PasswordMissing`, Text „Das Kennwort des Jobs fehlt auf diesem Rechner …“ bzw. „… ist auf diesem Rechner nicht lesbar …“, beide mit „Kennwort eingeben“). Erst dann `BackupRunner.Run` mit `RunOptions.Password`. Ein im lokalen Stand vermerkter alter Schlüssel (`alter-schluessel.txt`, Task 8) wird nach einem erfolgreichen Lauf entfernt.

- [ ] **Step 1: Failing tests:** v1.9.0 `EncryptedRunTests` übernehmen und auf `TargetJobRunner` mit `BackupJobDefinition` und einem `IJobSecrets` im Speicher umstellen; dazu:
  - `Encrypted_SheetNotConfirmed_NeverRuns_AllReasons` (Review 1): für `Manual`, `Schedule`, `AppStart`, `DriveArrived`, `CommandLine` → `NotConfirmed`, `CallLog` leer, Zielordner leer.
  - `Encrypted_PasswordMissingOrUnreadable_NoRestic` (Review 1): `Missing` und `Unreadable` → `PasswordMissing` mit unterschiedlichem Text, kein restic-Aufruf; Lesefehler (`IOException`) → `Failed`.
  - `Encrypted_WrongPassword_PasswordMissing`, `Encrypted_RepoSwapped_RepoMismatch_NoInit`, `Encrypted_DryRun_CreatesNothing`, `Encrypted_SourceUnreachable_NoSnapshot`, `Encrypted_ExcludesSameAsTimeTravel`, `Encrypted_CancelThenResume`, `Encrypted_ResticMissing_Failed`.
  - `Encrypted_NoPlaintextAtTarget_NoPasswordInFiles`: nach zwei Läufen enthält keine Datei unter dem Ziel Job-Name, Quellpfad oder einen Quelldateinamen (UTF-8 und UTF-16); Job-Datei, Job-Protokoll, ausführliches Protokoll, Verlauf und `CallLog` enthalten das Kennwort nicht.
  - `Channel_NewOutcomes_RoundTrip` (`JobChannelTests`): `PasswordMissing` und `RepoMismatch` über den Kanal und zurück.
- [ ] **Step 2:** `tools\test.ps1 Resilienz`, `tools\test.ps1 Core` → scheitern.
- [ ] **Step 3:** Umsetzen.
- [ ] **Step 4:** beide grün.
- [ ] **Step 5:** Commit „Sichern: Lauf in verschlüsselte Ziele“.

### Task 8: Notfallblatt und Kennwortwechsel (Kern)

**Files:**
- Create: `src/Aitri.Resilienz/EmergencySheet.cs`, `src/Aitri.Resilienz/PasswordChange.cs`, `tests/Aitri.Resilienz.Tests/EmergencySheetTests.cs`, `tests/Aitri.Resilienz.Tests/PasswordChangeTests.cs`
- Vorlage: v1.9.0 gleichnamige Dateien und Tests.

**Interfaces:**
- Produces:
  ```csharp
  public static class EmergencySheet {
      public static string Html(BackupJobDefinition job, string password, IEnumerable<Account> accounts, DateTime now);
      public static IReadOnlyList<string> RestoreCommands(JobTarget t, string tag, string restoreDir);
      public static void Save(string path, string html);     // UTF-8 mit BOM, atomar
      public static string ResticVersion();
  }
  public static class PasswordChange {
      public static string? Blocker(bool jobBusy, Func<IDisposable?> userLock);   // Text oder null
      public static void Run(JobStore store, IJobSecrets secrets, Guid jobId, string newPassword, Progress p);
      public static IReadOnlyList<string> PendingTargets(Guid jobId, BackupJobDefinition job);   // Ziele mit alter-schluessel.txt
      public static string DoneText(IReadOnlyList<string>? pending, Exception? error);
  }
  ```
- Festlegungen: Schritt 2 speichert Kennwort (`IJobSecrets.Write`) und neuen `SecretStamp` (`JobStore.Update`); Ziele ohne Bindung werden übersprungen (sie nehmen beim ersten Lauf das neue Kennwort); nicht entfernter alter Schlüssel → `alter-schluessel.txt` im lokalen Stand des Ziels.

- [ ] **Step 1: Failing tests:** v1.9.0 `EmergencySheetTests`, `PasswordChangeTests` übernehmen; dazu:
  - `Sheet_NoPasswordInCommands_PlaceholderName_HtmlEncoded`: Kennwort steht genau einmal (im Kennwortblock); kein Befehl enthält es; Cloud-Ziel zeigt `rclone:NAME:` statt des Kontonamens; `<` im Job-Namen ist kodiert.
  - `Sheet_CommandsLiterally_RestoreEqualsSource`: Befehle aus `RestoreCommands` wörtlich ausführen (Kennwort nur über die Umgebung des Testprozesses), Ergebnis gleich der Quelle.
  - `PasswordChange_Success_NewStampAllUnconfirmed_OldKeyRemoved`.
  - `PasswordChange_Step1FailsOnSecondTarget_RollbackNothingChanged` (Kennwortdatei, `SecretStamp`, Schlüssel beider Ziele wie vorher).
  - `PasswordChange_Step3Fails_NewValid_OldKeyPending_NextRunRemoves`.
  - `PasswordChange_TargetUnreachable_Refused_NamesTarget`.
  - `PasswordChange_WhileRunning_Refused` (Review 4): `Blocker(jobBusy: true, …)` und belegte Sperre je Benutzer liefern je einen Text; `Run` hält während der Arbeit die Sperre je Benutzer.
- [ ] **Step 2:** `tools\test.ps1 Resilienz` → scheitern.
- [ ] **Step 3:** Übernehmen und anpassen.
- [ ] **Step 4:** grün.
- [ ] **Step 5:** Commit „Sichern: Notfallblatt und Kennwortwechsel“.

### Task 9: Fenster „Daten sichern“, Job-Dialog nach Art, Befehle und Menü

**Files:**
- Create: `src/Aitri.Core/Commands/BackupCommands.cs`, `tests/ai.TRI.Tests/BackupUiTests.cs`
- Modify: `src/ai.TRI/TargetJobs/ITargetJobHost.cs`, `TargetJobWindow.cs`, `TargetJobDialog.cs`, `src/ai.TRI/UiHost.TargetJobs.cs`, `src/Aitri.Core/Commands/IUiHost.cs`, Registrierung der Befehle, `src/ai.TRI/MainWindow.MenuBar.cs`, `tests/ai.TRI.Tests/CommandMenuTests.cs`, Testdoppel von `IUiHost`

**Interfaces:**
- Consumes: `BackupJobDefinition` (Task 2), `TargetJobRunner.NotConfirmedText` (Task 3), `ResticRunner.LastInfo` (Task 7).
- Produces:
  ```csharp
  // ITargetJobHost
  string Kind { get; }                                // "spiegeln" | "sichern"
  TargetJob NewJob();                                  // MirrorJob bzw. BackupJobDefinition
  // Methoden mit MirrorJob-Parametern nehmen TargetJob
  // TargetRunState um string? Stands ergänzt ("12 Stände, letzter 2026-12-16 10:00", nur verschlüsselt)
  // UiHost
  public Task OpenTargetJobsAsync(string kind, bool newJob = false);   // ein Fenster je Art; OpenMirrorAsync leitet weiter
  // IUiHost
  Task OpenBackupAsync(bool newJob = false);
  // BackupCommands.Register: backup.open „Daten sichern …“, backup.new „Daten sichern: neuer Job …“, Kategorie „Resilienz“
  ```
- Festlegungen: Fenstertitel „Daten sichern (Resilienz)“; Zielzeile zeigt Ablageart („mit Zeitreise“/„verschlüsselt“). Zeitreise-Ziele starten „Jetzt ausführen“ ohne Probelauf und ohne Bestätigungsdialog. Job-Dialog „sichern“: beim Hinzufügen eines Ziels Ablageart (Vorgabe „mit Zeitreise“); bei vorhandenem Ziel ist die Ablageart nur angezeigt, mit Knopf „Neues Ziel mit anderer Ablage_art …“; Schalter „Beim Anstecken des Laufwerks _sichern“ mit Hinweis „Dafür muss ai.TRI im Infobereich laufen.“; bei verschlüsselten Zielen der Hinweis zur Prüfsumme aus Spec 4.12; Speichern nennt die Wirkung nach Spec 4.2. Bis Task 10 ist „verschlüsselt“ im Dialog vorhanden, aber gesperrt mit Grund „kommt mit dem nächsten Schritt“ (im selben Release entfernt). Menü „Resilienz“ nach Spec 4.12.

- [ ] **Step 1: Failing tests:**
  - `BackupWindow_OpensOnce_TitleAndButtons`: zweimal `backup.open` → ein Fenster, Titel wie festgelegt; Spiegel-Fenster ist ein anderes Fenster.
  - `BackupDialog_AddTarget_StoreDefaultTimeTravel`, `BackupDialog_ExistingTarget_StoreNotSwitchable_OffersNewTarget`.
  - `BackupDialog_DriveArrival_HintAboutTray`, `BackupDialog_SaveSaysWhatChanges` (Ort eines Zeitreise-Ziels geändert → Text enthält „bleibt am alten Ort“).
  - `BackupWindow_RunTimeTravel_NoConfirmDialog`: fake Host zählt `DryRunAsync` = 0, `StartRunAsync` = 1.
  - `BackupWindow_EditJobRoundTrip_AllSettingsChangeable`: jede Einstellung (Name, Quellen, Ziele, Ausschlüsse, Ballast, Prüfsumme, Online-Dateien, Zeitplan, Beim Öffnen, Anstecken) ändern, speichern, wieder öffnen → geänderte Werte.
  - `Menu_Resilienz_HasBackupCommands_NoPlaceholder`.
  - `BackupCommands_NotAvailableWithoutJobs_Reason`.
  - `BackupWindowAndDialog_AccessKeysUnique_AutomationNames`.
- [ ] **Step 2:** `tools\test.ps1 ai.TRI` → scheitern.
- [ ] **Step 3:** Umsetzen; Texte nach Art an einer Stelle (`TargetJobTexts.For(kind)`), keine kopierten Fenster.
- [ ] **Step 4:** `tools\test.ps1 ai.TRI` grün (auch `MirrorUiTests`).
- [ ] **Step 5:** Commit „Sichern: Fenster Daten sichern, Job-Dialog nach Art, Menü Resilienz“.

### Task 10: Oberfläche der Verschlüsselung

**Files:**
- Create: `src/ai.TRI/Backup/IBackupHost.cs`, `src/ai.TRI/Backup/EncryptedTargetDialog.cs`, `src/ai.TRI/Backup/EmergencySheetDialog.cs`, `src/ai.TRI/Backup/PasswordChangeDialog.cs`, `src/ai.TRI/Backup/PasswordEntryDialog.cs`, `src/ai.TRI/UiHost.Backup.cs`, `tests/ai.TRI.Tests/BackupEncryptionUiTests.cs`
- Modify: `TargetJobDialog.cs`, `TargetJobWindow.cs` (Knöpfe „_Notfallblatt …“, „Kennwort _eingeben …“, Zeilen „Notfallblatt fehlt“/„Kennwort fehlt“)

**Interfaces:**
- Consumes: Task 5–8.
- Produces:
  ```csharp
  public enum TargetFolderState { Empty, Repository, Foreign, Unreachable }
  public sealed record RepoProbe(TargetFolderState State, string Message, IReadOnlyList<string> Tags);
  public interface IBackupHost {
      Task<RepoProbe> ProbeAsync(JobTarget t, CancellationToken ct);
      Task<string?> CheckPasswordAsync(BackupJobDefinition job, JobTarget t, string password, CancellationToken ct);   // null = öffnet
      string SheetHtml(BackupJobDefinition job, string password);
      Task SaveSheetAsync(string path, string html);
      Task<JobSecret> ReadSecretAsync(Guid jobId);
      Task WriteSecretAsync(Guid jobId, string password);
      Task<string?> PasswordChangeBlockerAsync(BackupJobDefinition job);
      Task<string> ChangePasswordAsync(Guid jobId, string newPassword, IProgress<string> progress, CancellationToken ct);   // Text aus DoneText
      Task<string?> PickSavePathAsync(Window owner, string suggestedName);
      Task DeleteSecretAsync(Guid jobId);
      Task<string?> SameRepositoryAsync(BackupJobDefinition job, JobTarget before, JobTarget after, CancellationToken ct);   // null = am neuen Ort liegt dieselbe Sicherung
  }
  ```
- Festlegungen (Spec 4.5–4.8): Kennwort im Dialog nur im Speicher bis „Speichern“ des Jobs, danach `WriteSecretAsync`, dann Notfallblatt-Dialog. Kennwortfelder werden nach Gebrauch geleert. Bestätigung: `TargetJob.Confirm` + `JobStore.Update`. Kennwortwechsel nur ohne ungespeicherte Änderungen und ohne Blocker. Löschen eines Jobs mit Kennwort fragt mit dem Satz aus Spec 4.5 und ruft danach `DeleteSecretAsync`. Ort oder Konto eines verschlüsselten Ziels: Speichern erst, wenn `SameRepositoryAsync` null liefert; danach ist das Ziel unbestätigt (Fingerabdruck).

- [ ] **Step 1: Failing tests** (fake `IBackupHost`):
  - `NewEncryptedTarget_GeneratesPassword_NothingStoredOnCancel`: Dialog abgebrochen → `WriteSecretAsync` nie aufgerufen, Job-Datei unverändert.
  - `NewEncryptedTarget_ForeignFolder_Refused` (Text „Bitte einen neuen, leeren Ordner wählen.“).
  - `ConnectExisting_PasswordNotOpening_Refused`, `ConnectExisting_JobHasOtherPassword_Refused`, `ConnectExisting_MultipleTags_UserChooses`.
  - `Sheet_ConfirmCheckbox_ConfirmsTargetViaUpdate`, `Sheet_Regenerate_KeepsConfirmation`.
  - `PasswordChange_UnsavedChanges_Disabled`, `PasswordChange_Blocker_DisabledWithReason`, `PasswordChange_Done_TargetsUnconfirmed_SheetOffered`.
  - `PasswordEntry_ChecksAgainstRepo_ThenStores` (falsch → Meldung, nichts gespeichert).
  - `PasswordFields_ClearedAfterUse`.
  - `DeleteJob_DeletesSecret_SaysBackupStays` (Abbrechen der Rückfrage → Job und Kennwort bleiben).
  - `EncryptedTarget_MoveToOtherRepo_Refused`, `EncryptedTarget_MoveToSameRepo_SavedUnconfirmed`.
  - `Dialogs_ProbeHangs_UiResponsive` (Probe hängt per `TaskCompletionSource`; Abbrechen geht, keine zweite Probe).
  - `EncryptionDialogs_AccessKeysUnique_AutomationNames`.
- [ ] **Step 2:** `tools\test.ps1 ai.TRI` → scheitern.
- [ ] **Step 3:** Umsetzen; Sperre „kommt mit dem nächsten Schritt“ aus Task 9 entfernen.
- [ ] **Step 4:** grün.
- [ ] **Step 5:** Commit „Sichern: Oberfläche für verschlüsselte Ziele, Notfallblatt, Kennwort“.

### Task 11: Wiederherstellen (verschlüsselte Ziele)

**Files:**
- Create: `src/Aitri.Resilienz/ResticRestore.cs`, `src/ai.TRI/Backup/RestoreDialog.cs`, `src/ai.TRI/Backup/RestoreQueueJob.cs`, `tests/Aitri.Resilienz.Tests/ResticRestoreTests.cs`, `tests/ai.TRI.Tests/RestoreUiTests.cs`
- Modify: `IBackupHost.cs`, `UiHost.Backup.cs`, `IUiHost.cs` (`Task OpenRestoreAsync()`), `BackupCommands.cs` (`backup.restore` „Wiederherstellen …“), `MainWindow.MenuBar.cs` (Eintrag nach `backup.new`), `TargetJobWindow.cs` („_Wiederherstellen …“)

**Interfaces:**
- Produces:
  ```csharp
  public sealed record SnapshotInfo(string Id, DateTime TimeUtc, string Host, IReadOnlyList<string> Paths);
  public static class ResticRestore {
      public static IReadOnlyList<SnapshotInfo> Snapshots(BackupJob job, BackupTarget t, string password, Progress p);   // nur Marke des Ziels, neueste zuerst
      public static string? CheckDestination(BackupJob job, BackupTarget t, string dir);    // CheckFetchDir-Regeln + nicht vorhanden oder leer
      public static int Restore(BackupJob job, BackupTarget t, string password, string snapshotId, string? includePath, string dir, Progress p);   // prüft CheckDestination erneut; Rückgabe: Zahl der Dateien
  }
  // IBackupHost
  Task<IReadOnlyList<SnapshotInfo>> SnapshotsAsync(BackupJobDefinition job, JobTarget t, CancellationToken ct);
  Task<string?> CheckDestinationAsync(BackupJobDefinition job, JobTarget t, string dir);
  void StartRestore(BackupJobDefinition job, JobTarget t, string snapshotId, string? includePath, string dir);   // Auftrag der Warteschlange
  ```
- Festlegung: `RestoreQueueJob : Job` (Muster `CopyJob`) mit Fortschritt und Abbruch; Abbruch → Meldung „Wiederherstellen abgebrochen – der Ordner ist unvollständig.“

- [ ] **Step 1: Failing tests:**
  - `Snapshots_OnlyTargetTag_NewestFirst` (Repository mit zwei Marken).
  - `Restore_All_EqualsSource`, `Restore_OneSource_OnlyThatSource`.
  - `Restore_NonEmptyFolder_Refused` (Review 3): Ordner mit einer Datei → Text, restic nicht gestartet, Datei unverändert.
  - `Restore_FolderFilledBeforeStart_Refused` (Review 3): `CheckDestination` null, danach Datei angelegt, `Restore` → `TargetException`, kein restic-Aufruf.
  - `Restore_InsideSourceOrTarget_Refused`.
  - `Restore_Cancel_PartialStays`.
  - UI: `RestoreDialog_Steps_SnapshotSourceFolder`, `RestoreDialog_UnencryptedTarget_HintCompare`, `RestoreDialog_StartsQueueJob`, `RestoreDialog_SnapshotsHang_UiResponsive`, `RestoreDialog_AccessKeysUnique_AutomationNames`.
- [ ] **Step 2:** `tools\test.ps1 Resilienz`, `tools\test.ps1 ai.TRI` → scheitern.
- [ ] **Step 3:** Umsetzen.
- [ ] **Step 4:** grün.
- [ ] **Step 5:** Commit „Sichern: Wiederherstellen aus verschlüsselten Zielen“.

### Task 12: Zielvergleich und „Kopie holen“

**Files:**
- Create: `src/Aitri.Core/Compare/ITargetCompareSource.cs`, `src/Aitri.Resilienz/TargetCompareSource.cs`, `src/ai.TRI/Views/CompareView.Target.cs` (partial), `src/ai.TRI/TargetJobs/FetchDialog.cs`, `tests/ai.TRI.Tests/TargetCompareUiTests.cs`
- Modify: `src/Aitri.Resilienz/TargetCompare.cs` (`Stored` liest aus dem `JobStore` über einen übergebenen Nachschlag statt `BackupJobStore`), `TargetJobWindow.cs` („_Vergleichen“), `ITargetJobHost.cs`, `UiHost.TargetJobs.cs`, `tests/Aitri.Resilienz.Tests/CompareTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public interface ITargetCompareSource {
      string LeftTitle { get; }  string RightTitle { get; }
      Task<IReadOnlyList<CompareRow>> LoadAsync(IProgress<string>? progress, CancellationToken ct);
      string? FetchProblem(string localDir);
      Task<int> FetchAsync(string baseRel, IReadOnlyList<string> rels, string localDir, IProgress<JobRunProgress>? progress, CancellationToken ct);
  }
  public sealed class TargetCompareSource(JobStore store, Guid jobId, string targetId) : ITargetCompareSource   // verschlüsselt → ArgumentException
  public static class TargetCompareMap { public static CompareRow ToRow(CompareEntry e, string? leftRel, string? rightRel); }
  public void CompareView.OpenTarget(ITargetCompareSource source);
  ITargetCompareSource? ITargetJobHost.CompareSource(TargetJob job, JobTarget t, out string? whyNot);
  ```
- Festlegungen: Abbildung und Hinweistexte nach Spec 4.10; Ansicht nur lesen (Angleichen-Knöpfe und -Tasten aus); F5 nur mit Auswahl auf der rechten Seite; `FetchDialog` zeigt Zielordner (Vorgabe: Ordner des aktiven Panels), `FetchProblem` live, Start als Auftrag der Warteschlange; danach wird das betroffene Panel neu gelesen.

- [ ] **Step 1: Failing tests:**
  - `Map_States_AllSeven` (inkl. Hinweise „ausgeschlossen – bleibt am Ziel“ und „nur online – nicht gelesen“).
  - `Source_TargetRemovedMeanwhile_Refused` (Review 4): Ziel nach `LoadAsync` aus dem Job entfernt → `FetchAsync` wirft mit „Das Ziel gibt es nicht mehr.“, nichts geholt.
  - `Source_Encrypted_NotOffered` (`CompareSource` null, Grund nennt „Wiederherstellen …“).
  - `CompareView_Target_ReadOnly_Title_NoSync`.
  - `CompareView_Target_F5_RightSelection_OpensFetchDialog_DefaultActivePanel`; `F5_LeftSide_DoesNothing`.
  - `Fetch_IntoSource_RefusedWithReason`, `Fetch_ExistingFile_NotOverwritten` (Ergebnis „a (2).txt“), `Fetch_RunsAsQueueJob_ProgressAndCancel`.
  - `Window_Compare_DisabledForEncrypted_Reason`.
  - `CompareTests` des Kerns laufen ohne `jobs.json`.
- [ ] **Step 2:** `tools\test.ps1 Resilienz`, `tools\test.ps1 ai.TRI` → scheitern.
- [ ] **Step 3:** Umsetzen.
- [ ] **Step 4:** grün (auch `CompareUiTests`).
- [ ] **Step 5:** Commit „Sichern: Zielvergleich in der Vergleichsansicht, Kopie holen“.

### Task 13: Sichern beim Anstecken

**Files:**
- Create: `src/Aitri.Core/Platform/IVolumeWatcher.cs` (mit `NullVolumeWatcher`), `src/Aitri.Core/Jobs/ArrivalRetry.cs`, `src/Aitri.Platform.Windows/WinVolumeWatcher.cs`, `src/Aitri.Resilienz/DriveArrival.cs`, `src/ai.TRI/Tray/TrayHost.DriveArrival.cs`, `tests/Aitri.Core.Tests/ArrivalRetryTests.cs`, `tests/Aitri.Resilienz.Tests/DriveArrivalTests.cs`, `tests/Aitri.Platform.Windows.Tests/VolumeWatcherTests.cs`
- Modify: `src/Aitri.Core/Platform/IPlatform.cs` (`IVolumeWatcher Volumes { get; }`), `src/Aitri.Platform.Windows/WindowsPlatform.cs`, alle Testdoppel von `IPlatform` (`FakePlatform`, `HangingPlatform`, …), `src/ai.TRI/Tray/TrayHost.cs`, `tests/ai.TRI.Tests/TrayTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public interface IVolumeWatcher { event Action<string>? Arrived; void Start(); void Stop(); }
  public sealed class NullVolumeWatcher : IVolumeWatcher
  internal static IReadOnlyList<string> WinVolumeWatcher.Roots(uint unitMask);   // Bit 0 = A:\
  public sealed record ArrivalHit(Guid JobId, string JobName, string TargetId, string Root);
  public sealed record ArrivalMoved(string JobName, string TargetName, string NewPath);
  public static class DriveArrival {
      public static (IReadOnlyList<ArrivalHit> Due, IReadOnlyList<ArrivalMoved> Moved) Check(
          IEnumerable<BackupJobDefinition> jobs, string root, Func<string, byte[]?> readFile, Func<string, bool> exists, Func<Guid, string, bool> hasBinding);
  }
  public sealed class ArrivalRetry(IClock clock) {
      public static readonly TimeSpan Every = TimeSpan.FromSeconds(60), GiveUp = TimeSpan.FromMinutes(30), Debounce = TimeSpan.FromMinutes(2);
      public bool Accept(string root);
      public void Busy(ArrivalHit hit);
      public IReadOnlyList<ArrivalHit> Due(Func<string, bool> rootPresent);   // verschwundene Wurzel: still entfernt
      public IReadOnlyList<ArrivalHit> Expired();                              // nach GiveUp: entfernt, für die Meldung
  }
  ```
- Festlegungen (Spec 4.11, U18, U19): Kennzeichen Zeitreise = `<Ziel>\_archivemanager\job.txt`, zweite Zeile = `job.Id:N`; verschlüsselt = Bindung vorhanden und `<Ziel>\config` sowie `<Ziel>\keys` vorhanden. Ein Ziel, dessen relativer Pfad auf `root` das Kennzeichen trägt, dessen gespeicherter Pfad aber auf einem anderen Laufwerk liegt → `ArrivalMoved`. Der Infobereich startet je Treffer `JobHost.RunAsync(job, RunReason.DriveArrived, new JobRunOptions(TargetId: hit.TargetId), …)`; `Busy` → `ArrivalRetry.Busy`; ein Zeitgeber prüft `Due` jede Minute; Meldungen über `JobNotices` („… nicht gesichert, weil 30 Minuten lang ein anderer Lauf lief“, „Ziel … jetzt unter …“). `Exit` stoppt den Watcher.

- [ ] **Step 1: Failing tests:**
  - `Roots_UnitMask_ToLetters`: `1 << 4` → `E:\`; `0b101` → `A:\`, `C:\`.
  - `DriveArrival_MarkerMatches_Due`, `DriveArrival_ForeignDriveSameLetter_NotDue` (job.txt mit anderer Id), `DriveArrival_NoMarkerYet_NotDue`, `DriveArrival_OtherLetter_Moved`, `DriveArrival_JobWithoutFlag_Ignored`, `DriveArrival_Encrypted_NeedsBindingAndRepoFiles`, `DriveArrival_NetworkTarget_Ignored`.
  - `ArrivalRetry_Debounce_SameRootOnceIn2Min` (Review 2), `ArrivalRetry_BusyThenFree_RunsOnce` (Review 2), `ArrivalRetry_DriveGone_StopsSilently` (Review 2), `ArrivalRetry_30Min_Expired` (Review 2) – mit `FakeClock`.
  - `Tray_Arrival_RunsDriveArrivedSingleTarget` (Fake-Watcher löst aus; `FakeJobRunner` sieht Grund und `TargetId`).
  - `Tray_Arrival_UnconfirmedEncrypted_NotRun_Notice`.
  - `Tray_Exit_StopsWatcher`.
- [ ] **Step 2:** `tools\test.ps1 Core`, `Resilienz`, `Platform`, `ai.TRI` → scheitern.
- [ ] **Step 3:** Umsetzen. `WinVolumeWatcher`: Nachrichtenfenster (`HWND_MESSAGE`) auf eigenem Hintergrund-Thread, `WM_DEVICECHANGE` mit `DBT_DEVICEARRIVAL` und `DBT_DEVTYP_VOLUME`, `DBTF_NET` übergehen; `Stop` beendet den Thread.
- [ ] **Step 4:** alle vier grün.
- [ ] **Step 5:** Commit „Sichern: beim Anstecken des Laufwerks“.

### Task 14: Kommandozeile für beide Arten, Ende von `jobs.json`

**Files:**
- Modify: `src/ai.TRI/CommandLineCli.cs`, `src/Aitri.Resilienz/BackupLog.cs` (`BackupCli` entfernen), `src/Aitri.Resilienz/BackupJob.cs` (`BackupJobStore` ohne Datei), `src/Aitri.Resilienz/BackupStatus.cs`, `src/ai.TRI/UiHost.TargetJobs.cs` (Verwendungen), `tests/ai.TRI.Tests/CommandLineCliTests.cs`
- Delete/Move: `tests/Aitri.Resilienz.Tests/CliTests.cs` (Fälle nach `CommandLineCliTests`), `tests/Aitri.Resilienz.Tests/JobStoreTests.cs` (jobs.json); anpassen: `RunTests.cs`, `RemoteRunTests.cs`, `BackupViewTests.cs`, `RcloneErrorsTests.cs`, `CompareTests.cs` (Jobs direkt übergeben statt über `jobs.json`)

**Interfaces:**
- Produces:
  ```csharp
  internal const int CommandLineCli.PasswordExit = 20, RepoMismatchExit = 21;
  internal static int CommandLineCli.ExitCode(IReadOnlyList<TargetResult> targets);   // 16 > 17 > 18 > 20 > 21 > 19 > 14 > 15 > 13 > 0
  public static class BackupJobStore { OtherJobs; LoadForConflicts(); Normalize(BackupJob) }   // ohne Load/Save/Find/jobs.json
  ```
- Festlegungen (Spec 4.13, U13, U21): `--cli job` nimmt jeden `TargetJob`; restic-Prüfung (4) nur, wenn der Lauf ein verschlüsseltes Ziel enthält; unbekannter Name → 3, bei vorhandener `<ResilienzPaths.Backup>\jobs.json` zusätzlich die Zeile „Aufträge aus jobs.json (CSS ArchiveManager) werden nicht mehr gelesen; bitte als Job „Daten sichern“ neu anlegen.“; `data=` → Warnzeile „data= wird nicht mehr ausgewertet; es gilt der Einstellungsort.“

- [ ] **Step 1: Failing tests:**
  - `Cli_BackupJob_TimeTravel_Exit0`, `Cli_BackupJob_DryRun_ChangesNothing`.
  - `Cli_Encrypted_SheetNotConfirmed_19`, `Cli_Encrypted_PasswordMissing_20`, `Cli_Encrypted_RepoMismatch_21`, `Cli_Encrypted_ResticMissing_4`, `Cli_TimeTravelOnly_ResticMissing_Exit0`.
  - `ExitCode_Precedence`: je Paar der Reihenfolge 16 > 17 > 18 > 20 > 21 > 19 > 14 > 15 > 13 > 0 gewinnt der vordere Wert.
  - `Cli_UnknownName_JobsJsonPresent_Hint_Exit3_FileUntouched` (Datei byte-gleich, Zeitstempel gleich).
  - `Cli_DataOption_WarningIgnored`.
  - alle bisherigen Fälle der Spiegel-Kommandozeile unverändert grün.
- [ ] **Step 2:** `tools\test.ps1 ai.TRI` → scheitern.
- [ ] **Step 3:** Umsetzen, alte Tests verschieben bzw. löschen; `rg "jobs.json|BackupCli|BackupJobStore.(Load|Save|Find)" src tests` → nur Hinweistext und Test des Hinweises.
- [ ] **Step 4:** `tools\test.ps1` (alle) grün.
- [ ] **Step 5:** Commit „Sichern: --cli job für Sichern (20, 21), jobs.json entfällt“.

### Task 15: U6 – Übernahme aus dem ArchiveManager, `legacy/` löschen, Dokumente

**Files:**
- Create: `src/Aitri.Resilienz/LegacyImport.cs`, `tests/Aitri.Resilienz.Tests/LegacyImportTests.cs`, `docs/Pruefliste-Sichern.md`
- Modify: `src/Aitri.Core/Commands/BackupCommands.cs` (`resilienz.importLegacy`, nur Palette), `src/ai.TRI/UiHost.Backup.cs` (Ablauf), `tests/ai.TRI.Tests/BackupUiTests.cs`, `docs/superpowers/specs/2026-12-09-dateimanager-design.md` (5.9, 6), `docs/superpowers/plans/2026-12-13-zusammenfuehrung-archivemanager.md` (U5, U6, Abschnitt 5 Vorschlag 1)
- Delete: `legacy/` (ganz); in den Tests den Teil, der `legacy\ArchiveManager\README.md` liest

**Interfaces:**
- Produces:
  ```csharp
  public static class LegacyImport {
      public static IReadOnlyList<KeyValuePair<string, string>> ReadAbbreviations(string iniPath);   // Schlüssel "Abkuerzungen" (Lang=Kurz, mit '|' getrennt) ohne "AbkuerzungenAus", ohne leere Kurzform, ohne Einträge gleich der Werksliste
      public static (int Copied, int Kept) CopyIdeas(string fromDir, string toDir);                   // vorhandene Dateien bleiben
      public static string DefaultIdeasDir();                                                         // %LOCALAPPDATA%\CSS ArchiveManager\Woerter
  }
  ```
- Festlegungen (Spec 4.14, U22): Übernommene Abkürzungen kommen als Begriffe nach Benennung (`SenderList.Add(…, term: true)`), nur wenn die Langform fehlt; gespeichert wie in `UiHost.CheckTermsAsync`. Meldung: „{0} Abkürzungen übernommen, {1} schon vorhanden; {2} Dateien des Ideenspeichers übernommen, {3} schon vorhanden.“ Lesen und Kopieren im Hintergrund; Originale nie geändert.

- [ ] **Step 1: Failing tests:**
  - `ReadAbbreviations_OwnOnly_SkipsOffAndFactory`, `ReadAbbreviations_MissingFile_Problem`, `ReadAbbreviations_OriginalUnchanged` (Bytes und Zeitstempel).
  - `CopyIdeas_KeepsExisting_CountsBoth`, `CopyIdeas_NoSourceDir_Zero`.
  - `ImportLegacy_AddsTermsToNaming_Message` (UI, fake Dateiwahl), `ImportLegacy_Repeat_AddsNothing`.
- [ ] **Step 2:** `tools\test.ps1 Resilienz`, `tools\test.ps1 ai.TRI` → scheitern.
- [ ] **Step 3:** Umsetzen; `git rm -r legacy`; prüfen `rg -n "legacy" src tests tools build.cmd` → keine Verweise auf den Ordner. Konzept 5.9/6 und Plan U5/U6: „erledigt (0.8.0)“ mit kurzer Zusammenfassung; Vorschlag 1 des Plans: „gilt nicht – Verschlüsselung nur für Sichern, mit restic (Stand 8, S3)“. `docs/Pruefliste-Sichern.md`: Zeitreise lokal, Netz, Dropbox, OneDrive, Google Drive; verschlüsselt lokal und Cloud mit Blick in den Zielordner (nichts lesbar); Notfallblatt drucken und Befehle von Hand ausführen; Kennwort ändern (auch mit einem abgezogenen Ziel); Kennwort fehlt auf zweitem Windows-Benutzer; Wiederherstellen; Vergleich und Kopie holen; Anstecken (gleicher und anderer Buchstabe, fremdes Laufwerk, während eines anderen Laufs); Ziel voll (kleiner USB-Stick); `--cli job` 0, 3, 4, 17, 19, 20, 21; Übernahme aus dem ArchiveManager.
- [ ] **Step 4:** `tools\test.ps1` (alle) grün.
- [ ] **Step 5:** Commit „U6: Übernahme aus dem ArchiveManager, legacy entfernt, Dokumente“.

### Task 16: Version 0.8.0

**Files:**
- Modify: `Directory.Build.props` (`<Version>0.8.0</Version>`), `README.md` (Statuszeile, Abschnitt „Version 0.8.0 – Sichern“, Kommandozeile 20/21, Abschnitt zu `versionen` und Notfallblatt), `src/Aitri.Core/lang/en.txt` (Rest)

- [ ] **Step 1:** README: Statuszeile „**Aktuell ist Version 0.8.0: Resilienz › Daten sichern** – …“; Abschnitt „Version 0.8.0 – Sichern“ vor „Version 0.7.2“: Zeitreise und verschlüsselt, Notfallblatt (ohne Bestätigung kein Lauf), Kennwort ändern, Wiederherstellen in einen leeren Ordner, Vergleichen und Kopie holen, beim Anstecken (Infobereich), `versionen` wachsen ohne Ausdünnen, `jobs.json` wird nicht mehr gelesen, `legacy/` entfernt, restic in THIRD-PARTY-NOTICES.
- [ ] **Step 2:** `tools\lang.ps1 -List` → 0/0 fehlend; Suche nach Benutzerpfaden, Laufwerk `V:` und Personennamen in `docs`, `src`, `tests`, `README.md` → keine Treffer; keine unsichtbaren Zeichen als Literal (`rg -nP "[\x{200B}-\x{200F}\x{00A0}\x{FEFF}]" src docs` → leer).
- [ ] **Step 3:** `tools\test.ps1` (alle) grün; `build.cmd` erzeugt `publish\ai.TRI\tools\restic.exe`; `tools\release.ps1` (ohne Hochladen) besteht seine Prüfungen.
- [ ] **Step 4:** Commit „Version 0.8.0: Sichern“.
