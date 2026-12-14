using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Testing;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Listen-Tabs (Konzept 5.1): Einträge über den vollen Pfad, keine Zeile „..“, Spalte „Ordner“, Sortieren nach Ordner, Ersetzen mit
    /// erhaltener Markierung, Nachführen eigener Änderungen (Verschieben, Löschen, Rückgängig), Sitzung nur mit Ordner-Tabs.
    /// </summary>
    public class ListTabTests
    {
        static readonly string Root = Path.Combine(Path.GetTempPath(), "aitri-fake-list");
        static string P(params string[] parts) => parts.Aggregate(Root, FsPath.Combine);
        static CancellationToken Ct => TestContext.Current.CancellationToken;
        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
        static FileEntry F(string n) => FakeFileSystem.File(n);
        static FileEntry D(string n) => FakeFileSystem.Dir(n);
        static ListEntry E(string dir, string name, string? rel = null) => TestListSource.Entry(dir, name, relDir: rel);

        static string[] Paths(PanelTab t) => t.View.Visible.Select(t.PathOf).ToArray();

        /// <summary>Archiv mit A\Rechnung.pdf, B\Rechnung.pdf, B\C\Notiz.txt; der Tab steht im Archiv.</summary>
        static async Task<(PanelTab Tab, FakePlatform P)> Archive()
        {
            var fs = new FakeFileSystem()
                .AddDir(P("Archiv"), D("A"), D("B"))
                .AddDir(P("Archiv", "A"), F("Rechnung.pdf"))
                .AddDir(P("Archiv", "B"), F("Rechnung.pdf"), D("C"))
                .AddDir(P("Archiv", "B", "C"), F("Notiz.txt"));
            var p = new FakePlatform(fs);
            var tab = new PanelTab(p, P("Archiv"));
            await tab.NavigateAsync(P("Archiv"));
            return (tab, p);
        }

        static TestListSource Search(params ListEntry[] entries) => new("Suche: rech", P("Archiv"), entries);

        // ---- Schlüssel über den Pfad ----

        [Fact]
        public async Task ListTab_SameNameTwoFolders_BothShown_KeyedByPath()
        {
            var (tab, p) = await Archive();
            using var _ = tab;
            await tab.ShowListAsync(Search(E(P("Archiv", "A"), "Rechnung.pdf"), E(P("Archiv", "B"), "Rechnung.pdf")));

            Assert.True(tab.IsList);
            Assert.Equal(LoadState.Idle, tab.State);
            Assert.False(tab.Partial);
            Assert.Equal(new[] { P("Archiv", "A", "Rechnung.pdf"), P("Archiv", "B", "Rechnung.pdf") }, Paths(tab));
            Assert.Equal(2, tab.View.Summary().Total);

            // je Eintrag eigener Cursor und eigene Markierung
            Assert.True(tab.View.TrySelectPath(P("Archiv", "B", "Rechnung.pdf")));
            Assert.Equal(P("Archiv", "B", "Rechnung.pdf"), tab.PathOf(tab.View.Current!));
            tab.View.ToggleMark();
            Assert.Equal(new[] { P("Archiv", "B", "Rechnung.pdf") }, tab.View.MarkedOrCurrent().Select(tab.PathOf));

            // derselbe Pfad noch einmal: kein zweiter Eintrag, die Markierung bleibt
            tab.View.AddListEntries([E(P("Archiv", "B"), "Rechnung.pdf")], P("Archiv"));
            Assert.Equal(2, tab.View.Visible.Count);
            Assert.True(tab.View.Visible.Single(i => tab.PathOf(i) == P("Archiv", "B", "Rechnung.pdf")).Marked);

            // die Ordnerüberwachung ist aus
            Assert.All(p.FakeShellImpl.For(P("Archiv")), w => Assert.True(w.Disposed));
        }

        [Fact]
        public async Task ListTab_NoParentRow()
        {
            var (tab, _) = await Archive();
            using var __ = tab;
            Assert.True(tab.View.Visible[0].IsParent);   // im Ordner: ".."

            await tab.ShowListAsync(Search(E(P("Archiv", "A"), "Rechnung.pdf"), E(P("Archiv", "B", "C"), "Notiz.txt")));

            Assert.DoesNotContain(tab.View.Visible, i => i.IsParent);
            Assert.Equal(2, tab.View.ShownCount);
            Assert.Equal(0, tab.View.Cursor);
            Assert.False(tab.View.Current!.IsParent);
            Assert.Equal(P("Archiv"), tab.Path);
        }

        [Fact]
        public async Task ListTab_SortFolderThenName()
        {
            var (tab, _) = await Archive();
            using var __ = tab;
            await tab.ShowListAsync(Search(
                E(P("Archiv", "B"), "a.txt"), E(P("Archiv", "A"), "z.txt"), E(P("Archiv", "B", "C"), "a.txt"), E(P("Archiv", "A"), "b.txt"),
                TestListSource.Entry(P("Archiv", "B"), "Unterordner", isDir: true)));

            Assert.Equal(SortKey.Folder, tab.View.Sort);
            Assert.False(tab.View.Descending);
            // Ordner oben, dann nach Ordnertext und Name
            Assert.Equal(new[]
            {
                P("Archiv", "B", "Unterordner"), P("Archiv", "A", "b.txt"), P("Archiv", "A", "z.txt"), P("Archiv", "B", "a.txt"),
                P("Archiv", "B", "C", "a.txt"),
            }, Paths(tab));

            tab.View.SetSort(SortKey.Folder);   // noch einmal: absteigend nach Ordner; im selben Ordner wie bei jedem Schlüssel nach Name aufsteigend
            Assert.True(tab.View.Descending);
            Assert.Equal(new[]
            {
                P("Archiv", "B", "Unterordner"), P("Archiv", "B", "C", "a.txt"), P("Archiv", "B", "a.txt"), P("Archiv", "A", "b.txt"),
                P("Archiv", "A", "z.txt"),
            }, Paths(tab));

            // nach Name: gleiche Namen stehen fest nach ihrem Ordner
            tab.View.SetSort(SortKey.Name, false);
            Assert.Equal(new[]
            {
                P("Archiv", "B", "Unterordner"), P("Archiv", "B", "a.txt"), P("Archiv", "B", "C", "a.txt"), P("Archiv", "A", "b.txt"),
                P("Archiv", "A", "z.txt"),
            }, Paths(tab));
        }

        [Fact]
        public async Task ListTab_FolderText_RelativeOrFull()
        {
            var (tab, _) = await Archive();
            using var __ = tab;
            // Ordner-Tab: nichts davon
            FileItem folderItem = tab.View.Visible.First(i => !i.IsParent);
            Assert.Null(folderItem.Dir);
            Assert.Null(folderItem.RelDir);
            Assert.Null(folderItem.FolderText);
            Assert.Null(folderItem.Hit);
            Assert.Null(folderItem.Note);

            var hit = new Snippet("… die Rechnung über …", [(6, 8)], 3);
            await tab.ShowListAsync(new TestListSource("Suche: rech", P("Archiv"),
            [
                TestListSource.Entry(P("Archiv", "A"), "Rechnung.pdf", relDir: "A", hit: hit),   // von der Quelle gesetzt
                E(P("Archiv", "B", "C"), "Notiz.txt"),                                            // aus dem Pfad berechnet
                E(P("Archiv"), "oben.txt"),                                                       // direkt im Ausgangsordner
                TestListSource.Entry(P("Anderswo"), "x.txt", note: "Ort nicht erreichbar"),       // nicht darunter: voller Ordner
            ]));
            FileItem Item(string path) => tab.View.Visible.Single(i => tab.PathOf(i) == path);

            FileItem a = Item(P("Archiv", "A", "Rechnung.pdf"));
            Assert.Equal(P("Archiv", "A"), a.Dir);
            Assert.Equal("A", a.RelDir);
            Assert.Equal("A", a.FolderText);
            Assert.Same(hit, a.Hit);
            Assert.Equal(FsPath.Combine("B", "C"), Item(P("Archiv", "B", "C", "Notiz.txt")).FolderText);
            Assert.Equal("", Item(P("Archiv", "oben.txt")).FolderText);
            FileItem x = Item(P("Anderswo", "x.txt"));
            Assert.Equal(P("Anderswo"), x.FolderText);
            Assert.Equal("Ort nicht erreichbar", x.Note);

            // ohne Ausgangsordner (mehrere Orte): immer der volle Ordner
            await tab.ShowListAsync(new TestListSource("Suche: rech", null, [TestListSource.Entry(P("Archiv", "A"), "Rechnung.pdf", relDir: FsPath.Combine("Archiv", "A"))]));
            Assert.Equal(P("Archiv"), tab.Path);   // bleibt, wo er war
            Assert.Equal(P("Archiv", "A"), Assert.Single(tab.View.Visible).FolderText);
        }

        // ---- Ersetzen (Index, dann Durchlauf): Markierung und Cursor bleiben ----

        [Fact]
        public async Task ListTab_Replace_KeepsMarksAndCursor()
        {
            var (tab, _) = await Archive();
            using var __ = tab;
            using var marked = new ManualResetEventSlim(false);
            var src = Search();
            src.Script = async (sink, ct) =>
            {
                sink.Add([E(P("Archiv", "A"), "a.pdf"), E(P("Archiv", "A"), "b.pdf"), E(P("Archiv", "B"), "c.pdf")]);
                await Task.Run(() => marked.Wait(ct), ct);
                sink.Replace([E(P("Archiv", "A"), "b.pdf"), E(P("Archiv", "B"), "c.pdf"), E(P("Archiv", "B"), "d.pdf")]);
            };
            Task shown = tab.ShowListAsync(src);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (tab.View.Visible.Count < 3 && sw.ElapsedMilliseconds < 10000) await Task.Delay(5, Ct);
            Assert.True(tab.View.TrySelectPath(P("Archiv", "A", "b.pdf")));
            tab.View.ToggleMark();
            Assert.True(tab.View.TrySelectPath(P("Archiv", "B", "c.pdf")));
            marked.Set();
            await shown.WaitAsync(Timeout, Ct);

            Assert.Equal(new[] { P("Archiv", "A", "b.pdf"), P("Archiv", "B", "c.pdf"), P("Archiv", "B", "d.pdf") }, Paths(tab));
            Assert.Equal(new[] { P("Archiv", "A", "b.pdf") }, tab.View.Visible.Where(i => i.Marked).Select(tab.PathOf));
            Assert.Equal(P("Archiv", "B", "c.pdf"), tab.PathOf(tab.View.Current!));

            // direkt über die Ansicht ebenso; der Cursor fällt auf die Zeile davor zurück, wenn sein Eintrag fehlt
            tab.View.SetListEntries([E(P("Archiv", "A"), "b.pdf"), E(P("Archiv", "B"), "d.pdf")], P("Archiv"));
            Assert.True(tab.View.Visible[0].Marked);
            Assert.Equal(1, tab.View.Cursor);
        }

        // ---- Nachführen eigener Änderungen ----

        static async Task<Job> Run(JobQueue q, Job job)
        {
            q.Enqueue(job);
            await job.Completion.WaitAsync(Timeout, Ct);
            Assert.True(job.State is JobState.Done, job.Title + ": " + job.State + " " + string.Join("; ", job.Issues.Select(i => i.Message)));
            return job;
        }

        [Fact]
        [SupportedOSPlatform("windows")]
        public async Task OwnChanges_Move_UpdatesEntry_Delete_RemovesEntry_FolderMove_RewritesPrefix()
        {
            using var t = new TempTree("aitri-list-");
            string a = t.File("Q/a.txt", "a"), b = t.File("Q/b.txt", "b"), c = t.File("Q/Sub/c.txt", "c"), d = t.File("Q/Sub/Deep/d.txt", "d");
            string z = t.Dir("Z");
            var win = TestPlatform.Windows();
            var fs = new FaultyFileSystem(win.Fs);
            var platform = new TestPlatform(fs, win.Shell);
            var ws = new Workspace(platform, t.P("Q"));
            try
            {
                await ws.Left.Active.NavigateAsync(t.P("Q"));
                PanelTab tab = ws.Left.Active;
                await tab.ShowListAsync(new TestListSource("Flach: Q", t.P("Q"),
                    [E(t.P("Q"), "a.txt"), E(t.P("Q"), "b.txt"), E(t.P("Q/Sub"), "c.txt"), E(t.P("Q/Sub/Deep"), "d.txt")], ListKind.Flat));
                Assert.True(tab.View.TrySelectPath(a));
                tab.View.ToggleMark();

                var changes = new OwnChanges();
                changes.Changed += ws.ApplyPathChanges;
                var queue = new JobQueue(new ScriptedPrompt(), TimeSpan.FromMilliseconds(50));
                queue.Changed += changes.ReportFinished;

                // verschoben (selbes Laufwerk): der Eintrag zeigt den neuen Ort, markiert wie vorher
                var move = await Run(queue, new MoveJob(platform, new CopyRequest([a], z, new CopyDefaults(), Move: true, StartNow: false)));
                Assert.Contains(new PathChange(a, t.P("Z/a.txt")), move.PathChanges);
                FileItem moved = tab.View.Visible.Single(i => tab.PathOf(i) == t.P("Z/a.txt"));
                Assert.True(moved.Marked);
                Assert.Equal(z, moved.FolderText);   // außerhalb des Ausgangsordners: voller Ordner
                Assert.DoesNotContain(a, Paths(tab));

                // gelöscht: weg
                var delete = await Run(queue, new DeleteJob(platform, [b], permanent: true));
                Assert.Equal(new[] { new PathChange(b, null) }, delete.PathChanges);
                Assert.DoesNotContain(b, Paths(tab));

                // Ordner über Laufwerke verschoben: alles darunter bekommt den neuen Ort
                fs.SameVolumeResult = false;
                var folder = await Run(queue, new MoveJob(platform, new CopyRequest([t.P("Q/Sub")], z, new CopyDefaults(), Move: true, StartNow: false)));
                Assert.Contains(new PathChange(t.P("Q/Sub"), t.P("Z/Sub")), folder.PathChanges);
                Assert.Equal(new[] { t.P("Z/Sub/c.txt"), t.P("Z/Sub/Deep/d.txt"), t.P("Z/a.txt") }.Order(StringComparer.OrdinalIgnoreCase),
                    Paths(tab).Order(StringComparer.OrdinalIgnoreCase));
                Assert.Equal(FsPath.Combine(z, "Sub"), tab.View.Visible.Single(i => tab.PathOf(i) == t.P("Z/Sub/c.txt")).FolderText);
                Assert.False(File.Exists(c));
                Assert.False(File.Exists(d));
                Assert.True(File.Exists(t.P("Z/Sub/Deep/d.txt")));

                // Ordner-Tabs bleiben unberührt (die beobachtet ihre Ordnerüberwachung)
                Assert.False(ws.Right.Active.IsList);
            }
            finally
            {
                foreach (PanelTab tab in ws.Left.Tabs.Concat(ws.Right.Tabs)) tab.Dispose();
            }
        }

        [Fact]
        public void OwnChanges_ReportFinished_OncePerJob()
        {
            var changes = new OwnChanges();
            var got = new List<IReadOnlyList<PathChange>>();
            changes.Changed += got.Add;
            var job = new ChangesJob([new PathChange(P("x"), P("y"))]);

            changes.ReportFinished(job);   // noch nicht fertig: nichts
            Assert.Empty(got);
            job.Finish();
            changes.ReportFinished(job);
            changes.ReportFinished(job);   // die Warteschlange meldet einen fertigen Auftrag mehrmals: nur einmal weitergeben
            Assert.Equal(new PathChange(P("x"), P("y")), Assert.Single(Assert.Single(got)));

            changes.Report([]);            // leer: kein Ereignis
            Assert.Single(got);
            changes.ReportFinished(new ChangesJob([]).Finish());
            Assert.Single(got);
        }

        /// <summary>Auftrag mit festen Pfadänderungen; <see cref="Finish"/> setzt ihn ohne Warteschlange auf „fertig“.</summary>
        sealed class ChangesJob(IReadOnlyList<PathChange> changes) : Job
        {
            public override string Title => "Probe";
            public override IReadOnlyList<PathChange> PathChanges => changes;
            protected internal override Task RunAsync(JobContext ctx) => Task.CompletedTask;

            public ChangesJob Finish()
            {
                SetState(JobState.Done);
                return this;
            }
        }

        [Fact]
        [SupportedOSPlatform("windows")]
        public async Task UndoJob_PathChanges_Reverse()
        {
            using var t = new TempTree("aitri-list-");
            string a = t.File("Q/a.txt", "a"), b = t.File("Q/b.txt", "b");
            string z = t.Dir("Z");
            var journal = new UndoJournal(t.Dir("cfg"));
            var win = TestPlatform.Windows();
            // Ersatz-Papierkorb: löscht im Test, damit nichts im echten Papierkorb landet
            var shell = new StubShell(win.Shell)
            {
                RecycleFunc = ps =>
                {
                    foreach (string p in ps) File.Delete(p);
                    return Array.Empty<RecycleFailure>();
                },
            };
            var platform = new TestPlatform(win.Fs, shell);
            var queue = new JobQueue(new ScriptedPrompt(), TimeSpan.FromMilliseconds(50));
            UndoAction Last() => journal.Recent().First(x => !x.Undone).Action;

            // Verschieben zurück: Ziel → Quelle
            await Run(queue, new MoveJob(platform, new CopyRequest([a], z, new CopyDefaults(), Move: true, StartNow: false), journal));
            var undoMove = await Run(queue, new UndoJob(platform, journal, Last()));
            Assert.Equal(new[] { new PathChange(t.P("Z/a.txt"), a) }, undoMove.PathChanges);

            // Umbenennen zurück
            var item = new RenameItem(b, new FileEntry { Name = "b.txt", Kind = EntryKind.File, Size = 1 });
            await Run(queue, new RenameJob(platform, [new RenameRow(item, "b2.txt", RenameState.Ok, null)], journal));
            var undoRename = await Run(queue, new UndoJob(platform, journal, Last()));
            Assert.Equal(new[] { new PathChange(t.P("Q/b2.txt"), b) }, undoRename.PathChanges);

            // Angelegtes: entfernt
            Assert.Null(FileOps.CreateFile(platform.Fs, t.P("Q"), "neu.txt", journal));
            var undoCreate = await Run(queue, new UndoJob(platform, journal, Last()));
            Assert.Equal(new[] { new PathChange(t.P("Q/neu.txt"), null) }, undoCreate.PathChanges);
        }

        // ---- Sitzung ----

        /// <summary>
        /// Favoritenreiter: rücken nach links, bleiben bei „Andere schließen“ nicht betroffen (siehe CoreCommands), kommen geschlossen beim
        /// nächsten Start wieder (hinter den offenen), aufgehoben stehen sie direkt hinter den verbleibenden; Listen-Tabs nie.
        /// </summary>
        [Fact]
        public async Task Session_FavoriteTabs_LeftSavedEvenWhenClosed()
        {
            var fs = new FakeFileSystem().AddDir(P("X"), F("x")).AddDir(P("Y"), F("y")).AddDir(P("Z"), F("z"));
            var side = new PanelSide(new FakePlatform(fs), P("X"));
            try
            {
                await side.Active.NavigateAsync(P("X"));
                PanelTab y = side.NewTab(P("Y"));
                await y.NavigateAsync(P("Y"));
                PanelTab z = side.NewTab(P("Z"));
                await z.NavigateAsync(P("Z"));
                side.ActiveIndex = 1;   // Y aktiv

                side.ToggleFavorite(2);   // Z wird Favorit: ganz nach links, Y bleibt aktiv
                Assert.Equal(new[] { P("Z"), P("X"), P("Y") }, side.Tabs.Select(t => t.Path));
                Assert.True(z.IsFavorite);
                Assert.Same(y, side.Active);
                side.ToggleFavorite(2);   // Y auch: hinter Z
                Assert.Equal(new[] { P("Z"), P("Y"), P("X") }, side.Tabs.Select(t => t.Path));

                List<TabState> saved = TabState.FromSide(side, out int active);
                Assert.Equal(new[] { true, true, false }, saved.Select(t => t.Favorite));
                Assert.Equal(1, active);

                // Z geschlossen: wird trotzdem gespeichert, hinter dem offenen Favoriten Y
                side.CloseTab(0);
                Assert.Equal(new[] { P("Y"), P("X") }, side.Tabs.Select(t => t.Path));
                saved = TabState.FromSide(side, out active);
                Assert.Equal(new[] { P("Y"), P("Z"), P("X") }, saved.Select(t => t.Path));
                Assert.Equal(new[] { true, true, false }, saved.Select(t => t.Favorite));
                Assert.Equal(0, active);   // Y

                // aufheben: Y steht hinter den verbleibenden Favoriten (keine) und wird nicht mehr als Favorit gespeichert
                side.ToggleFavorite(0);
                Assert.False(y.IsFavorite);
                saved = TabState.FromSide(side, out active);
                Assert.Equal(new[] { P("Z"), P("Y"), P("X") }, saved.Select(t => t.Path));
                Assert.Equal(new[] { true, false, false }, saved.Select(t => t.Favorite));
                Assert.Equal(1, active);
            }
            finally
            {
                foreach (PanelTab tab in side.Tabs) tab.Dispose();
            }
        }

        [Fact]
        public async Task Session_ListTabsNotSaved_ActiveIndexAdjusted()
        {
            var fs = new FakeFileSystem().AddDir(P("X"), F("x")).AddDir(P("Y"), F("y")).AddDir(P("Archiv"), F("r"));
            var side = new PanelSide(new FakePlatform(fs), P("X"));
            try
            {
                await side.Active.NavigateAsync(P("X"));
                PanelTab list = side.NewTab(P("Archiv"));
                await list.NavigateAsync(P("Archiv"));
                await list.ShowListAsync(new TestListSource("Suche: r", P("Archiv"), [E(P("Archiv"), "r")]));
                PanelTab y = side.NewTab(P("Y"));
                await y.NavigateAsync(P("Y"));
                y.View.SetSort(SortKey.Size);

                side.ActiveIndex = 1;   // der Listen-Tab
                List<TabState> saved = TabState.FromSide(side, out int active);
                Assert.Equal(new[] { P("X"), P("Y") }, saved.Select(s => s.Path));
                Assert.Equal(SortKey.Size, saved[1].Sort);
                Assert.Equal(0, active);   // der Ordner-Tab davor

                side.ActiveIndex = 2;
                TabState.FromSide(side, out active);
                Assert.Equal(1, active);

                // nur Listen-Tabs: der Ordner des aktiven wird als Ordner-Tab gespeichert, sortiert nach Name (nicht nach Ordner)
                side.ActiveIndex = 1;
                side.CloseTab(2);
                side.CloseTab(0);
                Assert.True(side.Active.IsList);
                saved = TabState.FromSide(side, out active);
                TabState only = Assert.Single(saved);
                Assert.Equal(P("Archiv"), only.Path);
                Assert.Equal(SortKey.Name, only.Sort);
                Assert.False(only.Descending);
                Assert.Equal(0, active);
            }
            finally
            {
                foreach (PanelTab tab in side.Tabs) tab.Dispose();
            }
        }

        // ---- Einstellungen ----

        [Fact]
        public void Settings_ListColumns_DefaultAndCloneIndependent()
        {
            var s = new AppSettings();
            Assert.Equal(new[] { "name", "folder", "hit", "size", "modified" }, s.ListColumns);
            AppSettings c = s.Clone();
            Assert.NotSame(s.ListColumns, c.ListColumns);
            c.ListColumns.Remove("hit");
            Assert.Contains("hit", s.ListColumns);
        }

        // ==== Fix-Runde 1 ====

        static async Task WaitUntil(Func<bool> cond)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!cond())
            {
                if (sw.ElapsedMilliseconds > 10000) throw new TimeoutException("Bedingung nicht erfüllt");
                await Task.Delay(5, Ct);
            }
        }

        /// <summary>Listen-Tab über <paramref name="root"/> am echten Dateisystem, verbunden mit OwnChanges und einer Warteschlange.</summary>
        static async Task<(Workspace Ws, PanelTab Tab, JobQueue Queue)> TrackedList(IPlatform platform, string root, ScriptedPrompt prompt,
            params ListEntry[] entries)
        {
            var ws = new Workspace(platform, root);
            await ws.Left.Active.NavigateAsync(root);
            PanelTab tab = ws.Left.Active;
            await tab.ShowListAsync(new TestListSource("Suche: x", root, entries));
            var changes = new OwnChanges();
            changes.Changed += ws.ApplyPathChanges;
            var queue = new JobQueue(prompt, TimeSpan.FromMilliseconds(50));
            queue.Changed += changes.ReportFinished;
            return (ws, tab, queue);
        }

        /// <summary>
        /// I1: Verschieben, das ein vorhandenes Ziel ersetzt (Überschreiben), führt den Eintrag nach – auf demselben Laufwerk und über Laufwerke;
        /// der ersetzte Zieleintrag der Liste bleibt nicht als zweiter, veralteter Eintrag stehen, die Markierung geht mit.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        [SupportedOSPlatform("windows")]
        public async Task MoveOverwrite_EntryFollows_NoStaleEntry(bool sameVolume)
        {
            using var t = new TempTree("aitri-list-");
            string a = t.File("A/x.txt", "neu"), z = t.File("Z/x.txt", "alt");
            var win = TestPlatform.Windows();
            var fs = new FaultyFileSystem(win.Fs) { SameVolumeResult = sameVolume };
            var platform = new TestPlatform(fs, win.Shell);
            var (ws, tab, queue) = await TrackedList(platform, t.Root, new ScriptedPrompt().Conflict(ConflictChoice.Overwrite, forAll: true),
                E(t.P("A"), "x.txt"), E(t.P("Z"), "x.txt"));
            try
            {
                Assert.True(tab.View.TrySelectPath(a));
                tab.View.ToggleMark();

                var move = (MoveJob)await Run(queue, new MoveJob(platform, new CopyRequest([a], t.P("Z"), new CopyDefaults(), Move: true, StartNow: false)));

                Assert.Contains(new PathChange(a, z), move.PathChanges);
                Assert.DoesNotContain(move.MovedFiles, m => m.From == a);        // MovedFiles bleibt, wie es war (ersetzte Ziele fehlen dort)
                FileItem only = Assert.Single(tab.View.Visible);
                Assert.Equal(z, tab.PathOf(only));
                Assert.True(only.Marked);
                Assert.Equal("neu", File.ReadAllText(z));
            }
            finally
            {
                foreach (PanelTab x in ws.Left.Tabs.Concat(ws.Right.Tabs)) x.Dispose();
            }
        }

        /// <summary>M1: Verschieben in einen gleichnamigen Ordner (Zusammenführen auf demselben Laufwerk) meldet auch den Quellordner selbst.</summary>
        [Fact]
        [SupportedOSPlatform("windows")]
        public async Task MergeMove_SameVolume_ReportsSourceFolder()
        {
            using var t = new TempTree("aitri-list-");
            string c = t.File("Q/Sub/c.txt", "c");
            t.Dir("Z/Sub");
            var win = TestPlatform.Windows();
            var platform = new TestPlatform(win.Fs, win.Shell);
            var (ws, tab, queue) = await TrackedList(platform, t.Root, new ScriptedPrompt(),
                TestListSource.Entry(t.P("Q"), "Sub", isDir: true), E(t.P("Q/Sub"), "c.txt"));
            try
            {
                var move = await Run(queue, new MoveJob(platform, new CopyRequest([t.P("Q/Sub")], t.P("Z"), new CopyDefaults(), Move: true, StartNow: false)));

                Assert.False(Directory.Exists(t.P("Q/Sub")));
                Assert.Contains(new PathChange(t.P("Q/Sub"), t.P("Z/Sub")), move.PathChanges);
                Assert.Equal(new[] { t.P("Z/Sub"), t.P("Z/Sub/c.txt") }, Paths(tab));
            }
            finally
            {
                foreach (PanelTab x in ws.Left.Tabs.Concat(ws.Right.Tabs)) x.Dispose();
            }
        }

        /// <summary>
        /// M3 (Review Focus 3): zwei gleichnamige Einträge in verschiedenen Ordnern – Umbenennen bzw. Verschieben nur des einen führt nur ihn nach;
        /// der andere bleibt unberührt, die Markierung bleibt am richtigen.
        /// </summary>
        [Fact]
        [SupportedOSPlatform("windows")]
        public async Task SameNameTwoFolders_RenameAndMove_OnlyThatEntryFollows()
        {
            using var t = new TempTree("aitri-list-");
            string a = t.File("A/Rechnung.pdf", "a"), b = t.File("B/Rechnung.pdf", "b");
            t.Dir("Z");
            var win = TestPlatform.Windows();
            var platform = new TestPlatform(win.Fs, win.Shell);
            var (ws, tab, queue) = await TrackedList(platform, t.Root, new ScriptedPrompt(), E(t.P("A"), "Rechnung.pdf"), E(t.P("B"), "Rechnung.pdf"));
            try
            {
                Assert.True(tab.View.TrySelectPath(b));
                tab.View.ToggleMark();
                FileItem Item(string path) => tab.View.Visible.Single(i => tab.PathOf(i) == path);

                // Umbenennen nur von B\Rechnung.pdf
                var item = new RenameItem(b, new FileEntry { Name = "Rechnung.pdf", Kind = EntryKind.File, Size = 1 });
                await Run(queue, new RenameJob(platform, [new RenameRow(item, "Rechnung-B.pdf", RenameState.Ok, null)], null));
                string renamed = t.P("B/Rechnung-B.pdf");
                Assert.Equal(new[] { a, renamed }.Order(StringComparer.OrdinalIgnoreCase), Paths(tab).Order(StringComparer.OrdinalIgnoreCase));
                Assert.True(Item(renamed).Marked);
                Assert.False(Item(a).Marked);
                Assert.Equal("Rechnung.pdf", Item(a).Entry.Name);

                // Verschieben nur des (umbenannten) B-Eintrags; A bleibt, wo er ist
                await Run(queue, new MoveJob(platform, new CopyRequest([renamed], t.P("Z"), new CopyDefaults(), Move: true, StartNow: false)));
                string moved = t.P("Z/Rechnung-B.pdf");
                Assert.Equal(new[] { a, moved }.Order(StringComparer.OrdinalIgnoreCase), Paths(tab).Order(StringComparer.OrdinalIgnoreCase));
                Assert.True(Item(moved).Marked);
                Assert.False(Item(a).Marked);
                Assert.Equal(t.P("A"), Item(a).Dir);
            }
            finally
            {
                foreach (PanelTab x in ws.Left.Tabs.Concat(ws.Right.Tabs)) x.Dispose();
            }
        }

        /// <summary>I2: eine eigene Änderung während Strg+R (die Quelle sah noch den alten Stand) gilt auch nach dem Ende des Laufs.</summary>
        [Fact]
        public async Task Rerun_DeleteAndMoveDuringRun_KeptAfterCommit()
        {
            var (tab, _) = await Archive();
            using var __ = tab;
            var src = Search(E(P("Archiv", "A"), "a.pdf"), E(P("Archiv", "B"), "b.pdf"), E(P("Archiv", "B"), "c.pdf"));
            src.Chunk = 1;
            await tab.ShowListAsync(src);
            Assert.True(tab.View.TrySelectPath(P("Archiv", "A", "a.pdf")));
            tab.View.ToggleMark();
            using var hold = new ManualResetEventSlim(false);
            src.HoldAfterFirst = hold;   // der erneute Lauf wartet nach dem ersten Block – er liefert danach den Stand von vorher

            Task rerun = tab.RefreshAsync();
            await WaitUntil(() => src.Runs == 2);
            tab.ApplyPathChanges([new PathChange(P("Archiv", "B", "b.pdf"), null)]);
            tab.ApplyPathChanges([new PathChange(P("Archiv", "A", "a.pdf"), P("Archiv", "B", "a2.pdf"))]);
            Assert.Equal(new[] { P("Archiv", "B", "a2.pdf"), P("Archiv", "B", "c.pdf") }, Paths(tab).Order(StringComparer.OrdinalIgnoreCase));
            hold.Set();
            await rerun.WaitAsync(Timeout, Ct);

            Assert.Equal(LoadState.Idle, tab.State);
            Assert.Equal(new[] { P("Archiv", "B", "a2.pdf"), P("Archiv", "B", "c.pdf") }, Paths(tab).Order(StringComparer.OrdinalIgnoreCase));
            Assert.True(tab.View.Visible.Single(i => tab.PathOf(i) == P("Archiv", "B", "a2.pdf")).Marked);

            // nach dem Lauf gilt wieder, was die Quelle liefert (die Änderungen sind abgearbeitet)
            src.HoldAfterFirst = null;
            src.Next = () => [E(P("Archiv", "B"), "c.pdf"), E(P("Archiv", "B"), "neu.pdf")];
            await tab.RefreshAsync();
            Assert.Equal(new[] { P("Archiv", "B", "c.pdf"), P("Archiv", "B", "neu.pdf") }, Paths(tab).Order(StringComparer.OrdinalIgnoreCase));
        }

        /// <summary>
        /// I2: eine eigene Änderung zwischen dem ersten Ergebnis und dem Ersetzen (Replace, z. B. Index, dann Durchlauf) – der neue Pfad und die
        /// Markierung bleiben, ein gelöschter Eintrag kommt nicht wieder; auch ein später eintreffender Block bringt den alten Pfad nicht zurück.
        /// </summary>
        [Fact]
        public async Task Replace_MoveAndDeleteDuringRun_KeptAfterReplace()
        {
            var (tab, _) = await Archive();
            using var __ = tab;
            using var gate = new ManualResetEventSlim(false);
            var src = Search();
            src.Script = async (sink, ct) =>
            {
                sink.Add([E(P("Archiv", "A"), "a.pdf"), E(P("Archiv", "B"), "b.pdf")]);
                await Task.Run(() => gate.Wait(ct), ct);
                // der Durchlauf sah noch den alten Stand
                sink.Replace([E(P("Archiv", "A"), "a.pdf"), E(P("Archiv", "B"), "b.pdf"), E(P("Archiv", "B"), "c.pdf")]);
                sink.Add([E(P("Archiv", "A"), "a.pdf")]);
            };
            Task shown = tab.ShowListAsync(src);
            await WaitUntil(() => tab.View.Visible.Count == 2);
            Assert.True(tab.View.TrySelectPath(P("Archiv", "A", "a.pdf")));
            tab.View.ToggleMark();
            tab.ApplyPathChanges([new PathChange(P("Archiv", "A", "a.pdf"), P("Archiv", "B", "a2.pdf")), new PathChange(P("Archiv", "B", "b.pdf"), null)]);
            gate.Set();
            await shown.WaitAsync(Timeout, Ct);

            Assert.Equal(new[] { P("Archiv", "B", "a2.pdf"), P("Archiv", "B", "c.pdf") }, Paths(tab).Order(StringComparer.OrdinalIgnoreCase));
            Assert.True(tab.View.Visible.Single(i => tab.PathOf(i) == P("Archiv", "B", "a2.pdf")).Marked);
            Assert.Equal(P("Archiv", "B", "a2.pdf"), tab.PathOf(tab.View.Current!));
        }

        /// <summary>
        /// Esc (Abbruch): was die Quelle noch vor ihrem Ende liefert (z. B. den Rest ihres Puffers), gehört zur Teilliste – „Gefundenes bleibt“.
        /// </summary>
        [Fact]
        public async Task ListTab_Cancel_ChunkDeliveredBeforeEnd_Kept()
        {
            var (tab, _) = await Archive();
            using var __ = tab;
            var src = Search();
            src.Script = (sink, ct) => Task.Run(() =>
            {
                sink.Add([E(P("Archiv", "A"), "a.pdf")]);
                ct.WaitHandle.WaitOne();
                sink.Add([E(P("Archiv", "B"), "b.pdf")]);   // nach dem Abbruch, vor dem Ende
                ct.ThrowIfCancellationRequested();
            });
            Task shown = tab.ShowListAsync(src);
            await WaitUntil(() => tab.View.Visible.Count == 1);
            tab.CancelLoad();
            await shown.WaitAsync(Timeout, Ct);

            Assert.True(tab.Cancelled);
            Assert.True(tab.Partial);
            Assert.Equal(LoadState.Idle, tab.State);
            Assert.Equal(new[] { P("Archiv", "A", "a.pdf"), P("Archiv", "B", "b.pdf") }, Paths(tab).Order(StringComparer.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Ein Abbruch, den niemand angefordert hat (interner Zeitablauf o. Ä.), ist kein „Abgebrochen“: der Tab meldet einen Fehler mit Grund,
        /// das Gefundene bleibt stehen.
        /// </summary>
        [Fact]
        public async Task Cancel_NotRequested_IsFailure_NotCancelled()
        {
            var (tab, _) = await Archive();
            using var __ = tab;
            var src = Search();
            src.Script = (sink, ct) => Task.Run(() =>
            {
                sink.Add([E(P("Archiv", "A"), "a.pdf")]);
                throw new TaskCanceledException("intern");
            });
            await tab.ShowListAsync(src).WaitAsync(Timeout, Ct);

            Assert.False(tab.Cancelled);
            Assert.Equal(LoadState.Failed, tab.State);
            Assert.Equal(L.T("Die Liste wurde unerwartet beendet (interner Abbruch, nicht von Ihnen) – Liste unvollständig."), tab.Error);
        }

        /// <summary>M4: Umbenennen eines Eintrags kopiert alle übrigen Angaben (auch künftige Felder) – keine Kopie Feld für Feld.</summary>
        [Fact]
        public void FileEntry_WithName_KeepsEveryOtherProperty()
        {
            var e = new FileEntry { Name = "a.txt" };
            foreach (var p in typeof(FileEntry).GetProperties().Where(p => p.CanWrite && p.Name != nameof(FileEntry.Name)))
            {
                object value = p.PropertyType switch
                {
                    var t when t == typeof(bool) => true,
                    var t when t == typeof(long) => 4711L,
                    var t when t == typeof(DateTime) => new DateTime(2026, 12, 11, 8, 30, 0, DateTimeKind.Utc),
                    var t when t == typeof(FileAttributes) => FileAttributes.ReadOnly | FileAttributes.Archive,
                    var t when t == typeof(EntryKind) => EntryKind.Directory,
                    var t => throw new InvalidOperationException("Testwert für " + t + " fehlt"),
                };
                p.SetValue(e, value);
            }
            FileEntry n = e.WithName("b.txt");
            Assert.Equal("b.txt", n.Name);
            Assert.Equal("a.txt", e.Name);
            Assert.NotSame(e, n);
            foreach (var p in typeof(FileEntry).GetProperties().Where(p => p.Name != nameof(FileEntry.Name)))
                Assert.Equal(p.GetValue(e), p.GetValue(n));
        }

        /// <summary>M5: Nachführen, das nur entfernt, sortiert die Liste nicht neu (die Reihenfolge bleibt beim Entfernen erhalten).</summary>
        [Fact]
        public async Task ApplyPathChanges_RemovalsOnly_NoResort()
        {
            var (tab, _) = await Archive();
            using var __ = tab;
            await tab.ShowListAsync(Search(E(P("Archiv", "A"), "a.pdf"), E(P("Archiv", "B"), "b.pdf"), E(P("Archiv", "B"), "c.pdf")));
            int sorts = tab.View.ListSorts;

            tab.ApplyPathChanges([new PathChange(P("Archiv", "B", "b.pdf"), null)]);
            Assert.Equal(sorts, tab.View.ListSorts);
            Assert.Equal(new[] { P("Archiv", "A", "a.pdf"), P("Archiv", "B", "c.pdf") }, Paths(tab));

            tab.ApplyPathChanges([new PathChange(P("Archiv", "A", "a.pdf"), P("Archiv", "B", "z.pdf"))]);
            Assert.Equal(sorts + 1, tab.View.ListSorts);
            Assert.Equal(new[] { P("Archiv", "B", "c.pdf"), P("Archiv", "B", "z.pdf") }, Paths(tab));
        }
    }
}
