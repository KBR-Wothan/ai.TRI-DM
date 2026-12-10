# ai.TRI DATAmanager – Stand 1 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Ein alltagstauglicher Zwei-Panel-Dateimanager „ai.TRI DATAmanager“ (Stand 1): Panels mit Tabs, vollständige Tastaturbedienung mit Befehlspalette, Schnellsprung und Filter durch Lostippen, Kopieren/Verschieben/Löschen über eine Warteschlange mit Konfliktlösung, Einstellungen, hell/dunkel, Deutsch/Englisch – als portabler Ordner ohne Installation.

**Architecture:** Drei Schichten wie im Konzept 5.1: `Aitri.Core` (Logik ohne Oberfläche und ohne Plattformaufrufe: Ordneransicht, Arbeitsbereich mit Tabs, Befehle und Tasten, Warteschlange, Einstellungen), `Aitri.Platform.Windows` (Dateisystem mit langen Pfaden, Papierkorb, Symbole, Shell), `ai.TRI` (Avalonia-Oberfläche, setzt Tasten in Befehle um und zeigt Dialoge über die Schnittstelle `IUiHost`). Alle Befehle leben im Kern und sind ohne Oberfläche testbar; die Oberfläche ist dünn.

**Tech Stack:** .NET 10 (SDK 10.0.405), C# aktuell, Avalonia 12.2.1 (`Avalonia`, `Avalonia.Desktop`, `Avalonia.Themes.Fluent`, `Avalonia.Headless.XUnit` für Tests), System.Text.Json, xUnit, P/Invoke auf kernel32/shell32/rstrtmgr in der Plattformschicht.

**Spec:** `docs/superpowers/specs/2026-12-09-dateimanager-design.md` (freigegeben 2026-12-09), Abschnitte 1–5.7, 5.9–5.11. KI (5.7a) und alles aus den Ständen 2–7 ist **nicht** Teil dieses Plans (seit 2026-12-10 ist Stand 3 der Belegeingang; die früheren Stände 3–6 heißen jetzt 4–7).

## Global Constraints

- Name: Titelleiste/README/Release „ai.TRI DATAmanager“, Kurzform „ai.TRI DM“; technisch `ai.TRI` (exe `ai.TRI.exe`, Einstellungsordner `ai.TRI`); öffentliches GitHub-Repository `ai.TRI-DM` (existiert seit 2026-12-10 mit Konzepten, README und LICENSE); Namensraum im Code `Aitri`. Version Stand 1: `0.1.0` (einzige Quelle: `<Version>` in `Directory.Build.props`).
- Alle Projekte `net10.0` (nicht `net10.0-windows`), Plattformcode mit `[SupportedOSPlatform("windows")]` – damit eine Mac-Fassung nur ein weiteres Plattformprojekt braucht.
- In `Aitri.Core` und `ai.TRI`: **kein** P/Invoke, keine Registry, kein festes `\` (Pfade über `FsPath`), Groß-/Kleinschreibung über `IFileSystem.NameComparer`. `grep -rn "DllImport\|LibraryImport\|Microsoft.Win32" src/Aitri.Core src/ai.TRI` findet nichts.
- Verteilung: framework-abhängig, **portabler Ordner** (exe + native Avalonia/Skia-Bibliotheken daneben), **kein** Single-File, kein Installer, nichts in der Registry. ReadyToRun an.
- Einstellungsort: `<exe-Ordner>\Einstellungen`, wenn beschreibbar; sonst `%APPDATA%\ai.TRI`. Liegt `portable.txt` neben der exe, nur der exe-Ordner (nicht beschreibbar → Hinweis beim Start, Einstellungen werden dann nicht gespeichert). Dateien: `settings.json`, `session.json`, `keys.json`, `favorites.json`, `visits.json`.
- Leistung: bedienbares Fenster nach Folgestart < 1 s, erster Start nach dem Hochfahren < 2 s; erste Einträge eines Ordners < 100 ms; Sortieren und Filtern von 100.000 Einträgen < 200 ms; die Oberfläche friert nie ein.
- Jede Funktion ist ein Befehl (`CommandDef`) und per Taste **oder** Befehlspalette erreichbar. Keine Platzhalter: Befehle späterer Stände (F3, F4, Strg+M, Strg+Z …) gibt es in Stand 1 nicht, auch nicht in der F-Tasten-Leiste.
- Jedes Fenster und jeder Dialog ist komplett per Tastatur bedienbar: Fokus immer sichtbar, sinnvolle Tab-Reihenfolge, Enter = Standardknopf, Esc = Abbrechen, Zugriffstasten mit Alt.
- **Nicht in Stand 1** (spätere Stände, auch nicht als Platzhalter): Rückgängig/Verlauf, Mehrfach-Umbenennen, Betrachter, Schnellansicht, externe Betrachter/Editor (F3/F4), Suche, flache Ansicht, Ordnervergleich, zip, Ordnergrößen per Leertaste, Prüfsummen-Dateien, Terminal-hier-Befehl, Explorer-Kontextmenü, Eigenschaften, Verknüpfungen/Links, alle KI-Funktionen und der MCP-Server. Enter auf einem Archiv öffnet es mit dem Standardprogramm.
- Strg+1 / Strg+2 / Strg+3 sind für die Bereichsumschaltung reserviert und werden von keinem Befehl belegt; Favoriten auf Alt+1 … Alt+9.
- Sprachen: Deutsch (Quelltext) und Englisch über `L.T`/`L.F` und die Markup-Erweiterung `{l:Tr '…'}`; nach Textänderungen `tools\lang.ps1`, neue Nummern in `lang\en.txt`, Technisches in `lang\skip.txt`.
- Tests und exe nie vom Netzlaufwerk starten: `tools\test.ps1` spiegelt nach `%LOCALAPPDATA%\Temp\aitri-build`; zum Ausprobieren die exe-Ordner-Kopie lokal starten.
- Bildschirmfotos nur über kopfloses Rendern (Avalonia Headless) der eigenen Fenster, **nie** Bildschirmaufnahmen.
- Öffentliches Repository: keine Pfade, Namen oder Daten des Autors in Code, Tests, Doku. Lizenz MIT; Fremdlizenzen in `THIRD-PARTY-NOTICES.md`; nur MIT/BSD/Apache-Bibliotheken.
- Zeilenenden: `.gitattributes` mit `* text=auto eol=lf`, Ausnahmen `*.cmd` und `*.ps1` `eol=crlf`; `.ps1` mit Umlauten als UTF-8 mit BOM.
- Arbeiten in einem Worktree auf einer lokalen Platte (Zweig `stand-1`, z. B. unter `%USERPROFILE%\aitri-worktrees\stand-1`) des Repositorys auf dem Netzlaufwerk; git dort mit `GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0=safe.directory GIT_CONFIG_VALUE_0=<pfad>`; globale Git-Konfiguration nicht ändern. Commits mit `git commit -F <Datei>`, Schlusszeile `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Kein Push und kein Release ohne ausdrückliches OK des Users.

## Review Focus

1. **Ordner in sich selbst kopieren/verschieben** (Ziel = Quelle oder Unterordner der Quelle): wird vor dem Start mit klarer Meldung abgelehnt, nichts geändert → Test in Task 9.
2. **F5 mit beiden Panels im selben Ordner**: jede Datei kollidiert mit sich selbst; „Überschreiben“ wird für diesen Fall nicht angeboten (Quelle würde zerstört), Vorschlag „Name (2).ext“ → Test in Task 9.
3. **Ziel verschwindet mitten im Verschieben über Laufwerke** (USB abgezogen): Auftrag endet mit Fehler, keine `.aitri-part`-Datei als fertige Datei, Quelle der nicht fertig kopierten Datei unberührt → Test in Task 10.
4. **Umbenennen nur der Groß-/Kleinschreibung** (`bericht.pdf` → `Bericht.pdf`): klappt ohne Konfliktmeldung → Test in Task 10.
5. **100.000 kleine Dateien kopieren**: Fortschritt erreicht die Oberfläche höchstens 10-mal je Sekunde, Abbrechen wirkt innerhalb einer Datei → Test in Task 9.

---

### Task 1: Repository, Projektgerüst, Sprachen, Build- und Testskripte

**Files:**
- Create: `.gitignore`, `.gitattributes`, `THIRD-PARTY-NOTICES.md` (Avalonia MIT, SkiaSharp MIT, HarfBuzzSharp MIT)
- Modify: `README.md` (gibt es schon; ergänzen um Bauen und Voraussetzung .NET 10 Runtime). `LICENSE` (MIT, Inhaber „cyberknud“) gibt es schon.
- Create: `ai.TRI.sln`, `Directory.Build.props` (net10.0, `<Nullable>enable</Nullable>`, `<LangVersion>latest</LangVersion>`, `<Version>0.1.0</Version>`, `<Deterministic>true</Deterministic>`)
- Create: `src/Aitri.Core/Aitri.Core.csproj` (Sprachdateien `lang\*.txt` eingebettet als `lang.<code>.txt`), `src/Aitri.Platform.Windows/Aitri.Platform.Windows.csproj`, `src/ai.TRI/ai.TRI.csproj` (WinExe, `AssemblyName=ai.TRI`, `RootNamespace=Aitri`, `ApplicationManifest` mit `longPathAware=true` und PerMonitorV2-DPI)
- Create: `src/Aitri.Core/Lang/L.cs` (Port von `ToxArchiv.L` aus dem ArchiveManager, ohne `Canon`/`legacy`), `lang/de.txt`, `lang/en.txt`, `lang/skip.txt`
- Create: `tools/lang.ps1` (Port: sammelt Zeichenketten aus `src\**\*.cs` und `{l:Tr '…'}` aus `src\**\*.axaml`), `tools/test.ps1` (Port, Ziel `%LOCALAPPDATA%\Temp\aitri-build`, testet `tests\*.Tests`), `build.cmd` (`dotnet publish src\ai.TRI -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o publish\ai.TRI`)
- Create: `tests/Aitri.Core.Tests/`, `tests/Aitri.Platform.Windows.Tests/`, `tests/ai.TRI.Tests/` (xUnit; App-Tests mit `Avalonia.Headless.XUnit` 12.2.1)
- Test: `tests/Aitri.Core.Tests/LangTests.cs`

