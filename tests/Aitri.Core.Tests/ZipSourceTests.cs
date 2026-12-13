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

        /// <summary>Zwei Einträge gleichen Namens: die Liste zeigt den Pfad einmal, der Eintrag dazu ist der erste (wie in der Ansicht).</summary>
        [Fact]
        public async Task ZipSource_SameNameTwice_NodeIsFirst()
        {
            using MemoryStream ms = ZipFixtures.Make(("a.txt", "eins"), ("a.txt", "zwei!"));
            string zip = _t.File("Doppelt.zip", ms.ToArray());
            var src = new ZipSource(_fs, zip, zip, "");
            await Run(src);
            ZipNode? node = src.NodeOf(Path.Combine(zip, "a.txt"));
            Assert.Equal(0, node?.Index);
            Assert.Equal(0, src.NodeOf(Path.Combine(zip, "A.TXT"))?.Index);   // andere Schreibweise: über den Vergleich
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
    }
}
