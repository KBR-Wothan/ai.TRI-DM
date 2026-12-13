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
    /// Packen (Alt+F5, Konzept 5.1) als Auftrag am echten Dateisystem (Temp-Ordner): Pfade relativ zum Ausgangsordner, Ordner rekursiv, UTF-8-Namen,
    /// Komprimierung, Abbruch ohne Reste, Konflikt am Ziel (Papierkorb ersetzt durch <see cref="StubShell"/>), Rückgängig, Verknüpfungen.
    /// In der Sprach-Sammlung wegen Meldungsvergleichen.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public sealed class ZipPackJobTests
    {
        public ZipPackJobTests() => L.Init("de");

        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        static async Task<Job> Run(Job job, IJobPrompt? prompt = null, JobQueue? queue = null)
        {
            queue ??= new JobQueue(prompt ?? new ScriptedPrompt(), TimeSpan.FromMilliseconds(100));
            queue.Enqueue(job);
            await job.Completion.WaitAsync(Timeout, Ct);
            return job;
        }

        /// <summary>Die Einträge eines zip (Name, gepackt, entpackt, UTF-8-Kennzeichen) aus dem eigenen Zentralverzeichnis-Leser.</summary>
        static async Task<List<ZipItem>> Catalog(string zip)
        {
            var items = new List<ZipItem>();
            using FileStream s = File.OpenRead(zip);
            await ZipCatalog.ReadAsync(s, items.AddRange, Ct);
            return items;
        }

        static string Text(string zip, string entry)
        {
            using ZipArchive za = ZipFile.OpenRead(zip);
            using var r = new StreamReader(za.GetEntry(entry)?.Open() ?? throw new InvalidOperationException(entry), Encoding.UTF8);
            return r.ReadToEnd();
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

        [Fact]
        public async Task Pack_RelativePaths_FoldersRecursive_Utf8Names()
        {
            using var t = new TempTree("aitri-pack-");
            t.File("quelle/Rechnungen/R-1043.pdf", "%PDF-1.4 Rechnung");
            t.File("quelle/Rechnungen/2025/Größe.txt", "Inhalt mit Umlaut");
            t.File("quelle/Notiz.txt", "Notiz");
            t.Dir("quelle/leer");
            t.File("quelle/bleibt.txt", "nicht gewählt");
            string ziel = t.Dir("ziel");
            string zip = Path.Combine(ziel, "Archiv.zip");
            var req = new PackRequest([t.P("quelle/Rechnungen"), t.P("quelle/Notiz.txt"), t.P("quelle/leer")], t.P("quelle"), zip, ZipCompression.Normal);

            Job job = await Run(new ZipPackJob(TestPlatform.Windows(), req, null));

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal("Packen nach " + zip, job.Title);
            List<ZipItem> items = await Catalog(zip);
            Assert.Equal(new[] { "Notiz.txt", "Rechnungen/", "Rechnungen/2025/", "Rechnungen/2025/Größe.txt", "Rechnungen/R-1043.pdf", "leer/" },
                items.Select(i => i.FullName).OrderBy(n => n, StringComparer.Ordinal));
            Assert.True(items.Single(i => i.FullName == "Rechnungen/2025/Größe.txt").Utf8Name);
            Assert.Equal("Inhalt mit Umlaut", Text(zip, "Rechnungen/2025/Größe.txt"));
            Assert.Equal("%PDF-1.4 Rechnung", Text(zip, "Rechnungen/R-1043.pdf"));
            Assert.Empty(TempTree.PartFiles(ziel));
            Assert.Equal(new[] { "Archiv.zip:" + new FileInfo(zip).Length }, TempTree.Snapshot(ziel));
        }

        [Fact]
        public async Task Pack_Compression_NoneStored_FastDeflate()
        {
            using var t = new TempTree("aitri-pack-");
            t.File("quelle/text.txt", new string('a', 200_000));
            string ziel = t.Dir("ziel");
            var sizes = new Dictionary<ZipCompression, (long Size, long Packed)>();
            foreach (ZipCompression c in Enum.GetValues<ZipCompression>())
            {
                string zip = Path.Combine(ziel, c + ".zip");
                Job job = await Run(new ZipPackJob(TestPlatform.Windows(), new PackRequest([t.P("quelle/text.txt")], t.P("quelle"), zip, c), null));
                Assert.Equal(JobState.Done, job.State);
                ZipItem item = Assert.Single(await Catalog(zip));
                sizes[c] = (item.Size, item.PackedSize);
                using ZipArchive za = ZipFile.OpenRead(zip);
                Assert.Equal(200_000, za.Entries[0].Length);
            }
            Assert.Equal(sizes[ZipCompression.None].Size, sizes[ZipCompression.None].Packed);   // gespeichert, nicht gepackt
            Assert.True(sizes[ZipCompression.Fast].Packed < 20_000, "schnell: gepackt");
            Assert.True(sizes[ZipCompression.Normal].Packed < 20_000, "normal: gepackt");
        }

        /// <summary>Abbruch, während die zweite von drei Dateien gelesen wird: weder das Ziel noch eine Teildatei bleibt.</summary>
        [Fact]
        public async Task Pack_Cancel_NoPartLeft()
        {
            using var t = new TempTree("aitri-pack-");
            string[] files = [t.File("quelle/a.txt", "eins"), t.File("quelle/b.txt", "zwei"), t.File("quelle/c.txt", "drei")];
            string ziel = t.Dir("ziel");
            t.File("ziel/vorher.txt", "da");
            string[] before = TempTree.Snapshot(ziel);
            var win = TestPlatform.Windows();
            var fs = new FaultyFileSystem(win.Fs);
            var queue = new JobQueue(new ScriptedPrompt(), TimeSpan.FromMilliseconds(100));
            var job = new ZipPackJob(new TestPlatform(fs, win.Shell), new PackRequest(files, t.P("quelle"), Path.Combine(ziel, "Archiv.zip"), ZipCompression.Normal), null);
            int opened = 0;
            fs.BeforeCall = (method, path) =>
            {
                if (method == nameof(IFileSystem.OpenRead) && Interlocked.Increment(ref opened) == 2) queue.Cancel(job);
            };

            await Run(job, queue: queue);

            Assert.Equal(JobState.Cancelled, job.State);
            Assert.Equal(before, TempTree.Snapshot(ziel));
            Assert.Empty(TempTree.PartFiles(t.Root));
        }

        [Fact]
        public async Task Pack_TargetExists_OverwriteRecyclesOld_RenameFree()
        {
            using var t = new TempTree("aitri-pack-");
            string src = t.File("quelle/neu.txt", "neu");
            string zip = t.File("ziel/Archiv.zip", "altes Archiv");
            var shell = Bin();
            var p = new TestPlatform(TestPlatform.Windows().Fs, shell);

            // Überschreiben: das alte zip kommt in den Papierkorb, das neue bekommt den Namen
            var overwrite = new ScriptedPrompt().Conflict(ConflictChoice.Overwrite);
            Job job = await Run(new ZipPackJob(p, new PackRequest([src], t.P("quelle"), zip, ZipCompression.Normal), null), overwrite);
            Assert.Equal(JobState.Done, job.State);
            ConflictInfo c = Assert.Single(overwrite.Conflicts);
            Assert.Equal(zip, c.TargetPath);
            Assert.Equal(new[] { zip }, Assert.Single(shell.RecycleCalls));
            Assert.Equal("neu", Text(zip, "neu.txt"));

            // Umbenennen: „Archiv (2).zip“, das vorhandene bleibt, wie es ist
            byte[] first = File.ReadAllBytes(zip);
            Job renamed = await Run(new ZipPackJob(p, new PackRequest([src], t.P("quelle"), zip, ZipCompression.Normal), null),
                new ScriptedPrompt().Conflict(ConflictChoice.Rename));
            Assert.Equal(JobState.Done, renamed.State);
            Assert.Equal(first, File.ReadAllBytes(zip));
            Assert.Equal("neu", Text(t.P("ziel/Archiv (2).zip"), "neu.txt"));
            Assert.Single(shell.RecycleCalls);

            // Überspringen: nichts gepackt, nichts angefasst
            string[] before = TempTree.Snapshot(t.P("ziel"));
            Job skipped = await Run(new ZipPackJob(p, new PackRequest([src], t.P("quelle"), zip, ZipCompression.Normal), null),
                new ScriptedPrompt().Conflict(ConflictChoice.Skip));
            Assert.Equal(JobState.Cancelled, skipped.State);
            Assert.Equal(before, TempTree.Snapshot(t.P("ziel")));
            Assert.Empty(TempTree.PartFiles(t.Root));
        }

        /// <summary>
        /// Ziel ohne Papierkorb: Überschreiben ersetzt beim Umbenennen in einem Schritt – nie erst löschen. Scheitert das Umbenennen und der Nutzer
        /// überspringt, ist das alte zip noch da (und keine Teildatei).
        /// </summary>
        [Fact]
        public async Task Pack_NoRecycleBin_RenameFails_OldKept()
        {
            using var t = new TempTree("aitri-pack-");
            string src = t.File("quelle/neu.txt", "neu");
            string zip = t.File("ziel/Archiv.zip", "altes Archiv");
            var win = TestPlatform.Windows();
            var shell = new StubShell(win.Shell) { CanRecycleFunc = _ => false };
            var failing = new FaultyFileSystem(win.Fs).FailAt(nameof(IFileSystem.Rename), 1, FsError.AccessDenied);

            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.Overwrite).Error(ErrorAnswer.Skip);
            Job job = await Run(new ZipPackJob(new TestPlatform(failing, shell), new PackRequest([src], t.P("quelle"), zip, ZipCompression.Normal), null), prompt);
            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Single(prompt.Errors);
            Assert.Equal("altes Archiv", File.ReadAllText(zip));
            Assert.Empty(TempTree.PartFiles(t.Root));
            Assert.Empty(shell.RecycleCalls);

            // ohne Fehler: das Umbenennen ersetzt das alte zip in einem Schritt
            var fs = new FaultyFileSystem(win.Fs);
            Job ok = await Run(new ZipPackJob(new TestPlatform(fs, shell), new PackRequest([src], t.P("quelle"), zip, ZipCompression.Normal), null),
                new ScriptedPrompt().Conflict(ConflictChoice.Overwrite));
            Assert.Equal(JobState.Done, ok.State);
            Assert.True(Assert.Single(fs.Renames).Replace);
            Assert.Equal("neu", Text(zip, "neu.txt"));
        }

        [Fact]
        public async Task Pack_Undo_ZipToRecycleBin()
        {
            using var t = new TempTree("aitri-pack-");
            string src = t.File("quelle/Notiz.txt", "Notiz");
            t.Dir("ziel");
            string zip = t.P("ziel/Archiv.zip");
            var journal = new UndoJournal(t.Dir("einst"));
            var shell = Bin();
            var p = new TestPlatform(TestPlatform.Windows().Fs, shell);

            Job job = await Run(new ZipPackJob(p, new PackRequest([src], t.P("quelle"), zip, ZipCompression.Normal), journal));
            Assert.Equal(JobState.Done, job.State);
            UndoAction a = Assert.Single(journal.Recent()).Action;
            Assert.Equal("Packen nach " + zip, a.Title);
            UndoStep step = Assert.Single(a.Steps);
            Assert.Equal((UndoStepKind.Created, zip), (step.Kind, step.To));

            Job undo = await Run(new UndoJob(p, journal, a));
            Assert.Equal(JobState.Done, undo.State);
            Assert.False(File.Exists(zip));
            Assert.Equal(new[] { zip }, Assert.Single(shell.RecycleCalls));
            Assert.True(File.Exists(src));   // die Quelle bleibt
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

        [Fact]
        public async Task Pack_SkipsLinks()
        {
            using var t = new TempTree("aitri-pack-");
            t.File("quelle/Ordner/a.txt", "a");
            t.File("woanders/geheim.txt", "nicht mitpacken");
            string link = t.P("quelle/Ordner/Verweis");
            Junction(link, t.P("woanders"));
            string zip = Path.Combine(t.Dir("ziel"), "Archiv.zip");

            Job job = await Run(new ZipPackJob(TestPlatform.Windows(), new PackRequest([t.P("quelle/Ordner")], t.P("quelle"), zip, ZipCompression.Normal), null));

            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Equal(new[] { "Ordner/", "Ordner/a.txt" }, (await Catalog(zip)).Select(i => i.FullName).OrderBy(n => n, StringComparer.Ordinal));
            JobIssue issue = Assert.Single(job.Issues);
            Assert.Equal(link, issue.Path);
            Assert.Equal("Verknüpfung wird nicht gepackt", issue.Message);
            Assert.True(File.Exists(t.P("woanders/geheim.txt")));
        }
    }
}
