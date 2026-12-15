using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Prüfsummen erstellen und prüfen (Konzept 5.3) als Aufträge der Warteschlange am echten Dateisystem (Temp-Ordner): genaue Bytes der
    /// Ausgabe, je Datei, Papierkorb und Rückgängig beim Ersetzen, Fortschritt und Abbruch, die Zähler beim Prüfen und die Sicherheit
    /// (nie außerhalb des Ordners der Prüfsummendatei lesen). In der Sprach-Sammlung wegen Textvergleichen.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public sealed class ChecksumJobTests
    {
        public ChecksumJobTests() => L.Init("de");

        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        const string Sha256Abc = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

        static async Task<Job> Run(Job job, IJobPrompt? prompt = null, JobQueue? queue = null)
        {
            queue ??= new JobQueue(prompt ?? new ScriptedPrompt(), TimeSpan.FromMilliseconds(100));
            queue.Enqueue(job);
            await job.Completion.WaitAsync(Timeout, Ct);
            return job;
        }

        /// <summary>Ersatz-Papierkorb: was hineinkommt, wird gelöscht (und vermerkt).</summary>
        static StubShell Bin() => new(TestPlatform.Windows().Shell)
        {
            RecycleFunc = ps =>
            {
                foreach (string p in ps)
                {
                    if (File.Exists(p)) File.Delete(p);
                    else if (Directory.Exists(p)) Directory.Delete(p, recursive: true);
                }
                return [];
            },
        };

        static string Hex(string content, HashAlgorithmName? a = null) => Hex(Encoding.UTF8.GetBytes(content), a);

        static string Hex(byte[] data, HashAlgorithmName? a = null)
            => Convert.ToHexString(a == HashAlgorithmName.MD5 ? MD5.HashData(data) : a == HashAlgorithmName.SHA1 ? SHA1.HashData(data) : SHA256.HashData(data)).ToLowerInvariant();

        static ChecksumRequest Req(TempTree t, string baseRel, string[] sources, HashKind kind = HashKind.Sha256, bool perFile = false)
            => new(t.P(baseRel), sources.Select(t.P).ToList(), kind, perFile);

        static string[] Names(string dir, string pattern = "*") => Directory.EnumerateFiles(dir, pattern, SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/')).OrderBy(n => n, StringComparer.Ordinal).ToArray();

        // ---- Erstellen ----

        /// <summary>Die Datei-Bytes exakt: sortiert nach Pfad (Ordinal), UTF-8 ohne BOM, LF, "/" als Trenner, Name = Ordnername + Endung im Ordner.</summary>
        [Fact]
        public async Task Create_Common_SortedUtf8NoBomLf_Bytes()
        {
            using var t = new TempTree("aitri-sum-");
            t.File("Musterstadt/Notiz.txt", "Notiz");
            t.File("Musterstadt/Rechnungen/R-1043.pdf", "abc");
            t.File("Musterstadt/Rechnungen/R-1100.pdf", "zwei");
            t.File("Musterstadt/Größe.txt", "gross");
            t.File("Musterstadt/abc.txt", "abc");
            t.File("Musterstadt/nicht-gewaehlt.txt", "x");

            var job = new ChecksumCreateJob(TestPlatform.Windows(),
                Req(t, "Musterstadt", ["Musterstadt/Notiz.txt", "Musterstadt/Rechnungen", "Musterstadt/Größe.txt", "Musterstadt/abc.txt"]), null);
            await Run(job);

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal("Prüfsummen erstellen (5 Dateien)", job.Title);
            string expected = string.Join("", new[]
            {
                Hex("gross") + "  Größe.txt\n",
                Hex("Notiz") + "  Notiz.txt\n",
                Hex("abc") + "  Rechnungen/R-1043.pdf\n",
                Hex("zwei") + "  Rechnungen/R-1100.pdf\n",
                Hex("abc") + "  abc.txt\n",
            });
            byte[] actual = File.ReadAllBytes(t.P("Musterstadt/Musterstadt.sha256"));
            Assert.Equal(Encoding.UTF8.GetBytes(expected), actual);
            Assert.NotEqual(0xEF, actual[0]);          // kein BOM
            Assert.DoesNotContain((byte)'\r', actual);  // nur LF
            Assert.Equal(Sha256Abc, Hex("abc"));
            Assert.Empty(TempTree.PartFiles(t.Root));
            Assert.Equal(7, Names(t.P("Musterstadt")).Length);   // sechs Dateien und die Prüfsummendatei
        }

        [Fact]
        public async Task Create_PerFile_NextToEach()
        {
            using var t = new TempTree("aitri-sum-");
            t.File("Musterstadt/Notiz.txt", "Notiz");
            t.File("Musterstadt/Rechnungen/R-1043.pdf", "abc");
            t.File("Musterstadt/Rechnungen/2025/R 1100.pdf", "zwei");
            var job = new ChecksumCreateJob(TestPlatform.Windows(), Req(t, "Musterstadt", ["Musterstadt/Notiz.txt", "Musterstadt/Rechnungen"], HashKind.Md5, perFile: true), null);

            await Run(job);

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(new[]
            {
                "Notiz.txt", "Notiz.txt.md5", "Rechnungen/2025/R 1100.pdf", "Rechnungen/2025/R 1100.pdf.md5", "Rechnungen/R-1043.pdf", "Rechnungen/R-1043.pdf.md5",
            }, Names(t.P("Musterstadt")));
            Assert.Equal(Encoding.UTF8.GetBytes(Hex("Notiz", HashAlgorithmName.MD5) + "  Notiz.txt\n"), File.ReadAllBytes(t.P("Musterstadt/Notiz.txt.md5")));
            Assert.Equal(Encoding.UTF8.GetBytes("900150983cd24fb0d6963f7d28e17f72  R-1043.pdf\n"), File.ReadAllBytes(t.P("Musterstadt/Rechnungen/R-1043.pdf.md5")));
            Assert.Equal(Encoding.UTF8.GetBytes(Hex("zwei", HashAlgorithmName.MD5) + "  R 1100.pdf\n"), File.ReadAllBytes(t.P("Musterstadt/Rechnungen/2025/R 1100.pdf.md5")));
        }

        /// <summary>Die Prüfsummendatei selbst wird nie mitgerechnet – auch wenn sie unter den Quellen steht; ein Ordner wird rekursiv gelesen.</summary>
        [Fact]
        public async Task Create_FolderRecursive_ExcludesOwnFile()
        {
            using var t = new TempTree("aitri-sum-");
            t.File("Musterstadt/Musterstadt.sha256", "alte Fassung\n");
            t.File("Musterstadt/Notiz.txt", "Notiz");
            t.File("Musterstadt/Rechnungen/R-1043.pdf", "abc");
            var prompt = new ScriptedPrompt().Question(true);
            var job = new ChecksumCreateJob(new TestPlatform(TestPlatform.Windows().Fs, Bin()),
                Req(t, "Musterstadt", ["Musterstadt/Musterstadt.sha256", "Musterstadt/Notiz.txt", "Musterstadt/Rechnungen"]), null);

            await Run(job, prompt);

            Assert.Equal(JobState.Done, job.State);
            Assert.Single(prompt.Questions);
            Assert.Equal(Hex("Notiz") + "  Notiz.txt\n" + Hex("abc") + "  Rechnungen/R-1043.pdf\n", File.ReadAllText(t.P("Musterstadt/Musterstadt.sha256")));
        }

        /// <summary>Ziel vorhanden: Rückfrage „ersetzen?“, die alte Datei kommt in den Papierkorb (Recycled), die neue ist Created – eine Aktion.</summary>
        [Fact]
        public async Task Create_TargetExists_Asks_OldRecycled_Undo()
        {
            using var t = new TempTree("aitri-sum-");
            t.File("Musterstadt/Notiz.txt", "Notiz");
            string target = t.File("Musterstadt/Musterstadt.sha256", "alte Fassung\n");
            var journal = new UndoJournal(t.Dir("einst"));
            var shell = Bin();
            var prompt = new ScriptedPrompt().Question(true);
            var job = new ChecksumCreateJob(new TestPlatform(TestPlatform.Windows().Fs, shell), Req(t, "Musterstadt", ["Musterstadt/Notiz.txt"]), journal);

            await Run(job, prompt);

            Assert.Equal(JobState.Done, job.State);
            Assert.Single(prompt.Questions);
            Assert.Equal(new[] { target }, Assert.Single(shell.RecycleCalls));
            Assert.Equal(Hex("Notiz") + "  Notiz.txt\n", File.ReadAllText(target));
            UndoAction a = Assert.Single(journal.Recent()).Action;
            Assert.Equal(job.Title, a.Title);
            Assert.Equal(new[] { UndoStepKind.Recycled, UndoStepKind.Created }, a.Steps.Select(s => s.Kind));
            Assert.Equal(target, a.Steps[0].From);   // die alte Datei kam in den Papierkorb
            Assert.Equal(target, a.Steps[1].To);     // die neue wurde angelegt
            Assert.Empty(TempTree.PartFiles(t.Root));
        }

        [Fact]
        public async Task Create_TargetExists_Declined_NothingChanged()
        {
            using var t = new TempTree("aitri-sum-");
            t.File("Musterstadt/Notiz.txt", "Notiz");
            string target = t.File("Musterstadt/Musterstadt.sha256", "alte Fassung\n");
            var shell = Bin();
            var journal = new UndoJournal(t.Dir("einst"));
            string[] before = Names(t.P("Musterstadt"));
            var prompt = new ScriptedPrompt().Question(false);
            var job = new ChecksumCreateJob(new TestPlatform(TestPlatform.Windows().Fs, shell), Req(t, "Musterstadt", ["Musterstadt/Notiz.txt"]), journal);

            await Run(job, prompt);

            Assert.Equal(JobState.Cancelled, job.State);
            Assert.Equal("alte Fassung\n", File.ReadAllText(target));
            Assert.Empty(shell.RecycleCalls);
            Assert.Empty(journal.Recent());
            Assert.Equal(before, Names(t.P("Musterstadt")));
        }

        /// <summary>Ohne Papierkorb wird nie erst gelöscht: die neue Datei ersetzt die alte beim Umbenennen in einem Schritt (Hinweis im Rückgängig-Titel).</summary>
        [Fact]
        public async Task Create_TargetExists_NoRecycleBin_ReplacedInOneRename()
        {
            using var t = new TempTree("aitri-sum-");
            t.File("Musterstadt/Notiz.txt", "Notiz");
            string target = t.File("Musterstadt/Musterstadt.sha256", "alte Fassung\n");
            var win = TestPlatform.Windows();
            var shell = new StubShell(win.Shell) { CanRecycleFunc = _ => false };
            var fs = new FaultyFileSystem(win.Fs);
            var job = new ChecksumCreateJob(new TestPlatform(fs, shell), Req(t, "Musterstadt", ["Musterstadt/Notiz.txt"]), null);

            await Run(job, new ScriptedPrompt().Question(true));

            Assert.Equal(JobState.Done, job.State);
            Assert.Empty(shell.RecycleCalls);
            Assert.True(Assert.Single(fs.Renames).Replace);
            Assert.Equal(Hex("Notiz") + "  Notiz.txt\n", File.ReadAllText(target));
        }

        /// <summary>Fortschritt in Bytes und Dateien; Abbruch mitten im Lauf hinterlässt nichts (weder Ziel noch Teildatei).</summary>
        [Fact]
        public async Task Create_Progress_Bytes_Cancel()
        {
            using var t = new TempTree("aitri-sum-");
            byte[] big = TempTree.Random(1_500_000, 3);
            t.File("Musterstadt/a.bin", big);
            t.File("Musterstadt/b.bin", big);
            t.File("Musterstadt/c.bin", big);
            string[] all = ["Musterstadt/a.bin", "Musterstadt/b.bin", "Musterstadt/c.bin"];

            var done = new ChecksumCreateJob(TestPlatform.Windows(), Req(t, "Musterstadt", all), null);
            await Run(done);
            Assert.Equal(JobState.Done, done.State);
            JobProgress p = done.Progress;
            Assert.Equal((4_500_000L, 4_500_000L, 3, 3), (p.BytesTotal, p.BytesDone, p.FilesTotal, p.FilesDone));
            Assert.Equal(Hex(big) + "  a.bin\n" + Hex(big) + "  b.bin\n" + Hex(big) + "  c.bin\n", File.ReadAllText(t.P("Musterstadt/Musterstadt.sha256")));
            File.Delete(t.P("Musterstadt/Musterstadt.sha256"));
            string[] before = TempTree.Snapshot(t.Root);

            var win = TestPlatform.Windows();
            var fs = new FaultyFileSystem(win.Fs);
            var queue = new JobQueue(new ScriptedPrompt(), TimeSpan.FromMilliseconds(100));
            var cancelled = new ChecksumCreateJob(new TestPlatform(fs, win.Shell), Req(t, "Musterstadt", all), null);
            int opened = 0;
            fs.BeforeCall = (method, _) =>
            {
                if (method == nameof(IFileSystem.OpenRead) && Interlocked.Increment(ref opened) == 2) queue.Cancel(cancelled);
            };
            await Run(cancelled, queue: queue);

            Assert.Equal(JobState.Cancelled, cancelled.State);
            Assert.Equal(before, TempTree.Snapshot(t.Root));
            Assert.Empty(TempTree.PartFiles(t.Root));
        }

        // ---- Prüfen ----

        [Fact]
        public async Task Verify_OkMismatchMissingUnreadable_Counts()
        {
            using var t = new TempTree("aitri-sum-");
            t.File("pruef/a.txt", "abc");
            t.File("pruef/b.txt", "inhalt");
            t.Dir("pruef/d");
            string locked = t.File("pruef/e.txt", "gesperrt");
            string sums = t.File("pruef/Musterstadt.sha256", string.Join("\n", Sha256Abc + "  a.txt", Hex("anderer") + "  b.txt", Sha256Abc + "  c.txt",
                Sha256Abc + "  d", Sha256Abc + "  e.txt", "kaputte Zeile", ""));

            ChecksumVerifyJob job;
            using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                job = new ChecksumVerifyJob(TestPlatform.Windows(), sums);
                await Run(job);
            }

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal("Prüfsummen prüfen: Musterstadt.sha256", job.Title);
            IReadOnlyList<ChecksumResult> r = job.Results;
            Assert.Equal(6, r.Count);
            int Count(ChecksumState s) => r.Count(x => x.State == s);
            Assert.Equal((1, 1, 1, 3), (Count(ChecksumState.Ok), Count(ChecksumState.Mismatch), Count(ChecksumState.Missing), Count(ChecksumState.Unreadable)));
            Assert.Equal(ChecksumState.Ok, r.Single(x => x.Path == "a.txt").State);
            Assert.Equal(ChecksumState.Mismatch, r.Single(x => x.Path == "b.txt").State);
            Assert.Equal(ChecksumState.Missing, r.Single(x => x.Path == "c.txt").State);
            Assert.Equal(ChecksumState.Unreadable, r.Single(x => x.Path == "d").State);
            Assert.Equal(ChecksumState.Unreadable, r.Single(x => x.Path == "e.txt").State);
            ChecksumResult bad = r.Single(x => x.Path == "Zeile 6");
            Assert.Equal((ChecksumState.Unreadable, "Zeile nicht lesbar"), (bad.State, bad.Detail));
            Assert.All(r.Where(x => x.State == ChecksumState.Unreadable), x => Assert.False(string.IsNullOrEmpty(x.Detail)));
        }

        /// <summary>Die Art folgt der Endung der Prüfsummendatei; Dateien anderer Werkzeuge (UTF-16 mit BOM, CRLF, Leerzeichen im Namen) werden richtig gelesen.</summary>
        [Fact]
        public async Task Verify_ForeignFile_Utf16Md5_SpacesInName()
        {
            using var t = new TempTree("aitri-sum-");
            t.File("Musterstadt/Rechnungen/R 1043.pdf", "abc");
            string text = "# Liste\r\n\r\n" + "900150983CD24FB0D6963F7D28E17F72 *Rechnungen\\R 1043.pdf\r\n";
            string sums = t.File("Musterstadt/liste.md5", [.. new byte[] { 0xFF, 0xFE }, .. Encoding.Unicode.GetBytes(text)]);
            var job = new ChecksumVerifyJob(TestPlatform.Windows(), sums);

            await Run(job);

            Assert.Equal(JobState.Done, job.State);
            ChecksumResult r = Assert.Single(job.Results);
            Assert.Equal(("Rechnungen/R 1043.pdf", ChecksumState.Ok), (r.Path, r.State));
        }

        [Fact]
        public async Task Verify_UnknownKind_FailsWithIssue_ReadsNothing()
        {
            using var t = new TempTree("aitri-sum-");
            t.File("Musterstadt/a.txt", "abc");
            string sums = t.File("Musterstadt/NOTIZ.txt", "Das ist eine Notiz, keine Prüfsumme.\n");
            var job = new ChecksumVerifyJob(TestPlatform.Windows(), sums);

            await Run(job);

            Assert.Equal(JobState.Failed, job.State);
            Assert.Single(job.Issues);
            Assert.Empty(job.Results);
        }

        /// <summary>
        /// Nie außerhalb des Ordners der Prüfsummendatei lesen: „..“, absolute Pfade (auch mit Laufwerk und UNC), Pfade mit „...“ und eine Verzweigung,
        /// die hinausführt, ergeben „Pfad außerhalb“ bzw. werden nicht gelesen – das Dateisystem sieht keinen einzigen Zugriff außerhalb.
        /// </summary>
        [Fact]
        public async Task Verify_PathOutside_NeverRead()
        {
            using var t = new TempTree("aitri-sum-");
            string secret = t.File("geheim.txt", "geheim");
            t.File("sub/ok.txt", "abc");
            t.File("anderes/g.txt", "g");
            Junction(t.P("sub/Verweis"), t.P("anderes"));
            string h = Hex("geheim");
            string[] outside =
            [
                "../geheim.txt", @"..\andere.txt", secret, "/geheim.txt", "C:/Windows/win.ini", @"\\server\share\x.txt", "a/../../geheim.txt", ".../geheim.txt", "sub/../../geheim.txt",
            ];
            string sums = t.File("sub/sums.sha256", string.Join("\n", outside.Select(o => h + "  " + o).Append(Sha256Abc + "  ok.txt").Append(Hex("g") + "  Verweis/g.txt")) + "\n");
            string sub = t.P("sub");
            var win = TestPlatform.Windows();
            var fs = new FaultyFileSystem(win.Fs);
            var calls = new List<(string Method, string Path)>();
            fs.BeforeCall = (m, p) => { lock (calls) calls.Add((m, p)); };
            var job = new ChecksumVerifyJob(new TestPlatform(fs, win.Shell), sums);

            await Run(job);

            Assert.Equal(JobState.Done, job.State);
            IReadOnlyList<ChecksumResult> r = job.Results;
            Assert.Equal(outside.Length + 2, r.Count);
            foreach (string o in outside)
            {
                ChecksumResult x = r.Single(y => y.Path == o.Replace('\\', '/'));
                Assert.Equal((ChecksumState.Unreadable, "Pfad außerhalb"), (x.State, x.Detail));
            }
            Assert.Equal(ChecksumState.Ok, r.Single(x => x.Path == "ok.txt").State);
            Assert.Equal(ChecksumState.Unreadable, r.Single(x => x.Path == "Verweis/g.txt").State);   // die Verzweigung führt hinaus: nicht gelesen
            lock (calls)
            {
                Assert.All(calls, c => Assert.True(FsPath.IsSameOrInside(sub, c.Path, fs.NameComparer), c.Method + " " + c.Path));
                Assert.DoesNotContain(calls, c => c.Method == nameof(IFileSystem.OpenRead) && !c.Path.EndsWith("ok.txt", StringComparison.Ordinal)
                    && !c.Path.EndsWith("sums.sha256", StringComparison.Ordinal));
                Assert.DoesNotContain(calls, c => c.Method == nameof(IFileSystem.Enumerate));
            }
        }

        /// <summary>Jeder feindliche Pfad: nie gelesen (Zerlegung lehnt ab), Zustand Unreadable.</summary>
        [Theory]
        [InlineData("a:b")]
        [InlineData("a.txt:strom")]
        [InlineData("C:x")]
        [InlineData("C:/x")]
        [InlineData(@"\\?\C:\x")]
        [InlineData("//?/C:/x")]
        [InlineData("/x")]
        [InlineData("..")]
        [InlineData("a/../b")]
        [InlineData("name.")]
        [InlineData("dir /x.txt")]
        [InlineData("a/name /x")]
        [InlineData("a/NUL")]
        [InlineData("a/con.txt")]
        [InlineData("")]
        public void SplitInside_HostilePaths_Rejected(string path)
        {
            string? why = ChecksumVerifyJob.SplitInside(path, TestPlatform.Windows().Fs, out var parts);
            Assert.False(string.IsNullOrEmpty(why), path);
        }

        [Theory]
        [InlineData("a.txt", 1)]
        [InlineData("a/./b//c.txt", 3)]
        [InlineData("R 1043 (final).pdf", 1)]
        public void SplitInside_NormalPaths_Accepted(string path, int count)
        {
            Assert.Null(ChecksumVerifyJob.SplitInside(path, TestPlatform.Windows().Fs, out var parts));
            Assert.Equal(count, parts.Count);
        }

        /// <summary>Zu große Prüfsummendatei: Auftrag scheitert, nichts wird gelesen oder gesammelt; eine Flut unlesbarer Zeilen bleibt klein.</summary>
        [Fact]
        public async Task Verify_OversizeFile_Fails_BadLineFlood_Summarised()
        {
            using var t = new TempTree("aitri-sum-");
            t.File("Musterstadt/a.txt", "abc");
            string big = t.File("Musterstadt/gross.sha256", new byte[16 * 1024 * 1024 + 1]);
            var job = new ChecksumVerifyJob(TestPlatform.Windows(), big);
            await Run(job);
            Assert.Equal(JobState.Failed, job.State);
            Assert.Empty(job.Results);

            string flood = t.File("Musterstadt/flut.sha256", Sha256Abc + "  a.txt\n" + string.Concat(Enumerable.Repeat("x\n", 5000)));
            var floodJob = new ChecksumVerifyJob(TestPlatform.Windows(), flood);
            await Run(floodJob);
            Assert.Equal(JobState.Done, floodJob.State);
            Assert.Equal(1 + 100 + 1, floodJob.Results.Count);
            Assert.Equal("… und 4900 weitere unlesbare Zeilen", floodJob.Results[^1].Detail);
        }

        [Fact]
        public async Task Verify_ToText()
        {
            using var t = new TempTree("aitri-sum-");
            t.File("pruef/a.txt", "abc");
            t.File("pruef/b.txt", "inhalt");
            string sums = t.File("pruef/Musterstadt.sha256", Sha256Abc + "  a.txt\n" + Hex("anderer") + "  b.txt\n" + Sha256Abc + "  c.txt\n");
            var job = new ChecksumVerifyJob(TestPlatform.Windows(), sums);

            await Run(job);

            string expected = "Prüfsummen prüfen: Musterstadt.sha256\n"
                + "OK: 1 · Abweichend: 1 · Fehlt: 1 · Nicht lesbar: 0\n"
                + "\n"
                + "Abweichend\tb.txt\tberechnet: " + Hex("inhalt") + "\n"
                + "Fehlt\tc.txt\n"
                + "OK\ta.txt\n";
            Assert.Equal(expected, job.ToText());
        }

        /// <summary>
        /// Eine lange Liste, am Anfang reines ASCII (über 64 KB), weiter hinten eine Zeile in Windows-1252: die Kodierung wird über die ganze
        /// Datei erkannt – „ä.txt“ wird gefunden und geprüft, nicht als „Fehlt“ mit Ersatzzeichen gemeldet.
        /// </summary>
        [Fact]
        public async Task Verify_LongAsciiThen1252_UmlautNameDecoded()
        {
            using var t = new TempTree("aitri-sum-");
            t.File("pruef/a.txt", "abc");
            t.File("pruef/ä.txt", "abc");
            var body = new StringBuilder();
            while (body.Length < 70 * 1024) body.Append(Sha256Abc).Append("  a.txt\n");
            byte[] ascii = Encoding.ASCII.GetBytes(body.ToString());
            byte[] last = Encoding.Latin1.GetBytes(Sha256Abc + "  ä.txt\n");   // „ä“ = E4 wie in Windows-1252
            string sums = t.File("pruef/liste.sha256", [.. ascii, .. last]);

            Assert.EndsWith("ä.txt\n", ChecksumFormat.Decode(File.ReadAllBytes(sums)), StringComparison.Ordinal);
            var job = new ChecksumVerifyJob(TestPlatform.Windows(), sums);
            await Run(job);

            Assert.Equal(JobState.Done, job.State);
            ChecksumResult r = job.Results.Single(x => x.Path != "a.txt");
            Assert.Equal(("ä.txt", ChecksumState.Ok), (r.Path, r.State));
        }

        /// <summary>
        /// Mehr unlesbare Zeilen, als einzeln gezeigt werden: die Sammelzeile „… und N weitere unlesbare Zeilen“ zählt im Zähler und im Export
        /// mit N, nicht mit 1.
        /// </summary>
        [Fact]
        public async Task Verify_ManyBadLines_CounterCountsEveryLine()
        {
            using var t = new TempTree("aitri-sum-");
            t.File("pruef/a.txt", "abc");
            string sums = t.File("pruef/flut.sha256", Sha256Abc + "  a.txt\n" + string.Concat(Enumerable.Repeat("x\n", 150)));
            var job = new ChecksumVerifyJob(TestPlatform.Windows(), sums);
            await Run(job);

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(1 + ChecksumFormat.MaxReportedBadLines + 1, job.Results.Count);   // gezeigt bleiben 100 Zeilen und die Sammelzeile
            Assert.Equal("OK: 1 · Abweichend: 0 · Fehlt: 0 · Nicht lesbar: 150", ChecksumVerifyJob.CountsText(job.Results.ToList()));
            Assert.Contains("\nOK: 1 · Abweichend: 0 · Fehlt: 0 · Nicht lesbar: 150\n", job.ToText(), StringComparison.Ordinal);
        }

        /// <summary>Ordnerverzweigung (Junction) – geht ohne Administratorrechte.</summary>
        static void Junction(string link, string target)
        {
            var psi = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("cmd.exe");
            string output = proc.StandardOutput.ReadToEnd() + proc.StandardError.ReadToEnd();
            proc.WaitForExit();
            Assert.True(proc.ExitCode == 0 && Directory.Exists(link), "mklink /J fehlgeschlagen: " + output);
        }
    }
}
