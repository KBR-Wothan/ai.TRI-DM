using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    [Collection(LanguageCollection.Name)]   // vergleicht Meldungen über L.T/L.F: nicht parallel zu Tests, die die Sprache umstellen
    public class CoreCommandsTests
    {
        public CoreCommandsTests() => L.Init("de");   // Sprache selbst setzen: die Reihenfolge der Klassen in der Sammlung ist nicht fest

        static readonly string Root = Path.Combine(Path.GetTempPath(), "aitri-fake-cmd");
        static string P(params string[] parts) => parts.Aggregate(Root, FsPath.Combine);
        static FileEntry F(string n) => FakeFileSystem.File(n);
        static FileEntry D(string n) => FakeFileSystem.Dir(n);
        static KeyChord K(string s) => KeyChord.Parse(s);

        static string[] Names(PanelTab t) => t.View.Visible.Where(i => !i.IsParent).Select(i => i.Entry.Name).ToArray();

        sealed class Env
        {
            public required Workspace Ws;
            public required CommandRegistry R;
            public required CommandContext C;
            public required FakeUiHost Ui;
            public required AppServices S;
            public PanelTab Left => Ws.Left.Active;
            public PanelTab Right => Ws.Right.Active;
            public Task<bool> Run(string id) => R.ExecuteAsync(id, C);
        }

        /// <summary>Links P("L") (Ordner "sub", Dateien "a.txt", "b.txt"), rechts P("R"); beide fertig geladen, links aktiv.</summary>
        static async Task<Env> Setup(Action<FakeFileSystem>? more = null)
        {
            var fs = new FakeFileSystem()
                .AddDir(P("L"), D("sub"), F("a.txt"), F("b.txt"))
                .AddDir(P("L", "sub"), F("s1"), F("s2"))
                .AddDir(P("R"), F("r1"))
                .AddDir(P("Leer"));
            more?.Invoke(fs);
            var p = new FakePlatform(fs);
            var ws = new Workspace(p, P("L"));
            await ws.Left.Active.NavigateAsync(P("L"));
            await ws.Right.Active.NavigateAsync(P("R"));
            var ui = new FakeUiHost();
            var s = new AppServices { Visits = new VisitStore(), Favorites = new Favorites(), Keys = KeyMap.FromTemplate("commander") };
            var r = new CommandRegistry();
            CoreCommands.Register(r);
            return new Env { Ws = ws, R = r, Ui = ui, S = s, C = new CommandContext { Ws = ws, Platform = p, Ui = ui, Services = s } };
        }

        /// <summary>Wartet, bis kein Tab mehr lädt (neue Tabs laden im Hintergrund).</summary>
        static async Task Settle(Env e)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (e.Ws.Left.Tabs.Concat(e.Ws.Right.Tabs).Any(t => t.State is LoadState.Loading or LoadState.Slow))
            {
                if (sw.ElapsedMilliseconds > 10000) throw new TimeoutException("Tabs laden noch");
                await Task.Delay(5, TestContext.Current.CancellationToken);
            }
        }

        // ---- Navigation ----

        [Fact]
        public async Task NavOpen_OnFile_OpensWithDefaultProgram()
        {
            var e = await Setup();
            Assert.True(e.Left.View.TrySelect("a.txt"));
            Assert.True(await e.Run("nav.open"));
            Assert.Equal(new[] { P("L", "a.txt") }, ((FakeShell)e.C.Platform.Shell).Opened);
            Assert.Equal(P("L"), e.Left.Path);
        }

        /// <summary>
        /// Enter auf einer Datei eines hängenden Netzlaufwerks: ShellExecute hängt, der Befehl kehrt trotzdem sofort zurück (der Aufrufer
        /// ist der UI-Thread); geöffnet wird, sobald die Shell antwortet. Ein Fehler der Shell wird gemeldet.
        /// </summary>
        [Fact]
        public async Task NavOpen_OnFile_HangingShell_DoesNotBlockCaller_ErrorIsNotified()
        {
            var e = await Setup();
            var shell = (FakeShell)e.C.Platform.Shell;
            using var gate = new System.Threading.ManualResetEventSlim(false);
            shell.OpenGate = gate;
            Assert.True(e.Left.View.TrySelect("a.txt"));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            Task<bool> run = e.Run("nav.open");
            Assert.True(sw.ElapsedMilliseconds < 2000, $"nav.open blockierte {sw.ElapsedMilliseconds} ms");
            Assert.False(run.IsCompleted);
            Assert.Empty(shell.Opened);
            gate.Set();
            Assert.True(await run.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.Equal(new[] { P("L", "a.txt") }, shell.Opened);
            Assert.Empty(e.Ui.Notes);

            shell.OpenThrows = new FsException(FsError.NetworkUnreachable, P("L", "a.txt"), "Netzwerkpfad nicht erreichbar");
            Assert.True(await e.Run("nav.open"));
            Assert.Equal(("Netzwerkpfad nicht erreichbar", true), Assert.Single(e.Ui.Notes));
        }

        [Fact]
        public async Task NavOpen_OnFolder_Navigates()
        {
            var e = await Setup();
            Assert.True(e.Left.View.TrySelect("sub"));
            Assert.True(await e.Run("nav.open"));
            Assert.Equal(P("L", "sub"), e.Left.Path);
            Assert.Equal(new[] { "s1", "s2" }, Names(e.Left));
            Assert.Empty(e.Ui.Notes);
        }

        [Fact]
        public async Task NavOpen_OnParentRow_GoesUp_CursorOnLeftFolder()
        {
            var e = await Setup();
            await e.Left.NavigateAsync(P("L", "sub"));
            e.Left.View.Cursor = 0;
            Assert.True(e.Left.View.Current!.IsParent);
            Assert.True(await e.Run("nav.open"));
            Assert.Equal(P("L"), e.Left.Path);
            Assert.Equal("sub", e.Left.View.Current!.Entry.Name);
        }

        [Fact]
        public async Task NavParent_WithFilter_DeletesFilterCharFirst()
        {
            var e = await Setup();
            await e.Left.NavigateAsync(P("L", "sub"));
            var back = K("Back");
            Assert.Equal(TypeAheadResult.FilterChanged, TypeAhead.Handle(e.Left.View, default, "s"));
            Assert.Equal(TypeAheadResult.FilterChanged, TypeAhead.Handle(e.Left.View, default, "1"));
            Assert.Equal("s1", e.Left.View.Filter);

            Assert.Equal(TypeAheadResult.FilterChanged, TypeAhead.Handle(e.Left.View, back, null));
            Assert.Equal("s", e.Left.View.Filter);
            Assert.Equal(TypeAheadResult.FilterChanged, TypeAhead.Handle(e.Left.View, back, null));
            Assert.Equal("", e.Left.View.Filter);
            Assert.Equal(P("L", "sub"), e.Left.Path);

            Assert.Equal(TypeAheadResult.GoParent, TypeAhead.Handle(e.Left.View, back, null));
            Assert.Equal("nav.parent", e.S.Keys.Lookup(back));
            Assert.True(await e.Run("nav.parent"));
            Assert.Equal(P("L"), e.Left.Path);
            Assert.Equal("sub", e.Left.View.Current!.Entry.Name);
        }

        [Fact]
        public async Task NavParent_AtRoot_NotAvailable()
        {
            string root = FsPath.Root(P("L"));
            var e = await Setup(fs => fs.AddDir(root, D("x")));
            await e.Left.NavigateAsync(root);
            Assert.Equal(root, e.Left.Path);
            Assert.False(e.R.CanExecute("nav.parent", e.C));
            Assert.False(await e.Run("nav.parent"));
            Assert.False(e.R.CanExecute("nav.root", e.C));
        }

        [Fact]
        public async Task NavRoot_GoesToRoot()
        {
            var e = await Setup(fs => fs.AddDir(FsPath.Root(P("L")), D("x")));
            Assert.True(await e.Run("nav.root"));
            Assert.Equal(FsPath.Root(P("L")), e.Left.Path);
        }

        [Fact]
        public async Task NavBackForward_FollowHistory()
        {
            var e = await Setup();
            Assert.True(e.Left.View.TrySelect("sub"));
            await e.Run("nav.open");
            Assert.True(await e.Run("nav.back"));
            Assert.Equal(P("L"), e.Left.Path);
            Assert.True(await e.Run("nav.forward"));
            Assert.Equal(P("L", "sub"), e.Left.Path);
            Assert.False(e.R.CanExecute("nav.forward", e.C));
        }

        [Fact]
        public async Task Favorite3_NavigatesToItsPath()
        {
            var e = await Setup();
            e.S.Favorites.Items.Add(new Favorite("Rechts", P("R"), 3));
            e.S.Favorites.Items.Add(new Favorite("Ohne Taste", P("L", "sub"), null));
            Assert.True(await e.Run("nav.favorite3"));
            Assert.Equal(P("R"), e.Left.Path);
            Assert.Equal(new[] { "r1" }, Names(e.Left));
            Assert.False(e.R.CanExecute("nav.favorite4", e.C));
            Assert.False(await e.Run("nav.favorite4"));
        }

        [Fact]
        public async Task QuickJump_PickedPath_NavigatesAndRecordsVisit()
        {
            var e = await Setup();
            var now = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
            VisitWiring.Attach(e.Ws, e.S.Visits, () => now);
            e.Ui.QuickJumpResult = P("L", "sub");

            Assert.True(await e.Run("nav.quickJump"));

            Assert.Equal(1, e.Ui.Count(nameof(IUiHost.PickQuickJumpAsync)));
            Assert.Equal(P("L", "sub"), e.Left.Path);
            var v = Assert.Single(e.S.Visits.All);
            Assert.Equal(P("L", "sub"), v.Path);
            Assert.Equal(1, v.Count);
            Assert.Equal(now, v.LastUtc);
        }

        [Fact]
        public async Task QuickJump_Cancelled_StaysPut()
        {
            var e = await Setup();
            e.Ui.QuickJumpResult = null;
            Assert.True(await e.Run("nav.quickJump"));
            Assert.Equal(P("L"), e.Left.Path);
        }

        [Fact]
        public async Task DrivesRight_PicksForRightSide_NavigatesRightAndActivatesIt()
        {
            var e = await Setup();
            e.Ui.DriveResult = P("L", "sub");
            Assert.True(await e.Run("nav.drivesRight"));
            Assert.Equal(new[] { Side.Right }, e.Ui.DriveSides);
            Assert.Equal(P("L", "sub"), e.Right.Path);
            Assert.Equal(P("L"), e.Left.Path);
            Assert.Equal(Side.Right, e.Ws.ActiveSide);
        }

        [Fact]
        public async Task OpenInRight_OpensCursorFolderInRightPanel()
        {
            var e = await Setup();
            Assert.True(e.Left.View.TrySelect("sub"));
            Assert.True(await e.Run("nav.openInRight"));
            Assert.Equal(P("L", "sub"), e.Right.Path);
            Assert.Equal(new[] { "s1", "s2" }, Names(e.Right));
            Assert.Equal(P("L"), e.Left.Path);
            Assert.Equal(Side.Left, e.Ws.ActiveSide);

            Assert.True(e.Left.View.TrySelect("a.txt"));
            Assert.False(e.R.CanExecute("nav.openInRight", e.C));
        }

        // ---- Panels und Tabs ----

        [Fact]
        public async Task PanelSwitch_And_Swap()
        {
            var e = await Setup();
            var left = e.Left;
            Assert.True(await e.Run("panel.switch"));
            Assert.Equal(Side.Right, e.Ws.ActiveSide);
            Assert.True(await e.Run("panel.swap"));
            Assert.Same(left, e.Right);
        }

        [Fact]
        public async Task PanelSameFolder_ShowsActiveFolderRight_LockedInList()
        {
            var e = await Setup();
            Assert.True(await e.Run("panel.sameFolder"));
            Assert.Equal(P("L"), e.Right.Path);
            Assert.Equal(Side.Left, e.Ws.ActiveSide);

            await e.Left.ShowListAsync(new FlatSource(e.C.Platform.Fs, P("L"), new WalkRules(true, Array.Empty<string>())));
            Assert.False(e.R.CanExecute("panel.sameFolder", e.C));
        }

        [Fact]
        public async Task Tabs_NewCloseNextPrev()
        {
            var e = await Setup();
            Assert.False(e.R.CanExecute("tab.close", e.C));
            Assert.False(e.R.CanExecute("tab.next", e.C));
            Assert.True(await e.Run("tab.new"));
            await Settle(e);
            Assert.Equal(2, e.Ws.Left.Tabs.Count);
            Assert.Equal(1, e.Ws.Left.ActiveIndex);
            Assert.Equal(P("L"), e.Left.Path);
            Assert.True(await e.Run("tab.next"));
            Assert.Equal(0, e.Ws.Left.ActiveIndex);
            Assert.True(await e.Run("tab.prev"));
            Assert.Equal(1, e.Ws.Left.ActiveIndex);
            Assert.True(await e.Run("tab.close"));
            Assert.Single(e.Ws.Left.Tabs);
        }

        [Fact]
        public async Task ViewHidden_TogglesAllTabsOfBothSides()
        {
            var e = await Setup(fs => fs.Add(P("L"), new FileEntry { Name = "geheim", Kind = EntryKind.File, IsHidden = true }));
            await e.Left.RefreshAsync();
            Assert.DoesNotContain("geheim", Names(e.Left));
            Assert.True(await e.Run("view.hidden"));
            Assert.Contains("geheim", Names(e.Left));
            Assert.True(e.Right.View.ShowHidden);
            Assert.True(await e.Run("view.hidden"));
            Assert.False(e.Left.View.ShowHidden);
            Assert.False(e.Right.View.ShowHidden);
        }

        [Fact]
        public async Task ViewSort_SetsKey_RepeatReverses()
        {
            var e = await Setup();
            Assert.True(await e.Run("view.sortSize"));
            Assert.Equal(SortKey.Size, e.Left.View.Sort);
            Assert.False(e.Left.View.Descending);
            Assert.True(await e.Run("view.sortSize"));
            Assert.True(e.Left.View.Descending);
            Assert.True(await e.Run("view.sortDate"));
            Assert.Equal(SortKey.Modified, e.Left.View.Sort);
            Assert.True(await e.Run("view.sortExt"));
            Assert.Equal(SortKey.Ext, e.Left.View.Sort);
            Assert.True(await e.Run("view.sortName"));
            Assert.Equal(SortKey.Name, e.Left.View.Sort);
        }

        // ---- Markieren und Lostippen ----

        [Fact]
        public async Task SelToggle_MarksAndMovesDown()
        {
            var e = await Setup();
            Assert.True(e.Left.View.TrySelect("a.txt"));
            int at = e.Left.View.Cursor;
            Assert.True(await e.Run("sel.toggle"));
            Assert.True(e.Left.View.Visible[at].Marked);
            Assert.Equal(at + 1, e.Left.View.Cursor);
            Assert.Equal("b.txt", e.Left.View.Current!.Entry.Name);
        }

        [Fact]
        public async Task Space_EmptyFilter_LeavesKeyToKeyMap_NonEmptyFilter_Appends()
        {
            var e = await Setup();
            var v = e.Left.View;
            Assert.True(v.TrySelect("a.txt"));
            // bei leerem Filter gehört die Leertaste der Tastenbelegung (Markieren und Ordnergröße): das Lostippen tut nichts
            Assert.Equal(TypeAheadResult.None, TypeAhead.Handle(v, K("Space"), null));
            Assert.Equal(TypeAheadResult.None, TypeAhead.Handle(v, default, " "));
            Assert.DoesNotContain(v.Visible, i => i.Marked);
            Assert.Equal("a.txt", v.Current!.Entry.Name);
            Assert.Equal("", v.Filter);
            Assert.Equal("sel.toggleSize", e.S.Keys.Lookup(K("Space")));
            Assert.True(await e.Run("sel.toggleSize"));
            Assert.Contains(v.Visible, i => i.Entry.Name == "a.txt" && i.Marked);
            Assert.Equal("b.txt", v.Current!.Entry.Name);

            Assert.Equal(TypeAheadResult.FilterChanged, TypeAhead.Handle(v, default, "a"));
            Assert.Equal(TypeAheadResult.FilterChanged, TypeAhead.Handle(v, K("Space"), null));
            Assert.Equal("a ", v.Filter);
            Assert.Equal(TypeAheadResult.FilterChanged, TypeAhead.Handle(v, default, " "));
            Assert.Equal("a  ", v.Filter);
        }

        [Fact]
        public async Task TypeAhead_Printable_Filters_Escape_Clears_CommandModifiersIgnored()
        {
            var e = await Setup();
            var v = e.Left.View;
            Assert.Equal(TypeAheadResult.FilterChanged, TypeAhead.Handle(v, K("Shift+A"), "A"));
            Assert.Equal(new[] { "a.txt" }, Names(e.Left));
            Assert.Equal(TypeAheadResult.None, TypeAhead.Handle(v, K("Ctrl+A"), "a"));
            Assert.Equal(TypeAheadResult.None, TypeAhead.Handle(v, K("Meta+A"), "a"));
            Assert.Equal(TypeAheadResult.None, TypeAhead.Handle(v, default, "\t"));
            Assert.Equal(TypeAheadResult.FilterChanged, TypeAhead.Handle(v, K("Ctrl+Alt+Q"), "@"));   // AltGr ist Text
            Assert.Equal("A@", v.Filter);
            Assert.Equal(TypeAheadResult.FilterChanged, TypeAhead.Handle(v, K("Escape"), null));
            Assert.Equal("", v.Filter);
            Assert.Equal(TypeAheadResult.None, TypeAhead.Handle(v, K("Escape"), null));
            Assert.Equal(TypeAheadResult.None, TypeAhead.Handle(v, K("Ctrl+P"), null));
            Assert.Equal(TypeAheadResult.None, TypeAhead.Handle(v, K("Alt+D3"), null));   // Favoriten-Taste bleibt Befehl
        }

        [Fact]
        public async Task TypeAhead_AltLetter_JumpsToNextMatch_WithoutFiltering()
        {
            var e = await Setup(fs => fs.Add(P("L"), F("b2.txt")));
            await e.Left.RefreshAsync();
            var v = e.Left.View;
            v.Cursor = 0;
            Assert.Equal(TypeAheadResult.Jumped, TypeAhead.Handle(v, K("Alt+B"), null));
            string first = v.Current!.Entry.Name;
            Assert.StartsWith("b", first);
            Assert.Equal(TypeAheadResult.Jumped, TypeAhead.Handle(v, K("Alt+B"), null));
            string second = v.Current!.Entry.Name;
            Assert.StartsWith("b", second);
            Assert.NotEqual(first, second);
            Assert.Equal(TypeAheadResult.Jumped, TypeAhead.Handle(v, K("Alt+B"), null));   // am Ende wieder von vorn
            Assert.Equal(first, v.Current!.Entry.Name);
            Assert.Equal(TypeAheadResult.None, TypeAhead.Handle(v, K("Alt+Z"), null));
            Assert.Equal("", v.Filter);
        }

        [Fact]
        public async Task SelPattern_AsksAndMarks_Unpattern_Unmarks()
        {
            var e = await Setup();
            e.Ui.PatternResult = "*.txt";
            Assert.True(await e.Run("sel.pattern"));
            Assert.Equal(new[] { true }, e.Ui.PatternModes);
            Assert.Equal(new[] { "a.txt", "b.txt" }, e.Left.View.Visible.Where(i => i.Marked).Select(i => i.Entry.Name));
            e.Ui.PatternResult = "b*";
            Assert.True(await e.Run("sel.unpattern"));
            Assert.Equal(new[] { "a.txt" }, e.Left.View.Visible.Where(i => i.Marked).Select(i => i.Entry.Name));
            e.Ui.PatternResult = null;      // abgebrochen
            Assert.True(await e.Run("sel.unpattern"));
            Assert.Equal(new[] { "a.txt" }, e.Left.View.Visible.Where(i => i.Marked).Select(i => i.Entry.Name));
        }

        [Fact]
        public async Task SelAllInvertNone()
        {
            var e = await Setup();
            Assert.True(await e.Run("sel.all"));
            Assert.Equal(3, e.Left.View.Visible.Count(i => i.Marked));
            Assert.True(await e.Run("sel.invert"));
            Assert.Equal(0, e.Left.View.Visible.Count(i => i.Marked));
            Assert.True(await e.Run("sel.invert"));
            Assert.True(await e.Run("sel.none"));
            Assert.Equal(0, e.Left.View.Visible.Count(i => i.Marked));
        }

        [Fact]
        public async Task EmptyFolder_SelectionAndCursorCommands_NotAvailable_NoThrow()
        {
            var e = await Setup();
            await e.Left.NavigateAsync(P("Leer"));
            e.Left.View.Cursor = 0;   // nur ".."
            foreach (var id in new[] { "sel.toggle", "sel.all", "sel.none", "sel.invert", "sel.pattern", "sel.unpattern",
                                       "cmdline.insertName", "cmdline.insertPath" })
            {
                Assert.False(e.R.CanExecute(id, e.C), id);
                Assert.False(await e.Run(id), id);
            }
            Assert.Empty(e.Ui.Notes);

            // gar keine Zeile (Wurzel ohne Einträge)
            var view = new DirectoryView(StringComparer.OrdinalIgnoreCase);
            Assert.Null(view.Current);
            Assert.Equal(TypeAheadResult.None, TypeAhead.Handle(view, K("Space"), null));
            Assert.Equal(TypeAheadResult.None, TypeAhead.Handle(view, K("Alt+A"), null));
        }

        // ---- Befehlszeile, Oberfläche ----

        [Fact]
        public async Task CmdlineInsert_NameAndPath_QuotedWhenNeeded()
        {
            var e = await Setup(fs => fs.Add(P("L"), F("mit leer.txt")));
            await e.Left.RefreshAsync();
            Assert.True(e.Left.View.TrySelect("a.txt"));
            Assert.True(await e.Run("cmdline.insertName"));
            Assert.True(e.Left.View.TrySelect("mit leer.txt"));
            Assert.True(await e.Run("cmdline.insertName"));
            Assert.True(await e.Run("cmdline.insertPath"));
            Assert.True(await e.Run("cmdline.focus"));
            Assert.Equal(new[] { "a.txt ", "\"mit leer.txt\" ", "\"" + P("L", "mit leer.txt") + "\" ", null }, e.Ui.CommandLineInserts);
        }

        [Theory]
        [InlineData("app.palette", nameof(IUiHost.ShowPaletteAsync))]
        [InlineData("app.settings", nameof(IUiHost.ShowSettingsAsync))]
        [InlineData("app.keymap", nameof(IUiHost.ShowKeyMapAsync))]
        [InlineData("app.queue", nameof(IUiHost.ShowQueueAsync))]
        [InlineData("app.quit", nameof(IUiHost.QuitAsync))]
        [InlineData("app.info", nameof(IUiHost.ShowInfoAsync))]
        [InlineData("app.checkUpdates", nameof(IUiHost.CheckUpdatesAsync))]
        [InlineData("view.columns", nameof(IUiHost.ShowColumnsAsync))]
        [InlineData("nav.favorites", nameof(IUiHost.EditFavoritesAsync))]
        [InlineData("nav.editPath", nameof(IUiHost.FocusPathEditAsync))]
        [InlineData("nav.recentFolders", nameof(IUiHost.ShowRecentFoldersAsync))]
        public async Task UiCommands_CallTheirHostMethod(string id, string call)
        {
            var e = await Setup();
            Assert.True(await e.Run(id));
            Assert.Equal(new[] { call }, e.Ui.Calls);
        }

        [Fact]
        public async Task CopyPath_Marked_CopiesAllPaths_NotifiesCount()
        {
            var e = await Setup();
            Assert.True(e.Left.View.TrySelect("a.txt"));
            e.Left.View.ToggleMark();
            Assert.True(e.Left.View.TrySelect("b.txt"));
            e.Left.View.ToggleMark();
            Assert.True(await e.Run("nav.copyPath"));
            Assert.Equal(new[] { P("L", "a.txt") + Environment.NewLine + P("L", "b.txt") }, e.Ui.Copied);
            Assert.Equal(new[] { (L.F("{0} Pfade kopiert", 2), false) }, e.Ui.Notes);
        }

        [Fact]
        public async Task CopyPath_CursorOnly_CopiesOnePath_NotifiesSingular()
        {
            var e = await Setup();
            Assert.True(e.Left.View.TrySelect("b.txt"));
            Assert.True(await e.Run("nav.copyPath"));
            Assert.Equal(new[] { P("L", "b.txt") }, e.Ui.Copied);
            Assert.Equal(new[] { (L.T("Pfad kopiert"), false) }, e.Ui.Notes);
        }

        [Fact]
        public async Task CopyPath_ClipboardFails_ReportsReason_NoSuccessMessage()
        {
            var e = await Setup();
            e.Ui.CopyFails = true;
            Assert.True(await e.Run("nav.copyPath"));
            Assert.Equal(new[] { ("Zwischenablage nicht erreichbar", true) }, e.Ui.Notes);
            Assert.Empty(e.Ui.Copied);
        }

        [Fact]
        public async Task HistoryClear_ClearsVisits()
        {
            var e = await Setup();
            Assert.False(e.R.CanExecute("history.clear", e.C));
            e.S.Visits.Record(P("R"), DateTime.UtcNow);
            Assert.True(await e.Run("history.clear"));
            Assert.Empty(e.S.Visits.All);
            Assert.Single(e.Ui.Notes);
        }

        // ---- Register ----

        [Fact]
        public async Task Recent_TracksLastExecuted()
        {
            var e = await Setup();
            Assert.Empty(e.R.Recent);
            await e.Run("panel.switch");
            await e.Run("nav.refresh");
            await e.Run("panel.switch");
            Assert.Equal(new[] { "panel.switch", "nav.refresh" }, e.R.Recent);

            Assert.False(await e.Run("tab.close"));            // nicht verfügbar: zählt nicht
            Assert.False(await e.Run("gibt.es.nicht"));
            Assert.True(await e.Run("app.palette"));            // nicht in der Palette: zählt nicht
            Assert.Equal(new[] { "panel.switch", "nav.refresh" }, e.R.Recent);

            string[] many = { "view.sortName", "view.sortExt", "view.sortDate", "view.sortSize", "view.hidden", "view.columns",
                              "app.settings", "app.keymap", "app.queue", "cmdline.focus", "nav.editPath" };
            foreach (var id in many) Assert.True(await e.Run(id), id);
            Assert.Equal(CommandRegistry.MaxRecent, e.R.Recent.Count);
            Assert.Equal(many.Reverse().Take(CommandRegistry.MaxRecent), e.R.Recent);
        }

        [Fact]
        public async Task Registry_Add_DuplicateId_Throws()
        {
            await Task.CompletedTask;
            var r = new CommandRegistry();
            r.Add(new CommandDef("x.y", "Test", "Test"), _ => true, _ => Task.CompletedTask);
            Assert.Throws<ArgumentException>(() => r.Add(new CommandDef("x.y", "Test", "Test"), _ => true, _ => Task.CompletedTask));
            Assert.Single(r.All);
        }

        [Fact]
        public async Task Registry_ThrowingCommand_NotifiesError()
        {
            var e = await Setup();
            e.R.Add(new CommandDef("test.boom", "Test", "Test"), _ => true, _ => throw new InvalidOperationException("kaputt"));
            e.R.Add(new CommandDef("test.boomAsync", "Test", "Test"), _ => true, async _ => { await Task.Yield(); throw new InvalidOperationException("auch kaputt"); });
            e.R.Add(new CommandDef("test.badCheck", "Test", "Test"), _ => throw new InvalidOperationException("Prüfung kaputt"), _ => Task.CompletedTask);
            Assert.True(await e.Run("test.boom"));
            Assert.True(await e.Run("test.boomAsync"));
            Assert.False(e.R.CanExecute("test.badCheck", e.C));
            Assert.Equal(new[] { ("kaputt", true), ("auch kaputt", true) }, e.Ui.Notes);
        }

        [Fact]
        public async Task EveryCommand_ExecutesWithoutError_InLoadedFolder()
        {
            var e = await Setup();
            e.S.Favorites.Items.Add(new Favorite("R", P("R"), 1));
            int ran = 0;
            foreach (var d in e.R.All)
            {
                if (!e.R.CanExecute(d.Id, e.C)) continue;
                await e.Run(d.Id).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                await Settle(e);
                ran++;
            }
            Assert.True(ran > 30, ran.ToString());
            Assert.DoesNotContain(e.Ui.Notes, n => n.Error);
        }

        // ---- Suchindex ----

        /// <summary>Steuerung des Suchindex für Befehlstests: Schreiber oder Leser; zählt die Aufrufe.</summary>
        sealed class FakeIndexControl : IIndexControl
        {
            public IndexPlace? Place => null;
            public ISearchIndex? Index => null;
            public bool Ready { get; set; } = true;
            public bool IsWriter { get; set; }
            public string? Failure { get; set; }
            public IndexProgress Progress { get; set; } = IndexProgress.Idle;
            public int Updates, Pauses, Resumes;
            public event Action? Changed;
            public Task UpdateNowAsync()
            {
                Updates++;
                Changed?.Invoke();
                return Task.CompletedTask;
            }
            public void Pause() => Pauses++;
            public void Resume() => Resumes++;
            public Task AddLocationAsync(SearchLocation l) => throw new NotSupportedException();
            public Task RemoveLocationAsync(string path) => throw new NotSupportedException();
            public Task DeleteIndexAsync(string? location) => throw new NotSupportedException();
        }

        /// <summary>
        /// „Index jetzt aktualisieren“: im schreibenden Fenster ein Abgleich jetzt; in einem lesenden Fenster nicht verfügbar, mit dem Grund; ohne
        /// Index (Infobereich, Selbsttest) ebenso.
        /// </summary>
        [Fact]
        public async Task IndexUpdate_Reader_ShowsReason()
        {
            var e = await Setup();
            Assert.False(e.R.CanExecute("index.update", e.C));
            Assert.Equal("In diesem Fenster gibt es keinen Suchindex.", e.R.WhyNot("index.update", e.C));

            var control = new FakeIndexControl { IsWriter = false };
            e.S.IndexControl = control;
            Assert.False(e.R.CanExecute("index.update", e.C));
            Assert.Equal("Der Index wird von einem anderen ai.TRI-Fenster gepflegt.", e.R.WhyNot("index.update", e.C));
            Assert.False(await e.Run("index.update"));
            Assert.Equal(0, control.Updates);

            control.Ready = false;
            Assert.Equal("Der Suchindex wird gerade geöffnet.", e.R.WhyNot("index.update", e.C));

            control.Ready = true;
            control.IsWriter = true;
            Assert.True(e.R.CanExecute("index.update", e.C));
            Assert.True(await e.Run("index.update"));
            Assert.Equal(1, control.Updates);
            Assert.Contains(e.Ui.Notes, n => n.Message == "Der Index wird aktualisiert." && !n.Error);

            CommandDef def = e.R.All.Single(d => d.Id == "index.update");
            Assert.Equal("Index jetzt aktualisieren", def.Name);
            Assert.Equal("index suchindex aktualisieren neu einlesen", def.Keywords);
            Assert.True(def.InPalette);
            Assert.False(def.KiDirect);
        }

        /// <summary>
        /// M5: hat dieses Fenster keinen Index, weil er sich nicht öffnen oder anlegen ließ, nennt der Befehl diesen Grund – nicht „ein anderes
        /// Fenster pflegt ihn“.
        /// </summary>
        [Fact]
        public async Task IndexUpdate_HostFailed_ShowsFailure()
        {
            var e = await Setup();
            var control = new FakeIndexControl { IsWriter = false, Failure = "Der Suchindex lässt sich in X nicht anlegen: Zugriff verweigert" };
            e.S.IndexControl = control;

            Assert.False(e.R.CanExecute("index.update", e.C));
            Assert.Equal("Der Suchindex lässt sich in X nicht anlegen: Zugriff verweigert", e.R.WhyNot("index.update", e.C));
            Assert.Equal("Der Suchindex lässt sich in X nicht anlegen: Zugriff verweigert", e.R.WhyNot("index.pause", e.C));
            Assert.False(await e.Run("index.update"));
            Assert.Equal(0, control.Updates);
        }

        /// <summary>„Index anhalten/fortsetzen“ (auch per Klick in der Statuszeile): hält das Lesen von Dokumenttext an bzw. setzt es fort.</summary>
        [Fact]
        public async Task IndexPause_TogglesPauseAndResume()
        {
            var e = await Setup();
            var control = new FakeIndexControl { IsWriter = true };
            e.S.IndexControl = control;

            Assert.True(await e.Run("index.pause"));
            Assert.Equal(1, control.Pauses);
            control.Progress = new IndexProgress(true, true, 3, 10, null);
            Assert.True(await e.Run("index.pause"));
            Assert.Equal(1, control.Resumes);

            control.IsWriter = false;
            Assert.Equal("Der Index wird von einem anderen ai.TRI-Fenster gepflegt.", e.R.WhyNot("index.pause", e.C));
            CommandDef def = e.R.All.Single(d => d.Id == "index.pause");
            Assert.Equal("Index anhalten oder fortsetzen", def.Name);
        }
    }
}
