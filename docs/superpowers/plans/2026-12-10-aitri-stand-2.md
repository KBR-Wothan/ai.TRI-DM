# ai.TRI DATAmanager – Stand 2 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Stand 2 (Version 0.2.0) ergänzt den Commander aus Stand 1 um Rückgängig mit Verlauf, Mehrfach-Umbenennen, Betrachter, Schnellansicht, externe Betrachter und Editoren sowie die KI-Grundlage mit vier Funktionen (Befehlspalette in Alltagssprache, Muster aus Sprache, Umbenennen nach Beispiel, Namen aus dem Inhalt) – so gebaut, dass der Belegeingang (Stand 3) darauf aufsetzen kann.

**Architecture:** Neue Kernbausteine in `Aitri.Core` (Rückgängig-Journal, Umbenennen-Vorlagen, Textseiten des Betrachters, KI-Abstraktion mit Zustimmung, Verbrauch und Benennung) bleiben ohne Oberfläche und Netz testbar. Zwei neue Projekte kapseln Fremdbibliotheken: `Aitri.Ki` (Anbieter: Anthropic über das offizielle SDK, OpenAI-kompatibel über HTTP, auch lokal) und `Aitri.Documents` (Text aus PDF/Office, PDF-Seiten als Bild). Die Oberfläche bekommt Betrachterfenster, Schnellansicht, Mehrfach-Umbenennen, Verlauf, KI-Einstellungen und Zustimmungsdialog – alles über `IUiHost` und das Befehlsmodell.

