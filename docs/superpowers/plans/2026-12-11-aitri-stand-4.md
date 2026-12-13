# ai.TRI DATAmanager – Stand 4 (Suche mit Index, flache Ansicht, Ordnervergleich) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.
>
> **Ausführung erst nach dem Merge von Stand 3.** Stand 3 (Zweig `stand-3`, Version 0.3.0, enthält schon den Merge von 3.1) muss in `main` zusammengeführt sein (OK des Users). Danach `main` in den Zweig `stand-4` (Worktree `%USERPROFILE%\aitri-worktrees\stand-4`, heute auf `main` c003200 mit dem Konzept) mergen bzw. `stand-4` darauf neu aufsetzen; erst dann beginnt Task 0. Alle `Datei:Zeile`-Angaben beziehen sich auf `stand-3` db82bc3; nach dem Merge nach Namen suchen. Wo der Code Namen oder Signaturen anders hat als hier, gilt der Code, und die Stelle dieses Plans wird beim Umsetzen angeglichen.

**Goal:** Stand 4 (Version 0.4.0) macht das Archiv wiederfindbar – Inhaltssuche in PDF und .docx über einen lokalen SQLite/FTS5-Index (auf Wunsch ohne Index), Treffer laufend in einem Listen-Tab, ehrliche Lücken-Angaben, flache Ansicht (Strg+B), rekursiver Ordnervergleich mit Erkennung verschobener/umbenannter Dateien und Ordner sowie Angleichen mit Vorschau als eine Rückgängig-Aktion.

**Architecture:** Gemeinsame Grundlage ist die **Listenquelle** im Kern: ein `PanelTab` zeigt entweder einen Ordner oder eine Liste von Einträgen mit vollem Pfad, und alle Befehle nehmen den Pfad des Eintrags. Suchsprache, Suchlauf, Vergleich und Angleich-Plan liegen oberflächenfrei in `Aitri.Core` (Ordner `Search`, `Compare`); das neue Projekt `Aitri.Index` kapselt SQLite (Speicher, Sperre, Indexer). Dokumenttext liest weiterhin nur der abgeschottete Leseprozess, jetzt mit mehreren Dateien je Prozess. Die Oberfläche bekommt Such-Overlay, Kopf- und Lückenzeile im Listen-Tab, Vergleichsansicht über beide Panels, Angleich-Vorschau und die Einstellungsgruppe „Suche“.

**Tech Stack:** wie Stand 3 (.NET 10, Avalonia 12.2.1, xunit.v3 3.2.2, Avalonia.Headless.XUnit, PdfPig 0.1.16, DocumentFormat.OpenXml 3.5.1, PDFsharp 6.2.4, Tesseract aus `tools\tesseract`) plus `Microsoft.Data.Sqlite` **10.0.16** (MIT; zieht `Microsoft.Data.Sqlite.Core` 10.0.16 und `SQLitePCLRaw.bundle_e_sqlite3`/`.core` 2.1.14, Apache-2.0, mit der gemeinfreien SQLite-Bibliothek `e_sqlite3` samt FTS5). Versionen am 2026-12-11 über `api.nuget.org` geprüft; welche SQLite-Version `e_sqlite3` 2.1.14 mitbringt, steht in keinem Paket-Manifest – Task 0 prüft sie (≥ 3.34 für den Trigramm-Zerleger) per Test.

**Spec:** `docs/superpowers/specs/2026-12-11-suche-vergleich-design.md` (bindend, vollständig) und aus `docs/superpowers/specs/2026-12-09-dateimanager-design.md` die Abschnitte 3, 5.3–5.7 und 5.10. Wo beide abweichen, gilt das Stand-4-Konzept (es präzisiert 5.5 des Hauptkonzepts).

## Global Constraints

