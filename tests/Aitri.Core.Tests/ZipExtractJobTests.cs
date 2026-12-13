using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Entpacken (Alt+F9, F5 im zip; Konzept 5.1) als Auftrag am echten Dateisystem (Temp-Ordner) und über die Befehle: ganzes Archiv mit
    /// Unterordner-Vorgabe, Einträge aus dem zip-Tab, böswillige Namen (nichts außerhalb des Ziels), verschlüsselt, zip-Bombe, Platz, gleiche Namen
    /// (Konflikt), Rückgängig als eine Aktion, zip64 mit 70.000 Einträgen. In der Sprach-Sammlung wegen Meldungsvergleichen.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public sealed class ZipExtractJobTests
    {
        public ZipExtractJobTests() => L.Init("de");

        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(120);
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        static async Task<Job> Run(Job job, IJobPrompt? prompt = null)
        {
            var queue = new JobQueue(prompt ?? new ScriptedPrompt(), TimeSpan.FromMilliseconds(100));
            queue.Enqueue(job);
            await job.Completion.WaitAsync(Timeout, Ct);
            return job;
        }

        /// <summary>Ein zip mit ZipArchive: Name und Text (null = Ordnereintrag).</summary>
        static string MakeZip(string path, params (string Name, string? Content)[] entries)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new ArgumentException(path));
            using (var za = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                foreach (var (name, content) in entries)
                {
                    ZipArchiveEntry e = za.CreateEntry(name);
                    e.LastWriteTime = new DateTimeOffset(Stamp);   // das zip speichert Ortszeit
                    if (content == null) continue;
                    using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
                    w.Write(content);
                }
            }
            return path;
        }

        /// <summary>Zeit der Einträge (Ortszeit, wie das zip sie speichert).</summary>
        static readonly DateTime Stamp = new(2021, 3, 4, 5, 6, 8, DateTimeKind.Local);

        static string Read(string path) => File.ReadAllText(path);

        static UnpackRequest All(string zip, string target, bool subfolder = false) => new([new UnpackSource(zip, zip, null)], target, subfolder);

        // ---- ganzes Archiv ----

        [Fact]
        public async Task Extract_All_IntoSubfolder_DefaultWhenManyTopLevel()
        {
            using var t = new TempTree("aitri-unzip-");
            string many = MakeZip(t.P("quelle/Archiv.zip"), ("Notiz.txt", "Hallo"), ("Rechnungen/R-1043.pdf", "%PDF-1.4"));
            string one = MakeZip(t.P("quelle/Ein Ordner.zip"), ("Rechnungen/R-1043.pdf", "%PDF-1.4"), ("Rechnungen/2025/R-1100.pdf", "%PDF-1.4 b"));
            IFileSystem fs = TestPlatform.Windows().Fs;
            Assert.Equal(2, await ZipExtractJob.TopLevelCountAsync(fs, many, Ct));
            Assert.Equal(1, await ZipExtractJob.TopLevelCountAsync(fs, one, Ct));

            // der Befehl: Vorgabe „in Unterordner“ nur, wenn oben mehr als ein Eintrag liegt
            using (Env e = await Env.Create(t.P("quelle"), t.Dir("ziel")))
            {
                e.Select("Archiv.zip");
                Assert.True(await e.Run("zip.unpack"));
                Assert.True(Assert.Single(e.Ui.UnpackProposals).IntoSubfolder);
                Assert.Equal(t.P("ziel"), e.Ui.UnpackProposals[0].TargetDir);
                Assert.Null(e.Ui.UnpackProposals[0].Sources[0].Indexes);
                e.Select("Ein Ordner.zip");
                Assert.True(await e.Run("zip.unpack"));
                Assert.False(e.Ui.UnpackProposals[1].IntoSubfolder);
                await e.AllJobsDone();
            }
            Assert.Equal("Hallo", Read(t.P("ziel/Archiv/Notiz.txt")));
            Assert.Equal("%PDF-1.4", Read(t.P("ziel/Archiv/Rechnungen/R-1043.pdf")));
            Assert.Equal("%PDF-1.4 b", Read(t.P("ziel/Rechnungen/2025/R-1100.pdf")));
            // Zeit aus dem Archiv (DOS-Zeit: auf 2 s genau)
            Assert.True(Math.Abs((File.GetLastWriteTimeUtc(t.P("ziel/Archiv/Notiz.txt")) - Stamp.ToUniversalTime()).TotalSeconds) <= 2);
            Assert.Empty(TempTree.PartFiles(t.Root));
        }

        [Fact]
        public async Task Extract_Selected_FromZipTab()
        {
            using var t = new TempTree("aitri-unzip-");
            MakeZip(t.P("quelle/Archiv.zip"), ("Notiz.txt", "Hallo"), ("Rechnungen/R-1043.pdf", "%PDF-1.4"), ("Rechnungen/2025/", null),
                ("Rechnungen/2025/R-1100.pdf", "%PDF-1.4 b"), ("Rechnungen/leer/", null));
            using Env e = await Env.Create(t.P("quelle"), t.Dir("ziel"));
            e.Select("Archiv.zip");
            Assert.True(await e.Run("nav.open"));
            Assert.IsType<ZipSource>(e.Left.List);

            // F5 im zip: der markierte Ordner samt Inhalt (auch leere Ordner), Pfade ab der obersten Ebene
            e.Select("Rechnungen");
            Assert.True(e.R.CanExecute("file.copy", e.C));
            Assert.False(e.R.CanExecute("file.move", e.C));
            Assert.Equal("zip-Archive lassen sich nicht ändern – neu packen (Alt+F5).", e.R.WhyNot("file.move", e.C));
            Assert.True(await e.Run("file.copy"));
            UnpackRequest req = Assert.Single(e.Ui.UnpackProposals);
            Assert.False(req.IntoSubfolder);
            Assert.Equal(t.P("ziel"), req.TargetDir);
            Assert.Equal("", req.Sources[0].Inner);
            Assert.Equal(4, req.Sources[0].Indexes?.Count);   // Rechnungen/R-1043.pdf, 2025/, 2025/R-1100.pdf, leer/
            await e.AllJobsDone();
            Assert.Equal("%PDF-1.4", Read(t.P("ziel/Rechnungen/R-1043.pdf")));
            Assert.Equal("%PDF-1.4 b", Read(t.P("ziel/Rechnungen/2025/R-1100.pdf")));
            Assert.True(Directory.Exists(t.P("ziel/Rechnungen/leer")));
            Assert.False(File.Exists(t.P("ziel/Notiz.txt")));

            // im Unterordner des zip: Alt+F9 nimmt die markierte Datei, ihr Pfad gilt ab dem gezeigten Ordner
            e.Select("Rechnungen");
            Assert.True(await e.Run("nav.open"));
            e.Select("R-1043.pdf");
            e.Left.View.ToggleMark();
            e.Ui.UnpackAnswer = p => p with { TargetDir = t.Dir("ziel2") };
            Assert.True(await e.Run("zip.unpack"));
            Assert.Equal("Rechnungen", e.Ui.UnpackProposals[1].Sources[0].Inner);
            await e.AllJobsDone();
            Assert.Equal(new[] { "R-1043.pdf:8" }, TempTree.Snapshot(t.P("ziel2")));
        }

        /// <summary>Wann Packen und Entpacken nicht gehen – mit Grund (im zip nicht packen, nur zip-Dateien entpacken, Ziel kein zip).</summary>
        [Fact]
        public async Task PackUnpack_Reasons()
        {
            using var t = new TempTree("aitri-unzip-");
            MakeZip(t.P("quelle/Archiv.zip"), ("Notiz.txt", "Hallo"));
            t.File("quelle/Notiz.txt", "kein zip");
            using Env e = await Env.Create(t.P("quelle"), t.P("quelle"));
            e.Select("Notiz.txt");
            Assert.True(e.R.CanExecute("zip.pack", e.C));
            Assert.False(e.R.CanExecute("zip.unpack", e.C));
            Assert.Equal("Nur zip-Dateien lassen sich entpacken – zip-Dateien markieren.", e.R.WhyNot("zip.unpack", e.C));

            e.Select("Archiv.zip");
            Assert.True(await e.Run("nav.open"));
            e.Select("Notiz.txt");
            Assert.Equal("Einträge eines zip lassen sich nicht packen – erst entpacken.", e.R.WhyNot("zip.pack", e.C));
            Assert.True(e.R.CanExecute("zip.unpack", e.C));

            // das andere Panel zeigt das zip: kein Ziel
            e.Ws.ActiveSide = Side.Right;
            e.Select("Notiz.txt");
            Assert.Equal("zip-Archive lassen sich nicht ändern – neu packen (Alt+F5).", e.R.WhyNot("zip.pack", e.C));
            Assert.Equal("zip-Archive lassen sich nicht ändern – neu packen (Alt+F5).", e.R.WhyNot("file.copy", e.C));
        }

        // ---- Sicherheit ----

        /// <summary>Die abgelehnten Namen aus Task 2 (ZipSafetyTests) – alle, die sich als Eintrag anlegen lassen (ein leerer Name nicht).</summary>
        static readonly string[] Malicious =
        [
            "../x", "a/../../x", "a/./b", "a\\..\\x", "/abs", "\\abs", "C:x", "C:/x", "\\\\server\\share\\x", "CON", "con.txt", "a/NUL.txt",
            "Ordner/COM1", "lpt9.log", "a/AUX /x", "a:b", "a<b", "a>b", "a\"b", "a|b", "a?b", "a*b", "a\u0001b", "a\tb", "x.", "x ",
            "Ordner./y", "   ", "/",
        ];

        [Fact]
        public async Task Extract_MaliciousEntries_NotWritten_Reported()
        {
            using var t = new TempTree("aitri-unzip-");
            string zip = t.P("quelle/Boese.zip");
            Directory.CreateDirectory(t.P("quelle"));
            using (var za = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                foreach (string name in Malicious.Prepend("ok.txt"))
                {
                    using var w = new StreamWriter(za.CreateEntry(name).Open());
                    w.Write("x");
                }
            }
            string ziel = t.Dir("aussen/ziel");
            t.File("aussen/vorher.txt", "da");
            // Vergleich der Eltern: außerhalb des Ziels (sein Elternordner „aussen“ und die Wurzel des Tests darüber – dort lägen „../x“ und
            // „a/../../x“) bleibt alles, wie es war; ein absoluter Pfad landete an der Wurzel des Laufwerks
            string[] before = TempTree.Snapshot(t.Root);

            var job = (ZipExtractJob)await Run(new ZipExtractJob(TestPlatform.Windows(), All(zip, ziel), null));

            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Equal(Malicious.OrderBy(x => x, StringComparer.Ordinal), job.Rejected.Select(r => r.Entry).OrderBy(x => x, StringComparer.Ordinal));
            Assert.All(job.Rejected, r => Assert.False(string.IsNullOrEmpty(r.Reason)));
            Assert.Equal(Malicious.Length, job.Issues.Count);
            Assert.All(job.Issues, i => Assert.Contains("nicht entpackt", i.Message, StringComparison.Ordinal));
            Assert.DoesNotContain(job.Issues, i => i.Message.Contains('\u0001') || i.Message.Contains('\t'));   // Steuerzeichen nicht in der Meldung
            Assert.Equal(new[] { "ok.txt:1" }, TempTree.Snapshot(ziel));
            string[] after = TempTree.Snapshot(t.Root).Where(x => !x.StartsWith("aussen\\ziel\\", StringComparison.Ordinal)).ToArray();
            Assert.Equal(before, after);
            Assert.False(File.Exists(Path.Combine(Path.GetPathRoot(ziel) ?? "", "abs")));
            Assert.Empty(TempTree.PartFiles(t.Root));
        }

        [Fact]
        public async Task Extract_Encrypted_Issue()
        {
            using var t = new TempTree("aitri-unzip-");
            string zip = t.File("quelle/Geheim.zip", ZipFixtures.Raw(
                ZipFixtures.Named("frei.txt", Encoding.ASCII),
                ZipFixtures.Named("geheim.txt", Encoding.ASCII, flags: 1)).ToArray());
            string ziel = t.Dir("ziel");

            Job job = await Run(new ZipExtractJob(TestPlatform.Windows(), All(zip, ziel), null));

            Assert.Equal(JobState.DoneWithIssues, job.State);
            JobIssue issue = Assert.Single(job.Issues);
            Assert.Equal("geheim.txt: verschlüsselt – mit einem anderen Programm entpacken", issue.Message);
            Assert.Equal(new[] { "frei.txt:0" }, TempTree.Snapshot(ziel));
        }

        /// <summary>Ein Eintrag, der sich (zip64) auf 20 GB entpackt, gepackt 100 Byte.</summary>
        static byte[] BombZip()
        {
            byte[] extra = ZipFixtures.Extra(0x0001, BitConverter.GetBytes(20L * 1024 * 1024 * 1024));
            return ZipFixtures.Raw(new RawEntry(Encoding.ASCII.GetBytes("riesig.bin"), Method: 8, Size: 0xFFFFFFFF, Packed: 100, Extra: extra)).ToArray();
        }

        /// <summary>Rückfragen ohne Ja/Nein-Frage: es gilt die Vorgabe der Schnittstelle (Nein).</summary>
        sealed class NoQuestions : IJobPrompt
        {
            public Task<ConflictAnswer> AskConflictAsync(Job j, ConflictInfo c) => throw new InvalidOperationException();
            public Task<ErrorAnswer> AskErrorAsync(Job j, ErrorInfo e) => throw new InvalidOperationException(e.Message);
            public Task<bool> AskLowSpaceAsync(Job j, long missingBytes) => throw new InvalidOperationException();
        }

        [Fact]
        public async Task Extract_Bomb_AskedDefaultNo()
        {
            using var t = new TempTree("aitri-unzip-");
            string zip = t.File("quelle/Bombe.zip", BombZip());
            string ziel = t.Dir("ziel");
            var win = TestPlatform.Windows();
            var p = new TestPlatform(new FaultyFileSystem(win.Fs) { FreeSpaceResult = long.MaxValue }, win.Shell);

            var prompt = new ScriptedPrompt().Question(false);
            Job job = await Run(new ZipExtractJob(p, All(zip, ziel), null), prompt);
            Assert.Equal(JobState.Cancelled, job.State);
            JobQuestion q = Assert.Single(prompt.Questions);
            Assert.Equal("Das Archiv entpackt sich auf " + Format.Size(20L * 1024 * 1024 * 1024, System.Globalization.CultureInfo.CurrentCulture)
                + " – mehr als das Hundertfache. Trotzdem entpacken?", q.Message);
            Assert.Equal("_Nicht entpacken", q.No);
            Assert.Empty(TempTree.Snapshot(ziel));

            // wer die Frage nicht stellen kann, antwortet Nein (Vorgabe der Schnittstelle)
            Job quiet = await Run(new ZipExtractJob(p, All(zip, ziel), null), new NoQuestions());
            Assert.Equal(JobState.Cancelled, quiet.State);
            Assert.Empty(TempTree.Snapshot(ziel));

            // ein präpariertes Verzeichnis, dessen Größen zusammen über long.MaxValue gingen: die Summe bleibt dort stehen (statt negativ zu werden
            // und an Bomben- und Platzprüfung vorbeizukommen) – gefragt wird trotzdem
            byte[] huge = ZipFixtures.Extra(0x0001, BitConverter.GetBytes(long.MaxValue - 1000));
            string overflow = t.File("quelle/Ueberlauf.zip", ZipFixtures.Raw(
                new RawEntry(Encoding.ASCII.GetBytes("a.bin"), Method: 8, Size: 0xFFFFFFFF, Packed: 100, Extra: huge),
                new RawEntry(Encoding.ASCII.GetBytes("b.bin"), Method: 8, Size: 0xFFFFFFFF, Packed: 100, Extra: huge)).ToArray());
            var again = new ScriptedPrompt().Question(false);
            Job sum = await Run(new ZipExtractJob(p, All(overflow, ziel), null), again);
            Assert.Equal(JobState.Cancelled, sum.State);
            Assert.Contains(Format.Size(long.MaxValue, System.Globalization.CultureInfo.CurrentCulture), Assert.Single(again.Questions).Message, StringComparison.Ordinal);
            Assert.Empty(TempTree.Snapshot(ziel));
        }

        [Fact]
        public async Task Extract_LowSpace_Asked()
        {
            using var t = new TempTree("aitri-unzip-");
            string zip = MakeZip(t.P("quelle/Archiv.zip"), ("gross.txt", new string('x', 1000)));
            string ziel = t.Dir("ziel");
            var win = TestPlatform.Windows();
            var p = new TestPlatform(new FaultyFileSystem(win.Fs) { FreeSpaceResult = 10 }, win.Shell);

            var no = new ScriptedPrompt().Space(false);
            Job job = await Run(new ZipExtractJob(p, All(zip, ziel), null), no);
            Assert.Equal(JobState.Cancelled, job.State);
            Assert.Equal(990, Assert.Single(no.LowSpace));
            Assert.Empty(TempTree.Snapshot(ziel));

            var yes = new ScriptedPrompt().Space(true);
            Job go = await Run(new ZipExtractJob(p, All(zip, ziel), null), yes);
            Assert.Equal(JobState.Done, go.State);
            Assert.Equal(new[] { "gross.txt:1000" }, TempTree.Snapshot(ziel));
        }

        /// <summary>
        /// Review Focus 5: zwei Einträge gleichen Namens – der zweite trifft auf den ersten und kommt in den Konfliktdialog; Ordner ohne eigenen
        /// Eintrag, in anderer Schreibweise und mit „\“ als Trenner landen im selben Ordner, kein Eintrag verschwindet.
        /// </summary>
        [Fact]
        public async Task Extract_SameNameTwice_SecondIsConflict()
        {
            using var t = new TempTree("aitri-unzip-");
            string zip = MakeZip(t.P("quelle/Doppelt.zip"), ("a.txt", "eins"), ("a.txt", "zwei"));
            string ziel = t.Dir("ziel");
            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.Rename);

            Job job = await Run(new ZipExtractJob(TestPlatform.Windows(), All(zip, ziel), null), prompt);

            Assert.Equal(JobState.Done, job.State);
            ConflictInfo c = Assert.Single(prompt.Conflicts);
            Assert.Equal(Path.Combine(ziel, "a.txt"), c.TargetPath);
            Assert.Equal(Path.Combine(zip, "a.txt"), c.SourcePath);   // der Eintrag im Archiv
            Assert.Equal("eins", Read(Path.Combine(ziel, "a.txt")));
            Assert.Equal("zwei", Read(Path.Combine(ziel, "a (2).txt")));

            string other = t.File("quelle/Fremd.zip", ZipFixtures.Raw(
                ZipFixtures.Named("Belege/2025/a.pdf", Encoding.ASCII),
                ZipFixtures.Named("belege/b.pdf", Encoding.ASCII),
                ZipFixtures.Named("Belege\\c.pdf", Encoding.ASCII)).ToArray());
            string ziel2 = t.Dir("ziel2");
            Job second = await Run(new ZipExtractJob(TestPlatform.Windows(), All(other, ziel2), null));
            Assert.Equal(JobState.Done, second.State);
            Assert.Equal(new[] { "Belege/", "Belege\\2025/", "Belege\\2025\\a.pdf:0", "Belege\\b.pdf:0", "Belege\\c.pdf:0" }, TempTree.Snapshot(ziel2));
        }

        /// <summary>
        /// Ersatz-Papierkorb mit Zurückholen: was hineinkommt, liegt in einem Ordner des Tests; Zurückholen bringt – wie der echte – das älteste
        /// Element dieses Pfads, das nach dem angegebenen Zeitpunkt hineinkam, an seinen Pfad zurück.
        /// </summary>
        static StubShell Bin(string binDir)
        {
            var stored = new List<(string Original, string Stored, DateTime At)>();
            int next = 0;
            int Find(string p, DateTime after) => stored.FindIndex(x => string.Equals(x.Original, p, StringComparison.OrdinalIgnoreCase) && x.At >= after);
            return new StubShell(TestPlatform.Windows().Shell)
            {
                RecycleFunc = ps =>
                {
                    foreach (string p in ps)
                    {
                        Directory.CreateDirectory(binDir);
                        string to = Path.Combine(binDir, (next++).ToString(System.Globalization.CultureInfo.InvariantCulture));
                        if (File.Exists(p)) File.Move(p, to);
                        else Directory.Move(p, to);
                        lock (stored) stored.Add((p, to, DateTime.UtcNow));
                    }
                    return [];
                },
                CanRestoreFunc = (p, after) => { lock (stored) return Find(p, after) >= 0; },
                RestoreFunc = (p, after) =>
                {
                    string to;
                    lock (stored)
                    {
                        int i = Find(p, after);
                        to = stored[i].Stored;
                        stored.RemoveAt(i);
                    }
                    if (File.Exists(to)) File.Move(to, p);
                    else Directory.Move(to, p);
                    return null;
                },
            };
        }

        [Fact]
        public async Task Extract_Undo_RemovesAll_OneAction()
        {
            using var t = new TempTree("aitri-unzip-");
            string zip = MakeZip(t.P("quelle/Archiv.zip"), ("Notiz.txt", "neu"), ("Rechnungen/R-1043.pdf", "%PDF-1.4"),
                ("Rechnungen/2025/R-1100.pdf", "%PDF-1.4 b"), ("Vorhanden/neu.txt", "neu"));
            string ziel = t.Dir("ziel");
            t.File("ziel/Notiz.txt", "alt");
            t.File("ziel/Vorhanden/bleibt.txt", "bleibt");
            string[] before = TempTree.Snapshot(ziel);
            var journal = new UndoJournal(t.Dir("einst"));
            var p = new TestPlatform(TestPlatform.Windows().Fs, Bin(t.P("bin")));

            // die vorhandene Notiz.txt wird überschrieben: die alte kommt in den Papierkorb
            Job job = await Run(new ZipExtractJob(p, All(zip, ziel), journal), new ScriptedPrompt().Conflict(ConflictChoice.Overwrite));
            Assert.Equal(JobState.Done, job.State);
            Assert.Equal("neu", Read(t.P("ziel/Notiz.txt")));
            UndoAction a = Assert.Single(journal.Recent()).Action;
            Assert.Equal("Entpacken nach " + ziel, a.Title);
            string Rel(string s) => s.Length == 0 ? "" : Path.GetRelativePath(t.Root, s);
            Assert.Equal(new[]
            {
                "Copied ziel\\Notiz.txt", "Copied ziel\\Rechnungen\\2025", "Copied ziel\\Rechnungen\\R-1043.pdf", "Copied ziel\\Vorhanden\\neu.txt",
                "Created ziel\\Rechnungen", "Recycled ziel\\Notiz.txt",
            }, a.Steps.Select(s => s.Kind + " " + Rel(s.Kind == UndoStepKind.Recycled ? s.From : s.To)).OrderBy(x => x, StringComparer.Ordinal));

            var undo = new UndoJob(p, journal, a);
            Job undone = await Run(undo);
            Assert.Equal(JobState.Done, undone.State);
            Assert.Equal(before, TempTree.Snapshot(ziel));
            Assert.Equal("alt", Read(t.P("ziel/Notiz.txt")));
        }

        // ---- zip64 ----

        /// <summary>
        /// 70.000 Dateien gepackt (mehr als 65.535 Einträge: zip64), entpackt und gezählt – in Sekunden, nicht Minuten.
        /// </summary>
        [Fact]
        public async Task Extract_Zip64_RoundTrip()
        {
            const int Count = 70_000;
            using var t = new TempTree("aitri-unzip-");
            string dir = t.Dir("quelle/Viele");
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < Count; i++) File.WriteAllBytes(Path.Combine(dir, "e" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".txt"), []);
            string zip = Path.Combine(t.Dir("zip"), "Viele.zip");
            TimeSpan made = sw.Elapsed;
            sw.Restart();
            Job pack = await Run(new ZipPackJob(TestPlatform.Windows(), new PackRequest([dir], t.P("quelle"), zip, ZipCompression.Normal), null));
            Assert.Equal(JobState.Done, pack.State);
            TimeSpan packed = sw.Elapsed;
            List<ZipItem> items = new();
            ZipCatalogInfo info;
            using (FileStream s = File.OpenRead(zip)) info = await ZipCatalog.ReadAsync(s, items.AddRange, Ct);
            Assert.True(info.Zip64);
            Assert.Equal(Count + 1, info.EntryCount);   // samt Ordnereintrag „Viele/“

            sw.Restart();
            string ziel = t.Dir("ziel");
            Job unpack = await Run(new ZipExtractJob(TestPlatform.Windows(), All(zip, ziel), null));
            Assert.Equal(JobState.Done, unpack.State);
            Assert.Equal(Count, Directory.EnumerateFiles(t.P("ziel/Viele")).Count());
            TestContext.Current.TestOutputHelper?.WriteLine($"zip64: angelegt in {made.TotalSeconds:F1} s, gepackt in {packed.TotalSeconds:F1} s, entpackt in {sw.Elapsed.TotalSeconds:F1} s");
        }

        // ---- Umgebung für die Befehle ----

        sealed class Env : IDisposable
        {
            public required Workspace Ws;
            public required CommandRegistry R;
            public required CommandContext C;
            public required FakeUiHost Ui;
            public required AppServices S;
            public PanelTab Left => Ws.Left.Active;
            public Task<bool> Run(string id) => R.ExecuteAsync(id, C);
            public void Select(string name) => Assert.True(Ws.Active.Active.View.TrySelect(name), name);

            public async Task AllJobsDone()
            {
                foreach (Job j in S.Queue!.Jobs.ToArray()) await j.Completion.WaitAsync(Timeout, Ct);
                Assert.All(S.Queue.Jobs, j => Assert.Equal(JobState.Done, j.State));
            }

            /// <summary>Links <paramref name="left"/>, rechts <paramref name="right"/>; Packen, Entpacken und die Dateibefehle registriert.</summary>
            public static async Task<Env> Create(string left, string right)
            {
                var p = TestPlatform.Windows();
                var ws = new Workspace(p, left);
                await ws.Left.Active.NavigateAsync(left);
                await ws.Right.Active.NavigateAsync(right);
                var ui = new FakeUiHost();
                var s = new AppServices
                {
                    Visits = new VisitStore(),
                    Favorites = new Favorites(),
                    Keys = KeyMap.FromTemplate("commander"),
                    Queue = new JobQueue(new ScriptedPrompt(), TimeSpan.FromMilliseconds(100)),
                };
                var r = new CommandRegistry();
                CoreCommands.Register(r);
                FileCommands.Register(r);
                ArchiveCommands.Register(r);
                return new Env { Ws = ws, R = r, Ui = ui, S = s, C = new CommandContext { Ws = ws, Platform = p, Ui = ui, Services = s } };
            }

            public void Dispose()
            {
                foreach (var tab in Ws.Left.Tabs.Concat(Ws.Right.Tabs)) tab.Dispose();
                S.ZipTemp?.Dispose();
            }
        }
    }
}
