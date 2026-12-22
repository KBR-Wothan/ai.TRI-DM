using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    public class WorkspaceTests
    {
        static readonly string Root = Path.Combine(Path.GetTempPath(), "aitri-fake");
        static string P(params string[] parts) => parts.Aggregate(Root, FsPath.Combine);
        static CancellationToken Ct => TestContext.Current.CancellationToken;
        static FileEntry F(string n) => FakeFileSystem.File(n);
        static FileEntry D(string n) => FakeFileSystem.Dir(n);

        static string[] Names(PanelTab t) => t.View.Visible.Where(i => !i.IsParent).Select(i => i.Entry.Name).ToArray();

        static async Task WaitFor(Func<bool> cond, int timeoutMs = 10000)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!cond())
            {
                if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("Bedingung nicht erfüllt");
                await Task.Delay(10, Ct);
            }
        }

        /// <summary>Tab mit sofortigem Dispatcher, schon im Ordner <paramref name="start"/> geladen.</summary>
        static async Task<PanelTab> Loaded(FakePlatform p, string start, int chunk = 2000)
        {
            var tab = new PanelTab(p, start, null, new DirectoryLoader(p.Fs, TimeSpan.FromSeconds(3), chunk));
            await tab.NavigateAsync(start);
            return tab;
        }

        // ---- Navigieren und Abbrechen ----

        [Fact]
        public async Task Navigate_WhileLoading_CancelsPrevious()
        {
            var fs = new FakeFileSystem().AddDir(P(), F("start.txt")).AddDir(P("A"), F("a1"), F("a2")).AddDir(P("B"), F("b1"), F("b2"));
            var gate = fs.Block(P("A"));
            var p = new FakePlatform(fs);
            using var tab = await Loaded(p, P());

            var first = tab.NavigateAsync(P("A"));
            await WaitFor(() => tab.State == LoadState.Loading);
            await tab.NavigateAsync(P("B"));
            gate.Set();
            await first.WaitAsync(TimeSpan.FromSeconds(5), Ct);

            Assert.Equal(new[] { "b1", "b2" }, Names(tab));
            Assert.Equal(P("B"), tab.Path);
            Assert.Equal(LoadState.Idle, tab.State);
        }

        [Fact]
        public async Task Navigate_StaleChunks_NeverWriteAfterNewerNavigation()
        {
            // Die Oberfläche ist "beschäftigt": die Rückmeldungen des ersten Ladens liegen noch in der Warteschlange,
            // wenn das zweite beginnt. Danach dürfen sie nichts mehr bewirken.
            var fs = new FakeFileSystem().AddDir(P(), F("start.txt")).AddDir(P("A"), F("a1"), F("a2"), F("a3")).AddDir(P("B"), F("b1"), F("b2"));
            var p = new FakePlatform(fs);
            var disp = new ManualDispatcher();
            using var tab = new PanelTab(p, P(), disp.Post);
            var t0 = tab.NavigateAsync(P());
            disp.PumpUntil(t0);

            var t1 = tab.NavigateAsync(P("A"));
            await WaitFor(() => disp.Pending >= 3);       // Laden gemeldet, Block, Fertig
            var t2 = tab.NavigateAsync(P("B"));
            disp.PumpUntil(t2);
            disp.PumpUntil(t1);

            Assert.Equal(new[] { "b1", "b2" }, Names(tab));
            Assert.Equal(P("B"), tab.Path);
            Assert.Equal(LoadState.Idle, tab.State);
        }

        [Fact]
        public async Task Navigate_Error_KeepsOldContent_StateFailed()
        {
            var fs = new FakeFileSystem().AddDir(P(), F("alt.txt")).AddDir(P("Gesperrt"), F("x"));
            fs.Fail(P("Gesperrt"));
            var p = new FakePlatform(fs);
            using var tab = await Loaded(p, P());
            int changed = 0;
            tab.Changed += () => changed++;

            await tab.NavigateAsync(P("Gesperrt"));

            Assert.Equal(LoadState.Failed, tab.State);
            Assert.Contains("AccessDenied", tab.Error);
            Assert.Equal(new[] { "alt.txt" }, Names(tab));
            Assert.Equal(P(), tab.Path);
            Assert.True(changed > 0);
            Assert.False(p.FakeShellImpl.For(P())[0].Disposed, "Überwachung des alten Ordners bleibt");
            Assert.True(p.FakeShellImpl.For(P("Gesperrt"))[0].Disposed, "Überwachung des Ziels wird freigegeben");

            await tab.NavigateAsync(P());      // erfolgreich weiter: Fehler verschwindet
            Assert.Equal(LoadState.Idle, tab.State);
            Assert.Null(tab.Error);
        }

        [Fact]
        public async Task Navigate_NewFolder_ClearsMarks_AndAddsHistoryAndRaisesVisited()
        {
            var fs = new FakeFileSystem().AddDir(P(), F("same.txt")).AddDir(P("B"), F("same.txt"), F("x"));
            var p = new FakePlatform(fs);
            using var tab = await Loaded(p, P());
            var visited = new List<string>();
            tab.Visited += visited.Add;
            Assert.True(tab.View.TrySelect("same.txt"));
            tab.View.ToggleMark();

            await tab.NavigateAsync(P("B"));
            Assert.All(tab.View.Visible, i => Assert.False(i.Marked));
            Assert.Equal(new[] { P("B") }, visited);
            Assert.True(tab.History.CanBack);
            await tab.RefreshAsync();           // Aktualisieren zählt nicht als Besuch
            Assert.Single(visited);
        }

        [Fact]
        public async Task Navigate_NoParentRow_InRoot_ButInSubfolders()
        {
            string root = Path.GetPathRoot(Path.GetTempPath())!;
            var fs = new FakeFileSystem().AddDir(root, D("sub")).AddDir(FsPath.Combine(root, "sub"), F("f"));
            var p = new FakePlatform(fs);
            using var tab = await Loaded(p, root);
            Assert.DoesNotContain(tab.View.Visible, i => i.IsParent);
            await tab.NavigateAsync(FsPath.Combine(root, "sub"));
            Assert.True(tab.View.Visible[0].IsParent);
        }

        [Fact]
        public async Task GoUp_CursorOnLeftFolder()
        {
            var fs = new FakeFileSystem().AddDir(P(), D("a"), D("b"), D("c"), F("x.txt")).AddDir(P("b"), F("inner"));
            var p = new FakePlatform(fs);
            using var tab = await Loaded(p, P("b"));

            await tab.GoUpAsync();

            Assert.Equal(P(), tab.Path);
            Assert.Equal("b", tab.View.Current!.Entry.Name);
        }

        [Fact]
        public async Task GoUp_CursorFindsFolderArrivingInLaterChunk()
        {
            var fs = new FakeFileSystem().AddMany(P(), 3000).AddDir(P("sub"), F("inner"));
            fs.Add(P(), D("zuletzt"));          // wird als letzter Eintrag gelesen, also im letzten Block
            var p = new FakePlatform(fs);
            using var tab = await Loaded(p, P("sub"), chunk: 500);
            // Ordner "sub" muss es im Elternordner geben, damit der Cursor ihn trifft
            fs.Add(P(), D("sub"));

            await tab.GoUpAsync();

            Assert.Equal("sub", tab.View.Current!.Entry.Name);
        }

        [Fact]
        public async Task GoUp_AtRoot_DoesNothing()
        {
            string root = Path.GetPathRoot(Path.GetTempPath())!;
            var fs = new FakeFileSystem().AddDir(root, F("f"));
            var p = new FakePlatform(fs);
            using var tab = await Loaded(p, root);
            await tab.GoUpAsync();
            Assert.Equal(root, tab.Path);
            Assert.Equal(LoadState.Idle, tab.State);
        }

        // ---- Aktualisieren ----

        [Fact]
        public async Task Refresh_ChunkedLoad_KeepsMarksAndCursor()
        {
            var fs = new FakeFileSystem().AddMany(P(), 3000);
            var p = new FakePlatform(fs);
            using var tab = await Loaded(p, P(), chunk: 500);
            foreach (var n in new[] { "datei000010.txt", "datei002900.txt", "datei001500.txt" })
            {
                Assert.True(tab.View.TrySelect(n));
                tab.View.ToggleMark();
            }
            Assert.True(tab.View.TrySelect("datei002950.txt"));
            fs.Add(P(), F("neu.txt"));

            await tab.RefreshAsync();

            Assert.Equal(3001, Names(tab).Length);
            Assert.Equal(new[] { "datei000010.txt", "datei001500.txt", "datei002900.txt" },
                tab.View.Visible.Where(i => i.Marked).Select(i => i.Entry.Name).OrderBy(n => n).ToArray());
            Assert.Equal("datei002950.txt", tab.View.Current!.Entry.Name);
        }

        [Fact]
        public async Task Refresh_FailedWhileLoading_KeepsOldContent()
        {
            var fs = new FakeFileSystem().AddDir(P(), F("a"), F("b"));
            var p = new FakePlatform(fs);
            using var tab = await Loaded(p, P());
            fs.Fail(P());
            await tab.RefreshAsync();
            Assert.Equal(LoadState.Failed, tab.State);
            Assert.Equal(new[] { "a", "b" }, Names(tab));
        }

        [Fact]
        public async Task CancelLoad_StopsLoading_StateBackToIdle()
        {
            var fs = new FakeFileSystem().AddDir(P(), F("alt")).AddDir(P("A"), F("a"));
            var gate = fs.Block(P("A"));
            var p = new FakePlatform(fs);
            using var tab = await Loaded(p, P());
            var t = tab.NavigateAsync(P("A"));
            await WaitFor(() => tab.State == LoadState.Loading);
            tab.CancelLoad();
            await t.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            Assert.Equal(LoadState.Idle, tab.State);
            Assert.Equal(P(), tab.Path);
            Assert.Equal(new[] { "alt" }, Names(tab));
            Assert.False(tab.Partial);
            gate.Set();
        }

        // ---- unvollständige Liste (Abbruch oder Fehler, nachdem schon Einträge angezeigt wurden) ----

        /// <summary>
        /// Abbruch, nachdem der erste Block (500 Einträge) schon angezeigt wird: der Ordner ist gewechselt, die Liste aber unvollständig.
        /// Das zeigt <see cref="PanelTab.Partial"/>, bis ein vollständiges Laden gelingt.
        /// </summary>
        [Fact]
        public async Task CancelAfterFirstBlock_ListIsPartial_UntilFullLoad()
        {
            var fs = new FakeFileSystem().AddDir(P(), F("alt")).AddMany(P("A"), 800);
            var gate = fs.InterruptAfter(P("A"), 500);
            var p = new FakePlatform(fs);
            using var tab = await Loaded(p, P());
            Assert.False(tab.Partial);

            var t = tab.NavigateAsync(P("A"));
            await WaitFor(() => tab.Path == P("A"));       // erster Block angezeigt
            tab.CancelLoad();
            await t.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            Assert.Equal(LoadState.Idle, tab.State);
            Assert.Equal(P("A"), tab.Path);
            Assert.Equal(500, Names(tab).Length);
            Assert.True(tab.Partial);

            gate.Set();
            await tab.RefreshAsync();
            Assert.Equal(800, Names(tab).Length);
            Assert.False(tab.Partial);
        }

        [Fact]
        public async Task FailAfterFirstBlock_ListIsPartial_StateFailed()
        {
            var fs = new FakeFileSystem().AddDir(P(), F("alt")).AddMany(P("A"), 800);
            fs.InterruptAfter(P("A"), 500, new FsException(FsError.NetworkUnreachable, P("A"), "Netzwerk weg"));
            var p = new FakePlatform(fs);
            using var tab = await Loaded(p, P());

            await tab.NavigateAsync(P("A"));

            Assert.Equal(LoadState.Failed, tab.State);
            Assert.Equal("Netzwerk weg", tab.Error);
            Assert.Equal(P("A"), tab.Path);
            Assert.Equal(500, Names(tab).Length);
            Assert.True(tab.Partial);
        }

        /// <summary>
        /// Ein abgebrochenes Neu-Laden lässt die alte Liste stehen – auch ihre Kennzeichnung als unvollständig; ein abgebrochenes Laden eines
        /// anderen Ordners vor dem ersten Block ändert an der angezeigten (vollständigen) Liste nichts.
        /// </summary>
        [Fact]
        public async Task Partial_KeptByCancelledRefresh_NotSetByCancelBeforeFirstBlock()
        {
            var fs = new FakeFileSystem().AddDir(P(), F("alt")).AddMany(P("A"), 800).AddDir(P("B"), F("b"));
            fs.InterruptAfter(P("A"), 500);
            var p = new FakePlatform(fs);
            using var tab = await Loaded(p, P());
            var t = tab.NavigateAsync(P("A"));
            await WaitFor(() => tab.Path == P("A"));
            tab.CancelLoad();
            await t.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            Assert.True(tab.Partial);

            var block = fs.Block(P("A"));
            var r = tab.RefreshAsync();
            await WaitFor(() => tab.State == LoadState.Loading);
            tab.CancelLoad();
            await r.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            Assert.Equal(500, Names(tab).Length);
            Assert.True(tab.Partial);

            await tab.NavigateAsync(P("B"));
            Assert.False(tab.Partial);
            var n = tab.NavigateAsync(P("A"));
            await WaitFor(() => tab.State == LoadState.Loading);
            tab.CancelLoad();
            await n.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            Assert.Equal(P("B"), tab.Path);
            Assert.False(tab.Partial);
            block.Set();
        }

        [Fact]
        public async Task SlowLoad_ReportsSlowState()
        {
            var fs = new FakeFileSystem().AddDir(P(), F("alt")).AddMany(P("A"), 100);
            fs.Delay(P("A"), 30);
            var p = new FakePlatform(fs);
            using var tab = new PanelTab(p, P(), null, new DirectoryLoader(fs, TimeSpan.FromMilliseconds(100), 2000));
            await tab.NavigateAsync(P());
            var t = tab.NavigateAsync(P("A"));
            await WaitFor(() => tab.State == LoadState.Slow);
            tab.CancelLoad();
            await t.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            Assert.Equal(LoadState.Idle, tab.State);
        }

        static FakeDirWatcher[] WatchersOf(FakePlatform p, string dir)
        {
            lock (p.FakeShellImpl.Watchers) return p.FakeShellImpl.For(dir);
        }

        [Fact]
        public async Task SlowWatch_HungWatcher_ReportsSlow_ThenLoadsWhenItReturns()
        {
            var fs = new FakeFileSystem().AddDir(P(), F("alt")).AddDir(P("A"), F("a"));
            var p = new FakePlatform(fs);
            using var tab = new PanelTab(p, P(), null, new DirectoryLoader(fs, TimeSpan.FromMilliseconds(100), 2000));
            await tab.NavigateAsync(P());
            using var gate = new ManualResetEventSlim(false);
            p.FakeShellImpl.WatchGate = gate;   // schon das Öffnen der Überwachung hängt (getrenntes Netzlaufwerk)

            var t = tab.NavigateAsync(P("A"));
            await WaitFor(() => tab.State == LoadState.Slow);
            Assert.Equal(P(), tab.Path);
            Assert.Equal(new[] { "alt" }, Names(tab));

            // die Überwachung kommt zurück: es wird gelesen, und sie gilt für den neuen Ordner
            gate.Set();
            await t.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            Assert.Equal(LoadState.Idle, tab.State);
            Assert.Equal(P("A"), tab.Path);
            Assert.Equal(new[] { "a" }, Names(tab));
            Assert.False(Assert.Single(WatchersOf(p, P("A"))).Disposed);
        }

        [Fact]
        public async Task SlowWatch_CancelWhileHung_KeepsOldContent_WatcherDisposedWhenItReturns()
        {
            var fs = new FakeFileSystem().AddDir(P(), F("alt")).AddDir(P("A"), F("a"));
            var p = new FakePlatform(fs);
            using var tab = new PanelTab(p, P(), null, new DirectoryLoader(fs, TimeSpan.FromMilliseconds(100), 2000));
            await tab.NavigateAsync(P());
            using var gate = new ManualResetEventSlim(false);
            p.FakeShellImpl.WatchGate = gate;

            var t = tab.NavigateAsync(P("A"));
            await WaitFor(() => tab.State == LoadState.Slow);
            tab.CancelLoad();
            await t.WaitAsync(TimeSpan.FromSeconds(5), Ct);   // wartet nicht auf die hängende Überwachung
            Assert.Equal(LoadState.Idle, tab.State);
            Assert.Equal(P(), tab.Path);
            Assert.Equal(new[] { "alt" }, Names(tab));
            Assert.Empty(WatchersOf(p, P("A")));

            // kommt sie später doch zurück, wird sie sofort freigegeben; die Überwachung des alten Ordners bleibt
            gate.Set();
            await WaitFor(() => WatchersOf(p, P("A")) is [{ Disposed: true }]);
            Assert.False(Assert.Single(WatchersOf(p, P())).Disposed);
            Assert.Equal(LoadState.Idle, tab.State);
            Assert.Equal(P(), tab.Path);
        }

        // ---- Ordnerüberwachung ----

        [Fact]
        public async Task Watcher_FakeChanges_AreAppliedWithoutReload()
        {
            var fs = new FakeFileSystem().AddDir(P(), F("a"), F("b"));
            var p = new FakePlatform(fs);
            using var tab = await Loaded(p, P());

            fs.Add(P(), F("neu"));
            p.FakeShellImpl.Last!.Raise(new DirChange(DirChangeKind.Created, "neu", null));

            Assert.Equal(new[] { "a", "b", "neu" }, Names(tab));
            Assert.Equal(LoadState.Idle, tab.State);
        }

        [Fact]
        public async Task Watcher_Overflow_ReloadsFolder()
        {
            var fs = new FakeFileSystem().AddDir(P(), F("a"));
            var p = new FakePlatform(fs);
            using var disp = new ThreadDispatcher();
            using var tab = new PanelTab(p, P(), disp.Post);
            await disp.Invoke(() => tab.NavigateAsync(P()));
            fs.Add(P(), F("heimlich"));

            p.FakeShellImpl.Last!.Raise(new DirChange(DirChangeKind.Overflow, "", null));

            await WaitFor(() => disp.Invoke(() => Names(tab).Contains("heimlich")));
        }

        [Fact]
        public async Task Watcher_ChangesWhileLoading_TriggerAnotherRefresh()
        {
            var fs = new FakeFileSystem().AddDir(P(), F("a"));
            var p = new FakePlatform(fs);
            using var disp = new ThreadDispatcher();
            using var tab = new PanelTab(p, P(), disp.Post);
            await disp.Invoke(() => tab.NavigateAsync(P()));
            var gate = fs.Block(P());
            var load = disp.Invoke(() => tab.RefreshAsync());
            await WaitFor(() => disp.Invoke(() => tab.State == LoadState.Loading));
            var w = p.FakeShellImpl.Last!;

            fs.Add(P(), F("spaet"));
            w.Raise(new DirChange(DirChangeKind.Created, "spaet", null));   // während des Ladens
            gate.Set();
            await load.WaitAsync(TimeSpan.FromSeconds(10), Ct);

            await WaitFor(() => disp.Invoke(() => Names(tab).Contains("spaet") && tab.State == LoadState.Idle));
        }

        [Fact]
        public async Task Watcher_IsDisposed_WhenLeavingFolder_AndEventsFromOldWatcherAreIgnored()
        {
            var fs = new FakeFileSystem().AddDir(P(), F("a")).AddDir(P("B"), F("b"));
            var p = new FakePlatform(fs);
            using var tab = await Loaded(p, P());
            var old = p.FakeShellImpl.For(P())[0];

            await tab.NavigateAsync(P("B"));

            Assert.True(old.Disposed);
            Assert.False(p.FakeShellImpl.For(P("B"))[0].Disposed);
            fs.Add(P(), F("spaeter"));
            old.Raise(new DirChange(DirChangeKind.Created, "spaeter", null));   // eine noch laufende Auslieferung
            Assert.Equal(new[] { "b" }, Names(tab));
        }

        [Fact]
        public async Task Watcher_IsDisposed_WhenTabDisposed()
        {
            var fs = new FakeFileSystem().AddDir(P(), F("a"));
            var p = new FakePlatform(fs);
            var tab = await Loaded(p, P());
            var w = p.FakeShellImpl.Last!;
            tab.Dispose();
            Assert.True(w.Disposed);
            fs.Add(P(), F("x"));
            w.Raise(new DirChange(DirChangeKind.Created, "x", null));
            Assert.Equal(new[] { "a" }, Names(tab));
            await tab.NavigateAsync(P());       // nach Dispose ohne Wirkung und ohne Fehler
        }

        [Fact]
        public async Task Watcher_CurrentDirGone_FakeFs_TabMovesToExistingParent()
        {
            var fs = new FakeFileSystem().AddDir(P(), F("x")).AddDir(P("mitte"), F("m")).AddDir(P("mitte", "tief"), F("y"));
            var p = new FakePlatform(fs);
            using var disp = new ThreadDispatcher();
            using var tab = new PanelTab(p, P("mitte", "tief"), disp.Post);
            await disp.Invoke(() => tab.NavigateAsync(P("mitte", "tief")));
            fs.RemoveDir(P("mitte", "tief"));
            fs.RemoveDir(P("mitte"));

            p.FakeShellImpl.Last!.Raise(new DirChange(DirChangeKind.Overflow, "", null));

            await WaitFor(() => disp.Invoke(() => tab.Path == P() && tab.State == LoadState.Idle));
            Assert.Equal(new[] { "x" }, disp.Invoke(() => Names(tab)));
        }

        [SupportedOSPlatform("windows")]
        sealed class TempDir : IDisposable
        {
            public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "aitri-ws-" + Guid.NewGuid().ToString("N"));
            public TempDir() => Directory.CreateDirectory(Path);
            public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
        }

        [Fact]
        [SupportedOSPlatform("windows")]
        public async Task Watcher_CreatedFile_AppearsWithoutReload()
        {
            using var t = new TempDir();
            File.WriteAllText(System.IO.Path.Combine(t.Path, "alt.txt"), "x");
            using var disp = new ThreadDispatcher();
            using var tab = new PanelTab(TestPlatform.Windows(), t.Path, disp.Post);
            await disp.Invoke(() => tab.NavigateAsync(t.Path));
            Assert.Equal(new[] { "alt.txt" }, disp.Invoke(() => Names(tab)));

            File.WriteAllText(System.IO.Path.Combine(t.Path, "neu.txt"), "x");

            await WaitFor(() => disp.Invoke(() => Names(tab).Contains("neu.txt")), 5000);
            Assert.Equal(LoadState.Idle, disp.Invoke(() => tab.State));
        }

        [Fact]
        [SupportedOSPlatform("windows")]
        public async Task Watcher_CurrentDirDeleted_TabMovesToParent()
        {
            using var t = new TempDir();
            string child = System.IO.Path.Combine(t.Path, "kind");
            Directory.CreateDirectory(child);
            File.WriteAllText(System.IO.Path.Combine(t.Path, "bleibt.txt"), "x");
            using var disp = new ThreadDispatcher();
            using var tab = new PanelTab(TestPlatform.Windows(), child, disp.Post);
            await disp.Invoke(() => tab.NavigateAsync(child));

            Directory.Delete(child);

            await WaitFor(() => disp.Invoke(() => tab.Path == t.Path && tab.State == LoadState.Idle), 10000);
            Assert.Contains("bleibt.txt", disp.Invoke(() => Names(tab)));
        }

        // ---- Tabs und Arbeitsbereich ----

        static (Workspace ws, FakePlatform p, FakeFileSystem fs) MakeWorkspace()
        {
            var fs = new FakeFileSystem()
                .AddDir(P("L"), D("sub"), F("f.txt"))
                .AddDir(P("L", "sub"), F("s1"), F("s2"))
                .AddDir(P("R"), F("r1"));
            var p = new FakePlatform(fs);
            return (new Workspace(p, P("L")), p, fs);
        }

        [Fact]
        public async Task TwoStartPaths_EachSideOpensOnlyItsOwnFolder()
        {
            var fs = new FakeFileSystem().AddDir(P("L"), F("l1")).AddDir(P("R"), F("r1"));
            var p = new FakePlatform(fs);
            var ws = new Workspace(p, P("L"), P("R"));

            await WaitFor(() => ws.Left.Active.State == LoadState.Idle && Names(ws.Left.Active).SequenceEqual(new[] { "l1" })
                && ws.Right.Active.State == LoadState.Idle && Names(ws.Right.Active).SequenceEqual(new[] { "r1" }));
            Assert.Equal(P("L"), ws.Left.Active.Path);
            Assert.Equal(P("R"), ws.Right.Active.Path);
            // keine Seite hat den Ordner der anderen auch nur angefangen zu laden
            Assert.Single(p.FakeShellImpl.For(P("L")));
            Assert.Single(p.FakeShellImpl.For(P("R")));
        }

        [Fact]
        public async Task Tabs_CloseLast_KeepsOne()
        {
            var (ws, _, _) = MakeWorkspace();
            await ws.Left.Active.NavigateAsync(P("L"));
            ws.Left.CloseTab(0);
            Assert.Single(ws.Left.Tabs);
            Assert.Equal(0, ws.Left.ActiveIndex);
            Assert.NotNull(ws.Left.Active);
        }

        [Fact]
        public void Tabs_NewTab_CopiesPath_BecomesActive_CloseDisposesWatcher_NextTabWraps()
        {
            var (ws, p, _) = MakeWorkspace();
            var side = ws.Left;
            var t2 = side.NewTab();
            var t3 = side.NewTab(P("R"));
            Assert.Equal(P("L"), t2.Path);
            Assert.Equal(new[] { 0, 1, 2 }, Enumerable.Range(0, side.Tabs.Count).ToArray());
            Assert.Same(t3, side.Active);
            Assert.Equal(2, side.ActiveIndex);

            side.NextTab(1);
            Assert.Equal(0, side.ActiveIndex);
            side.NextTab(-1);
            Assert.Equal(2, side.ActiveIndex);

            // Schließen eines Tabs vor dem aktiven verschiebt den Index mit, der aktive Tab bleibt derselbe
            side.CloseTab(0);
            Assert.Same(t3, side.Active);
            Assert.Equal(1, side.ActiveIndex);
            // Schließen des aktiven letzten Tabs: der davor wird aktiv
            side.CloseTab(1);
            Assert.Same(t2, side.Active);
            Assert.Equal(0, side.ActiveIndex);
        }

        [Fact]
        public async Task Tabs_Close_StopsWatching()
        {
            var (ws, p, _) = MakeWorkspace();
            var t2 = ws.Left.NewTab(P("R"));
            await t2.NavigateAsync(P("R"));
            var w = p.FakeShellImpl.For(P("R")).Last(x => !x.Disposed);
            ws.Left.CloseTab(1);
            Assert.True(w.Disposed);
        }

        [Fact]
        public void SwapSides_SwapsTabsNotActiveSide()
        {
            var (ws, _, _) = MakeWorkspace();
            var leftTab = ws.Left.Active;
            var rightTab = ws.Right.Active;
            ws.Left.NewTab(P("R"));          // links zwei Tabs
            ws.ActiveSide = Side.Right;

            ws.SwapSides();

            Assert.Equal(Side.Right, ws.ActiveSide);
            Assert.Equal(2, ws.Right.Tabs.Count);
            Assert.Contains(leftTab, ws.Right.Tabs);
            Assert.Single(ws.Left.Tabs);
            Assert.Same(rightTab, ws.Left.Active);
            Assert.Same(ws.Right, ws.Active);
            Assert.Same(ws.Left, ws.Inactive);
        }

        [Fact]
        public void Switch_TogglesActiveSide()
        {
            var (ws, _, _) = MakeWorkspace();
            Assert.Equal(Side.Left, ws.ActiveSide);
            ws.Switch();
            Assert.Equal(Side.Right, ws.ActiveSide);
            Assert.Same(ws.Right, ws.Active);
            ws.Switch();
            Assert.Same(ws.Left, ws.Active);
        }

        [Fact]
        public async Task OpenInOther_OpensFolderUnderCursor()
        {
            var (ws, _, _) = MakeWorkspace();
            await ws.Left.Active.NavigateAsync(P("L"));
            await ws.Right.Active.NavigateAsync(P("R"));
            Assert.True(ws.Left.Active.View.TrySelect("sub"));

            await ws.OpenInOtherAsync(Side.Right);

            Assert.Equal(P("L", "sub"), ws.Right.Active.Path);
            Assert.Equal(new[] { "s1", "s2" }, Names(ws.Right.Active));
            Assert.Equal(P("L"), ws.Left.Active.Path);
        }

        [Fact]
        public async Task ShowSameFolderInOther_ShowsActiveFolderOnOtherSide_ActiveSideStays()
        {
            var (ws, _, _) = MakeWorkspace();
            await ws.Left.Active.NavigateAsync(P("L"));
            await ws.Right.Active.NavigateAsync(P("R"));

            await ws.ShowSameFolderInOtherAsync();
            Assert.Equal(P("L"), ws.Right.Active.Path);
            Assert.Equal(P("L"), ws.Left.Active.Path);
            Assert.Equal(Side.Left, ws.ActiveSide);

            // von rechts aus zurück: die linke Seite folgt der rechten
            await ws.Right.Active.NavigateAsync(P("R"));
            ws.Switch();
            await ws.ShowSameFolderInOtherAsync();
            Assert.Equal(P("R"), ws.Left.Active.Path);
            Assert.Equal(Side.Right, ws.ActiveSide);
        }

        [Fact]
        public async Task OpenInOther_OnFile_DoesNothing()
        {
            var (ws, _, _) = MakeWorkspace();
            await ws.Left.Active.NavigateAsync(P("L"));
            await ws.Right.Active.NavigateAsync(P("R"));
            Assert.True(ws.Left.Active.View.TrySelect("f.txt"));
            await ws.OpenInOtherAsync(Side.Right);
            Assert.Equal(P("R"), ws.Right.Active.Path);
        }

        [Fact]
        public async Task Visited_IsRaisedForNewFoldersOfAnyTab()
        {
            var (ws, _, _) = MakeWorkspace();
            await ws.Left.Active.NavigateAsync(P("L"));
            await ws.Right.Active.NavigateAsync(P("R"));
            var seen = new List<string>();
            ws.Visited += seen.Add;
            await ws.Left.Active.NavigateAsync(P("L", "sub"));
            await ws.Right.Active.NavigateAsync(P("L"));
            Assert.Equal(new[] { P("L", "sub"), P("L") }, seen);
        }

        // ---- Fix-Runde 1 ----

        [Fact]
        public async Task Navigate_DifferentFolder_ClearsFilter_RefreshKeepsIt()
        {
            var fs = new FakeFileSystem().AddDir(P(), F("apfel"), F("birne"), D("sub")).AddDir(P("sub"), F("kiwi"), F("mango"));
            var p = new FakePlatform(fs);
            using var tab = await Loaded(p, P());
            tab.View.SetFilter("apf");
            Assert.Equal(new[] { "apfel" }, Names(tab));

            await tab.RefreshAsync();
            Assert.Equal("apf", tab.View.Filter);
            Assert.Equal(new[] { "apfel" }, Names(tab));

            await tab.NavigateAsync(P("sub"));
            Assert.Equal("", tab.View.Filter);
            Assert.Equal(new[] { "kiwi", "mango" }, Names(tab));

            tab.View.SetFilter("zzz");
            await tab.GoUpAsync();
            Assert.Equal("", tab.View.Filter);
            Assert.Equal("sub", tab.View.Current!.Entry.Name);   // GoUp-Ziel nicht vom alten Filter versteckt
        }

        [Fact]
        public async Task NoFileSystemOrShellCall_RunsOnDispatcherThread()
        {
            var fs = new FakeFileSystem().AddDir(P(), F("a"), D("mitte")).AddDir(P("mitte"), D("tief")).AddDir(P("mitte", "tief"), F("y"));
            var p = new FakePlatform(fs);
            using var disp = new ThreadDispatcher();
            using var tab = new PanelTab(p, P("mitte", "tief"), disp.Post);

            await disp.Invoke(() => tab.NavigateAsync(P("mitte", "tief")));
            fs.Add(P("mitte", "tief"), F("z"));
            p.FakeShellImpl.Last!.Raise(new DirChange(DirChangeKind.Created, "z", null));    // Stapel der Überwachung
            await WaitFor(() => disp.Invoke(() => Names(tab).Contains("z")));
            await disp.Invoke(() => tab.GoUpAsync());
            // Ordner verschwindet: Aktualisieren findet den vorhandenen Elternordner
            fs.RemoveDir(P("mitte"));
            fs.Add(P(), F("zz"));
            await disp.Invoke(() => tab.RefreshAsync());
            await WaitFor(() => disp.Invoke(() => tab.Path == P() && tab.State == LoadState.Idle));

            Assert.NotEmpty(fs.StatThreads);
            Assert.NotEmpty(p.FakeShellImpl.WatchThreads);
            Assert.DoesNotContain(disp.ThreadId, fs.StatThreads);
            Assert.DoesNotContain(disp.ThreadId, fs.EnumerateThreads);
            Assert.DoesNotContain(disp.ThreadId, p.FakeShellImpl.WatchThreads);
        }

        [Fact]
        public async Task StalledStatOrWatch_DoesNotBlockDispatcher()
        {
            var fs = new FakeFileSystem().AddDir(P(), F("a")).AddDir(P("B"), F("b"));
            var p = new FakePlatform(fs);
            using var disp = new ThreadDispatcher();
            using var tab = new PanelTab(p, P(), disp.Post);
            await disp.Invoke(() => tab.NavigateAsync(P()));

            // Beobachtung des Ziels hängt (Netzlaufwerk): die Oberfläche bleibt bedienbar
            var watchGate = new ManualResetEventSlim();
            p.FakeShellImpl.WatchGate = watchGate;
            Task nav = disp.Invoke(() => tab.NavigateAsync(P("B")));
            Assert.Equal(7, await Task.Run(() => disp.Invoke(() => 7)).WaitAsync(TimeSpan.FromSeconds(2), Ct));
            Assert.False(nav.IsCompleted);
            watchGate.Set();
            await nav.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            p.FakeShellImpl.WatchGate = null;

            // Stat hängt (Stapel der Überwachung): ebenso
            var statGate = new ManualResetEventSlim();
            fs.StatGate = statGate;
            fs.Add(P("B"), F("neu"));
            var w = p.FakeShellImpl.Last!;
            var batch = Task.Run(() => w.Raise(new DirChange(DirChangeKind.Created, "neu", null)), Ct);   // blockiert den Überwachungsthread, nicht den Dispatcher
            await Task.Delay(100, Ct);
            Assert.False(batch.IsCompleted);
            Assert.Equal(8, await Task.Run(() => disp.Invoke(() => 8)).WaitAsync(TimeSpan.FromSeconds(2), Ct));
            statGate.Set();
            await batch.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            await WaitFor(() => disp.Invoke(() => Names(tab).Contains("neu")));
        }

        [Fact]
        public async Task Watcher_StatThrowsForOneEntry_NoExceptionAndFolderIsReloaded()
        {
            var fs = new FakeFileSystem().AddDir(P(), F("gut"), F("kaputt"));
            var p = new FakePlatform(fs);
            using var disp = new ThreadDispatcher();
            using var tab = new PanelTab(p, P(), disp.Post);
            await disp.Invoke(() => tab.NavigateAsync(P()));
            fs.Add(P(), F("neu"));
            fs.StatThrowsFor = "kaputt";

            p.FakeShellImpl.Last!.Raise(
                new DirChange(DirChangeKind.Created, "neu", null),
                new DirChange(DirChangeKind.Changed, "kaputt", null));     // wirft nicht bis hierher

            await WaitFor(() => disp.Invoke(() => Names(tab).Contains("neu") && tab.State == LoadState.Idle));
            Assert.Equal(new[] { "gut", "kaputt", "neu" }, disp.Invoke(() => Names(tab)));
        }

        [Fact]
        public async Task ThrowingChangedHandler_DoesNotBreakLoadOrFaultTask()
        {
            var fs = new FakeFileSystem().AddDir(P(), F("a")).AddDir(P("B"), F("b"));
            var p = new FakePlatform(fs);
            using var tab = await Loaded(p, P());
            tab.Changed += () => throw new InvalidOperationException("Abonnent kaputt");
            tab.Visited += _ => throw new InvalidOperationException("Abonnent kaputt");

            await tab.NavigateAsync(P("B"));      // wirft nicht

            Assert.Equal(new[] { "b" }, Names(tab));
            Assert.Equal(LoadState.Idle, tab.State);
        }

        [Fact]
        public async Task GoBack_Failed_DoesNotMoveHistory()
        {
            var fs = new FakeFileSystem().AddDir(P("a"), F("a1")).AddDir(P("b"), F("b1")).AddDir(P("c"), F("c1"));
            var p = new FakePlatform(fs);
            using var tab = await Loaded(p, P("a"));
            await tab.NavigateAsync(P("b"));
            await tab.NavigateAsync(P("c"));
            fs.RemoveDir(P("b"));                 // Ziel des Zurück-Schritts ist weg

            await tab.GoBackAsync();

            Assert.Equal(LoadState.Failed, tab.State);
            Assert.Equal(P("c"), tab.Path);
            Assert.Equal(new[] { "c1" }, Names(tab));
            Assert.Equal(P("b"), tab.History.PeekBack());      // Verlauf unverändert
            Assert.False(tab.History.CanForward);

            fs.AddDir(P("b"), F("b1"));            // wieder da: derselbe Schritt klappt und überspringt nichts
            await tab.GoBackAsync();
            Assert.Equal(P("b"), tab.Path);
            Assert.Equal(P("a"), tab.History.PeekBack());
            Assert.Equal(P("c"), tab.History.PeekForward());
            await tab.GoForwardAsync();
            Assert.Equal(P("c"), tab.Path);
            Assert.False(tab.History.CanForward);
        }
    }
}
