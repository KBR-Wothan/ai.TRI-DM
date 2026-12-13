using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Testing;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Flache Ansicht (Konzept 5.4): alle Dateien unter einem Ordner als Listen-Tab „Flach: …“ – nur Dateien, Spalte „Ordner“ relativ zum
    /// Ausgangsordner, stückweise (je 2 000 Einträge bzw. 100 ms), abbrechbar mit Teilliste, ehrlich über nicht lesbare Ordner; der Befehl
    /// view.flat (Strg+B) schaltet hin und zurück und gilt nicht im Suchergebnis. In der Sprach-Sammlung wegen Textvergleichen.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public sealed class FlatSourceTests : IDisposable
    {
        public FlatSourceTests() => L.Init("de");   // Sprache selbst setzen: die Reihenfolge der Klassen in der Sammlung ist nicht fest

        public void Dispose() => L.Init("de");

        static readonly string Root = Path.Combine(Path.GetTempPath(), "aitri-fake-flat");
        static string P(params string[] parts) => parts.Aggregate(Root, FsPath.Combine);
        static FileEntry F(string n) => FakeFileSystem.File(n);
        static FileEntry D(string n) => FakeFileSystem.Dir(n);
        static CancellationToken Ct => TestContext.Current.CancellationToken;
        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
        static readonly WalkRules Rules = new(true, Array.Empty<string>());

        static string[] Paths(PanelTab t) => t.View.Visible.Select(t.PathOf).ToArray();

        static async Task WaitUntil(Func<bool> cond)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!cond())
            {
                if (sw.ElapsedMilliseconds > 10000) throw new TimeoutException("Bedingung nicht erfüllt");
                await Task.Delay(5, Ct);
            }
        }

        /// <summary>Sammelt, was eine Quelle liefert (aus beliebigem Thread).</summary>
        sealed class Collect : IListSink
        {
            readonly object _lock = new();
            readonly List<IReadOnlyList<ListEntry>> _chunks = new();
            string? _incomplete;

            public void Add(IReadOnlyList<ListEntry> chunk) { lock (_lock) _chunks.Add(chunk); }
            public void Replace(IReadOnlyList<ListEntry> all) => throw new InvalidOperationException("Die flache Ansicht ersetzt nichts.");
            public void Incomplete(string reason) { lock (_lock) _incomplete = reason; }

            public IReadOnlyList<IReadOnlyList<ListEntry>> Chunks { get { lock (_lock) return _chunks.ToList(); } }
            public List<ListEntry> All { get { lock (_lock) return _chunks.SelectMany(c => c).ToList(); } }
            public string? IncompleteReason { get { lock (_lock) return _incomplete; } }
        }

        /// <summary>Archiv mit eins.txt, A\Rechnung.pdf, B\Rechnung.pdf, B\C\Notiz.txt (dazu leere Ordner).</summary>
        static FakeFileSystem ArchiveFs() => new FakeFileSystem()
            .AddDir(P("Archiv"), F("eins.txt"), D("A"), D("B"), D("Leer"))
            .AddDir(P("Archiv", "A"), F("Rechnung.pdf"))
            .AddDir(P("Archiv", "B"), F("Rechnung.pdf"), D("C"))
            .AddDir(P("Archiv", "B", "C"), F("Notiz.txt"))
            .AddDir(P("Archiv", "Leer"));

        static async Task<PanelTab> TabAt(FakePlatform p, string dir)
        {
            var tab = new PanelTab(p, dir);
            await tab.NavigateAsync(dir);
            return tab;
        }

        // ---- Quelle ----

        [Fact]
        public async Task Flat_OnlyFiles_RelDirSet()
        {
            var fs = ArchiveFs();
            var source = new FlatSource(fs, P("Archiv") + Path.DirectorySeparatorChar, Rules);
            Assert.Equal("Flach: Archiv", source.Title);
            Assert.Equal(P("Archiv"), source.BaseDir);
            Assert.Equal(ListKind.Flat, source.Kind);
            Assert.False(source.HasHits);
            Assert.Equal(2000, FlatSource.ChunkSize);

            var sink = new Collect();
            await source.RunAsync(sink, Ct).WaitAsync(Timeout, Ct);

            List<ListEntry> all = sink.All;
            Assert.All(all, e => Assert.False(e.Entry.IsDir));   // Ordner selbst erscheinen nicht
            // je Datei ihr Ordner und der Ordner relativ zum Ausgangsordner ("" = direkt darin)
            Assert.Equal(new (string, string, string?)[]
            {
                (P("Archiv", "A"), "Rechnung.pdf", "A"),
                (P("Archiv", "B", "C"), "Notiz.txt", Path.Combine("B", "C")),
                (P("Archiv", "B"), "Rechnung.pdf", "B"),
                (P("Archiv"), "eins.txt", ""),
            }, all.OrderBy(e => FsPath.Combine(e.Dir, e.Entry.Name), StringComparer.OrdinalIgnoreCase).Select(e => (e.Dir, e.Entry.Name, e.RelDir)).ToArray());
            Assert.Null(sink.IncompleteReason);

            // Titel für ein Laufwerk: die Wurzel selbst
            Assert.Equal("Flach: " + Path.GetPathRoot(Root), new FlatSource(fs, Path.GetPathRoot(Root)!, Rules).Title);
        }

        [Fact]
        public async Task Flat_Cancel_PartialList()
        {
            var fs = ArchiveFs();
            using var gate = fs.Block(P("Archiv", "B"));   // B antwortet nicht
            var p = new FakePlatform(fs);
            using PanelTab tab = await TabAt(p, P("Archiv"));

            Task shown = tab.ShowListAsync(new FlatSource(fs, P("Archiv"), Rules));
            // was schon gefunden ist, erscheint nach spätestens 100 ms – auch wenn das Lesen danach stockt
            await WaitUntil(() => tab.View.Visible.Count == 2);
            Assert.Equal(LoadState.Loading, tab.State);
            Assert.Equal("Flach: Archiv", tab.List!.Title);

            tab.CancelLoad();   // Esc
            await shown.WaitAsync(Timeout, Ct);

            Assert.Equal(LoadState.Idle, tab.State);
            Assert.True(tab.IsList);
            Assert.True(tab.Cancelled);
            Assert.True(tab.Partial);
            Assert.Equal(new[] { P("Archiv", "A", "Rechnung.pdf"), P("Archiv", "eins.txt") }, Paths(tab).Order(StringComparer.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Esc gleich nach einem Fund: was gefunden ist, aber noch auf den nächsten Block wartet (bis zu 100 ms), erscheint trotzdem – in der
        /// Quelle und in der Teilliste des Tabs („Gefundenes bleibt“). Abgebrochen wird, sobald B gelesen wird: eins.txt und A\Rechnung.pdf sind
        /// dann gefunden, der Zeitgeber hat sie noch nicht geliefert.
        /// </summary>
        [Fact]
        public async Task Flat_CancelRightAfterFinds_FoundEntriesKept()
        {
            string[] found = { P("Archiv", "A", "Rechnung.pdf"), P("Archiv", "eins.txt") };

            // die Quelle allein
            var fs = ArchiveFs();
            using var gate = fs.Block(P("Archiv", "B"));
            using var cts = new CancellationTokenSource();
            fs.Reading = dir => { if (dir == P("Archiv", "B")) cts.Cancel(); };
            var sink = new Collect();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new FlatSource(fs, P("Archiv"), Rules).RunAsync(sink, cts.Token).WaitAsync(Timeout, Ct));
            Assert.Equal(found, sink.All.Select(e => FsPath.Combine(e.Dir, e.Entry.Name)).Order(StringComparer.OrdinalIgnoreCase));

            // im Tab (Esc im selben Moment): die Teilliste enthält beide
            var fs2 = ArchiveFs();
            using var gate2 = fs2.Block(P("Archiv", "B"));
            using PanelTab tab = await TabAt(new FakePlatform(fs2), P("Archiv"));
            fs2.Reading = dir => { if (dir == P("Archiv", "B")) tab.CancelLoad(); };
            await tab.ShowListAsync(new FlatSource(fs2, P("Archiv"), Rules)).WaitAsync(Timeout, Ct);
            Assert.Equal(LoadState.Idle, tab.State);
            Assert.True(tab.Cancelled);
            Assert.True(tab.Partial);
            Assert.Equal(found, Paths(tab).Order(StringComparer.OrdinalIgnoreCase));
        }

        [Fact]
        public async Task Flat_100kFiles_AllLoaded_SortFolderThenName()
        {
            // 100 Ordner × 1 000 Dateien (die Zeitgrenzen prüft der Selbsttest)
            var fs = new FakeFileSystem();
            string[] folders = Enumerable.Range(0, 100).Select(i => "Ordner" + i.ToString("D3")).ToArray();
            fs.AddDir(P("Gross"), folders.Reverse().Select(D).ToArray());
            foreach (string f in folders) fs.AddMany(P("Gross", f), 1000);

            // die Quelle: Blöcke zu höchstens 2 000, jede Datei genau einmal
            var sink = new Collect();
            await new FlatSource(fs, P("Gross"), Rules).RunAsync(sink, Ct).WaitAsync(Timeout, Ct);
            Assert.All(sink.Chunks, c => Assert.InRange(c.Count, 1, FlatSource.ChunkSize));
            Assert.Equal(100_000, sink.All.Select(e => FsPath.Combine(e.Dir, e.Entry.Name)).Distinct(StringComparer.OrdinalIgnoreCase).Count());

            // im Tab: alles da, nach Ordner und dann Name sortiert
            var p = new FakePlatform(fs);
            using PanelTab tab = await TabAt(p, P("Gross"));
            await tab.ShowListAsync(new FlatSource(fs, P("Gross"), Rules)).WaitAsync(Timeout, Ct);

            Assert.Equal(LoadState.Idle, tab.State);
            Assert.False(tab.Partial);
            Assert.False(tab.Cancelled);
            Assert.Equal(SortKey.Folder, tab.View.Sort);
            IReadOnlyList<FileItem> items = tab.View.Visible;
            Assert.Equal(100_000, items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                Assert.Equal(folders[i / 1000], items[i].FolderText);
                Assert.Equal("datei" + (i % 1000).ToString("D6") + ".txt", items[i].Entry.Name);
            }
        }

        /// <summary>
        /// Ein Ordner, der sich nicht lesen lässt, wird nicht still übergangen: die Liste ist danach unvollständig, die Statuszeile nennt ihn
        /// (bei mehreren die Zahl). Ist schon der Ausgangsordner nicht lesbar, scheitert das Einlesen mit der Meldung des Dateisystems.
        /// </summary>
        [Fact]
        public async Task Flat_UnreadableFolder_ListIncomplete()
        {
            var fs = ArchiveFs();
            fs.Fail(P("Archiv", "B", "C"));
            var p = new FakePlatform(fs);
            using PanelTab tab = await TabAt(p, P("Archiv"));

            await tab.ShowListAsync(new FlatSource(fs, P("Archiv"), Rules)).WaitAsync(Timeout, Ct);
            Assert.Equal(LoadState.Idle, tab.State);
            Assert.False(tab.Cancelled);
            Assert.True(tab.Partial);
            Assert.Equal("Nicht lesbar: " + Path.Combine("B", "C") + " – Liste unvollständig", tab.IncompleteReason);
            Assert.Equal(3, tab.View.Visible.Count);

            fs.Fail(P("Archiv", "A"));
            await tab.RefreshAsync().WaitAsync(Timeout, Ct);   // Strg+R: die Quelle läuft erneut
            Assert.Equal("2 Ordner nicht lesbar – Liste unvollständig", tab.IncompleteReason);
            Assert.True(tab.Partial);

            // wieder lesbar: vollständig, kein Hinweis mehr
            var ok = ArchiveFs();
            using PanelTab tab2 = await TabAt(new FakePlatform(ok), P("Archiv"));
            await tab2.ShowListAsync(new FlatSource(ok, P("Archiv"), Rules)).WaitAsync(Timeout, Ct);
            Assert.Null(tab2.IncompleteReason);
            Assert.False(tab2.Partial);

            // der Ausgangsordner selbst
            fs.Fail(P("Archiv"));
            await tab.ShowListAsync(new FlatSource(fs, P("Archiv"), Rules)).WaitAsync(Timeout, Ct);
            Assert.Equal(LoadState.Failed, tab.State);
            Assert.Equal("Fehler AccessDenied", tab.Error);
            Assert.Empty(tab.View.Visible);
        }

        // ---- aus dem Index ----

        /// <summary>Ein Suchindex mit einem Suchort (vollständig oder nicht) und diesen Dateien; zählt, wie oft die Dateien gefragt wurden.</summary>
        sealed class FakeIndex(string root, bool complete, params IndexedFile[] files) : ISearchIndex
        {
            int _filesUnder;
            public int FilesUnderCalls => Volatile.Read(ref _filesUnder);
            public IndexPlace Place { get; } = new(Path.Combine(Path.GetTempPath(), "aitri-fake-flat-index"), false);
            public bool IsWriter => false;
            IndexRoot Root => new(root, [], complete, true, files.Length, 0, 0);
            public IReadOnlyList<IndexRoot> Roots() => [Root];
            public IndexRoot? RootOf(string path) => FsPath.IsSameOrInside(root, path, StringComparer.OrdinalIgnoreCase) ? Root : null;
            public IEnumerable<IndexedFile> FilesUnder(string dir, CancellationToken ct)
            {
                Interlocked.Increment(ref _filesUnder);
                return files.Where(f => FsPath.IsSameOrInside(dir, f.Path, StringComparer.OrdinalIgnoreCase)).ToList();
            }
            public IReadOnlySet<long> FilesContaining(string literal, IReadOnlyList<string> scopes, CancellationToken ct) => throw new NotSupportedException();
            public IReadOnlySet<long> AllTextFiles(IReadOnlyList<string> scopes, CancellationToken ct) => throw new NotSupportedException();
            public IndexedFile? Get(long id) => throw new NotSupportedException();
            public IReadOnlyList<string>? PageTexts(string path) => throw new NotSupportedException();
            public IReadOnlyDictionary<long, IReadOnlyList<string>> PageTexts(IReadOnlyList<long> ids, CancellationToken ct) => throw new NotSupportedException();
            public long SizeBytes() => 0;
            public void Dispose() { }
        }

        static IndexedFile Indexed(long id, string path, long size = 1)
            => new(id, path, new FileEntry { Name = FsPath.Name(path), Kind = EntryKind.File, Size = size }, TextState.None, null, false, false, null);

        /// <summary>
        /// Konzept 5.4: liegt der Ordner in einem vollständigen Suchort, steht die Liste sofort aus dem Index da; der Durchlauf ersetzt sie danach
        /// mit einem Mal (was es nicht mehr gibt, fällt heraus, Angaben werden frisch) – Markierungen bleiben über den Pfad.
        /// </summary>
        [Fact]
        public async Task Flat_FromIndex_ThenReplacedByWalk_MarksKept()
        {
            var fs = ArchiveFs();
            var index = new FakeIndex(P("Archiv"), complete: true,
                Indexed(1, P("Archiv", "eins.txt")), Indexed(2, P("Archiv", "A", "Rechnung.pdf"), size: 99), Indexed(3, P("Archiv", "B", "Rechnung.pdf")),
                Indexed(4, P("Archiv", "B", "C", "Notiz.txt")), Indexed(5, P("Archiv", "alt.txt")));   // alt.txt gibt es nicht mehr
            using PanelTab tab = await TabAt(new FakePlatform(fs), P("Archiv"));
            ManualResetEventSlim walk = fs.Block(P("Archiv"));                                        // der Durchlauf stockt
            try
            {
                Task run = tab.ShowListAsync(new FlatSource(fs, P("Archiv"), Rules, () => index));
                await WaitUntil(() => tab.View.Visible.Count == 5);
                Assert.True(tab.IsList);
                Assert.Equal(LoadState.Loading, tab.State);
                Assert.Equal(99, tab.View.Visible.Single(i => tab.PathOf(i) == P("Archiv", "A", "Rechnung.pdf")).Entry.Size);
                Assert.Equal("A", tab.View.Visible.Single(i => tab.PathOf(i) == P("Archiv", "A", "Rechnung.pdf")).FolderText);
                foreach (string marked in new[] { P("Archiv", "A", "Rechnung.pdf"), P("Archiv", "alt.txt") })
                {
                    Assert.True(tab.View.TrySelectPath(marked));
                    tab.View.ToggleMark();
                }

                walk.Set();
                await run.WaitAsync(Timeout, Ct);
                Assert.Equal(LoadState.Idle, tab.State);
                Assert.Equal(new[] { P("Archiv", "A", "Rechnung.pdf"), P("Archiv", "B", "C", "Notiz.txt"), P("Archiv", "B", "Rechnung.pdf"), P("Archiv", "eins.txt") },
                    Paths(tab).Order());
                Assert.Equal(new[] { P("Archiv", "A", "Rechnung.pdf") }, tab.View.Visible.Where(i => i.Marked).Select(tab.PathOf));
                Assert.Equal(1, tab.View.Visible.Single(i => tab.PathOf(i) == P("Archiv", "A", "Rechnung.pdf")).Entry.Size);   // frisch aus dem Ordner
                Assert.False(tab.Partial);
            }
            finally
            {
                walk.Set();
            }
        }

        /// <summary>Ist der Suchort noch im Erstaufbau (unvollständig) oder liegt der Ordner in keinem, kommt die Liste nur aus dem Durchlauf.</summary>
        [Fact]
        public async Task Flat_IndexIncomplete_WalkOnly()
        {
            var fs = ArchiveFs();
            var index = new FakeIndex(P("Archiv"), complete: false, Indexed(5, P("Archiv", "alt.txt")));
            using PanelTab tab = await TabAt(new FakePlatform(fs), P("Archiv"));

            await tab.ShowListAsync(new FlatSource(fs, P("Archiv"), Rules, () => index)).WaitAsync(Timeout, Ct);
            Assert.Equal(4, tab.View.Visible.Count);
            Assert.DoesNotContain(P("Archiv", "alt.txt"), Paths(tab));
            Assert.Equal(0, index.FilesUnderCalls);

            await tab.ShowListAsync(new FlatSource(fs, P("Archiv"), Rules, () => null)).WaitAsync(Timeout, Ct);   // ohne Index
            Assert.Equal(4, tab.View.Visible.Count);
        }

        // ---- Befehl view.flat ----

        sealed class Env : IDisposable
        {
            public required Workspace Ws;
            public required CommandRegistry R;
            public required CommandContext C;
            public required AppServices S;
            public required FakePlatform Platform;
            public PanelTab Left => Ws.Left.Active;
            public Task<bool> Run(string id) => R.ExecuteAsync(id, C);

            public void Dispose()
            {
                foreach (var tab in Ws.Left.Tabs.Concat(Ws.Right.Tabs)) tab.Dispose();
            }
        }

        static async Task<Env> Setup(FakeFileSystem fs)
        {
            var p = new FakePlatform(fs);
            var ws = new Workspace(p, P("Archiv"));
            await ws.Left.Active.NavigateAsync(P("Archiv"));
            await ws.Right.Active.NavigateAsync(P("Archiv"));
            var s = new AppServices { Visits = new VisitStore(), Favorites = new Favorites(), Keys = KeyMap.FromTemplate("commander") };
            var r = new CommandRegistry();
            CoreCommands.Register(r);
            FileCommands.Register(r);
            ViewCommands.Register(r);
            return new Env { Ws = ws, R = r, S = s, Platform = p, C = new CommandContext { Ws = ws, Platform = p, Ui = new FakeUiHost(), Services = s } };
        }

        [Fact]
        public async Task FlatCommand_ToggleBack_CursorOnContainingFolder()
        {
            using var e = await Setup(ArchiveFs());
            Assert.True(e.R.CanExecute("view.flat", e.C));
            Assert.True(await e.Run("view.flat"));

            Assert.True(e.Left.IsList);
            Assert.Equal(ListKind.Flat, e.Left.List!.Kind);
            Assert.Equal("Flach: Archiv", e.Left.List.Title);
            Assert.Equal(LoadState.Idle, e.Left.State);
            Assert.Equal(P("Archiv"), e.Left.Path);
            Assert.Equal(new[] { P("Archiv", "A", "Rechnung.pdf"), P("Archiv", "B", "C", "Notiz.txt"), P("Archiv", "B", "Rechnung.pdf"), P("Archiv", "eins.txt") },
                Paths(e.Left).Order(StringComparer.OrdinalIgnoreCase));
            Assert.Equal(Path.Combine("B", "C"), e.Left.View.Visible.Single(i => i.Entry.Name == "Notiz.txt").FolderText);

            // noch einmal: zurück in den Ordner, der Cursor auf dem Ordner, der die aktuelle Datei enthält
            Assert.True(e.Left.View.TrySelectPath(P("Archiv", "B", "C", "Notiz.txt")));
            Assert.True(e.R.CanExecute("view.flat", e.C));
            Assert.True(await e.Run("view.flat"));
            Assert.False(e.Left.IsList);
            Assert.Equal(P("Archiv"), e.Left.Path);
            Assert.Equal("B", e.Left.View.Current!.Entry.Name);
            Assert.Equal(SortKey.Name, e.Left.View.Sort);   // die Sortierung des Ordners gilt wieder

            // eine Datei direkt im Ordner: der Cursor auf ihr
            Assert.True(await e.Run("view.flat"));
            Assert.True(e.Left.View.TrySelectPath(P("Archiv", "eins.txt")));
            Assert.True(await e.Run("view.flat"));
            Assert.Equal("eins.txt", e.Left.View.Current!.Entry.Name);
        }

        [Fact]
        public async Task FlatCommand_OnSearchTab_UnavailableWithReason()
        {
            using var e = await Setup(ArchiveFs());
            await e.Left.ShowListAsync(new TestListSource("Suche: rech", P("Archiv"), [TestListSource.Entry(P("Archiv", "A"), "Rechnung.pdf")]));

            Assert.False(e.R.CanExecute("view.flat", e.C));
            Assert.Equal("Die flache Ansicht gilt für Ordner.", e.R.WhyNot("view.flat", e.C));
            Assert.False(await e.Run("view.flat"));
            Assert.Equal(ListKind.Search, e.Left.List!.Kind);   // unverändert
        }

        [Fact]
        public async Task FlatCommand_IsViewCommand_KeysInBothTemplates()
        {
            using var e = await Setup(ArchiveFs());
            CommandDef def = e.R.All.Single(d => d.Id == "view.flat");
            Assert.Equal("Flache Ansicht", def.Name);
            Assert.Equal("Ansicht", def.Category);
            Assert.True(def.KiDirect);
            Assert.False(def.ModifiesFiles);
            Assert.Equal("flach alle dateien unterordner rekursiv", def.Keywords);
            Assert.Equal(new[] { KeyChord.Parse("Ctrl+B") }, KeyMap.FromTemplate(KeyMapTemplates.Commander).For("view.flat"));
            Assert.Equal(new[] { KeyChord.Parse("Meta+B") }, KeyMap.FromTemplate(KeyMapTemplates.Mac).For("view.flat"));
            foreach (string template in KeyMapTemplates.Names) Assert.Empty(KeyMap.FromTemplate(template).Conflicts());
        }

        /// <summary>Versteckte und Systemordner nach der Einstellung der Suche (gleiche Regeln wie der Index), Standard: übersprungen.</summary>
        [Fact]
        public async Task FlatCommand_HiddenFolders_FollowSearchSetting()
        {
            var fs = ArchiveFs();
            fs.Add(P("Archiv"), new FileEntry { Name = ".intern", Kind = EntryKind.Directory, IsHidden = true });
            fs.AddDir(P("Archiv", ".intern"), F("intern.txt"));
            using var e = await Setup(fs);
            Assert.True(e.S.Settings.Search.SkipHidden);

            Assert.True(await e.Run("view.flat"));
            Assert.DoesNotContain(P("Archiv", ".intern", "intern.txt"), Paths(e.Left));
            Assert.True(await e.Run("view.flat"));

            e.S.Settings.Search.SkipHidden = false;
            Assert.True(await e.Run("view.flat"));
            Assert.Contains(P("Archiv", ".intern", "intern.txt"), Paths(e.Left));
        }

        /// <summary>Von Hand bearbeitete Einstellungen mit <c>"Search": null</c>: Strg+B wirft nicht, es gelten die Vorgaben (versteckte übersprungen).</summary>
        [Fact]
        public async Task FlatCommand_SearchSettingsNull_UsesDefaults()
        {
            var fs = ArchiveFs();
            fs.Add(P("Archiv"), new FileEntry { Name = ".intern", Kind = EntryKind.Directory, IsHidden = true });
            fs.AddDir(P("Archiv", ".intern"), F("intern.txt"));
            using var e = await Setup(fs);
            e.S.Settings.Search = null!;

            Assert.True(await e.Run("view.flat"));
            Assert.Empty(((FakeUiHost)e.C.Ui).Notes);
            Assert.Equal(ListKind.Flat, e.Left.List?.Kind);
            Assert.Equal(LoadState.Idle, e.Left.State);
            Assert.Equal(4, e.Left.View.Visible.Count);
            Assert.DoesNotContain(P("Archiv", ".intern", "intern.txt"), Paths(e.Left));
        }
    }
}
