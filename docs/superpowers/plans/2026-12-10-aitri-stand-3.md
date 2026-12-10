# ai.TRI DATAmanager – Stand 3 (Belegeingang) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.
>
> **Ausführung (Wahl des Users, 2026-12-10):** superpowers:subagent-driven-development – je Task ein frischer Umsetzer und eine frische Prüfung, bevor der nächste Task beginnt; am Ende eine Prüfung des ganzen Zweigs. Stand 2 ist in `main` gemergt (PR #2, bda1440). **Zwischenstand 2.1** (Zweig `stand-2-1`, Version 0.2.1, Plan `docs/superpowers/plans/2026-12-10-aitri-stand-2-1.md`) wird gerade gebaut und ändert viele Dateien, die auch Stand 3 ändert (Befehle, `IUiHost`, `UiHost`, Hauptfenster, `ai.TRI.csproj`, Sprachdateien, Version). **Reihenfolge:** Task 4 darf sofort laufen (fast nur neue Dateien; Step 3 hält für das OK des Users an). Alle übrigen Tasks erst, wenn 2.1 in `main` gemergt ist: vorher `main` in `stand-3` zusammenführen. Dann Tasks 1–3, 5, 6, 6a, 7–16 in dieser Folge.

**Goal:** Stand 3 (Version 0.3.0) bringt den Belegeingang: Scans aus einem Eingangsordner prüfen, mit Tesseract durchsuchbar machen, von der KI nach dem Schema des Autors benennen und dem Archiv zuordnen lassen – mit Vorschlagsliste oder automatisch, lernend aus Archiv und Korrekturen –, dazu das allgemeine Job-Modell mit Zeitplan, Nachholen und Infobereich-Betrieb.

**Architecture:** Job-Modell, Eingangsprüfung, Archivbestand, Beispielauswahl, Vorschlagsprüfung, Ablegen und Lauf liegen oberflächenfrei in `Aitri.Core` (Ordner `Jobs` und `Inbox`) und arbeiten gegen Schnittstellen (`IPdfTools`, `IDocumentReader`, `KiService`, `IClock`). Das neue Projekt `Aitri.Pdf` kapselt PDF-Prüfung und Texterkennung (PDFsharp, PDFium über PDFtoImage, Tesseract als mitgeliefertes Kommandozeilenprogramm). Die Oberfläche bekommt Belegeingang-Fenster, Job-Fenster, Vorautorisierung, Infobereich-Betrieb (`--tray`) und Kommandozeile (`--job`); Läufe zwischen Prozessen laufen über eine Named Pipe und Dateisperren.

**Tech Stack:** wie Stand 2 (.NET 10, Avalonia 12.2.1, xunit.v3, Anthropic 13.19.0, PdfPig, PDFtoImage, OpenXml) plus `PDFsharp` 6.x (MIT) und Tesseract 5.5.x (Apache-2.0; statisch mit vcpkg gebaut über GitHub Actions, als Werkzeug-Release im eigenen Repo, nicht im Repository selbst, von `tools\get-tools.ps1` geladen).

**Spec:** `docs/superpowers/specs/2026-12-10-belegeingang-design.md` (vollständig) und aus `docs/superpowers/specs/2026-12-09-dateimanager-design.md` die Abschnitte 2 (Autostart-Ausnahme), 5.6 (Grundsatz „Jobs immer änderbar“), 5.7a (Regel 8 Vorautorisierung), 5.9 (Code aus dem ArchiveManager). Grundlage ist der umgesetzte Stand 2 (`docs/superpowers/plans/2026-12-10-aitri-stand-2.md`).

## Global Constraints

- **Voraussetzung:** Stand 2 ist in `main` zusammengeführt. Arbeiten im Worktree `%USERPROFILE%\aitri-worktrees\stand-3` (Zweig `stand-3` von `main`). Wo der umgesetzte Stand-2-Code Namen oder Signaturen anders gewählt hat als dessen Plan, gilt der Code; die betroffenen Stellen dieses Plans werden beim Umsetzen angeglichen. **Abgleich mit dem Code** von Stand 2 am 2026-12-10 eingearbeitet, zuletzt mit dem gemergten Stand einschließlich der letzten Prüfwelle (`main` bda1440 = Zweig `stand-2` 5ebeab0); Angaben `Datei:Zeile` beziehen sich auf bda1440. In Dateien, die Stand 2.1 ändert, gelten sie nach dessen Merge nur ungefähr – dort nach Namen suchen. Aus 2.1 gilt für Stand 3: Befehle laufen über die zentrale Ausführung `CommandRunner` und bringen, wo sie nicht verfügbar sind, einen Grund über `whyNot` (2.1 Task 1); jeder neue Befehl bekommt Suchwörter (`CommandDef.Keywords`, 2.1 Task 5); Version nach 0.2.1 ist 0.3.0.
- **Pflichtpunkte aus dem Protokoll von Stand 2** (`%USERPROFILE%\aitri-worktrees\stand-2-protokoll.md`, „Deferred zu Stand 3“ und „Stand-3-Vermerke“), hier zugeordnet: Zustimmung an das Ziel des Anbieters binden (FinalM3) → Task 9; Hilfsprozesse ohne eigene Plattform (FinalM6) → Tasks 5 und 6a; Satzzeichen-Reparatur (FinalM9) → Task 1; keine Ketten in einer Aktion (T5-M3) → Task 10; Neuladen der Zustimmungen ohne A-B-A und mit Sperre über Prozesse (T10-M2, T10-M4) → Task 12; beschädigte Verbrauchsdatei sperrt Läufe ohne Fenster (T10-M7) → Task 9; „lokal“ nur über `StaysLocal()` (T12) → Task 9; Hilfsprozesse abschotten, Zeitgrenze im Launcher (T15) → Task 6a; Sperre für `naming.json` → Task 8; Ordnerstempel bei langsamen und teilweise zurückgenommenen Aktionen (Fix-Welle, Ruling R39) → Task 10; Test der Wartedatei von `FileLock` → Task 2; Rücknahme mit Abbruch, Wartehinweis und ohne doppelte Vorprüfung → Task 15; Liste ausführbarer Typen härten (Ruling R40) → Task 6a; Formulierung „bleibt im eigenen Rechner bzw. Netz“ → Task 9.
- Name/Version: `ai.TRI`, Version `0.3.0` (nur `<Version>` in `Directory.Build.props`), Namensraum `Aitri`.
- Alle Regeln aus Stand 1 und 2 gelten weiter: kein P/Invoke und keine Registry außerhalb von `Aitri.Platform.Windows` (auch nicht in `Aitri.Pdf`); kein festes `\` in Pfadlogik; keine Datei-, Netz- oder Prozessaufrufe auf dem UI-Thread; jede Funktion ist ein Befehl (Taste oder Paletteneintrag); alle Fenster vollständig per Tastatur; KI-Grundregeln 1–8 aus 5.7a; Lizenzen nur MIT/BSD/Apache und ebenso freizügige wie Zlib, libpng, libtiff, IJG (in Tesseract statisch enthalten, Task 4); alles andere nur nach Rückfrage; jede ausgelieferte Datei in `THIRD-PARTY-NOTICES.md`, und zwar mit vollem relativem Pfad (`tools/release.ps1` 3b); eigene Dateien zusätzlich in `$ownFiles` von `tools/release.ps1`.
- **Fremde Dokumente nie im Prozess von ai.TRI lesen** (Stand 2, Festlegung R37, `src/Aitri.Documents/DocumentReader.cs:14-22`): PDFs prüft, liest, rendert und schreibt nur der begrenzte Hilfsprozess `aitri-pdftool` (Task 5, Muster `IsolatedDocumentReader`); Tesseract startet ai.TRI über `IProcessLauncher` mit Speichergrenze. Text und Seitenbilder für die KI kommen über `AppServices.Documents` (isoliert) bzw. `IPdfTools`. **Hilfsprozesse öffnen keine Dateien des Nutzers selbst:** ai.TRI liest die Datei über `IFileSystem` (lange Pfade, Netzlaufwerke, Fehlerzuordnung wie überall) und gibt die Bytes über die Eingabe weiter oder legt sie in einen eigenen Arbeitsordner; Ergebnisse kommen über die Ausgabe oder den Arbeitsordner zurück, und ai.TRI schreibt sie über `IFileSystem` an ihr Ziel. Damit braucht kein Hilfsprozess eine Plattform (FinalM6) und alle lassen sich abschotten (Task 6a).
- Technische Zeichenketten (JSON-Schlüssel, Dateinamen, CSV-Kopf, Pipe-Befehle) als `@"..."`, sonst nimmt `tools\lang.ps1` sie als Text zum Übersetzen auf (`tools/lang.ps1:16-31`). Einstellungsdateien wie `SettingsStore`: atomar, `IncludeFields`, Aufzählungen als Text; solange `SettingsStore.CanSave` false ist (Selbsttest beim Start), wird auch keine Job-Datei geschrieben.
- **Nie verlieren, nie überschreiben, nie still löschen:** Jede Datei im Eingang endet nachweisbar im Archiv, im Transferordner (Vorschlagsliste) oder im Fehlerordner mit Grund. Umbenennen/Verschieben immer mit `replace: false`. Ein Lauf ohne Fenster löscht nie endgültig. Neue Ordner nie automatisch.
- Vorgaben (Konzept 5.1, wörtlich): Transfer `<Eingang>\Transfer`, Fehler `<Eingang>\Fehler`, Originale `<Eingang>\Originale` 30 Tage, Zeitplan aus, Beim Öffnen prüfen aus, Texterkennung `deu+eng` / 300 dpi / drehen an / vorhandene Textebene überspringen an, Vorlage `{Absender} - {Betreff} - {Datum:yyMMdd}`, Höchstlänge 90 (Name ohne Endung; gespeichert als `Naming.MaxNameLength = 94`, weil `NamingProfile.MaxNameLength` in Stand 2 die Endung mitzählt – `NamingProfile.cs:6`, `ContentNamer.cs:115-118`, `:308`; Job-Fenster zeigt und nimmt Wert − 4) / 255 (ganzer Zielpfad), an die KI Text von höchstens 5 Seiten, Ablegen „Vorschlagsliste“, Grenzen 100 MB / 200 Seiten, Wartezeit 10 s, höchstens 30 Beispiele.
- Job-Dateien im Einstellungsort: `Jobs\<Name>.json` (Einstellungen), Ordner `Jobs\<Name>\` mit `Transfer.json`, `Verarbeitet.json`, `Versuche.json`, `Gelernt.json`, `Absender.txt`, `Archiv.json`, `Zustand.json`, `Text\<sha>.txt`, `Protokolle\JJJJMMTT-hhmmss.csv`, `run.lock`; im Einstellungsort `tray.lock` (`FileLock.Acquire` hängt `.lock` selbst an, beim Warten zusätzlich `.lock.wait`: Sperrpfade `<Job-Ordner>\run` und `<Einstellungsort>\tray`). Von mehreren Prozessen geschriebene Dateien nur unter `FileLock` mit erneutem Lesen und atomarem Ersetzen (`.tmp` + Umbenennen) – das gilt auch für `ki-consent.json`, das Stand 2 noch nicht über Prozesse sperrt (Task 12); `KiUsageLedger` sperrt schon.
- KI: neue Funktion `KiFeature.Inbox`, Aufwand `medium`, Standardmodell `claude-opus-5-5`, strukturierte Antwort; gesendet werden `Content | Hints | Names | FileList` (+ `Images` nur mit „Seitenbilder senden“); nie vollständige Pfade, nur Pfade relativ zur Archivwurzel und Scan-Namen ohne Ordner. Jeder KI-Aufruf des Belegeingangs ist nicht interaktiv (`interactive: false`, `jobId = job.Id.ToString("N")` – überall dieses Format) und braucht die gespeicherte Vorautorisierung des Jobs; Fenster-Zustimmungen zählen dafür nicht (`KiGate.cs:91-105`). Eine Route mit „Jedes Mal fragen“ (`KiRoute.AskEveryTime`) lässt nicht interaktive Aufrufe nie zu (`KiGate.cs:98`, Festlegung R23): dann deckt die Vorautorisierung nichts ab, und das Job-Fenster sagt das. Aufwand `medium` steht in `KiService.cs:180-181` (dort `Inbox` ergänzen), nicht in `KiSettings`. Fehlertexte von KI-Anbietern nur über die Regel von `KiUi.SafeMessage` (`KiUi.cs:210`) zeigen oder protokollieren. Ob ein Anbieter „lokal“ ist, entscheidet überall `KiProviderConfig.StaysLocal()` (`KiSettings.cs:34`), nie `IsLocal` allein; der Text dafür lautet wie in Stand 2 „bleibt im eigenen Rechner bzw. Netz“.
- git mit `GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0=safe.directory GIT_CONFIG_VALUE_0=*`; Commits mit `git commit -F`, Schlusszeile `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`; kein Push, kein Pull Request, keine Release ohne OK des Users. Tests über `tools\test.ps1`; keine echten KI-Anfragen in Tests; Texterkennungs-Tests mit dem echten Tesseract aus `tools\tesseract`.

**Vom Konzept dem Umsetzer überlassen (Abschnitt 7) – hier festgelegt:** zwei Prozessarten (Infobereich-Prozess `--tray` führt alle Läufe aus; Hauptfenster-Prozesse beauftragen ihn über die Named Pipe oder laufen ohne ihn selbst); Tesseract als eigenständiges Kommandozeilenprogramm, statisch mit vcpkg gebaut über GitHub Actions (Task 4); PDF-Arbeit im Hilfsprozess `aitri-pdftool`; Textebene als Tesseract-„textonly“-PDF, mit PDFsharp über die unveränderten Seiten gelegt; eine Anfrage je Dokument; Meldung am Infobereich als eigenes kleines Fenster; Ähnlichkeitsmaße wie in Task 8.

## Review Focus

1. **Der Scanner schreibt noch** (große PDF, Netzlaufwerk, Datei wächst während der Wartezeit): nie verarbeitet, nie im Fehlerordner, beim nächsten Lauf erneut → Tests in Task 7.
2. **Abbruch zwischen den Schritten** (Absturz nach der Texterkennung vor dem Verschieben des Originals; Abbruch mitten im Ablegen über Laufwerke): keine Datei verloren oder doppelt, kein falscher „bereits verarbeitet“-Fehler, der nächste Lauf setzt fort → Tests in Tasks 7 und 10.
3. **Das Ziel ändert sich zwischen Vorschlag und Freigabe** (gleichnamige Datei entsteht, Zielordner verschwindet, Cloud-Platzhalter): nie überschreiben, nie einen Ordner ohne Freigabe anlegen → Tests in Task 10.
4. **PDFs aus E-Mails** (digital signiert, ZUGFeRD/Factur-X mit eingebetteter XML, Rechteschutz): signierte PDFs und E-Rechnungen werden nie neu geschrieben; eine eingebettete Rechnungs-XML gilt nach Konzept 5.2 Nr. 5 als unbedenklich, jede andere eingebettete Datei führt in den Fehlerordner, der Grund nennt die Dateinamen → Tests in Tasks 5, 6 und 7.
5. **Gleichzeitigkeit** (Infobereich-Lauf während einer Freigabe im Fenster; zwei Prozesse starten denselben Job): keine doppelte Verarbeitung, keine verlorenen Einträge in `Transfer.json` → Tests in Tasks 7 und 12.

---

### Task 1: Zeichenreparatur für Namen

**Files:**
- Create: `src/Aitri.Core/Naming/NameRepair.cs`
- Modify: `src/Aitri.Core/Naming/ContentNamer.cs` (private `Reserved`/`IsReserved` an `:52-56`, `:216-221` durch `NameRepair.IsReserved` ersetzen), `src/ai.TRI/Dialogs/MultiRenameDialog.Content.cs` (Aufrufe `BuildRequest` `:331` und `Validate` `:440`)
- Test: `tests/Aitri.Core.Tests/NameRepairTests.cs`, `ContentNamerTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public static class NameRepair { public static string Repair(string name, bool isDir); public static bool IsReserved(string name); }
  // ContentNamer zusätzlich (ersetzt Validate an allen Aufrufstellen):
  public static RenameState RepairAndValidate(string newName, NamingProfile p, IFileSystem fs, out string repaired, out bool charsReplaced, out string? message);
  ```
- Festlegungen: Pflichtpunkt FinalM9 aus Stand 2 (bisher wird ein Name mit verbotenem Zeichen nur abgelehnt, jetzt repariert). 1:1 aus dem ArchiveManager `src/Rules.cs` übernommen (`RepairName`, `MapPua`, `Nfc`, `IsReserved`; Konzept 5.9): `: | / \` → `-`, `"` → `'`, `* ?` → `_`, `<` → `(`, `>` → `)`, Steuerzeichen entfernt, Zeichen U+F000–U+F0FF über `MapPua`, NFC, führende Leerzeichen und endende Leerzeichen/Punkte entfernt, Ordner ohne führendes `~$`, `_vti_` → `-vti-`, leer → `unbenannt`, reservierte Namen (CON, PRN, AUX, NUL, COM1–9, LPT1–9 und die hochgestellten Formen COM¹–³/LPT¹–³ aus Stand 2) bekommen `_` vor der ersten Endung. Zu lange Namen bleiben wie in Stand 2 `RenameState.Invalid` „Name zu lang“ (`ContentNamer.cs:308-311`) und werden nie gekürzt; der Belegeingang macht daraus die Marke `TooLong` (Task 9).

- [ ] **Step 1: Failing tests:** `Repair_MapsEachForbiddenChar` (Theorie je Zeichen); `Repair_ControlChars_Removed`; `Repair_TrailingDotsAndSpaces_Removed`; `Repair_Reserved` („CON.txt“ → „CON_.txt“, „nul“ → „nul_“); `Repair_Empty_Unbenannt`; `Repair_Nfd_ToNfc`; `Repair_Dir_TildeDollar`; `Repair_Vti`; `Repair_ReservedSuperscript` („COM¹.txt“ → „COM¹_.txt“); `RepairAndValidate_InvalidChars_Repaired_Flagged`; `RepairAndValidate_TooLong_Invalid_NotShortened`.
- [ ] **Step 2:** `tools\test.ps1 Core` → scheitern.
- [ ] **Step 3:** Umsetzen; „Namen aus dem Inhalt“ benutzt `RepairAndValidate` und zeigt „Zeichen ersetzt“ an der Zeile.
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Kern: Zeichenreparatur für Namen aus dem ArchiveManager“.

### Task 2: Job-Modell (Kern)

**Files:**
- Create: `src/Aitri.Core/Jobs/IClock.cs`, `Schedule.cs`, `JobDefinition.cs`, `JobStore.cs`, `JobStatus.cs`, `RunLock.cs`, `RunLog.cs`, `src/Aitri.Core/Inbox/InboxJob.cs`
- Modify: `src/Aitri.Core/Settings/FileLock.cs`, `src/Aitri.Core/Ki/KiSettings.cs` (+ `KiProviderConfig.TargetKey()`)
- Test: `tests/Aitri.Core.Tests/ScheduleTests.cs`, `JobStoreTests.cs`, `RunLogTests.cs`, `RunLockTests.cs` (+ `FakeClock`), `KiSettingsTests.cs`

**Interfaces:**
- Consumes: `KiData`, `KiRoute`, `KiSettings`, `NamingProfile` (Stand 2), `NameRepair` (Task 1).
- Produces:
  ```csharp
  public interface IClock { DateTime UtcNow { get; } TimeZoneInfo Zone { get; } Task Delay(TimeSpan t, CancellationToken ct); }   // SystemClock
  public enum ScheduleKind { Off, EveryMinutes, DailyAt, AtLogon }
  public sealed record Schedule(ScheduleKind Kind, int Minutes = 60, TimeOnly At = default) {
      public bool IsDue(DateTime? lastRunUtc, DateTime nowUtc, TimeZoneInfo zone); }   // Nachholen: verpasste Termine ergeben genau einen Lauf; AtLogon nie über die Uhr
  public sealed class JobPreauth { public KiData Sends; public string ProviderId = ""; public string Target = ""; public string Model = ""; public bool AutoChanges; public bool Scheduled; public DateTime ConfirmedUtc; }   // Target = KiProviderConfig.TargetKey()
  // KiProviderConfig zusätzlich: public string TargetKey();   // Art + Adresse (Schema, Host, Port, Pfad; ohne Groß-/Kleinschreibung, ohne „/“ am Ende) + StaysLocal(); auch für KiConsent (Task 9)
  [JsonPolymorphic(TypeDiscriminatorPropertyName = "art")] [JsonDerivedType(typeof(InboxJob), "belegeingang")]
  public abstract class JobDefinition {
      public Guid Id = Guid.NewGuid(); public string Name = ""; public Schedule Schedule = new(ScheduleKind.Off); public bool RunOnAppStart; public JobPreauth? Preauth;
      public abstract JobPreauth Needs(KiSettings ki);      // was der Job mit den jetzigen Einstellungen sendet und ohne Rückfrage ändert
      public bool PreauthCovers(KiSettings ki);             // Sends ⊆, gleicher Anbieter mit gleichem Ziel (Target) und Modell, AutoChanges/Scheduled nur wenn bestätigt
  }
  public enum FilingMode { ProposalList, AutoSafe }
  public sealed class LegacyDirs { public string? Input, Transfer, Error, Originals; }
  public sealed class InboxJob : JobDefinition {
      public string InputDir = "", TransferDir = "", ErrorDir = "", OriginalsDir = "";   // leer = Vorgabe-Unterordner des Eingangs
      public bool KeepOriginals = true; public int KeepDays = 30;
      public string ArchiveRoot = ""; public List<string> Excluded = [];                 // relativ zur Wurzel
      public string OcrLanguages = "deu+eng"; public int OcrDpi = 300; public bool OcrRotate = true; public bool OcrSkipText = true;
      public NamingProfile Naming = new() { MaxNameLength = 94, MaxPages = 5, ImagesIfNoText = false };   // 94 = 90 + „.pdf“ (zählt die Endung mit)
      public int MaxPathLength = 255; public KiRoute? Route; public bool SendPageImages;
      public FilingMode Filing = FilingMode.ProposalList; public int MaxMb = 100, MaxPdfPages = 200, MaxExamples = 30;
      public string? SendersOf; public LegacyDirs Legacy = new();
      public string TransferPath(); public string ErrorPath(); public string OriginalsPath();
      public string SettingsVersion();   // SHA-256 (16 hex) über Vorlage, Hinweise, Längen, Wurzel, Ausschlüsse, Route, Seiten, Seitenbilder
  }
  public sealed class JobStore {
      public JobStore(string settingsDir);                    // <dir>/Jobs
      public IReadOnlyList<JobDefinition> All(); public IReadOnlyList<string> Problems { get; }   // defekte Datei: gemeldet, nie gelöscht oder überschrieben
      public JobDefinition? Get(string name); public string DirOf(string name);
      public string? Validate(JobDefinition j, string? oldName);   // leer, ungültig (NameRepair ändert ihn), doppelt ohne Groß/Klein
      public void Save(JobDefinition j, string? oldName);         // atomar; Umbenennen = Datei + Ordner; bei gehaltenem run.lock IOException
  }
  public sealed class JobStatus { public DateTime? LastRunUtc; public string LastOutcome = ""; public string LastSummary = "";
      public int Pending, Errors; public bool Notified = true; public List<string> OriginalsToDelete = [];
      public static JobStatus Load(string jobDir); public void Save(string jobDir); }   // Zustand.json
  public static class RunLock { public static IDisposable? TryAcquire(string jobDir); }   // FileLock.TryAcquire(<jobDir>\run) → run.lock; null = belegt
  // FileLock zusätzlich (neben Acquire(path, timeout)): public static IDisposable? TryAcquire(string path);   // ein Versuch auf <path>.lock, ohne Warten und ohne .lock.wait anzulegen
  public sealed class RunLog : IDisposable { public RunLog(string jobDir, DateTime startLocal); public string Path { get; }
      public void Add(string file, string step, string result, string reason, string oldName = "", string newName = "", string target = ""); }
  ```
- Festlegungen: `Needs` beim Belegeingang: `Sends = Content|Hints|Names|FileList` (+`Images` bei `SendPageImages`), Anbieter, Ziel (`TargetKey()`) und Modell der wirksamen Route (`Route` oder Route von `Inbox` in `ki.json`), `AutoChanges = Filing == AutoSafe`, `Scheduled = Schedule.Kind != Off || RunOnAppStart`. `PreauthCovers` ist immer false, wenn die wirksame Route `AskEveryTime` hat (Global Constraints). Protokoll: CSV mit `;`, UTF-8 mit BOM, Kopf `Zeit;Datei;Schritt;Ergebnis;Grund;Alter Name;Neuer Name;Ziel`, Felder nach RFC 4180 maskiert.

- [ ] **Step 1: Failing tests:** `Schedule_EveryMinutes_FiveHoursMissed_DueOnce`; `Schedule_DailyAt_MissedYesterday_DueOnce_ThenNotUntilTomorrow`; `Schedule_DailyAt_DstGap_RunsOnce` (Uhrzeit fehlt am Umstellungstag); `Schedule_Off_And_AtLogon_NeverDueByClock`; `InboxJob_Defaults_FromSpec` (alle Vorgaben aus den Global Constraints); `Store_RoundTrip_Polymorphic`; `Store_CorruptFile_ReportedNotTouched`; `Store_DuplicateNameIgnoringCase_Rejected`; `Store_Rename_MovesFileAndFolder_IdKept`; `Store_Rename_WhileRunLockHeld_Throws`; `Preauth_MoreData_NotCovered`; `Preauth_OtherProvider_NotCovered`; `Preauth_AutoOrScheduleOn_NeedsConfirmation`; `Preauth_LessData_StillCovered`; `Preauth_AskEveryTimeRoute_NeverCovered`; `Preauth_ProviderTargetChanged_NotCovered` (gleiche Anbieter-Id, andere Adresse); `TargetKey_IgnoresCaseAndTrailingSlash_DiffersByKindAddressOrLocal`; `Store_NoSaveWhileCanSaveFalse`; `RunLock_SecondTry_Null_FreeAfterDispose`; `FileLock_TryAcquire_CreatesNoWaitFile`; Wartedatei (aus Stand 2 offen): `FileLock_StaleWaitFile_AcquireStillFast` (liegengebliebene `.lock.wait`, freie Sperre → unter 100 ms), `FileLock_WaiterRemovesWaitFileAfterAcquire`; `RunLog_Header_Bom_Escaping`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün.
- [ ] **Step 5:** Commit „Kern: Job-Modell mit Zeitplan, Vorautorisierung, Sperre und Protokoll“.

### Task 3: Plattform – Autostart, UNC-Pfade, Datei in Benutzung, Konsole

**Files:**
- Create: `src/Aitri.Core/Platform/ISystemIntegration.cs`, `src/Aitri.Platform.Windows/WinSystemIntegration.cs`
- Modify: `src/Aitri.Core/Platform/IPlatform.cs`, `IFileSystem.cs`, `src/Aitri.Platform.Windows/WinFileSystem.cs`, `WindowsPlatform.cs`; Fakes für `IPlatform`: `FakePlatform` (`tests/Aitri.Core.Tests/FakeFileSystem.cs:188`), `TestPlatform` (`FaultyFileSystem.cs:160`), `FakePlatform` und `HangingPlatform` in `tests/ai.TRI.Tests`, `ShotTests.MappedPlatform` (`:806`); Fakes für `IFileSystem`: `TrackingFs` (`tests/Aitri.Documents.Tests`), `FaultyFileSystem`, `DrivesFs`, `HangingFs`, `MappedFs` (vollständige Liste per `grep -rn ": IFileSystem\|: IPlatform" tests`)
- Test: `tests/Aitri.Platform.Windows.Tests/SystemIntegrationTests.cs`, `FileSystemTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public interface ISystemIntegration {
      string ToUncPath(string path);                            // Pfad auf verbundenem Netzlaufwerk → \\server\freigabe\…; sonst unverändert
      bool GetAutostart(string entryName); void SetAutostart(string entryName, string? commandLine);   // null = entfernen
      void AttachParentConsole();                               // für --job: Ausgabe in die aufrufende Konsole
  }
  // IPlatform zusätzlich (neben Fs, Shell, Secrets, Processes): ISystemIntegration Integration { get; }   // nicht „System“: verdeckt sonst den Namensraum System
  // IFileSystem zusätzlich: bool IsInUse(string path);
  ```
- Festlegungen: Cloud-Platzhalter gibt es schon: `fs.Stat(p)?.IsCloudPlaceholder` (`FileEntry.cs:19-20`, gefüllt in `WinFileSystem.cs:115,158`) – kein neues Mitglied. Autostart unter `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, Name `ai.TRI (<8 hex SHA-256 des Einstellungsortes>)`, Wert `"<exe>" --tray --autostart`. UNC über `WNetGetUniversalName` (mpr.dll). `IsInUse`: Öffnen mit `FileShare.None` scheitert an Freigabeverletzung (`FsError.InUse`, `WinErrors.cs:15`). `AttachParentConsole`: `AttachConsole(ATTACH_PARENT_PROCESS)` und Neuverbinden von `Console.Out/Error`.

- [ ] **Step 1: Failing tests:** `Autostart_SetGetRemove` (Name `ai.TRI-test-<guid>`, am Ende entfernt); `ToUnc_LocalAndUnc_Unchanged`; `ToUnc_MappedDrive_Resolved` (`Assert.Skip`, wenn kein Netzlaufwerk verbunden ist); `IsInUse_ExclusiveHandleElsewhere_True_FreeFalse`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün.
- [ ] **Step 5:** Commit „Plattform: Autostart, UNC-Pfade, Datei in Benutzung, Konsole“.

### Task 4: Tesseract bereitstellen (eigener Bau über GitHub Actions) – als erster Task umsetzen

Warum ein eigener Bau (Recherche 2026-12-10): Das Windows-Paket der UB Mannheim braucht beim Start `libjbig` (GPL-2) sowie `libiconv`, `libintl`, `libidn2`, `libunistring` (LGPL/GPL) – eingebunden über TIFF, libcurl und libarchive, die der Belegeingang nicht braucht. Ein statischer Bau von `tesseract[core]` mit vcpkg ergibt eine einzige `tesseract.exe` nur aus freizügig lizenzierten Teilen. Der User hat am 2026-12-10 den Bau über GitHub Actions gewählt; dabei wurde genannt, dass libpng, zlib, libtiff und IJG eigene, ebenso freizügige Lizenzen haben.

**Files:**
- Create: `.github/workflows/build-tesseract.yml`, `tools/get-tools.ps1`, `tools/tesseract-probe.png` (kleines PNG mit „Probe 123“), `src/Aitri.Core/Inbox/ToolPaths.cs`
- Modify: `.gitignore` (`tools/tesseract/`), `tools/test.ps1` (ruft zuerst `get-tools.ps1` auf; die Tests laufen aus der Kopie `%LOCALAPPDATA%\Temp\aitri-build`, `test.ps1:7-18` – deshalb dort `AITRI_TESSERACT_DIR` auf das kopierte `tools\tesseract` setzen), `tools/release.ps1` (kopiert `tools\tesseract` ins Paket nach `tools\tesseract`, **vor** der Inhaltsprüfung 3b), `build.cmd` (ruft `get-tools.ps1`), `THIRD-PARTY-NOTICES.md` (jede Datei mit vollem Pfad: `tools/tesseract/tesseract.exe` mit allen statisch enthaltenen Teilen, `tools/tesseract/tessdata/*.traineddata`, `tools/tesseract/licenses/*`, `tools/tesseract/VERSION.txt`)

**Interfaces:**
- Produces: `public static class ToolPaths { public static string TesseractDir(string exeDir); public static string TesseractExe(string exeDir); public static string TessdataDir(string exeDir); }` → `<exeDir>/tools/tesseract/tesseract(.exe)` bzw. `…/tessdata`; die Umgebungsvariable `AITRI_TESSERACT_DIR` hat Vorrang (Tests, Entwicklung).
- Festlegungen (Konzept 3 und 7) – Workflow `.github/workflows/build-tesseract.yml`:
  - Auslöser nur `push` eines Tags `tools-tesseract-*` (nie bei normalen Pushes oder Pull Requests); `runs-on: windows-2025`; `permissions: contents: write` (nur für die Release); fremde Actions über ihren Commit-SHA festgelegt; keine weiteren Geheimnisse als `GITHUB_TOKEN`.
  - vcpkg: Klon von `microsoft/vcpkg` auf festem Commit (im Workflow; Port `tesseract` 5.5.x), `bootstrap-vcpkg.bat -disableMetrics`. Alles auf `D:` mit kurzen, neutralen Pfaden (`D:\v` vcpkg, `--x-buildtrees-root=D:\b`, `--x-install-root=D:\i`, `TEMP`/`TMP` = `D:\t`), damit keine Pfade unter `C:\Users\` in die exe geraten.
  - Bau: `vcpkg install tesseract[core] leptonica[core] tiff[core] --triplet x64-windows-static-release` – ohne libcurl, libarchive, Trainingswerkzeuge und OpenMP; die Laufzeit von Visual C++ ist statisch gelinkt.
  - Prüfungen im Workflow, jede bricht den Lauf ab:
    - `dumpbin /dependents` zeigt nur Windows-Systembibliotheken.
    - Die exe enthält weder `C:\Users\` noch `runneradmin` (Byte-Suche wie `release.ps1` 3c).
    - Die Lizenzdateien `share/<port>/copyright` aller gebauten Ports liegen vor und nennen nur Apache-2.0, BSD, MIT, Zlib, libpng, libtiff oder IJG – taucht etwas anderes auf, bricht der Lauf ab, und der Umsetzer fragt den User.
    - Sprachdaten: `deu.traineddata` und `eng.traineddata` aus `tesseract-ocr/tessdata_best`, `osd.traineddata` aus `tesseract-ocr/tessdata`, je fester Commit und SHA-256 im Workflow.
    - `tesseract --version`; `--list-langs --tessdata-dir …` enthält `deu`, `eng`, `osd`; die Erkennung von `tools/tesseract-probe.png` enthält „Probe 123“; `--psm 0` auf der um 90° gedrehten Probe schreibt eine `.osd`-Datei mit einer Drehung ≠ 0.
  - Paket `tesseract-<ver>-win-x64.zip` mit `tesseract.exe`, `tessdata/deu.traineddata`, `tessdata/eng.traineddata`, `tessdata/osd.traineddata`, `licenses/<port>-copyright.txt` (tesseract, leptonica, libjpeg-turbo, libpng, tiff, zlib), `licenses/tessdata-LICENSE.txt` und `VERSION.txt` (Tesseract-Version, vcpkg-Commit, Port-Versionen, tessdata-Commits, Adresse des Workflow-Laufs); dazu `tesseract-<ver>-win-x64.zip.sha256`.
  - Release: `gh release create <tag> --latest=false --title "Werkzeug: Tesseract <ver> für ai.TRI"`, Notizen = `VERSION.txt`, beide Dateien angehängt – getrennt von den ai.TRI-Versionen.
- Festlegungen – `tools/get-tools.ps1`:
  - Im Kopf: Tag, Zip-Name, Adresse `https://github.com/KBR-Wothan/ai.TRI-DM/releases/download/<tag>/<zip>` und SHA-256.
  - Passt `tools\tesseract\VERSION.txt` zum erwarteten Tag → „bereits vorhanden“, nichts geladen.
  - Sonst: in den Temp-Ordner laden, SHA-256 prüfen (Abweichung → Abbruch, nichts ersetzt), nach `tools\tesseract.neu` entpacken, kurz prüfen (`--version`, `--list-langs` mit `--tessdata-dir`), dann den alten Ordner ersetzen.
  - Kein 7-Zip, keine Administratorrechte.
- Jeder Aufruf von Tesseract übergibt `--tessdata-dir <ToolPaths.TessdataDir>` (kein eingebauter Pfad, kein `TESSDATA_PREFIX`).

- [ ] **Step 1:** Workflow und `tools/tesseract-probe.png` schreiben; den Workflow gegen die Festlegungen durchsehen (Auslöser, Rechte, feste Commits und Prüfsummen, neutrale Pfade).
- [ ] **Step 2:** Commit „Werkzeuge: Tesseract-Bau über GitHub Actions“. Weil Task 4 als erster Task läuft, enthält dieser Commit außer `main` nichts aus Stand 3.
- [ ] **Step 3: Anhalten und den User fragen** (bei Subagent-Ausführung fragt der Controller): „Tag `tools-tesseract-<ver>` auf diesen Commit setzen und nur den Tag hochladen? Das startet den Bau und legt die Werkzeug-Release an.“ Vorher prüft der Controller alle Commits, die der Tag mitbringt und die noch nicht auf GitHub sind (`git log origin/main..<Commit>`, z. B. noch nicht hochgeladene Pläne aus `main`), auf Personennamen, lokale Pfade und Adressen und nennt sie dem User in der Frage. Nach OK: `git tag tools-tesseract-<ver>` und `git push origin tools-tesseract-<ver>`, dann `gh run watch` auf den Lauf. Erwartet: Release mit Zip und `.sha256`. Schlägt der Lauf fehl: korrigieren, neuer Commit, neuer Tag mit Zusatz `-r2` – und wieder erst nach OK hochladen.
- [ ] **Step 4:** `tools/get-tools.ps1` mit Tag, Adresse und SHA-256 der Release schreiben; die Prüfsumme selbst aus der geladenen Datei bestimmen und mit `.sha256` vergleichen. Lauf → `tools\tesseract\tesseract.exe --version` nennt die Version, `--list-langs` enthält `deu`, `eng`, `osd`; ein zweiter Lauf meldet „bereits vorhanden“ ohne Download.
- [ ] **Step 5:** `git status` zeigt `tools\tesseract\` nicht (ignoriert).
- [ ] **Step 6:** `build.cmd release` → Lizenz- und Inhaltsprüfung grün, Zip enthält `tools\tesseract\` (Größe im Commit-Text notieren).
- [ ] **Step 7:** Commit „Werkzeuge: Tesseract laden, prüfen und ausliefern“.

### Task 5: PDF-Prüfung im Hilfsprozess (Projekte `Aitri.Pdf`, `Aitri.PdfTool`)

**Files:**
- Create: `src/Aitri.Pdf/Aitri.Pdf.csproj` (Referenzen Core und Documents – dadurch dieselben festgelegten Versionen von PdfPig, PDFtoImage 5.2.1 und SkiaSharp 3.119.4 wie `Aitri.Documents.csproj:8-15`; Paket `PDFsharp` 6.x), `PdfInspector.cs` (läuft nur im Hilfsprozess), `PdfToolProtocol.cs` (binär nach dem Muster von `DocReaderProtocol`: Kennung, Version, Befehl, Daten, Schlusskennung; abgeschnittene oder unpassende Antwort → `InvalidDataException`), `PdfToolHost.cs`, `IsolatedPdfTools.cs`; `src/Aitri.PdfTool/Aitri.PdfTool.csproj` (Exe `aitri-pdftool`, aufgebaut wie `src/Aitri.DocReader/Aitri.DocReader.csproj` einschließlich `System.GC.HeapHardLimitPercent` 99; Referenz nur `Aitri.Pdf` – keine Plattform, FinalM6), `Program.cs`; `src/Aitri.Core/Inbox/IPdfTools.cs`; `tests/Aitri.Pdf.Tests/` (xunit.v3; verweist auf `Aitri.PdfTool` wie `Aitri.Documents.Tests.csproj:16-17` auf den Leseprozess) mit `TestPdfs.cs` (erzeugt alle Test-PDFs zur Laufzeit), `PdfInspectorTests.cs`, `IsolatedPdfToolsTests.cs`
- Modify: `ai.TRI.sln`, `src/ai.TRI/ai.TRI.csproj` (ProjectReference auf `Aitri.PdfTool` wie auf `Aitri.DocReader`, `:19-20`), `tools/release.ps1` (`$ownFiles` + `Aitri.Pdf.dll`, `aitri-pdftool.exe`, `aitri-pdftool.dll`, `aitri-pdftool.deps.json`, `aitri-pdftool.runtimeconfig.json`), `THIRD-PARTY-NOTICES.md` (dieselben eigenen Dateien; PDFsharp und alles, was es mitbringt)

**Interfaces:**
- Consumes: Stand 2: `IProcessLauncher`/`ILimitedProcess`/`ProcessLimits` (`IProcessLauncher.cs:10-50`), Muster `IsolatedDocumentReader`.
- Produces:
  ```csharp
  public enum PdfVerdict { Ok, NotPdf, Damaged, Password, ActiveContent, TooLarge }
  public sealed record PdfCheck(PdfVerdict Verdict, string Detail, int Pages, bool RightsProtected, bool Signed, bool TextOnEveryPage, string? EInvoiceXml);   // EInvoiceXml: Name der angenommenen Rechnungs-XML, sonst null
  public interface IPdfTools { Task<PdfCheck> InspectAsync(string path, long maxBytes, int maxPages, CancellationToken ct); }   // Task 6 ergänzt weitere Mitglieder
  public sealed class IsolatedPdfTools(IProcessLauncher launcher, IFileSystem fs, string program, string tesseractDir) : IPdfTools {   // fs: liest Quellen, schreibt Ergebnisse
      public const string ProgramName = @"aitri-pdftool"; public static string ProgramIn(string dir);
      public long MemoryLimit { get; init; } = 768L << 20; }
  ```
- Festlegungen zum Hilfsprozess (wie `IsolatedDocumentReader.cs:39-60`): Start über `IProcessLauncher.Start(program, [], new ProcessLimits(MemoryLimit))` (Task 6a ergänzt Zeitgrenze und Abschottung), Auftrag über die Eingabe, Antwort über die Ausgabe. Der Hilfsprozess öffnet keine Datei des Nutzers: Endung und Größe prüft ai.TRI vorher selbst (`fs.Stat`; > `maxBytes` → `TooLarge`, nichts gelesen), dann liest es die Datei über `fs.OpenRead` und schickt die Bytes im Auftrag mit; Zeitgrenze für `Inspect` 60 s ab Start, danach `Kill`; Abbruch über `ct` beendet ihn sofort. Absturz, Speicher- oder Zeitgrenze bei einer Datei → `PdfCheck(Damaged, „Prüfung abgebrochen: …“)` (die Datei geht in den Fehlerordner); lässt sich der Hilfsprozess gar nicht starten → `FsException` (die Datei bleibt liegen, Task 7). ai.TRI selbst öffnet die PDF nie.
- Festlegungen zur Prüfung (Konzept 5.2, Nr. 2–6): Endung `.pdf` (ai.TRI) und `%PDF-` in den ersten 1.024 Bytes (Hilfsprozess; wie `Content.cs` des ArchiveManagers), sonst `NotPdf`; Größe > `maxBytes` → `TooLarge` ohne Lesen (ai.TRI); alles Weitere im Hilfsprozess: Öffnen mit PDFsharp im Import-Modus: Kennwort nötig → `Password`; Ausnahme → `Damaged` mit Meldung; 0 Seiten → `Damaged`; Seiten > `maxPages` → `TooLarge`; jede Seite mit PDFium (PDFtoImage) bei 36 dpi darstellbar, sonst `Damaged` „Seite n lässt sich nicht darstellen“. Aktive Inhalte über alle Objekte: `/JavaScript`, `/JS`, Aktionen `/Launch`, eingebettete Dateien, `/OpenAction` oder `/AA` mit Skript- oder Start-Aktion → `ActiveContent`, `Detail` zählt die Arten und die Namen eingebetteter Dateien auf. **Ausnahme E-Rechnung** (Konzept 5.2 Nr. 5): Gezählt werden verschiedene Dateiströme `/EmbeddedFile`, gleich woher verwiesen (`/EmbeddedFiles`, `/AF`, Anhang-Anmerkung). Genau einer, sein Name (`/UF`, sonst `/F`, ohne Groß-/Kleinschreibung) ist `factur-x.xml`, `zugferd-invoice.xml` oder `xrechnung.xml`, entpackt ≤ 10 MB (Entpacken bricht beim Überschreiten ab), mit `XmlReader` (`DtdProcessing.Prohibit`, `XmlResolver = null`) bis zum Ende lesbar, Wurzelelement `CrossIndustryInvoice` im Namensraum `urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100` oder `CrossIndustryDocument` im Namensraum `urn:ferd:CrossIndustryDocument:invoice:1p0`. Dann zählt dieser Strom nicht als aktiver Inhalt, und `EInvoiceXml` ist sein Name. Sonst bleibt es bei `ActiveContent`, und `Detail` nennt den Grund, z. B. „eingebettete Datei factur-x.xml (keine lesbare Rechnungs-XML)“. `RightsProtected` = `/Encrypt` vorhanden, Öffnen ohne Kennwort möglich. `Signed` = Signaturwörterbuch mit `/ByteRange` und `/Contents`. `TextOnEveryPage` = jede Seite hat laut PdfPig mindestens 20 Buchstaben oder Ziffern. Test-PDFs: PDFsharp (Schriften über `GlobalFontSettings.UseWindowsFontsUnderWindows`), Scanseiten als mit SkiaSharp gezeichnete Bilder (A4, 300 dpi, deutsche Wörter wie „Rechnungsnummer“, „Musterstadt“).

- [ ] **Step 1: Failing tests:** `Scan_Ok_PageCount`; `TextFileNamedPdf_NotPdf`; `PercentPdfAfterJunkWithin1024_Ok`; `Truncated_Damaged`; `UserPassword_Password`; `OwnerOnly_RightsProtected_Ok`; `JavaScriptOpenAction_ActiveContent`; `LaunchAction_ActiveContent`; Review Focus 4: `FacturX_Ok_EInvoiceXmlNamed` (`factur-x.xml` mit `CrossIndustryInvoice`, zusätzlich über `/AF` verwiesen → `Ok`, `EInvoiceXml == "factur-x.xml"`); `Zugferd1_Ok` (`ZUGFeRD-invoice.xml`, `CrossIndustryDocument`); `InvoiceXmlPlusSecondFile_ActiveContent_DetailNamesBoth`; `OtherEmbeddedFile_ActiveContent_DetailNamesFile` (`rechnung.exe`); `InvoiceNameWrongRoot_ActiveContent`; `InvoiceXmlWithDtd_ActiveContent_NotResolved`; `InvoiceXmlTooLarge_ActiveContent`; `InvoiceXmlPlusJavaScript_ActiveContent`; `TooManyBytes_TooLarge_NotOpened`; `TooManyPages_TooLarge`; `Signed_Flag`; `TextLayer_TextOnEveryPage_MixedFalse`; Hilfsprozess: `Isolated_SameVerdictsAsInProcess` (Theorie über die Test-PDFs, durch `aitri-pdftool`); `Isolated_CrashMemoryOrTimeout_Damaged`; `Isolated_ProgramMissing_FsException`; `Isolated_Cancel_KillsProcess`; `Isolated_TruncatedAnswer_Damaged`; `Isolated_RequestCarriesBytes_NoPath` (Fake-Launcher: weder Argumente noch Auftrag enthalten den Pfad); `Isolated_LongPathOnFakeFs_ReadByCaller`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün; Lizenz PDFsharp eintragen; `build.cmd release` → Inhaltsprüfung kennt die neuen Dateien.
- [ ] **Step 5:** Commit „PDF: Eingangsprüfung im Hilfsprozess“.

### Task 6: Texterkennung mit unsichtbarer Textebene

**Files:**
- Create: `src/Aitri.Pdf/TextLayerWriter.cs`, `PageRenderer.cs` (beide nur im Hilfsprozess), `TesseractRunner.cs` (ai.TRI-Seite, startet Tesseract über `IProcessLauncher`)
- Modify: `src/Aitri.Pdf/PdfToolProtocol.cs`, `PdfToolHost.cs`, `IsolatedPdfTools.cs`, `src/Aitri.Core/Inbox/IPdfTools.cs`
- Test: `tests/Aitri.Pdf.Tests/OcrTests.cs`, `TextLayerTests.cs`

**Interfaces:**
- Consumes: `ToolPaths` (Task 4), `PdfInspector`, `IsolatedPdfTools` (Task 5); Stand 2: `IProcessLauncher`, `IDocumentReader.MaxImageBytes`.
- Produces:
  ```csharp
  public sealed record OcrOptions(string Languages, int Dpi, bool AutoRotate, bool SkipIfText, TimeSpan PageTimeout);   // PageTimeout Vorgabe 120 s
  public sealed record OcrResult(string Text, bool OcrDone, IReadOnlyList<int> RotatedPages, IReadOnlyList<int> BlankPages, bool RightsRemoved, bool LeftUnchanged);
  public sealed class OcrException(string message) : Exception(message);
  // IPdfTools zusätzlich:
  Task<OcrResult> MakeSearchableAsync(string source, string target, OcrOptions o, CancellationToken ct);   // target neu, source unverändert; Fehler → OcrException
  Task<IReadOnlyList<byte[]>> RenderPagesPngAsync(string path, int maxPages, int dpi, int maxSide, CancellationToken ct);   // jedes Bild ≤ IDocumentReader.MaxImageBytes
  string? Unavailable();   // null = aitri-pdftool und Tesseract mit deu/eng/osd bereit, sonst Meldung für den Nutzer
  ```
- Festlegungen (Konzept 5.4) – Ablauf in `IsolatedPdfTools.MakeSearchableAsync`, ai.TRI liest dabei selbst kein PDF:
  0. ai.TRI legt den Arbeitsordner `aitri-ocr-<guid>` im Temp-Ordner an (ab Task 6a über `IProcessLauncher.CreateWorkDir()`) und kopiert die Quelle über `IFileSystem` als `source.pdf` hinein. Hilfsprozess und Tesseract lesen und schreiben nur in diesem Ordner (Pfade relativ zu ihm, Arbeitsverzeichnis des Prozesses); das fertige `target.pdf` kopiert ai.TRI über `IFileSystem` nach `target`.
  1. Hilfsprozess-Befehl `Prepare`: je Seite vorhandener Text (PdfPig), `/Rotate`, Größe; Seiten ohne Text (bzw. alle, wenn nicht `SkipIfText`) mit PDFium als Graustufen-PNG in Job-dpi in den Arbeitsordner; je Seite „hell“ (≥ 99,5 % der Pixel heller als 230). Zeitgrenze 30 s + 10 s je Seite.
  2. Tesseract je Seite über `TesseractRunner` → `IProcessLauncher.Start(tesseract.exe, args, new ProcessLimits(1 GB))`, Eingabe sofort schließen, Zeitgrenze `PageTimeout`, danach `Kill` und `OcrException`. Bei `AutoRotate` zuerst `<png> <base> --psm 0 --tessdata-dir <dir>` → Datei `<base>.osd`; Drehung 90/180/270 nur ab „Orientation confidence“ ≥ `OsdMinConfidence = 5.0` (eine Konstante, mit den Testbildern abgestimmt), dann diese Seite über den Hilfsprozess-Befehl `Render` gedreht neu rendern. Erkennung `<png> <base> -l <Sprachen> --psm 3 --dpi <dpi> --tessdata-dir <dir> -c textonly_pdf=1 pdf txt`.
  3. Hilfsprozess-Befehl `Graft` (Zusammensetzen, unten), danach `target` im Hilfsprozess erneut öffnen und Seitenzahl vergleichen. Zeitgrenze 30 s + 5 s je Seite.
  - Absturz, Grenze oder unbrauchbare Antwort des Hilfsprozesses → `OcrException`, `source` unverändert, `target` und Arbeitsordner gelöscht (immer im `finally` auf der ai.TRI-Seite). Byte-Kopien (signiert, E-Rechnung, Text überall ohne Rechteschutz) macht ai.TRI selbst über `IFileSystem`, ohne den Inhalt zu lesen.
  - `RenderPagesPngAsync`: Hilfsprozess-Befehl `Images`; ein Bild über `IDocumentReader.MaxImageBytes` (3,5 MiB) wird kleiner gerendert, bis es passt – sonst wirft `ContentNamer.BuildRequest` (`:113`).
  - Zusammensetzen (`Graft`) mit PDFsharp: Quelle im Import-Modus öffnen, jede Seite unverändert in ein neues Dokument übernehmen (Inhalt und Bildströme byte-gleich, nichts neu komprimiert), Drehung als `/Rotate` der Seite, die Seite der textonly-PDF als `XPdfForm` passgenau über den sichtbaren Seitenbereich legen (Drehung berücksichtigt). Das neue Dokument ist unverschlüsselt → `RightsRemoved`, wenn die Quelle Rechteschutz hatte. Danach `target` erneut öffnen und Seitenzahl vergleichen.
  - Text auf jeder Seite und `SkipIfText` → keine Erkennung, Text aus der vorhandenen Ebene; neu geschrieben wird nur, um Rechteschutz zu entfernen, sonst Byte-Kopie.
  - **Signierte PDF:** nie neu geschrieben (Byte-Kopie). Ohne Text auf jeder Seite → keine Erkennung, `LeftUnchanged = true` (Markierung „signiert – keine Textebene ergänzt“); Rechteschutz bleibt.
  - **E-Rechnung** (Inspektion ergibt `EInvoiceXml` ≠ null; Konzept 5.4): genauso wie eine signierte PDF behandelt, also nie neu geschrieben, damit XML und PDF/A-3 erhalten bleiben. Kein `RightsRemoved`; Markierung ohne Text auf jeder Seite: „E-Rechnung – keine Textebene ergänzt“.
  - Leere Seite: kein erkannter Text und „hell“ laut `Prepare` → `BlankPages` (nur markiert). Seiten im Text durch `\f` getrennt.

- [ ] **Step 1: Failing tests:** `Straight_TextFound_PageCountAndSizeUnchanged`; `ImageStreams_ByteEqual_BeforeAfter`; `Rotated90_PageRotated_TextFound`; `Rotated180_TextFound`; `Skewed2Degrees_TextFound_ImageUnchanged`; `WordBoxes_MatchDrawnPosition` (Wortrahmen von „Rechnungsnummer“ laut PdfPig höchstens 2 % der Seitenmaße neben der gezeichneten Stelle, gerade und 90°); `ExistingText_Skipped_ByteEqual`; `RightsProtected_TextAdded_ProtectionRemoved`; Review Focus 4: `Signed_NeverRewritten_ByteEqual`; `EInvoice_NeverRewritten_ByteEqual_XmlKept`; `EInvoiceRightsProtected_ProtectionKept_NoRightsRemoved`; `BlankPage_Marked_NotRemoved`; `Timeout_OcrException_TempDeleted`; `Tesseract_StartedViaLauncher_WithMemoryLimit` (Fake-Launcher); `HelperCrashDuringGraft_OcrException_SourceIntact_TargetAndTempDeleted`; `TesseractMissing_UnavailableMessage`; `PdfToolMissing_UnavailableMessage`; `RenderPages_RespectsMaxPagesAndMaxSide`; `RenderPages_EachBelowMaxImageBytes`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün.
- [ ] **Step 5:** Commit „PDF: Texterkennung mit unsichtbarer Textebene“.

### Task 6a: Hilfsprozesse abschotten, Zeitgrenze im Launcher, ausführbare Typen

Pflichtpunkte aus Stand 2: T15 (Abschottung, Launcher, Zeitgrenze), FinalM6 (Leseprozess ohne eigene Plattform), Ruling R40 / Stand-3-Vermerk (Liste ausführbarer Typen härten). Der Belegeingang liest unbeaufsichtigt fremde Scans und E-Mail-Anhänge; eine Lücke in PdfPig, PDFium, PDFsharp, OpenXml oder Tesseract darf nicht mehr bewirken als einen abgestürzten Hilfsprozess.

**Files:**
- Modify: `src/Aitri.Core/Platform/IProcessLauncher.cs`, `src/Aitri.Platform.Windows/WinProcessLauncher.cs`; Leseprozess: `src/Aitri.Documents/DocReaderProtocol.cs` (`Request` `:20`), `DocumentReaderHost`, `DocumentReader` (liest aus einem Strom statt über `IFileSystem.OpenRead`, Ruling R31 wandert auf die ai.TRI-Seite), `IsolatedDocumentReader.cs`, `src/Aitri.DocReader/Program.cs` und `Aitri.DocReader.csproj` (ohne `Aitri.Platform.Windows`, ohne die Abfrage `OperatingSystem.IsWindows()`), `src/ai.TRI/Startup.cs:78`; PDF: `src/Aitri.Pdf/IsolatedPdfTools.cs`, `TesseractRunner.cs`; ausführbare Typen: `src/Aitri.Core/Platform/IShell.cs`, `src/Aitri.Platform.Windows/WinShell.cs`, `src/Aitri.Core/Commands/ViewCommands.cs` (`EditAsync`, Liste aus Ruling R40); alle Fakes von `IProcessLauncher` und `IShell` (`grep -rn ": IProcessLauncher\|: IShell" tests`)
- Test: `tests/Aitri.Platform.Windows.Tests/ProcessLauncherTests.cs`, `tests/Aitri.Documents.Tests/` (vorhandene Tests des Leseprozesses), `tests/Aitri.Pdf.Tests/SandboxTests.cs`, `tests/Aitri.Core.Tests/ExternalToolsTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public sealed record ProcessLimits(long MaxMemoryBytes, TimeSpan? MaxRunTime = null, bool Sandboxed = true, string? WorkDir = null);
  // ILimitedProcess zusätzlich: bool TimeLimitHit { get; }
  // IProcessLauncher zusätzlich: string CreateWorkDir();   // neuer leerer Ordner im Temp-Ordner, in den ein abgeschotteter Prozess schreiben darf; der Aufrufer löscht ihn
  // IShell zusätzlich: bool IsDangerousType(string path);   // startet „öffnen“ bei diesem Typ ein Programm?
  // IsolatedDocumentReader(IProcessLauncher launcher, IFileSystem fs, string program)
  // DocReaderProtocol.Request(byte[] Content, string Name, int MaxPages, int MaxChars, bool Images, string Language)   // statt Path
  ```
- Festlegungen (Windows, `WinProcessLauncher`):
  - Bisher: Job Object mit Speichergrenze und Kill-on-close. Neu bei `Sandboxed`: im Job Object `ActiveProcessLimit = 1` (keine Kindprozesse) und die UI-Grenzen `JOB_OBJECT_UILIMIT_DESKTOP`, `DISPLAYSETTINGS`, `EXITWINDOWS`, `GLOBALATOMS`, `HANDLES`, `READCLIPBOARD`, `WRITECLIPBOARD`, `SYSTEMPARAMETERS`; Priorität `BELOW_NORMAL_PRIORITY_CLASS`; Start mit einer Kopie des eigenen Tokens auf **niedriger Integritätsstufe** (`S-1-16-4096`, `DuplicateTokenEx` + `SetTokenInformation(TokenIntegrityLevel)` + `CreateProcessAsUser`, Muster „Designing Applications to Run at a Low Integrity Level“). So kann der Prozess nichts außerhalb seines Arbeitsordners schreiben, keine Programme starten, nicht an Zwischenablage, Fenster oder Systemeinstellungen.
  - `CreateWorkDir`: `%TEMP%\aitri-<guid>`, mit der Bezeichnung „niedrige Integrität“ (`SetNamedSecurityInfo`, `LABEL_SECURITY_INFORMATION`, SDDL `S:(ML;OICI;NW;;;LW)`). Der Kindprozess bekommt `TEMP`/`TMP` auf diesen Ordner, `DOTNET_EnableDiagnostics=0` und als Arbeitsverzeichnis `WorkDir` (wenn gesetzt); sonst unveränderte Umgebung.
  - `MaxRunTime`: der Launcher beendet den Prozess nach Ablauf (Wanduhr ab Start) und setzt `TimeLimitHit`. `IsolatedDocumentReader` (60 s), `IsolatedPdfTools` und `TesseractRunner` geben ihre Zeitgrenzen darüber an statt über eigene Zeitgeber; Abbruch über `ct` beendet weiter sofort.
  - Lässt sich ein abgeschotteter Prozess nicht starten (Richtlinie, fehlende Rechte), gibt es **keinen** stillen Rückfall auf einen offenen Start: `FsException` mit dem Grund (Leser: Meldung an der Zeile; Belegeingang: Datei bleibt liegen, Task 7).
  - Netz: lässt sich ohne Administratorrechte oder AppContainer nicht sperren, und AppContainer braucht Zugriffsrechte auf den Programmordner, die ein portabler Ordner (auch auf Netzlaufwerken) nicht bieten kann. Bleibt Restrisiko; die README sagt es (Task 16): Ein präpariertes Dokument könnte im Hilfsprozess Dateien lesen und ins Netz senden, aber nichts schreiben, nichts starten und nicht an Zwischenablage oder Bildschirm.
  - macOS/Linux: `ProcessLimits` bleibt plattformneutral; die Umsetzung (u. a. `setrlimit`) kommt mit der Mac-Plattform. Stand 3 baut keinen Launcher außer dem für Windows.
- Festlegungen (Leseprozess, FinalM6): `IsolatedDocumentReader` prüft Größe und Erreichbarkeit über `fs.Stat`, liest die Datei über `fs.OpenRead` (Fehler wie bisher als `FsException` mit Pfad) und schickt die Bytes; über der Größengrenze, die der Leseprozess heute selbst prüft, wird nichts gelesen, die Meldung bleibt dieselbe. `aitri-docreader` und `aitri-pdftool` referenzieren keine Plattform mehr und laufen mit `Sandboxed = true`. Tesseract ebenso, mit `WorkDir` = Arbeitsordner aus Task 6.
- Festlegungen (ausführbare Typen, R40 härten): `IsDangerousType` = Liste aus `ViewCommands` (R40) ∪ Windows `AssocIsDangerous` (shlwapi, nur in `Aitri.Platform.Windows`); die Liste im Kern bekommt zusätzlich `.hta .cpl .msc .jar .wsf .wsh .pif .reg .vbe .jse .psm1 .msix .appx` und die Mac-Typen `.app .command .pkg .dmg .tool .workflow .sh`. `EditAsync` öffnet nur, wenn `IsDangerousType` false ist.

- [ ] **Step 1: Failing tests:** Launcher (Windows, echter Kindprozess wie in den vorhandenen `ProcessLauncherTests`): `Sandboxed_LowIntegrity_CannotWriteOutsideWorkDir`; `Sandboxed_CanWriteInWorkDir`; `Sandboxed_CannotStartChildProcess`; `Sandboxed_NoClipboardAccess`; `Sandboxed_BelowNormalPriority`; `MaxRunTime_KilledAndTimeLimitHit`; `WorkDir_LowLabel_RemovableByCaller`; `SandboxStartFails_FsException_NoUnsandboxedFallback` (Fake-Fehler im Launcher). Leser: vorhandene Tests von `IsolatedDocumentReader` bleiben grün; `DocReader_RequestCarriesBytes_NoPath`; `DocReader_LongPathAndUnc_ReadByCaller`; `HelperAssemblies_ReferenceNoPlatform` (Verweise von `aitri-docreader.dll` und `aitri-pdftool.dll` enthalten `Aitri.Platform.Windows` nicht). PDF: `Tesseract_Sandboxed_WritesOnlyInWorkDir`; `PdfTool_Sandboxed_SameVerdicts`. Typen: `Edit_DangerousTypes_NotOpened` (Theorie: `.exe`, `.appref-ms`, `.hta`, `.app`, `.command`); `Edit_ShellSaysDangerous_NotOpened` (Fake-Shell); `Edit_Pdf_Opened`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün; `build.cmd release` → Inhaltsprüfung grün (Verweise der Hilfsprogramme geändert), `--selftest start` aus dem Zip grün.
- [ ] **Step 5:** Commit „Hilfsprozesse: abgeschottet, Zeitgrenze im Launcher, Dateien nur über ai.TRI“.

### Task 7: Eingang → Transfer (Kern)

**Files:**
- Create: `src/Aitri.Core/Inbox/TransferStore.cs`, `ProcessedList.cs`, `InboxIntake.cs`
- Test: `tests/Aitri.Core.Tests/InboxIntakeTests.cs`, `TransferStoreTests.cs` (+ `FakePdfTools`)

**Interfaces:**
- Consumes: Tasks 2, 3, 5, 6 (`IPdfTools` nur als Schnittstelle).
- Produces:
  ```csharp
  public enum TransferState { New, Proposed, Deferred, Filing, Filed, AlreadyInArchive }
  [Flags] public enum Marks { None = 0, NewSender = 1, NewFolder = 2, DateMissing = 4, DateYearOnly = 8, Collision = 16, TooLong = 32, PathTooLong = 64,
      CharsReplaced = 128, RightsRemoved = 256, Signed = 512, BlankPages = 1024, OldSettings = 2048, Invalid = 4096, AlreadyInArchive = 8192, EInvoice = 16384 }
  public sealed class Proposal { public string Name = "", Folder = "", KiName = "", KiFolder = "", Reason = ""; public string? NewSenderLong, NewSenderShort, Problem; public bool Safe, NewFolder; }
  public sealed class TransferEntry { public string File = "", Sha = "", OriginalName = ""; public TransferState State; public DateTime AddedUtc;
      public Proposal? Proposal; public Marks Marks; public string? Note, SettingsVersion, FiledPath; }
  public sealed class TransferStore { public TransferStore(string jobDir); public IReadOnlyList<TransferEntry> Read();
      public void Update(Action<List<TransferEntry>> change); }   // FileLock, neu lesen, atomar schreiben
  public sealed record ProcessedRecord(string Sha, DateTime FirstUtc, string OriginalName, string TransferName, string? FinalPath, bool OriginalMoved);
  public sealed class ProcessedList { public ProcessedList(string jobDir); public ProcessedRecord? Find(string sha); public void Upsert(ProcessedRecord r); public void Remove(string sha); }
  public sealed record IntakeResult(int ToTransfer, int ToError, int Waiting, int OcrFailed, string? OcrUnavailable);
  public sealed class InboxIntake { public InboxIntake(IPlatform p, IPdfTools pdf, IClock clock, string jobDir, RunLog log);
      public Task<IntakeResult> RunAsync(InboxJob job, CancellationToken ct); }
  ```
- Festlegungen (Konzept 5.2–5.4):
  - Eingang (und `Legacy.Input`) nicht rekursiv; alle konfigurierten Ordner, Unterordner (auch die Hilfsordner `.aitri-undo-<hex>` von Rückgängig, `UndoJob.cs:33`) und Teildateien (`.aitri-part`, `FileCopier.cs:45`; `.aitri-ren`, `RenameBatch.cs:25`; `.aitri-ocr`) werden nie als Eingang gelesen.
  - Fertig geschrieben: nicht `IsInUse` und Änderungszeit ≥ 10 s alt. Jüngere Dateien: je Lauf einmal warten, bis die jüngste 10 s alt ist (höchstens 10 s, `IClock.Delay`), dann neu prüfen; Größe/Zeit geändert oder in Benutzung → liegen lassen, Protokoll „wartet“, kein Fehler.
  - Je Datei: `InspectAsync` (lässt sich der Hilfsprozess nicht starten, auch nicht abgeschottet: `FsException` → Datei bleibt, wie bei `Unavailable()`, kein Versuch gezählt) → SHA-256 → `ProcessedList`: Eintrag mit `OriginalMoved = false` ist ein abgebrochener Lauf → nur Original fertig wegräumen; sonst Fehler „bereits verarbeitet am {Datum} als {Name}“ → bei Verdict ≠ Ok in den Fehlerordner mit `<Name>.txt` („Grund: …“, „Zeitpunkt: …“, „Job: …“). Gründe wörtlich: „kein PDF“, „beschädigt: …“, „kennwortgeschützt“, „enthält aktive Inhalte: …“, „zu groß für den Belegeingang“.
  - Ok: `MakeSearchableAsync` nach `Transfer\.<Name>.aitri-ocr` → Umbenennen auf `<Name>` (belegt → ` (2)` …) → Text nach `Text\<sha>.txt` → `ProcessedRecord(OriginalMoved: false)` → `TransferEntry(New)` mit Marken `RightsRemoved`/`Signed`/`BlankPages`/`EInvoice` (aus `PdfCheck.EInvoiceXml`) → Original nach `Originale` (bzw. ohne „Originale aufheben“ in den Papierkorb; ohne Papierkorb doch nach `Originale`, Notiz) → `OriginalMoved = true`.
  - `OcrException`: Datei bleibt, Fehlversuche je SHA in `Versuche.json`, beim dritten in den Fehlerordner („Texterkennung fehlgeschlagen: …“). `Unavailable()` ≠ null → keine Versuche gezählt, Dateien bleiben, Ergebnis nennt den Grund.
  - Originale älter als `KeepDays` → Papierkorb; wo es keinen gibt → `JobStatus.OriginalsToDelete` (nie endgültig löschen).
  - Abgleich des Transferordners (nur Dateien `*.pdf` direkt darin, ohne Teildateien und Unterordner): Datei ohne Eintrag oder mit anderer SHA (von Hand hineingelegt oder umbenannt) → neuer Eintrag `New`; Eintrag ohne Datei → entfernt (außer `Filed`). `Legacy`-Ordner werden mit abgearbeitet und entfallen, sobald sie leer sind.

- [ ] **Step 1: Failing tests:** Review Focus 1: `StillWriting_InUse_LeftInInput_NoError`, `GrowingDuringWait_LeftForNextRun`, `Young_WaitsOnce_ThenProcessed`; Gründe als Theorie (`NotPdf`, `Damaged`, `Password`, `ActiveContent`, `TooLarge` → Fehlerordner, `.txt` mit wörtlichem Grund); `Duplicate_ToError_BereitsVerarbeitetAmAls`; Review Focus 4: `EInvoice_ToTransfer_MarkedEInvoice`; Review Focus 2: `CrashAfterTransfer_NextRun_FinishesOriginal_NoDuplicateError`; `OcrFails_ThirdTime_ErrorFolder`; `TesseractMissing_FilesStay_NoAttemptCounted`; `KeepOriginalsOff_Recycled`; `NoRecycleBin_KeptInOriginals_Noted`; `OldOriginals_RecycledOrQueued_NeverDeleted`; `ConfiguredSubfolders_NeverRead`; `UndoHelperFolderAndPartFiles_Ignored`; `PdfToolCannotStart_FilesStay_NoAttemptCounted`; `TransferNameTaken_Suffix2`; `HandPlacedFile_NewEntry`; `LegacyInput_ProcessedThenDropped`; Review Focus 5: `TransferStore_TwoWritersParallel_NoLostEntries` (zwei Instanzen, je 200 Änderungen).
- [ ] **Step 2–4:** scheitern → umsetzen → grün.
- [ ] **Step 5:** Commit „Belegeingang: Eingangsprüfung und Texterkennung bis in den Transferordner“.

### Task 8: Archivbestand, Absender-Erstbefüllung, Beispielauswahl, Gelerntes

**Files:**
- Create: `src/Aitri.Core/Inbox/SchemaNameParser.cs`, `ArchiveIndex.cs`, `SenderSeeding.cs`, `LearnedStore.cs`, `ExampleSelector.cs`
- Modify: `src/Aitri.Core/Naming/SenderList.cs` (+ `public void RenameShort(string oldShort, string newShort)`), `src/Aitri.Core/Naming/NamingStore.cs` (`Save` `:62`: Sperre über Prozesse, siehe unten)
- Test: `tests/Aitri.Core.Tests/SchemaNameParserTests.cs`, `ArchiveIndexTests.cs`, `SenderSeedingTests.cs`, `ExampleSelectorTests.cs`, `LearnedStoreTests.cs`, `NamingStoreTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public static class SchemaNameParser { public static (string? Sender, string? Subject, DateOnly? Date, bool YearOnly) Parse(string nameWithoutExt, string template); }   // Trenner aus der Vorlage
  public sealed record ArchiveFile(string Folder, string Name, string? Sender, string? Subject, DateOnly? Date, DateTime ModifiedUtc);   // Folder relativ zur Wurzel
  public sealed class ArchiveIndex {
      public static ArchiveIndex? Load(string jobDir);   // Archiv.json; null = noch nie eingelesen
      public static Task<ArchiveIndex> BuildAsync(IFileSystem fs, string root, IReadOnlyList<string> excluded, string template, ArchiveIndex? previous, IProgress<int>? progress, CancellationToken ct);
      public void Save(string jobDir); public string Root { get; } public DateTime BuiltUtc { get; }
      public IReadOnlyList<string> Folders { get; } public IReadOnlyList<ArchiveFile> Files { get; } }
  public sealed record SenderGroup(IReadOnlyList<(string Spelling, int Count)> Spellings, string Suggested);
  public static class SenderSeeding { public static IReadOnlyList<SenderGroup> Groups(ArchiveIndex index); }
  public sealed record LearnedEntry(string Sha, string Root, string KiName, string KiFolder, string FinalName, string FinalFolder, string Sender, bool Corrected, DateTime TimeUtc);
  public sealed class LearnedStore { public LearnedStore(string jobDir); public IReadOnlyList<LearnedEntry> All(); public void Add(LearnedEntry e); public void Remove(string sha); }   // Gelernt.json unter FileLock
  public sealed record Example(string Name, string Folder, bool FromCorrection);
  public static class ExampleSelector {
      public static IReadOnlyList<Example> Select(ArchiveIndex index, IReadOnlyList<LearnedEntry> learned, SenderList senders, string documentText, int max);
      public static IReadOnlyList<string> FolderList(ArchiveIndex index, IReadOnlyList<Example> picked, int maxAll = 400); }
  // NamingStore zusätzlich: public void Save(NamingProfile p, SenderList senders, NamingFile baseline);   // dreifach zusammengeführt; das bisherige Save(p, s) nimmt den zuletzt geladenen Stand als Grundlage
  public sealed class JobSenders { public JobSenders(string jobDir); public SenderList Load();   // Absender.txt
      public void Add(string longForm, string shortForm); public void Save(SenderList edited, SenderList baseline); }
  ```
- Festlegungen (Konzept 5.6, 5.7):
  - Parser: Absender = Teil vor dem ersten Trenner, Datum = letzter Teil, wenn `yyMMdd`, `yyyyMMdd` oder `yyyy`, Betreff = Rest (mit inneren Trennern).
  - Index: rekursiv, Verknüpfungen nicht folgen, ausgeschlossene Teilbäume übersprungen; mit `previous` übernehmen lokale Ordner mit unveränderter Änderungszeit ihre Dateiliste, auf Netzlaufwerken (`IsNetwork`) wird alles neu gelesen; abbrechbar, nur im Hintergrund.
  - Absendergruppen: gleich ohne Groß/Klein und Akzente, oder Damerau-Levenshtein ≤ 1 (≤ 2 ab 10 Zeichen); Vorschlag = häufigste Schreibweise. Im Archiv wird nichts umbenannt.
  - Auswahl: Kandidaten-Absender = Kurzformen, deren Lang- oder Kurzform im Text vorkommt (ohne Groß/Klein). Reihenfolge: Korrekturen mit Kandidaten-Absender, dann Archiv und Freigaben mit Kandidaten-Absender, dann der Rest nach Wortähnlichkeit (Jaccard über kleingeschriebene Wörter ab 3 Buchstaben ohne Ziffern; Text gegen Betreff + Ordnernamen); innerhalb einer Stufe neuer vor älter; höchstens `max`. Gelerntes mit anderer `Root` wird übergangen, nicht gelöscht.
  - Ordnerliste: alle, wenn ≤ `maxAll`; sonst oberste Ebene plus alle Ordner unter den obersten Ordnern der gewählten Beispiele.
  - Ergebnis enthält nur Namen und relative Pfade.
  - **Absenderlisten über Prozesse** (Pflichtpunkt „naming.json Sperre“ aus Stand 2): `naming.json` und die `Absender.txt` der Jobs werden nur unter `FileLock` (`<Einstellungsort>\naming` bzw. `<Job-Ordner>\senders`) geschrieben, mit erneutem Lesen und atomarem Ersetzen. Einzelne Zugänge aus einem Lauf (neuer Absender beim Ablegen, Task 10) sind Änderungen „ein Eintrag dazu“ auf dem frisch gelesenen Stand. Wer die ganze Liste bearbeitet hat (Dialog), speichert dreifach zusammengeführt: Grundlage = Stand beim Öffnen; die eigenen Änderungen und Löschungen gewinnen; was ein anderer Prozess inzwischen hinzugefügt hat, bleibt. Beim Profil in `naming.json` gewinnt ein selbst geändertes Feld, sonst gilt der Stand der Datei.

- [ ] **Step 1: Failing tests:** `NamingStore_TwoWriters_NoTornFile_NoLostAdd` (zwei Instanzen, je 100 Zugänge); `NamingStore_DialogSave_KeepsOthersAdds_AppliesOwnDeletes`; `JobSenders_AddDuringDialog_Kept`; `Parse_SpecExamples` (die vier Beispiele aus Konzept 5.5, u. a. `Schornsteinfeger Muster - RE 123-4567 - Gartenhaus - 240923` → Betreff „RE 123-4567 - Gartenhaus“, Datum 23.09.2024); `Parse_YearOnly`; `Parse_NoDate`; `Index_Relative_ExcludedSkipped`; `Index_Incremental_ReusesUnchangedLocalFolder`; `Index_Network_ReadsAll`; `Index_Cancel`; `Seeding_GroupsSimilar` (`Notar Beispiel`/`Notar Beispiell`, `Fianzamt Musterdorf`/`Finanzamt Musterdorf`); `Seeding_DifferentPlaces_NotGrouped` (`FA Musterstadt`/`FA Musterdorf`); `Select_CorrectionsThenSameSender_Max30`; `Select_NewerFirst`; `Select_NoAbsolutePaths`; `FolderList_LargeTree_Trimmed`; `Learned_OtherRoot_Ignored_NotDeleted`; `SenderList_RenameShort_Merges`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün.
- [ ] **Step 5:** Commit „Belegeingang: Archivbestand, Absendergruppen, Beispielauswahl, Gelerntes“.

### Task 9: Vorschlag – KI-Anfrage, Prüfung, Sicherheit

**Files:**
- Create: `src/Aitri.Core/Inbox/InboxNamer.cs`, `ProposalCheck.cs`, `InboxPrivacy.cs`
- Modify: `src/Aitri.Core/Ki/KiFeature.cs` (+ `Inbox`), `KiSettings.cs` (`Resolve` mit Route, `:169`; `KiConsent` `:185` + `Target`), `KiGate.cs` (Ziel prüfen; beschädigte Verbrauchsdatei), `KiUsageLedger.cs`, `KiService.cs` (Route-Varianten; Aufwand `medium` für `Inbox` in `:180-181`; `:103` `IsLocal` → `StaysLocal()`), `src/Aitri.Ki/OpenAiCompatibleProvider.cs:73` und `KiProviderSupport.cs:122` (`IsLocal` → `StaysLocal()`, T12), `src/ai.TRI/Services/KiUi.cs` (`FeatureName`, `:57-64`: „Belegeingang“). `NamingFields.Folder` und `ContentNamer.Parse(..., includeFolder: true)` gibt es schon (`NamingTemplate.cs:19-23`, `ContentNamer.cs:158`, `:239-246`) – nicht ändern. KI-Einstellungen, Verfügbarkeitsprüfung und die Aufnahme `ki-settings` übernehmen `Inbox` von selbst über `Enum.GetValues<KiFeature>()`.
- Test: `tests/Aitri.Core.Tests/InboxNamerTests.cs`, `ProposalCheckTests.cs`, `KiServiceTests.cs`

**Interfaces:**
- Consumes: Tasks 1, 2, 7, 8; Stand 2: `ContentNamer`, `NamingTemplate`, `SenderList`, `DocumentContent`, `KiService`, `KiGate`.
- Produces:
  ```csharp
  // KiSettings zusätzlich: Resolve(KiFeature f, KiRoute? overrideRoute)   // null = wie bisher Resolve(f); gleiche Rückgabe wie Resolve(f)
  // KiService zusätzlich (Route-Varianten; route null = Verhalten wie bisher; alle vier lösen über Resolve(f, route) auf):
  public bool IsAvailable(KiFeature f, KiRoute? route);
  public KiGateResult Check(KiFeature f, KiData sends, bool interactive, string? jobId, KiRoute? route);   // Vorprüfung des Laufs: „Zustimmung fehlt“ / „Monatslimit“
  public string DescribeSend(KiFeature f, KiData sends, KiRoute? route);                                  // Text für PreauthDialog
  public Task<KiResult> SendJobAsync(KiRequest r, string jobId, KiRoute? route, CancellationToken ct);    // immer nicht interaktiv
  // KiConsent zusätzlich (Ziel über KiProviderConfig.TargetKey() aus Task 2): string Target = ""   (letzter Parameter mit Vorgabe; alte Zeilen ohne Target gelten für kein Ziel → einmal neu fragen)
  // KiUsageLedger zusätzlich: public bool IsDamaged(DateTime utc);   // Monatsdatei unlesbar/kaputt oder eine beiseitegelegte .defekt-Datei dieses Monats vorhanden
  public static class InboxPrivacy { public static string Describe(string providerName, bool staysLocal, int maxPages, bool images); }   // staysLocal = StaysLocal()
  public static class InboxNamer { public static KiRequest BuildRequest(InboxJob job, SenderList senders, DocumentContent doc,
      IReadOnlyList<Example> examples, IReadOnlyList<string> folders, string scanName, string? userHint); }
  public sealed record CheckedProposal(Proposal Proposal, Marks Marks, string TargetPath);
  public static class ProposalCheck {
      public static CheckedProposal Check(NamingFields f, InboxJob job, SenderList senders, ArchiveIndex index,
          IReadOnlyList<Example> examples, IFileSystem fs, string transferFile);
      public static CheckedProposal Recheck(Proposal edited, InboxJob job, SenderList senders, ArchiveIndex index, IFileSystem fs, string transferFile); }   // von Hand geänderte Zeile: dieselben Marken, Absender per SchemaNameParser aus dem Namen, nie „sicher“
  ```
- Festlegungen:
  - Anfrage = `ContentNamer.BuildRequest(job.Naming, senders, doc, scanName, includeFolder: true)` (setzt fest `KiFeature.NameFromContent` und `Content|Hints|Names(+Images)`, `ContentNamer.cs:143-144`), dann `with { Feature = KiFeature.Inbox, Sends = r.Sends | KiData.FileList }` und ergänzt um: Beispiele „Name → Ordner“, Ordnerliste, Höchstlängen (Name `MaxNameLength`; Ordner+Name relativ `MaxPathLength − Länge(Wurzel) − 1`), Ordnerregeln (relativ, `\` als Trenner, vorhandenen Ordner bevorzugen, neuen nur wenn keiner passt, im Stil der Geschwister, höchstens eine neue Ebene), ggf. Hinweis des Autors. `Sends` wie in den Global Constraints.
  - `InboxPrivacy` wörtlich nach Konzept 5.9: „An {Anbieter} gehen: Text der gescannten Dokumente (höchstens {N} Seiten) bzw. Seitenbilder, die Absenderliste, Ihre Hinweise für die KI, Namen und Ordnerpfade aus dem Archiv (relativ zur Wurzel). Darunter können Arztbriefe, Gehalts- und Steuerunterlagen sein.“; lokal (nur bei `StaysLocal()`): „{Anbieter} ist als lokal eingerichtet – die Daten bleiben im eigenen Rechner bzw. Netz.“ (Formulierung aus Stand 2; ein Dienst im eigenen Netz ist nicht „dieser Rechner“).
  - **Zustimmung an das Ziel gebunden** (FinalM3): `KiGate.Confirm` speichert `Target = provider.TargetKey()`; eine Zustimmung (Fenster oder Job) gilt nur, solange `TargetKey()` des Anbieters gleich ist – ändert jemand Art oder Adresse eines Anbieters, ohne dass die Oberfläche zurücknimmt (Datei von Hand, zweiter Prozess), wird wieder gefragt bzw. läuft der Job nicht. `JobPreauth.Target` ebenso (Task 2).
  - **Beschädigte Verbrauchsdatei** (T10-M7; bisher zählt der Monat dann als 0): `IsDamaged` true und ein Monatslimit gesetzt → nicht interaktive Aufrufe `LimitReached` mit Grund „Verbrauchsdatei beschädigt – Läufe ohne Fenster senden nichts, bis sie geprüft ist“; im Fenster wie bisher, die Rückfrage nennt den Grund. `Add` überschreibt eine kaputte Datei nie: sie wird als `<Name>.defekt-<JJJJMMTT-hhmmss>` beiseitegelegt, und solange eine solche Datei des laufenden Monats daliegt, bleibt `IsDamaged` true (der Nutzer prüft und löscht sie; README, Task 16).
  - Antwort: `ContentNamer.Parse(json, out problem, includeFolder: true)`. Das weist schon die ganze Antwort ab, wenn der Ordner absolut ist, ein Laufwerk, `..` oder leere Teile hat oder ein Textfeld `/`, `\`, `..` oder einen reservierten Namen enthält – der Eintrag bleibt dann `New` mit Notiz. `ProposalCheck` prüft trotzdem alles (es prüft auch von Hand geänderte Zeilen über `Recheck`).
  - Prüfung (Konzept 5.5 Nr. 3): Den Absender der KI bringt `SenderList.ShortFor` auf die Kurzform der Liste (die KI schreibt mitunter die Langform). Name = `NamingTemplate.Render` → `RepairAndValidate` (`CharsReplaced`; zu lang → `TooLong`, nie kürzen); Ordner leer, absolut, mit Laufwerk, mit `..` oder nach Normalisierung außerhalb der Wurzel → `Invalid` „Ordner außerhalb des Archivs“; in ausgeschlossenem Teilbaum → `Invalid`; nicht vorhanden mit genau einer neuen Ebene unter vorhandenem Ordner → `NewFolder` (Name repariert), mehr Ebenen → `Invalid`; Absender weder in der Liste noch als neu gemeldet → `Invalid` „unbekannter Absender ohne Neu-Markierung“, neu → `NewSender`; Datum unbekannt → `DateMissing`, nur Jahr → `DateYearOnly`; Zielpfad > `MaxPathLength` → `PathTooLong`; Ziel vorhanden: Cloud-Platzhalter → ` (2)` + `Collision` (nie lesen), inhaltsgleich (SHA-256) → `AlreadyInArchive`, sonst ` (2)`, ` (3)` … + `Collision`.
  - **Sicher** (Konzept 5.7) genau dann: Absender aus der Liste, Datum vollständig, Ordner vorhanden, alle Sicherheiten der KI `High`, mindestens ein Beispiel mit gleichem Absender im selben Ordner, keine Marke außer `CharsReplaced`, `RightsRemoved`, `Signed`, `BlankPages`, `EInvoice`.

- [ ] **Step 1: Failing tests:** `Request_HasExamplesFoldersLimits_NoAbsolutePaths`; `Request_ImagesOnlyWhenEnabled_SendsFlag`; `Request_UserHintIncluded`; `Privacy_RemoteAndLocal_ExactText`; `Check_FolderOutsideRoot_DotDot_Absolute_Drive_Invalid`; `Check_Excluded_Invalid`; `Check_OneNewLevel_NewFolder_TwoInvalid`; `Check_UnknownSenderNotNew_Invalid`; `Check_TooLong_MarkedNotShortened`; `Check_PathTooLong`; `Check_Collision_Suffix2Then3`; `Check_Identical_AlreadyInArchive`; `Check_Placeholder_NotRead_Suffix2`; `Check_InvalidChars_Repaired`; `Check_LongFormSender_MappedToShort`; `Recheck_ManualEdit_MarksButNeverSafe`; `Safe_AllConditions_True`; `Safe_EachConditionAlone_False` (Theorie, je Bedingung eine Zeile); `Request_FeatureInbox_SendsFileList`; `Request_ImageOverMaxBytes_NeverSent`; `KiService_RouteOverride_UsedAndConsentPerJobId` (auch `Check`, `DescribeSend`, `IsAvailable`); `KiService_InboxEffortMedium`; `SendJob_AskEveryTimeRoute_Denied`; `SendJob_WindowConsentOnly_Denied`; `Consent_ProviderAddressChangedInFile_NotValid` (Fenster und Job); `Consent_OldLineWithoutTarget_AskedAgain`; `Usable_MarkedLocalButRemoteAddress_NeedsKey`; `Privacy_LocalOnlyWithStaysLocal`; `Ledger_Damaged_NonInteractive_LimitReached_FileKept`; `Ledger_Damaged_Add_SetsAsideNeverOverwrites`; `Ledger_Damaged_NoLimit_Allowed`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün.
- [ ] **Step 5:** Commit „Belegeingang: KI-Anfrage, Prüfung und Sicherheitsbewertung“.

### Task 10: Ablegen, Freigabe, Rückgängig

**Files:**
- Create: `src/Aitri.Core/Inbox/VerifiedMove.cs`, `Filer.cs`, `FilingJob.cs`
- Modify: `src/Aitri.Core/Inbox/InboxIntake.cs` (Rückkehr nach Rückgängig); `src/Aitri.Core/Undo/UndoRecorder.cs` (`Commit`, Ordnerstempel, siehe unten); `src/Aitri.Core/Operations/UndoJob.cs` und `src/Aitri.Core/Undo/UndoJournal.cs` (Nachstempeln nach teilweiser Rücknahme). `UndoJob` bringt `Moved` mit anderem Namen schon über Laufwerke an `From` zurück (`UndoJob.cs:17-20`, `:149-211`) – das bleibt.
- Test: `tests/Aitri.Core.Tests/FilerTests.cs`, `VerifiedMoveTests.cs`, `UndoPlannerTests.cs` (der „Vertrag für Stand 3“ `Contract_CompositeAction_TwoJournals_CheckAndUndoComplete` bleibt grün)

**Interfaces:**
- Consumes: Tasks 7–9; Stand 2: `UndoRecorder`, `UndoStep`, `FileStamp`, `UndoJob`; Stand 1: `FileCopier.PartPath`, `Job`, `JobContext`.
- Produces:
  ```csharp
  public static class VerifiedMove { public static Task MoveAsync(IFileSystem fs, string from, string to, Guid jobId, CancellationToken ct); }
  public sealed record FileRow(TransferEntry Entry, string Name, string Folder, bool CreateFolder, (string Long, string Short)? NewSender);
  public sealed record FileOutcome(TransferEntry Entry, string? FinalPath, string? Problem, bool AlreadyInArchive);
  public sealed class Filer {
      public Filer(IPlatform p, InboxJob job, string jobDir, UndoJournal? undo, LearnedStore? learned);   // learned null = automatischer Lauf
      public Task<IReadOnlyList<FileOutcome>> FileAsync(IReadOnlyList<FileRow> rows, string origin, JobContext? ctx, CancellationToken ct);
      public Task<IReadOnlyList<string>> DiscardAsync(IReadOnlyList<TransferEntry> entries, bool permanentAllowed, CancellationToken ct); }   // Rückgabe: Probleme
  public sealed class FilingJob : Job { public FilingJob(Filer f, IReadOnlyList<FileRow> rows, string jobName); }   // „{Job}: {n} Belege ablegen“
  ```
- Festlegungen (Konzept 5.3, 5.7, 5.8):
  - `VerifiedMove`: gleiches Laufwerk → `Rename(replace: false)`; sonst Teildatei nach `FileCopier.PartPath`, SHA-256 von Quelle und Teildatei vergleichen, Teildatei auf den Zielnamen umbenennen (`replace: false`), dann Quelle löschen. Abbruch oder Abweichung → Teildatei weg, Quelle bleibt.
  - Je Zeile: Eintrag `Filing` → neuen Ordner nur bei `CreateFolder` und nur, wenn `learned != null` (Automatik legt nie Ordner an → Problem) → Ziel jetzt neu prüfen (belegt → ` (n)`; inhaltsgleich → `AlreadyInArchive`, nichts verschoben; Zielordner fehlt ohne `CreateFolder` → Problem, nichts angelegt) → `VerifiedMove` → Eintrag `Filed` mit `FiledPath`, `ProcessedRecord.FinalPath`, `Text\<sha>.txt` gelöscht → neuer Absender in die Absenderliste des Jobs (`JobSenders.Add`, Task 8) → bei Freigabe `LearnedStore.Add` (`Corrected` = Name oder Ordner weicht vom KI-Vorschlag ab). Fehler einer Zeile: Eintrag zurück auf den vorigen Zustand, Problem gemeldet, die anderen laufen weiter.
  - Eine Rückgängig-Aktion je Aufruf („{Job}: {n} Belege abgelegt“, Origin = Jobname; ein `UndoRecorder` je Aufruf), aufgezeichnet wie im Vertragstest von Stand 2 (`UndoPlannerTests.cs`, „Vertrag für Stand 3“): `Created` gleich nach dem Anlegen eines neuen Ordners, jedes `Moved` gleich nach dem Verschieben – so stehen die `Created`-Schritte vor den `Moved`-Schritten, und die Rücknahme (rückwärts) holt erst die Dateien zurück und legt dann die leeren Ordner in den Papierkorb. Je Beleg genau **ein** `Moved` vom Transfernamen zum endgültigen Namen (keine Ketten in einer Aktion, T5-M3).
  - **Ordnerstempel** (Fix-Welle von Stand 2, Ruling R39): `AddAt` nimmt den Stempel sofort (`UndoRecorder.cs:109`), die Zusammenfassung des Inhalts (`TreeStamp`) erst bei `Commit`. Der Stempel eines Ordners stammte damit vom Anlegen; dauert das Ablegen länger als 2 s (NAS, Prüfsummen), lehnte die Vorprüfung den Ordner als „seither verändert“ ab. Ändern: `UndoRecorder.Commit` nimmt bei Ordner-Schritten (Copied, Created, Moved) **auch den Stempel** neu, so wie der Ordner am Ende des Vorgangs ist (wie schon die Zusammenfassung); lässt er sich nicht lesen, bleibt der alte. Das heilt dieselbe Lücke bei langsamen Kopieraufträgen in neue Ordner (`CopyJob.cs:68`).
  - **Teilweise Rücknahme** (Stand-3-Vermerk „Teilrücknahme zusammengesetzter Aktionen neu lösen“): Scheitert eine Rücknahme mittendrin, sind einige Schritte zurückgenommen (`UndoAction.UndoneSteps`), und die Ordner, aus denen schon Dateien zurückgeholt wurden, passen nicht mehr zu ihren Stempeln – der Rest ließe sich nie zurücknehmen. Ändern: Nach einer teilweisen Rücknahme schreibt `UndoJob` für die noch offenen Ordner-Schritte der Aktion neue Stempel und Zusammenfassungen ins Journal (neue Zeile wie bei `UndoneSteps`, über beide Journal-Instanzen sichtbar); geprüft wird beim nächsten Versuch gegen diese.
  - Neue Ordner mit `fs.CreateDirectory` anlegen und als `undo.AddAt(fs, UndoStepKind.Created, "", dir)` aufzeichnen wie `CopyJob.cs:68` – nicht über `FileOps.CreateFolder`, das eine eigene Rückgängig-Aktion schreibt (`FileOps.cs:19`).
  - Ein `Created`-Schritt braucht einen Papierkorb (`UndoPlanner.cs:149`, `Shell.CanRecycle`), und die Vorprüfung ist alles oder nichts (`UndoJob.cs:51-56`). Liegt ein neuer Ordner auf einem Laufwerk ohne Papierkorb (NAS), kommen seine `Created`-Schritte deshalb in eine eigene Rückgängig-Aktion „{Job}: {n} Ordner angelegt“, aufgezeichnet **vor** der Ablage-Aktion – die Ablage selbst bleibt so rücknehmbar, der leere Ordner bleibt dann stehen.
  - Rückkehr nach Rückgängig (Abgleich in `InboxIntake`): Datei im Transfer mit der SHA eines `Filed`-Eintrags → `Proposed` mit dem alten Vorschlag, `LearnedStore.Remove(sha)`, `FinalPath` geleert; ein übernommener Absender bleibt in der Liste.
  - `DiscardAsync`: Papierkorb; wo es keinen gibt, nur mit `permanentAllowed` endgültig (die Oberfläche fragt vorher). Der `ProcessedRecord` bleibt (Duplikatschutz).

- [ ] **Step 1: Failing tests:** `Move_SameVolume_NoReplace`; Review Focus 2: `Move_CrossVolume_InterruptedOrMismatch_SourceIntact_PartRemoved`; `File_RenamedAndMoved_OneUndoAction`; Review Focus 3: `File_TargetAppearedMeanwhile_Suffix_NeverOverwrite`, `File_IdenticalAppearedMeanwhile_AlreadyInArchive_NothingMoved`, `File_FolderGoneMeanwhile_Problem_NotCreated`; `File_NewFolder_OnlyOnApproval_AutoRefuses`; `File_NewSender_AddedToJobList`; `File_Approval_Learned_CorrectedFlag`; `File_Auto_NothingLearned`; `Undo_RestoresScanNames_RecyclesNewFolder`; `Undo_CrossVolume_BackUnderScanName`; `NewFolderWithoutRecycleBin_OwnUndoAction_FilingStillUndoable`; `File_OneMovedStepPerReceipt_NoChain`; `Undo_SlowFiling_FolderStampAtCommit_Undoable` (Änderungszeit des neuen Ordners nach dem letzten Verschieben 10 s nach dem Anlegen); `CopyJob_SlowCopyIntoNewFolder_Undoable`; `Undo_PartialFailure_ThenRest_FolderRecycledAtEnd` (erste Rücknahme scheitert an einer gesperrten Datei, zweite nach Freigabe vollständig); `Undo_PartialFailure_RestampVisibleInSecondJournal`; `AfterUndo_ProposedAgain_LearnedRemoved`; `RowFailure_OthersContinue_EntryRestored`; `Discard_NoRecycleBin_NeedsPermission`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün.
- [ ] **Step 5:** Commit „Belegeingang: Ablegen, Freigabe und Rückgängig“.

### Task 11: Der Lauf (Kern)

**Files:**
- Create: `src/Aitri.Core/Jobs/IJobRunner.cs`, `RunResult.cs`, `src/Aitri.Core/Inbox/InboxRunner.cs`, `src/Aitri.Core/Ki/KiSafeMessage.cs`
- Modify: `src/ai.TRI/Services/KiUi.cs` (`SafeMessage` → `KiSafeMessage`)
- Test: `tests/Aitri.Core.Tests/InboxRunnerTests.cs`

**Interfaces:**
- Consumes: Tasks 2, 7–10; Stand 2: `IDocumentReader`, `KiService`, `KiUsageLedger`, `UndoJournal`.
- Produces:
  ```csharp
  public enum RunReason { Manual, Schedule, AppStart, Logon, CommandLine }
  public enum RunOutcome { Done, DoneWithErrors, KiSkipped, Busy, Failed, InvalidJob }   // Rückgabewerte von --job: 0, 1, 4, 3, 1, 2
  public sealed record RunResult(RunOutcome Outcome, int ToTransfer, int Proposed, int AutoFiled, int Errors, int Waiting,
      long InputTokens, long OutputTokens, decimal? CostUsd, string Summary, string? LogPath);
  public interface IJobRunner { string Kind { get; } Task<RunResult> RunAsync(JobDefinition job, RunReason reason, CancellationToken ct); }
  public sealed class InboxRunner : IJobRunner {
      public InboxRunner(IPlatform p, IPdfTools pdf, IDocumentReader docs, KiService? ki, KiSettings kiSettings, UndoJournal undo, JobStore store, IClock clock);
      public Task<IReadOnlyList<TransferEntry>> ProposeAsync(InboxJob job, IReadOnlyList<string> files, string? userHint, CancellationToken ct); }   // auch für „Neu vorschlagen“
  ```
- Festlegungen (Konzept 5.1, 5.7–5.9):
  - Einstellungen werden zu Beginn kopiert (Änderungen gelten ab dem nächsten Lauf). `RunLock` belegt → `Busy`. Protokoll für jeden Lauf.
  - Archiv: Neu-Einlesen im Hintergrund starten; der Lauf benutzt den zuletzt fertigen Stand (gibt es noch keinen, wird einmal vorher eingelesen).
  - Schritt 2–3: `InboxIntake`. Schritt 4 für Einträge `New`: entfällt mit `KiSkipped` und Grund „kein KI-Anbieter“, „Zustimmung fehlt“ (`!PreauthCovers`), „Monatslimit erreicht“ oder „Verbrauchsdatei beschädigt“ (Task 9); die Dateien warten im Transferordner. Text aus `Text\<sha>.txt`, sonst `IDocumentReader` (in der App der isolierte Leser `AppServices.Documents.ReadAsync(path, maxPages, maxChars, imagesIfNoText, ct)`; Fehler kommen als `FsException` → Eintrag bleibt `New` mit Notiz); Seitenbilder nur bei `SendPageImages` (`IPdfTools.RenderPagesPngAsync`, `Naming.MaxPages` Seiten, 150 dpi, längste Seite 1.600 px, je Bild ≤ 3,5 MiB). Senden über `KiService.SendJobAsync(r, job.Id.ToString("N"), job.Route, ct)`, Vorprüfung über `KiService.Check(KiFeature.Inbox, sends, false, jobId, job.Route)`. Eine Anfrage je Dokument, nacheinander; nie auf dem UI-Thread (`IsAvailable` liest Schlüssel). `KiService` bucht Verbrauch auch bei Ablehnung oder unbrauchbarer Antwort, nicht bei Ausnahmen (`KiService.cs:166-187`). Ablehnung oder unbrauchbare Antwort → Eintrag bleibt `New` mit Notiz, Lauf geht weiter; Limit während des Laufs → Rest übersprungen. Vorschlag → `ProposalCheck` → `Proposed` mit `SettingsVersion`.
  - Schritt 5 automatisch nur bei `Filing == AutoSafe` und `PreauthCovers` mit `AutoChanges`: alle `Safe` ohne `NewFolder` über `Filer` (ohne Lernen), eine Rückgängig-Aktion je Lauf.
  - Vorschläge mit anderer `SettingsVersion` bekommen `OldSettings` (nicht mehr vorbelegt, nie automatisch).
  - Fehlertexte von KI-Anbietern ins Protokoll nur über `KiSafeMessage.For(Exception ex, string? secret)` – dafür `KiUi.SafeMessage(Exception ex, string? secret)` (`src/ai.TRI/Services/KiUi.cs:210`, intern) unverändert nach `src/Aitri.Core/Ki/KiSafeMessage.cs` verschieben; `KiUi` ruft es auf.
  - Abschluss: Protokollzeile „Lauf“ mit Tokens und Kosten, `JobStatus` (Pending = New + Proposed + Deferred, Errors = Dateien im Fehlerordner, `Notified = false`, wenn etwas wartet, fehlt oder automatisch abgelegt wurde).

- [ ] **Step 1: Failing tests** (FakePdfTools, FakeKiProvider, Fake-Dokumentleser, FakeClock): `Run_Full_ProposalsLogged_StatusWritten`; `Run_NoPreauth_StopsBeforeStep4_FilesWait`; `Run_NoProvider_Steps2And3Run`; `Run_LimitReached_StopsBeforeStep4`; `Run_LimitReachedMidRun_RestSkipped`; `Run_Auto_OnlySafe_NeverNewFolder_OneUndoAction`; `Run_AutoWithoutAutoPreauth_ProposalsOnly`; `Run_Refusal_EntryStaysNew_Continues`; `Run_LockHeld_Busy`; `Run_SettingsChangedDuringRun_RunUnchanged`; `Run_OldProposals_MarkedOldSettings`; `Run_UsageInLogAndLedger`; `Run_FirstWithoutIndex_BuildsOnce`; `Propose_WithUserHint`; `Run_DocumentReaderFails_EntryStaysNew_Noted`; `Run_ProviderErrorText_LoggedSafely`; `Run_LedgerDamaged_KiSkipped_FilesWait`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün.
- [ ] **Step 5:** Commit „Belegeingang: Lauf mit Benennung und automatischem Ablegen“.

### Task 12: Läufe über Prozesse – Ausführer, Kanal, Zeitplaner, Kommandozeile

**Files:**
- Create: `src/Aitri.Core/Jobs/JobHost.cs`, `JobRunJob.cs`, `JobChannel.cs`, `JobScheduler.cs`, `src/ai.TRI/Headless.cs`, `src/ai.TRI/CommandLineJob.cs`
- Modify: `src/ai.TRI/Program.cs`, `src/ai.TRI/Startup.cs` (`CreateKi` `:100` ist privat, `ResolvePlace`/`CreatePlatform` `:210`/`:214` intern, `Startup.Create` braucht Dispatcher und Workspace `:87-89` → die Teile ohne Oberfläche in eine gemeinsame Methode herausziehen, die Hauptfenster und `HeadlessRuntime` benutzen), `src/Aitri.Core/Ki/KiGate.cs` (Sperre über Prozesse, siehe unten)
- Test: `tests/Aitri.Core.Tests/JobHostTests.cs`, `JobChannelTests.cs`, `JobSchedulerTests.cs`, `tests/ai.TRI.Tests/CommandLineJobTests.cs`

**Interfaces:**
- Consumes: Tasks 2, 3, 11.
- Produces:
  ```csharp
  public sealed class JobHost { public JobHost(JobStore store, IReadOnlyList<IJobRunner> runners);
      public Task<RunResult> RunAsync(string jobName, RunReason reason, CancellationToken ct);   // nacheinander; läuft/wartet derselbe Job schon → dasselbe Ergebnis
      public event Action<string>? Started; public event Action<string, RunResult>? Finished; public bool IsBusy(string jobName); }
  public sealed class JobRunJob : Job { public JobRunJob(JobHost host, string jobName, RunReason reason); public RunResult? Result { get; } }   // „{Job}: Lauf“ in der Warteschlange
  public sealed class JobChannelServer : IDisposable { public JobChannelServer(string pipeName, JobHost host); public void Start(); }
  public static class JobChannelClient {
      public static string PipeName(string settingsDir);   // "ai.TRI-" + 16 hex SHA-256(Benutzername + Einstellungsort)
      public static Task<RunResult?> TryRunAsync(string pipeName, string jobName, RunReason reason, bool wait, CancellationToken ct);   // null = kein Infobereich-Prozess
      public static Task<bool> TryPingAsync(string pipeName, CancellationToken ct); }
  public sealed class JobScheduler { public JobScheduler(JobStore store, IClock clock, JobHost host); public void Tick(); }
  public sealed class HeadlessRuntime { public static HeadlessRuntime Create(string exeDir); public string SettingsDir; public IPlatform Platform; public JobStore Jobs; public JobHost Host; }
  public static class CommandLineJob { public static Task<int> RunAsync(string jobName, HeadlessRuntime rt, TextWriter output, TextWriter error); }
  ```
- Festlegungen (Konzept 5.1 Auslöser, Laufsperre):
  - Pipe mit `PipeOptions.CurrentUserOnly`; je Verbindung eine JSON-Zeile: `{"cmd":"run","job":…,"reason":…,"wait":true|false}` → `{"ok":true,"result":{…}}` (bei `wait` nach Laufende), `{"cmd":"ping"}` → `{"ok":true}`; Zeilen über 64 KB oder unbekannt → `{"ok":false,"error":…}`, Verbindung zu. Verbindungsaufbau höchstens 1 s.
  - `JobScheduler.Tick` (alle 30 s und beim Start): fällige Jobs (`Schedule.IsDue` mit `JobStatus.LastRunUtc`) genau einmal starten; laufende nicht erneut.
  - `HeadlessRuntime.Create`: Einstellungsort und Plattform wie das Hauptfenster, `L.Init`, `KiService` über die herausgezogene `CreateKi`, eigener `IsolatedDocumentReader` (Muster `Startup.cs:78`) und `IsolatedPdfTools`, kein Avalonia.
  - Infobereich- und Fensterprozess benutzen dieselben Zustimmungen: `KiGate.Confirm`/`Revoke` schreiben `ki-consent.json` unter `FileLock` mit erneutem Lesen und atomarem Ersetzen (T10-M4), und `KiGate` liest die Datei vor jeder Prüfung neu ein – immer, nicht nur bei geänderter Änderungszeit: die Datei ist klein, und ein Vergleich über Zeit oder Größe übersähe eine Änderung, die in derselben Zeitspanne hin und zurück ging (A-B-A, T10-M2) (Stand 2 sperrt nicht über Prozesse; `Confirm`/`Revoke` werfen bei Lese- oder Schreibfehlern `IOException`, `KiGate.cs:112-139`).
  - `--job "<Name>"` in `Program.Main` vor Avalonia: `AttachParentConsole`, Job prüfen (fehlt oder ungültig → 2), an den Infobereich-Prozess übergeben (`wait: true`), sonst selbst ausführen (`RunLock` belegt → 3); Ausgabe Zusammenfassung und Protokollpfad; Rückgabewert nach `RunOutcome`. Kein Fenster.

- [ ] **Step 1: Failing tests:** `Scheduler_Missed_RunsOnce`; `Scheduler_DailyAfterSleep_Due`; `Scheduler_RunningJob_NotStartedAgain`; `Host_SameJobTwice_OneRun_BothResults`; `Host_JobsSequential`; `Channel_RunWait_ReturnsResult`; `Channel_NoServer_NullWithin1s`; `Channel_GarbageOrHugeLine_ErrorNoCrash`; `Channel_OtherSettingsDir_OtherPipe`; Review Focus 5: `TwoHosts_SameJob_OneRunsOtherBusy`; `CommandLine_UnknownJob_2`; `CommandLine_EmptyInput_0_LogWritten`; `CommandLine_HandsOverToServer`; Review Focus 5: `Consent_ConfirmedInOtherProcess_SeenWithoutRestart`, `Consent_TwoProcessesConfirm_NoneLost`, `Consent_RevokedAndReconfirmedWithinSameSecond_Seen` (A-B-A); `CommandLine_Exe_Smoke` (gebaute exe aus Temp-Kopie mit `portable.txt`, Rückgabewert 0, kein Fenster).
- [ ] **Step 2–4:** scheitern → umsetzen → grün.
- [ ] **Step 5:** Commit „Jobs: Ausführer, Kanal zwischen Prozessen, Zeitplaner, --job“.

### Task 13: Infobereich-Betrieb

**Files:**
- Create: `src/ai.TRI/Tray/TrayHost.cs`, `src/ai.TRI/Tray/NotificationWindow.axaml(.cs)`, `src/ai.TRI/Assets/Tray/tray-idle.png`, `tray-running.png`, `tray-waiting.png`, `tray-error.png` (als `AvaloniaResource` in `ai.TRI.csproj`; der Ordner `assets/` im Repo wird von keinem Projekt und keinem Skript eingebunden), `src/Aitri.Core/Jobs/AutostartPolicy.cs`
- Modify: `src/ai.TRI/Program.cs` (`--tray`, `--autostart`, `--inbox "<Job>"`), `App.axaml.cs`, `Startup.cs`, `MainWindow.axaml.cs` (Start-Hooks), `SettingsWindow` (Gruppe „Jobs“: „Infobereich beim Anmelden starten“)
- Test: `tests/ai.TRI.Tests/TrayTests.cs`, `StartupJobsTests.cs`, `tests/Aitri.Core.Tests/AutostartPolicyTests.cs`

**Interfaces:**
- Consumes: Tasks 3, 12.
- Produces: `public static class AutostartPolicy { public static bool ShouldExist(bool userWants, IReadOnlyList<JobDefinition> jobs); public static void Apply(ISystemIntegration s, string settingsDir, string exePath, bool shouldExist); }`
- Festlegungen (Konzept 5.1):
  - `--tray`: eine Instanz je Einstellungsort über `FileLock.TryAcquire(<Einstellungsort>\tray)` → `tray.lock` (zweiter Start endet sofort mit 0); kein Hauptfenster, `ShutdownMode.OnExplicitShutdown`; startet `JobChannelServer`, `JobHost`, `JobScheduler`; mit `--autostart` zusätzlich alle Jobs mit `AtLogon`.
  - Symbol (Avalonia `TrayIcon`): ruhend / läuft / Belege warten / Fehler, Tooltip mit der letzten Zusammenfassung; Menü „Jetzt abarbeiten“ (Untermenü je Job, wenn mehrere), „Belegeingang öffnen“, „Beenden“.
  - Meldung nach einem Lauf mit Wartendem, Fehlern, automatisch Abgelegtem oder übersprungenem Schritt 4: eigenes kleines Fenster unten rechts im Arbeitsbereich, stiehlt keinen Fokus, 15 s sichtbar; Texte z. B. „{Job}: 3 Belege warten auf Freigabe, 1 Fehler“, „{Job}: 2 Belege automatisch abgelegt“, „{Job}: Zustimmung fehlt – Belege warten im Transferordner“, „{Job}: Monatslimit erreicht – Belege warten im Transferordner“. Klick → `ai.TRI.exe --inbox "<Job>"`; danach `Notified = true`.
  - Hauptfenster-Start: Jobs mit `RunOnAppStart` an den Infobereich übergeben, sonst als `JobRunJob` in die Warteschlange; ohne Infobereich-Prozess Jobs mit `Notified == false` als dieselbe Meldung zeigen; `OriginalsToDelete` nicht leer → Rückfrage „{n} Originale älter als {d} Tage endgültig löschen?“ (Standard Nein). `--inbox` öffnet das Belegeingang-Fenster (Task 15).
  - Autostart-Eintrag nur, wenn der Nutzer es will **und** ein Job einen Zeitplan hat; geprüft beim Speichern der Einstellungen und jedes Jobs. Liegt die exe auf einem Netzlaufwerk oder Wechseldatenträger, sagt der Schalter es beim Einschalten und empfiehlt einen lokalen Programmordner.

- [ ] **Step 1: Failing tests:** `Tray_SecondInstance_ExitsImmediately`; `Tray_IconFollowsHostState`; `Tray_MenuRunNow_StartsRun`; `Notification_TextAndNotifiedSet`; `Notification_Click_StartsInboxProcess` (Fake-Starter); `MainStart_RunOnAppStart_HandsToTrayOrQueues`; `MainStart_NoTray_ShowsPendingNotice`; `MainStart_OriginalsToDelete_AsksDefaultNo`; `Autostart_OnlyWithScheduledJob_RemovedOtherwise`; `Autostart_ExeOnNetwork_ShowsHint`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün; `tools\lang.ps1`.
- [ ] **Step 5:** Commit „Oberfläche: Infobereich-Betrieb mit Meldungen und Autostart“.

### Task 14: Job-Fenster, Vorautorisierung, Absenderliste, Gelerntes

**Files:**
- Create: `src/ai.TRI/Inbox/JobWindow.axaml(.cs)`, `PreauthDialog.axaml(.cs)`, `SenderSeedDialog.axaml(.cs)`, `LearnedWindow.axaml(.cs)`, `src/Aitri.Core/Inbox/JobChanges.cs`
- Modify: `src/ai.TRI/Dialogs/SenderListDialog.axaml(.cs)` (Zusammenführen, „Aus dem Archiv …“), `src/Aitri.Core/Commands/IUiHost.cs` (+ `Task<InboxJob?> EditJobAsync(InboxJob? job)`), `src/ai.TRI/UiHost.cs` (Teilklasse; dazu `UiHost.Ki.cs`, `UiHost.Settings.cs`), beide `FakeUiHost` (`tests/Aitri.Core.Tests`, `tests/ai.TRI.Tests`), `src/Aitri.Core/Ki/KiGate.cs` (+ `RevokeAllJobs(KiFeature f)`), `src/ai.TRI/Dialogs/SettingsWindow.Ki.cs` bzw. `UiHost.Ki.cs` (Zieländerung, siehe unten)
- Test: `tests/ai.TRI.Tests/JobWindowTests.cs`, `tests/Aitri.Core.Tests/JobChangesTests.cs`

**Interfaces:**
- Consumes: Tasks 2, 3, 8, 9, 13.
- Produces: `public sealed record JobChange(string Message, string? OldDir, string? NewDir); public static class JobChanges { public static IReadOnlyList<JobChange> Describe(InboxJob? before, InboxJob after, IFileSystem fs, KiSettings ki); }` (Folgen nach Konzept 5.1 für die Meldung beim Speichern; `OldDir` gesetzt = Ordner mit Dateien, Frage „verschieben / liegen lassen“).
- Festlegungen (Konzept 5.1, 5.6, 5.8, 5.9; Hauptkonzept 5.6):
  - Ein Fenster zum Einrichten und Ändern mit allen Einstellungen der Tabelle 5.1 (Ordner per Auswahl, Zeitplan, Texterkennung, Vorlage mit Bausteinknöpfen und Live-Beispiel aus den ersten Archivnamen, Hinweise, Höchstlängen, Anbieter/Modell, „Was die KI bekommt“, Ablegen, Grenzen, Beispielzahl, eigene Absenderliste oder die eines anderen Jobs, Name). Box „Was gesendet wird“ dauerhaft sichtbar (`InboxPrivacy`).
  - Speichern prüft: Pflichtfelder (Eingang, Archivwurzel), Ordner verschieden und nicht ineinander (außer den Vorgabe-Unterordnern im Eingang), Archivwurzel nicht im Eingang und umgekehrt, Laufwerksbuchstaben von Netzlaufwerken → `ToUncPath`, Name (`JobStore.Validate`). Danach Meldung mit den Folgen (`JobChanges`); Ordner mit Dateien → „verschieben“ (MoveJob über die Warteschlange) oder „liegen lassen“ (`Legacy`); neue Archivwurzel → Neu-Einlesen im Hintergrund.
  - **Vorautorisierung:** Einschalten von Zeitplan, „Beim Öffnen prüfen“ oder automatischem Ablegen sowie jede Änderung mit `!PreauthCovers` bei solchen Schaltern öffnet `PreauthDialog`: „Was gesendet wird“, bei Automatik zusätzlich „Was ohne Rückfrage geändert wird: Sicher erkannte Belege werden umbenannt und in vorhandene Archivordner verschoben – rückgängig machbar und im Protokoll. Neue Ordner werden nie automatisch angelegt.“, Pflicht-Kästchen „Ich erlaube das für diesen Job“; Bestätigen setzt `Preauth` und `KiGate.Confirm(new KiConsent(KiFeature.Inbox, provider, sends, now, job.Id.ToString("N")))`; Abbrechen lässt die Schalter aus. „Erlaubnis entziehen“ → `Preauth = null`, `KiGate.Revoke`, Zeitplan und Automatik aus. Derselbe Dialog (nur Senden) erscheint beim ersten „Jetzt abarbeiten“ ohne Zustimmung. `Preauth` wird erst gesetzt und gespeichert, wenn `Confirm` geklappt hat (`IOException` → Meldung, Schalter bleiben aus). Den Text liefert `KiService.DescribeSend(KiFeature.Inbox, sends, job.Route)`.
  - Hat die wirksame Route „Jedes Mal fragen“, sagt das Job-Fenster dauerhaft: „Mit ‚Jedes Mal fragen‘ kann dieser Job nicht ohne Fenster laufen – Zeitplan und automatisches Ablegen sind deshalb aus.“ und lässt diese Schalter nicht einschalten (Festlegung R23 aus Stand 2).
  - Ändert sich bei einem KI-Anbieter Art, Adresse oder „lokal“, entzieht Stand 2 bisher nur die Fenster-Zustimmungen (`SettingsWindow.Ki.cs:308-312` → `UiHost.Ki.cs:255`). Ergänzen: zusätzlich `KiGate.RevokeAllJobs(KiFeature.Inbox)` und bei allen Jobs, deren wirksame Route diesen Anbieter benutzt, `Preauth = null`, Zeitplan und Automatik aus, Meldung mit den betroffenen Jobnamen. (Seit Task 9 gilt eine Zustimmung ohnehin nur für ihr Ziel; das Zurücknehmen hier räumt auf und sagt es dem Nutzer.)
  - Neuer Job: nach dem Speichern Archiv einlesen (Fortschritt, abbrechbar), dann Absender-Erstbefüllung anbieten (`SenderSeedDialog`: Gruppen mit Häufigkeit, Kurzform wählen oder eintippen; im Archiv wird nichts umbenannt). Absenderliste: hinzufügen, ändern, zusammenführen (`RenameShort`), löschen, Import/Export. Fenster „Gelernt“: Datum, KI-Vorschlag → Endgültig, Korrektur ja/nein; Entf löscht einzeln.

- [ ] **Step 1: Failing tests:** `NewJob_RequiredFields`; `NestedFolders_Rejected`; `MappedDrive_SavedAsUnc`; `EverySettingEditableLater_RoundTrip` (jedes Feld ändern, speichern, neu laden); `ScheduleOn_RequiresPreauth_CancelKeepsOff`; `ImagesOn_AfterPreauth_ReconfirmRequired`; `Revoke_TurnsOffScheduleAndAuto`; `FolderChangedWithFiles_MoveOrKeep_KeepSetsLegacy`; `ArchiveRootChanged_Reindex_LearnedKept`; `SaveMessage_ListsConsequences` (Kerntest über `JobChanges`); `SenderSeed_ChooseShort_Applied`; `SenderList_Merge`; `Learned_DeleteSingle`; `PrivacyBox_LocalProvider`; `AskEveryTimeRoute_HintShown_ScheduleAndAutoLocked`; `PreauthConfirmFails_SwitchesStayOff`; `ProviderTargetChanged_JobConsentsRevoked_PreauthCleared`; `AllDialogs_KeyboardOnly`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün; `tools\lang.ps1`.
- [ ] **Step 5:** Commit „Oberfläche: Job-Fenster mit Vorautorisierung, Absenderliste und Gelerntem“.

### Task 15: Vorschlagsliste (Belegeingang-Fenster) und Befehle

**Files:**
- Create: `src/ai.TRI/Inbox/InboxWindow.axaml(.cs)`, `FolderPickDialog.axaml(.cs)`, `src/Aitri.Core/Commands/InboxCommands.cs`
- Modify: `src/Aitri.Core/Commands/IUiHost.cs` (+ `Task OpenInboxAsync(string? jobName)`), `AppServices.cs` (+ `JobStore? Jobs`, `JobHost? Host`, `IPdfTools? Pdf`), `src/ai.TRI/UiHost.cs`, beide `FakeUiHost`, `AppRuntime.cs`; Rücknahme: `src/Aitri.Core/Undo/UndoPlanner.cs` (`Check(IPlatform p, UndoAction a, CancellationToken ct)`, Abbruch auch im Baumdurchlauf von `TreeStamp`), `src/Aitri.Core/Commands/UndoCommands.cs`
- Test: `tests/ai.TRI.Tests/InboxWindowTests.cs`, `tests/Aitri.Core.Tests/InboxCommandsTests.cs`, `tests/ai.TRI.Tests/UndoUiTests.cs`

**Interfaces:**
- Consumes: Tasks 7–14; Stand 2: `ExternalTools.ViewerFor`, `IShell.OpenWith/OpenWithDefault`, `PickList`.
- Festlegungen (Konzept 5.8, 5.9):
  - Befehle (Palette; das Hauptfenster hat kein Menü): `inbox.open` „Belegeingang öffnen“, `inbox.runNow` „Belegeingang: jetzt abarbeiten“ (`ModifiesFiles`), `inbox.newJob` „Belegeingang: neuer Job …“, `inbox.editJob` „Belegeingang: Job bearbeiten …“; bei mehreren Jobs zuerst Auswahl. „Jetzt abarbeiten“ übergibt an den Infobereich-Prozess oder stellt einen `JobRunJob` in die Warteschlange.
  - Fenster: Kopf mit Job-Auswahl, „Jetzt abarbeiten“ (F9), „Job …“; Liste virtualisiert mit Kästchen, Scan-Name, Vorschlag Name (F2; ohne Vorschlag leer zum Benennen von Hand, Absender-Kurzformen als Vorschläge beim Tippen), Ziel (Strg+O → `FolderPickDialog`: Ordner unter der Wurzel aus dem Index ohne ausgeschlossene, Filter durch Lostippen, „Neuer Ordner …“ als ★-Vorschlag), Zustand ✔/⚠, Markierungen unter der Zeile, Begründung unten.
  - Tasten: Leertaste an/ab, Strg+A alle sicheren, F3 PDF ansehen (Betrachterregel, sonst Standardprogramm), Strg+Enter Freigeben (n), Strg+R Neu vorschlagen (mit optionalem Hinweis), Strg+L Im Transfer lassen (`Deferred`: nicht vorbelegt, nie automatisch), Entf In den Papierkorb (Rückfrage; ohne Papierkorb „Endgültig löschen“, Standard Nein), Strg+E Bereich „Fehler“, Esc schließt.
  - Vorbelegt sind Zeilen mit `Safe` ohne `OldSettings`. Von Hand geänderte Zeilen werden lokal neu geprüft (`ProposalCheck.Recheck`, ohne KI), zeigen ⚠ mit ihren Marken und werden angekreuzt, solange sie nicht `Invalid` sind. Ohne KI-Anbieter geht alles außer „Neu vorschlagen“ (Grundregel 1).
  - Freigeben → `FilingJob` (mit Lernen) in die Warteschlange; Rückgängig über Strg+Z im Hauptfenster.
  - Befehle laufen über `CommandRunner` (2.1): ohne eingerichteten Job meldet `inbox.runNow`/`inbox.open` „Noch kein Belegeingang eingerichtet – mit „Belegeingang: neuer Job …“ anlegen.“ Suchwörter (`Keywords`): „belege scans eingang posteingang texterkennung ocr ablegen archiv“ (englisch entsprechend).
  - **Rücknahme bei großen Ordnern** (aus Stand 2 geparkt; der Belegeingang legt in Archive auf NAS ab): Die Vorprüfung bekommt ein `CancellationToken` bis in den Baumdurchlauf; dauert sie länger als 300 ms, zeigt die Oberfläche einen Wartehinweis mit „Abbrechen“ (Esc). Ein zweites Strg+Z, während eine Vorprüfung oder Rückfrage läuft, startet keine zweite (Hinweis „Rückgängig wird schon geprüft“). Nach der Rückfrage prüft `UndoJob` wie bisher erneut, bevor es etwas bewegt.
  - Bereich „Fehler“: Dateien mit Grund aus der `.txt`; „Erneut versuchen“ legt sie in den Eingang zurück (bei Grund „bereits verarbeitet“ nur nach Rückfrage, dann `ProcessedList.Remove`), „Ansehen“, „In den Papierkorb“.
  - Liste aktualisiert sich live: `IShell.Watch` auf Transfer- und Fehlerordner und `Transfer.json`, gedrosselt 300 ms (Infobereich-Lauf und Fenster gleichzeitig).

- [ ] **Step 1: Failing tests:** `Open_ListsEntries_SafePreselected_OldSettingsNot`; `EditName_Rechecked`; `PickFolder_FilterAndNewFolderStar`; `Approve_EnqueuesFilingJob_UndoAvailable`; `Repropose_WithHint_InRequest`; `Defer_NotPreselected`; `Delete_NoRecycleBin_AsksPermanent_DefaultNo`; `Errors_RetryMovesBackToInput`; `NoKi_ManualNamingAndFiling`; `F3_UsesViewerRule`; `Palette_InboxCommands_PickJobWhenSeveral`; `RunNow_HandsToTrayOrQueues`; `LiveUpdate_EntryAddedByOtherProcess`; `KeyboardOnly`; `RunNow_NoJob_ShowsReason`; `Palette_FindsInboxByKeyword` („Scans“); `Undo_SlowPrecheck_BusyHint_EscCancels_NothingMoved`; `Undo_CtrlZTwice_OnePrecheck`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün; `tools\lang.ps1`.
- [ ] **Step 5:** Commit „Oberfläche: Belegeingang-Fenster mit Vorschlagsliste“.

### Task 16: Abschluss Stand 3 – Sprachen, Anleitung, Prüfliste, Paket 0.3.0

**Files:**
- Modify: `src/Aitri.Core/lang/*.txt`, `README.md` (Belegeingang: Einrichten, Ablauf, Vorschlagsliste, Infobereich und Autostart, `--job` mit Rückgabewerten, Datenschutz und Kosten, Tesseract; abgeschottete Hilfsprozesse mit dem Restrisiko aus Task 6a; beschädigte Verbrauchsdatei `.defekt-…` prüfen und löschen; Zustimmungen gelten nur für das Ziel des Anbieters), `THIRD-PARTY-NOTICES.md`, `Directory.Build.props` (`0.3.0`), `tests/ai.TRI.Tests/ShotTests.cs` (Belegeingang-Fenster, Job-Fenster, Vorautorisierung, Meldung), `tools/shots.ps1` (feste Liste `$views`, `:11`: die neuen Ansichten eintragen)
- Create: `docs/Pruefliste-Stand-3.md`

- [ ] **Step 1:** `tools\lang.ps1` → keine offenen Nummern; englische Texte vollständig.
- [ ] **Step 2:** `docs/Pruefliste-Stand-3.md` für den Autor: Job mit eigenem Scanner und Archiv einrichten (Absender-Erstbefüllung, Hinweise); **zehn eigene Scans** – Namen mit der eigenen Benennung vergleichen, Treffer bei Ordnern notieren; gedrehte und schiefe Seite; PDF aus E-Mail mit Text, mit Rechteschutz, signiert, ZUGFeRD-Rechnung (angenommen, als „E-Rechnung“ markiert, nach dem Ablegen byte-gleich mit der XML), mit Kennwort; Scanner schreibt gerade (große Datei während des Laufs); Freigabe, Korrektur, Rückgängig einer Freigabe und eines automatischen Laufs; automatischer Modus mit Vorautorisierung; Infobereich mit Autostart nach Neuanmeldung, Nachholen nach Ruhezustand, Meldung und Klick; `--job` mit Rückgabewert; Eingang auf Netzlaufwerk (UNC), Archiv auf NAS (Kopieren + Prüfen + Löschen), OneDrive-Platzhalter am Ziel; Monatslimit; lokales Modell (Ollama, „bleibt im eigenen Rechner bzw. Netz“); ohne Netz und ohne Schlüssel (Schritte 2–3 laufen); Rückgängig einer Ablage auf das NAS in einen neuen Ordner (dauert länger als 2 s); im Task-Manager (Spalte „Integritätsstufe“) laufen `aitri-pdftool`, `aitri-docreader` und `tesseract` auf „Niedrig“.
- [ ] **Step 3:** `tools\test.ps1` zweimal grün; `tools\shots.ps1` → Bilder ansehen (hell/dunkel, de/en).
- [ ] **Step 4:** Version 0.3.0; `build.cmd release` aus sauberem Stand → Zip mit `tools\tesseract`, SHA-256, Inhalts-, Lizenz- und Datenschutzprüfung grün; `--selftest start` und `--selftest perf` aus dem Zip; `ai.TRI.exe --job` mit einem Test-Job aus dem Zip.
- [ ] **Step 5:** Commit „Stand 3: Sprachen, Anleitung, Prüfliste, Paket 0.3.0“. Push, Pull Request und Release **erst nach OK des Users**.