- Version `0.4.0` (einzige Quelle `<Version>` in `Directory.Build.props`), erst in Task 16. Namensraum `Aitri`, neues Projekt `Aitri.Index` (Namensraum `Aitri`, wie `Aitri.Documents`).
- Alle Regeln aus Stand 1–3.1 gelten weiter: kein P/Invoke und keine Registry außerhalb `Aitri.Platform.Windows`; kein festes `\` in Pfadlogik (`FsPath`); keine Datei-, Netz-, Prozess- oder Datenbankaufrufe auf dem UI-Thread oder in Dispatcher-Aktionen; jede Funktion ist ein Befehl (`CommandDef` mit `Keywords`) mit Taste oder Paletteneintrag, Tasten immer in beiden Vorlagen (`commander`, `mac`; Mac ohne F-Tasten); alle Fenster und Overlays vollständig per Tastatur; nichts wird still gelöscht oder überschrieben.
- **Mac-Portierbarkeit:** Plattformaufrufe (Überwachung, Papierkorb, Everything, Prozesspriorität, Laufwerksart) nur über `IPlatform`; der Kern kennt keine Windows-Pfade; Groß-/Kleinschreibung nach `IFileSystem.NameComparer` (Konzept 5.5).
- **Text aus Dokumenten liest nur der abgeschottete Leseprozess** (`aitri-docreader`, Job Object, Speicher 768 MB, Zeit 60 s je Datei, Konzept 3). Der Indexer und die Suche ohne Index parsen nie im Hauptprozess; der Leseprozess öffnet keine Datei des Nutzers (ai.TRI schickt die Bytes). Höchstens **2 Leseprozesse** gleichzeitig – für Indexer und Suche ohne Index **zusammen** (Festlegung).
- **Index nur lokal:** nie gesendet, nie an eine KI, nicht in exportierten Einstellungen (er liegt in eigenem Ordner `Index\`, nie in `settings.json`), Ort und Größe sichtbar, löschbar je Suchort und gesamt, nicht verschlüsselt; ein entfernter Suchort verliert seine Einträge (auch erkannte Texte, die nur er benutzt).
- **Grenzen** (Konzept 5.2, wörtlich): je Datei höchstens 2 000 Seiten und 5 Mio. Zeichen, mehr wird abgeschnitten und als „gekürzt“ vermerkt; Leseprozess-Neustart nach 200 Dateien, nach jedem Fehler und nach jeder Grenze; Abgleich beim Start und alle 15 Minuten; Zeittoleranz 2 s (fest); Verschobene nur für Dateien gleicher Größe > 0 Byte über SHA-256; Ordner gelten als umbenannt ab ≥ 90 % übereinstimmender Dateien und mindestens 2.
- **Leistung** (Konzept 5.8): Suche mit Index erste Treffer < 300 ms, vollständig < 1 s bei 100.000 Dateien / 20.000 Dokumenten mit Text; Erstaufbau ≥ 10 Dokumente/s lokal (Prüfliste); Vergleich ohne Inhalt 100.000 Dateien je Seite < 10 s; Sortieren/Filtern 100.000 Einträge < 200 ms.
- **Lizenzen:** nur MIT/BSD/Apache und ebenso freizügige (SQLite: gemeinfrei); jede ausgelieferte Datei in `THIRD-PARTY-NOTICES.md` mit vollem relativem Pfad (`tools/release.ps1` 3b), eigene Dateien in `$ownFiles`.
- **Öffentliches Repository:** keine Personennamen außer dem Urheber, wie er in `LICENSE` steht; keine Pfade wie `C:\Users\…` oder `V:\`; Testdaten neutral (z. B. `Rechnungen\R-1043.pdf`, `Musterstadt`).
- Texte nur über `L.T("…")`/`L.F("…", …)` bzw. `{l:Tr '…'}`; technische Zeichenketten (SQL, JSON-Schlüssel, Dateinamen, CSV-Kopf, Spalten-Ids) als `@"…"`; nach jedem Task mit Texten `tools\lang.ps1`, englische Übersetzung in `src/Aitri.Core/lang/en.txt`, `tools\lang.ps1 -List` meldet 0 fehlende.
- Einstellungen wie `SettingsStore`: atomar, `IncludeFields`, Aufzählungen als Text; fehlende Felder in alten Dateien → Vorgabe.
- Tests nur über `tools\test.ps1 [Filter]` aus dem lokalen Spiegel, für diesen Zweig mit `AITRI_BUILD_DIR=%LOCALAPPDATA%\Temp\aitri-build-4`; keine echten KI-Anfragen. git mit `GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0=safe.directory GIT_CONFIG_VALUE_0=*`; Commits mit `git commit -F`, Schlusszeile `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`; kein Push, kein Merge, keine Release ohne OK des Users.

**Vom Konzept dem Umsetzer überlassen (Abschnitt 7) – hier festgelegt:** Index in `Aitri.Index` mit einer Datei `index.db` (WAL), Tabellen wie Task 5; FTS5 mit `tokenize='trigram'` (Groß/Klein egal, Umlaute nicht gefaltet) auf einer Tabelle je Seite; Ausschnitt und Prüfung der Treffer in C# (`TextMatcher`); xlsx/pptx kommen **nicht** in den Index; „Ordner vergleichen“ Commander `Shift+F2`, Mac `Meta+Shift+K`; „Gehe zu Ordner des Eintrags“ in beiden Vorlagen `Shift+Enter` (Strg+Bild↑ ist in `commander` schon `nav.parent`); Vergleichsansicht als eigene Ansicht über beiden Panels (kein Tab); erkannte Texte (OCR) als Dateien `Index\Ocr\<sha256>.txt`, die nur der Index-Schreiber übernimmt; Prüfsummen für Verschobene werden nicht zwischengespeichert; Stand 4 baut in drei Etappen (Tasks 0–4 Listen-Tabs, 5–10 Index und Suche, 11–13 Vergleich).

## Review Focus

1. **Datei an Ort und Stelle geändert, während ai.TRI geschlossen war** (Ordner-Änderungszeit bleibt auf NTFS gleich): der Abgleich findet sie über Größe/Änderungszeit und liest sie neu – deshalb überspringt der Abgleich in Stand 4 keine Ordner (das Konzept erlaubt es nur) → Test `Reconcile_FileChangedInPlaceWhileClosed_Reread` in Task 6.
2. **Netzlaufwerk hängt** (Stat/Aufzählen blockiert) während Abgleich, Suche ohne Index oder Vergleich: Oberfläche bleibt bedienbar, Abbrechen wirkt sofort, Gefundenes bleibt, der Suchort gilt nach 10 s als „nicht erreichbar“ und nichts wird gelöscht → Tests `Reconcile_HangingRoot_UnreachableAfter10s_NothingDeleted` (Task 6), `Search_HangingFolder_CancelKeepsHits` (Task 7), `Compare_HangingSide_CancelKeepsRows` (Task 11).
3. **Gleiche Namen aus verschiedenen Ordnern in einem Listen-Tab** (zwei `Rechnung.pdf`): Markieren, Sortieren, Filtern, Löschen, Umbenennen und Nachführen treffen genau den gemeinten Eintrag → Test `ListTab_SameNameTwoFolders_DeleteOnlyMarkedOne` in Task 2.
4. **Suchbegriffe mit Zeichen der FTS5-Syntax** (`R-1043`, `AND`, `NEAR(`, `col:wert`, `"a"b`, `*`): nie ein Syntaxfehler, immer wörtlich gesucht, mit und ohne Index gleiches Ergebnis → Test `Query_FtsSyntaxCharacters_Literal` in Task 7.
5. **Angleichen trifft auf ein inzwischen belegtes Ziel** (beim Umbenennen der Gegenseite liegt am Zielnamen schon etwas; Zielordner wurde seit dem Vergleich gelöscht): nie überschreiben, Eintrag übersprungen und im Ergebnis genannt, übrige laufen weiter → Test `Sync_RenameTargetExists_SkippedNotOverwritten` in Task 13.

---

### Task 0: Grundlage – Zweig, Projekt `Aitri.Index`, SQLite mit FTS5-Trigramm

**Files:**
- Create: `src/Aitri.Index/Aitri.Index.csproj` (Referenz `Aitri.Core`; `<PackageReference Include="Microsoft.Data.Sqlite" Version="[10.0.16]" />`), `src/Aitri.Index/IndexDb.cs`, `tests/Aitri.Index.Tests/Aitri.Index.Tests.csproj` (wie `Aitri.Documents.Tests.csproj`, Referenzen `Aitri.Index`, `Aitri.Platform.Windows`, `Aitri.DocReader`; `FakeFileSystem.cs`, `TempTree.cs` aus `tests/Aitri.Core.Tests` per `<Compile Include=… Link=…>`), `tests/Aitri.Index.Tests/SqliteTests.cs`
- Modify: `ai.TRI.sln`, `src/ai.TRI/ai.TRI.csproj` (ProjectReference `Aitri.Index`), `tools/release.ps1` (`$ownFiles` + `Aitri.Index.dll`), `THIRD-PARTY-NOTICES.md` (Zeilen für `Microsoft.Data.Sqlite.dll`, `SQLitePCLRaw.core.dll`, `SQLitePCLRaw.batteries_v2.dll`, `SQLitePCLRaw.provider.e_sqlite3.dll`, `e_sqlite3.dll` bzw. den Pfad, unter dem der Bau sie ablegt, mit Lizenz MIT / Apache-2.0 / gemeinfrei und Quelle)

**Interfaces:**
- Produces: `internal static class IndexDb { public static SqliteConnection Open(string file, bool readOnly); public static string SqliteVersion(SqliteConnection c); }` – öffnet mit `Pooling=False`, `PRAGMA journal_mode=WAL` (nur Schreiber), `PRAGMA busy_timeout=5000`, `PRAGMA foreign_keys=ON`; `Batteries_V2.Init()` einmal.

- [ ] **Step 1:** `main` (mit Stand 3) in `stand-4` mergen; `AITRI_BUILD_DIR=%LOCALAPPDATA%\Temp\aitri-build-4`, `tools\test.ps1` → alle grün (Ausgangslage).
- [ ] **Step 2: Paketversion prüfen** (online, einmal): `dotnet package search Microsoft.Data.Sqlite --exact-match --format json` nennt `10.0.16`; `dotnet list src\Aitri.Index\Aitri.Index.csproj package --include-transitive` nach dem Anlegen nennt `SQLitePCLRaw.bundle_e_sqlite3 2.1.14`. Weicht etwas ab oder gibt es 10.0.x mit Sicherheitskorrektur: den User fragen, bevor eine andere Version eingetragen wird.
- [ ] **Step 3: Failing tests:** `Sqlite_Version_AtLeast_3_34` (`Version.Parse(IndexDb.SqliteVersion(c)) >= new Version(3, 34)`); `Fts5_Trigram_FindsWordPart` (`CREATE VIRTUAL TABLE t USING fts5(x, tokenize='trigram')`, Text „Kündigungsfrist drei Monate“, `MATCH '"kündig"'` → 1 Zeile); `Fts5_Trigram_CaseInsensitive_UmlautNotFolded` („KÜNDIG“ findet, „kuendig“ nicht); `ReadOnlyConnection_CannotWrite`.
- [ ] **Step 4:** `tools\test.ps1 Index` → scheitern (Projekt fehlt); Projekt und `IndexDb` anlegen → grün.
- [ ] **Step 5:** `build.cmd release` → Inhalts- und Lizenzprüfung grün (fehlende Dateien in den Notices eintragen, bis 3b nichts meldet); Zip startet, `--selftest start` ok.
- [ ] **Step 6:** Commit „Stand 4: Projekt Aitri.Index mit SQLite (FTS5, Trigramm)“.

### Task 1: Leseprozess – mehrere Dateien je Prozess, Text für den Index

**Files:**
- Create: `src/Aitri.Core/Search/IndexText.cs` (`TextState`, `IndexText`, `IndexLimits`, `ContentTypes`, `IIndexTextReader`), `src/Aitri.Documents/DocReaderSession.cs`, `tests/Aitri.Documents.Tests/DocReaderSessionTests.cs`
- Modify: `src/Aitri.Documents/DocReaderProtocol.cs` (Version 3), `DocumentReaderHost.cs` (Schleife), `DocumentReader.cs`/`DocumentReader.Pdf.cs`/`DocumentReader.Office.cs` (`ReadIndexTextAsync`), `IsolatedDocumentReader.cs` (Antwort mit Längenrahmen), `src/Aitri.Core/Platform/IProcessLauncher.cs` (`ProcessLimits.LowPriority`), `src/Aitri.Platform.Windows/WinProcessLauncher.cs` (Prioritätsklasse im Job Object, `:632`), `tests/Aitri.Documents.Tests/RecordingLauncher.cs`

**Interfaces:**
- Produces:
  ```csharp
  public enum TextState { None, Pending, Indexed, NoTextLayer, Protected, TooLarge, Unreadable, Unsupported }   // None = kein Dokument
  public sealed record IndexText(IReadOnlyList<string> Pages, bool Paged, bool Truncated, TextState State, string? Reason);   // Paged=false: docx (eine „Seite“ ohne Nummer)
  public static class IndexLimits { public const int MaxPages = 2000; public const int MaxChars = 5_000_000; public const int FilesPerProcess = 200; }
  public static class ContentTypes {
      public static bool IsIndexed(string name);               // .pdf, .docx, .txt, .md, .csv (Text: eine „Seite“, Paged=false, Kodierung wie der Leser heute)
      public static bool IsUnsupportedDocument(string name);   // .doc .docm .dot .odt .rtf .xls .xlsx .ppt .pptx .eml .msg
      // Ruling (Controller, 2026-12-11): reine Textdateien kommen mit in den Index – das Hauptkonzept 5.5 sieht Inhaltssuche in Text vor,
      // der Leser kann sie schon, und als „nicht unterstützt“ gezählt würden sie die Lückenzeile verfälschen.
  }
  public interface IIndexTextReader { Task<IndexText> ReadAsync(string path, CancellationToken ct); }   // nie FsException für Dateifehler: State Unreadable mit Grund
  // ProcessLimits zusätzlich: bool LowPriority = false   (Windows: BELOW_NORMAL_PRIORITY_CLASS über das Job Object)
  public sealed class DocReaderSession(IProcessLauncher launcher, IFileSystem fs, string program) : IIndexTextReader, IAsyncDisposable {
      public long MemoryLimit { get; init; } = IsolatedDocumentReader.DefaultMemoryLimit;
      public TimeSpan TimeLimit { get; init; } = IsolatedDocumentReader.DefaultTimeLimit;   // je Datei, nicht je Prozess
      public bool LowPriority { get; init; }
      internal int ProcessStarts { get; }   // Testhaken
  }
  ```
- Festlegungen:
  - Protokoll v3: Anfrage bekommt nach der Version ein Byte `RequestKind` (`Content = 0`, `IndexText = 1`); jede Antwort wird mit `Int32`-Länge vorangestellt geschrieben (Rahmen), damit mehrere Antworten über eine Ausgabe gehen. `IndexText`-Antwort: `State`, `Reason`, `Paged`, `Truncated`, Seitenzahl, je Seite ein String. Prüfung beim Lesen: höchstens `IndexLimits.MaxPages` Seiten und zusammen `MaxChars` Zeichen, sonst `InvalidDataException`; `MaxAnswerBytes` = 1 024 + 3 × `MaxChars` + 4 × `MaxPages`.
  - Host: liest Anfragen in einer Schleife bis zum sauberen Ende der Eingabe (Ende vor dem ersten Byte einer Anfrage → Exit 0); `IsolatedDocumentReader` schließt die Eingabe nach seiner einen Anfrage und liest genau einen Rahmen – Verhalten für die KI-Funktionen unverändert.
  - `ReadIndexTextAsync`: PDF Seite für Seite wie `ReadPdf` (gleiches `PdfBudget`), aber jede Seite einzeln, höchstens 2 000 Seiten, Zeichen über alle Seiten höchstens 5 Mio. (danach `Truncated`); Text aller gelesenen Seiten < 50 Buchstaben (`MinTextChars`) → `NoTextLayer`; Kennwort/`PdfDocumentEncryptedException` → `Protected`; `DocumentLimitException`, Teil zu groß, Datei > `MaxFileBytes` → `TooLarge`; sonst Fehler → `Unreadable` mit der Meldung von heute. docx: eine Seite, `Paged = false`, Kennwortschutz (verschlüsseltes OLE-Paket) → `Protected`.
  - Sitzung: startet einen Prozess bei Bedarf (`LowPriority` und `Sandboxed` wie heute, `MaxRunTime = null`); je Anfrage eigene Zeitgrenze `TimeLimit` → `Kill`, Ergebnis `Unreadable` „Das Lesen dauert zu lange (über 60 s).“; Speichergrenze → `TooLarge` „braucht zu viel Speicher“; Absturz/unvollständige Antwort → `Unreadable`. Neustart (alten Prozess beenden) nach 200 Dateien, nach jeder Antwort mit `State` ∉ {`Indexed`, `NoTextLayer`} und nach jeder Grenze. Datei liest ai.TRI wie `IsolatedDocumentReader.Load`; nicht vorhanden/gesperrt → `Unreadable` mit Grund, ohne Prozess. Abbruch über `ct` beendet den Prozess.

- [ ] **Step 1: Failing tests:** `Protocol_V3_TwoRequestsOneProcess_TwoAnswers`; `Protocol_FramedAnswer_Truncated_Invalid`; `Isolated_SingleRequest_StillWorks` (alle bisherigen `IsolatedDocumentReaderTests` bleiben grün); `Session_ThreeFiles_OneProcess` (`ProcessStarts == 1`); `Session_Restart_After200Files` (201 kleine docx → `ProcessStarts == 2`); `Session_RestartAfterFailure` (kaputte PDF, dann gute → 2 Starts, gute `Indexed`); `Session_TimeLimitPerFile_NotPerProcess` (`TimeLimit = 2 s`, fünf Dateien je 1 s Arbeit über Fake-Launcher → alle gelesen; eine hängende → `Unreadable` „dauert zu lange“, nächste wieder ok); `Session_MemoryLimit_TooLarge_ThenRestart`; `IndexText_Pdf_PagesSeparate` (3 Seiten → `Pages.Count == 3`, `Paged`); `IndexText_Pdf_Over2000Pages_Truncated` (2 001 Seiten → 2 000, `Truncated`); `IndexText_Over5MioChars_Truncated`; `IndexText_Scan_NoTextLayer`; `IndexText_Encrypted_Protected`; `IndexText_Docx_OnePageNotPaged`; `IndexText_MissingFile_UnreadableWithoutProcess`; `Launcher_LowPriority_BelowNormal` (Platform.Windows.Tests: Prioritätsklasse des Kindprozesses).
- [ ] **Step 2:** `tools\test.ps1 Documents` → scheitern.
- [ ] **Step 3:** Umsetzen wie festgelegt.
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Leseprozess: mehrere Dateien je Prozess, Text je Seite für den Index“.

### Task 2: Listenquelle, Listen-Tabs, Pfade statt „Tab-Ordner + Name“, Spalte „Ordner“

**Files:**
- Create: `src/Aitri.Core/Panels/ListSource.cs` (`ListEntry`, `ListSource`), `src/Aitri.Core/Panels/OwnChanges.cs` (`PathChange`, `OwnChanges`), `src/Aitri.Core/Search/Snippet.cs`, `tests/Aitri.Core.Tests/ListTabTests.cs`, `tests/Aitri.Core.Tests/ListCommandsTests.cs`, `tests/ai.TRI.Tests/ListTabUiTests.cs`
- Modify: `src/Aitri.Core/Panels/FileItem.cs`, `DirectoryView.cs` (Schlüssel je Eintrag statt Name, `SortKey.Folder`), `PanelTab.cs`, `PanelSide.cs`, `Workspace.cs` (`OpenInOtherAsync`), `src/Aitri.Core/Commands/CommandSelection.cs`, `CoreCommands.cs`, `FileCommands.cs`, `ViewCommands.cs`, `PathText.cs`, `KeyMapTemplates.cs`, `AppServices.cs` (+ `OwnChanges Changes = new()`), `src/Aitri.Core/Operations/Job.cs` (+ `PathChanges`), `MoveJob.cs`, `DeleteJob.cs`, `RenameJob.cs`, `UndoJob.cs`, `src/Aitri.Core/Settings/AppSettings.cs` (+ `ListColumns`), `src/ai.TRI/AppRuntime.cs` (Sitzung, Weiterleitung der `PathChanges`), `UiHost.cs` (Inline-Umbenennen über den Pfad, meldet an `OwnChanges`), `MainWindow.axaml.cs`/`MainWindow.Menus.cs` (Rechtsklick über Pfade), `Services/IconCache.cs`, `Services/DragDropHandler.cs`, `Controls/FileColumns.cs`, `Controls/FileListControl*.cs`, `Controls/ColumnHeader.cs`, `Views/FilePanel.axaml(.cs)`, `Views/TabStrip.axaml.cs`, `Dialogs/ColumnsDialog.axaml.cs`

**Interfaces:**
- Produces:
  ```csharp
  public sealed record Snippet(string Text, IReadOnlyList<(int Start, int Length)> Marks, int? Page);   // Page null = ohne Seitenzahl (docx)
  public sealed record ListEntry(string Dir, FileEntry Entry, string? RelDir = null, Snippet? Hit = null, string? Note = null);   // RelDir: relativ zum Ausgangsordner ("" = darin)
  public abstract class ListSource {
      public abstract string Title { get; }          // „Suche: {0}“ / „Flach: {0}“ (L.F)
      public abstract string? BaseDir { get; }        // Ausgangsordner; null = mehrere Orte
      public virtual bool HasHits => false;           // Spalte „Fundstelle“
      public abstract Task RunAsync(Action<IReadOnlyList<ListEntry>> onChunk, CancellationToken ct);   // Strg+R führt erneut aus
  }
  // FileItem zusätzlich (Ordner-Tabs: alles null):
  public string? Dir { get; } public string? RelDir { get; } public Snippet? Hit { get; } public string? Note { get; }
  public string? FolderText { get; }   // Spalte „Ordner“: RelDir, wenn der Tab einen Ausgangsordner hat, sonst Dir
  // DirectoryView zusätzlich:
  public void SetListEntries(IEnumerable<ListEntry> entries, string? baseDir); public void AddListEntries(IReadOnlyList<ListEntry> chunk, string? baseDir);
  public bool TrySelectPath(string fullPath); public void ApplyPathChanges(IReadOnlyList<PathChange> changes, StringComparer cmp);
  public enum SortKey { Name, Ext, Modified, Size, Created, Folder }   // Folder: Ordnertext, dann Name
  // PanelTab zusätzlich:
  public ListSource? List { get; } public bool IsList => List != null;
  public Task ShowListAsync(ListSource source);              // Ordnerüberwachung aus, Filter/Markierung leer, Sortierung Folder; Path = BaseDir ?? bisheriger Path
  public Task LeaveListAsync(string? cursorPath = null);     // zurück zur Ordneransicht von Path; Cursor auf dem obersten Eintrag unter Path, der cursorPath enthält
  public Task NavigateAsync(string path, bool addToHistory = true, string? select = null);   // ersetzt die bisherige Überladung; verlässt eine Liste
  public string PathOf(FileItem item);                       // item.Dir ?? Path, dann Name
  public bool Cancelled { get; }                             // Einlesen der Liste abgebrochen (Teilliste)
  // CommandSelection zusätzlich:
  public static IReadOnlyList<string> Paths(CommandContext c); public static string? CurrentPath(CommandContext c);
  public static string? NoTargetReason(CommandContext c);    // Ziel-Panel ist ein Listen-Tab → Grund, sonst null
  public sealed record PathChange(string From, string? To);  // To null = entfernt
  public sealed class OwnChanges { public event Action<IReadOnlyList<PathChange>>? Changed; public void Report(IReadOnlyList<PathChange> c); }   // feuert auf dem Thread des Aufrufers
  // Job zusätzlich: public virtual IReadOnlyList<PathChange> PathChanges => [];   // gültig nach Completion
  // AppSettings zusätzlich: public List<string> ListColumns = ["name", "folder", "hit", "size", "modified"];
  // FileColumns zusätzlich: public const string Folder = "folder", Hit = "hit"; public static readonly IReadOnlyList<string> ListAll;   // All + Folder + Hit
  ```
- Festlegungen (Konzept 5.1):
  - `DirectoryView` führt Einträge im Listenmodus über den **vollen Pfad** (`FsPath.Combine(Dir, Name)`, Vergleich `NameComparer`), im Ordnermodus wie bisher über den Namen; Markierungen, Cursor, `AllNames` (Ordnermodus) und Summen arbeiten über diesen Schlüssel. Ein Listen-Tab hat keine Zeile „..“.
  - Alle Befehle aus 5.1 nehmen `PanelTab.PathOf`/`CommandSelection.Paths`: Ansehen (Blättern über die Dateien der Liste), Bearbeiten, Kopieren, Verschieben, Löschen, Umbenennen (inline: Zielordner = `Dir`), Mehrfach-Umbenennen (`RenameItem` mit vollem Pfad; Konfliktprüfung je Ordner – `RenamePreview.cs:111` nutzt schon `FsPath.Parent`), Pfad kopieren, Pfad/Name in Befehlszeile, Schnellansicht, Symbole, Drag & Drop (Quelle), Rückgängig (zeichnet volle Pfade ohnehin auf). „Eigenschaften“ gibt es im Code noch nicht (Hauptkonzept: Stand 5); es nimmt dann `CommandSelection.Paths`.
  - In Listen-Tabs **nicht verfügbar** mit Grund „Im Suchergebnis gibt es keinen Zielordner – mit {0} in den Ordner des Eintrags wechseln.“ (Taste von `nav.gotoFolder`; für flache Ansicht gleicher Text mit „In der flachen Ansicht …“): `file.mkdir`, `file.newFile`. Ist das **Ziel**-Panel ein Listen-Tab, sind `file.copy`/`file.move` nicht verfügbar: „Das andere Panel zeigt eine Liste – dort zuerst einen Ordner öffnen.“; Drag & Drop auf einen Listen-Tab wird abgelehnt.
  - Navigation (`nav.open` auf Ordner, Laufwerk, Schnellsprung, Favoriten, Pfad eingeben, `nav.root`) verlässt die Liste im selben Tab; `nav.parent`, `nav.back` im Listen-Tab = `LeaveListAsync(aktueller Eintrag)`; `nav.forward` nicht verfügbar.
  - Neuer Befehl `nav.gotoFolder` „Gehe zu Ordner des Eintrags“ (Kategorie Navigation, `KiDirect`, Suchwörter „ordner öffnen fundort speicherort enthaltender“): nur in Listen-Tabs mit Eintrag; neuer Tab im selben Panel mit `Dir`, Cursor auf der Datei (`NavigateAsync(dir, select: name)`). Tasten: `commander` und `mac` je `Shift+Enter`.
  - Nachführen: `AppRuntime` meldet bei jedem fertigen Auftrag (`JobQueue.Changed`, `IsFinished`) `job.PathChanges` an `Services.Changes`; Inline-Umbenennen meldet selbst. Jeder Listen-Tab wendet sie an (auf dem Dispatcher): entfernter Pfad → Eintrag weg; `From`→`To` → Eintrag mit neuem Pfad (auch alles unter einem verschobenen Ordner, Präfix ersetzen); neue Dateien erscheinen nicht. `PathChanges`: `MoveJob` aus `MovedFiles` und den obersten verschobenen Ordnern, `DeleteJob` je Pfad, der danach fehlt, `RenameJob` je erledigtem Paar, `UndoJob` die Umkehrung seiner Schritte (Moved/Renamed zurück; Copied/Created → entfernt). Änderungen durch andere Programme: erst bei Strg+R (`nav.refresh` = Quelle erneut ausführen).
  - Spalten: Listen-Tabs benutzen eine zweite `FileColumns`-Instanz über `AppSettings.ListColumns` (gleiches Breiten-Wörterbuch); „hit“ wird nur gelegt, wenn `List.HasHits`; „folder“ und „hit“ sind in Ordner-Tabs nicht wählbar (`ColumnsDialog` bietet je nach aktivem Tab `All` bzw. `ListAll`). `Folder` sortierbar (`SortKey.Folder`), `Hit` nicht; `HideOrder` für Listen: `attributes, created, ext, hit, size, modified, folder`. Zelltext Fundstelle: `S. {0}: ` + Ausschnitt (ohne Seite nur der Ausschnitt), Marks halbfett in Akzentfarbe; `Note` („Ort nicht erreichbar“) gedämpft davor.
  - Tab-Titel `List.Title`, Hinweis = Ausgangsordner; `TabStrip`-Signatur berücksichtigt den Titel. Sitzung speichert nur Ordner-Tabs (`AppRuntime.Tabs`); hätte eine Seite keinen, wird der `Path` ihres aktiven Listen-Tabs als Ordner-Tab gespeichert; `LeftActive`/`RightActive` zeigen auf den passenden gespeicherten Tab.
  - Filterzeile, Typ-Filter, Sortierung, Markieren wirken unverändert; Esc in einem Listen-Tab, der noch einliest und keinen Filter hat, bricht das Einlesen ab (`Cancelled`, Teilliste mit Hinweis in der Statuszeile „Abgebrochen – Liste unvollständig“).

- [ ] **Step 1: Failing tests (Kern):** `ListTab_SameNameTwoFolders_BothShown_KeyedByPath`; Review Focus 3: `ListTab_SameNameTwoFolders_DeleteOnlyMarkedOne` (zwei `Rechnung.pdf` in `A` und `B`, nur `B\Rechnung.pdf` markiert → `DeleteJob.Paths` enthält genau diesen Pfad; danach Sortieren nach Name, Filter „rech“ → Markierung bleibt am richtigen Eintrag); `ListTab_NoParentRow`; `ListTab_SortFolderThenName`; `ListTab_FolderText_RelativeOrFull` (mit Ausgangsordner relativ, ohne voll); `Commands_UsePathOfEntry` (Theorie über `view.file`, `edit.file`, `file.copy`, `file.move`, `file.delete`, `file.rename`, `file.multiRename`, `nav.copyPath`, `cmdline.insertPath`, `file.openDefault` → Pfade aus `Dir`); `Mkdir_InListTab_Unavailable_WithReason` (Text nennt die Taste von `nav.gotoFolder`); `Copy_TargetIsListTab_Unavailable_WithReason`; `GotoFolder_OpensNewTab_CursorOnFile`; `NavParent_InListTab_LeavesToBaseFolder_CursorOnContainingFolder`; `OwnChanges_Move_UpdatesEntry_Delete_RemovesEntry_FolderMove_RewritesPrefix`; `UndoJob_PathChanges_Reverse`; `Refresh_InListTab_RerunsSource`; `Session_ListTabsNotSaved_ActiveIndexAdjusted`; `KeyMaps_GotoFolder_ShiftEnter_BothTemplates_NoConflict`.
- [ ] **Step 2: Failing tests (UI):** `ListTab_ShowsTitleAndFolderColumn`; `ListTab_ColumnsDialog_OffersFolderAndHit_FolderTabDoesNot`; `ListTab_EscWhileLoading_CancelsKeepsPartial_ShowsHint`; `ListTab_DragDropOntoList_Rejected`; `ListTab_InlineRename_RenamesInEntryFolder`.
- [ ] **Step 3:** `tools\test.ps1 Core`, `tools\test.ps1 ai.TRI` → scheitern.
- [ ] **Step 4:** Umsetzen; `tools\lang.ps1`, englische Texte.
- [ ] **Step 5:** `tools\test.ps1` → grün; `--selftest perf` aus dem Debug-Bau unverändert innerhalb der Grenzen (Schlüssel über Namen im Ordnermodus darf nicht langsamer werden).
- [ ] **Step 6:** Commit „Listen-Tabs: Listenquelle, Befehle über den Pfad des Eintrags, Spalte Ordner, Gehe zu Ordner“.

### Task 3: Flache Ansicht (Strg+B)

**Files:**
- Create: `src/Aitri.Core/Search/TreeWalker.cs`, `src/Aitri.Core/Panels/FlatSource.cs`, `tests/Aitri.Core.Tests/TreeWalkerTests.cs`, `FlatSourceTests.cs`, `tests/ai.TRI.Tests/FlatViewUiTests.cs`
- Modify: `src/Aitri.Core/Commands/ViewCommands.cs` (`view.flat`), `KeyMapTemplates.cs`, `src/Aitri.Core/Settings/AppSettings.cs` (+ `SearchSettings Search`, siehe unten)

**Interfaces:**
- Consumes: `ListSource`, `ListEntry`, `PanelTab.ShowListAsync/LeaveListAsync` (Task 2).
- Produces:
  ```csharp
  public sealed record WalkRules(bool SkipHidden, IReadOnlyList<string> ExcludedDirs);   // ExcludedDirs: volle Pfade
  public sealed record WalkItem(string Dir, FileEntry Entry);
  public static class TreeWalker {
      // Dateien und (mit includeDirs) Ordner unter root, Ordner vor ihrem Inhalt; nie über Links/Junctions (FileEntry.IsLink);
      // versteckte/System-Ordner und $RECYCLE.BIN mit SkipHidden übersprungen (ArchiveIndex.IsHiddenFolder); Lesefehler eines Ordners → onError, weiter
      public static IEnumerable<WalkItem> Walk(IFileSystem fs, string root, WalkRules rules, bool includeDirs, Action<string, FsException>? onError, CancellationToken ct);
  }
  public sealed class SearchSettings {   // AppSettings.Search
      public List<SearchLocation> Locations = []; public bool SkipHidden = true; public bool ArchiveHintShown;
  }
  public sealed class SearchLocation { public string Path = ""; public List<string> Excluded = []; }
  public sealed class FlatSource(IFileSystem fs, string root, WalkRules rules) : ListSource {   // Task 6 ergänzt den Index
      public const int ChunkSize = 2000;   // Title „Flach: {Ordnername}“, BaseDir = root
  }
  ```
- Festlegungen (Konzept 5.4): nur Dateien; `RelDir` relativ zu `root`; Teillisten alle `ChunkSize` Einträge bzw. 100 ms; Abbruch (Esc) → Teilliste. `view.flat` „Flache Ansicht“ (Ansicht, `KiDirect`, Suchwörter „flach alle dateien unterordner rekursiv“): auf einem Ordner-Tab → `ShowListAsync(new FlatSource(…))`, auf einem flachen Listen-Tab → `LeaveListAsync(aktueller Eintrag)`, auf einem Suchergebnis nicht verfügbar („Die flache Ansicht gilt für Ordner.“). Tasten `commander` `Ctrl+B`, `mac` `Meta+B`.

- [ ] **Step 1: Failing tests:** `Walk_SkipsLinksAndJunctions` (echte Junction im `TempTree` über `mklink /J`; Fake: `IsLink`); `Walk_HiddenFolders_SkippedBySetting_ShownWhenOff`; `Walk_ExcludedDir_Skipped`; `Walk_UnreadableFolder_ReportedAndContinues`; `Walk_Cancel_StopsPromptly`; `Flat_OnlyFiles_RelDirSet`; `Flat_Cancel_PartialList`; `Flat_100kFiles_AllLoaded_SortFolderThenName` (FakeFileSystem, 100 Ordner × 1 000 Dateien; die Zeitgrenzen prüft der Selbsttest, Task 15); `FlatCommand_ToggleBack_CursorOnContainingFolder`; `FlatCommand_OnSearchTab_UnavailableWithReason`; `Settings_Search_DefaultsAndRoundTrip`; UI: `CtrlB_TogglesFlatAndBack`; `CtrlB_EscCancels_PartialHint`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün; `tools\lang.ps1`.
- [ ] **Step 5:** Commit „Flache Ansicht (Strg+B) mit gemeinsamem Ordnerdurchlauf“.

### Task 4: Kopieren und Verschieben aus Listen-Tabs – flach und „Ordnerstruktur beibehalten“

**Files:**
- Modify: `src/Aitri.Core/Operations/CopyRequest.cs`, `CopyPlan.cs` (`PlanItem.SourceIndex`), `FileCopier.cs` (Zielordner je oberstem Eintrag, mehrere angelegte Wurzeln), `CopyJob.cs`, `MoveJob.cs`, `OpChecks.cs`, `src/Aitri.Core/Commands/FileCommands.cs`, `src/ai.TRI/Dialogs/CopyDialog.axaml(.cs)`
- Test: `tests/Aitri.Core.Tests/CopyFromListTests.cs`, `tests/ai.TRI.Tests/CopyDialogListTests.cs`

**Interfaces:**
- Consumes: `CommandSelection.Paths`, `FileItem.RelDir`, `ListSource.BaseDir` (Task 2).
- Produces:
  ```csharp
  public sealed record CopyRequest(IReadOnlyList<string> Sources, string TargetDir, CopyDefaults Options, bool Move, bool StartNow,
      bool RecordUndo = true, IReadOnlyList<string>? TargetSubdirs = null, bool FromList = false);
  // TargetSubdirs: je Quelle (gleiche Länge) der Unterordner unter TargetDir, relativ, "" = direkt; null = flach.
  // FromList: der Dialog zeigt den Schalter „Ordnerstruktur beibehalten“ (Vorgabe aus); FileCommands füllt TargetSubdirs aus RelDir erst, wenn er an ist.
  public string TargetFor(int sourceIndex);   // Methode an CopyRequest
  ```
- Festlegungen (Konzept 5.1): Standard flach – alle markierten Dateien direkt in `TargetDir`, gleiche Namen laufen in den üblichen Konfliktdialog (`FileCopier.ResolveConflictAsync`). Mit Schalter: `TargetSubdirs[i] = RelDir` des Eintrags; bei Suche über mehrere Orte (`BaseDir == null`) setzt `SearchSource` `RelDir` = Name des Suchorts + relativer Pfad (Task 7). `OpChecks.Validate` prüft jede Quelle gegen ihr Ziel; ein `TargetSubdirs`-Eintrag mit `..`, Wurzel oder ungültigem Namen bricht ab. Fehlende Ordner legt `FileCopier.EnsureTree` je verschiedenem Ziel an; jeder neu angelegte oberste Ordner wird als `UndoStepKind.Created` aufgezeichnet, alles in **einer** Aktion; `MoveJob` verschiebt je Quelle in `TargetFor(i)`.

- [ ] **Step 1: Failing tests:** `CopyFromList_Flat_AllInTarget`; `CopyFromList_SameNames_ConflictAskedPerFile` (zwei `Rechnung.pdf` → zweite Rückfrage, „Umbenennen“ ergibt `Rechnung (2).pdf`); `CopyFromList_KeepStructure_CreatesFolders_OneUndoAction` (`A\x.pdf`, `B\C\y.pdf` → Ziel `A\x.pdf`, `B\C\y.pdf`; `UndoJournal` hat genau eine Aktion; Rücknahme entfernt Dateien und angelegte Ordner); `MoveFromList_KeepStructure_SameVolumeAndAcrossVolumes`; `KeepStructure_ExistingFolder_Merged_NotRecordedAsCreated`; `TargetSubdir_WithDotDot_Rejected`; `CopyFromFolderTab_Unchanged` (bisherige Kopiertests grün); UI: `CopyDialog_ListTab_ShowsKeepStructureSwitch_DefaultOff`; `CopyDialog_FolderTab_NoSwitch`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün; `tools\lang.ps1`.
- [ ] **Step 5:** Commit „Kopieren/Verschieben aus Listen-Tabs: flach oder mit Ordnerstruktur, eine Rückgängig-Aktion“.

### Task 5: Suchindex – Speicher, Ort, Sperre, Beschädigung

**Files:**
- Create: `src/Aitri.Core/Search/ISearchIndex.cs` (`IndexedFile`, `IndexRoot`, `IndexPlace`, `ISearchIndex`), `src/Aitri.Index/IndexStore.cs`, `IndexStore.Schema.cs`, `IndexLock.cs`, `tests/Aitri.Index.Tests/IndexStoreTests.cs`, `IndexPlaceTests.cs`
- Modify: `tests/Aitri.Core.Tests/SettingsTests.cs` (Index nie in `settings.json`)

**Interfaces:**
- Consumes: `IndexText`, `TextState`, `ContentTypes` (Task 1); `IndexDb` (Task 0); `FileLock.TryAcquire`.
- Produces:
  ```csharp
  public sealed record IndexedFile(long Id, string Path, FileEntry Entry, TextState State, string? Reason, bool Truncated, bool Ocr, string? Sha);
  public sealed record IndexRoot(string Path, IReadOnlyList<string> Excluded, bool Complete, bool Reachable, long Files, long Documents, long Pending);
  public sealed record IndexPlace(string Dir, bool Fallback) {   // Fallback: Einstellungsort auf Netz-/Wechsellaufwerk
      public static IndexPlace Resolve(string settingsDir, IFileSystem fs, string localAppDataDir);   // <settings>/Index bzw. <localAppData>/ai.TRI/Index
      public string DbFile { get; } public string OcrDir { get; } }                                   // index.db, Ocr
  public interface ISearchIndex : IDisposable {
      IndexPlace Place { get; } bool IsWriter { get; }
      IReadOnlyList<IndexRoot> Roots(); IndexRoot? RootOf(string path);
      IEnumerable<IndexedFile> FilesUnder(string dir, CancellationToken ct);              // rekursiv, Ordnerweise sortiert
      IReadOnlySet<long> FilesContaining(string literal, IReadOnlyList<string> scopes, CancellationToken ct);   // literal ≥ 3 Zeichen, über FTS5
      IReadOnlySet<long> AllTextFiles(IReadOnlyList<string> scopes, CancellationToken ct);  // für Suchen nur mit kurzen Wörtern
      IndexedFile? Get(long id); IReadOnlyList<string>? PageTexts(string path);
      long SizeBytes();
  }
  public sealed class IndexStore : ISearchIndex {   // Aitri.Index
      public static IndexStore Open(IndexPlace place, IFileSystem fs, bool writer, out string? notice);   // notice: übersetzter Hinweis (beschädigt, umbenannt)
      public void AddRoot(string path, IReadOnlyList<string> excluded); public void RemoveRoot(string path);   // RemoveRoot löscht Zeilen und verwaiste Ocr-Dateien
      public void SetRootState(string path, bool? complete, bool? reachable);
      public bool UpsertMeta(string path, FileEntry e);                 // true = Text muss (neu) gelesen werden (Dokument neu, Größe oder Zeit geändert)
      public void SetText(string path, IndexText t, string? sha, bool ocr);
      public void Remove(string path); public void Move(string from, string to);   // Datei oder ganzer Teilbaum
      public IReadOnlyList<IndexedFile> PendingTexts(int max); public void Clear();
  }
  public static class IndexLock { public static IDisposable? TryAcquireWriter(IndexPlace p); }   // <Dir>/writer.lock
  ```
- Festlegungen (Konzept 5.2):
  - Schema (`PRAGMA user_version = 1`): `roots(id, path UNIQUE, excluded_json, complete, reachable)`; `files(id, root_id → roots ON DELETE CASCADE, dir, name, ext, size, mtime_ticks, attrs, state, reason, truncated, ocr, sha, UNIQUE(root_id, dir, name))`, Indizes auf `(root_id, dir)`, `name`, `ext`, `size`, `mtime_ticks`; `pages(id, file_id → files ON DELETE CASCADE, page, text)`; `pages_fts USING fts5(text, content='pages', content_rowid='id', tokenize='trigram')` mit Triggern für Einfügen/Löschen/Ändern. `dir` ist der volle Ordnerpfad, Vergleiche über `NameComparer` (Windows: `COLLATE NOCASE` reicht nicht für Nicht-ASCII → eigene Kollation `aitri` über `SqliteConnection.CreateCollation` mit `fs.NameComparer`).
  - Ort: `<Einstellungsort>/Index`, wenn `!fs.IsNetwork(settingsDir)` und das Laufwerk laut `fs.Drives()` nicht `Removable` ist; sonst `<localAppDataDir>/ai.TRI/Index` (ai.TRI übergibt unter Windows `%LOCALAPPDATA%`), `Fallback = true`.
  - Schreiber: nur wer `IndexLock.TryAcquireWriter` hält, öffnet schreibend; alle anderen `readOnly` (WAL erlaubt gleichzeitiges Lesen über Prozesse).
  - Beschädigt (`SqliteException` mit Code 11/26 beim Öffnen, `PRAGMA quick_check` ≠ `ok`, unbekannte `user_version`): nur der Schreiber benennt `index.db` (samt `-wal`, `-shm`) in `index.defekt-<yyyyMMdd-HHmmss>.db` um, legt eine neue an, alle Suchorte `Complete = false`, Hinweis „Der Suchindex war beschädigt und wird neu aufgebaut. Die alte Datei liegt unter {0}.“; ein Leser bekommt keinen Index (null) und den Hinweis „Der Suchindex ist gerade nicht lesbar – gesucht wird ohne Index.“ Nie still verworfen.

- [ ] **Step 1: Failing tests:** `Place_LocalSettings_IndexNextToSettings`; `Place_NetworkSettings_LocalAppData` (`FakeFileSystem.NetworkTest`); `Place_RemovableSettings_LocalAppData` (`DriveList` mit `Removable`); `Store_UpsertMeta_NewDocument_NeedsText_SameAgain_False_ChangedSize_True`; `Store_SetText_PagesSearchable_ByWordPart` („kündig“ in Seite 2 → Datei-Id); `Store_CaseInsensitive_UmlautsNotFolded`; `Store_Move_Subtree_PathsUpdated_TextKept`; `Store_Remove_Subtree`; `Store_RemoveRoot_DeletesRowsAndOrphanOcr` (Ocr-Datei, die nur dieser Suchort benutzt, ist weg; eine geteilte bleibt); `Store_TwoReaders_OneWriter_Concurrent`; `Lock_SecondWriter_Null_FreeAfterDispose`; `Store_Corrupt_RenamedNotDiscarded_NoticeShown_RootsIncomplete`; `Store_Corrupt_ReaderGetsNull_WithNotice`; `Store_UnknownUserVersion_TreatedAsCorrupt`; `Store_NonAsciiCaseInsensitivePaths` (`ÄRGER.pdf` = `ärger.pdf`); `Settings_NeverContainIndexData`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün.
- [ ] **Step 5:** Commit „Suchindex: SQLite-Speicher mit FTS5, Ort, Schreibsperre, Beschädigung“.

### Task 6: Indexer – Erstaufbau, Überwachung, Abgleich, nicht erreichbare Orte

**Files:**
- Create: `src/Aitri.Core/Search/ReaderPool.cs`, `src/Aitri.Core/Search/OcrStore.cs`, `src/Aitri.Core/Search/IIndexControl.cs`, `src/Aitri.Index/Indexer.cs`, `src/Aitri.Index/SearchHost.cs`, `tests/Aitri.Index.Tests/IndexerTests.cs`, `SearchHostTests.cs`, `tests/Aitri.Core.Tests/ReaderPoolTests.cs`
- Modify: `src/Aitri.Core/Platform/IShell.cs` (+ `WatchTree`), `src/Aitri.Platform.Windows/WinDirWatcher.cs` (rekursiv), `WinShell.cs`, alle `IShell`-Fakes (`FakeShell`, `StubShell`, `FakePlatform`/`HangingPlatform`/`MappedPlatform` der UI-Tests; vollständige Liste per `grep -rn ": IShell" tests`), `src/Aitri.Core/Commands/AppServices.cs` (+ `ISearchIndex? Index`, `IIndexControl? IndexControl`, `ReaderPool? Readers`), `src/ai.TRI/Startup.cs`, `AppRuntime.cs`, `MainWindow.axaml.cs` (Start/Ende), `Views/QueueBar.axaml(.cs)` (Indexstand), `src/Aitri.Core/Commands/CoreCommands.cs` (`index.update`), `src/Aitri.Core/Panels/FlatSource.cs` (+ Parameter `ISearchIndex? index = null`) und `ViewCommands.cs` (`view.flat` übergibt `Services.Index`)

**Interfaces:**
- Consumes: Tasks 1, 3, 5.
- Produces:
  ```csharp
  // IShell zusätzlich: IDirWatcher WatchTree(string dir);   // DirChange.Name/OldName relativ zu dir, mit Trennzeichen
  public sealed class ReaderPool(Func<IIndexTextReader> create, int slots = 2) : IAsyncDisposable {
      public Task<IndexText> ReadAsync(string path, bool interactive, CancellationToken ct);   // interactive (Suche ohne Index) hat Vorrang vor dem Indexer
  }
  public sealed class OcrStore(string ocrDir) {   // Dateien <sha256 hex klein>.txt, Seiten mit \f getrennt, UTF-8, atomar (.tmp + Umbenennen)
      public IReadOnlyList<string>? TryRead(string sha); public void Write(string sha, IReadOnlyList<string> pages); public IEnumerable<string> AllShas(); public void Delete(string sha); }
  public sealed record IndexProgress(bool Running, bool Paused, int Done, int Total, string? Root);
  public interface IIndexControl {
      bool IsWriter { get; } IndexProgress Progress { get; } event Action? Changed;
      Task UpdateNowAsync(); void Pause(); void Resume();
      Task AddLocationAsync(SearchLocation l); Task RemoveLocationAsync(string path); Task DeleteIndexAsync(string? location);   // null = gesamt
  }
  public sealed class Indexer(IndexStore store, IPlatform platform, ReaderPool readers, OcrStore ocr, IClock clock, Func<SearchSettings> settings) : IAsyncDisposable {
      public static readonly TimeSpan ReconcileEvery = TimeSpan.FromMinutes(15), RootTimeout = TimeSpan.FromSeconds(10), WatchDelay = TimeSpan.FromSeconds(2);
      public void Start(); public Task ReconcileAsync(string? root, CancellationToken ct);
  }
  public sealed class SearchHost : IIndexControl, IAsyncDisposable {   // Schreibsperre, Übernahme, Leser/Schreiber
      public static SearchHost Start(IndexPlace place, IPlatform platform, ReaderPool readers, IClock clock, Func<SearchSettings> settings, Action<string> notice);
      public ISearchIndex? Index { get; } public static readonly TimeSpan TakeOverPoll = TimeSpan.FromSeconds(30); }
  ```
- Festlegungen (Konzept 5.2):
  - Erstaufbau nach `AddLocationAsync`: Durchlauf mit `TreeWalker` (Regeln `SkipHidden`, `Excluded` des Suchorts), alle Dateien mit Metadaten, dann Text der Dokumente (`ContentTypes.IsIndexed`) über den `ReaderPool` mit `interactive: false`; Dateien aus `IsUnsupportedDocument` bekommen `Unsupported`, alle übrigen `None`. Worker-Threads mit `ThreadPriority.BelowNormal`, Leseprozesse mit `LowPriority`. Fortschritt „Index: {0} von {1}“ (Dokumente, Tausenderpunkt) in der Statuszeile (`QueueBar`), anhaltbar (`Pause`/`Resume`, auch per Klick). `Complete` erst nach dem letzten Text.
  - Dokument ohne Textebene: SHA-256 der Datei (gelesen über `fs.OpenRead` im Hauptprozess, nur Hash) → steht sie im `OcrStore`, Text von dort (`ocr = true`, `Indexed`), sonst `NoTextLayer`, Hash gespeichert. Der Schreiber überwacht `OcrDir` (`IShell.Watch`) und übernimmt neue Dateien für alle Einträge mit diesem Hash.
  - Überwachung: `WatchTree` je Suchort, Änderungen 2 s gebündelt; geändert/neu → `UpsertMeta` (+ Text bei Bedarf), gelöscht → `Remove`, umbenannt → `Move`; Overflow → Abgleich dieses Suchorts.
  - Abgleich beim Start und alle 15 Minuten (über `IClock`): voller Durchlauf, Vergleich Größe/Änderungszeit, verschwundene Einträge entfernen. **Kein Überspringen von Ordnern** (Review Focus 1).
  - Erreichbarkeit: `Stat(root)` mit `RootTimeout`; null, Fehler oder Zeitüberschreitung → `Reachable = false`, nichts entfernt, Überwachung aus; nächster Abgleich prüft erneut, erreichbar → Abgleich und Überwachung.
  - Flache Ansicht aus dem Index (Konzept 5.4): liegt `root` in einem Suchort mit `Complete`, kommt die Liste zuerst aus `FilesUnder` (sofort) und wird danach durch den Durchlauf ersetzt (ein `SetListEntries`, Markierungen bleiben über den Pfad).
  - Nur der Schreiber (`IndexLock`) baut auf, überwacht und gleicht ab; weitere Fenster öffnen lesend und versuchen alle 30 s die Übernahme. Der Infobereich-Prozess (`--tray`) startet keinen `SearchHost` (Konzept 5.2, 8).
  - Neuer Befehl `index.update` „Index jetzt aktualisieren“ (Palette, Suchwörter „index suchindex aktualisieren neu einlesen“): Schreiber → `UpdateNowAsync`; Leser → „Der Index wird von einem anderen ai.TRI-Fenster gepflegt.“

- [ ] **Step 1: Failing tests:** `Pool_AtMostTwoConcurrent_Total`; `Pool_InteractiveBeforeBackground`; `FirstBuild_MetadataAllFiles_TextForPdfDocx_UnsupportedMarked`; `FirstBuild_ProgressCounts_PauseResume`; `FirstBuild_SearchPossibleWhileIncomplete` (`Complete == false`, gelesene Dokumente schon findbar); `Watch_Changed_Reread_Deleted_Removed_Renamed_Moved`; `Watch_Overflow_ReconcilesRoot`; Review Focus 1: `Reconcile_FileChangedInPlaceWhileClosed_Reread` (Datei-Inhalt und Zeit geändert, Ordnerzeit zurückgesetzt, neuer `Indexer` → neuer Text); `Reconcile_EveryFifteenMinutes_FakeClock`; `Reconcile_DeletedWhileClosed_Removed`; Review Focus 2: `Reconcile_HangingRoot_UnreachableAfter10s_NothingDeleted` (`FakeFileSystem.Block`); `Reconcile_RootBack_Reconciled`; `Ocr_KnownSha_UsedInsteadOfNoTextLayer`; `Ocr_NewFile_IngestedForAllCopies`; `Host_SecondInstance_ReadOnly_TakesOverAfterFirstDisposed`; `Host_TrayProcess_NoIndex` (ai.TRI.Tests: `--tray` legt keinen `SearchHost` an); `IndexUpdate_Reader_ShowsReason`; `Flat_FromIndex_ThenReplacedByWalk_MarksKept`; `WatchTree_Windows_ReportsNestedRelativeNames` (Platform.Windows.Tests).
- [ ] **Step 2–4:** scheitern → umsetzen → grün; `tools\lang.ps1`.
- [ ] **Step 5:** Commit „Indexer: Erstaufbau, Überwachung, Abgleich, nicht erreichbare Orte, ein Schreiber“.

### Task 7: Suchsprache und Suchlauf (mit und ohne Index)

**Files:**
- Create: `src/Aitri.Core/Search/TextQuery.cs`, `TextMatcher.cs`, `SearchQuery.cs`, `SearchGaps.cs`, `SearchEngine.cs`, `SearchSource.cs`, `IEverything.cs`, `tests/Aitri.Core.Tests/TextQueryTests.cs`, `TextMatcherTests.cs`, `SearchEngineTests.cs` (Kern, Fake-Index), `tests/Aitri.Index.Tests/IndexSearchTests.cs` (echter Index)

**Interfaces:**
- Consumes: `ISearchIndex` (Task 5), `ReaderPool` (Task 6), `TreeWalker` (Task 3), `FilterCriteria`, `ListSource`/`ListEntry`/`Snippet` (Task 2).
- Produces:
  ```csharp
  public sealed record TextTerm(string Text, bool Phrase, bool Negated);
  public sealed record TextQuery(IReadOnlyList<IReadOnlyList<TextTerm>> Groups) {   // UND über Gruppen, ODER in einer Gruppe; verneinte Begriffe je eigene Gruppe
      public static TextQuery Parse(string input, string language); public bool IsEmpty { get; } }
  public static class TextMatcher {
      public static bool Matches(TextQuery q, IReadOnlyList<string> pages);   // ganzes Dokument
      public static Snippet? FirstSnippet(TextQuery q, IReadOnlyList<string> pages, bool paged);   // ±60 Zeichen um den ersten Treffer, Marks aller positiven Begriffe darin
  }
  public enum NameMode { Pattern, Contains, Regex }
  public enum SearchWhere { CurrentFolder, AllLocations, MarkedFolders }
  public sealed record SearchQuery(string Text, string Name, NameMode NameMode, FilterCriteria? Criteria, FileAttributes AttributesSet,
      SearchWhere Where, IReadOnlyList<string> Folders, bool UseIndex);
  public enum GapReason { NoTextLayer, Protected, TooLarge, Unsupported, Unreadable, Unreachable, IndexIncomplete }
  public sealed class SearchGaps { public void Add(GapReason r, string path); public int Count { get; } public IReadOnlyDictionary<GapReason, IReadOnlyList<string>> ByReason { get; } public event Action? Changed; }
  public sealed record SearchHit(string Path, FileEntry Entry, Snippet? Hit, bool Unreachable);
  public interface IEverything { bool IsRunning(); IAsyncEnumerable<string> FindNamesAsync(string pattern, IReadOnlyList<string> scopes, CancellationToken ct); }
  public sealed class SearchEngine(IFileSystem fs, ISearchIndex? index, ReaderPool? readers, IEverything? everything, SearchSettings settings) {
      public Task RunAsync(SearchQuery q, Action<IReadOnlyList<SearchHit>> onHits, SearchGaps gaps, CancellationToken ct); }
  public sealed class SearchSource(SearchEngine engine, SearchQuery q, string termForTitle) : ListSource {   // HasHits = Text nicht leer
      public SearchGaps Gaps { get; } public TimeSpan Elapsed { get; } public int HitCount { get; } public bool UsedIndex { get; } }
  ```
- Festlegungen (Konzept 5.3):
  - Grammatik von `Parse` (Zeichen ohne Sonderbedeutung bleiben wörtlich – Review Focus 4):
    ```text
    query  := group (WS group)*
    group  := term (WS OR WS term)*          OR = "oder" (ohne Groß/Klein); bei language "en" zusätzlich "or"
    term   := ["-"] (phrase | word)          "-" nur am Wortanfang und vor mindestens einem Zeichen; "-" allein ist ein Wort
    phrase := '"' chars '"'                  ohne schließendes '"' gilt der Rest als Phrase; leere Phrase entfällt
    word   := Zeichen bis WS bzw. '"'
    ```
    „oder“ am Anfang, am Ende oder doppelt gilt als Wort. Ein verneinter Begriff in einer ODER-Kette wird eigene verneinte Gruppe (`-a oder b` = NICHT a UND b).
  - Vergleich: ohne Groß/Klein (`CompareInfo.IndexOf` mit `CompareOptions.IgnoreCase`, keine Umlautfaltung: „ä“ ≠ „ae“). Begriffe ab 3 Zeichen als Wortteil; kürzere (auch in Phrasen nicht) nur als ganzes Wort (Nachbarzeichen kein Buchstabe/keine Ziffer). Phrase = Wortfolge als Teilzeichenfolge (Leerraum-Folgen gleich behandelt).
  - Mit Index: je Begriff ≥ 3 Zeichen `FilesContaining(literal)` (Phrase als ein Literal; FTS-Ausdruck immer als in `"…"` gequotetes Literal mit verdoppelten `"` – nie Nutzertext als FTS-Syntax), Mengen nach Gruppen verknüpft; nur kurze Begriffe → `AllTextFiles`; danach jede Kandidatendatei mit `TextMatcher.Matches` über `PageTexts` geprüft und Ausschnitt gebildet. Name/Größe/Datum/Typ/Attribute über `IndexedFile` vorgefiltert (`FilterCriteria.Selects`, `NameMode`). Treffer stückweise (alle 50 bzw. 100 ms).
  - Ohne Index (Schalter aus oder Ort ohne Index): `TreeWalker`, Kandidaten nach Name/Größe/Datum/Typ vorgefiltert, Dokumente über `ReaderPool.ReadAsync(interactive: true)`, dann `TextMatcher`. Gleiches Ergebnis wie mit Index (Test über dieselben Dateien).
  - Wo: `CurrentFolder` (mit Unterordnern) – liegt der Ordner in einem Suchort, Index, sonst ohne; `AllLocations` – alle Suchorte; `MarkedFolders` – je Ordner wie `CurrentFolder`.
  - Lücken nur bei nicht leerem Text: `NoTextLayer`, `Protected`, `TooLarge`, `Unreadable` aus dem Zustand; `Unsupported` für `IsUnsupportedDocument`, die durch die Vorfilter kommen; `IndexIncomplete` je Dokument mit `Pending`; `Unreachable` je nicht erreichbarem Ort (ohne Index) – mit Index werden Treffer aus nicht erreichbaren Suchorten gezeigt und mit `Unreachable` (Hinweis „Ort nicht erreichbar“) gekennzeichnet.
  - Everything: ist `everything?.IsRunning()` und der Ort hat keinen Index, beantwortet es die Namenssuche (`Name` → Muster); mit Text filtert die Inhaltssuche nur diese Treffer. Ohne Everything unverändert.
  - `SearchSource`: Titel „Suche: {0}“ (Text, sonst Name), `BaseDir` = Ordner bei `CurrentFolder`, sonst null; `RelDir` bei mehreren Orten = Name des Suchorts + relativer Pfad (Task 4). Abbruch: bisher Gefundenes bleibt.

- [ ] **Step 1: Failing tests (Sprache):** `Parse_AllWords_And`; `Parse_Phrase`; `Parse_Negation`; `Parse_Oder_EitherSuffices`; `Parse_Or_OnlyInEnglish`; `Parse_OderAtStartOrEnd_IsWord`; `Parse_UnclosedQuote_RestIsPhrase`; `Parse_DashAlone_IsWord`; Review Focus 4: `Query_FtsSyntaxCharacters_Literal` (`R-1043`, `AND`, `NEAR(`, `col:wert`, `"a"b`, `*` – mit Index kein Fehler, Treffer = ohne Index); `Match_CaseInsensitive` („VERTRAG“ findet „Vertrag“, „ÄNDERUNG“ findet „Änderung“); `Match_AeNotEqualsUmlaut`; `Match_WordPartFrom3` („kündig“ findet „Kündigungsfrist“); `Match_ShortWordWholeOnly` („ab“ findet „ab 2024“, nicht „Abrechnung“); `Match_WordsAcrossPages_AllMustOccur`; `Snippet_PageNumber_AndMarks` („S. 2“); `Snippet_Docx_NoPage`.
- [ ] **Step 2: Failing tests (Suche):** `Engine_Index_Hits_WithFolderNameSnippet`; `Engine_NoIndex_SameHitsAsIndex` (gleiche Testdateien, beide Wege); `Engine_NameSizeDateTypeAttributes_FilterCriteria`; `Engine_Gaps_ByReason` (Scan, verschlüsselt, zu groß, .doc, kaputt, Pending → je Grund gezählt); `Engine_NameOnly_NoContentGaps`; `Engine_UnreachableRoot_HitsMarked`; `Engine_FolderWithoutIndex_SearchesWithoutIndex`; `Engine_Everything_AnswersNames_ContentFiltersThose` (Fake); `Engine_HitsStreamed_FirstChunkBeforeEnd`; Review Focus 2: `Search_HangingFolder_CancelKeepsHits`; `Source_TitleBaseDirRelDir_MultiRoot`; Index (echt): `IndexSearch_SameResultsAsMatcher_OnGeneratedData` (1 000 Dokumente direkt über `IndexStore`; die Zeitgrenzen 300 ms / 1 s prüft der Selbsttest, Task 15).
- [ ] **Step 3–4:** scheitern → umsetzen → grün; `tools\lang.ps1`.
- [ ] **Step 5:** Commit „Suche: Suchsprache, Suchlauf mit und ohne Index, Lücken“.

### Task 8: Everything-Anbindung (Entscheidung und Umsetzung)

**Files:**
- Create: `src/Aitri.Platform.Windows/EverythingClient.cs`, `tests/Aitri.Platform.Windows.Tests/EverythingTests.cs`
- Modify: `src/Aitri.Core/Platform/IPlatform.cs` (+ `IEverything? Everything { get; }`), `WindowsPlatform.cs`, alle `IPlatform`-Fakes mit `null` (`FakePlatform`/`TestPlatform` in `tests/Aitri.Core.Tests/FakeFileSystem.cs` und `FaultyFileSystem.cs`, `FakePlatform`, `HangingPlatform`, `ShotTests.MappedPlatform` in `tests/ai.TRI.Tests`; vollständig per `grep -rn ": IPlatform" tests`), `src/ai.TRI/Startup.cs` (`SearchEngine` bekommt `platform.Everything`), `THIRD-PARTY-NOTICES.md`/`README.md` (je nach Entscheidung)

**Interfaces:**
- Consumes: `IEverything` (Task 7).
- Produces: `sealed class EverythingClient : IEverything` (Windows).

- [ ] **Step 1: Lizenz klären (Hauptkonzept 3 und 5.11, Entscheidung des Umsetzers):** Lizenztexte lesen: Everything-SDK (`https://www.voidtools.com/support/everything/sdk/`, Datei `Everything-SDK.zip` → Lizenzhinweis im Zip/Kopf von `Everything.h`), `es.exe` (`https://github.com/voidtools/ES`, Datei `LICENSE`), IPC-Beschreibung (`https://www.voidtools.com/support/everything/sdk/ipc/`). Reihenfolge der Wege: **(a)** eigene IPC-Anbindung (`WM_COPYDATA` an das Fenster der laufenden Everything-Instanz, nur Protokoll, keine fremde Datei ausgeliefert); **(b)** `es.exe` aus dem Programmordner von Everything aufrufen, wenn vorhanden (nichts ausgeliefert); **(c)** SDK-DLL ausliefern nur bei MIT/BSD/Apache-gleichwertiger Lizenz. Ergebnis mit Quelle in den Bericht und – bei (c) – in `THIRD-PARTY-NOTICES.md`. Ist keiner der Wege eindeutig erlaubt: **anhalten und den User fragen**.
- [ ] **Step 2: Failing tests:** `Everything_NotRunning_IsRunningFalse_NoException`; `Everything_Running_FindsKnownFile` (`Assert.Skip`, wenn Everything nicht läuft); `Everything_ScopesRespected` (nur Pfade unter den Orten); `Everything_Cancel_Stops`; `Everything_AnswerMalformed_TreatedAsUnavailable`.
- [ ] **Step 3–4:** scheitern → umsetzen (gewählter Weg; Aufrufe nie auf dem UI-Thread; Zeitgrenze 2 s je Anfrage, danach „nicht verfügbar“) → grün.
- [ ] **Step 5:** Commit „Everything: Namenssuche über die laufende Instanz (Weg: …)“.

### Task 9: Such-Overlay, Ergebnis-Tab, Lückenzeile, F3 mit Suchbegriff

**Files:**
- Create: `src/ai.TRI/Dialogs/SearchDialog.axaml(.cs)`, `src/ai.TRI/Views/SearchBars.axaml(.cs)` (Kopf- und Lückenzeile des Listen-Tabs), `src/ai.TRI/Dialogs/GapListDialog.axaml(.cs)`, `src/Aitri.Core/Search/RecentSearches.cs`, `src/Aitri.Core/Commands/SearchCommands.cs`, `tests/ai.TRI.Tests/SearchUiTests.cs`, `tests/Aitri.Core.Tests/SearchCommandsTests.cs`, `RecentSearchesTests.cs`
- Modify: `src/Aitri.Core/Commands/IUiHost.cs` (+ `Task<SearchQuery?> AskSearchAsync(SearchQuery proposal)`, `Task ShowGapsAsync(SearchSource s)`; `OpenViewerAsync(IReadOnlyList<string> files, int index, ViewerOptions? options = null)`), beide `FakeUiHost`, `src/ai.TRI/UiHost.cs`, `Views/FilePanel.axaml(.cs)`, `Viewer/ViewerWindow.axaml.cs`, `Viewer/ViewerView.axaml.cs`, `src/Aitri.Core/Viewer/ViewerKind.cs` (+ `Document`), `src/Aitri.Core/Commands/ViewCommands.cs` (F3 im Suchergebnis), `KeyMapTemplates.cs`, `src/Aitri.Core/Settings/SettingsStore.cs` (+ `searches.json`), `AppServices.cs` (+ `RecentSearches? Searches`, `SearchEngine? Search`), `src/ai.TRI/Startup.cs` (legt beide an)

**Interfaces:**
- Consumes: Tasks 2, 7.
- Produces:
  ```csharp
  public sealed record ViewerOptions(string? FindText, Func<string, CancellationToken, Task<IReadOnlyList<string>?>>? DocumentPages);   // Seiten aus Index, sonst Leseprozess
  public sealed class RecentSearches { public const int Max = 20; public IReadOnlyList<SearchQuery> All { get; } public void Add(SearchQuery q); public void Clear(); }   // searches.json
  ```
- Festlegungen (Konzept 5.3):
  - Befehl `search.open` „Suchen“ (Suchwörter „suche finden inhalt volltext text dateien“): `commander` `Alt+F7`, `mac` `Meta+F`. Overlay mit Feldern Enthält Text · Name (+ Umschalter Muster/Teilwort/Regulärer Ausdruck) · Größe von/bis · Geändert von/bis + Auswahl „heute, letzte 7 Tage, letzte 30 Tage, dieses Jahr“ · Typ (alle · Dokumente PDF/Word · Ordner · eigene Endungen) · Attribute · Wo (aktueller Ordner mit Unterordnern = Vorgabe · alle Suchorte · markierte Ordner) · „Index verwenden“ (Vorgabe an). Größe/Datum/Typ werden zu `FilterCriteria` (gleiche Logik). Pfeil runter im Textfeld öffnet die zuletzt benutzten Suchen (Enter übernimmt alle Felder). Enter = Suchen, Esc = Abbrechen, alle Felder mit Zugriffstaste.
  - Ohne Index für den aktuellen Ordner: Hinweis im Dialog „Für diesen Ordner gibt es keinen Index – gesucht wird ohne Index.“ mit Knopf „Für diesen Ordner einen _Index anlegen“ (→ `IIndexControl.AddLocationAsync`, Suche läuft trotzdem sofort ohne Index).
  - Ergebnis: neuer Listen-Tab im aktiven Panel mit `SearchSource`; Kopfzeile „{Begriff} · {Ort} · {mit Index|ohne Index} · {Dauer} · {n} Treffer“ (während des Laufs „sucht …“ und Knopf „Abbrechen“); Esc bzw. „Abbrechen“ stoppt, Gefundenes bleibt. Lückenzeile unter der Liste „{0} Dateien nicht durchsucht“ (nur wenn > 0), Enter/Klick öffnet `GapListDialog`: je Grund Überschrift mit Zahl, aufklappbar mit Pfaden, bei „Scan ohne Textebene“ Knopf „Text _erkennen“ (Task 10). Texte der Gründe: „Scan ohne Textebene“, „verschlüsselt/geschützt“, „zu groß“, „Format nicht unterstützt“, „nicht lesbar“, „Ort nicht erreichbar“, „Index noch unvollständig“.
  - F3 auf einem Treffer: Betrachter mit `ViewerOptions(FindText: Suchtext ohne Operatoren, DocumentPages: Index-Seiten, sonst `ReaderPool`)`; für PDF/.docx zeigt er `ViewerKind.Document`: den gelesenen Text, Seiten getrennt durch eine Zeile „— Seite {0} —“; die Suchzeile ist mit dem Begriff gefüllt, das erste Vorkommen markiert, Enter/Umschalt+F7 (Mac Cmd+G) springt weiter. Andere Dateien wie bisher.
  - „Zuletzt benutzte Suchen“ lokal in `searches.json`, löschbar (Task 14).

- [ ] **Step 1: Failing tests:** `RecentSearches_MaxAndOrder_RoundTrip_Clear`; `SearchCommand_Keys_BothTemplates`; UI: `AltF7_Search_Hits_F3_OpensViewerWithTerm` (Ablauf aus Konzept 6: Alt+F7 → Text tippen → Enter → Listen-Tab mit Treffer → F3 → Betrachter zeigt Text mit „— Seite 2 —“, Suchzeile gefüllt); `Search_HeaderShowsTermPlaceKindDurationCount`; `Search_EscCancels_HitsStay`; `Search_GapLine_OpensGapList_ByReason`; `Search_NoIndexFolder_OffersCreateIndex_SearchesAnyway`; `Search_RecentList_ArrowDown_FillsFields`; `Search_DialogKeyboardOnly`; `Search_HitColumn_PageAndHighlight`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün; `tools\lang.ps1`.
- [ ] **Step 5:** Commit „Oberfläche: Suche (Alt+F7), Suchergebnis mit Kopf- und Lückenzeile, F3 mit Suchbegriff“.

### Task 10: „Text erkennen“ nur in den Index

**Files:**
- Create: `src/Aitri.Core/Search/OcrIndexJob.cs`, `tests/Aitri.Core.Tests/OcrIndexJobTests.cs`, `tests/Aitri.Pdf.Tests/RecognizePagesTests.cs`
- Modify: `src/Aitri.Core/Inbox/IPdfTools.cs` (+ `RecognizePagesAsync`), `src/Aitri.Pdf/IsolatedPdfTools.cs` (Erkennung ohne Zusammensetzen), `tests/Aitri.Core.Tests/FakePdfTools.cs`, `src/ai.TRI/Dialogs/GapListDialog.axaml.cs`, `src/Aitri.Core/Commands/SearchCommands.cs` (`search.recognize`)

**Interfaces:**
- Consumes: `OcrStore` (Task 6), `SearchGaps` (Task 7), `IPdfTools`/`OcrOptions` (Stand 3).
- Produces:
  ```csharp
  // IPdfTools zusätzlich: Task<IReadOnlyList<string>> RecognizePagesAsync(string source, OcrOptions o, CancellationToken ct);   // je Seite Text; schreibt keine PDF
  public sealed class OcrIndexJob(IFileSystem fs, IPdfTools pdf, OcrStore store, IReadOnlyList<string> files, OcrOptions o) : Job;   // Titel „Text erkennen ({0} Dateien)“
  ```
- Festlegungen: je Datei SHA-256 (über `fs.OpenRead`), steht der Hash schon im `OcrStore` → übersprungen; sonst `RecognizePagesAsync` mit `OcrOptions.Default` (SkipIfText an) und `OcrStore.Write`. Die Datei wird nie geschrieben (`IsolatedPdfTools` nutzt dafür denselben Weg wie `MakeSearchableAsync` bis zur Erkennung, aber ohne `GraftAsync`/`CopyTargetAsync`). Läuft als Auftrag der Warteschlange (Fortschritt, Anhalten, Abbruch), keine Rückgängig-Aktion. Werkzeuge fehlen (`IPdfTools.Unavailable()`) → Befehl nicht verfügbar mit dieser Meldung. Den Index ergänzt der Schreiber über `OcrDir` (Task 6); umbenannte/verschobene Kopien finden ihren Text über den Hash. Befehl `search.recognize` „Text erkennen (Scans im Suchergebnis)“ (Palette, nur in Suchergebnissen mit Lücken `NoTextLayer`).

- [ ] **Step 1: Failing tests:** `RecognizePages_Scan_TextPerPage_NoFileWritten` (Quelle byte- und zeitgleich danach; kein Ziel); `OcrJob_WritesStoreBySha_FileUnchanged`; `OcrJob_KnownSha_Skipped`; `OcrJob_PauseCancel`; `OcrJob_ToolsMissing_CommandUnavailableWithReason`; `Ocr_RenameAfterRecognition_NotRepeated` (Kopie unter neuem Namen → Indexer nutzt Text, kein zweiter Tesseract-Lauf); `Ocr_SearchFindsRecognizedText` (Index-Test: Scan mit „Musterstadt“ → nach Job + Übernahme Treffer).
- [ ] **Step 2–4:** scheitern → umsetzen → grün; `tools\lang.ps1`.
- [ ] **Step 5:** Commit „Text erkennen: Scans nur in den Index, gemerkt über die Prüfsumme“.

### Task 11: Vergleichskern

**Files:**
- Create: `src/Aitri.Core/Compare/ICompareSide.cs` (+ `FsCompareSide`), `CompareModel.cs` (`CompareState`, `CompareOptions`, `CompareRow`), `FolderCompare.cs`, `MovedDetector.cs`, `FolderMoveDetector.cs`, `NameSimilarity.cs`, `tests/Aitri.Core.Tests/FolderCompareTests.cs`, `MovedDetectorTests.cs`, `FolderMoveDetectorTests.cs`
- Modify: `src/Aitri.Core/Settings/AppSettings.cs` (+ `CompareSettings Compare`)

**Interfaces:**
- Produces:
  ```csharp
  public interface ICompareSide {   // „eine Seite“ (Konzept 5.7); rel = Pfad relativ zu Root, gebildet mit FsPath ("" = Root)
      string Root { get; } StringComparer Names { get; }
      IEnumerable<FileEntry> List(string relDir, CancellationToken ct); FileEntry? Stat(string rel); Stream OpenRead(string rel); }
  public sealed class FsCompareSide(IFileSystem fs, string root) : ICompareSide;
  public enum CompareState { Equal, LeftNewer, RightNewer, Different, LeftOnly, RightOnly, Moved, FolderMoved, TypeMismatch, Unreadable }
  public sealed class CompareSettings { public bool Recursive = true, DetectMoved = true, Content, IgnoreHourOffset; public List<string> Excludes = [@"Thumbs.db", @"desktop.ini", @"~$*"]; }
  public sealed record CompareOptions(bool Recursive, bool DetectMoved, bool Content, bool IgnoreHourOffset, IReadOnlyList<string> Excludes) {
      public static readonly TimeSpan Tolerance = TimeSpan.FromSeconds(2); public static CompareOptions From(CompareSettings s); }
  public sealed record CompareRow(CompareState State, string? Left, string? Right, FileEntry? LeftEntry, FileEntry? RightEntry, bool IsFolder,
      string? Note, IReadOnlyList<CompareRow> Children);   // Note: übersetzt („Duplikat von …“, Lesefehler mit Seite); Children nur bei FolderMoved und einseitigen Ordnern
  public static class FolderCompare {
      public static Task<IReadOnlyList<CompareRow>> RunAsync(ICompareSide left, ICompareSide right, CompareOptions o,
          Action<IReadOnlyList<CompareRow>>? onRows, IProgress<int>? progress, CancellationToken ct); }
  public static class NameSimilarity { public static double Score(string leftRel, string rightRel); }   // 0…1
  ```
- Festlegungen (Konzept 5.5):
  - Durchlauf beider Seiten parallel (je ein Task, `ICompareSide.List`); Ausschlüsse als `WildcardPattern` auf den Namen (Dateien und Ordner); Links/Junctions nicht verfolgt. Paarung über den relativen Pfad mit `StringComparer` = `OrdinalIgnoreCase`, wenn eine Seite ohne Groß/Klein vergleicht (Windows), sonst `Ordinal`. Gleich bis auf die Schreibweise → `Moved` mit beiden Pfaden.
  - Zustände: gleiche Größe und |Δt| ≤ 2 s (mit `IgnoreHourOffset` auch ||Δt| − 1 h| ≤ 2 s) → `Equal` (mit `Content`: SHA-256 beider Seiten gleich, sonst `Different`); Δt größer → `LeftNewer`/`RightNewer`; Zeit gleich, Größe verschieden → `Different`; Datei ↔ Ordner → `TypeMismatch`; Lesefehler (Ordner nicht lesbar, Hash scheitert) → `Unreadable` mit Seite und Grund in `Note`. Endgültige Zeilen kommen laufend über `onRows`; `LeftOnly`/`RightOnly` erst nach der Erkennung.
  - Verschobene (`DetectMoved`): unter den nur-links/nur-rechts-Dateien Gruppen gleicher Größe > 0 mit Kandidaten auf beiden Seiten; nur diese hashen (SHA-256 über `OpenRead`, parallel 2). Je Hash: L links, R rechts; Paare nach absteigendem Wert, dann Ordinal-Reihenfolge der Pfade:
    ```text
    score(l, r) = (Name(l) == Name(r) ohne Groß/Klein ? 1 : 0) + NameSimilarity.Score(l, r)
    NameSimilarity.Score = 0.7 × (1 − Levenshtein(Name ohne Endung, klein) / max(Länge)) + 0.3 × (gemeinsame Ordnersegmente / max(Segmentzahl))
    gierig: höchstes score zuerst, jede Datei höchstens einmal
    ```
    Überzählige bleiben `LeftOnly`/`RightOnly` mit `Note` „Duplikat von {0}“ (Pfad des gepaarten Zwillings derselben Seite). 0-Byte-Dateien nie gepaart.
  - Ordner (nach den Dateien, nur mit `DetectMoved`):
    ```text
    Kandidaten: für jedes Paar (l, r) aus Verschobenen mit gleicher Endung des relativen Pfads ab Ordnerebene k:
                l = A/S, r = B/S (S = gemeinsamer Rest, mind. der Dateiname) → Kandidat (A, B) für jede solche Ebene mit A ≠ B
    Für Kandidat (A, B): treffer = Paare mit l unter A, r unter B und gleichem Rest; nL = Dateien unter A (links), nR = Dateien unter B (rechts)
                         gilt, wenn treffer ≥ 2 und treffer ≥ 0,9 × max(nL, nR)
    Reihenfolge: Tiefe von A aufsteigend, dann treffer absteigend, dann Ordinal; ein Ordner links und rechts höchstens einmal
    Annehmen (A → B): eine Zeile FolderMoved (A, B); alle Dateien unter A werden mit Pfad A→B umgeschrieben und neu gepaart:
                      gleich → nicht mehr gezeigt; Abweichungen (geändert, nur links/rechts, weiter verschoben) als Children der Zeile
    Danach die übrigen Kandidaten mit umgeschriebenen Pfaden erneut prüfen (verschachtelte Fälle von oben nach unten)
    ```
    Erst danach: Ordner, deren gesamter Inhalt nur auf einer Seite liegt (und der Ordner selbst), werden zu **einer** Zeile `LeftOnly`/`RightOnly` mit `IsFolder` und Children.
  - Vorgaben in `CompareSettings`; die Optionen werden gemerkt (Task 12).

- [ ] **Step 1: Failing tests:** je Zustand ein Test (`State_Equal`, `State_LeftNewer_RightNewer`, `State_Different_SameDateOtherSize`, `State_LeftOnly_RightOnly`, `State_TypeMismatch`, `State_Unreadable_SideAndReason`); `Tolerance_2s_Equal_3sNewer`; `HourOffset_IgnoredOnlyWhenOn`; `Content_SameSizeDate_DifferentBytes_Different`; `CaseOnly_IsMoved_BothPaths`; `Moved_SameContentOtherPath`; `Moved_OnlySameSizeHashed` (Zähler der gelesenen Dateien); `Moved_Duplicates_PairedByName_ExtraStaysWithNote`; `Moved_ZeroByte_NeverPaired`; `FolderMoved_90Percent_OneRow_ChildChangedShown` (10 Dateien, eine zusätzlich geändert → eine Zeile, ein Child `Different`); `FolderMoved_BelowThreshold_FilesSeparately` (8 von 10); `FolderMoved_OneFile_NotFolder`; `FolderMoved_Nested_TopDown` (`A→X` und darin `A/B/C→X/B/D` → zwei Ebenen); `OneSidedFolder_OneRow_AfterDetection` (Ordner nur links, eine Datei davon rechts verschoben → Datei `Moved`, nicht in der Ordnerzeile versteckt); `Excludes_ThumbsDesktopIniTilde`; `NonRecursive_OnlyTopLevel`; `Rows_Streamed_BeforeEnd`; Review Focus 2: `Compare_HangingSide_CancelKeepsRows` (die Zeitgrenze 100.000 je Seite < 10 s prüft der Selbsttest, Task 15).
- [ ] **Step 2–4:** scheitern → umsetzen → grün; `tools\lang.ps1`.
- [ ] **Step 5:** Commit „Vergleichskern: Zustände, Verschobene, umbenannte Ordner“.

### Task 12: Vergleichsansicht und Export

**Files:**
- Create: `src/ai.TRI/Views/CompareView.axaml(.cs)`, `src/ai.TRI/Dialogs/CompareOptionsDialog.axaml(.cs)`, `src/Aitri.Core/Compare/CompareExport.cs`, `src/Aitri.Core/Commands/CompareCommands.cs`, `tests/ai.TRI.Tests/CompareUiTests.cs`, `tests/Aitri.Core.Tests/CompareExportTests.cs`
- Modify: `src/ai.TRI/MainWindow.axaml(.cs)` (Ansicht über beiden Panels), `Input/KeyRouter.cs` (solange die Ansicht offen ist, gehen Tasten an sie), `src/Aitri.Core/Commands/IUiHost.cs` (+ `Task<CompareOptions?> AskCompareAsync(CompareSettings s)`, `Task ShowCompareAsync(string left, string right, CompareOptions o)`), beide `FakeUiHost`, `UiHost.cs`, `KeyMapTemplates.cs`

**Interfaces:**
- Consumes: Task 11; `RunLog.Escape` (CSV-Neutralisierung, Stand 3).
- Produces: `public static class CompareExport { public static string ToText(IReadOnlyList<CompareRow> rows); public static string ToCsv(IReadOnlyList<CompareRow> rows); }` (CSV `;`, UTF-8 mit BOM, Kopf `Links;Zustand;Rechts;Größe links;Geändert links;Größe rechts;Geändert rechts;Hinweis`, Pfade relativ, Felder über `RunLog.Escape`).
- Festlegungen (Konzept 5.5):
  - Befehl `compare.folders` „Ordner vergleichen“ (Suchwörter „vergleich unterschiede abgleich synchron differenz“), `commander` `Shift+F2`, `mac` `Meta+Shift+K`; nur wenn beide aktiven Tabs Ordner-Tabs sind (sonst Grund „Vergleichen geht nur mit zwei Ordnern.“). Optionen-Overlay (Unterordner, Verschobene erkennen, Inhalt vergleichen, „1 Stunde Versatz ignorieren“, Ausschlüsse; Zeittoleranz 2 s als Text) – gemerkt in `AppSettings.Compare`.
  - Ansicht ersetzt beide Panels (Panels bleiben darunter erhalten): Kopf wie die Skizze 5.5 („Vergleich {links} ↔ {rechts} ({Optionen}) {n} gleich · {m} Unterschiede“ + Zähler je Zustand), Liste virtualisiert mit Spalten Links · Zustand (Symbol + Text) · Rechts, dazu Größe und Datum je Seite. Symbole: `=` gleich, `◀` links neuer, `▶` rechts neuer, `≠` verschieden, `←` nur links, `→` nur rechts, `⇄` verschoben/umbenannt, `⇉` Ordner umbenannt/verschoben, `◇` Typ verschieden, `⚠` nicht lesbar. Filter „nur Unterschiede“ (Vorgabe an) und je Zustand (Schalter in der Kopfzeile, Zugriffstasten). Ordnerzeilen aufklappbar (→/←, Enter).
  - Tasten: Pfeile, Bild↑/↓, Pos1/Ende; F3 öffnet die Datei der gewählten Seite im Betrachter, Tab wechselt die Seite (hervorgehoben); Strg+C kopiert die gefilterte Liste als Text; Strg+S speichert als CSV (Dateiname vorgeschlagen `Vergleich-<yyyyMMdd-HHmm>.csv` im linken Ordner, Speicherort wählbar über `AskNameAsync` mit Pfad); Strg+Enter „Angleichen …“ (Task 13); Esc bricht einen laufenden Vergleich ab bzw. schließt die Ansicht. Läuft der Vergleich, füllt sich die Liste laufend, Kopf zeigt „vergleicht … / sucht Verschobene …“.

- [ ] **Step 1: Failing tests:** `Export_Csv_RelativePaths_FormulaNeutralized_Bom` (Name „=SUMME(1).pdf“ → `'=SUMME(1).pdf`); `Export_Text_Columns`; UI: `ShiftF2_Options_Compare_ShowsRows_Filter` (Ablauf aus Konzept 6 bis „Filter“); `Compare_OnlyDifferencesDefault_ToggleShowsEqual`; `Compare_FolderRowExpands`; `Compare_F3_OpensLeftOrRight_TabSwitchesSide`; `Compare_Esc_ClosesPanelsBack`; `Compare_ListTabActive_UnavailableWithReason`; `Compare_OptionsRemembered`; `Compare_KeyboardOnly`; `CompareCommand_Keys_BothTemplates_NoConflict`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün; `tools\lang.ps1`.
- [ ] **Step 5:** Commit „Oberfläche: Vergleichsansicht über beiden Panels, Export als Text/CSV“.

### Task 13: Angleichen – Plan, Vorschau, ein Auftrag, eine Rücknahme

**Files:**
- Create: `src/Aitri.Core/Compare/SyncPlan.cs` (`SyncAction`, `SyncItem`, `SyncTemplate`, `SyncPlanner`, `SyncSummary`), `src/Aitri.Core/Compare/SyncJob.cs`, `src/ai.TRI/Dialogs/SyncPreviewDialog.axaml(.cs)`, `tests/Aitri.Core.Tests/SyncPlanTests.cs`, `SyncJobTests.cs`, `tests/ai.TRI.Tests/SyncUiTests.cs`
- Modify: `src/ai.TRI/Views/CompareView.axaml(.cs)` (Aktionsspalte), `src/Aitri.Core/Commands/IUiHost.cs` (+ `Task<bool> ConfirmSyncAsync(SyncSummary s, IReadOnlyList<SyncItem> items)`), beide `FakeUiHost`, `UiHost.cs`

**Interfaces:**
- Consumes: `CompareRow` (Task 11), `FileCopier`, `UndoRecorder`, `IShell.Recycle/CanRecycle`, `OwnChanges` (Task 2).
- Produces:
  ```csharp
  public enum SyncAction { Ignore, CopyToRight, CopyToLeft, DeleteLeft, DeleteRight, MatchRight, MatchLeft }   // Match*: Gegenseite gleich benennen/verschieben
  public enum SyncTemplate { BothComplete, RightLikeLeft }
  public sealed class SyncItem(CompareRow row) { public CompareRow Row { get; } public SyncAction Action { get; set; } }
  public sealed record SyncSummary(int CopyRight, int CopyLeft, int Moves, int Deletes, int Overwrites, long Bytes, bool AnyNotUndoable);
  public static class SyncPlanner {
      public static IReadOnlyList<SyncItem> Plan(IReadOnlyList<CompareRow> rows, SyncTemplate t);
      public static IReadOnlyList<SyncAction> Allowed(CompareRow row);
      public static SyncSummary Summarize(IReadOnlyList<SyncItem> items, Func<string, bool> canRecycle); }
  public sealed class SyncJob(IPlatform p, string leftRoot, string rightRoot, IReadOnlyList<SyncItem> items, UndoJournal? undo) : Job {   // Titel „Angleichen ({0})“
      public IReadOnlyList<(SyncItem Item, string Result)> Skipped { get; } }
  ```
- Festlegungen (Konzept 5.6):
  - Vorbelegung `BothComplete`: nur links → `CopyToRight`; nur rechts → `CopyToLeft`; links neuer → `CopyToRight`; rechts neuer → `CopyToLeft`; verschieden, Typ verschieden, nicht lesbar, verschoben, Ordner verschoben → `Ignore`. **Löschen nie vorbelegt.** `RightLikeLeft` (Spiegeln, nur ausdrücklich gewählt): nur links/links neuer/rechts neuer/verschieden → `CopyToRight`; nur rechts → `DeleteRight`; verschoben und Ordner verschoben → `MatchRight`; Typ verschieden, nicht lesbar → `Ignore` (Festlegung, Konzept nennt nur „nur rechts → löschen rechts“). `Allowed`: Lösch-Aktionen nur für Seiten mit Eintrag, `Match*` nur für `Moved`/`FolderMoved`.
  - Vorschau-Overlay: Zähler „Kopieren → {0} · Kopieren ← {1} · Verschieben {2} · Löschen {3} · Überschreiben {4} · {Datenmenge}“, Liste der Aktionen (Überschreiben und Löschen in `danger`-Farbe), bei Zielen ohne Papierkorb Hinweis „{0} Aktionen lassen sich nicht rückgängig machen (kein Papierkorb)“ und Pflicht-Kästchen „Ich habe verstanden“; Ausführen erst nach Bestätigung (Standardknopf „Abbrechen“, wenn gelöscht oder nicht rückgängig).
  - `SyncJob` (ein Auftrag „Angleichen“, eine `UndoRecorder`-Aktion): vor **jeder** Aktion `Stat` von Quelle und Ziel gegen die Einträge des Vergleichs (Größe, Zeit ± 2 s, Existenz); abweichend → übersprungen, `Skipped` und Issue „Seit dem Vergleich geändert“. Überschreiben: Ziel zuerst in den Papierkorb (`Recycled`-Schritt), dann kopieren (`Copied`); Löschen: Papierkorb (`Recycled`); ohne Papierkorb nur nach der Bestätigung oben endgültig (kein Schritt). Kopieren über `FileCopier` (Teildatei, Prüfsumme nach `CopyDefaults.Verify`), `KeepTimes` und `KeepAttributes` immer an; fehlende Zielordner angelegt (`Created`). `Match*`: Umbenennen/Verschieben der gewählten Seite auf den Pfad der anderen (selbes Laufwerk `Rename`, `Renamed`/`Moved`-Schritt), ein erkannter Ordner als **ein** Ordner, danach dessen Children einzeln nach ihrer Aktion; ist der Zielpfad belegt oder fehlt der Zielordner inzwischen → übersprungen, nie ersetzt (Review Focus 5). Reihenfolge: `Match*`, dann Löschen, dann Kopieren. `PathChanges` gemeldet.
  - Danach rechnet die Ansicht die betroffenen Zeilen neu (Stat beider Seiten, Zustand nach Task 11 ohne Verschoben-Suche) und zeigt übersprungene mit Grund.

- [ ] **Step 1: Failing tests:** `Plan_Defaults_PerState_DeleteNeverPreset`; `Plan_RightLikeLeft_OnlyRightDeleteRight`; `Allowed_MatchOnlyForMoved`; `Summary_CountsAndBytes_NotUndoableFlag`; `SyncJob_OneUndoAction_UndoRestoresAll` (Kopieren →/←, Löschen, Überschreiben, Verschieben; Strg+Z-Weg über `UndoJob` → Ausgangszustand beider Seiten byte-gleich); `SyncJob_Overwrite_OldTargetInRecycleBin` (Platform.Windows-Test mit echtem Papierkorb, `Assert.Skip` ohne); `SyncJob_ChangedSinceCompare_Skipped_Reported`; Review Focus 5: `Sync_RenameTargetExists_SkippedNotOverwritten`; `Sync_TargetFolderGone_Skipped`; `SyncJob_FolderMatch_OneRename_ChildrenAfter`; `SyncJob_KeepsTimesAndAttributes`; `SyncJob_NoRecycle_OnlyAfterConfirm`; UI: `Compare_Filter_Sync_Preview_Run_CtrlZ` (Ablauf aus Konzept 6 vollständig); `Preview_HighlightsOverwriteAndDelete_CancelDefault`; `AfterSync_RowsRefreshed_SkippedShowReason`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün; `tools\lang.ps1`.
- [ ] **Step 5:** Commit „Angleichen: Vorbelegung, Vorlagen, Vorschau, ein Auftrag mit einer Rücknahme“.

### Task 14: Einstellungsgruppe „Suche“, Suchorte, Index löschen

**Files:**
- Create: `src/ai.TRI/Dialogs/SettingsWindow.Search.cs`, `tests/ai.TRI.Tests/SearchSettingsUiTests.cs`
- Modify: `src/ai.TRI/Dialogs/SettingsWindow.axaml(.cs)`, `src/ai.TRI/UiHost.Settings.cs`, `src/Aitri.Core/Commands/SearchCommands.cs` (`search.locations`), `src/ai.TRI/MainWindow.axaml.cs` (einmaliger Hinweis), `src/Aitri.Core/Jobs/JobStore.cs` (nur lesen: Archivwurzeln)

**Interfaces:**
- Consumes: `IIndexControl` (Task 6), `SearchSettings` (Task 3), `RecentSearches` (Task 9), `JobStore.All()` / `InboxJob.ArchiveRoot` (Stand 3).
- Festlegungen (Konzept 5.2, 5.3):
  - Gruppe „Suche“: Liste der Suchorte (Hinzufügen über Ordnerwahl bzw. Pfad, Entfernen mit Rückfrage „Der Index dieses Suchorts wird gelöscht.“, je Suchort Ausschlüsse als Ordnerliste, Zustand „vollständig / {0} von {1} / nicht erreichbar“); Schalter „Versteckte und Systemordner überspringen“ (Vorgabe an); Ort des Index (Pfad, bei `Fallback` Zusatz „Einstellungsordner liegt auf einem Netz- oder Wechsellaufwerk“) und Größe (`SizeBytes`, im Hintergrund berechnet); Knöpfe „Index dieses Suchorts _löschen“, „Gesamten Index löschen“ (Rückfrage, danach Neuaufbau nur auf Wunsch: „Jetzt neu aufbauen?“ Standard Nein) und „Zuletzt benutzte Suchen löschen“. In einem Leser-Fenster sind Ändern und Löschen gesperrt mit Hinweis „Der Index wird von einem anderen ai.TRI-Fenster gepflegt.“
  - Änderungen an Suchorten/Ausschlüssen gelten sofort (Erstaufbau bzw. Abgleich), Hinweis beim Speichern nennt die Folge (Grundsatz „Jobs immer änderbar“ sinngemäß).
  - Befehl `search.locations` „Suchorte verwalten“ (Palette) öffnet die Einstellungen in dieser Gruppe.
  - Einmaliger Hinweis beim Start (nur Schreiber, `ArchiveHintShown == false`, mindestens ein Belegeingang-Job mit Archivwurzel, die kein Suchort ist): „Ihre Belegarchive ({0}) sind noch nicht durchsuchbar. Als Suchorte hinzufügen?“ – Ja fügt hinzu, Nein nicht; danach `ArchiveHintShown = true`. Nie automatisch.

- [ ] **Step 1: Failing tests:** `Settings_SearchGroup_AddRemoveLocation_IndexFollows`; `Settings_RemoveLocation_AsksAndDeletesItsIndex`; `Settings_Exclusions_Saved_Reconciled`; `Settings_IndexPlaceAndSize_Shown_FallbackNote`; `Settings_DeleteWholeIndex_AsksRebuildDefaultNo`; `Settings_ClearRecentSearches`; `Settings_ReaderWindow_EditingLocked_WithReason`; `ArchiveHint_OnceOnly_NeverAutomatic`; `SearchLocations_Command_OpensGroup`; `Settings_SearchFindsGroup` („Suchorte“ tippen).
- [ ] **Step 2–4:** scheitern → umsetzen → grün; `tools\lang.ps1`.
- [ ] **Step 5:** Commit „Einstellungen: Gruppe Suche mit Suchorten, Ausschlüssen, Ort und Löschen des Index“.

### Task 15: Selbsttest – Index-Suche, flache Ansicht, Vergleich

**Files:**
- Modify: `src/ai.TRI/SelfTest.cs`, `src/ai.TRI/Program.cs` (Art `search`), `tests/ai.TRI.Tests/SelfTestTests.cs`

**Interfaces:**
- Consumes: `IndexStore`, `SearchEngine`, `FlatSource`, `FolderCompare` (Tasks 3, 5, 7, 11).
- Festlegungen (Konzept 5.8): neue Art `--selftest search dir=<leerer Ordner>` (wie `perf`: leerer bzw. neuer Ordner, legt nur eigene Dateien an und räumt sie weg). Sie legt 100 Ordner × 1 000 Dateien links und dieselben Namen mit gleicher Zeit rechts an, einen Index in `<dir>\_index` mit 100.000 Dateien und 20.000 Dokumenten mit je 3 Seiten Text aus festen Wörtern (`Words` wie in `perf`, direkt über `IndexStore`, ohne Leseprozess) und misst; Zeilen im bestehenden Format `name=<ms>ms <grenze>ms ok|ZU LANGSAM`:
  `indexFirst` 300 · `indexAll` 1000 (Text „vertrag“ und ein Wort mit 2 Zeichen) · `flatLoad` 3000 (100.000 Dateien, Festlegung: das Konzept nennt nur „einlesbar“) · `flatSort` 200 · `flatFilter` 200 · `compare` 10000 (ohne Inhalt, 100.000 je Seite).
  Exit-Code wie `perf` (Anzahl Überschreitungen).

- [ ] **Step 1: Failing tests:** `SelfTest_Search_ParsesArgs`; `SelfTest_Search_SmallCount_AllLinesPresent_CleansUp` (`count=1000`, alle sechs Zeilen, Ordner danach leer bzw. entfernt); `SelfTest_Search_NonEmptyDir_Fails`.
- [ ] **Step 2–4:** scheitern → umsetzen → grün.
- [ ] **Step 5:** Release-Bau lokal (`build.cmd release`), `ai.TRI.exe --selftest search dir=%TEMP%\aitri-selftest-search` → alle Zeilen `ok`; Werte in den Commit-Text.
- [ ] **Step 6:** Commit „Selbsttest: Index-Suche, flache Ansicht und Vergleich mit festen Grenzen“.

### Task 16: Abschluss Stand 4 – Sprachen, Anleitung, Prüfliste, Bildschirmfotos, Version 0.4.0

**Files:**
- Modify: `src/Aitri.Core/lang/*.txt`, `README.md` (Abschnitt „Stand“; neue Abschnitte „Suche“ mit Suchsprache, Index (Ort, Größe, Löschen, Datenschutz: nur lokal, nie gesendet, nicht verschlüsselt), Lücken und „Text erkennen“, Everything (gewählter Weg aus Task 8); „Flache Ansicht“; „Ordner vergleichen und angleichen“ mit Zuständen, Symbolen, Vorbelegung und Rücknahme; „Listen-Tabs“ (Kopieren flach/mit Ordnerstruktur, Gehe zu Ordner); Tastenübersicht um Alt+F7, Strg+B, Umschalt+F2, Umschalt+Enter; Selbsttest `search`), `THIRD-PARTY-NOTICES.md`, `Directory.Build.props` (`0.4.0`), `tests/ai.TRI.Tests/ShotTests.cs`, `tools/shots.ps1` (`$views` + `search-dialog`, `search-result`, `search-gaps`, `flat-view`, `compare`, `compare-options`, `sync-preview`, `settings-search`)
- Create: `docs/Pruefliste-Stand-4.md`

- [ ] **Step 1:** `tools\lang.ps1 -List` → 0 fehlende; englische Texte vollständig.
- [ ] **Step 2:** `docs/Pruefliste-Stand-4.md` für den Autor (nach dem Muster `docs/Pruefliste-Stand-3.md`, je Punkt Schritte und Soll): echtes Archiv auf dem Netzlaufwerk als Suchort (Erstaufbau mit Fortschritt, Anhalten, ≥ 10 Dokumente/s lokal mit eigenen PDFs messen, Rechner bleibt bedienbar); Suchen mit allen Formen der Suchsprache, Wortteil, kurze Wörter, Umlaute; Treffer mit Seitenzahl, F3 springt zur Stelle; Scans ohne Textebene in der Lückenzeile, „Text erkennen“, danach gefunden, Datei unverändert (Änderungsdatum); Netzlaufwerk trennen → „Ort nicht erreichbar“, wieder verbinden → Abgleich; Datei bei geschlossenem ai.TRI ändern → nach dem Start gefunden; zweites Fenster (liest, übernimmt nach Schließen des ersten); Everything an/aus; flache Ansicht mit 100.000 Dateien, Abbruch; Kopieren aus Suchergebnis flach und mit Ordnerstruktur, Strg+Z; Vergleich Archiv ↔ Kopie mit verschobenen Dateien, umbenanntem Ordner und Dubletten; FAT-Stick nach Sommerzeitwechsel mit „1 Stunde Versatz ignorieren“; Angleichen mit Überschreiben (Papierkorb) und Strg+Z; Netzlaufwerk ohne Papierkorb (Hinweis „nicht rückgängig“); Index löschen je Suchort und gesamt; Einstellungsordner auf USB-Stick → Index unter `%LOCALAPPDATA%`; `--selftest search` aus dem Zip.
- [ ] **Step 3:** ShotTests für die neuen Ansichten (hell/dunkel, de/en), `tools\shots.ps1`, Bilder ansehen (nicht ins Repo).
- [ ] **Step 4:** `tools\test.ps1` zweimal grün; Version `0.4.0`; `build.cmd release` aus sauberem Stand → Zip, SHA-256, Inhalts-, Lizenz- und Datenschutzprüfung grün; aus dem Zip `--selftest start`, `--selftest perf`, `--selftest search`.
- [ ] **Step 5:** Commit „Stand 4: Sprachen, Anleitung, Prüfliste, Bildschirmfotos, Version 0.4.0“. Push, Pull Request und Release **erst nach OK des Users**.