**Interfaces:**
- Produces: `public static class L { string[] Codes = {"de","en"}; string Current; string Detect(); void Init(string code); string T(string de); string F(string de, params object[] a); }` im Namensraum `Aitri`.

- [ ] **Step 1:** Das Repository existiert bereits (lokal und auf GitHub, Zweig `main` mit `docs/`, `README.md`, `LICENSE`; lokale Konfiguration `user.name`/`user.email` wie im ArchiveManager-Repository, **nicht** global). `.gitignore` (`bin/ obj/ publish/ *.exe` außerhalb `publish`, `Einstellungen/`) und `.gitattributes` ergänzen. Zweig `stand-1` als Worktree unter `%USERPROFILE%\aitri-worktrees\stand-1` anlegen.
- [ ] **Step 2: Failing tests** in `LangTests.cs`: `Init_En_TranslatesKnownText` (Testeintrag `"Kopieren"` mit Nummer in `de.txt` und `"Copy"` in `en.txt` → `L.Init("en"); L.T("Kopieren") == "Copy"`), `Init_UnknownCode_FallsBackToDetect`, `T_MissingTranslation_ReturnsGerman`, `F_FormatsPlaceholders` (`L.F("{0} von {1}", 2, 14) == "2 von 14"` bei `de`).
- [ ] **Step 3:** `powershell -File tools\test.ps1` → scheitert (Kompilierfehler zählt).
- [ ] **Step 4:** Gerüst und `L` umsetzen; `tools\lang.ps1` ausführen.
- [ ] **Step 5:** `tools\test.ps1` → grün; `build.cmd` → `publish\ai.TRI\ai.TRI.exe` entsteht (leeres Fenster genügt hier, Titel „ai.TRI DATAmanager 0.1.0“).
- [ ] **Step 6:** Commit „Gerüst: Projekte, Sprachen, Build und Tests“.

### Task 2: Plattformschicht – Dateisystem

