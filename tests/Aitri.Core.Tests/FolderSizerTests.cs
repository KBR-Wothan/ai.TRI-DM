using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    /// Ordnergrößen (Konzept 5.2): <see cref="FolderSizer"/> (Summe, Links nie verfolgt, nicht lesbare Unterordner, Abbruch) und ihr Weg durch
    /// die Befehle „Markieren und Ordnergröße“ (Leertaste) und „Alle Ordnergrößen“ in den Tab: Ordner für Ordner im Hintergrund, Abbruch durch
    /// Esc und Ordnerwechsel, Sortieren und Summe, Überwachung, Listen-Tabs, zip. In der Sprach-Sammlung wegen Textvergleichen.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class FolderSizerTests
    {
        public FolderSizerTests() => L.Init("de");

        static readonly string Root = Path.Combine(Path.GetTempPath(), "aitri-fake-size");
        static string P(params string[] parts) => parts.Aggregate(Root, FsPath.Combine);
        static FileEntry F(string n, long size = 1) => FakeFileSystem.File(n, size);
        static FileEntry D(string n) => FakeFileSystem.Dir(n);
        static CancellationToken Ct => TestContext.Current.CancellationToken;
        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

        // ---- FolderSizer ----

        [Fact]
        public void Measure_SumsRecursively()
        {
            var fs = new FakeFileSystem()
                .AddDir(P("A"), F("a.bin", 100), D("B"), D("Leer"))
                .AddDir(P("A", "B"), F("b.bin", 50), D("C"))
                .AddDir(P("A", "B", "C"), F("c.bin", 7))
                .AddDir(P("A", "Leer"));

            FolderSize size = FolderSizer.Measure(fs, P("A"), Ct);

            Assert.Equal(new FolderSize(157, 3, false, null), size);
            Assert.Equal(new FolderSize(0, 0, false, null), FolderSizer.Measure(fs, P("A", "Leer"), Ct));
        }

        [Fact]
        [SupportedOSPlatform("windows")]
        public void Measure_JunctionAndSymlink_NotFollowed()
        {
            // Fake: Link-Ordner und Link-Datei zählen nicht, auch wenn es dort etwas gäbe
            var linkDir = new FileEntry { Name = "Verweis", Kind = EntryKind.Directory, IsLink = true };
            var linkFile = new FileEntry { Name = "Kurz.lnk", Kind = EntryKind.File, IsLink = true, Size = 999 };
            var fake = new FakeFileSystem()
                .AddDir(P("A"), F("a.bin", 10), linkDir, linkFile)
                .AddDir(P("A", "Verweis"), F("gross.bin", 1_000_000));
            Assert.Equal(new FolderSize(10, 1, false, null), FolderSizer.Measure(fake, P("A"), Ct));

            // echt: eine Junction auf einen Ordner mit 1 MB zählt nicht (und wird nicht betreten)
            using var t = new TempTree("aitri-size-");
            t.File("ziel/gross.bin", TempTree.Random(1024 * 1024, 3));
            t.File("baum/x.txt", "abc");
            t.File("baum/unter/y.txt", "de");
            if (TryJunction(t.P("baum/Verweis"), t.P("ziel")) is { } why) Assert.Skip(why);
            IFileSystem win = TestPlatform.Windows().Fs;

            FolderSize size = FolderSizer.Measure(win, t.P("baum"), Ct);

            Assert.Equal(new FolderSize(5, 2, false, null), size);
            Assert.True(File.Exists(t.P("ziel/gross.bin")));   // das Ziel ist unberührt
        }

        /// <summary>Ordnerverzweigung (Junction) über mklink /J – geht ohne Administratorrechte; scheitert sie, sagt der Rückgabewert warum.</summary>
        [SupportedOSPlatform("windows")]
        static string? TryJunction(string link, string target)
        {
            var psi = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode == 0 && Directory.Exists(link) ? null : "mklink /J fehlgeschlagen (" + p.ExitCode + "): " + output.Trim();
        }

        [Fact]
        public void Measure_UnreadableSubfolder_AtLeastWithProblem()
        {
            var fs = new FakeFileSystem()
                .AddDir(P("A"), F("a.bin", 100), D("Gesperrt"), D("Offen"))
                .AddDir(P("A", "Gesperrt"), F("geheim.bin", 5000))
                .AddDir(P("A", "Offen"), F("o.bin", 20));
            fs.Fail(P("A", "Gesperrt"));

            FolderSize size = FolderSizer.Measure(fs, P("A"), Ct);

            Assert.True(size.AtLeast);
            Assert.Equal(120, size.Bytes);   // der Rest zählt
            Assert.Equal(2, size.Files);
            Assert.Equal(L.F("Nicht lesbar: {0}", P("A", "Gesperrt")), size.Problem);

            // auch der Ausgangsordner selbst
            var bad = new FakeFileSystem().AddDir(P("X"), F("x.bin"));
            bad.Fail(P("X"));
            Assert.Equal(new FolderSize(0, 0, true, L.F("Nicht lesbar: {0}", P("X"))), FolderSizer.Measure(bad, P("X"), Ct));
        }

        [Fact]
        public async Task Measure_Cancel()
        {
            // schon abgebrochen
            var fs = new FakeFileSystem().AddDir(P("A"), F("a.bin"));
            using var done = new CancellationTokenSource();
            done.Cancel();
            Assert.Throws<OperationCanceledException>(() => FolderSizer.Measure(fs, P("A"), done.Token));

            // mitten im Ordner (langsames Lesen, je Eintrag 20 ms): der Abbruch greift binnen Augenblicken, nicht erst am Ende
            fs.AddDir(P("Lang"), Enumerable.Range(0, 200).Select(i => F("d" + i)).ToArray());
            fs.Delay(P("Lang"), 20);
            using var cts = new CancellationTokenSource();
            var run = Task.Run(() => FolderSizer.Measure(fs, P("Lang"), cts.Token), Ct);
            await Task.Delay(100, Ct);
            var sw = Stopwatch.StartNew();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
            Assert.True(sw.ElapsedMilliseconds < 2000, "Abbruch dauerte " + sw.ElapsedMilliseconds + " ms");

            // der Ordner hängt (Netzlaufwerk): Abbrechen wartet nicht auf ihn
            ManualResetEventSlim gate = fs.Block(P("Lang"));
            using var cts2 = new CancellationTokenSource();
            var hung = Task.Run(() => FolderSizer.Measure(fs, P("Lang"), cts2.Token), Ct);
            await Task.Delay(50, Ct);
            cts2.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hung);
            gate.Set();
        }

        // ---- Tab, Befehle ----

        sealed class Env : IDisposable
        {
            public required FakeFileSystem Fs;
            public required FakePlatform Platform;
            public required Workspace Ws;
            public required CommandRegistry R;
            public required CommandContext C;
            public required AppServices S;
            public PanelTab Left => Ws.Left.Active;
            public DirectoryView View => Left.View;
            public Task<bool> Run(string id) => R.ExecuteAsync(id, C);
            public FileItem Item(string name) => View.Visible.Single(i => i.Entry.Name == name);

            /// <summary>Bis keine Berechnung mehr läuft (der Hintergrundfaden und sein Ergebnis sind durch).</summary>
            public async Task Idle()
            {
                var sw = Stopwatch.StartNew();
                while (Left.Measuring)
                {
                    if (sw.Elapsed > Timeout) throw new TimeoutException("Ordnergrößen werden noch berechnet");
                    await Task.Delay(5, Ct);
                }
            }

            public void Dispose() { foreach (var t in Ws.Left.Tabs.Concat(Ws.Right.Tabs)) t.Dispose(); }
        }

        /// <summary>Links P("L"): Ordner "andere" (5000 Byte) und "sub" (1024), Dateien a.txt (5), b.txt (7); rechts P("R"); links aktiv.</summary>
        static async Task<Env> Setup(Action<FakeFileSystem>? more = null)
        {
            var fs = new FakeFileSystem()
                .AddDir(P("L"), D("sub"), D("andere"), F("a.txt", 5), F("b.txt", 7))
                .AddDir(P("L", "sub"), F("s1", 1000), F("s2", 24))
                .AddDir(P("L", "andere"), F("g", 5000))
                .AddDir(P("R"), F("r1"));
            more?.Invoke(fs);
            var p = new FakePlatform(fs);
            var ws = new Workspace(p, P("L"));
            await ws.Left.Active.NavigateAsync(P("L"));
            await ws.Right.Active.NavigateAsync(P("R"));
            var ui = new FakeUiHost();
            var s = new AppServices { Visits = new VisitStore(), Favorites = new Favorites(), Keys = KeyMap.FromTemplate("commander") };
            var r = new CommandRegistry();
            CoreCommands.Register(r);
            return new Env { Fs = fs, Platform = p, Ws = ws, R = r, S = s, C = new CommandContext { Ws = ws, Platform = p, Ui = ui, Services = s } };
        }

        [Fact]
        public async Task Space_OnFolder_MarksAndMeasures_OnFile_OnlyMarks()
        {
            using var e = await Setup();
            Assert.True(e.View.TrySelect("sub"));
            Assert.True(await e.Run("sel.toggleSize"));

            Assert.True(e.Item("sub").Marked);
            Assert.Equal("a.txt", e.View.Current!.Entry.Name);   // wie „Markieren“: eine Zeile weiter
            await e.Idle();
            Assert.Equal(new FolderSize(1024, 2, false, null), e.Item("sub").DirSize);
            Assert.False(e.Item("sub").DirSizePending);
            Assert.Null(e.Item("andere").DirSize);               // nur der markierte Ordner

            // auf einer Datei: nur markieren
            Assert.True(e.View.TrySelect("b.txt"));
            Assert.True(await e.Run("sel.toggleSize"));
            Assert.True(e.Item("b.txt").Marked);
            Assert.Null(e.Item("b.txt").DirSize);
            Assert.False(e.Item("b.txt").DirSizePending);
            Assert.False(e.Left.Measuring);

            // die Markierung wieder aufheben: die Größe bleibt stehen und wird nicht neu berechnet
            Assert.True(e.View.TrySelect("sub"));
            var read = new List<string>();
            e.Fs.Reading = dir => { lock (read) read.Add(dir); };
            Assert.True(await e.Run("sel.toggleSize"));
            Assert.False(e.Item("sub").Marked);
            Assert.Equal(1024, e.Item("sub").DirSize!.Bytes);
            Assert.False(e.Left.Measuring);
            await Task.Delay(100, Ct);
            lock (read) Assert.Empty(read);
        }

        [Fact]
        public async Task Space_OnParentRow_NoMeasure()
        {
            using var e = await Setup();
            e.View.Cursor = 0;
            Assert.True(e.View.Current!.IsParent);
            var read = new List<string>();
            e.Fs.Reading = dir => { lock (read) read.Add(dir); };

            Assert.True(await e.Run("sel.toggleSize"));

            Assert.Equal(1, e.View.Cursor);   // nur weiter
            await Task.Delay(100, Ct);
            lock (read) Assert.Empty(read);
            Assert.DoesNotContain(e.View.Visible, i => i.Marked);
            Assert.False(e.Left.Measuring);
            Assert.All(e.View.Visible, i => { Assert.Null(i.DirSize); Assert.False(i.DirSizePending); });
        }

        [Fact]
        public async Task SizesAll_AllFoldersOneAfterAnother_PendingThenSize()
        {
            using var e = await Setup();
            ManualResetEventSlim gate = e.Fs.Block(P("L", "andere"));
            var read = new List<string>();
            e.Fs.Reading = dir => { lock (read) read.Add(dir); };

            Assert.True(await e.Run("dir.sizesAll"));

            // beide Ordner warten, der erste wird gelesen, der zweite erst danach
            Assert.True(e.Left.Measuring);
            Assert.True(e.Item("andere").DirSizePending);
            Assert.True(e.Item("sub").DirSizePending);
            Assert.False(e.Item("a.txt").DirSizePending);
            await Task.Delay(150, Ct);
            lock (read) Assert.Equal(new[] { P("L", "andere") }, read.ToArray());
            Assert.True(e.Item("sub").DirSizePending);

            gate.Set();
            await e.Idle();
            lock (read) Assert.Equal(new[] { P("L", "andere"), P("L", "sub") }, read.ToArray());
            Assert.Equal(5000, e.Item("andere").DirSize!.Bytes);
            Assert.Equal(1024, e.Item("sub").DirSize!.Bytes);
            Assert.False(e.Item("andere").DirSizePending);
            Assert.False(e.Item("sub").DirSizePending);
        }

        [Fact]
        public async Task SizesAll_NoFolders_NotAvailable()
        {
            using var e = await Setup();
            await e.Left.NavigateAsync(P("R"));
            Assert.False(e.R.CanExecute("dir.sizesAll", e.C));
            Assert.Equal("Hier gibt es keine Ordner, deren Größe sich berechnen ließe.", e.R.WhyNot("dir.sizesAll", e.C));
        }

        [Fact]
        public async Task Measure_EscCancels_FolderChangeCancels()
        {
            using var e = await Setup();
            // fertig bleibt fertig
            e.Left.MeasureFolders([e.Item("sub")]);
            await e.Idle();
            Assert.Equal(1024, e.Item("sub").DirSize!.Bytes);

            ManualResetEventSlim gate = e.Fs.Block(P("L", "andere"));
            e.Left.MeasureFolders([e.Item("andere")]);
            Assert.True(e.Left.Measuring);
            Assert.True(e.Item("andere").DirSizePending);

            // Esc: der hängende Ordner lässt sich abbrechen, ohne dass das Lesen zu Ende ist; die fertige Größe bleibt
            e.Left.CancelMeasure();
            Assert.False(e.Left.Measuring);
            Assert.False(e.Item("andere").DirSizePending);
            Assert.Null(e.Item("andere").DirSize);
            Assert.Equal(1024, e.Item("sub").DirSize!.Bytes);
            gate.Set();
            await Task.Delay(150, Ct);
            Assert.Null(e.Item("andere").DirSize);   // ein spätes Ergebnis wird nicht mehr übernommen
            Assert.False(e.Left.Measuring);

            // Ordnerwechsel bricht ebenso ab
            ManualResetEventSlim gate2 = e.Fs.Block(P("L", "andere"));
            e.Left.MeasureFolders([e.Item("andere")]);
            Assert.True(e.Left.Measuring);
            await e.Left.NavigateAsync(P("R"));
            Assert.False(e.Left.Measuring);
            gate2.Set();
            await e.Left.NavigateAsync(P("L"));
            await Task.Delay(100, Ct);
            Assert.Null(e.Item("andere").DirSize);       // neu geladen: keine Größe
            Assert.False(e.Item("andere").DirSizePending);

            // ohne Berechnung ist Abbrechen ein Nichts
            e.Left.CancelMeasure();
            Assert.False(e.Left.Measuring);
        }

        [Fact]
        public async Task SortBySize_UsesMeasuredFolders()
        {
            using var e = await Setup();
            e.View.SetSort(SortKey.Size, false);
            // unberechnet gelten alle als 0: nach Name
            Assert.Equal(new[] { "andere", "sub" }, e.View.Visible.Where(i => !i.IsParent && i.Entry.IsDir).Select(i => i.Entry.Name));

            // das Ergebnis ordnet die Ansicht neu: sub (1024) vor andere (5000), absteigend umgekehrt
            e.Left.MeasureFolders([e.Item("andere")]);
            await e.Idle();
            Assert.Equal(new[] { "sub", "andere" }, e.View.Visible.Where(i => !i.IsParent && i.Entry.IsDir).Select(i => i.Entry.Name));   // sub gilt als 0
            e.Left.MeasureFolders([e.Item("sub")]);
            await e.Idle();
            Assert.Equal(new[] { "sub", "andere" }, e.View.Visible.Where(i => !i.IsParent && i.Entry.IsDir).Select(i => i.Entry.Name));
            e.View.SetSort(SortKey.Size, true);
            Assert.Equal(new[] { "andere", "sub" }, e.View.Visible.Where(i => !i.IsParent && i.Entry.IsDir).Select(i => i.Entry.Name));
            // Ordner bleiben oben
            Assert.True(e.View.Visible.Take(3).All(i => i.IsParent || i.Entry.IsDir));

            // der Cursor bleibt auf seinem Eintrag, wenn eine Größe die Reihenfolge ändert
            e.View.SetSort(SortKey.Size, false);
            Assert.True(e.View.TrySelect("sub"));
            e.Fs.AddDir(P("L", "sub"), F("s1", 10_000_000));
            e.Left.MeasureFolders([e.Item("sub")]);
            await e.Idle();
            Assert.Equal("sub", e.View.Current!.Entry.Name);
            Assert.Equal(new[] { "andere", "sub" }, e.View.Visible.Where(i => !i.IsParent && i.Entry.IsDir).Select(i => i.Entry.Name));
        }

        [Fact]
        public async Task Summary_MarkedBytes_IncludesMeasuredFolders()
        {
            using var e = await Setup();
            Assert.True(e.View.TrySelect("a.txt"));
            e.View.ToggleMark();
            Assert.True(e.View.TrySelect("sub"));
            e.View.ToggleMark();
            Assert.True(e.View.TrySelect("andere"));
            e.View.ToggleMark();
            Assert.Equal(new SelectionSummary(3, 4, 5), e.View.Summary());   // Ordner ohne Größe zählen 0

            e.Left.MeasureFolders([e.Item("sub")]);   // „andere“ bleibt unberechnet
            await e.Idle();
            Assert.Equal(new SelectionSummary(3, 4, 5 + 1024), e.View.Summary());

            e.Left.MeasureFolders([e.Item("andere")]);
            await e.Idle();
            Assert.Equal(5 + 1024 + 5000, e.View.Summary().MarkedBytes);

            // nicht markierte zählen nicht
            e.Item("sub").Marked = false;
            Assert.Equal(5 + 5000, e.View.Summary().MarkedBytes);
        }

        [Fact]
        public async Task Watcher_FolderChanged_SizeCleared()
        {
            using var e = await Setup();
            e.Left.MeasureFolders([e.Item("sub"), e.Item("andere")]);
            await e.Idle();
            Assert.NotNull(e.Item("sub").DirSize);
            FakeDirWatcher watcher = e.Platform.FakeShellImpl.For(P("L")).Single(w => !w.Disposed);

            // eine andere Datei ändert sich: die Größen bleiben
            watcher.Raise(new DirChange(DirChangeKind.Changed, "a.txt", null));
            Assert.NotNull(e.Item("sub").DirSize);
            Assert.NotNull(e.Item("andere").DirSize);

            // die Überwachung meldet den Ordner: seine Größe ist weg, die des anderen bleibt
            watcher.Raise(new DirChange(DirChangeKind.Changed, "sub", null));
            Assert.Null(e.Item("sub").DirSize);
            Assert.False(e.Item("sub").DirSizePending);
            Assert.Equal(5000, e.Item("andere").DirSize!.Bytes);

            // ein noch laufendes Ergebnis eines gemeldeten Ordners wird nicht mehr übernommen
            ManualResetEventSlim gate = e.Fs.Block(P("L", "sub"));
            e.Left.MeasureFolders([e.Item("sub")]);
            Assert.True(e.Item("sub").DirSizePending);
            watcher.Raise(new DirChange(DirChangeKind.Changed, "sub", null));
            Assert.False(e.Item("sub").DirSizePending);
            gate.Set();
            await e.Idle();
            Assert.Null(e.Item("sub").DirSize);
        }

        [Fact]
        public async Task Measure_InSearchTab_UsesEntryPath()
        {
            using var e = await Setup(fs => fs.AddDir(P("Z"), D("Archiv")).AddDir(P("Z", "Archiv"), F("x.pdf", 300)));
            var source = new TestListSource("Suche: x", null, new[]
            {
                TestListSource.Entry(P("L"), "sub", isDir: true),
                TestListSource.Entry(P("Z"), "Archiv", isDir: true),
                TestListSource.Entry(P("L"), "a.txt"),
            });
            await e.Left.ShowListAsync(source);
            Assert.True(e.Left.IsList);
            var read = new List<string>();
            e.Fs.Reading = dir => { lock (read) read.Add(dir); };

            Assert.True(e.View.TrySelectPath(P("Z", "Archiv")));
            Assert.True(await e.Run("sel.toggleSize"));
            await e.Idle();

            // der volle Pfad des Eintrags (aus einem anderen Ordner als dem des Tabs), nicht Tab-Pfad + Name
            FileItem archiv = e.View.Visible.Single(i => i.Entry.Name == "Archiv");
            Assert.Equal(new FolderSize(300, 1, false, null), archiv.DirSize);
            lock (read) Assert.Equal(new[] { P("Z", "Archiv") }, read.ToArray());

            // „Alle Ordnergrößen“ in der Liste: beide Ordner, jeder über seinen Pfad
            Assert.True(await e.Run("dir.sizesAll"));
            await e.Idle();
            Assert.Equal(1024, e.View.Visible.Single(i => i.Entry.Name == "sub").DirSize!.Bytes);
            Assert.Equal(300, archiv.DirSize!.Bytes);
        }

        [Fact]
        [SupportedOSPlatform("windows")]
        public async Task Measure_InZipTab_FromTree()
        {
            using var t = new TempTree("aitri-sizezip-");
            using (MemoryStream ms = ZipFixtures.Make(("Rechnungen/R-1043.pdf", "12345"), ("Rechnungen/2025/R-1100.pdf", "1234567"), ("Notiz.txt", "abc")))
                t.File("Archiv.zip", ms.ToArray());
            IPlatform p = TestPlatform.Windows();
            using var tab = new PanelTab(p, t.Root);
            await tab.NavigateAsync(t.Root);
            string zip = t.P("Archiv.zip");
            await tab.ShowListAsync(new ZipSource(p.Fs, zip, zip, ""));
            Assert.Equal(LoadState.Idle, tab.State);
            FileItem folder = tab.View.Visible.Single(i => i.Entry.Name == "Rechnungen");

            tab.MeasureFolders([folder]);

            // sofort, aus dem Ordnerbaum: nichts wartet, nichts läuft im Hintergrund
            Assert.False(tab.Measuring);
            Assert.False(folder.DirSizePending);
            Assert.Equal(new FolderSize(12, 2, false, null), folder.DirSize);

            // ein Unterordner im Archiv: nur seine Dateien
            await tab.ShowListAsync(new ZipSource(p.Fs, zip, zip, "Rechnungen"));
            FileItem year = tab.View.Visible.Single(i => i.Entry.Name == "2025");
            tab.MeasureFolders([year]);
            Assert.Equal(new FolderSize(7, 1, false, null), year.DirSize);
        }

        [Fact]
        public void NothingSelectedReason_NamesSpace()
        {
            L.Init("de");
            KeyMap keys = KeyMap.FromTemplate("commander");
            Assert.Equal("„Kopieren“: nichts ausgewählt – mit ↑/↓ einen Eintrag wählen oder mit Leertaste markieren.",
                CommandRegistry.NothingSelected("Kopieren", keys));

            // ohne Taste für „Markieren und Ordnergröße“ gilt die von „Markieren“
            keys.Set("sel.toggleSize", Array.Empty<KeyChord>());
            Assert.Equal("„Kopieren“: nichts ausgewählt – mit ↑/↓ einen Eintrag wählen oder mit Einfg markieren.",
                CommandRegistry.NothingSelected("Kopieren", keys));

            keys.Set("sel.toggle", Array.Empty<KeyChord>());
            Assert.Equal("„Kopieren“: nichts ausgewählt – mit ↑/↓ einen Eintrag wählen.", CommandRegistry.NothingSelected("Kopieren", keys));

            // Mac-Vorlage: ebenfalls die Leertaste
            Assert.Equal("„Kopieren“: nichts ausgewählt – mit ↑/↓ einen Eintrag wählen oder mit Leertaste markieren.",
                CommandRegistry.NothingSelected("Kopieren", KeyMap.FromTemplate("mac")));
        }
    }
}