**Tech Stack:** .NET 10, Avalonia 12.2.1 (wie Stand 1), xunit.v3, `Anthropic` 13.19.0 (offizielles C#-SDK, MIT), `UglyToad.PdfPig` (Apache-2.0), `PDFtoImage` (MIT, nutzt PDFium BSD-3/Apache-2.0 und das schon ausgelieferte SkiaSharp), `DocumentFormat.OpenXml` (MIT), DPAPI über `System.Security.Cryptography.ProtectedData` (nur in `Aitri.Platform.Windows`).

**Spec:** `docs/superpowers/specs/2026-12-09-dateimanager-design.md` (Abschnitte 5.4 Rückgängig/Mehrfach-Umbenennen, 5.5 Betrachter/Schnellansicht/extern/F4, 5.7a KI-Grundlage und Funktionen des Stands 2, 5.8, 5.10) und die **Anforderungen an Stand 2** aus `docs/superpowers/specs/2026-12-10-belegeingang-design.md` Abschnitt 3 und 5.5/5.6/5.9.

## Global Constraints

- Name/Version: „ai.TRI DATAmanager“, technisch `ai.TRI`; Version `0.2.0` (einzige Quelle `<Version>` in `Directory.Build.props`). Namensraum `Aitri`.
- Alle Regeln aus Stand 1 gelten weiter: kein P/Invoke/keine Registry in `Aitri.Core`, `Aitri.Ki`, `Aitri.Documents` und `ai.TRI`; kein festes `\`; keine Dateisystem- oder Netzaufrufe auf dem UI-Thread oder in Dispatcher-Aktionen (R10); jede Funktion ist ein Befehl mit Taste oder Paletteneintrag; Fenster und Dialoge vollständig per Tastatur; keine Platzhalter für Spätere Stände; Bildschirmfotos nur kopflos.
- Neue Tasten (Commander / Mac-tauglich, aus Konzept 5.3): Ansehen F3 / Cmd+Y; eingebauter Betrachter Umschalt+F3 / Cmd+Umschalt+Y; Bearbeiten F4 / Cmd+E; Schnellansicht Strg+Q / Cmd+Alt+Y; Mehrfach-Umbenennen Strg+M / Cmd+Umschalt+R; Rückgängig Strg+Z / Cmd+Z. Strg+1–3 bzw. Cmd+1–3 bleiben reserviert.
- **KI-Grundregeln (Konzept 5.7a, verbindlich):** 1 ohne KI voll nutzbar (KI-Befehle fehlen bzw. sagen, was fehlt); 2 erst Vorschau, dann Ausführen, über die Warteschlange, rückgängig machbar, einzelne Einträge abwähl-/änderbar; 3 vor dem ersten Senden je Funktion (und auf Wunsch jedes Mal) zeigen, welche Datenarten an welchen Anbieter gehen, abschaltbar je Funktion, nur das Nötigste senden (keine vollständigen Pfade, wo Namen reichen), lokale Modelle als „verlässt den Rechner nicht“ kennzeichnen; 4 Anbieter Anthropic, OpenAI-kompatibel, lokal, je Funktion wählbar; 5 Verbrauch je Monat (Anfragen, Tokens, geschätzte Kosten je Anbieter), optionales Monatslimit mit Rückfrage; 6 Schlüssel nie im Klartext auf der Platte, nie in exportierten Einstellungen; 7 nichts still senden; 8 Vorautorisierung durch Jobs (hier nur die Grundlage dafür, Jobs kommen mit Stand 3).
- **Anforderungen des Belegeingangs (Belegeingang-Konzept 3):** strukturierte Antwort mit festem JSON-Schema und Seitenbilder als Eingabe; Zustimmung je Job speicherbar für Läufe ohne Fenster (ohne gespeicherte Zustimmung kein Senden); Verbrauch und Monatslimit über Prozesse hinweg in einem Zähler mit Dateisperre; Rückgängig-Verlauf mit zusammengesetzten Aktionen, von mehreren Prozessen gemeinsam beschrieben; „Namen aus dem Inhalt“ und Belegeingang benutzen dieselbe Benennung (Vorlage mit Bausteinen, Absenderliste, Hinweise).
- Claude-Anbindung: offizielles SDK `Anthropic` 13.19.0, Beta-Messages-Endpunkt mit `Betas = ["server-side-fallback-2026-07-01"]` und `fallbacks: "default"` (Ablehnungen werden serverseitig umgeleitet); Standardmodell aller Funktionen `claude-opus-5-5` (im Programm je Funktion änderbar); `thinking` weglassen (adaptiv); Aufwand (`effort`) je Funktion: Palette, Muster, Beispiel `low`, Namen aus dem Inhalt `medium`; strukturierte Antworten über `OutputConfig.Format = JsonOutputFormat`; kein Assistant-Prefill; `max_tokens` 16000 (nicht streamend); `stop_reason == "refusal"` als eigene Meldung mit Kategorie.
- Preisvorgaben (USD je 1 Mio. Tokens, Stand 2026-11, in `ki.json` änderbar): `claude-opus-5-5` 4/20, `claude-sonnet-5-5` 2/10, `claude-haiku-5-5` 0,10/0,50, `claude-fable-5-2` 8/40; andere Modelle ohne Preis → nur Tokens anzeigen.
- Neue Dateien im Einstellungsort (neben `settings.json`): `undo.jsonl`, `ki.json`, `ki-usage-<jjjj-MM>.json`, `ki-consent.json`, `secrets.dat` (DPAPI, nie exportiert, nie ins Repository), `rename-templates.json`, `naming.json`. Gemeinsam von mehreren Prozessen geschriebene Dateien (`undo.jsonl`, `ki-usage-*.json`) nur unter einer Sperrdatei `<name>.lock` (FileShare.None, Wiederholung bis 2 s).
- Lizenzen: nur MIT/BSD/Apache; jede ausgelieferte Bibliothek in `THIRD-PARTY-NOTICES.md` (die Release-Prüfung bricht sonst ab).
- Arbeiten im Worktree `%USERPROFILE%\aitri-worktrees\stand-2` (Zweig `stand-2` von `main`), git mit `GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0=safe.directory GIT_CONFIG_VALUE_0=*`; Commits mit `git commit -F`, Schlusszeile `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`; kein Push, keine Release ohne OK des Users. Tests über `tools\test.ps1`; keine echten KI-Anfragen in Tests.

## Review Focus

1. **Rückgängig nach fremder Änderung** (Datei seither bearbeitet, umbenannt, gelöscht oder Zielname belegt): nichts wird zurückgenommen, klarer Hinweis, keine Teilrücknahme → Test in Task 4.
2. **Mehrfach-Umbenennen mit Tausch und Ringen** (a→b, b→a; a→b→c→a; nur Groß-/Kleinschreibung): korrekt über Zwischennamen, bei Abbruch/Fehler kein verlorener Name, Rückgängig stellt alles her → Test in Task 5.
3. **Unbrauchbare KI-Antworten** (Pfadtrenner, `..`, doppelte Zielnamen, reservierte Namen, zu lang, leeres JSON, Ablehnung): markiert, nie still ausgeführt → Tests in Tasks 13, 14, 16.
4. **Betrachter mit riesiger, binärer oder gesperrter Datei** (> 1 GB, ohne Zeilenumbrüche, gesperrt): kein Einfrieren, Speicher begrenzt, klare Meldung → Test in Task 7.
5. **Zwei Prozesse schreiben gleichzeitig** Rückgängig-Journal und Verbrauchszähler: keine verlorenen oder kaputten Einträge → Tests in Tasks 1 und 10.

---

### Task 1: Rückgängig-Journal (Kern)

**Files:**
- Create: `src/Aitri.Core/Undo/UndoAction.cs`, `src/Aitri.Core/Undo/UndoJournal.cs`, `src/Aitri.Core/Undo/FileStamp.cs`, `src/Aitri.Core/Settings/FileLock.cs`
- Test: `tests/Aitri.Core.Tests/UndoJournalTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public sealed record FileStamp(long Size, DateTime ModifiedUtc, bool IsDir);   // aus FileEntry; Vergleich: Größe gleich, Zeit ±2 s
  public enum UndoStepKind { Renamed, Moved, Copied, Created, Recycled }
  public sealed record UndoStep(UndoStepKind Kind, string From, string To, FileStamp? Stamp, DateTime? RecycledUtc = null);
  // Renamed/Moved: From→To (Rücknahme To→From); Copied/Created: To = angelegter Eintrag (Rücknahme: in den Papierkorb);
  // Recycled: From = Originalpfad (Rücknahme: aus dem Papierkorb an From)
  public sealed record UndoAction(Guid Id, DateTime TimeUtc, string Title, string Origin, IReadOnlyList<UndoStep> Steps);
  public sealed class UndoJournal {
      public UndoJournal(string dir);                     // Datei <dir>/undo.jsonl
      public void Append(UndoAction a);                   // unter FileLock, eine JSON-Zeile
      public void MarkUndone(Guid id);                    // Zeile {"undone":"<id>"}
      public IReadOnlyList<(UndoAction Action, bool Undone)> Recent(int max = 100);   // neueste zuerst; liest neu von der Platte
      public UndoAction? LatestOpen();                    // neueste nicht zurückgenommene
  }
  public static class FileLock { public static IDisposable Acquire(string path, TimeSpan timeout); }   // <path>.lock, FileShare.None, Wiederholung alle 25 ms; Timeout → IOException
  ```
- Festlegungen: Leere Aktionen (keine Schritte) werden nicht geschrieben. Ab 1.000 Zeilen wird beim nächsten Append unter der Sperre auf die letzten 200 Aktionen gekürzt (atomar: `.tmp` + Ersetzen). Defekte Zeilen werden übersprungen, nie gelöscht. `Origin` z. B. „Benutzer“, später Jobname.

- [ ] **Step 1: Failing tests:** `Append_Recent_NewestFirst_MaxRespected`; `MarkUndone_ExcludedFromLatestOpen`; `EmptyAction_NotWritten`; `Survives_NewInstance` (zweite `UndoJournal`-Instanz liest dieselben Aktionen); `CorruptLine_Skipped_OthersRead`; `Compaction_KeepsLast200_Atomic`; Review Focus 5: `TwoWriters_Parallel_NoLostOrBrokenLines` (zwei Instanzen auf demselben Ordner, je 500 Appends parallel → genau 1.000 lesbare Aktionen); `FileLock_Timeout_Throws`.
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen (System.Text.Json, eine Zeile je Aktion, UTF-8 ohne BOM).
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Kern: Rückgängig-Journal“.

### Task 2: Plattform – Papierkorb zurückholen, geschützte Schlüssel, Programme starten

**Files:**
- Modify: `src/Aitri.Core/Platform/IShell.cs`, `src/Aitri.Core/Platform/IPlatform.cs`, `src/Aitri.Platform.Windows/WinRecycleBin.cs`, `src/Aitri.Platform.Windows/WinShell.cs`, `src/Aitri.Platform.Windows/WindowsPlatform.cs`
- Create: `src/Aitri.Core/Platform/ISecretStore.cs`, `src/Aitri.Platform.Windows/WinSecretStore.cs`
- Test: `tests/Aitri.Platform.Windows.Tests/RestoreTests.cs`, `SecretStoreTests.cs`, Anpassung der Fakes in `tests/*`

**Interfaces:**
- Produces:
  ```csharp
  // IShell zusätzlich:
  RecycleFailure? RestoreFromRecycleBin(string originalPath, DateTime recycledAfterUtc);   // null = zurückgeholt; Treffer = Element mit diesem Originalpfad, gelöscht nach recycledAfterUtc−5 s, das jüngste
  void OpenWith(string program, string arguments, string workingDir);   // externer Betrachter/Editor; kein Shell-Fenster sichtbar außer dem Programm
  void EditWithDefault(string path);    // Verb "edit", sonst wie OpenWithDefault
  // neu:
  public interface ISecretStore { string? Get(string name); void Set(string name, string? value); }   // value null = löschen
  // IPlatform zusätzlich: ISecretStore Secrets { get; }  (WinSecretStore(string settingsDir): Datei secrets.dat, DPAPI CurrentUser)
  ```
- Festlegungen: Zurückholen über die Shell (Papierkorb-Ordner aufzählen, Originalort und Löschzeit lesen, Element per IFileOperation an den Originalort verschieben); belegter Originalpfad → `RecycleFailure(AlreadyExists)`, nichts überschrieben. `secrets.dat` liegt im Einstellungsort, wird nie mit Einstellungen exportiert. `OpenWith` ersetzt `%1` in `arguments` durch den in Anführungszeichen gesetzten Pfad; fehlt `%1`, wird der Pfad angehängt.

- [ ] **Step 1: Failing tests:** `Restore_RecycledFile_BackAtOriginalPath` (Datei `aitri-test-<guid>.txt` recyceln, zurückholen, Inhalt gleich); `Restore_OriginalPathOccupied_Fails_NothingOverwritten`; `Restore_Unknown_ReturnsNotFound`; `Secrets_SetGet_RoundTrip_FileNotPlaintext` (Datei enthält den Wert nicht); `Secrets_SetNull_Removes`; `Secrets_OtherUserScopeUnreadable_ReturnsNull` (kaputte Datei → null, keine Ausnahme); `OpenWith_ArgumentBuilding` (reiner Helfer, keine Fenster: `%1` → `"C:\a b\x.pdf"`, ohne `%1` angehängt).
- [ ] **Step 2–4:** scheitern → umsetzen → grün (Fakes in allen Testprojekten um die neuen Mitglieder ergänzen).
- [ ] **Step 5:** Commit „Plattform: Papierkorb zurückholen, geschützte Schlüssel, externe Programme“.

### Task 3: Rückgängig aufzeichnen in allen Dateioperationen

**Files:**
- Modify: `src/Aitri.Core/Operations/FileOps.cs`, `CopyJob.cs`, `MoveJob.cs`, `DeleteJob.cs`, `FileCopier.cs` (nur Rückmeldung der fertigen Ziele), `CopyRequest.cs`, `src/Aitri.Core/Commands/AppServices.cs`, `src/Aitri.Core/Commands/FileCommands.cs`, `src/ai.TRI/UiHost.cs` (Umbenennen in der Liste)
- Create: `src/Aitri.Core/Undo/UndoRecorder.cs`
- Test: `tests/Aitri.Core.Tests/UndoRecordingTests.cs`

**Interfaces:**
- Consumes: `UndoJournal`, `UndoAction`, `UndoStep`, `FileStamp` (Task 1).
- Produces:
  ```csharp
  public sealed class UndoRecorder {   // sammelt Schritte eines Vorgangs, schreibt am Ende eine zusammengesetzte Aktion
      public UndoRecorder(UndoJournal? journal, string title, string origin);
      public void Add(UndoStep s);      // threadsicher
      public void Commit();              // schreibt, wenn Schritte vorhanden; idempotent
  }
  // AppServices zusätzlich: public UndoJournal? Undo;
  // CopyRequest zusätzlich: bool RecordUndo = true   (Rücknahme-Jobs setzen false)
  // FileOps.Rename/CreateFolder/CreateFile: neue Überladungen mit UndoJournal? journal (null = nichts aufzeichnen)
  ```
- Festlegungen: Ein Job = eine Aktion (Titel = Job-Titel), auch bei Abbruch die bis dahin erledigten Schritte. Kopieren: je fertiger Zieldatei/angelegtem Ordner `Copied` (Stempel des Ziels); ein **überschriebenes** Ziel wird nicht aufgezeichnet und die Aktion trägt die Notiz „Überschreiben lässt sich nicht rückgängig machen“ (Titelzusatz). Verschieben: je oberstem verschobenem Eintrag `Moved` (bei Zusammenführen je Datei). Papierkorb: je Pfad `Recycled` mit Zeitpunkt vor dem Aufruf. Endgültiges Löschen: nichts. Umbenennen in der Liste, neuer Ordner, neue Datei: je eine Aktion.

- [ ] **Step 1: Failing tests:** `Rename_RecordsRenamed`; `CreateFolder_RecordsCreated`; `CopyJob_RecordsEachTarget_OneAction`; `CopyJob_Overwritten_NotRecorded_TitleNote`; `MoveJob_SameVolume_RecordsMoved`; `MoveJob_CrossVolume_RecordsMovedPerFile`; `DeleteJob_Recycle_RecordsRecycledWithTime`; `DeleteJob_Permanent_RecordsNothing`; `CancelledJob_RecordsDoneStepsOnly`; `RecordUndoFalse_RecordsNothing`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün.
- [ ] **Step 5:** Commit „Rückgängig: Aufzeichnung in allen Dateioperationen“.

### Task 4: Rückgängig ausführen – Vorprüfung, Auftrag, Befehle, Verlauf

**Files:**
- Create: `src/Aitri.Core/Undo/UndoPlanner.cs`, `src/Aitri.Core/Operations/UndoJob.cs`, `src/Aitri.Core/Commands/UndoCommands.cs`, `src/ai.TRI/Dialogs/UndoHistoryDialog.axaml(.cs)`
- Modify: `src/Aitri.Core/Commands/IUiHost.cs`, `KeyMapTemplates.cs`, `src/ai.TRI/UiHost.cs`, `tests/*/FakeUiHost.cs`
- Test: `tests/Aitri.Core.Tests/UndoPlannerTests.cs`, `tests/ai.TRI.Tests/UndoUiTests.cs`

**Interfaces:**
- Consumes: Tasks 1–3, `JobQueue`, `MoveJob`, `IShell.Recycle/RestoreFromRecycleBin`.
- Produces:
  ```csharp
  public sealed record UndoCheck(bool CanUndo, IReadOnlyList<string> Problems);   // Probleme übersetzt, je betroffenem Pfad
  public static class UndoPlanner { public static UndoCheck Check(IPlatform p, UndoAction a); }   // nur lesend, nie auf dem UI-Thread
  public sealed class UndoJob : Job { public UndoJob(IPlatform p, UndoJournal j, UndoAction a); }   // Schritte rückwärts; am Ende MarkUndone
  // IUiHost zusätzlich:
  Task<bool> ConfirmUndoAsync(UndoAction a, UndoCheck check);   // zeigt Titel, Anzahl, ggf. Probleme (dann nur „Schließen“)
  Task<UndoAction?> PickUndoAsync(IReadOnlyList<(UndoAction Action, bool Undone)> recent);   // Verlauf; liefert die gewählte offene Aktion
  // Befehle: undo.last (Strg+Z / Cmd+Z, ModifiesFiles), undo.history (nur Palette, „Rückgängig-Verlauf …“)
  ```
- Festlegungen: Vorprüfung **alles oder nichts** (Review Focus 1): Für jeden Schritt muss der Eintrag am Zielort mit gleichem Stempel existieren und der Ursprungsort frei sein (Recycled: Element im Papierkorb vorhanden, Originalpfad frei). Sonst keine Rücknahme, Dialog nennt die Probleme. Rücknahme läuft als `UndoJob` über die Warteschlange: Renamed/Moved gleiches Laufwerk → `Rename`; über Laufwerke → interner Verschiebe-Lauf mit `RecordUndo=false`; Copied/Created → Papierkorb (nie endgültig; ohne Papierkorb → Problem in der Vorprüfung); Recycled → `RestoreFromRecycleBin`. Fehler einzelner Schritte über `JobErrors`; `MarkUndone` nur, wenn alle Schritte erledigt sind, sonst bleibt die Aktion offen (Issues nennen den Rest).

- [ ] **Step 1: Failing tests:** `Check_Unchanged_CanUndo`; `Check_FileEditedSince_Problem_NothingTouched`; `Check_OriginalPathOccupied_Problem`; `Check_RecycledItemGone_Problem`; `UndoJob_Rename_Restores_MarksUndone`; `UndoJob_Copy_RecyclesCopies`; `UndoJob_MoveCrossVolume_MovesBack_NoNewHistoryEntry`; `UndoJob_Recycled_Restores`; `UndoJob_PartialFailure_ActionStaysOpen`; UI: `CtrlZ_ShowsConfirm_EnterUndoes`; `CtrlZ_WithProblems_OnlyClose`; `History_ListsUndone_GreyedAndNotSelectable`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün (Mac-Vorlage: Cmd+Z).
- [ ] **Step 5:** Commit „Rückgängig: Vorprüfung, Auftrag, Strg+Z und Verlauf“.

### Task 5: Mehrfach-Umbenennen – Vorlagen und Ausführung (Kern)

**Files:**
- Create: `src/Aitri.Core/Rename/RenameTemplate.cs`, `RenameOptions.cs`, `RenamePreview.cs`, `src/Aitri.Core/Operations/RenameJob.cs`, `src/Aitri.Core/Rename/RenameTemplateStore.cs`
- Test: `tests/Aitri.Core.Tests/RenameTemplateTests.cs`, `RenameJobTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public enum CaseMode { Keep, Upper, Lower, FirstUpper }
  public sealed class RenameOptions { public string NameTemplate = "[N]"; public string ExtTemplate = "[E]";
      public int CounterStart = 1, CounterStep = 1, CounterDigits = 1;
      public string Search = "", Replace = ""; public bool UseRegex, MatchCase; public CaseMode Case; public string DateFormat = "yyyy-MM-dd", TimeFormat = "HH-mm-ss"; }
  public sealed record RenameItem(string Path, FileEntry Entry);
  public enum RenameState { Unchanged, Ok, Invalid, Duplicate, Exists }
  public sealed record RenameRow(RenameItem Item, string NewName, RenameState State, string? Message);
  public static class RenamePreview {
      public static IReadOnlyList<RenameRow> Build(IReadOnlyList<RenameItem> items, RenameOptions o, IFileSystem fs,
          Func<string, bool> existsInFolder, IReadOnlyDictionary<string, string>? overrides = null);   // overrides: Pfad → von Hand gesetzter Name
  }
  public sealed class RenameJob : Job { public RenameJob(IPlatform p, IReadOnlyList<RenameRow> rows, UndoJournal? journal); }
  public sealed class RenameTemplateStore { public RenameTemplateStore(SettingsStore s); public IReadOnlyList<(string Name, RenameOptions Options)> All(); public void Save(string name, RenameOptions o); public void Delete(string name); }   // rename-templates.json
  ```
- Bausteine (genau so): `[N]` Name ohne Endung, `[N2-5]` Zeichen 2 bis 5 (1-basiert, Ende einschließlich; `[N3-]` ab 3, `[N-4]` bis 4), `[E]` Endung ohne Punkt, `[C]` Zähler (Start/Schritt/Stellen aus den Optionen, in Panelreihenfolge der Auswahl), `[D]`/`[T]` Änderungsdatum/-zeit der Datei (lokal, `DateFormat`/`TimeFormat`), `[[`/`]]` für eckige Klammern. Reihenfolge: Vorlage → Suchen/Ersetzen (Teilstring oder .NET-Regex mit `$1`) → Groß-/Kleinschreibung. Ungültiger Regex → alle Zeilen `Invalid` mit der Regex-Meldung.
- Konflikte: `Invalid` (`IFileSystem.ValidateName`, leer, Pfadtrenner), `Duplicate` (zwei Zeilen gleicher Zielname nach `NameComparer`), `Exists` (Zielname existiert im Ordner und gehört **nicht** zu einer umbenannten Zeile). Nur Groß-/Kleinschreibung geändert ist `Ok`.
- `RenameJob` (Review Focus 2): ermittelt Ringe/Tausch, benennt betroffene Einträge zuerst in eindeutige Zwischennamen `.<Name>.<8-hex>.aitri-ren` um, dann auf die Ziele; schlägt ein Schritt fehl, werden bereits umbenannte Einträge auf ihre Ursprungsnamen zurückgesetzt (oder bleiben unter dem Zwischennamen mit Issue, wenn auch das scheitert); eine Rückgängig-Aktion für den ganzen Lauf. Ausführen nur, wenn keine Zeile `Invalid/Duplicate/Exists` ist (sonst `ArgumentException`).

- [ ] **Step 1: Failing tests:** `Template_N_E_C_D_T_Substrings` (u. a. `[N2-5]` von „Rechnung“ → „echn“, `[N3-]`, `[N-4]`, `[C]` Start 7 Schritt 2 Stellen 3 → „007“,„009“); `Brackets_Escaped`; `SearchReplace_Plain_And_Regex_Groups`; `InvalidRegex_AllRowsInvalid`; `Case_Modes`; `Duplicate_Detected`; `Exists_OnlyForOutsiders` (Ziel = Name einer anderen umbenannten Zeile → kein Konflikt); `CaseOnly_IsOk`; `Overrides_Win`; Job: `Swap_AB_BA_Works`; `Cycle_ABC_Works`; `FailureMidway_RestoresOriginalNames`; `OneUndoAction_UndoRestoresAll` (mit Task 4); `ConflictRows_JobRefuses`; Store: `Templates_RoundTrip`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün.
- [ ] **Step 5:** Commit „Kern: Mehrfach-Umbenennen“.

### Task 6: Mehrfach-Umbenennen – Dialog

**Files:**
- Create: `src/ai.TRI/Dialogs/MultiRenameDialog.axaml(.cs)`
- Modify: `src/Aitri.Core/Commands/FileCommands.cs` (Befehl `file.multiRename`), `KeyMapTemplates.cs`, `IUiHost.cs` (+ `Task<IReadOnlyList<RenameRow>?> AskMultiRenameAsync(IReadOnlyList<RenameItem> items)`), `src/ai.TRI/UiHost.cs`
- Test: `tests/ai.TRI.Tests/MultiRenameUiTests.cs`

**Interfaces:**
- Consumes: Task 5.
- Festlegungen: Overlay mit Feldern Name-Vorlage, Endungs-Vorlage, Bausteinknöpfe (fügen an der Einfügemarke ein), Zähler (Start/Schritt/Stellen), Suchen/Ersetzen mit „Regulärer Ausdruck“ und „Groß/Klein beachten“, Groß-/Kleinschreibung, Vorlagenliste (Laden/Speichern/Löschen). Darunter die Vorschau (virtualisiert, Spalten Alt → Neu → Zustand), Konflikte rot mit Meldung; in der Spalte „Neu“ kann jede Zeile von Hand geändert werden (F2 oder Doppelklick) → `overrides`. Vorschau wird gedrosselt (150 ms) im Hintergrund neu berechnet. „Umbenennen“ (Enter) nur ohne Konflikte; startet `RenameJob` über die Warteschlange. Befehl `file.multiRename` (Strg+M / Cmd+Umschalt+R) auf `MarkedOrCurrent` (ohne „..“). Die KI-Knöpfe kommen in Task 14 und 16 dazu (in diesem Task noch nicht sichtbar).

- [ ] **Step 1: Failing tests:** `CtrlM_OpensWithMarked_PreviewShowsNewNames`; `TemplateEdit_UpdatesPreview`; `Conflict_Red_ExecuteDisabled`; `RowOverride_ByF2`; `Enter_Executes_FilesRenamed_UndoAvailable`; `SaveLoadTemplate`; `Esc_ChangesNothing`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün; `tools\lang.ps1`.
- [ ] **Step 5:** Commit „Oberfläche: Mehrfach-Umbenennen“.

### Task 7: Betrachter – Text- und Hex-Seiten (Kern)

**Files:**
- Create: `src/Aitri.Core/Viewer/TextPager.cs`, `HexPager.cs`, `EncodingDetector.cs`, `ViewerKind.cs`
- Test: `tests/Aitri.Core.Tests/TextPagerTests.cs`, `HexPagerTests.cs`, `EncodingDetectorTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public enum ViewerKind { Text, Image, Hex }
  public static class ViewerKinds { public static ViewerKind Guess(string name, ReadOnlySpan<byte> head); }   // Bildendungen png jpg jpeg gif bmp webp ico → Image; sonst Text, wenn die ersten 8 KB als Text gelten, sonst Hex
  public static class EncodingDetector { public static Encoding Detect(ReadOnlySpan<byte> head); }   // BOM UTF-8/16LE/16BE; gültiges UTF-8 → UTF-8; viele Nullbytes an geraden/ungeraden Stellen → UTF-16; sonst Windows-1252
  public sealed class TextPager : IDisposable {
      public TextPager(Func<Stream> open, Encoding enc, int maxLineChars = 4096);
      public Task IndexAsync(IProgress<long>? progress, CancellationToken ct);   // Zeilenindex im Hintergrund, stückweise
      public long KnownLines { get; } public bool IndexComplete { get; }
      public IReadOnlyList<string> ReadLines(long first, int count);              // liest nur den benötigten Bereich
      public Task<long?> FindAsync(string text, long fromLine, bool matchCase, CancellationToken ct);
  }
  public sealed class HexPager { public HexPager(Func<Stream> open); public long Length { get; } public IReadOnlyList<string> ReadRows(long firstRow, int count); }   // 16 Byte je Zeile: Offset, Hex, ASCII
  ```
- Festlegungen: Index speichert nur Zeilen-Offsets (`long[]` blockweise), nie den Inhalt; Zeilen über `maxLineChars` werden in Teilzeilen gebrochen (Datei ohne Umbrüche, Review Focus 4). Speicher für eine 2-GB-Datei bleibt unter 64 MB (Indexblöcke). Gesperrte Datei → `FsException(InUse)` beim Öffnen.

- [ ] **Step 1: Failing tests:** `Detect_Bom_Utf8_Utf16`, `Detect_ValidUtf8_NoBom`, `Detect_Ansi_Umlauts`, `Detect_Utf16_NoBom`; `Pager_ReadLines_Middle_Exact`; `Pager_IndexStepwise_ReadBeforeComplete`; `Pager_NoNewlines_SplitsAt4096`; `Pager_LargeFile_1_5GB_MemoryBounded` (sparse Testdatei, `GC.GetTotalMemory` < 64 MB Zuwachs, abbrechbar); `Find_NextHit_CaseOptions`; `Hex_Rows_Format`; `Guess_Kinds`; `Locked_ThrowsInUse`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün (Windows-1252 über `CodePagesEncodingProvider`).
- [ ] **Step 5:** Commit „Kern: Betrachter-Seiten für Text und Hex“.

### Task 8: Betrachterfenster, externe Betrachter und Editoren

**Files:**
- Create: `src/ai.TRI/Viewer/ViewerWindow.axaml(.cs)`, `src/ai.TRI/Viewer/ViewerView.axaml(.cs)` (gemeinsam mit Task 9), `src/ai.TRI/Viewer/TextViewControl.cs`, `src/Aitri.Core/Settings/ExternalTools.cs`, `src/Aitri.Core/Commands/ViewCommands.cs`
- Modify: `AppSettings.cs` (+ `ExternalTools Tools`), `KeyMapTemplates.cs`, `IUiHost.cs` (+ `Task OpenViewerAsync(IReadOnlyList<string> panelFiles, int index)`), `src/ai.TRI/UiHost.cs`, `src/ai.TRI/Dialogs/SettingsWindow.axaml(.cs)` (Gruppe „Programme“)
- Test: `tests/Aitri.Core.Tests/ExternalToolsTests.cs`, `tests/ai.TRI.Tests/ViewerUiTests.cs`

**Interfaces:**
- Consumes: Task 7, `IShell.OpenWith/EditWithDefault` (Task 2).
- Produces:
  ```csharp
  public sealed class ToolRule { public string Extensions = ""; public string Program = ""; public string Arguments = "%1"; }   // "pdf" oder "jpg;png;heic"
  public sealed class ExternalTools { public List<ToolRule> Viewers = []; public List<ToolRule> Editors = [];
      public ToolRule? ViewerFor(string fileName); public ToolRule? EditorFor(string fileName); }   // Endung ohne Groß/Klein, erste passende Regel
  // Befehle: view.file (F3 / Cmd+Y), view.fileBuiltin (Umschalt+F3 / Cmd+Umschalt+Y), edit.file (F4 / Cmd+E)
  ```
- Festlegungen: F3: passende Betrachterregel → `OpenWith`; sonst eingebautes Fenster. Umschalt+F3 immer eingebaut. F4: passende Editorregel → `OpenWith`; sonst `EditWithDefault`. Fenster (eigenes Avalonia-`Window`): Modus Text/Hex/Bild automatisch (`ViewerKinds.Guess`, im Hintergrund), Umschalten mit `1`/`2`/`3`, Zeilenumbruch `W`, Suche F7 (Eingabezeile), Weitersuchen Umschalt+F7, `N`/`P` nächste/vorige Datei des Panels, Esc schließt; Bilder mit Zoom (`+`/`-`/`0`, Mausrad mit Strg). Datei wird nur im Hintergrund gelesen; Fortschritt „Index: n Zeilen …“. Fehler (gesperrt, fehlt) im Fenster als Meldung. Fensterposition/-größe in `session.json`. Einstellungsgruppe „Programme“: Listen für Betrachter und Editoren (Endungen, Programm per Dateiauswahl, Argumente), per Tastatur bedienbar.

- [ ] **Step 1: Failing tests:** `ViewerFor_ExtensionLists_CaseInsensitive`; `F3_NoRule_OpensBuiltin_TextShown`; `F3_Rule_CallsOpenWith_WithQuotedPath`; `ShiftF3_AlwaysBuiltin`; `F4_NoRule_EditWithDefault`; `Viewer_NP_NextPrevFile`; `Viewer_F7_FindsAndScrolls`; `Viewer_Image_ZoomKeys`; `Viewer_LockedFile_ShowsMessage`; `Settings_ProgramsGroup_AddRule_Saved`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün; `tools\lang.ps1`.
- [ ] **Step 5:** Commit „Oberfläche: Betrachter, externe Betrachter und Editoren“.

### Task 9: Schnellansicht

**Files:**
- Modify: `src/ai.TRI/MainWindow.axaml(.cs)`, `src/ai.TRI/Views/FilePanel.axaml(.cs)`, `src/Aitri.Core/Commands/ViewCommands.cs` (Befehl `view.quick`), `KeyMapTemplates.cs`
- Create: `src/Aitri.Core/Viewer/FolderSummary.cs`
- Test: `tests/Aitri.Core.Tests/FolderSummaryTests.cs`, `tests/ai.TRI.Tests/QuickViewTests.cs`

**Interfaces:**
- Consumes: `ViewerView` (Task 8), `TextPager/HexPager` (Task 7).
- Produces: `public static class FolderSummary { public static Task<(int Files, int Folders, long Bytes)> MeasureAsync(IFileSystem fs, string dir, CancellationToken ct); }` (rekursiv, Links nicht folgen).
- Festlegungen: Strg+Q / Cmd+Alt+Y schaltet im **inaktiven** Panel statt der Liste die `ViewerView` ein (schreibgeschützt, gleiche Darstellung wie Task 8); sie folgt dem Cursor des aktiven Panels mit 120 ms Verzögerung (schnelles Scrollen lädt nicht jede Datei), bricht alte Ladevorgänge ab; bei Ordnern Anzahl Dateien/Ordner und Größe (im Hintergrund, abbrechbar). Erneut Strg+Q oder Panelwechsel per Tab beendet sie. Keine Datei wird auf dem UI-Thread gelesen.

- [ ] **Step 1: Failing tests:** `Measure_Recursive_SkipsLinks_Cancellable`; `CtrlQ_ShowsCursorFileInInactivePanel`; `CursorMove_Follows_Debounced`; `Folder_ShowsCountAndSize`; `CtrlQ_Again_RestoresList`; `QuickView_NoFileReadOnUiThread` (Fake-Dateisystem prüft Thread).
- [ ] **Step 2–4:** scheitern → umsetzen → grün.
- [ ] **Step 5:** Commit „Oberfläche: Schnellansicht“.

### Task 10: KI-Grundlage im Kern – Anbieter, Zustimmung, Verbrauch

**Files:**
- Create: `src/Aitri.Core/Ki/KiModels.cs` (Anfrage/Antwort), `IKiProvider.cs`, `KiSettings.cs`, `KiFeature.cs`, `KiGate.cs`, `KiUsageLedger.cs`, `KiPrices.cs`, `KiService.cs`
- Test: `tests/Aitri.Core.Tests/KiGateTests.cs`, `KiUsageLedgerTests.cs`, `KiServiceTests.cs` (+ `FakeKiProvider`)

**Interfaces:**
- Produces:
  ```csharp
  public enum KiFeature { Palette, Pattern, RenameByExample, NameFromContent }   // Stand 3 ergänzt weitere
  [Flags] public enum KiData { None = 0, Names = 1, FileList = 2, Content = 4, Images = 8, Sentence = 16, Hints = 32 }
  public abstract record KiPart; public sealed record KiText(string Text) : KiPart; public sealed record KiImage(byte[] Png) : KiPart;
  public sealed record KiRequest(KiFeature Feature, string System, IReadOnlyList<KiPart> Parts, JsonElement Schema, KiData Sends);
  public sealed record KiUsage(long InputTokens, long OutputTokens, long CacheReadTokens);
  public sealed record KiResult(JsonElement? Json, KiUsage Usage, string Model, string? Refusal);   // Refusal = übersetzte Meldung mit Kategorie
  public interface IKiProvider { Task<KiResult> SendAsync(KiRequest r, string model, string effort, CancellationToken ct);
      Task<string?> TestAsync(string model, CancellationToken ct); }   // TestAsync: null = ok, sonst Meldung
  public enum KiProviderKind { Anthropic, OpenAiCompatible }
  public sealed class KiProviderConfig { public string Id = ""; public string Name = ""; public KiProviderKind Kind; public string BaseUrl = ""; public bool IsLocal; public string DefaultModel = ""; }
  public sealed class KiRoute { public string ProviderId = ""; public string Model = ""; public string Effort = ""; public bool AskEveryTime; }
  public sealed class KiSettings { public List<KiProviderConfig> Providers = []; public Dictionary<KiFeature, KiRoute> Routes = [];
      public decimal? MonthlyLimitUsd; public Dictionary<string, KiPrice> Prices = KiPrices.Defaults(); }   // ki.json
  public sealed record KiPrice(decimal InputPerMTok, decimal OutputPerMTok);   // USD je 1 Mio. Tokens; Schlüssel = Modell-Id
  public sealed record KiConsent(KiFeature Feature, string ProviderId, KiData Sends, DateTime ConfirmedUtc, string? JobId);   // ki-consent.json
  public enum KiGateResult { Allowed, NeedsConsent, LimitReached, NotConfigured, Denied }
  public sealed class KiGate {
      public KiGateResult Check(KiFeature f, KiData sends, bool interactive, string? jobId);   // interactive=false: nur mit gespeicherter Job-Zustimmung
      public void Confirm(KiConsent c); public void Revoke(KiFeature f, string? jobId);
  }
  public sealed class KiUsageLedger { public KiUsageLedger(string dir); public void Add(string providerId, string model, KiUsage u, decimal? costUsd);   // ki-usage-<jjjj-MM>.json unter FileLock
      public IReadOnlyList<(string Provider, string Model, long Requests, long In, long Out, decimal? Cost)> Month(DateTime utc); public decimal MonthCostUsd(DateTime utc); }
  public sealed class KiService {   // einziger Weg, KI aufzurufen
      public KiService(KiSettings s, KiGate gate, KiUsageLedger ledger, Func<KiProviderConfig, IKiProvider> factory);
      public bool IsAvailable(KiFeature f);                              // Route mit Anbieter (und Schlüssel bzw. lokal) vorhanden
      public string DescribeSend(KiFeature f, KiData sends);             // „An Claude (Anthropic) gehen: Dateinamen, …“ bzw. „… verlässt den Rechner nicht“
      public Task<KiResult> SendAsync(KiRequest r, bool interactive, string? jobId, CancellationToken ct);   // prüft Gate (wirft KiBlockedException mit KiGateResult), ruft Anbieter, bucht Verbrauch
  }
  ```
- Festlegungen: Zustimmung gilt je Funktion und Anbieter für die genannten Datenarten; **erweitert** eine Anfrage die Datenarten, ist neu zuzustimmen. `AskEveryTime` → immer `NeedsConsent`. Monatslimit: Kosten des laufenden Monats ≥ Limit → `LimitReached` (die Oberfläche fragt, ob trotzdem; `interactive=false` stoppt). Kosten = Tokens × Preis; ohne Preis nur Tokens. Ledger über Prozesse gemeinsam (Review Focus 5). Keine echten Netzaufrufe im Kern.

- [ ] **Step 1: Failing tests:** `Gate_NoConsent_NeedsConsent`; `Gate_Confirmed_Allowed`; `Gate_ExtendedData_NeedsConsentAgain`; `Gate_AskEveryTime`; `Gate_NonInteractive_WithoutJobConsent_Denied`; `Gate_NonInteractive_WithJobConsent_Allowed`; `Gate_LimitReached`; `Ledger_Month_SumsAndCosts` (Opus 5.5: 1 Mio. In + 1 Mio. Out = 24 USD); `Ledger_TwoWriters_NoLostCounts`; `Service_NotConfigured_NotAvailable`; `Service_Send_BooksUsage`; `Service_Refusal_PassedThrough_NoJson`; `DescribeSend_Local_SaysStaysOnComputer`; `Settings_RoundTrip_KeysNeverInFile` (ki.json enthält keinen Schlüssel).
- [ ] **Step 2–4:** scheitern → umsetzen → grün.
- [ ] **Step 5:** Commit „Kern: KI-Grundlage – Zustimmung, Verbrauch, Dienst“.

### Task 11: KI-Anbieter (Projekt `Aitri.Ki`)

**Files:**
- Create: `src/Aitri.Ki/Aitri.Ki.csproj` (Referenzen: Core; Paket `Anthropic` 13.19.0), `AnthropicProvider.cs`, `OpenAiCompatibleProvider.cs`, `KiProviderFactory.cs`; `tests/Aitri.Ki.Tests/` (xunit.v3)
- Modify: `ai.TRI.sln`, `src/ai.TRI/ai.TRI.csproj` (Referenz), `tools/test.ps1` (neues Testprojekt), `THIRD-PARTY-NOTICES.md`
- Test: `tests/Aitri.Ki.Tests/AnthropicProviderTests.cs`, `OpenAiCompatibleProviderTests.cs`

**Interfaces:**
- Consumes: `IKiProvider`, `KiRequest/KiResult/KiUsage`, `ISecretStore` (Schlüssel unter `ki.<providerId>`).
- Produces: `public static class KiProviderFactory { public static IKiProvider Create(KiProviderConfig c, ISecretStore secrets, HttpMessageHandler? handler = null); }`
- Festlegungen:
  - **Anthropic:** `AnthropicClient` mit Schlüssel aus `ISecretStore` (ohne Schlüssel: `NotConfigured`); `client.Beta.Messages.Create` mit `Model`, `MaxTokens = 16000`, `Betas = ["server-side-fallback-2026-07-01"]`, `Fallbacks = new Default()` (Ablehnung → serverseitige Umleitung; Beta-Konstante `AnthropicBeta.ServerSideFallback2026_07_01`), `OutputConfig = { Format = JsonOutputFormat { Schema = … }, Effort = … }`, ohne `Thinking`; `KiText` → Textblock, `KiImage` → Bildblock base64 `image/png`; Antworttext als JSON parsen; `Usage.InputTokens/OutputTokens/CacheReadInputTokens` → `KiUsage`; `StopReason == "refusal"` → `Refusal` mit `StopDetails.Category`. Typnamen aus dem SDK per Compiler klären (Namensräume `Anthropic.Models.Beta.Messages`), nicht raten; Fehlerklassen aus `Anthropic.Exceptions` (Ratenlimit, Authentifizierung, Netz) → übersetzte Meldungen.
  - **OpenAI-kompatibel** (auch lokal, z. B. Ollama `http://localhost:11434/v1`, LM Studio): eigener `HttpClient`, `POST {BaseUrl}/chat/completions` mit `response_format: {type: "json_schema", json_schema: {name, schema, strict: true}}`, Bilder als `data:image/png;base64,…` in `image_url`, Schlüssel als `Authorization: Bearer` nur wenn gesetzt; `usage.prompt_tokens/completion_tokens`. Liefert ein Modell kein gültiges JSON → `KiResult` mit `Json = null` und Meldung.
  - `TestAsync`: kleinste Anfrage mit Schema `{ok: boolean}`.
  - Keine Anfrage enthält vollständige Pfade, außer die aufrufende Funktion legt sie ausdrücklich hinein.

- [ ] **Step 1: Failing tests** (nur mit nachgebautem `HttpMessageHandler`, der die Anfrage aufzeichnet und feste Antworten liefert): `Anthropic_Request_HasSchema_Fallbacks_Model_NoThinking`; `Anthropic_Image_SentAsBase64Png`; `Anthropic_Usage_Mapped`; `Anthropic_Refusal_Mapped`; `Anthropic_NoKey_NotConfigured`; `Anthropic_401_FriendlyMessage`; `OpenAi_Request_ResponseFormatJsonSchema_ImageDataUrl`; `OpenAi_NoKey_NoAuthHeader`; `OpenAi_InvalidJson_ResultJsonNull`; `OpenAi_Usage_Mapped`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün; Lizenzen in `THIRD-PARTY-NOTICES.md`.
- [ ] **Step 5:** Commit „KI: Anbieter Anthropic und OpenAI-kompatibel“.

### Task 12: KI-Oberfläche – Einstellungen, Zustimmung, Verbrauch

**Files:**
- Create: `src/ai.TRI/Dialogs/KiConsentDialog.axaml(.cs)`, `src/ai.TRI/Dialogs/KiProviderDialog.axaml(.cs)`, `src/ai.TRI/Services/KiUi.cs`
- Modify: `src/ai.TRI/Dialogs/SettingsWindow.axaml(.cs)` (Gruppe „KI“), `src/ai.TRI/Startup.cs`, `AppRuntime.cs` (KiService erzeugen), `src/Aitri.Core/Commands/AppServices.cs` (+ `KiService? Ki`), `IUiHost.cs` (+ `Task<bool> ConfirmKiSendAsync(KiFeature f, KiData sends, string description, bool limitReached)`), `src/ai.TRI/UiHost.cs`
- Test: `tests/ai.TRI.Tests/KiSettingsUiTests.cs`

**Interfaces:**
- Consumes: Tasks 10, 11.
- Festlegungen: Gruppe „KI“: Liste der Anbieter (Hinzufügen/Bearbeiten/Entfernen; Art, Name, Adresse, Modell, „lokal“; Schlüssel als Passwortfeld, gespeichert nur über `ISecretStore`, Anzeige „gespeichert“/„fehlt“; Knopf „Verbindung testen“ im Hintergrund); je Funktion Anbieter, Modell, „jedes Mal fragen“; Monatslimit (leer = keins); Verbrauch dieses Monats je Anbieter/Modell (Anfragen, Tokens, geschätzte Kosten in USD). Zustimmungsdialog: Text aus `DescribeSend`, Knöpfe „Senden“ / „Abbrechen“, Kästchen „Für diese Funktion nicht mehr fragen“ (setzt `KiConsent`), bei erreichtem Limit zusätzlich „Limit erreicht: x USD von y USD – trotzdem senden?“; Standardknopf Abbrechen, Eingabesperre wie andere Rückfragen. Ohne konfigurierten Anbieter erscheinen KI-Einträge nicht in Palette/Dialogen (Grundregel 1).

- [ ] **Step 1: Failing tests:** `AddProvider_KeySavedInSecretsOnly`; `TestConnection_RunsOffUiThread_ShowsResult`; `Routes_PerFeature_Saved`; `Usage_ShowsMonthAndCosts`; `ConsentDialog_FirstSend_DontAskAgain_StoresConsent`; `ConsentDialog_DefaultCancel`; `NoProvider_NoKiEntriesVisible`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün; `tools\lang.ps1`.
- [ ] **Step 5:** Commit „Oberfläche: KI-Einstellungen, Zustimmung und Verbrauch“.

### Task 13: Befehlspalette in Alltagssprache

**Files:**
- Create: `src/Aitri.Core/Ki/PaletteTranslator.cs`, `src/Aitri.Core/Panels/FilterCriteria.cs`
- Modify: `src/Aitri.Core/Panels/DirectoryView.cs` (+ Kriterienfilter), `src/ai.TRI/Dialogs/CommandPalette.axaml(.cs)`, `src/ai.TRI/Views/PanelStatus.axaml.cs` (Filteranzeige)
- Test: `tests/Aitri.Core.Tests/FilterCriteriaTests.cs`, `PaletteTranslatorTests.cs`, `tests/ai.TRI.Tests/PaletteKiTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public sealed record FilterCriteria(IReadOnlyList<string>? Extensions, long? MinBytes, long? MaxBytes, DateTime? ModifiedFrom, DateTime? ModifiedTo, string? NameContains, bool? FoldersOnly);
  // DirectoryView zusätzlich: public FilterCriteria? Criteria { get; } public void SetCriteria(FilterCriteria? c);   // wirkt zusätzlich zum Textfilter (UND)
  public abstract record PaletteAction;   // geschlossene Menge
  public sealed record FilterAction(FilterCriteria Criteria) : PaletteAction;
  public sealed record MarkAction(FilterCriteria Criteria, bool Mark) : PaletteAction;
  public sealed record SortAction(SortKey Key, bool Descending) : PaletteAction;
  public sealed record CommandAction(string CommandId) : PaletteAction;   // nur Ids aus der Registry
  public sealed record PalettePlan(IReadOnlyList<PaletteAction> Actions, string Summary, bool ModifiesFiles);
  public static class PaletteTranslator {
      public static KiRequest BuildRequest(string sentence, IReadOnlyList<CommandDef> commands, DateTime nowLocal);   // Sends = Sentence; Spaltennamen und Befehlsliste (Id + Name), keine Pfade
      public static PalettePlan? Parse(JsonElement json, CommandRegistry registry, out string? problem);   // unbekannte Ids/Felder → null + problem
  }
  ```
- Festlegungen: In der Palette erscheint, wenn `KiService.IsAvailable(Palette)` und der Text keine guten Treffer hat (bester Wert < Präfixtreffer) oder mit `?` beginnt, als letzte Zeile „Mit KI: „<Text>““. Enter darauf → Zustimmung (Task 12) → Anfrage im Hintergrund mit Wartehinweis und Abbrechen → **Vorschauzeile** mit der Zusammenfassung (z. B. „Filter: *.pdf, Größe > 5 MB, Geändert ≥ 02.12.2026“). Enter führt aus: Filter/Markieren/Sortieren direkt; `CommandAction` mit `ModifiesFiles` erst nach `ConfirmAsync`. Kriterienfilter zeigt die Statuszeile; Esc im Panel leert Text- und Kriterienfilter. Ordner bleiben beim Kriterienfilter sichtbar, außer `FoldersOnly` ist gesetzt (`true` = nur Ordner, `false` = nur Dateien); Größen- und Endungskriterien gelten nur für Dateien. Relative Datumsangaben rechnet die KI aus dem mitgesendeten Datum (`nowLocal`, nur Datum).

- [ ] **Step 1: Failing tests:** `Criteria_Size_Date_Ext_Name`; `Criteria_AndTextFilter_Combine`; `Translator_Request_NoPaths_HasCommandIds_Date`; `Parse_ValidPlan`; `Parse_UnknownCommandId_Rejected`; `Parse_Garbage_Rejected`; UI (FakeKiProvider): `Palette_KiRow_OnlyWhenAvailable`; `Palette_Ki_PreviewThenEnterFilters`; `Palette_Ki_ModifyingCommand_NeedsConfirm`; `Palette_Ki_Refusal_ShowsMessage`; `Esc_ClearsCriteria`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün; `tools\lang.ps1`.
- [ ] **Step 5:** Commit „KI: Befehlspalette in Alltagssprache“.

### Task 14: Muster aus Sprache und Umbenennen nach Beispiel

**Files:**
- Create: `src/Aitri.Core/Ki/PatternFromText.cs`, `src/Aitri.Core/Ki/RenameByExample.cs`
- Modify: `src/ai.TRI/Dialogs/PatternPrompt.axaml(.cs)`, `src/ai.TRI/Dialogs/MultiRenameDialog.axaml(.cs)`
- Test: `tests/Aitri.Core.Tests/PatternFromTextTests.cs`, `RenameByExampleTests.cs`, `tests/ai.TRI.Tests/KiPatternUiTests.cs`

**Interfaces:**
- Consumes: Task 5 (`RenameOptions`, `RenamePreview`), Task 10.
- Produces:
  ```csharp
  public sealed record PatternResult(string Pattern, bool IsRegex, string Explanation);
  public static class PatternFromText { public static KiRequest BuildRequest(string description, IReadOnlyList<string> sampleNames, bool allowRegex);   // höchstens 20 Beispielnamen, nur Namen
      public static PatternResult? Parse(JsonElement json, out string? problem); }   // Regex wird kompiliert und geprüft; Wildcards nur * ? ;
  public static class RenameByExample { public static KiRequest BuildRequest(IReadOnlyList<(string Old, string New)> examples, IReadOnlyList<string> otherNames);   // nur Dateinamen
      public static RenameOptions? Parse(JsonElement json, out string? problem); }   // Antwort = RenameOptions-Felder; Prüfung: Vorlage gültig, reproduziert alle Beispiele exakt
  ```
- Festlegungen: Musterabfrage (Num+/Num−) und Suchfeld im Mehrfach-Umbenennen bekommen einen Umschalter „Beschreiben (KI)“; das erzeugte Muster steht danach **bearbeitbar** im Feld, mit Erklärung und Live-Trefferzahl im Panel bzw. Vorschau. Umbenennen nach Beispiel: im Dialog 2–3 Zeilen von Hand ändern (Task 6), Knopf „Regel ableiten (KI)“ → Vorlage wird in die Felder übernommen; reproduziert sie die Beispiele nicht, wird sie **nicht** übernommen und die Abweichung gezeigt. Gesendet wird nichts außer Namen und dem Satz (Datenarten `Sentence|Names`).

- [ ] **Step 1: Failing tests:** `Pattern_Request_OnlyNames_Max20`; `Pattern_Parse_Wildcard_Regex_InvalidRegexRejected`; `Example_Request_OnlyNames`; `Example_Parse_ReproducesExamples_Accepted`; `Example_Parse_DoesNotReproduce_Rejected`; UI: `NumPlus_Describe_FillsEditablePattern_LiveHits`; `MultiRename_DeriveRule_FillsFields_PreviewUpdated`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün; `tools\lang.ps1`.
- [ ] **Step 5:** Commit „KI: Muster aus Sprache und Umbenennen nach Beispiel“.

### Task 15: Dokumente lesen (Projekt `Aitri.Documents`)

**Files:**
- Create: `src/Aitri.Documents/Aitri.Documents.csproj` (Pakete `UglyToad.PdfPig`, `PDFtoImage`, `DocumentFormat.OpenXml` – jeweils aktuelle stabile Version, Lizenz prüfen), `DocumentReader.cs`; `tests/Aitri.Documents.Tests/` mit kleinen selbst erzeugten Testdateien (PDF mit und ohne Textebene, docx, xlsx, txt, png)
- Modify: `ai.TRI.sln`, `src/ai.TRI/ai.TRI.csproj`, `tools/test.ps1`, `THIRD-PARTY-NOTICES.md`
- Create in Core: `src/Aitri.Core/Naming/IDocumentReader.cs`

**Interfaces:**
- Produces:
  ```csharp
  public sealed record DocumentContent(string Text, IReadOnlyList<byte[]> PageImages, int PagesTotal, bool TextLayerMissing);
  public interface IDocumentReader { Task<DocumentContent> ReadAsync(string path, int maxPages, int maxChars, bool imagesIfNoText, CancellationToken ct); }
  ```
- Festlegungen: PDF: Text der ersten `maxPages` Seiten (PdfPig); weniger als 50 Zeichen Text → `TextLayerMissing` und, wenn `imagesIfNoText`, die ersten Seiten (höchstens 2) als PNG mit 150 dpi (PDFtoImage). docx/xlsx/pptx: Text aus den XML-Teilen (OpenXml). txt/md/csv: Text mit `EncodingDetector` (Task 7). Bilder (png/jpg): als einzelnes Seitenbild (umgerechnet nach PNG über Skia, längste Seite höchstens 1.600 px). Text auf `maxChars` gekürzt (Vorgabe 20.000). Liest nur, ändert nie; gesperrte/defekte Datei → `FsException`/klare Meldung. Plattformneutral (keine Windows-Aufrufe).

- [ ] **Step 1: Failing tests:** `Pdf_WithText_FirstPages`; `Pdf_ScanWithoutText_ImagesRendered_Max2`; `Docx_Xlsx_Text`; `Txt_EncodingDetected`; `Image_ScaledPng`; `Truncated_ToMaxChars`; `Corrupt_ClearError`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün; Lizenzen aller neuen Bibliotheken und nativen Dateien in `THIRD-PARTY-NOTICES.md`; `build.cmd release` → Lizenzprüfung grün.
- [ ] **Step 5:** Commit „Dokumente: Text und Seitenbilder lesen“.

### Task 16: Benennung aus dem Inhalt (gemeinsam mit dem Belegeingang)

**Files:**
- Create: `src/Aitri.Core/Naming/NamingTemplate.cs`, `SenderList.cs`, `NamingProfile.cs`, `ContentNamer.cs`, `src/ai.TRI/Dialogs/SenderListDialog.axaml(.cs)`
- Modify: `src/ai.TRI/Dialogs/MultiRenameDialog.axaml(.cs)` (Quelle „Aus dem Inhalt (KI)“), `AppServices.cs`
- Test: `tests/Aitri.Core.Tests/NamingTemplateTests.cs`, `SenderListTests.cs`, `ContentNamerTests.cs`, `tests/ai.TRI.Tests/NameFromContentUiTests.cs`

**Interfaces:**
- Consumes: Tasks 5, 10, 15.
- Produces:
  ```csharp
  public sealed class NamingProfile { public string Template = "{Absender} - {Betreff} - {Datum:yyMMdd}"; public string Hints = "";
      public int MaxPages = 5; public int MaxNameLength = 120; public bool ImagesIfNoText = true; }   // naming.json (Stand 3: je Job eigene Profile)
  public sealed class SenderList { public IReadOnlyList<(string Long, string Short)> Entries { get; }
      public string? ShortFor(string text); public void Add(string longForm, string shortForm); public void Remove(string longForm);
      public string Export(); public static SenderList Import(string text, out IReadOnlyList<string> problems); }   // Zeilen "Langform=Kurzform", "#" Kommentar
  public enum Certainty { High, Medium, Low }
  public sealed record NamingFields(string? Sender, string? NewSenderLong, string? Subject, string? Date, string DatePrecision /* full|year|unknown */,
      string? Person, string? Object, string? Number, IReadOnlyDictionary<string, Certainty> Certainty, string Reason);
  public static class NamingTemplate { public static string Render(string template, NamingFields f, out IReadOnlyList<string> missing); }   // fehlende Bausteine fallen samt Trennzeichen weg, missing nennt sie
  public static class ContentNamer {
      public static JsonElement Schema(bool includeFolder);                       // Stand 2: includeFolder=false; Stand 3 setzt true (Feld "ordner")
      public static KiRequest BuildRequest(NamingProfile p, SenderList s, DocumentContent d, string originalName, bool includeFolder);   // Sends = Content|Hints (+Images)
      public static NamingFields? Parse(JsonElement json, out string? problem);
      public static RenameState Validate(string newName, NamingProfile p, IFileSystem fs, out string? message);   // ungültige Zeichen markieren (nicht reparieren), zu lang markieren (nicht kürzen)
  }
  ```
- Festlegungen: Bausteine genau wie im Belegeingang-Konzept 5.5: `{Absender}` (Kurzform aus der Liste; neuer Absender wird mit Lang- und Kurzform vorgeschlagen und erst beim Ausführen in die Liste übernommen), `{Betreff}`, `{Datum:<Format>}` (Datum des Schreibens; nur Jahr → nur Jahr; unbekannt → Baustein fällt weg, Markierung „Datum fehlt“), `{Person}`, `{Objekt}`, `{Nummer}`. Die Anweisung an die KI verlangt, nichts zu erfinden und Unbekanntes als unbekannt zu melden; Sicherheit je Feld und Begründung in der Sprache der Oberfläche. Im Mehrfach-Umbenennen: Auswahl „Quelle: Vorlage | Aus dem Inhalt (KI)“; bei „Aus dem Inhalt“ Felder Vorlage, Hinweise, Knopf „Absenderliste …“; „Vorschläge holen“ liest die Dateien im Hintergrund (Task 15), sendet je Datei eine Anfrage (nacheinander, abbrechbar, Fortschritt), füllt die Vorschau; Zeilen mit niedriger Sicherheit gelb, ungültig/zu lang rot; jede Zeile änderbar und abwählbar; Die Vorschläge laufen als `overrides` durch `RenamePreview.Build` (Task 5), damit doppelte, belegte und ungültige Zielnamen genauso erkannt werden wie beim Umbenennen von Hand. Ausführen wie Task 6 (eine Rückgängig-Aktion). Endung bleibt immer erhalten. Stand 3 setzt in `Validate` die Zeichenreparatur (`RepairName`) ein; Stand 2 markiert ungültige Zeichen nur. Absenderliste-Fenster: hinzufügen, ändern, löschen, Import/Export.

- [ ] **Step 1: Failing tests:** `Render_AllFields`; `Render_MissingDate_DropsPartAndSeparator`; `Render_YearOnly`; `SenderList_ShortFor_Variants`; `SenderList_ImportExport_RoundTrip_Problems`; `BuildRequest_NoFullPath_HasHintsSchemaSenders`; `BuildRequest_ScanSendsImages`; `Parse_Valid`, `Parse_Garbage_Rejected`; `Validate_InvalidChars_Marked_NotRepaired`; `Validate_TooLong_Marked_NotShortened`; Review Focus 3: `Parse_PathSeparatorsOrDotDot_InSubject_Invalid`, `TwoFilesSameProposal_BothMarkedDuplicate_ExecuteDisabled`; UI (FakeKiProvider + Fake-Dokumentleser): `NameFromContent_PreviewFilled_LowCertaintyYellow`; `NewSender_AddedOnlyOnExecute`; `Execute_OneUndoAction`; `Cancel_StopsFurtherRequests`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün; `tools\lang.ps1`.
- [ ] **Step 5:** Commit „KI: Namen aus dem Inhalt mit gemeinsamer Benennung“.

### Task 17: Abschluss Stand 2 – Sprachen, Anleitung, Prüfliste, Paket 0.2.0

**Files:**
- Modify: `src/Aitri.Core/lang/*.txt`, `README.md` (Stand 2: Rückgängig, Mehrfach-Umbenennen, Betrachter, KI mit Einrichtung, Datenschutz, Kosten), `THIRD-PARTY-NOTICES.md`, `Directory.Build.props` (`0.2.0`), `tests/ai.TRI.Tests/ShotTests.cs` (neue Ansichten: Betrachter, Mehrfach-Umbenennen, KI-Einstellungen, Zustimmung)
- Create: `docs/Pruefliste-Stand-2.md`

- [ ] **Step 1:** `tools\lang.ps1` → keine offenen Nummern; englische Texte vollständig.
- [ ] **Step 2:** `docs/Pruefliste-Stand-2.md` für den Autor: Rückgängig je Operationsart (auch nach Neustart, nach fremder Änderung), Mehrfach-Umbenennen mit Tausch, Betrachter mit großer/ANSI/UTF-16-Datei, externer Betrachter (z. B. SumatraPDF), Schnellansicht; KI mit **echten Anbietern**: Claude (Schlüssel), ein OpenAI-kompatibler Dienst, ein lokales Modell (Ollama) – je Verbindungstest, Zustimmung beim ersten Senden, Palette in Alltagssprache, Muster, Beispiel, Namen aus dem Inhalt (PDF mit Text, gescannte PDF, docx), Verbrauchsanzeige, Monatslimit, Ablehnung; ohne Netz/ohne Schlüssel (Programm voll nutzbar).
- [ ] **Step 3:** `tools\test.ps1` zweimal grün; `tools\shots.ps1` → Bilder ansehen (hell/dunkel, de/en).
- [ ] **Step 4:** Version 0.2.0; `build.cmd release` aus sauberem Stand → Zip, SHA-256, Inhalts- und Datenschutzprüfung grün; `--selftest start` (Grenzen wie Stand 1) und `--selftest perf` aus dem Zip.
- [ ] **Step 5:** Commit „Stand 2: Sprachen, Anleitung, Prüfliste, Paket 0.2.0“. Push, Pull Request und Release **erst nach OK des Users**.
