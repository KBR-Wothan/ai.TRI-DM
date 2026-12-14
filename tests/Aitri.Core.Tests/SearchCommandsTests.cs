using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Suche als Befehl (Konzept 5.3, Task 9): <c>search.open</c> (Alt+F7 / Cmd+F) fragt die Suche ab, zeigt das Ergebnis als neuen Listen-Tab im
    /// aktiven Panel und merkt sie sich; F3 auf einem Treffer öffnet den Betrachter mit dem Suchbegriff und dem Dokumenttext (Index, sonst
    /// Leseprozess – nie auf dem UI-Thread); <c>search.gaps</c> zeigt die Lücken. Dazu die Eingaben des Suchdialogs (Größe, Zeitraum, Typ), die
    /// Gründe der Lücken, die Kopfzeile und „kein Index für diesen Ordner“ aus den Einstellungen im Speicher (F16). In der Sprach-Sammlung
    /// wegen der Textvergleiche.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class SearchCommandsTests : IDisposable
    {
        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        readonly TempTree _t = new("aitri-searchcmd-");

        public SearchCommandsTests() => L.Init("de");

        public void Dispose()
        {
            _t.Dispose();
            L.Init("de");
        }

        static CommandRegistry Registry()
        {
            var r = new CommandRegistry();
            CoreCommands.Register(r);
            FileCommands.Register(r);
            ViewCommands.Register(r);
            SearchCommands.Register(r);
            return r;
        }

        /// <summary>Leser im Speicher: Text je Pfad (wie ein Leseprozess), zählt die Aufrufe.</summary>
        sealed class MemReader : IIndexTextReader
        {
            public ConcurrentDictionary<string, IndexText> Texts { get; } = new(StringComparer.OrdinalIgnoreCase);
            public ConcurrentQueue<string> Calls { get; } = new();

            public Task<IndexText> ReadAsync(string path, CancellationToken ct)
            {
                Calls.Enqueue(path);
                return Task.FromResult(Texts.TryGetValue(path, out IndexText? t) ? t
                    : new IndexText([], false, false, TextState.Unreadable, "nicht lesbar"));
            }
        }

        sealed class Env : IAsyncDisposable
        {
            public required Workspace Ws;
            public required CommandRegistry R;
            public required CommandContext C;
            public required FakeUiHost Ui;
            public required AppServices S;
            public required MemReader Reader;
            public required StubShell Shell;

            public async ValueTask DisposeAsync()
            {
                foreach (PanelTab tab in Ws.Left.Tabs.Concat(Ws.Right.Tabs)) tab.Dispose();
                if (S.Readers is { } pool) await pool.DisposeAsync();
            }
        }

        async Task<Env> Setup()
        {
            _t.File("Archiv/A/Rechnung.pdf", "pdf");
            _t.File("Archiv/B/Vertrag.pdf", "pdf");
            _t.File("Archiv/B/Notiz.txt", "Die Rechnung kommt später.");
            IPlatform win = TestPlatform.Windows();
            var shell = new StubShell(win.Shell);   // externe Programme nur aufgezeichnet
            IPlatform p = new TestPlatform(win.Fs, shell);
            var ws = new Workspace(p, _t.P("Archiv"));
            await ws.Left.Active.NavigateAsync(_t.P("Archiv"));
            await ws.Right.Active.NavigateAsync(_t.P("Archiv"));
            var reader = new MemReader();
            reader.Texts[_t.P("Archiv/A/Rechnung.pdf")] = new IndexText(["Deckblatt", "die Rechnung R-1043"], true, false, TextState.Indexed, null);
            reader.Texts[_t.P("Archiv/B/Vertrag.pdf")] = new IndexText(["ein Vertrag"], true, false, TextState.Indexed, null);
            reader.Texts[_t.P("Archiv/B/Notiz.txt")] = new IndexText(["Die Rechnung kommt später."], false, false, TextState.Indexed, null);
            var settings = new AppSettings();
            var s = new AppServices
            {
                Visits = new VisitStore(),
                Favorites = new Favorites(),
                Keys = KeyMap.FromTemplate("commander"),
                Settings = settings,
                Readers = new ReaderPool(_ => reader),
                Searches = new RecentSearches(),
            };
            s.Search = new SearchEngine(p.Fs, () => s.Index, s.Readers, p.Everything, () => settings.Search ?? new SearchSettings());
            var ui = new FakeUiHost();
            var r = Registry();
            return new Env { Ws = ws, R = r, Ui = ui, S = s, Reader = reader, Shell = shell, C = new CommandContext { Ws = ws, Platform = p, Ui = ui, Services = s } };
        }

        static async Task Until(Func<bool> cond, string what)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!cond())
            {
                if (sw.Elapsed > Timeout) throw new TimeoutException("Nicht erreicht: " + what);
                await Task.Delay(5, Ct);
            }
        }

        // ---- Befehl und Tasten ----

        [Fact]
        public void SearchCommand_Keys_BothTemplates()
        {
            CommandRegistry r = Registry();
            CommandDef open = Assert.Single(r.All, d => d.Id == "search.open");
            Assert.Equal("Suchen", open.Name);
            Assert.Equal("suche finden inhalt volltext text dateien", open.Keywords);
            Assert.True(open.InPalette);
            Assert.Equal(new[] { KeyChord.Parse("Alt+F7") }, KeyMap.FromTemplate(KeyMapTemplates.Commander).For("search.open"));
            Assert.Equal(new[] { KeyChord.Parse("Meta+F") }, KeyMap.FromTemplate(KeyMapTemplates.Mac).For("search.open"));
            Assert.Empty(KeyMap.FromTemplate(KeyMapTemplates.Commander).Conflicts());
            Assert.Empty(KeyMap.FromTemplate(KeyMapTemplates.Mac).Conflicts());
            // die Lückenliste: ein Befehl mit Suchwörtern (Palette), nur im Suchergebnis
            CommandDef gaps = Assert.Single(r.All, d => d.Id == "search.gaps");
            Assert.True(gaps.InPalette);
            Assert.NotEmpty(gaps.Keywords);
        }

        /// <summary>
        /// Alt+F7: Vorschlag aktueller Ordner mit Unterordnern, mit Index; bestätigt → neuer Listen-Tab im aktiven Panel mit der Suche, der
        /// alte Tab bleibt; die Suche steht vorn in den zuletzt benutzten.
        /// </summary>
        [Fact]
        public async Task SearchCommand_Open_NewListTab_RecordsRecent()
        {
            await using Env e = await Setup();
            SearchQuery? asked = null;
            e.Ui.SearchAnswer = p => asked = p with { Text = "Rechnung" };
            Assert.True(await e.R.ExecuteAsync("search.open", e.C));
            SearchQuery proposal = Assert.Single(e.Ui.SearchProposals);
            Assert.Equal(SearchWhere.CurrentFolder, proposal.Where);
            Assert.Equal(new[] { _t.P("Archiv") }, proposal.Folders);
            Assert.True(proposal.UseIndex);
            Assert.Equal("", proposal.Text);

            Assert.Equal(2, e.Ws.Left.Tabs.Count);
            PanelTab tab = e.Ws.Left.Active;
            var source = Assert.IsType<SearchSource>(tab.List);
            Assert.Same(asked, source.Query);
            await Until(() => tab.State == LoadState.Idle && !source.Running, "Suche fertig");
            Assert.Equal(new[] { "Notiz.txt", "Rechnung.pdf" }, tab.View.Visible.Select(i => i.Entry.Name).Order(StringComparer.Ordinal));
            Assert.Equal(_t.P("Archiv"), e.Ws.Left.Tabs[0].Path);   // der Ordner-Tab bleibt
            Assert.False(e.Ws.Left.Tabs[0].IsList);
            Assert.Same(asked, Assert.Single(e.S.Searches!.All));

            // abgebrochen: nichts
            e.Ui.SearchAnswer = _ => null;
            Assert.True(await e.R.ExecuteAsync("search.open", e.C));
            Assert.Equal(2, e.Ws.Left.Tabs.Count);
            Assert.Single(e.S.Searches!.All);
        }

        /// <summary>
        /// Suchfeld oben rechts: Namen im aktuellen Ordner samt Unterordnern (neuer Listen-Tab); erneut aus dem Ergebnis heraus ersetzt die Liste
        /// im selben Tab (Ausgangsordner bleibt); mit „Inhalt“ im Dateitext; leerer Text sucht nicht.
        /// </summary>
        [Fact]
        public async Task QuickSearch_Names_ThenContent_ReplacesOwnResult()
        {
            await using Env e = await Setup();
            Assert.False(SearchCommands.QuickSearch(e.C, "   ", content: false));
            Assert.Single(e.Ws.Left.Tabs);

            Assert.True(SearchCommands.QuickSearch(e.C, "rechn", content: false));
            Assert.Equal(2, e.Ws.Left.Tabs.Count);
            PanelTab tab = e.Ws.Left.Active;
            var names = Assert.IsType<SearchSource>(tab.List);
            Assert.True(names.FromBox);
            await Until(() => tab.State == LoadState.Idle && !names.Running, "Namenssuche fertig");
            Assert.Equal(new[] { "Rechnung.pdf" }, tab.View.Visible.Select(i => i.Entry.Name));

            Assert.True(SearchCommands.QuickSearch(e.C, "Rechnung", content: true));
            Assert.Equal(2, e.Ws.Left.Tabs.Count);                      // derselbe Tab, keine neuen
            var text = Assert.IsType<SearchSource>(tab.List);
            Assert.Equal(new[] { _t.P("Archiv") }, text.Query.Folders);
            await Until(() => tab.State == LoadState.Idle && !text.Running, "Inhaltssuche fertig");
            Assert.Equal(new[] { "Notiz.txt", "Rechnung.pdf" }, tab.View.Visible.Select(i => i.Entry.Name).Order(StringComparer.Ordinal));
            Assert.Equal(2, e.S.Searches!.All.Count);
        }

        /// <summary>F3 auf einem Treffer: Betrachter mit dem ersten gesuchten Begriff und den Seiten aus dem Leseprozess (ohne Index).</summary>
        [Fact]
        public async Task ViewFile_InSearchResult_FindTextAndDocumentPages()
        {
            await using Env e = await Setup();
            e.Ui.SearchAnswer = p => p with { Text = "\"die Rechnung\" -Entwurf" };
            await e.R.ExecuteAsync("search.open", e.C);
            PanelTab tab = e.Ws.Left.Active;
            await Until(() => tab.State == LoadState.Idle && tab.View.Visible.Count == 2, "Suche fertig");
            string pdf = _t.P("Archiv/A/Rechnung.pdf");
            Assert.True(tab.View.TrySelectPath(pdf));
            // S4-R31: eine Betrachterregel für .pdf gilt im Suchergebnis nicht – F3 öffnet immer den eingebauten mit Begriff und Text
            e.S.Settings.Tools.Viewers.Add(new ToolRule { Extensions = "pdf", Program = "Anzeige.exe" });

            Assert.True(await e.R.ExecuteAsync("view.file", e.C));
            Assert.Empty(e.Shell.OpenWithCalls);
            ViewerOptions options = Assert.Single(e.Ui.ViewerOptionsSeen)!;
            Assert.Equal("die Rechnung", options.FindText);
            Assert.Equal(pdf, e.Ui.ViewerOpens[0].Files[e.Ui.ViewerOpens[0].Index]);
            IReadOnlyList<string>? pages = await options.DocumentPages!(pdf, Ct).WaitAsync(Timeout, Ct);
            Assert.Equal(new[] { "Deckblatt", "die Rechnung R-1043" }, pages);
            // kein Text (nicht lesbar): null – der Betrachter zeigt die Datei wie sonst
            Assert.Null(await options.DocumentPages(_t.P("Archiv/B/Notiz.txt") + ".fehlt", Ct).WaitAsync(Timeout, Ct));

            // im Ordner-Tab: die Regel gilt (externes Programm); ohne Regel der Betrachter wie bisher, ohne Optionen
            e.Ws.Left.ActiveIndex = 0;
            await e.Ws.Left.Active.NavigateAsync(_t.P("Archiv/A"));
            Assert.True(e.Ws.Left.Active.View.TrySelect("Rechnung.pdf"));
            Assert.True(await e.R.ExecuteAsync("view.file", e.C));
            Assert.Equal("Anzeige.exe", Assert.Single(e.Shell.OpenWithCalls).Program);
            Assert.Single(e.Ui.ViewerOptionsSeen);
            e.S.Settings.Tools.Viewers.Clear();
            Assert.True(await e.R.ExecuteAsync("view.file", e.C));
            Assert.Null(e.Ui.ViewerOptionsSeen[1]);
        }

        /// <summary>Die Seiten kommen aus dem Index, wenn er sie hat – der Leseprozess bleibt dann ungefragt.</summary>
        [Fact]
        public async Task DocumentPages_FromIndexFirst()
        {
            await using Env e = await Setup();
            string pdf = _t.P("Archiv/A/Rechnung.pdf");
            var index = new PagesIndex { [pdf] = ["aus dem Index"] };
            Func<string, CancellationToken, Task<IReadOnlyList<string>?>> pages = SearchCommands.DocumentPages(() => index, e.S.Readers);
            // F16: die Datenbank wird nicht im Aufruf gelesen – er kehrt zurück, während das Lesen noch hängt
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Task<IReadOnlyList<string>?> first = pages(pdf, Ct);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), "PageTexts lief im Aufruf");
            Assert.False(first.IsCompleted);
            index.Gate.Set();
            Assert.Equal(new[] { "aus dem Index" }, await first.WaitAsync(Timeout, Ct));
            Assert.Empty(e.Reader.Calls);
            // nicht im Index: der Leseprozess
            Assert.Equal(new[] { "ein Vertrag" }, await pages(_t.P("Archiv/B/Vertrag.pdf"), Ct).WaitAsync(Timeout, Ct));
        }

        /// <summary>Nur <see cref="ISearchIndex.PageTexts(string)"/> zählt; der Rest wird nie gefragt.</summary>
        sealed class PagesIndex : Dictionary<string, IReadOnlyList<string>>, ISearchIndex
        {
            public PagesIndex() : base(StringComparer.OrdinalIgnoreCase) { }
            /// <summary>Hält <see cref="PageTexts(string)"/> an (höchstens 5 s), bis es gesetzt ist.</summary>
            public ManualResetEventSlim Gate { get; } = new(false);
            public IndexPlace Place { get; } = new(Path.GetTempPath(), false);
            public bool IsWriter => false;
            public IReadOnlyList<IndexRoot> Roots() => throw new NotSupportedException();
            public IndexRoot? RootOf(string path) => throw new NotSupportedException();
            public IEnumerable<IndexedFile> FilesUnder(string dir, CancellationToken ct) => throw new NotSupportedException();
            public IReadOnlySet<long> FilesContaining(string literal, IReadOnlyList<string> scopes, CancellationToken ct) => throw new NotSupportedException();
            public IReadOnlySet<long> AllTextFiles(IReadOnlyList<string> scopes, CancellationToken ct) => throw new NotSupportedException();
            public IndexedFile? Get(long id) => throw new NotSupportedException();
            public IReadOnlyDictionary<long, IReadOnlyList<string>> PageTexts(IReadOnlyList<long> ids, CancellationToken ct) => throw new NotSupportedException();
            public long SizeBytes() => 0;
            public void Dispose() { }

            public IReadOnlyList<string>? PageTexts(string path)
            {
                Gate.Wait(TimeSpan.FromSeconds(5));
                return TryGetValue(path, out IReadOnlyList<string>? p) ? p : null;
            }
        }

        /// <summary><c>search.gaps</c>: nur in einem Suchergebnis; zeigt dessen Lücken.</summary>
        [Fact]
        public async Task SearchGaps_OnlyInSearchResult()
        {
            await using Env e = await Setup();
            Assert.False(e.R.CanExecute("search.gaps", e.C));
            Assert.Equal("Die Liste der nicht durchsuchten Dateien gibt es nur in einem Suchergebnis.", e.R.WhyNot("search.gaps", e.C));
            e.Ui.SearchAnswer = p => p with { Text = "Rechnung" };
            await e.R.ExecuteAsync("search.open", e.C);
            Assert.True(await e.R.ExecuteAsync("search.gaps", e.C));
            Assert.Same(e.Ws.Left.Active.List, Assert.Single(e.Ui.GapsShown));
        }

        /// <summary>Ohne Suchmaschine (z. B. Infobereich): nicht verfügbar, mit Grund.</summary>
        [Fact]
        public async Task SearchCommand_WithoutEngine_NotAvailable()
        {
            await using Env e = await Setup();
            e.S.Search = null;
            Assert.False(e.R.CanExecute("search.open", e.C));
            Assert.Equal("In diesem Fenster gibt es keine Suche.", e.R.WhyNot("search.open", e.C));
        }

        // ---- Eingaben des Suchdialogs ----

        [Fact]
        public void SearchForm_Size_Date_Period_Type()
        {
            CultureInfo de = CultureInfo.GetCultureInfo("de-DE");
            Assert.True(SearchForm.TryParseSize("", de, out long? none));
            Assert.Null(none);
            Assert.True(SearchForm.TryParseSize("500", de, out long? b));
            Assert.Equal(500, b);
            Assert.True(SearchForm.TryParseSize("5 MB", de, out b));
            Assert.Equal(5L << 20, b);
            Assert.True(SearchForm.TryParseSize("1,5kb", de, out b));
            Assert.Equal(1536, b);
            Assert.True(SearchForm.TryParseSize("2 GB", de, out b));
            Assert.Equal(2L << 30, b);
            Assert.False(SearchForm.TryParseSize("viel", de, out _));
            Assert.False(SearchForm.TryParseSize("-3", de, out _));

            Assert.True(SearchForm.TryParseDay("02.01.2026", de, out DateTime? day));
            Assert.Equal(new DateTime(2026, 1, 2), day);
            Assert.True(SearchForm.TryParseDay(" ", de, out day));
            Assert.Null(day);
            Assert.False(SearchForm.TryParseDay("gestern", de, out _));

            var today = new DateTime(2026, 12, 12, 15, 30, 0);
            Assert.Equal((today.Date, today.Date), SearchForm.Range(SearchPeriod.Today, today));
            Assert.Equal((new DateTime(2026, 12, 6), today.Date), SearchForm.Range(SearchPeriod.Last7Days, today));
            Assert.Equal((new DateTime(2026, 11, 13), today.Date), SearchForm.Range(SearchPeriod.Last30Days, today));
            Assert.Equal((new DateTime(2026, 1, 1), today.Date), SearchForm.Range(SearchPeriod.ThisYear, today));

            Assert.Null(SearchForm.Criteria(null, null, null, null, SearchType.All, ""));
            FilterCriteria docs = SearchForm.Criteria(null, null, null, null, SearchType.Documents, "")!;
            Assert.Equal(new[] { "pdf", "docx", "doc" }, docs.Extensions);
            Assert.Equal(SearchType.Documents, SearchForm.TypeOf(docs));
            FilterCriteria folders = SearchForm.Criteria(null, null, null, null, SearchType.Folders, "")!;
            Assert.True(folders.FoldersOnly);
            Assert.Equal(SearchType.Folders, SearchForm.TypeOf(folders));
            FilterCriteria own = SearchForm.Criteria(1, 2, new DateTime(2026, 1, 1), null, SearchType.Extensions, "*.txt; .md,csv")!;
            Assert.Equal(new[] { "txt", "md", "csv" }, own.Extensions);
            Assert.Equal(SearchType.Extensions, SearchForm.TypeOf(own));
            Assert.Equal("txt; md; csv", SearchForm.ExtensionsText(own));
            Assert.Equal((1L, 2L), (own.MinBytes!.Value, own.MaxBytes!.Value));
            Assert.Equal(SearchType.All, SearchForm.TypeOf(null));
        }

        [Fact]
        public void SearchForm_GapReasons_Verbatim()
        {
            var expected = new Dictionary<GapReason, string>
            {
                [GapReason.NoTextLayer] = "Scan ohne Textebene",
                [GapReason.NoTextFound] = "Scan, Text erkannt – keiner gefunden",
                [GapReason.Protected] = "verschlüsselt/geschützt",
                [GapReason.TooLarge] = "zu groß",
                [GapReason.Unsupported] = "Format nicht unterstützt",
                [GapReason.Unreadable] = "nicht lesbar",
                [GapReason.Unreachable] = "Ort nicht erreichbar",
                [GapReason.IndexIncomplete] = "Index noch unvollständig",
            };
            Assert.Equal(Enum.GetValues<GapReason>().Length, expected.Count);
            foreach ((GapReason r, string text) in expected) Assert.Equal(text, SearchForm.ReasonText(r));
            Assert.Equal("3 Dateien nicht durchsucht", SearchForm.GapLine(3));
        }

        /// <summary>F16: „kein Index für diesen Ordner“ aus den Suchorten der Einstellungen im Speicher – Ausschlüsse zählen, Groß/Klein nach dem Dateisystem.</summary>
        [Fact]
        public void SearchForm_HasIndex_FromSettingsLocations()
        {
            var s = new SearchSettings
            {
                Locations = [new SearchLocation { Path = @"C:\Archiv", Excluded = [@"C:\Archiv\Privat"] }],
            };
            StringComparer cmp = StringComparer.OrdinalIgnoreCase;
            Assert.True(SearchForm.HasIndex(s, @"C:\Archiv", cmp));
            Assert.True(SearchForm.HasIndex(s, @"c:\archiv\2026\Rechnungen", cmp));
            Assert.False(SearchForm.HasIndex(s, @"C:\Archiv\Privat\Briefe", cmp));
            Assert.False(SearchForm.HasIndex(s, @"C:\Archiv2", cmp));
            Assert.False(SearchForm.HasIndex(s, @"D:\", cmp));
            Assert.False(SearchForm.HasIndex(null, @"C:\Archiv", cmp));

            // M3: liegt der Ordner in einem Ausschluss eines Suchorts, gibt es kein „Index anlegen“ – mit Grund (die Ausnahme bleibt)
            Assert.Equal(@"C:\Archiv", SearchForm.ExcludingLocation(s, @"C:\Archiv\Privat\Briefe", cmp));
            Assert.Null(SearchForm.ExcludingLocation(s, @"C:\Archiv\2026", cmp));
            Assert.Null(SearchForm.ExcludingLocation(s, @"D:\Neu", cmp));
            Assert.Equal(@"Dieser Ordner ist im Suchort „C:\Archiv“ ausgeschlossen – die Ausnahme bleibt bestehen, hier entsteht kein eigener Index.",
                SearchForm.CreateIndexWhyNot(new Control { Ready = true, IsWriter = true }, s, @"C:\Archiv\Privat", cmp));
            Assert.Null(SearchForm.CreateIndexWhyNot(new Control { Ready = true, IsWriter = true }, s, @"D:\Neu", cmp));
            Assert.Equal("Der Index wird von einem anderen ai.TRI-Fenster gepflegt.",
                SearchForm.CreateIndexWhyNot(new Control { Ready = true }, s, @"C:\Archiv\Privat", cmp));
        }

        /// <summary>F20 mit M5: „Index anlegen“ nur im Fenster, das den Index pflegt; der Grund nennt ein Scheitern hier statt „anderes Fenster“.</summary>
        [Fact]
        public void SearchForm_IndexWhyNot_ReaderWindowAndFailure()
        {
            Assert.Null(SearchForm.IndexWhyNot(new Control { Ready = true, IsWriter = true }));
            Assert.Equal("Der Index wird von einem anderen ai.TRI-Fenster gepflegt.", SearchForm.IndexWhyNot(new Control { Ready = true, IsWriter = false }));
            Assert.Equal("kaputt", SearchForm.IndexWhyNot(new Control { Ready = true, Failure = "kaputt" }));
            Assert.Equal("Der Suchindex wird gerade geöffnet.", SearchForm.IndexWhyNot(new Control()));
            Assert.Equal("In diesem Fenster gibt es keinen Suchindex.", SearchForm.IndexWhyNot(null));
        }

        /// <summary>
        /// F19: „Suchorte verwalten“ (Palette, ohne Taste) öffnet die Einstellungen in der Gruppe „Suche“ – auch in einem Fenster, das den Index
        /// nicht pflegt (dort ist das Ändern gesperrt und nennt den Grund).
        /// </summary>
        [Fact]
        public async Task SearchLocations_Command_OpensGroup()
        {
            await using Env e = await Setup();
            CommandDef d = Assert.Single(e.R.All, x => x.Id == "search.locations");
            Assert.Equal("Suchorte verwalten", d.Name);
            Assert.True(d.InPalette);
            Assert.Contains("suchorte", d.Keywords);
            Assert.Contains("ausschlüsse", d.Keywords);
            Assert.Empty(KeyMap.FromTemplate(KeyMapTemplates.Commander).For("search.locations"));
            Assert.Empty(KeyMap.FromTemplate(KeyMapTemplates.Mac).For("search.locations"));

            Assert.True(await e.R.ExecuteAsync("search.locations", e.C));
            e.S.IndexControl = new Control { Ready = true, IsWriter = false };
            Assert.True(await e.R.ExecuteAsync("search.locations", e.C));
            Assert.Equal(new string?[] { "search", "search" }, e.Ui.SettingsGroups);
            Assert.Equal("search", SearchCommands.SettingsGroup);
        }

        /// <summary>
        /// „Index für diesen Ordner anlegen“ (Palette, Kopfzeile ohne Index, Einstellungen): nur im Fenster, das den Index pflegt, nicht für einen
        /// Ordner, der schon in einem Suchort liegt; ausgeführt legt die Oberfläche den Suchort für den Ordner des aktiven Tabs an.
        /// </summary>
        [Fact]
        public async Task CreateIndex_Command_WhyNot_ThenCreatesForActiveFolder()
        {
            await using Env e = await Setup();
            CommandDef d = Assert.Single(e.R.All, x => x.Id == "index.create");
            Assert.Equal("Index für diesen Ordner anlegen", d.Name);
            Assert.True(d.InPalette);
            Assert.Contains("anlegen", d.Keywords);
            string folder = e.Ws.Active.Active.Path;
            StringComparer names = e.C.Platform.Fs.NameComparer;

            Assert.Equal("In diesem Fenster gibt es keinen Suchindex.", e.R.WhyNot("index.create", e.C));
            e.S.IndexControl = new Control { Ready = true, IsWriter = false };
            Assert.Equal("Der Index wird von einem anderen ai.TRI-Fenster gepflegt.", e.R.WhyNot("index.create", e.C));
            e.S.IndexControl = new Control { Ready = true, IsWriter = true };
            Assert.Null(SearchCommands.CreateIndexWhyNot(e.S, folder, names));
            Assert.Equal("Hier gibt es keinen Ordner, für den ein Index angelegt werden kann.", SearchCommands.CreateIndexWhyNot(e.S, "", names));

            Assert.True(await e.R.ExecuteAsync("index.create", e.C));
            Assert.Equal(new[] { folder }, e.Ui.IndexCreated);

            e.S.Settings.Search = new SearchSettings { Locations = [new SearchLocation { Path = FsPath.Parent(folder)! }] };
            Assert.Equal("Dieser Ordner liegt schon in einem Suchort – er hat einen Index.", e.R.WhyNot("index.create", e.C));
            Assert.False(await e.R.ExecuteAsync("index.create", e.C));
            Assert.Single(e.Ui.IndexCreated);
        }

        /// <summary>
        /// Einmaliger Hinweis beim Start: Archivwurzeln der Belegeingang-Jobs, die noch kein Suchort sind – je Ordner einmal, ohne leere oder
        /// relative; eine Wurzel in einem Suchort zählt als durchsuchbar, eine in seinen Ausschlüssen wird nicht angeboten (kein Suchort im
        /// Ausschluss). Nur Speicher.
        /// </summary>
        [Fact]
        public void SearchForm_UnsearchedArchives()
        {
            var s = new SearchSettings
            {
                Locations = [new SearchLocation { Path = @"D:\Archiv" }, new SearchLocation { Path = @"E:\Belege", Excluded = [@"E:\Belege\Alt"] }],
            };
            JobDefinition[] jobs =
            [
                new InboxJob { Name = "Im Suchort", ArchiveRoot = @"D:\Archiv\2026" },
                new InboxJob { Name = "Neu", ArchiveRoot = @"F:\Belegarchiv" },
                new InboxJob { Name = "Doppelt", ArchiveRoot = @"f:\belegarchiv\" },
                new InboxJob { Name = "Leer", ArchiveRoot = "  " },
                new InboxJob { Name = "Relativ", ArchiveRoot = "Archiv" },
                new InboxJob { Name = "Ausgeschlossen", ArchiveRoot = @"E:\Belege\Alt\2025" },
                new InboxJob { Name = "Zweiter", ArchiveRoot = @"G:\Ablage" },
            ];
            StringComparer cmp = StringComparer.OrdinalIgnoreCase;
            Assert.Equal(new[] { @"F:\Belegarchiv", @"G:\Ablage" }, SearchForm.UnsearchedArchives(s, jobs, cmp));
            Assert.Equal(new[] { @"D:\Archiv\2026", @"F:\Belegarchiv", @"E:\Belege\Alt\2025", @"G:\Ablage" },
                SearchForm.UnsearchedArchives(null, jobs, cmp));
            Assert.Empty(SearchForm.UnsearchedArchives(s, [], cmp));
        }

        sealed class Control : IIndexControl
        {
            public IndexPlace? Place => null;
            public ISearchIndex? Index => null;
            public bool Ready { get; init; }
            public bool IsWriter { get; init; }
            public string? Failure { get; init; }
            public IndexProgress Progress => IndexProgress.Idle;
            public event Action? Changed { add { } remove { } }
            public Task UpdateNowAsync() => Task.CompletedTask;
            public void Pause() { }
            public void Resume() { }
            public Task AddLocationAsync(SearchLocation l) => Task.CompletedTask;
            public Task RemoveLocationAsync(string path) => Task.CompletedTask;
            public Task DeleteIndexAsync(string? location) => Task.CompletedTask;
        }

        /// <summary>
        /// Kopfzeile „{Begriff} · {Ort} · {mit Index|ohne Index} · {Dauer} · {n} Treffer“; im Lauf „sucht …“; unvollständig nie als vollständig
        /// (Hinweise zum Lauf, abgebrochen); Namen über Everything genannt (S4-R28).
        /// </summary>
        [Fact]
        public void SearchForm_Header()
        {
            CultureInfo de = CultureInfo.GetCultureInfo("de-DE");
            var q = new SearchQuery("Rechnung", "", NameMode.Pattern, null, 0, SearchWhere.CurrentFolder, [@"C:\Archiv"], true);
            Assert.Equal(@"Rechnung · C:\Archiv · mit Index · 0,4 s · 3 Treffer",
                SearchForm.Header("Rechnung", q, usedIndex: true, TimeSpan.FromMilliseconds(400), 3, running: false, incomplete: false, everything: false, de));
            Assert.Equal(@"Rechnung · C:\Archiv · ohne Index · sucht … · 1 Treffer",
                SearchForm.Header("Rechnung", q, usedIndex: false, TimeSpan.FromSeconds(2), 1, running: true, incomplete: false, everything: false, de));
            Assert.Equal(@"Rechnung · alle Suchorte · ohne Index · 1:05 min · 0 Treffer · unvollständig",
                SearchForm.Header("Rechnung", q with { Where = SearchWhere.AllLocations }, false, TimeSpan.FromSeconds(65), 0, false, incomplete: true, everything: false, de));
            Assert.Equal(@"*.pdf · A, B · ohne Index · 12 s · 2 Treffer · Namen über Everything – dessen Ausschlüsse gelten",
                SearchForm.Header("*.pdf", q with { Where = SearchWhere.MarkedFolders, Folders = [@"C:\Archiv\A", @"C:\Archiv\B"] }, false,
                    TimeSpan.FromSeconds(12), 2, false, false, everything: true, de));
            L.Init("en");
            Assert.Equal(@"Rechnung · C:\Archiv · with index · 0.4 s · 3 hits",
                SearchForm.Header("Rechnung", q, usedIndex: true, TimeSpan.FromMilliseconds(400), 3, false, false, false, CultureInfo.GetCultureInfo("en-US")));
        }
    }
}
