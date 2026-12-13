using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Platform.Windows;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Kopieren am echten Dateisystem (Temp-Ordner, <see cref="WinFileSystem"/>); Fehler über <see cref="FaultyFileSystem"/>.
    /// In der Sprach-Sammlung, weil einige Tests übersetzte Meldungen vergleichen.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class CopyJobTests
    {
        public CopyJobTests() => L.Init("de");   // Sprache selbst setzen: die Reihenfolge der Klassen in der Sammlung ist nicht fest

        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
        static readonly DateTime T0 = new(2021, 3, 4, 5, 6, 8, DateTimeKind.Utc);

        static CopyRequest Req(IEnumerable<string> sources, string target, bool verify = false, bool onlyNewer = false)
            => new(sources.ToList(), target, new CopyDefaults { Verify = verify, OnlyNewer = onlyNewer }, Move: false, StartNow: false);

        static async Task<Job> Run(Job job, IJobPrompt prompt, JobQueue? queue = null)
        {
            queue ??= new JobQueue(prompt, TimeSpan.FromMilliseconds(100));
            queue.Enqueue(job);
            await job.Completion.WaitAsync(Timeout, TestContext.Current.CancellationToken);
            return job;
        }

        static (FaultyFileSystem fs, IPlatform p) Faulty()
        {
            var win = TestPlatform.Windows();
            var fs = new FaultyFileSystem(win.Fs);
            return (fs, new TestPlatform(fs, win.Shell));
        }

        static string Text(string path) => File.ReadAllText(path);

        // ---------- Grundfall ----------

        [Fact]
        public async Task Copy_FolderTree_AllFilesAndTimes()
        {
            using var t = new TempTree();
            string baum = t.Dir("quelle/Baum");
            var files = new Dictionary<string, byte[]>
            {
                ["Baum/a.txt"] = "alpha"u8.ToArray(),
                ["Baum/sub/gross.bin"] = TempTree.Random(2_500_000, 1),     // mehrere Puffer zu 1 MiB
                ["Baum/sub/tief/c.txt"] = "gamma"u8.ToArray(),
                ["Baum/versteckt.txt"] = "h"u8.ToArray(),
                ["Baum/nurlesen.txt"] = "r"u8.ToArray(),
                ["einzeln.txt"] = "einzeln"u8.ToArray(),
            };
            int i = 0;
            foreach (var kv in files)
            {
                string p = t.File("quelle/" + kv.Key, kv.Value);
                File.SetCreationTimeUtc(p, T0.AddDays(-10 - i));
                File.SetLastWriteTimeUtc(p, T0.AddHours(i++));
            }
            File.SetAttributes(t.P("quelle/Baum/versteckt.txt"), FileAttributes.Hidden);
            File.SetAttributes(t.P("quelle/Baum/nurlesen.txt"), FileAttributes.ReadOnly);
            t.Dir("quelle/Baum/leer");
            foreach (string d in new[] { "quelle/Baum/sub/tief", "quelle/Baum/sub", "quelle/Baum/leer", "quelle/Baum" })
            {
                Directory.SetCreationTimeUtc(t.P(d), T0.AddDays(-30));
                Directory.SetLastWriteTimeUtc(t.P(d), T0.AddDays(-20));
            }
            string ziel = t.Dir("ziel");

            var job = await Run(new CopyJob(TestPlatform.Windows(), Req([baum, t.P("quelle/einzeln.txt")], ziel)), new ScriptedPrompt());

            Assert.Equal(JobState.Done, job.State);
            Assert.Empty(job.Issues);
            foreach (var kv in files)
            {
                string s = t.P("quelle/" + kv.Key), d = t.P("ziel/" + kv.Key);
                Assert.Equal(kv.Value, File.ReadAllBytes(d));
                Assert.Equal(File.GetLastWriteTimeUtc(s), File.GetLastWriteTimeUtc(d));
                Assert.Equal(File.GetCreationTimeUtc(s), File.GetCreationTimeUtc(d));
                // das Archiv-Bit setzt das Dateisystem beim Umbenennen selbst (wie bei jeder neuen Datei)
                Assert.Equal(File.GetAttributes(s) & ~FileAttributes.Archive, File.GetAttributes(d) & ~FileAttributes.Archive);
            }
            Assert.True(Directory.Exists(t.P("ziel/Baum/leer")));
            foreach (string d in new[] { "Baum/sub/tief", "Baum/sub", "Baum/leer", "Baum" })
            {
                Assert.Equal(T0.AddDays(-20), Directory.GetLastWriteTimeUtc(t.P("ziel/" + d)));
                Assert.Equal(T0.AddDays(-30), Directory.GetCreationTimeUtc(t.P("ziel/" + d)));
            }
            Assert.Empty(TempTree.PartFiles(ziel));
            var pr = job.Progress;
            Assert.Equal(files.Count, pr.FilesTotal);
            Assert.Equal(pr.FilesTotal, pr.FilesDone);
            Assert.Equal(files.Values.Sum(v => (long)v.Length), pr.BytesTotal);
            Assert.Equal(pr.BytesTotal, pr.BytesDone);
        }

        [Fact]
        public async Task Copy_IntoItself_Rejected_NothingChanged()
        {
            using var t = new TempTree();
            string ordner = t.Dir("Ordner");
            t.File("Ordner/a.txt", "a");
            string unter = t.Dir("Ordner/Unter");
            string expected = L.T("Ein Ordner kann nicht in sich selbst kopiert werden.");
            var cmp = StringComparer.OrdinalIgnoreCase;

            Assert.Equal(expected, OpChecks.Validate([ordner], unter, cmp));
            Assert.Equal(expected, OpChecks.Validate([ordner], ordner, cmp));
            Assert.Equal(expected, OpChecks.Validate([t.P("Ordner/a.txt"), ordner], t.P("ORDNER/unter/x"), cmp));
            Assert.Null(OpChecks.Validate([ordner], t.Root, cmp));                 // in den eigenen übergeordneten Ordner: erlaubt
            Assert.Null(OpChecks.Validate([ordner], t.P("Ordner2"), cmp));         // nur gleicher Anfang des Namens

            var before = TempTree.Snapshot(t.Root);
            var job = await Run(new CopyJob(TestPlatform.Windows(), Req([ordner], unter)), new ScriptedPrompt());

            Assert.Equal(JobState.Failed, job.State);
            Assert.Contains(job.Issues, i => i.Message == expected);
            Assert.Equal(before, TempTree.Snapshot(t.Root));
        }

        [Fact]
        public void Validate_RelativePathsAndDriveRoots_Rejected()
        {
            using var t = new TempTree();
            var cmp = StringComparer.OrdinalIgnoreCase;
            string full = L.T("Quelle und Ziel müssen vollständige Pfade sein.");
            Assert.Equal(full, OpChecks.Validate([t.P("a.txt")], "", cmp));
            Assert.Equal(full, OpChecks.Validate([t.P("a.txt")], "ziel", cmp));
            Assert.Equal(full, OpChecks.Validate(["a.txt"], t.Root, cmp));
            Assert.Equal(L.T("Ein Laufwerk kann nicht als Ganzes kopiert werden."), OpChecks.Validate([Path.GetPathRoot(t.Root)!], t.Root, cmp));
            // ohne Trennzeichen nach dem Laufwerk ("C:foo", "C:") bzw. ohne Laufwerk ("\foo"): nicht vollständig
            Assert.Equal(full, OpChecks.Validate([t.P("a.txt")], "C:foo", cmp));
            Assert.Equal(full, OpChecks.Validate([t.P("a.txt")], "C:", cmp));
            Assert.Equal(full, OpChecks.Validate([t.P("a.txt")], @"\foo", cmp));
            Assert.Equal(full, OpChecks.Validate(["C:a.txt"], t.Root, cmp));
            Assert.False(OpChecks.IsFull("C:foo"));
        }

        [Fact]
        public async Task Copy_SameDir_ConflictIsSameFile_OverwriteBecomesRename_SourceIntact()
        {
            using var t = new TempTree();
            string d = t.Dir("d");
            string a = t.File("d/a.txt", "inhalt der quelle");
            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.Overwrite);

            var job = await Run(new CopyJob(TestPlatform.Windows(), Req([a], d)), prompt);

            Assert.Equal(JobState.Done, job.State);
            var c = Assert.Single(prompt.Conflicts);
            Assert.True(c.SameFile);
            Assert.Equal(a, c.SourcePath, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(a, c.TargetPath, StringComparer.OrdinalIgnoreCase);
            Assert.Equal("inhalt der quelle", Text(a));
            Assert.Equal("inhalt der quelle", Text(t.P("d/a (2).txt")));
            Assert.Equal(new[] { "a (2).txt:17", "a.txt:17" }, TempTree.Snapshot(d));
        }

        /// <summary>
        /// Final-Review I2: ein bestätigtes Überschreiben ersetzt das alte Ziel endgültig – die neue Fassung muss vorher auf dem Datenträger
        /// stehen und die Umbenennung dauerhaft sein (sonst nach Stromausfall weder alt noch neu).
        /// </summary>
        [Fact]
        public async Task Copy_Overwrite_FlushedAndDurable()
        {
            using var t = new TempTree();
            string a = t.File("quelle/a.txt", "neue fassung");
            string ziel = t.Dir("ziel");
            t.File("ziel/a.txt", "alt");
            var (fs, p) = Faulty();
            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.Overwrite);

            var job = await Run(new CopyJob(p, Req([a], ziel)), prompt);

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(new[] { "a.txt:12" }, TempTree.Snapshot(ziel));
            var rename = Assert.Single(fs.Renames);
            Assert.True(rename.Replace);
            Assert.True(rename.Durable);
            Assert.Equal(1, fs.Calls("Flush"));
        }

        [Fact]
        public async Task Copy_FolderIntoOwnParent_IsSameFile_RenamedNotMerged()
        {
            using var t = new TempTree();
            string d = t.Dir("p/D");
            t.File("p/D/x.txt", "x");
            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.Overwrite);

            var job = await Run(new CopyJob(TestPlatform.Windows(), Req([d], t.P("p"))), prompt);

            Assert.Equal(JobState.Done, job.State);
            Assert.True(Assert.Single(prompt.Conflicts).SameFile);
            Assert.Equal(new[] { "D (2)/", "D (2)\\x.txt:1", "D/", "D\\x.txt:1" }, TempTree.Snapshot(t.P("p")));
        }

        [Fact]
        public async Task Copy_IntoExistingFolder_Merges_NoPromptForFolder()
        {
            using var t = new TempTree();
            string d = t.Dir("quelle/D");
            t.File("quelle/D/neu.txt", "neu");
            t.File("ziel/D/alt.txt", "alt");

            var job = await Run(new CopyJob(TestPlatform.Windows(), Req([d], t.P("ziel"))), new ScriptedPrompt());

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(new[] { "D/", "D\\alt.txt:3", "D\\neu.txt:3" }, TempTree.Snapshot(t.P("ziel")));
        }

        [Fact]
        public async Task Copy_MissingTargetFolder_IsCreated()
        {
            using var t = new TempTree();
            string a = t.File("quelle/a.txt", "a");

            var job = await Run(new CopyJob(TestPlatform.Windows(), Req([a], t.P("ziel/neu/tief"))), new ScriptedPrompt());

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal("a", Text(t.P("ziel/neu/tief/a.txt")));
        }

        // ---------- Konflikte ----------

        [Fact]
        public async Task Conflict_Skip_ForAll_SkipsRest()
        {
            using var t = new TempTree();
            var sources = new List<string>();
            foreach (string n in new[] { "x1.txt", "x2.txt", "x3.txt" })
            {
                sources.Add(t.File("quelle/" + n, "neu"));
                t.File("ziel/" + n, "alt");
            }
            sources.Add(t.File("quelle/y.txt", "neu"));
            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.Skip, forAll: true);

            var job = await Run(new CopyJob(TestPlatform.Windows(), Req(sources, t.P("ziel"))), prompt);

            Assert.Equal(JobState.Done, job.State);
            Assert.Single(prompt.Conflicts);
            foreach (string n in new[] { "x1.txt", "x2.txt", "x3.txt" }) Assert.Equal("alt", Text(t.P("ziel/" + n)));
            Assert.Equal("neu", Text(t.P("ziel/y.txt")));
            Assert.Empty(TempTree.PartFiles(t.P("ziel")));
        }

        [Fact]
        public async Task Conflict_OverwriteIfNewer_OnlyNewerOverwritten()
        {
            using var t = new TempTree();
            var sources = new[]
            {
                t.File("quelle/neuer.txt", "neu", T0.AddHours(1)),
                t.File("quelle/aelter.txt", "neu", T0.AddHours(-1)),
                t.File("quelle/gleich.txt", "neu", T0.AddSeconds(1)),     // innerhalb der Toleranz von 2 s
            };
            foreach (string n in new[] { "neuer.txt", "aelter.txt", "gleich.txt" }) t.File("ziel/" + n, "alt", T0);
            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.OverwriteIfNewer, forAll: true);

            var job = await Run(new CopyJob(TestPlatform.Windows(), Req(sources, t.P("ziel"))), prompt);

            Assert.Equal(JobState.Done, job.State);
            Assert.Single(prompt.Conflicts);
            Assert.Equal("neu", Text(t.P("ziel/neuer.txt")));
            Assert.Equal(T0.AddHours(1), File.GetLastWriteTimeUtc(t.P("ziel/neuer.txt")));
            Assert.Equal("alt", Text(t.P("ziel/aelter.txt")));
            Assert.Equal("alt", Text(t.P("ziel/gleich.txt")));
        }

        [Fact]
        public async Task Option_OnlyNewer_AnswersConflictsWithoutPrompt()
        {
            using var t = new TempTree();
            var sources = new[] { t.File("quelle/neuer.txt", "neu", T0.AddHours(1)), t.File("quelle/aelter.txt", "neu", T0.AddHours(-1)) };
            t.File("ziel/neuer.txt", "alt", T0);
            t.File("ziel/aelter.txt", "alt", T0);

            var job = await Run(new CopyJob(TestPlatform.Windows(), Req(sources, t.P("ziel"), onlyNewer: true)), new ScriptedPrompt());

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal("neu", Text(t.P("ziel/neuer.txt")));
            Assert.Equal("alt", Text(t.P("ziel/aelter.txt")));
        }

        [Fact]
        public async Task Conflict_RenameSuggestion_FindsFreeNumber()
        {
            using var t = new TempTree();
            string a = t.File("quelle/a.txt", "neu");
            foreach (string n in new[] { "a.txt", "a (2).txt", "a (3).txt" }) t.File("ziel/" + n, "alt");
            var fs = TestPlatform.Windows().Fs;
            Assert.Equal("a (4).txt", OpChecks.FreeName(fs, t.P("ziel"), "a.txt", isDir: false));
            Assert.Equal(".gitignore (2)", OpChecks.FreeName(fs, t.P("ziel"), ".gitignore", isDir: false));
            Assert.Equal("v1.2 (2)", OpChecks.FreeName(fs, t.P("ziel"), "v1.2", isDir: true));
            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.Rename);

            var job = await Run(new CopyJob(TestPlatform.Windows(), Req([a], t.P("ziel"))), prompt);

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal("neu", Text(t.P("ziel/a (4).txt")));
            foreach (string n in new[] { "a.txt", "a (2).txt", "a (3).txt" }) Assert.Equal("alt", Text(t.P("ziel/" + n)));
        }

        [Fact]
        public async Task Conflict_RenameWithGivenName_UsesIt_InvalidNameAsksAgain()
        {
            using var t = new TempTree();
            string a = t.File("quelle/a.txt", "neu");
            t.File("ziel/a.txt", "alt");
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.Retry);
            int asked = 0;
            prompt.OnConflict = _ => Task.FromResult(new ConflictAnswer(ConflictChoice.Rename, false, asked++ == 0 ? "b?.txt" : "b.txt"));

            var job = await Run(new CopyJob(TestPlatform.Windows(), Req([a], t.P("ziel"))), prompt);

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(FsError.InvalidName, Assert.Single(prompt.Errors).Error);
            Assert.Equal(2, prompt.Conflicts.Count);
            Assert.Equal("neu", Text(t.P("ziel/b.txt")));
            Assert.Equal("alt", Text(t.P("ziel/a.txt")));
        }

        [Fact]
        public async Task TargetAppearsDuringCopy_NotOverwritten_AsksConflict()
        {
            using var t = new TempTree();
            string a = t.File("quelle/a.bin", TempTree.Random(3_000_000, 2));
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty();
            fs.OnWrite = n => { if (n == 1) File.WriteAllText(Path.Combine(ziel, "a.bin"), "fremd"); };
            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.Skip);

            var job = await Run(new CopyJob(p, Req([a], ziel)), prompt);

            Assert.Equal(JobState.Done, job.State);
            Assert.Single(prompt.Conflicts);
            Assert.Equal("fremd", Text(Path.Combine(ziel, "a.bin")));
            Assert.Empty(TempTree.PartFiles(ziel));
        }

        // ---------- Teildatei, Abbruch ----------

        [Fact]
        public async Task PartFile_NamedPerJob_IsHiddenWhileWriting()
        {
            using var t = new TempTree();
            string a = t.File("quelle/a.bin", TempTree.Random(2_200_000, 3));
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty();
            var job = new CopyJob(p, Req([a], ziel));
            string part = FileCopier.PartPath(ziel, "a.bin", job.Id);
            Assert.Equal(Path.Combine(ziel, ".a.bin." + job.Id.ToString("N").Substring(0, 8) + ".aitri-part"), part);
            FileAttributes? seen = null;
            fs.OnWrite = n => { if (n == 1) seen = File.GetAttributes(part); };

            await Run(job, new ScriptedPrompt());

            Assert.Equal(JobState.Done, job.State);
            Assert.NotNull(seen);
            Assert.True(seen!.Value.HasFlag(FileAttributes.Hidden));
            Assert.Equal(File.ReadAllBytes(a), File.ReadAllBytes(Path.Combine(ziel, "a.bin")));
            Assert.False(File.GetAttributes(Path.Combine(ziel, "a.bin")).HasFlag(FileAttributes.Hidden));
            Assert.Empty(TempTree.PartFiles(ziel));
        }

        /// <summary>
        /// Teildateien, die dieser Auftrag nicht angelegt hat, bleiben unangetastet – sie können das einzige Exemplar sein (NAS verliert nach
        /// einem Verschieben den Strom, bevor die Umbenennung auf der Platte steht). Das gilt für das alte Namensschema, für einen anderen
        /// Auftrag und sogar für dieselbe Kennung: die Kopie nimmt dann einen eigenen Namen.
        /// </summary>
        [Fact]
        public async Task PartFile_ForeignLeftoverOfSameName_SurvivesCopy()
        {
            using var t = new TempTree();
            string a = t.File("quelle/a.bin", TempTree.Random(2_200_000, 3));
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty();
            var job = new CopyJob(p, Req([a], ziel));
            byte[] onlyCopy = TempTree.Random(1000, 9);
            string[] leftovers =
            {
                Path.Combine(ziel, ".a.bin.aitri-part"),                    // altes Schema
                FileCopier.PartPath(ziel, "a.bin", Guid.NewGuid()),         // anderer Auftrag
                FileCopier.PartPath(ziel, "a.bin", job.Id),                 // gleiche Kennung, aber nicht von diesem Auftrag angelegt
            };
            foreach (string f in leftovers)
            {
                File.WriteAllBytes(f, onlyCopy);
                File.SetAttributes(f, FileAttributes.Hidden);
            }

            await Run(job, new ScriptedPrompt());

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(File.ReadAllBytes(a), File.ReadAllBytes(Path.Combine(ziel, "a.bin")));
            foreach (string f in leftovers) Assert.Equal(onlyCopy, File.ReadAllBytes(f));
            Assert.Equal(leftovers.Order(StringComparer.OrdinalIgnoreCase), TempTree.PartFiles(ziel).Order(StringComparer.OrdinalIgnoreCase));
        }

        /// <summary>Die eigene Teildatei eines gescheiterten Versuchs ließ sich nicht entfernen: beim Wiederholen im selben Auftrag wird sie ersetzt.</summary>
        [Fact]
        public async Task PartFile_OwnLeftoverFromFailedAttempt_ReplacedOnRetry()
        {
            using var t = new TempTree();
            byte[] data = TempTree.Random(2_200_000, 5);
            string a = t.File("quelle/a.bin", data);
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty();
            fs.OnWrite = n => { if (n == 1) throw new FsException(FsError.NetworkUnreachable, a, "Netz weg"); };
            fs.FailAt(nameof(IFileSystem.DeleteFile), 1, FsError.InUse);       // die eigene Teildatei bleibt nach dem Fehler liegen
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.Retry);

            var job = await Run(new CopyJob(p, Req([a], ziel)), prompt);

            Assert.Equal(data, File.ReadAllBytes(Path.Combine(ziel, "a.bin")));
            Assert.Empty(TempTree.PartFiles(ziel));
            Assert.Equal(2, fs.Calls(nameof(IFileSystem.DeleteFile)));             // gescheitertes Aufräumen, dann Ersetzen beim Wiederholen
            Assert.Equal(JobState.DoneWithIssues, job.State);                      // Hinweis aus dem gescheiterten Aufräumen
        }

        [Fact]
        public async Task Cancel_MidFile_NoPartFileLeft_TargetUntouched()
        {
            using var t = new TempTree();
            string big = t.File("quelle/gross.bin", TempTree.Random(16 * 1024 * 1024, 4));
            string ziel = t.Dir("ziel");
            t.File("ziel/gross.bin", "alter Inhalt");
            var (fs, p) = Faulty();
            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.Overwrite);
            var queue = new JobQueue(prompt, TimeSpan.FromMilliseconds(100));
            var job = new CopyJob(p, Req([big], ziel));
            fs.OnWrite = n => { if (n == 3) queue.Cancel(job); };

            await Run(job, prompt, queue);

            Assert.Equal(JobState.Cancelled, job.State);
            Assert.Equal("alter Inhalt", Text(Path.Combine(ziel, "gross.bin")));
            Assert.Empty(TempTree.PartFiles(ziel));
            Assert.Equal(new[] { "gross.bin:12" }, TempTree.Snapshot(ziel));
            Assert.True(fs.Calls(nameof(IFileSystem.Rename)) == 0, "nie umbenannt");
        }

        [Fact]
        public async Task Cancel_WhilePausedMidFile_PartFileRemoved_NotOnCancellingThread()
        {
            using var t = new TempTree();
            string big = t.File("quelle/gross.bin", TempTree.Random(8 * 1024 * 1024, 8));
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty();
            var prompt = new ScriptedPrompt();
            var queue = new JobQueue(prompt, TimeSpan.FromMilliseconds(100));
            var job = new CopyJob(p, Req([big], ziel));
            int writes = 0, deleteThread = 0;
            fs.OnWrite = n => { if (n == 2) queue.Pause(job); Volatile.Write(ref writes, n); };
            fs.BeforeCall = (method, _) => { if (method == nameof(IFileSystem.DeleteFile)) Volatile.Write(ref deleteThread, Environment.CurrentManagedThreadId); };

            queue.Enqueue(job);
            var sw = Stopwatch.StartNew();
            while (Volatile.Read(ref writes) < 2 && sw.Elapsed < Timeout) await Task.Delay(5, TestContext.Current.CancellationToken);
            await Task.Delay(100, TestContext.Current.CancellationToken);     // der Auftrag wartet jetzt im Anhalten, Teildatei offen
            Assert.Single(TempTree.PartFiles(ziel));

            // Abbrechen von einem eigenen Thread wie dem der Oberfläche, der bis zum Ende des Auftrags lebt (ein Pool-Thread würde nach
            // dem Aufruf frei und könnte das Aufräumen danach regulär übernehmen – der Vergleich der Thread-Nummern wäre dann Zufall)
            int me = 0;
            using var cancelled = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var caller = new Thread(() =>
            {
                me = Environment.CurrentManagedThreadId;
                queue.Cancel(job);
                cancelled.Set();
                release.Wait();
            });
            caller.IsBackground = true;          // hängt nie den Testlauf auf, falls eine Prüfung vorher scheitert
            caller.Start();
            cancelled.Wait(TestContext.Current.CancellationToken);
            await job.Completion.WaitAsync(Timeout, TestContext.Current.CancellationToken);
            release.Set();
            caller.Join();

            Assert.Equal(JobState.Cancelled, job.State);
            Assert.Empty(TempTree.Snapshot(ziel));                               // weder Teildatei noch Ziel
            Assert.NotEqual(0, deleteThread);
            Assert.NotEqual(me, deleteThread);                                    // Aufräumen nicht im Thread des Aufrufers (Oberfläche)
        }

        [Fact]
        public async Task Pause_MidFile_StopsAtBufferBoundary_ResumeCompletes()
        {
            using var t = new TempTree();
            byte[] data = TempTree.Random(8 * 1024 * 1024, 7);
            string big = t.File("quelle/gross.bin", data);
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty();
            var prompt = new ScriptedPrompt();
            var queue = new JobQueue(prompt, TimeSpan.FromMilliseconds(100));
            var job = new CopyJob(p, Req([big], ziel));
            int writes = 0;
            fs.OnWrite = n => { if (n == 2) queue.Pause(job); Volatile.Write(ref writes, n); };

            queue.Enqueue(job);
            var sw = Stopwatch.StartNew();
            while (Volatile.Read(ref writes) < 2 && sw.Elapsed < Timeout) await Task.Delay(5, TestContext.Current.CancellationToken);
            Assert.Equal(JobState.Paused, job.State);
            await Task.Delay(300, TestContext.Current.CancellationToken);
            Assert.Equal(2, Volatile.Read(ref writes));
            Assert.Single(TempTree.PartFiles(ziel));

            queue.Resume(job);
            await job.Completion.WaitAsync(Timeout, TestContext.Current.CancellationToken);

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(8, Volatile.Read(ref writes));
            Assert.Equal(data, File.ReadAllBytes(Path.Combine(ziel, "gross.bin")));
            Assert.Empty(TempTree.PartFiles(ziel));
        }

        // ---------- Fehler ----------

        [Fact]
        public async Task Error_InUse_PromptHasLockedBy_SkipAddsIssue()
        {
            using var t = new TempTree();
            string a = t.File("quelle/a.txt", "gesperrt");
            string b = t.File("quelle/b.txt", "frei");
            string ziel = t.Dir("ziel");
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.Skip);
            Job job;
            using (new FileStream(a, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                job = await Run(new CopyJob(TestPlatform.Windows(), Req([a, b], ziel)), prompt);
            }

            Assert.Equal(JobState.DoneWithIssues, job.State);
            var e = Assert.Single(prompt.Errors);
            Assert.Equal(FsError.InUse, e.Error);
            string me = Process.GetCurrentProcess().ProcessName;
            Assert.Contains(e.LockedBy, n => n.Contains(me, StringComparison.OrdinalIgnoreCase));
            var issue = Assert.Single(job.Issues);
            Assert.Equal(a, issue.Path, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(new[] { "b.txt:4" }, TempTree.Snapshot(ziel));
        }

        [Fact]
        public async Task Error_SkipAll_SkipsFurtherErrorsWithoutPrompt()
        {
            using var t = new TempTree();
            var sources = new[] { t.File("quelle/a.txt", "a"), t.File("quelle/b.txt", "b"), t.File("quelle/c.txt", "c") };
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty();
            fs.FailAt(nameof(IFileSystem.OpenRead), 1, FsError.AccessDenied, persistent: true);
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.SkipAll);

            var job = await Run(new CopyJob(p, Req(sources, ziel)), prompt);

            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Single(prompt.Errors);
            Assert.Equal(3, job.Issues.Count);
            Assert.Empty(TempTree.Snapshot(ziel));
        }

        [Fact]
        public async Task Error_Abort_StateFailed()
        {
            using var t = new TempTree();
            var sources = new[] { t.File("quelle/a.txt", "a"), t.File("quelle/b.txt", "b"), t.File("quelle/c.txt", "c") };
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty();
            fs.FailAt(nameof(IFileSystem.Create), 2, FsError.AccessDenied);
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.Abort);

            var job = await Run(new CopyJob(p, Req(sources, ziel)), prompt);

            Assert.Equal(JobState.Failed, job.State);
            Assert.Equal(FsError.AccessDenied, Assert.Single(prompt.Errors).Error);
            Assert.Single(job.Issues);
            Assert.Equal(new[] { "a.txt:1" }, TempTree.Snapshot(ziel));
        }

        [Fact]
        public async Task Error_FinalRenameFails_Retry_Succeeds_NoPartLeft()
        {
            using var t = new TempTree();
            string a = t.File("quelle/a.txt", "inhalt");
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty();
            fs.FailAt(nameof(IFileSystem.Rename), 1, FsError.InUse);
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.Retry);

            var job = await Run(new CopyJob(p, Req([a], ziel)), prompt);

            Assert.Equal(JobState.Done, job.State);
            Assert.Single(prompt.Errors);
            Assert.Equal(new[] { "a.txt:6" }, TempTree.Snapshot(ziel));
            var pr = job.Progress;
            Assert.Equal(pr.BytesTotal, pr.BytesDone);
            // Kopieren lässt die Quelle stehen: weder Schreiben bis auf den Datenträger noch dauerhafte Umbenennung nötig
            Assert.Equal(2, fs.Renames.Count);
            Assert.DoesNotContain(fs.Renames, r => r.Durable);
            Assert.Equal(0, fs.Calls("Flush"));
        }

        [Fact]
        public async Task Verify_On_DetectsCorruption()
        {
            using var t = new TempTree();
            byte[] data = TempTree.Random(3_000_000, 5);
            string a = t.File("quelle/data.bin", data);
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty();
            fs.CorruptWriteNo = 2;
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.Retry);

            var job = await Run(new CopyJob(p, Req([a], ziel, verify: true)), prompt);

            var e = Assert.Single(prompt.Errors);
            Assert.Equal(L.T("Prüfsumme stimmt nicht"), e.Message);
            Assert.Equal(Path.Combine(ziel, "data.bin"), e.Path, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(JobState.Done, job.State);                       // zweiter Versuch ohne Verfälschung
            Assert.Equal(data, File.ReadAllBytes(Path.Combine(ziel, "data.bin")));
            Assert.Empty(TempTree.PartFiles(ziel));
        }

        [Fact]
        public async Task Verify_On_CorruptionSkipped_TargetNeverCreated()
        {
            using var t = new TempTree();
            string a = t.File("quelle/data.bin", TempTree.Random(1_500_000, 6));
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty();
            fs.CorruptWriteNo = 1;
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.Skip);

            var job = await Run(new CopyJob(p, Req([a], ziel, verify: true)), prompt);

            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Equal(L.T("Prüfsumme stimmt nicht"), Assert.Single(job.Issues).Message);
            Assert.Empty(TempTree.Snapshot(ziel));
        }

        [Fact]
        public async Task LowSpace_PromptsWithMissingBytes()
        {
            using var t = new TempTree();
            var sources = new[] { t.File("quelle/f1.bin", new byte[1000]), t.File("quelle/f2.bin", new byte[3000]) };
            string ziel = t.Dir("ziel");
            t.File("ziel/f2.bin", new byte[500]);
            var (fs, p) = Faulty();
            fs.FreeSpaceResult = 1000;
            var prompt = new ScriptedPrompt().Space(false);

            var job = await Run(new CopyJob(p, Req(sources, ziel)), prompt);

            Assert.Equal(new[] { 4000L - 500 - 1000 }, prompt.LowSpace);
            Assert.Equal(JobState.Cancelled, job.State);
            Assert.Equal(new[] { "f2.bin:500" }, TempTree.Snapshot(ziel));
        }

        [Fact]
        public async Task LowSpace_Confirmed_CopiesAnyway()
        {
            using var t = new TempTree();
            string f = t.File("quelle/f.bin", new byte[2000]);
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty();
            fs.FreeSpaceResult = 10;
            var prompt = new ScriptedPrompt().Space(true);

            var job = await Run(new CopyJob(p, Req([f], ziel)), prompt);

            Assert.Equal(new[] { 1990L }, prompt.LowSpace);
            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(new[] { "f.bin:2000" }, TempTree.Snapshot(ziel));
        }

        [Fact]
        public void Title_NamesTarget()
        {
            var job = new CopyJob(TestPlatform.Windows(), Req(["x"], "Z"));
            Assert.Equal(L.F("Kopieren nach {0}", "Z"), job.Title);
        }
    }
}
