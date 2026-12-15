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
    /// <summary>
    /// Das zip als Listenquelle (<see cref="ZipSource"/>, Konzept 5.1) und sein Temp-Ordner (<see cref="ZipTemp"/>) am echten Dateisystem:
    /// Ordneransicht mit Unterordnern, eine Ebene höher, flach, Namenssuche, Pfade der Einträge, beschädigt gegenüber nicht lesbar,
    /// 100.000 Einträge in der Ansicht, Entpacken zum Ansehen samt Aufräumen. In der Sprach-Sammlung wegen Meldungsvergleichen.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public sealed class ZipSourceTests : IDisposable
    {
        readonly TempTree _t = new("aitri-zipsrc-");
        readonly IFileSystem _fs = TestPlatform.Windows().Fs;

        public ZipSourceTests() => L.Init("de");

        public void Dispose() => _t.Dispose();

        static CancellationToken Ct => TestContext.Current.CancellationToken;

        /// <summary>Der Wert, wenn er nicht null ist (sonst scheitert der Test).</summary>
        static T Some<T>(T? value) where T : class
        {
            Assert.NotNull(value);
            return value;
        }

        /// <summary>Was eine Quelle liefert: die Blöcke und die Ersetzungen, in der Reihenfolge.</summary>
        sealed class Sink : IListSink
        {
            public readonly List<IReadOnlyList<ListEntry>> Added = new();
            public readonly List<IReadOnlyList<ListEntry>> Replaced = new();
            public string? IncompleteReason;

            public void Add(IReadOnlyList<ListEntry> chunk) => Added.Add(chunk);
            public void Replace(IReadOnlyList<ListEntry> all) => Replaced.Add(all);
            public void Incomplete(string reason) => IncompleteReason = reason;

            /// <summary>Die Liste am Ende (die letzte Ersetzung).</summary>
            public IReadOnlyList<ListEntry> Final => Replaced[^1];
        }

        /// <summary>Archiv.zip mit Ordnereintrag, Datei in einem Unterordner ohne eigenen Eintrag, Datei oben und Ordner ohne eigenen Eintrag.</summary>
        string Archive()
        {
            using MemoryStream ms = ZipFixtures.Make(
                ("Rechnungen/", null),
                ("Rechnungen/R-1043.pdf", new string('x', 3000)),
                ("Rechnungen/2025/R-1100.pdf", "kurz"),
                ("Notiz.txt", "Hallo"),
                ("Belege/a.pdf", "a"));
            return _t.File("Archiv.zip", ms.ToArray());
        }

        static async Task<Sink> Run(ZipSource src)
        {
            var sink = new Sink();
            await src.RunAsync(sink, Ct);
            return sink;
        }

        static string[] Names(IEnumerable<ListEntry> entries) => entries.Select(e => e.Entry.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

        [Fact]
        public async Task ZipSource_RootListsTopLevel_SubfolderViaChild()
        {
            string zip = Archive();
            var root = new ZipSource(_fs, zip, zip, "");
            Sink s = await Run(root);

            Assert.Equal(new[] { "Belege", "Notiz.txt", "Rechnungen" }, Names(s.Final));
            Assert.All(s.Final, e => Assert.Equal(zip, e.Dir));
            Assert.True(s.Final.Single(e => e.Entry.Name == "Rechnungen").Entry.IsDir);
            Assert.True(s.Final.Single(e => e.Entry.Name == "Belege").Entry.IsDir);   // ohne eigenen Eintrag ergänzt
            Assert.Equal(5, s.Final.Single(e => e.Entry.Name == "Notiz.txt").Entry.Size);   // Größe = entpackt
            Assert.Equal(ListKind.Zip, root.Kind);
            Assert.Equal(zip, root.BaseDir);
            Assert.Equal("Archiv.zip", root.Title);
            Assert.Equal(_t.Root, root.HomeDir);
            Assert.Equal(SortKey.Name, root.InitialSort);
            Assert.NotNull(root.Tree);
            Assert.NotEmpty(s.Added);   // die Einträge kamen schon während des Lesens

            // ein Unterordner teilt den Baum: das Archiv wird nicht noch einmal gelesen
            File.Delete(zip);
            ZipSource sub = root.Child("Rechnungen");
            Sink s2 = await Run(sub);
            Assert.Equal(new[] { "2025", "R-1043.pdf" }, Names(s2.Final));
            string dir = Path.Combine(zip, "Rechnungen");
            Assert.Equal(dir, sub.BaseDir);
            Assert.Equal("Rechnungen", sub.Inner);
            Assert.Equal("Rechnungen", sub.Title);
            Assert.All(s2.Final, e => Assert.Equal(dir, e.Dir));
            Assert.Empty(s2.Added);

            // Pfad eines Eintrags → Eintrag des Archivs
            ZipNode? node = sub.NodeOf(Path.Combine(dir, "R-1043.pdf"));
            Assert.NotNull(node);
            Assert.Equal("Rechnungen/R-1043.pdf", node.Inner);
            Assert.Equal(3000, node.Size);
            Assert.Equal(1, node.Index);
            Assert.Null(sub.NodeOf(zip));                                // das Archiv selbst
            Assert.Null(sub.NodeOf(Path.Combine(_t.Root, "Notiz.txt")));  // außerhalb
            Assert.Equal("Rechnungen/2025", sub.NodeOf(Path.Combine(dir, "2025"))?.Inner);
        }

        [Fact]
        public async Task ZipSource_Parent_AtRootNull()
        {
            string zip = Archive();
            var root = new ZipSource(_fs, zip, zip, "");
            await Run(root);
            Assert.Null(root.Parent());

            ZipSource deep = root.Child("Rechnungen").Child("2025");
            Assert.Equal("Rechnungen/2025", deep.Inner);
            ZipSource? up = deep.Parent();
            Assert.Equal("Rechnungen", up?.Inner);
            Assert.Equal("", up?.Parent()?.Inner);
            Assert.Null(up?.Parent()?.Parent());

            // aus der flachen Ansicht bzw. Namenssuche: derselbe Ordner als Ordneransicht
            ZipSource? fromFlat = root.Child("Rechnungen").AsFlat().Parent();
            Assert.Equal("Rechnungen", fromFlat?.Inner);
            Assert.False(fromFlat?.IsFlat);
            Assert.Null(root.Search("*.pdf").Parent()?.NameFilter);
            Assert.Equal("", new ZipSource(_fs, zip, zip, @"\Rechnungen\/").Parent()?.Inner);   // "\" und Ränder wie "/"

            // ein Abschnitt der Pfadleiste: der Ordner im Archiv; außerhalb nichts
            Assert.Equal("Rechnungen/2025", deep.At(Path.Combine(zip, "Rechnungen", "2025"))?.Inner);
            Assert.Equal("", deep.At(zip)?.Inner);
            Assert.Null(deep.At(_t.Root));
        }

        [Fact]
        public async Task ZipSource_Flat_AllFiles()
        {
            string zip = Archive();
            var root = new ZipSource(_fs, zip, zip, "");
            await Run(root);
            ZipSource flat = root.AsFlat();
            Sink s = await Run(flat);

            Assert.Equal(new[] { "Notiz.txt", "R-1043.pdf", "R-1100.pdf", "a.pdf" }, Names(s.Final));   // ordinal: Großbuchstaben zuerst
            Assert.All(s.Final, e => Assert.False(e.Entry.IsDir));
            ListEntry r1100 = s.Final.Single(e => e.Entry.Name == "R-1100.pdf");
            Assert.Equal(Path.Combine(zip, "Rechnungen", "2025"), r1100.Dir);
            Assert.Equal(Path.Combine("Rechnungen", "2025"), r1100.RelDir);
            Assert.Equal("", s.Final.Single(e => e.Entry.Name == "Notiz.txt").RelDir);
            Assert.Equal("Flach: Archiv.zip", flat.Title);
            Assert.Equal(SortKey.Folder, flat.InitialSort);

            // flach unter einem Unterordner: relativ zu ihm; frisch gelesen (ohne geteilten Baum) dasselbe
            Sink sub = await Run(new ZipSource(_fs, zip, zip, "Rechnungen", flat: true));
            Assert.Equal(new[] { "R-1043.pdf", "R-1100.pdf" }, Names(sub.Final));
            Assert.Equal("2025", sub.Final.Single(e => e.Entry.Name == "R-1100.pdf").RelDir);
            Assert.Equal(new[] { "R-1043.pdf", "R-1100.pdf" }, Names(sub.Added.SelectMany(a => a)));   // schon beim Lesen
        }

        [Fact]
        public async Task ZipSource_NameFilter()
        {
            string zip = Archive();
            var root = new ZipSource(_fs, zip, zip, "");
            await Run(root);

            ZipSource pdf = root.Search("*.pdf");
            Assert.Equal(new[] { "R-1043.pdf", "R-1100.pdf", "a.pdf" }, Names((await Run(pdf)).Final));
            Assert.Equal("Suche: *.pdf", pdf.Title);
            Assert.True(pdf.IsFlat);

            // ohne * und ?: Teil des Namens, ohne Groß-/Kleinschreibung
            Assert.Equal(new[] { "R-1043.pdf" }, Names((await Run(root.Search("1043"))).Final));
            Assert.Equal(new[] { "Notiz.txt" }, Names((await Run(root.Search("NOTIZ"))).Final));
            Assert.Empty((await Run(root.Search("*.docx"))).Final);
            // nur unter dem gezeigten Ordner
            Assert.Equal(new[] { "R-1043.pdf", "R-1100.pdf" }, Names((await Run(root.Child("Rechnungen").Search("R-1"))).Final));
        }

        /// <summary>
        /// Review Focus 5 „kein Eintrag verschwindet“: zwei gleichnamige Einträge und einer, der sich nur in der Schreibweise unterscheidet, sind
        /// drei Zeilen – in der Ordneransicht, flach und im Listen-Tab –, und jeder virtuelle Pfad führt genau zu seinem Eintrag.
        /// </summary>
        [Fact]
        public async Task ZipSource_SameNameTwice_BothRows_EachOwnNode()
        {
            using MemoryStream ms = ZipFixtures.Make(("a.txt", "eins"), ("a.txt", "zwei!"), ("A.TXT", "drei!!"));
            string zip = _t.File("Doppelt.zip", ms.ToArray());
            var src = new ZipSource(_fs, zip, zip, "");
            Sink s = await Run(src);

            string[] expected = { "a.txt", "a (2).txt", "A (3).TXT" };   // Windows: ohne Groß-/Kleinschreibung gleich
            Assert.Equal(expected, s.Final.Select(e => e.Entry.Name).ToArray());
            for (int i = 0; i < expected.Length; i++)
            {
                string path = Path.Combine(zip, expected[i]);
                ZipNode node = Some(src.NodeOf(path));
                Assert.Equal(i, node.Index);
                Assert.Equal(path, src.PathOf(node));
            }
            Assert.Equal(new long[] { 4, 5, 6 }, s.Final.Select(e => e.Entry.Size).ToArray());
            Assert.Equal(expected, (await Run(src.AsFlat())).Final.Select(e => e.Entry.Name).ToArray());

            var tab = new PanelTab(TestPlatform.Windows(), _t.Root);
            try
            {
                await tab.ShowListAsync(new ZipSource(_fs, zip, zip, ""));
                Assert.Equal(3, tab.View.ShownCount);
            }
            finally
            {
                tab.Dispose();
            }
        }

        /// <summary>
        /// Einträge mit „..“ und „.“ im Pfad: sie erscheinen (unter „__“ bzw. „_“), ihre virtuellen Pfade bleiben auch nach dem Auflösen durch das
        /// System unter dem Archiv, und jeder führt zu seinem Eintrag – kein Befehl kann mit ihnen eine Datei neben dem Archiv erreichen.
        /// </summary>
        [Fact]
        public async Task ZipSource_DotDotEntries_StayInsideArchive()
        {
            using MemoryStream ms = ZipFixtures.Make(("../x.txt", "x"), ("a/../../y.txt", "y"), ("./z.txt", "z"), ("CON", "c"));
            string zip = _t.File("Boese.zip", ms.ToArray());
            _t.File("x.txt", "echte Datei neben dem Archiv");
            var src = new ZipSource(_fs, zip, zip, "");
            Sink root = await Run(src);
            Assert.Equal(new[] { "_", "_CON", "__", "a" }, Names(root.Final));

            Sink flat = await Run(src.AsFlat());
            var byName = flat.Final.ToDictionary(e => e.Entry.Name, e => Path.Combine(e.Dir, e.Entry.Name));
            Assert.Equal(new[] { "_CON", "x.txt", "y.txt", "z.txt" }, byName.Keys.Order(StringComparer.Ordinal));
            string inside = zip + Path.DirectorySeparatorChar;
            foreach (ListEntry e in flat.Final.Concat(root.Final))
            {
                string path = Path.Combine(e.Dir, e.Entry.Name);
                Assert.StartsWith(inside, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
                Assert.StartsWith(inside, FsPath.Normalize(path), StringComparison.OrdinalIgnoreCase);
            }
            Assert.Equal(Path.Combine(zip, "__", "x.txt"), byName["x.txt"]);
            Assert.Equal(Path.Combine(zip, "a", "__", "__", "y.txt"), byName["y.txt"]);
            Assert.Equal(0, src.NodeOf(byName["x.txt"])?.Index);
            Assert.Equal("../x.txt", src.NodeOf(byName["x.txt"])?.Inner);
            Assert.Equal(1, src.NodeOf(byName["y.txt"])?.Index);
            Assert.Equal(2, src.NodeOf(byName["z.txt"])?.Index);
            Assert.Equal("..", src.At(Path.Combine(zip, "__"))?.Inner);
            // der unverfälschte Pfad (mit „..“) gehört zu keinem Eintrag
            Assert.Null(src.NodeOf(Path.Combine(zip, "..", "x.txt")));
        }

        /// <summary>
        /// Beschädigt und nicht lesbar sind zweierlei: ein kaputtes zip meldet „beschädigt oder kein zip“, eine Datei, die sich nicht öffnen
        /// oder lesen lässt (Netzlaufwerk weg, fehlt), „… ließ sich nicht lesen“.
        /// </summary>
        [Fact]
        public async Task ZipSource_Corrupt_vs_Unreadable()
        {
            string bad = _t.File("Kaputt.zip", "kein Archiv, nur Text – lang genug für die Suche nach der Ende-Kennung");
            InvalidDataException corrupt = await Assert.ThrowsAsync<InvalidDataException>(() => Run(new ZipSource(_fs, bad, bad, "")));
            Assert.Equal("Das Archiv ist beschädigt oder kein zip-Archiv", corrupt.Message);
            await Assert.ThrowsAsync<InvalidDataException>(() => ZipSource.CheckAsync(_fs, bad, Ct));

            string missing = _t.P("Fehlt.zip");
            FsException gone = await Assert.ThrowsAsync<FsException>(() => Run(new ZipSource(_fs, missing, missing, "")));
            Assert.StartsWith("Fehlt.zip ließ sich nicht lesen: ", gone.Message);
            Assert.Equal(FsError.NotFound, gone.Error);

            string zip = Archive();
            var faulty = new FaultyFileSystem(_fs).FailAt(nameof(IFileSystem.OpenRead), 1, FsError.NetworkUnreachable);
            FsException net = await Assert.ThrowsAsync<FsException>(() => Run(new ZipSource(faulty, zip, zip, "")));
            Assert.StartsWith("Archiv.zip ließ sich nicht lesen: ", net.Message);
            Assert.DoesNotContain("beschädigt", net.Message);

            await ZipSource.CheckAsync(_fs, zip, Ct);   // ein zip: kein Fehler
        }

        /// <summary>
        /// 100.000 Einträge in einem Ordner des zip im Listen-Tab: alle da, Sortieren nach Größe und Name (absteigend) und Filtern ergeben die
        /// richtige Reihenfolge bzw. Zahl. Die Zeitgrenzen (Konzept: Sortieren/Filtern &lt; 200 ms) prüft der Selbsttest.
        /// </summary>
        [Fact]
        public async Task Sort100k_Filter100k_InZipTab()
        {
            using MemoryStream ms = ZipFixtures.MakeMany(100000);
            string zip = _t.File("Gross.zip", ms.ToArray());
            var tab = new PanelTab(TestPlatform.Windows(), _t.Root);
            try
            {
                await tab.NavigateAsync(_t.Root);
                await tab.ShowListAsync(new ZipSource(_fs, zip, zip, "d"));
                Assert.Equal(LoadState.Idle, tab.State);
                Assert.False(tab.Partial);
                Assert.Equal(100000, tab.View.ShownCount);
                Assert.Equal(Path.Combine(zip, "d"), tab.Path);

                tab.View.SetSort(SortKey.Name, descending: true);
                Assert.Equal("e99999.txt", tab.View.Visible[0].Entry.Name);
                tab.View.SetSort(SortKey.Name, descending: false);
                Assert.Equal("e0.txt", tab.View.Visible[0].Entry.Name);
                Assert.Equal("e1.txt", tab.View.Visible[1].Entry.Name);   // natürliche Reihenfolge
                tab.View.SetSort(SortKey.Size, descending: false);
                Assert.Equal(100000, tab.View.ShownCount);

                tab.View.SetFilter("e9999");
                Assert.Equal(11, tab.View.ShownCount);   // e9999 und e99990 … e99999
                tab.View.SetFilter("");
                Assert.Equal(100000, tab.View.ShownCount);
            }
            finally
            {
                tab.Dispose();
            }
        }

        // ---- Temp-Ordner ----

        [Fact]
        public async Task ZipTemp_EncryptedRefused_ReleaseDeletes_DisposeDeletesAll()
        {
            string zip = Archive();
            var src = new ZipSource(_fs, zip, zip, "");
            await Run(src);
            ZipNode notiz = Some(src.NodeOf(Path.Combine(zip, "Notiz.txt")));
            ZipNode rechnung = Some(src.NodeOf(Path.Combine(zip, "Rechnungen", "R-1043.pdf")));

            var temp = new ZipTemp(_t.Dir("tmp"));
            Assert.Null(temp.Folder);   // angelegt erst beim ersten Entpacken
            string a = await temp.ExtractAsync(src, notiz, Ct);
            string b = await temp.ExtractAsync(src, rechnung, Ct);
            Assert.Equal("Hallo", File.ReadAllText(a));
            Assert.Equal("Notiz.txt", Path.GetFileName(a));
            Assert.Equal("R-1043.pdf", Path.GetFileName(b));
            Assert.NotEqual(Path.GetDirectoryName(a), Path.GetDirectoryName(b));   // jeder Eintrag in seinem eigenen Unterordner
            string folder = Some(temp.Folder);
            Assert.StartsWith(folder, a);
            Assert.True(WorkDirs.IsWorkDirName(Path.GetFileName(folder)));

            temp.Release(a);   // Betrachter geschlossen
            Assert.False(File.Exists(a));
            Assert.False(Directory.Exists(Path.GetDirectoryName(a)));
            Assert.True(File.Exists(b));

            temp.Dispose();    // Beenden: alles weg
            Assert.False(Directory.Exists(folder));
            await Assert.ThrowsAsync<ObjectDisposedException>(() => temp.ExtractAsync(src, notiz, Ct));

            // verschlüsselt: nicht entpackt, mit Grund
            using MemoryStream raw = ZipFixtures.Raw(ZipFixtures.Named("geheim.txt", ZipFixtures.Cp437, flags: 1));
            string locked = _t.File("Geheim.zip", raw.ToArray());
            var lockedSrc = new ZipSource(_fs, locked, locked, "");
            Sink s = await Run(lockedSrc);
            Assert.True(s.Final.Single().Encrypted);
            using var temp2 = new ZipTemp(_t.Dir("tmp2"));
            ZipNode geheim = Some(lockedSrc.NodeOf(Path.Combine(locked, "geheim.txt")));
            FsException ex = await Assert.ThrowsAsync<FsException>(() => temp2.ExtractAsync(lockedSrc, geheim, Ct));
            Assert.Equal("geheim.txt: verschlüsselt – mit einem anderen Programm entpacken", ex.Message);
            Assert.Null(temp2.Folder);
        }

        /// <summary>
        /// Ein präparierter Eintrag gibt sich kleiner aus, als er entpackt ist (angegeben 100 Byte, gepackt sind 20.000): entpackt wird höchstens
        /// die angegebene Größe – dann bricht es ab, und nichts bleibt liegen. Größer als die Grenze (innere zips, Schnellansicht): gar nicht.
        /// </summary>
        [Fact]
        public async Task ZipTemp_EntryLargerThanDeclared_StopsAtDeclaredSize_LimitRefused()
        {
            byte[] bytes;
            using (MemoryStream ms = ZipFixtures.Make(("gross.txt", new string('x', 20000))))
                bytes = ms.ToArray();
            // angegebene (entpackte) Größe im Kopf des Eintrags (Stelle 22) und im Zentralverzeichnis (Stelle 24) auf 100 setzen
            int local = bytes.AsSpan().IndexOf(new byte[] { 0x50, 0x4b, 0x03, 0x04 });
            int central = bytes.AsSpan().LastIndexOf(new byte[] { 0x50, 0x4b, 0x01, 0x02 });
            BitConverter.TryWriteBytes(bytes.AsSpan(local + 22), 100u);
            BitConverter.TryWriteBytes(bytes.AsSpan(central + 24), 100u);
            string zip = _t.File("Klein.zip", bytes);
            var src = new ZipSource(_fs, zip, zip, "");
            await Run(src);
            ZipNode node = Some(src.NodeOf(Path.Combine(zip, "gross.txt")));
            Assert.Equal(100, node.Size);

            using var temp = new ZipTemp(_t.Dir("tmp-cap"));
            FsException ex = await Assert.ThrowsAsync<FsException>(() => temp.ExtractAsync(src, node, Ct));
            Assert.Contains("gross.txt", ex.Message);
            string folder = Some(temp.Folder);
            Assert.Empty(Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories));   // keine halbe Datei

            FsException tooBig = await Assert.ThrowsAsync<FsException>(() => temp.ExtractAsync(src, node, Ct, limit: 50));
            Assert.Equal("gross.txt ist größer als 50 B – erst entpacken.", tooBig.Message);
        }

        /// <summary>
        /// Der Unterordner eines Entpackens lässt sich nicht anlegen (eine Datei trägt seinen Namen; ebenso Temp voll oder kein Zugriff): die
        /// übliche Meldung „… lässt sich nicht entpacken“ statt einer rohen Ausnahme, kein laufendes Entpacken bleibt gezählt, das nächste gelingt.
        /// </summary>
        [Fact]
        public async Task ZipTemp_SubfolderBlocked_NotExtractableMessage_NoCounterLeak()
        {
            string zip = Archive();
            var src = new ZipSource(_fs, zip, zip, "");
            await Run(src);
            ZipNode notiz = Some(src.NodeOf(Path.Combine(zip, "Notiz.txt")));

            using var temp = new ZipTemp(_t.Dir("tmp-block"));
            string a = await temp.ExtractAsync(src, notiz, Ct);   // Unterordner „1“
            string folder = Some(temp.Folder);
            File.WriteAllText(Path.Combine(folder, "2"), "im Weg");   // der nächste Unterordner hieße „2“

            FsException ex = await Assert.ThrowsAsync<FsException>(() => temp.ExtractAsync(src, notiz, Ct));
            Assert.Equal("Notiz.txt lässt sich nicht entpacken: ", ex.Message.Substring(0, "Notiz.txt lässt sich nicht entpacken: ".Length));
            Assert.Equal(0, temp.ActiveForTest);
            string b = await temp.ExtractAsync(src, notiz, Ct);   // „3“
            Assert.Equal("Hallo", File.ReadAllText(b));
            Assert.NotEqual(Path.GetDirectoryName(a), Path.GetDirectoryName(b));
            Assert.Equal(0, temp.ActiveForTest);
        }

        /// <summary>
        /// Beenden, während noch entpackt wird: das Entpacken bricht ab und legt nichts wieder an – der Arbeitsordner ist danach weg (kein
        /// neu angelegter Ordner, keine liegengebliebene Datei).
        /// </summary>
        [Fact]
        public async Task ZipTemp_DisposeDuringExtract_LeavesNothing()
        {
            string zip = Archive();
            using var opened = new ManualResetEventSlim();
            using var go = new ManualResetEventSlim();
            var faulty = new FaultyFileSystem(_fs);
            var src = new ZipSource(faulty, zip, zip, "");
            await Run(src);
            ZipNode node = Some(src.NodeOf(Path.Combine(zip, "Rechnungen", "R-1043.pdf")));
            faulty.BeforeCall = (method, _) =>
            {
                if (method != nameof(IFileSystem.OpenRead)) return;
                opened.Set();
                go.Wait(TimeSpan.FromSeconds(10));   // das Entpacken hängt beim Öffnen des Archivs
            };
            var temp = new ZipTemp(_t.Dir("tmp-race"));
            Task<string> running = temp.ExtractAsync(src, node, Ct);
            Assert.True(opened.Wait(TimeSpan.FromSeconds(10)));
            string folder = Some(temp.Folder);
            temp.Dispose();   // Beenden
            go.Set();
            await Assert.ThrowsAnyAsync<ObjectDisposedException>(() => running);
            Assert.False(Directory.Exists(folder));
        }
    }
}