**Files:**
- Create: `src/Aitri.Core/Platform/IFileSystem.cs`, `src/Aitri.Core/Platform/FileEntry.cs`, `src/Aitri.Core/Platform/FsError.cs`, `src/Aitri.Core/Platform/FsPath.cs`, `src/Aitri.Core/Platform/IPlatform.cs`
- Create: `src/Aitri.Platform.Windows/WinFileSystem.cs` (Port von `Native.cs`: `\\?\`-Pfade, `FindFirstFileExW` mit großem Puffer, Fehlercodes), `src/Aitri.Platform.Windows/WinErrors.cs`
- Test: `tests/Aitri.Platform.Windows.Tests/FileSystemTests.cs`, `tests/Aitri.Core.Tests/FsPathTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public enum EntryKind { File, Directory }
  public sealed class FileEntry { public required string Name; public EntryKind Kind; public long Size;
      public DateTime ModifiedUtc, CreatedUtc; public FileAttributes Attributes; public bool IsLink; public bool IsCloudPlaceholder;
      public bool IsDir => Kind == EntryKind.Directory; public bool IsHidden; public bool IsSystem; }
  public enum FsError { None, NotFound, AccessDenied, InUse, PathTooLong, DiskFull, AlreadyExists, InvalidName, NetworkUnreachable, NotEmpty, ReadOnlyMedia, Other }
  public sealed class FsException(FsError error, string path, string message) : IOException(message) { public FsError Error; public string Path; }
  public sealed record DriveEntry(string Root, string Label, DriveKind Kind, long Free, long Total); public enum DriveKind { Fixed, Removable, Network, Optical, Other }
  public interface IFileSystem {
      StringComparer NameComparer { get; }
      IEnumerable<FileEntry> Enumerate(string dir, CancellationToken ct);   // ohne "." und ".."; wirft FsException
      FileEntry? Stat(string path);
      void CreateDirectory(string path); void CreateFile(string path);      // CreateFile: leer, scheitert bei vorhandenem Namen
      void Rename(string from, string to, bool replace);                    // gleiches Laufwerk, auch nur Groß-/Kleinschreibung
      void DeleteFile(string path); void DeleteEmptyDirectory(string path);
      Stream OpenRead(string path); Stream Create(string path, bool overwrite);
      void SetMetadata(string path, DateTime modifiedUtc, DateTime createdUtc, FileAttributes? attributes);
      long FreeSpace(string dir); bool SameVolume(string a, string b); bool IsNetwork(string path);
      IReadOnlyList<DriveEntry> Drives();
      string? ValidateName(string name);                                    // null = gültig, sonst übersetzte Meldung
  }
  public static class FsPath { string Combine(string dir, string name); string? Parent(string path); string Name(string path);
      string Root(string path); bool IsSameOrInside(string parent, string child, StringComparer cmp); string[] Segments(string path); }
  public interface IPlatform { IFileSystem Fs { get; } IShell Shell { get; } }   // IShell: Task 3
  ```
  `WinFileSystem : IFileSystem` (`NameComparer = StringComparer.OrdinalIgnoreCase`); `ValidateName` lehnt `\ / : * ? " < > |`, Steuerzeichen, Leerzeichen/Punkt am Ende und `CON PRN AUX NUL COM1–9 LPT1–9` (auch mit Endung) ab.

- [ ] **Step 1: Failing tests** in `FileSystemTests.cs` (je Test eigener Temp-Ordner): `Enumerate_ReturnsFilesAndDirs_WithSizeAndTime`; `LongPath_Over260_CreateEnumerateRenameDelete`; `OddNames_TrailingSpaceAndDot_AreListedExactly` (per `\\?\` angelegt: `"Ende .txt"`, `"Punkt."`); `ReservedName_CON_ListedAndDeletable`; `Rename_CaseOnly_Works` (`a.txt` → `A.txt`, danach `Enumerate` liefert `"A.txt"`); `Create_ExistingWithoutOverwrite_ThrowsAlreadyExists`; `OpenRead_LockedFile_ThrowsInUse` (Datei im Test mit `FileShare.None` offen); `Enumerate_MissingDir_ThrowsNotFound`; `ValidateName_Rejects` (`"a:b"`, `"CON.txt"`, `"x."`, `"x "` → nicht null; `"Bericht 2026.pdf"` → null). In `FsPathTests.cs`: `IsSameOrInside` (`C:\Daten` vs `C:\Daten\Sich` → true; vs `C:\Daten2` → false; gleich → true), `Parent_OfRoot_IsNull`, `Combine_UncRoot`.
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen; Fehlercodes 2/3 → NotFound, 5 → AccessDenied, 32/33 → InUse, 206 → PathTooLong, 112 → DiskFull, 80/183 → AlreadyExists, 123 → InvalidName, 53/64/67 → NetworkUnreachable, 145 → NotEmpty, 19 → ReadOnlyMedia. Meldungstexte wie `Native.ErrRaw` über `L.T`.
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Plattform: Dateisystem mit langen Pfaden“.

### Task 3: Plattformschicht – Shell-Dienste

**Files:**
- Create: `src/Aitri.Core/Platform/IShell.cs`, `src/Aitri.Platform.Windows/WinShell.cs`, `src/Aitri.Platform.Windows/WinRecycleBin.cs` (IFileOperation mit `FOFX_RECYCLEONDELETE`, ohne Rückfragen der Shell), `src/Aitri.Platform.Windows/WinIcons.cs` (SHGetFileInfo/IShellItemImageFactory → PNG), `src/Aitri.Platform.Windows/WinLocks.cs` (Restart-Manager), `src/Aitri.Platform.Windows/WindowsPlatform.cs`
- Test: `tests/Aitri.Platform.Windows.Tests/ShellTests.cs`

**Interfaces:**
- Consumes: `IFileSystem`, `FsException` (Task 2).
- Produces:
  ```csharp
  public enum DirChangeKind { Created, Deleted, Changed, Renamed, Overflow }
  public sealed record DirChange(DirChangeKind Kind, string Name, string? OldName);
  public interface IDirWatcher : IDisposable { event Action<IReadOnlyList<DirChange>> Changed; }   // gebündelt alle 200 ms
  public interface IShell {
      bool CanRecycle(string path);                       // false bei Netzlaufwerk ohne Papierkorb oder Pfad > 260 Zeichen
      void Recycle(IReadOnlyList<string> paths);          // wirft FsException
      void OpenWithDefault(string path);
      void RunInTerminal(string? command, string workingDir);   // Windows Terminal, sonst cmd /k; neues Fenster
      byte[]? IconPng(string path, bool isDir, int size); // null = kein Symbol
      IReadOnlyList<string> WhoLocks(string path);        // Programmnamen, leer wenn unbekannt
      IDirWatcher Watch(string dir);
  }
  public sealed class WindowsPlatform : IPlatform
  ```

- [ ] **Step 1: Failing tests:** `Recycle_FileIsGoneFromFolder`; `CanRecycle_LongPath_False`; `WhoLocks_FileOpenedByTest_ContainsCurrentProcessName`; `IconPng_TxtExtension_IsPng` (beginnt mit `89 50 4E 47`); `Watch_CreateFile_RaisesCreatedWithin1s`; `Watch_ManyChanges_AreBatched` (100 Dateien anlegen → höchstens 10 Ereignisaufrufe).
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen. `Watch` nutzt `FileSystemWatcher` (Puffer 64 KB); bei `Error`/Überlauf ein `Overflow`-Ereignis. Symbole werden je Endung zwischengespeichert, ausgenommen `.exe .lnk .ico` (je Datei).
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Plattform: Papierkorb, Symbole, Sperren, Überwachung, Terminal“.

### Task 4: Kern – Ordneransicht (Sortierung, Filter, Markierung, Formate)

**Files:**
- Create: `src/Aitri.Core/Panels/FileItem.cs`, `DirectoryView.cs`, `NaturalComparer.cs`, `WildcardPattern.cs`, `Format.cs`
- Test: `tests/Aitri.Core.Tests/DirectoryViewTests.cs`, `WildcardTests.cs`, `FormatTests.cs`

**Interfaces:**
- Consumes: `FileEntry` (Task 2).
- Produces:
  ```csharp
  public sealed class FileItem { public FileEntry Entry; public bool IsParent; public bool Marked; public string Ext; }   // ".." hat IsParent
  public enum SortKey { Name, Ext, Modified, Size, Created }
  public sealed record SelectionSummary(int Marked, int Total, long MarkedBytes);
  public sealed class DirectoryView {
      public DirectoryView(StringComparer cmp);
      public IReadOnlyList<FileItem> Visible { get; } public int Cursor { get; set; } public FileItem? Current { get; }
      public void SetEntries(IEnumerable<FileEntry> entries, bool hasParent);   // behält Markierung und Cursor (per Name)
      public void AddEntries(IReadOnlyList<FileEntry> chunk);                  // stückweises Laden
      public void Apply(IReadOnlyList<DirChange> changes, Func<string, FileEntry?> stat);
      public SortKey Sort { get; } public bool Descending { get; } public void SetSort(SortKey k);   // gleiche Taste nochmals = umkehren
      public string Filter { get; } public void SetFilter(string text);       // Teilstring, ohne Groß-/Kleinschreibung
      public bool ShowHidden { get; set; }
      public void ToggleMark(); public void MarkPattern(string patterns, bool mark); public void InvertMarks(); public void MarkAll(); public void UnmarkAll();
      public IReadOnlyList<FileItem> MarkedOrCurrent();                         // ohne ".."
      public SelectionSummary Summary();
      public int FindPrefix(string prefix, int start);                          // Alt+Buchstabe, -1 = keiner
  }
  public sealed class NaturalComparer : IComparer<string>   // "Datei 2" < "Datei 10", ohne Groß-/Kleinschreibung
  public static class WildcardPattern { public static bool IsMatch(string name, string patterns); }   // "*.pdf;*.docx", "?", Groß/Klein egal
  public static class Format { public static string Size(long bytes, CultureInfo c); public static string Date(DateTime utc, CultureInfo c); }
  ```
- Festlegungen: Ordner immer oben (auch bei absteigender Sortierung), `..` immer erste Zeile; bei gleichem Sortwert nach Name; Markierung bleibt beim Sortieren/Filtern; versteckte Einträge (Hidden/System) nur bei `ShowHidden`; Markierte, die durch Filter unsichtbar werden, bleiben markiert und zählen in `Summary`, `MarkedOrCurrent` liefert nur sichtbare. `Size`: `"0 B"`, `"999 B"`, `"1,2 KB"`, `"1,2 MB"` (de) bzw. `"1.2 MB"` (en), Basis 1024. `Date`: lokale Zeit `"09.12.2026 14:02"` (de) / `"2026-12-09 14:02"` (en).

- [ ] **Step 1: Failing tests:** `Sort_DirsFirst_ThenNatural` (`b`, `Datei 10`, `Datei 2`, Ordner `z` → `z`, `b`, `Datei 2`, `Datei 10`); `SetSort_SameKeyTwice_Descending_DirsStayOnTop`; `Filter_Substring_CaseInsensitive_KeepsParentRow`; `Marks_SurviveSortAndFilter`; `MarkPattern_StarPdf_MarksOnlyPdfs`; `InvertMarks_SkipsParent`; `SetEntries_Refresh_KeepsCursorByName`; `Apply_DeletedCurrent_CursorMovesToNeighbour`; `Hidden_OnlyWithShowHidden`; `FindPrefix_WrapsAround`; `Summary_CountsMarkedBytes_FilesOnly`; `Perf_100k_SortAndFilter_Under200ms` (100.000 synthetische Einträge, `SetSort(Size)` und `SetFilter("7")` je < 200 ms im Release-Build; im Debug-Build Grenze ×3). `WildcardTests`: `"*.pdf;*.DOCX"` passt auf `a.docx`; `"?.txt"` passt auf `a.txt`, nicht auf `ab.txt`. `FormatTests`: Werte wie oben.
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen (sortierte Gesamtliste + gefilterte Sicht; Filter ohne Neusortieren).
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Kern: Ordneransicht“.

### Task 5: Kern – Laden, Aktualisieren, Arbeitsbereich mit Tabs

**Files:**
- Create: `src/Aitri.Core/Panels/DirectoryLoader.cs`, `NavHistory.cs`, `PanelTab.cs`, `PanelSide.cs`, `Workspace.cs`
- Test: `tests/Aitri.Core.Tests/LoaderTests.cs`, `WorkspaceTests.cs` (+ Testhelfer `FakeFileSystem` mit einstellbarer Verzögerung/Fehlern je Pfad)

**Interfaces:**
- Consumes: `IPlatform`, `IFileSystem`, `IDirWatcher` (Tasks 2–3), `DirectoryView` (Task 4).
- Produces:
  ```csharp
  public enum LoadState { Idle, Loading, Slow, Failed }
  public sealed class DirectoryLoader {
      public DirectoryLoader(IFileSystem fs, TimeSpan slowAfter /* 3 s */, int chunkSize /* 2000 */);
      public Task LoadAsync(string dir, Action<IReadOnlyList<FileEntry>> onChunk, Action onSlow, CancellationToken ct);   // erster Block spätestens nach 500 Einträgen oder 50 ms
  }
  public sealed class NavHistory { public void Visit(string path); public bool CanBack, CanForward; public string? Back(); public string? Forward(); }   // höchstens 50
  public sealed class PanelTab {
      public string Path { get; } public DirectoryView View { get; } public NavHistory History { get; }
      public LoadState State { get; } public string? Error { get; } public event Action? Changed;
      public Task NavigateAsync(string path, bool addToHistory = true);   // bricht laufendes Laden ab; Fehler → State Failed, alter Inhalt bleibt
      public Task GoUpAsync();   // Cursor landet auf dem verlassenen Ordner
      public Task RefreshAsync(); public void CancelLoad();
  }
  public enum Side { Left, Right }
  public sealed class PanelSide { public List<PanelTab> Tabs; public int ActiveIndex; public PanelTab Active; public PanelTab NewTab(string? path = null); public void CloseTab(int i); /* letzter Tab bleibt */ public void NextTab(int delta); }
  public sealed class Workspace {
      public Workspace(IPlatform p);
      public PanelSide Left, Right; public Side ActiveSide; public PanelSide Active, Inactive;
      public void Switch(); public void SwapSides();
      public Task OpenInOtherAsync(Side target);   // Ordner unter dem Cursor im genannten Panel öffnen
      public event Action<string>? Visited;         // für VisitStore (Task 6)
  }
  ```
- Festlegungen: `PanelTab` beobachtet seinen Ordner über `IShell.Watch` und wendet Änderungen über `DirectoryView.Apply` an (`Overflow` → `RefreshAsync`). Wird der angezeigte Ordner gelöscht, wechselt der Tab zum nächsten vorhandenen Elternordner. `..` gibt es nicht in Laufwerkswurzeln.

- [ ] **Step 1: Failing tests:** `Load_FirstChunkWithin100ms_For100kEntries` (FakeFileSystem liefert 100.000 Einträge ohne Verzögerung → erster `onChunk` < 100 ms); `Load_SlowDir_CallsOnSlowAfter3s_StaysCancellable`; `Navigate_WhileLoading_CancelsPrevious` (nur Einträge des zweiten Ordners sichtbar); `Navigate_Error_KeepsOldContent_StateFailed`; `GoUp_CursorOnLeftFolder`; `History_BackForward`; `Watcher_CreatedFile_AppearsWithoutReload` (echtes Dateisystem); `Watcher_CurrentDirDeleted_TabMovesToParent`; `Tabs_CloseLast_KeepsOne`; `SwapSides_SwapsTabsNotActiveSide`; `OpenInOther_OpensFolderUnderCursor`.
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen (Laden auf dem Thread-Pool, `onChunk` darf vom Hintergrund-Thread kommen; die Oberfläche marshalt selbst).
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Kern: Laden, Aktualisieren, Tabs“.

### Task 6: Kern – Besuchsverlauf, Favoriten, Schnellsprung

**Files:**
- Create: `src/Aitri.Core/Navigation/VisitStore.cs`, `Favorites.cs`, `QuickJump.cs`
- Test: `tests/Aitri.Core.Tests/QuickJumpTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public sealed record Visit(string Path, int Count, DateTime LastUtc);
  public sealed class VisitStore { public void Record(string path, DateTime nowUtc); public IReadOnlyList<Visit> All; public void Remove(string path); public void Clear(); }   // höchstens 2000, älteste mit kleinster Wertung fallen weg
  public sealed record Favorite(string Name, string Path, int? Key);   // Key 1..9 = Alt+Key
  public sealed class Favorites { public List<Favorite> Items; public Favorite? ByKey(int key); }
  public sealed record JumpHit(string Path, double Score, bool IsFavorite);
  public static class QuickJump { public static IReadOnlyList<JumpHit> Rank(string query, VisitStore v, Favorites f, DateTime nowUtc, int max = 20); }
  ```
- Wertung (genau so): Suchtext an Leerzeichen in Teile zerlegen; **alle** Teile müssen (ohne Groß-/Kleinschreibung) im Pfad vorkommen. `basis = Count × 0,5^(AlterTage / 14)`; Favorit `+1000`; enthält der letzte Pfadteil den letzten Suchteil → `× 3`; bei Gleichstand der kürzere Pfad zuerst. Leerer Suchtext: Favoriten, dann höchste Basis.

- [ ] **Step 1: Failing tests:** `Rank_AllTokensMustMatch`; `Rank_RecentBeatsOldWithSameCount` (Count 5 heute vs. Count 5 vor 28 Tagen); `Rank_LastSegmentBoost` (`"ang"` → `…\Kunde A\Angebote` vor `…\Angebote-Archiv\2019`, wenn Basis gleich); `Rank_FavoriteFirst`; `Rank_EmptyQuery_FavoritesThenFrequent`; `Store_Cap2000_DropsLowest`; `Favorites_ByKey`.
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen.
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Kern: Verlauf, Favoriten, Schnellsprung“.

### Task 7: Kern – Befehle, Tastenbelegung, Befehlspalette, Standardbefehle

**Files:**
- Create: `src/Aitri.Core/Commands/CommandDef.cs`, `KeyChord.cs`, `KeyMap.cs`, `KeyMapTemplates.cs`, `CommandRegistry.cs`, `FuzzyMatch.cs`, `IUiHost.cs`, `CoreCommands.cs`
- Test: `tests/Aitri.Core.Tests/KeyMapTests.cs`, `FuzzyMatchTests.cs`, `CoreCommandsTests.cs` (+ Testhelfer `FakeUiHost`)

**Interfaces:**
- Consumes: `Workspace`, `PanelTab` (Task 5), `QuickJump`, `Favorites` (Task 6), `IPlatform` (Task 2/3). Die Dateioperationen (Tasks 9–10) hängen ihre Befehle in Task 10 an.
- Produces:
  ```csharp
  [Flags] public enum Mods { None = 0, Ctrl = 1, Shift = 2, Alt = 4, Meta = 8 }
  public readonly record struct KeyChord(Mods Mods, string Key) {   // Key-Namen: "A".."Z","D0".."D9","F1".."F12","Enter","Back","Tab","Space","Insert","Delete","Left","Right","Up","Down","PageUp","PageDown","Home","End","Add","Subtract","Multiply","OemPipe","OemComma","OemPeriod","OemPlus","OemMinus","OemOpenBrackets","OemCloseBrackets","Escape"
      public static KeyChord Parse(string s);          // "Ctrl+Shift+P" (Dateiformat, englisch)
      public override string ToString();               // kanonisch, Reihenfolge Ctrl+Alt+Shift+Meta
      public string Display(bool mac);                 // "Strg+Umschalt+P" (de) / "Ctrl+Shift+P" (en) / "⌘⇧P" (mac)
  }
  public sealed record CommandDef(string Id, string Name /* deutsch, über L.T angezeigt */, string Category,
      bool ModifiesFiles = false, bool McpExposed = false, bool InPalette = true);
  public sealed class CommandContext { public required Workspace Ws; public required IPlatform Platform; public required IUiHost Ui; public required AppServices Services; }
  public sealed class CommandRegistry {
      public void Add(CommandDef def, Func<CommandContext, bool> canExecute, Func<CommandContext, Task> execute);
      public IReadOnlyList<CommandDef> All { get; }
      public bool CanExecute(string id, CommandContext c); public Task<bool> ExecuteAsync(string id, CommandContext c);   // false = nicht verfügbar
      public IReadOnlyList<string> Recent { get; }    // zuletzt ausgeführte, höchstens 10
  }
  public sealed class KeyMap {
      public static readonly KeyChord[] Reserved;     // Ctrl+D1, Ctrl+D2, Ctrl+D3
      public string Template { get; }                 // "commander" | "mac"
      public static KeyMap FromTemplate(string name);
      public IReadOnlyList<KeyChord> For(string commandId); public string? Lookup(KeyChord k);
      public void Set(string commandId, IReadOnlyList<KeyChord> chords);   // wirft bei Reserved
      public IReadOnlyList<(KeyChord Chord, string[] CommandIds)> Conflicts();
      public string ToJson(); public static KeyMap FromJson(string json);  // {"template":"commander","overrides":{"file.copy":["F5"]}}
  }
  public static class FuzzyMatch { public static int? Score(string query, string text); }   // null = kein Treffer
  public interface IUiHost {   // implementiert von der Oberfläche (Task 11–15), in Tests von FakeUiHost
      Task ShowPaletteAsync(); Task<string?> PickQuickJumpAsync(); Task EditFavoritesAsync(); Task<string?> PickDriveAsync(Side side);
      Task FocusPathEditAsync(); Task FocusCommandLineAsync(string? insert);
      Task ShowSettingsAsync(); Task ShowKeyMapAsync(); Task ShowQueueAsync(); Task ShowColumnsAsync();
      void Notify(string message, bool error = false);
      // ergänzt in Task 9: Task<CopyRequest?> AskCopyAsync(CopyRequest proposal);
      // ergänzt in Task 10: Task<bool> ConfirmDeleteAsync(DeleteSummary s, bool permanent, bool noRecycle);
      //                     Task<string?> AskNameAsync(string title, string initial, Func<string, string?> validate);
      //                     Task BeginInlineRenameAsync();
  }
  public sealed class AppServices { public required VisitStore Visits; public required Favorites Favorites; public required KeyMap Keys; }
  // ergänzt in Task 8: public AppSettings Settings = new();   in Task 9: public JobQueue? Queue;
  public enum TypeAheadResult { None, FilterChanged, Marked, Jumped, GoParent }
  public static class CoreCommands { public static void Register(CommandRegistry r); }
  ```
- **Befehle und Standardbelegung Stand 1** (Vorlage „commander“; die Vorlage „mac“ belegt jeden dieser Befehle konfliktfrei mit Cmd-(Meta-)Kürzeln, für die im Konzept 5.3 genannten genau wie dort):

  | Id | Name (de) | Commander |
  |---|---|---|
  | `nav.open` | Öffnen | Enter |
  | `nav.parent` | Übergeordneter Ordner | Back, Ctrl+PageUp |
  | `nav.root` | Zur Wurzel | Ctrl+OemPipe |
  | `nav.back` / `nav.forward` | Zurück / Vor | Alt+Left / Alt+Right |
  | `nav.refresh` | Neu laden | Ctrl+R |
  | `nav.drivesLeft` / `nav.drivesRight` | Laufwerk links / rechts | Alt+F1 / Alt+F2 |
  | `nav.quickJump` | Schnellsprung | Ctrl+G |
  | `nav.favorites` | Favoriten bearbeiten | Ctrl+D |
  | `nav.favorite1` … `nav.favorite9` | Favorit 1 … 9 | Alt+D1 … Alt+D9 |
  | `nav.openInLeft` / `nav.openInRight` | Im linken / rechten Panel öffnen | Ctrl+Left / Ctrl+Right |
  | `nav.editPath` | Pfad eingeben | Ctrl+L |
  | `panel.switch` | Panel wechseln | Tab |
  | `panel.swap` | Seiten tauschen | Ctrl+U |
  | `tab.new` / `tab.close` / `tab.next` / `tab.prev` | Neuer Tab / Tab schließen / Nächster / Voriger Tab | Ctrl+T / Ctrl+W / Ctrl+Tab / Ctrl+Shift+Tab |
  | `view.hidden` | Versteckte Dateien ein/aus | Ctrl+H |
  | `view.sortName` / `Ext` / `Date` / `Size` | Nach Name / Endung / Datum / Größe sortieren | Ctrl+F3 / Ctrl+F4 / Ctrl+F5 / Ctrl+F6 |
  | `view.columns` | Spalten wählen | (Palette) |
  | `sel.toggle` | Markieren | Insert, Space |
  | `sel.pattern` / `sel.unpattern` | Nach Muster markieren / Markierung aufheben | Add / Subtract |
  | `sel.invert` / `sel.all` / `sel.none` | Markierung umkehren / Alles / Nichts | Multiply / Ctrl+A / Ctrl+Shift+A |
  | `cmdline.focus` | Befehlszeile | Ctrl+K |
  | `cmdline.insertName` / `cmdline.insertPath` | Namen / Pfad in Befehlszeile | Ctrl+Enter / Ctrl+Shift+Enter |
  | `app.palette` | Befehlspalette | Ctrl+P |
  | `app.settings` | Einstellungen | Ctrl+OemComma |
  | `app.keymap` | Tastenbelegung | (Palette) |
  | `app.queue` | Aufträge anzeigen | Ctrl+J |
  | `app.quit` | Beenden | Alt+F4 |
  | `history.clear` | Besuchsverlauf löschen | (Palette) |

  Dateibefehle (`file.*`, `queue.*`) kommen in Tasks 9–10 hinzu.
- **Lostippen und Leertaste** (Festlegung): Druckbare Zeichen ohne Strg/Alt gehen in den Filter des aktiven Panels. Ist der Filter leer, markiert die Leertaste (`sel.toggle`); ist er nicht leer, fügt sie ein Leerzeichen in den Filter ein. Rücktaste löscht bei nicht leerem Filter ein Zeichen, sonst `nav.parent`. Esc leert den Filter. Alt+Buchstabe springt per `DirectoryView.FindPrefix`. Diese Weiche liegt in `public static class TypeAhead { public static TypeAheadResult Handle(DirectoryView v, KeyChord k, string? text); }` (Kern, testbar).

- [ ] **Step 1: Failing tests:** `KeyChord_ParseToStringRoundTrip`, `KeyChord_Display_De_En_Mac`; `Templates_NoConflicts_BothTemplates`; `Templates_NoCommandOnReservedCtrl1to3`; `Templates_EveryPaletteLessCommandHasKey` (jeder Befehl mit `InPalette=false` hat in beiden Vorlagen eine Taste); `EveryCommand_HasKeyOrPalette` (über `CoreCommands.Register` und alle späteren Registrierungen); `KeyMap_JsonRoundTrip_OnlyOverridesStored`; `KeyMap_Set_Reserved_Throws`; `KeyMap_Conflicts_Reported`. `FuzzyMatchTests`: `"kop"` trifft `"Kopieren"`; `"seiten tau"` trifft `"Seiten tauschen"`; Tippfehler `"kpoieren"` trifft `"Kopieren"` (ein vertauschtes Zeichenpaar je Wort ab 4 Zeichen); `"xyz"` → null; Wortanfang schlägt Wortmitte. `CoreCommandsTests` (mit `FakeUiHost`, `FakeFileSystem`): `NavOpen_OnFolder_Navigates`, `NavParent_WithFilter_DeletesFilterCharFirst` (über `TypeAhead`), `Space_EmptyFilter_Marks_NonEmptyFilter_Appends`, `Favorite3_NavigatesToItsPath`, `QuickJump_PickedPath_NavigatesAndRecordsVisit`, `OpenInRight_OpensCursorFolderInRightPanel`, `Recent_TracksLastExecuted`.
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen. `FuzzyMatch`: alle Wörter des Suchtexts müssen als Präfix, Teilstring oder (ab 4 Zeichen) mit höchstens einer Vertauschung/Abweichung vorkommen; Wertung: Präfix > Teilstring > ungefähr; Palette sortiert gleich gewertete nach `Recent`.
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Kern: Befehle, Tastenbelegung, Befehlspalette“.

### Task 8: Kern – Einstellungen und Sitzung

**Files:**
- Create: `src/Aitri.Core/Settings/SettingsLocation.cs`, `SettingsStore.cs`, `AppSettings.cs`, `SessionState.cs`
- Test: `tests/Aitri.Core.Tests/SettingsTests.cs`

**Interfaces:**
- Consumes: `AppServices` (Task 7, hier um `Settings` ergänzt), `SortKey` (Task 4), `Side` (Task 5).
- Produces:
  ```csharp
  public sealed record SettingsPlace(string Dir, bool Portable, bool CanSave, string? Warning);
  public static class SettingsLocation { public static SettingsPlace Resolve(string exeDir, string appDataRoot, Func<string, bool> canWrite); }
  public sealed class SettingsStore { public SettingsStore(SettingsPlace place);
      public T Load<T>(string file) where T : new();     // fehlend/kaputt → new T(), kaputte Datei wird als <name>.defekt.json aufbewahrt
      public void Save<T>(string file, T value); }       // atomar (.tmp, dann ersetzen); bei !CanSave still nichts
  public enum ThemeMode { System, Light, Dark }
  public sealed class CopyDefaults { public bool Verify; public bool KeepTimes = true; public bool KeepAttributes = true; public bool OnlyNewer; }
  public sealed class AppSettings { public string Language = ""; /* "" = nach System */ public ThemeMode Theme; public string FontFamily = ""; public double FontSize = 13;
      public bool Compact; public bool ShowHidden; public bool ConfirmRecycle = true; public List<string> Columns = ["name","ext","size","modified"]; public CopyDefaults Copy = new(); }
  public sealed class TabState { public string Path = ""; public SortKey Sort; public bool Descending; }
  public sealed class SessionState { public double X, Y, Width = 1200, Height = 760; public bool Maximized;
      public List<TabState> LeftTabs = [], RightTabs = []; public int LeftActive, RightActive; public Side ActiveSide;
      public Dictionary<string, double> ColumnWidths = new(); public string Area = "files"; }
  ```
- Dateinamen: `settings.json`, `session.json`, `keys.json`, `favorites.json`, `visits.json`. Gespeicherte Tab-Pfade, die beim Start fehlen, fallen auf den nächsten vorhandenen Elternordner, sonst das Benutzerverzeichnis.

- [ ] **Step 1: Failing tests:** `Resolve_ExeDirWritable_PortableEinstellungen`; `Resolve_ExeDirReadOnly_UsesAppDataAitri`; `Resolve_PortableTxt_ReadOnly_WarnsAndCannotSave`; `Load_Missing_ReturnsDefaults`; `Load_Corrupt_KeepsCopyAndReturnsDefaults`; `Save_IsAtomic_NoTmpLeft`; `Session_RoundTrip`; `Session_MissingTabPath_FallsBackToParent`.
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen (System.Text.Json, eingerückt, Felder eingeschlossen, Enums als Text).
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Kern: Einstellungen und Sitzung“.

### Task 9: Kern – Warteschlange und Kopieren

**Files:**
- Create: `src/Aitri.Core/Operations/Job.cs`, `JobQueue.cs`, `JobPrompt.cs`, `CopyJob.cs`, `OpChecks.cs`, `CopyRequest.cs`
- Test: `tests/Aitri.Core.Tests/QueueTests.cs`, `CopyJobTests.cs` (echtes Dateisystem über `WinFileSystem`; Fehler über Wrapper `FaultyFileSystem`, der beim n-ten Aufruf einer Methode eine `FsException` wirft)

**Interfaces:**
- Consumes: `IPlatform`, `IFileSystem`, `FsException`, `FsPath` (Task 2), `IShell.WhoLocks` (Task 3), `CopyDefaults` (Task 8), `CommandRegistry`, `IUiHost` (Task 7).
- Produces:
  ```csharp
  public enum JobState { Waiting, Running, Paused, WaitingForAnswer, Done, DoneWithIssues, Failed, Cancelled }
  public sealed class JobProgress { public long BytesDone, BytesTotal; public int FilesDone, FilesTotal; public string CurrentFile = ""; public double BytesPerSecond; public TimeSpan? Remaining; }
  public sealed record JobIssue(string Path, string Message);
  public abstract class Job { public Guid Id; public abstract string Title { get; } public JobState State; public JobProgress Progress; public List<JobIssue> Issues; public bool Parallel;
      protected internal abstract Task RunAsync(JobContext ctx); }
  public sealed class JobContext { public CancellationToken Token; public Task WaitIfPausedAsync(); public IJobPrompt Prompt; public void Report(Action<JobProgress> update); }
  public enum ConflictChoice { Overwrite, Skip, Rename, OverwriteIfNewer }
  public sealed record ConflictInfo(string SourcePath, string TargetPath, FileEntry Source, FileEntry Target, bool SameFile);
  public sealed record ConflictAnswer(ConflictChoice Choice, bool ForAll, string? NewName = null);
  public sealed record ErrorInfo(string Path, FsError Error, string Message, IReadOnlyList<string> LockedBy);
  public enum ErrorAnswer { Retry, Skip, SkipAll, Abort }
  public interface IJobPrompt { Task<ConflictAnswer> AskConflictAsync(Job j, ConflictInfo c); Task<ErrorAnswer> AskErrorAsync(Job j, ErrorInfo e); Task<bool> AskLowSpaceAsync(Job j, long missingBytes); }
  public sealed class JobQueue { public JobQueue(IJobPrompt prompt, TimeSpan progressInterval /* 100 ms */);
      public void Enqueue(Job j); public void StartNow(Job j);   // StartNow = parallel
      public void Pause(Job? j); public void Resume(Job? j); public void Cancel(Job? j);   // null = alle
      public void Dismiss(Job j); public IReadOnlyList<Job> Jobs { get; }
      public event Action<Job>? Changed; }   // gedrosselt: je Job höchstens alle progressInterval, Zustandswechsel sofort
  public sealed record CopyRequest(IReadOnlyList<string> Sources, string TargetDir, CopyDefaults Options, bool Move, bool StartNow);
  public static class OpChecks { public static string? Validate(IReadOnlyList<string> sources, string targetDir, StringComparer cmp); }   // übersetzte Meldung oder null
  public sealed class CopyJob : Job { public CopyJob(IPlatform p, CopyRequest r); }
  ```
- Ablauf `CopyJob` (Festlegungen):
  1. `OpChecks.Validate`: Ziel = Quelle-Ordner oder Ziel innerhalb einer Quelle → Meldung „Ein Ordner kann nicht in sich selbst kopiert werden.“, Job startet nicht.
  2. Plan erstellen (rekursiv, Ordner zuerst anlegen), `FilesTotal/BytesTotal` setzen; Platzprüfung `FreeSpace(target) < BytesTotal − bereits vorhandene gleichnamige Zielgrößen` → `AskLowSpaceAsync(fehlend)`.
  3. Je Datei: existiert das Ziel → Konflikt. `SameFile` (gleicher Pfad) bietet die Oberfläche nur Überspringen/Umbenennen an; der Job wertet `Overwrite` bei `SameFile` als `Rename`. Umbenennen-Vorschlag `Name (2).ext`, `(3)` … bis frei. `OverwriteIfNewer`: überschreibt nur, wenn Quelle neuer (> 2 s), sonst überspringen. `ForAll` gilt für den Rest dieses Jobs.
  4. Schreiben in `.<Name>.aitri-part` (versteckt) im Zielordner, Puffer 1 MiB, Abbruch prüfen je Puffer; danach optional Prüfsumme (SHA-256 beider Seiten), Zeiten/Attribute setzen, `Rename(part, ziel, replace: overwrite)`. Bei Abbruch/Fehler wird die `.aitri-part`-Datei gelöscht.
  5. Fehler je Datei → `AskErrorAsync` mit `WhoLocks` bei `InUse`; `SkipAll` gilt für den Rest des Jobs; `Abort` beendet den Job (`Failed`), Übersprungene stehen in `Issues`.
  6. Ende: `Done` oder `DoneWithIssues`.
- Eine Rückfrage hält nur ihren Job an (`WaitingForAnswer`); wartende Jobs der Reihe warten dahinter, mit `StartNow` gestartete laufen weiter.
- `IUiHost` um `AskCopyAsync` und `AppServices` um `Queue` ergänzen (Task 7). Die Befehle `file.copy` (F5) / `file.move` (F6) registriert Task 10 in `FileCommands`; ihr Ablauf: `MarkedOrCurrent` → `IUiHost.AskCopyAsync(Vorschlag mit Ziel = Pfad des inaktiven Panels, Optionen aus AppSettings.Copy)` → `OpChecks` → `Queue.Enqueue` bzw. `StartNow`.

- [ ] **Step 1: Failing tests** in `CopyJobTests.cs`: `Copy_FolderTree_AllFilesAndTimes`; `Copy_IntoItself_Rejected_NothingChanged` (Review Focus 1); `Copy_SameDir_ConflictIsSameFile_OverwriteBecomesRename_SourceIntact` (Review Focus 2: Inhalt der Quelle danach unverändert, neue Datei `a (2).txt`); `Conflict_Skip_ForAll_SkipsRest`; `Conflict_OverwriteIfNewer_OnlyNewerOverwritten`; `Conflict_RenameSuggestion_FindsFreeNumber`; `Cancel_MidFile_NoPartFileLeft_TargetUntouched`; `Error_InUse_PromptHasLockedBy_SkipAddsIssue`; `Error_Abort_StateFailed`; `Verify_On_DetectsCorruption` (FaultyFileSystem verfälscht einen Puffer → Fehler „Prüfsumme stimmt nicht“); `LowSpace_PromptsWithMissingBytes`. In `QueueTests.cs`: `Queue_RunsSequentially`; `StartNow_RunsInParallel`; `Prompt_BlocksOnlyItsJob_ParallelContinues`; `PauseResume_All`; `Progress_100kSmallFiles_AtMost10EventsPerSecond` (Review Focus 5: 100.000 Dateien à 1 Byte im Temp-Ordner, Ereignisse je Sekunde zählen; Abbrechen nach 1 s → Job endet < 500 ms danach).
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen.
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Kern: Warteschlange und Kopieren“.

### Task 10: Kern – Verschieben, Löschen, Ordner/Datei anlegen, Umbenennen

**Files:**
- Create: `src/Aitri.Core/Operations/MoveJob.cs`, `DeleteJob.cs`, `FileOps.cs`, `src/Aitri.Core/Commands/FileCommands.cs`
- Test: `tests/Aitri.Core.Tests/MoveDeleteTests.cs`, `FileOpsTests.cs`, `FileCommandsTests.cs`

**Interfaces:**
- Consumes: `JobQueue`, `Job`, `CopyJob`, `OpChecks`, `IJobPrompt` (Task 9), `IShell.Recycle/CanRecycle` (Task 3), `IUiHost` (Task 7; hier um `ConfirmDeleteAsync`, `AskNameAsync`, `BeginInlineRenameAsync` ergänzt).
- Produces:
  ```csharp
  public sealed class MoveJob : Job { public MoveJob(IPlatform p, CopyRequest r); }      // r.Move == true
  public sealed record DeleteSummary(int Files, int Folders, long Bytes);
  public sealed class DeleteJob : Job { public DeleteJob(IPlatform p, IReadOnlyList<string> paths, bool permanent); public static DeleteSummary Measure(IFileSystem fs, IReadOnlyList<string> paths, CancellationToken ct); }
  public static class FileOps { public static string? CreateFolder(IFileSystem fs, string dir, string name); public static string? CreateFile(IFileSystem fs, string dir, string name);
      public static string? Rename(IFileSystem fs, string path, string newName); }      // null = ok, sonst übersetzte Meldung; Ergebnis sofort, ohne Warteschlange
  public static class FileCommands { public static void Register(CommandRegistry r); }
  ```
- Festlegungen: `MoveJob` auf demselben Laufwerk (`SameVolume`) = `Rename` je oberstem Eintrag (sofort, Konflikte wie Task 9); über Laufwerke = je Datei kopieren (wie `CopyJob`, inkl. `.aitri-part`), Größe prüfen, **erst dann** Quelle löschen; am Ende leere Quellordner entfernen. `DeleteJob`: ohne `permanent` über `IShell.Recycle` (in Blöcken zu 200 Pfaden); Pfade mit `!CanRecycle` lehnt der Befehl vorher ab, indem er `ConfirmDeleteAsync(…, noRecycle: true)` fragt („wird endgültig gelöscht“); `permanent` löscht Dateien, dann Ordner von innen nach außen. `FileOps.Rename` erkennt reine Groß-/Kleinschreibung und benennt direkt um.
- Befehle (`FileCommands.Register`):

  | Id | Name | Commander | Bemerkung |
  |---|---|---|---|
  | `file.copy` / `file.move` | Kopieren / Verschieben | F5 / F6 | Ablauf siehe Task 9 |
  | `file.delete` | In den Papierkorb | F8, Delete | Rückfrage nach `AppSettings.ConfirmRecycle` |
  | `file.deletePermanent` | Endgültig löschen | Shift+F8, Shift+Delete | Rückfrage immer, nennt `DeleteSummary` |
  | `file.mkdir` | Neuer Ordner | F7 | `AskNameAsync`, danach Cursor auf neuem Ordner |
  | `file.newFile` | Neue Datei | Shift+F4 | leere Datei, Cursor darauf |
  | `file.rename` | Umbenennen | F2, Shift+F6 | `BeginInlineRenameAsync` |
  | `file.openDefault` | Mit Standardprogramm öffnen | (über `nav.open` bei Dateien) | |
  | `queue.pauseAll` / `queue.resumeAll` / `queue.cancelAll` | Alle anhalten / fortsetzen / abbrechen | (Palette) | |
  | `cmdline.run` | Befehl ausführen | (Enter in der Befehlszeile) | `IShell.RunInTerminal(text, aktiver Ordner)` |
  | `app.terminal` | – | – | **nicht** in Stand 1 (Stand 5) |

- [ ] **Step 1: Failing tests:** `Move_SameVolume_IsRename_Instant`; `Move_CrossVolume_SourceDeletedOnlyAfterCopy` (zweites Laufwerk über `FakeFileSystem`-Wrapper, der `SameVolume=false` meldet); `Move_TargetVanishesMidway_JobFailed_NoFinalPartFile_UncopiedSourcesIntact` (Review Focus 3, FaultyFileSystem wirft `NetworkUnreachable` ab der 3. Datei); `Move_IntoItself_Rejected`; `Delete_Recycle_FilesGone`; `Delete_Permanent_TreeRemoved`; `Delete_NoRecycleAvailable_AsksWithNoRecycleTrue`; `Measure_CountsFilesFoldersBytes`; `Rename_CaseOnly_NoConflict` (Review Focus 4); `Rename_ToExistingName_ReturnsMessage`; `Rename_InvalidName_ReturnsValidateMessage`; `CreateFolder_Existing_ReturnsMessage`; `FileCommands_Mkdir_CursorOnNewFolder` (FakeUiHost liefert Namen); `FileCommands_Delete_ConfirmFalse_NothingDeleted`.
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen.
- [ ] **Step 4:** `tools\test.ps1` → grün; `EveryCommand_HasKeyOrPalette` (Task 7) läuft mit den Dateibefehlen grün.
- [ ] **Step 5:** Commit „Kern: Verschieben, Löschen, Anlegen, Umbenennen“.

### Task 11: Oberfläche – Anwendungsgerüst, Themen, Tastenweiterleitung, Sitzung

**Files:**
- Create: `src/ai.TRI/Program.cs` (`--selftest`/`--shot` erkennen, sonst Avalonia starten), `App.axaml(.cs)`, `MainWindow.axaml(.cs)` (eigene Titelleiste über ExtendClientArea: „ai.TRI DATAmanager 0.1.0“; die Zeile für die Bereichsumschaltung ist im Layout vorgesehen, bleibt in Stand 1 aber unsichtbar), `Theme/Themes.axaml` (Farben hell/dunkel, Akzent für aktives Panel), `Localization/TrExtension.cs` (`{l:Tr 'Text'}`), `Input/KeyRouter.cs`, `Input/AvaloniaKeys.cs` (Avalonia-Taste → `KeyChord`), `UiHost.cs` (implementiert `IUiHost`, Dialoge nach und nach in Tasks 13–15), `Startup.cs` (Einstellungen laden, `WindowsPlatform`, Registry füllen, Sitzung wiederherstellen, Zeitmessung)
- Test: `tests/ai.TRI.Tests/AppShellTests.cs`

**Interfaces:**
- Consumes: alle Kerntypen aus Tasks 4–10, `WindowsPlatform` (Task 3).
- Produces:
  - `public static class AvaloniaKeys { public static KeyChord? ToChord(KeyEventArgs e); }` (Numpad `+ - *` → `Add/Subtract/Multiply`; AltGr-Zeichen zählen als Text, nicht als Strg+Alt).
  - `public sealed class KeyRouter { public KeyRouter(CommandRegistry r, KeyMap k, Func<CommandContext> ctx); public bool HandleKeyDown(KeyEventArgs e); public bool HandleTextInput(string text); }` – Reihenfolge: offener Dialog/Texteingabe hat Vorrang; dann `TypeAhead` (Task 7); dann `KeyMap.Lookup` → `ExecuteAsync`.
  - `public static class Startup { public static AppRuntime Create(string exeDir); }`, `public sealed class AppRuntime { Workspace Ws; CommandRegistry Commands; AppServices Services; SettingsStore Store; IPlatform Platform; TimeSpan StartupTime; void SaveSession(MainWindow w); }`.
- Festlegungen: Thema nach `AppSettings.Theme` (System folgt der Windows-Einstellung, auch bei Änderung zur Laufzeit). Schließen speichert Sitzung, Einstellungen, Verlauf, Favoriten. Laufen noch Aufträge, Rückfrage „Aufträge laufen – abbrechen und beenden?“. `CommandContext` wird je Tastendruck frisch erzeugt.

- [ ] **Step 1: Failing tests** (Avalonia Headless): `MainWindow_Title_ContainsNameAndVersion`; `Startup_RestoresTabsFromSession` (Test-Einstellungsordner mit `session.json`); `KeyRouter_CtrlP_ExecutesPaletteCommand` (FakeUiHost zählt `ShowPaletteAsync`); `KeyRouter_PrintableChar_GoesToFilter`; `KeyRouter_AltGrChar_IsText`; `Theme_Dark_AppliesDarkBackground`; `Close_WithRunningJob_Asks`.
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen. Kompilierte Bindungen an (`AvaloniaUseCompiledBindingsByDefault`); beim Start nur Fenster, Sitzung und erstes Laden; Symbole, Verlauf und Überwachung danach.
- [ ] **Step 4:** `tools\test.ps1` → grün; exe-Ordner lokal starten, Fenster erscheint, Strg+P reagiert.
- [ ] **Step 5:** Commit „Oberfläche: Gerüst, Themen, Tastenweiterleitung, Sitzung“.

### Task 12: Oberfläche – Dateiliste und Panel

**Files:**
- Create: `src/ai.TRI/Controls/FileListControl.cs` (selbst gezeichnete, virtualisierte Liste: nur sichtbare Zeilen werden gezeichnet, Text-Layouts je Zeile zwischengespeichert, feste Zeilenhöhe kompakt 20 px / normal 24 px), `Controls/ColumnHeader.cs`, `Views/FilePanel.axaml(.cs)` (Tab-Leiste, Pfadleiste, Spaltenkopf, Liste, Statuszeile), `Views/PathBar.axaml(.cs)` (Segmente mit Untermenü der Geschwisterordner; Strg+L → Textfeld mit Vervollständigung), `Views/TabStrip.axaml(.cs)`, `Views/PanelStatus.axaml(.cs)`, `Services/IconCache.cs` (PNG aus `IShell.IconPng` → Bitmap, im Hintergrund, neutrales Symbol bis dahin)
- Test: `tests/ai.TRI.Tests/FilePanelTests.cs`

**Interfaces:**
- Consumes: `PanelTab`, `DirectoryView`, `FileItem`, `Format` (Tasks 4–5), `AppSettings.Columns`, `SessionState.ColumnWidths` (Task 8), `IShell.IconPng` (Task 3).
- Produces: `public sealed class FileListControl : Control { public DirectoryView? View; public bool IsActivePanel; public event Action<FileItem>? ItemActivated; public void EnsureCursorVisible(); }` – Maus: Klick setzt Cursor, Doppelklick öffnet, Strg+Klick markiert, Umschalt+Klick markiert Bereich, Rechtsklick markiert (Commander-Gewohnheit); Tastatur: Pfeile, Bild↑/↓, Pos1/Ende, Umschalt+Pfeile markiert beim Bewegen. Spalten `name ext size modified created attributes`; Breiten ziehbar; Klick auf Kopf = `SetSort`.
- Statuszeile: Filter (falls gesetzt), „{0} von {1} markiert, {2}“, freier Platz des Laufwerks; bei `LoadState.Slow` „Antwortet nicht – weiter warten / abbrechen“ mit beiden Knöpfen (Abbrechen → `CancelLoad`, Tab bleibt beim alten Inhalt).

- [ ] **Step 1: Failing tests:** `List_100kItems_RendersOnlyVisibleRows` (gezeichnete Zeilen ≤ sichtbare + 2); `List_ScrollToEnd_Under50ms`; `Cursor_DownKey_MovesAndScrolls`; `ShiftDown_MarksWhileMoving`; `HeaderClick_SortsBySize`; `ActivePanel_HasAccentBorder`; `SlowLoad_ShowsNotice_CancelKeepsOldContent`; `PathBar_CtrlL_EditAndEnter_Navigates`; `Tabs_CtrlT_NewTabSamePath`; `Icons_LoadedAsync_NeutralFirst`.
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen.
- [ ] **Step 4:** `tools\test.ps1` → grün; lokal einen Ordner mit 100.000 Dateien öffnen (Testordner aus Task 16-Selbsttest oder per Skript im Scratchpad) und flüssig scrollen.
- [ ] **Step 5:** Commit „Oberfläche: Dateiliste und Panel“.

### Task 13: Oberfläche – Befehlspalette, Schnellsprung, Favoriten, Laufwerke, F-Tasten-Leiste, Befehlszeile

**Files:**
- Create: `src/ai.TRI/Dialogs/CommandPalette.axaml(.cs)`, `Dialogs/QuickJumpDialog.axaml(.cs)`, `Dialogs/FavoritesDialog.axaml(.cs)`, `Dialogs/DriveMenu.axaml(.cs)`, `Views/FKeyBar.axaml(.cs)`, `Views/CommandLine.axaml(.cs)`; `UiHost.cs` erweitern
- Test: `tests/ai.TRI.Tests/PaletteTests.cs`

**Interfaces:**
- Consumes: `CommandRegistry`, `FuzzyMatch`, `KeyMap`, `KeyChord.Display` (Task 7), `QuickJump`, `Favorites`, `VisitStore` (Task 6), `IFileSystem.Drives` (Task 2).
- Produces: `IUiHost.ShowPaletteAsync`, `PickQuickJumpAsync`, `EditFavoritesAsync`, `PickDriveAsync`, `FocusCommandLineAsync` implementiert.
- Festlegungen: Palette als überlagertes Feld oben in der Fenstermitte; Liste zeigt Name, Kategorie, Tastenkürzel (`Display`); nicht verfügbare Befehle (`CanExecute` false) erscheinen nicht; Enter führt aus, Esc schließt, Pfeile wählen; leere Eingabe zeigt `Recent`, dann alle. Schnellsprung gleich aufgebaut, Treffer mit hervorgehobenen Suchteilen, Favoriten mit Stern; Entf entfernt einen Verlaufseintrag. Favoriten-Dialog: Liste mit Name, Pfad, Taste 1–9; „Aktuellen Ordner hinzufügen“ (Alt+A); Reihenfolge mit Alt+↑/↓. Laufwerksmenü am jeweiligen Panel: Laufwerke mit Bezeichnung und freiem Platz, Netzlaufwerke, danach Favoriten; Buchstabe tippen springt. F-Tasten-Leiste zeigt für F1–F12 die Befehle der aktuellen Modifikatoren (Strg/Umschalt/Alt gedrückt → andere Belegung), nur belegte Tasten, Klick führt aus. Befehlszeile: Enter → `cmdline.run`, Esc → zurück in die Liste, ↑/↓ Verlauf der letzten 50 Befehle (in `session.json` nicht nötig, nur Laufzeit).

- [ ] **Step 1: Failing tests:** `Palette_TypeKop_FirstHitCopy_EnterExecutes`; `Palette_HidesUnavailable`; `Palette_ShowsLocalizedShortcut` (`"Strg+P"` bei de); `QuickJump_EnterNavigatesActivePanel`; `QuickJump_DeleteRemovesVisit`; `Favorites_AddCurrent_AssignKey3_AltD3Navigates`; `DriveMenu_TypeLetter_Selects`; `FKeyBar_ShiftHeld_ShowsShiftF8`; `FKeyBar_NoF3InStage1`; `CommandLine_CtrlEnter_InsertsName`.
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen.
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Oberfläche: Palette, Schnellsprung, Favoriten, Laufwerke, F-Tasten, Befehlszeile“.

### Task 14: Oberfläche – Dateioperationen (Dialoge, Auftragsanzeige, Umbenennen in der Liste, Ziehen und Ablegen)

**Files:**
- Create: `src/ai.TRI/Dialogs/CopyDialog.axaml(.cs)`, `Dialogs/ConflictDialog.axaml(.cs)`, `Dialogs/ErrorDialog.axaml(.cs)`, `Dialogs/DeleteDialog.axaml(.cs)`, `Dialogs/NameDialog.axaml(.cs)`, `Views/QueueBar.axaml(.cs)` (Balken in der Statuszeile, ausklappbar zur Liste), `Services/UiJobPrompt.cs` (implementiert `IJobPrompt`, öffnet Dialoge nicht-modal je Job), `Controls/InlineRename.cs`, `Services/DragDropHandler.cs`
- Test: `tests/ai.TRI.Tests/OperationsUiTests.cs`

**Interfaces:**
- Consumes: `CopyRequest`, `JobQueue`, `IJobPrompt`, `ConflictInfo/Answer`, `ErrorInfo/Answer` (Task 9), `DeleteSummary`, `FileOps.Rename` (Task 10), `IFileSystem.ValidateName` (Task 2).
- Produces: `IUiHost.AskCopyAsync`, `ConfirmDeleteAsync`, `AskNameAsync`, `BeginInlineRenameAsync`, `ShowQueueAsync` implementiert.
- Festlegungen:
  - **Kopierdialog:** „{n} Dateien/Ordner ({Größe}) nach:“ mit Zielfeld (vorbelegt, bearbeitbar, Vervollständigung), Kästchen Prüfsumme / Zeiten übernehmen / Attribute übernehmen / Nur neuere überschreiben, Knöpfe „In Warteschlange“ (Enter) und „Sofort parallel“ (Alt+S). Größe wird im Hintergrund nachgetragen, Enter wartet nicht darauf.
  - **Konfliktdialog** je Job (gehört sichtbar zum Job, z. B. Titel „Kopieren nach …: Konflikt“): beide Seiten mit Größe und Datum, neuere hervorgehoben; Knöpfe Überschreiben (O), Überspringen (S), Umbenennen (R, mit Namensfeld), Nur wenn neuer (N); Kästchen „für alle weiteren dieses Auftrags“ (A). Bei `SameFile` nur Überspringen/Umbenennen. Hinweis „Überschreiben lässt sich nicht rückgängig machen.“
  - **Fehlerdialog:** Datei, Grund, „Verwendet von: …“ falls bekannt; Wiederholen / Überspringen / Alle überspringen / Abbrechen.
  - **Löschdialog:** Papierkorb: „{n} Elemente in den Papierkorb?“ (abschaltbar über Kästchen „Nicht mehr fragen“ → `ConfirmRecycle=false`); endgültig/kein Papierkorb: „{Dateien} Dateien und {Ordner} Ordner ({Größe}) endgültig löschen? Das lässt sich nicht rückgängig machen.“, Standardknopf ist **Abbrechen**.
  - **Auftragsanzeige:** schmaler Balken mit Gesamtfortschritt, Geschwindigkeit, Restzeit; Klick oder `app.queue` klappt die Liste aus (je Job Titel, Zustand, aktuelle Datei, Anhalten/Fortsetzen/Abbrechen, nach Ende ✔ / ⚠ mit Liste der Probleme und „Ausblenden“). Ein Job mit offener Rückfrage blinkt nicht, zeigt aber „wartet auf Antwort“ und bringt seinen Dialog per Klick nach vorn.
  - **Umbenennen in der Liste:** Name ohne Endung markiert; Tab springt zur Endung; Enter übernimmt (`FileOps.Rename`, Meldung bei Fehler, Feld bleibt offen); Esc bricht ab; ungültige Zeichen sofort rot mit Text aus `ValidateName`.
  - **Ziehen und Ablegen:** zwischen den Panels und mit anderen Programmen über die Avalonia-Datenübergabe (Dateipfade); Ablegen = Kopieren, mit Umschalt = Verschieben (Alt = Verknüpfung kommt mit Stand 5 und wird bis dahin wie Kopieren behandelt); geht über `AskCopyAsync` nicht – sondern direkt in die Warteschlange mit `AppSettings.Copy`.

- [ ] **Step 1: Failing tests:** `F5_OpensCopyDialog_TargetIsOtherPanel_EnterEnqueues`; `CopyDialog_AltS_StartsNow`; `ConflictDialog_SameFile_HidesOverwrite`; `ConflictDialog_ForAll_AppliesToRest`; `ErrorDialog_ShowsLockedBy`; `DeletePermanent_DefaultButtonIsCancel_EnterDoesNothing`; `DeleteRecycle_DontAskAgain_SetsSetting`; `QueueBar_ShowsSpeedAndRemaining`; `InlineRename_EnterRenames_EscCancels_InvalidCharShowsMessage`; `DragBetweenPanels_EnqueuesCopy_ShiftMoves`.
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen.
- [ ] **Step 4:** `tools\test.ps1` → grün; von Hand an der lokalen Kopie: großen Ordner kopieren, währenddessen im anderen Panel navigieren (Oberfläche bleibt flüssig), Konflikt „für alle“, Abbrechen mitten in einer großen Datei (keine `.aitri-part` übrig), Löschen in den Papierkorb.
- [ ] **Step 5:** Commit „Oberfläche: Dateioperationen“.

### Task 15: Oberfläche – Einstellungen und Tastenbelegung

**Files:**
- Create: `src/ai.TRI/Dialogs/SettingsWindow.axaml(.cs)`, `Dialogs/KeyMapWindow.axaml(.cs)`, `Dialogs/ColumnsDialog.axaml(.cs)`
- Test: `tests/ai.TRI.Tests/SettingsUiTests.cs`

**Interfaces:**
- Consumes: `AppSettings`, `SettingsStore` (Task 8), `KeyMap`, `KeyChord`, `CommandRegistry` (Task 7), `L.Init` (Task 1).
- Produces: `IUiHost.ShowSettingsAsync`, `ShowKeyMapAsync`, `ShowColumnsAsync` implementiert.
- Festlegungen: Einstellungsfenster mit Suchfeld oben (filtert die Optionen nach Name), Gruppen Aussehen (Thema, Schrift, Größe, kompakt), Sprache (wirkt nach Neustart des Fensters sofort: alle offenen Texte werden neu gesetzt), Dateien (versteckte anzeigen, Rückfrage Papierkorb, Kopier-Vorgaben), Speicherort (zeigt Pfad und „portabel“/„APPDATA“, Hinweis bei `!CanSave`). Änderungen wirken sofort und werden gespeichert. Tastenbelegung: Suchfeld, Liste Befehl → Tasten; Doppelklick/Enter nimmt eine neue Taste auf (nächster Tastendruck), Entf entfernt eine Taste; Konflikte rot mit Namen des anderen Befehls; reservierte Tasten werden abgelehnt mit Hinweis; Vorlage wählbar (Commander / Mac-tauglich, Rückfrage bei vorhandenen eigenen Änderungen); Export/Import als `.json`.

- [ ] **Step 1: Failing tests:** `Settings_SearchFiltersOptions`; `Settings_ThemeDark_AppliesImmediately_Saved`; `Settings_LanguageEn_RetranslatesOpenWindow`; `KeyMap_RecordNewKey_ConflictShown`; `KeyMap_ReservedCtrl1_Rejected`; `KeyMap_SwitchTemplateMac_FKeysGone`; `KeyMap_ExportImport_RoundTrip`; `Columns_AddCreated_ShowsColumn`.
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen; `tools\lang.ps1` ausführen, alle neuen Nummern in `lang\en.txt` übersetzen, Technisches nach `lang\skip.txt`; erneut `lang.ps1` → keine offenen Nummern.
- [ ] **Step 4:** `tools\test.ps1` → grün.
- [ ] **Step 5:** Commit „Oberfläche: Einstellungen und Tastenbelegung“.

### Task 16: Selbsttest, Bildschirmfotos, Anleitung, Release-Paket 0.1.0

**Files:**
- Create: `src/ai.TRI/SelfTest.cs`, `tools/shots.ps1`, `tests/ai.TRI.Tests/ShotTests.cs` (erzeugt PNGs nur, wenn Umgebungsvariable `AITRI_SHOTS=<Ordner>` gesetzt ist), `docs/Pruefliste-Stand-1.md`
- Modify: `README.md` (Bedienung, Tastenübersicht Commander-Vorlage, Einstellungsort/portabel, Voraussetzung .NET 10 Runtime, Hinweis „unbekannter Herausgeber“, Bauen), `THIRD-PARTY-NOTICES.md` (endgültige Liste aus den tatsächlich ausgelieferten Bibliotheken), `build.cmd` (Release-Variante `build.cmd release`: aus sauberem Stand mit `-p:DebugType=none -p:DebugSymbols=false -p:PathMap=<Ordner>=C:\src`, Zip `ai.TRI-0.1.0-win-x64.zip`, SHA-256 ausgeben)

**Interfaces:**
- Consumes: `AppRuntime.StartupTime` (Task 11), `DirectoryView`, `DirectoryLoader` (Tasks 4–5).
- Produces: `ai.TRI.exe --selftest start out=<datei> [limit=1000]` (startet normal, schreibt nach dem ersten gezeichneten Bild die Zeit seit Prozessstart, beendet sich; Exit 1, wenn > limit ms) und `ai.TRI.exe --selftest perf dir=<leerer Ordner> out=<datei>` (legt 100.000 leere Dateien an, misst erstes Teilergebnis des Ladens (< 100 ms), vollständiges Laden, Sortieren und Filtern (< 200 ms), räumt auf; Exit = Zahl der überschrittenen Grenzen).

- [ ] **Step 1: Failing tests:** `SelfTestPerf_SmallDir_WritesAllMeasurements` (mit 1.000 Dateien, prüft das Ausgabeformat `name=wert_ms grenze_ms ok|ZU LANGSAM`); `Shots_RenderMainWindowLightDarkDeEn` (vier PNGs, wenn `AITRI_SHOTS` gesetzt).
- [ ] **Step 2:** `tools\test.ps1` → scheitern.
- [ ] **Step 3:** Umsetzen; `tools\shots.ps1` setzt `AITRI_SHOTS` auf einen Scratchpad-Ordner und führt nur `ShotTests` aus (kopfloses Rendern – **keine** Bildschirmaufnahme).
- [ ] **Step 4:** `tools\test.ps1` → alle grün. `build.cmd` → exe-Ordner lokal kopieren, dort `--selftest start` dreimal (erster Lauf mit `limit=2000`, Folgeläufe mit `limit=1000`) und `--selftest perf dir=<lokaler Testordner>` → Exit 0. `tools\shots.ps1` → Bilder ansehen (hell/dunkel, de/en, nichts abgeschnitten, keine unübersetzten Texte in en).
- [ ] **Step 5:** `docs/Pruefliste-Stand-1.md` für den Autor: Start vom USB-Stick/aus `C:\Program Files` (Einstellungsort), Tastaturrundgang ohne Maus (jede Zeile der Befehlstabelle einmal), großer Ordner, Netzlaufwerk getrennt (Hinweis „antwortet nicht“), Kopieren mit Konflikten, Verschieben auf USB-Stick und Stick abziehen, Papierkorb, Thema/Sprache, Tastenbelegung ändern/exportieren.
- [ ] **Step 6:** `build.cmd release` → Zip und SHA-256; exe auf Benutzername/Build-Pfade durchsuchen (darf nichts finden).
- [ ] **Step 7:** Commit „Stand 1: Selbsttest, Bildschirmfotos, Anleitung, Paket 0.1.0“. Pushen und das Release veröffentlichen **erst nach ausdrücklichem OK des Users**.
