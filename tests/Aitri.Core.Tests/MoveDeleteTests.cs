using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Verschieben und Löschen am echten Dateisystem (Temp-Ordner); ein zweites Laufwerk und Fehler über <see cref="FaultyFileSystem"/>,
    /// der Papierkorb bis auf einen Test über <see cref="StubShell"/>. In der Sprach-Sammlung, weil Meldungen verglichen werden.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class MoveDeleteTests
    {
        public MoveDeleteTests() => L.Init("de");   // Sprache selbst setzen: die Reihenfolge der Klassen in der Sammlung ist nicht fest

        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        static CopyRequest Req(IEnumerable<string> sources, string target)
            => new(sources.ToList(), target, new CopyDefaults(), Move: true, StartNow: false);

        static async Task<Job> Run(Job job, IJobPrompt prompt)
        {
            var queue = new JobQueue(prompt, TimeSpan.FromMilliseconds(100));
            queue.Enqueue(job);
            await job.Completion.WaitAsync(Timeout, Ct);
            return job;
        }

        /// <summary>Echtes Dateisystem mit Aufzeichnung aller Aufrufe (Methode, Pfad) in <see cref="Log"/>.</summary>
        sealed class Recorder
        {
            readonly List<(string Method, string Path)> _log = new();

            public Recorder(bool? sameVolume = null, IShell? shell = null)
            {
                var win = TestPlatform.Windows();
                Fs = new FaultyFileSystem(win.Fs) { SameVolumeResult = sameVolume };
                Fs.BeforeCall = (m, p) =>
                {
                    lock (_log) _log.Add((m, p));
                    Also?.Invoke(m, p);
                };
                P = new TestPlatform(Fs, shell ?? win.Shell);
            }

            public FaultyFileSystem Fs { get; }
            public IPlatform P { get; }
            /// <summary>Zusätzlicher Haken vor jedem Aufruf.</summary>
            public Action<string, string>? Also { get; set; }
            public List<(string Method, string Path)> Log { get { lock (_log) return _log.ToList(); } }

            public int IndexOf(string method, string path)
                => Log.FindIndex(c => c.Method == method && string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase));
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
            using var p = Process.Start(psi)!;
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            Assert.True(p.ExitCode == 0 && Directory.Exists(link), "mklink /J fehlgeschlagen: " + output);
        }

        static string Text(string path) => File.ReadAllText(path);

        // ---------- Verschieben auf demselben Laufwerk ----------

        /// <summary>
        /// I1: Der Auftrag nennt danach, welche Dateien ganz verschoben wurden (Quelle → neuer Pfad) – auf demselben Laufwerk wie über
        /// Laufwerke, auch unter dem neuen Namen nach einer Kollision. Das Job-Fenster vermerkt so verschobene Originale an ihrem neuen Ort.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Move_ReportsMovedFiles_WithFinalNames(bool sameVolume)
        {
            using var t = new TempTree("aitri-move-");
            string a = t.File("quelle/a.pdf", "a"), b = t.File("quelle/b.pdf", "b");
            t.File("ziel/b.pdf", "schon da");
            var r = new Recorder(sameVolume: sameVolume);

            var job = (MoveJob)await Run(new MoveJob(r.P, Req([a, b], t.P("ziel"))), new ScriptedPrompt().Conflict(ConflictChoice.Rename));

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal([(a, t.P("ziel/a.pdf")), (b, t.P("ziel/b (2).pdf"))],
                job.MovedFiles.Select(m => (m.From, m.To)).OrderBy(m => m.From, StringComparer.Ordinal));
            Assert.Equal("b", Text(t.P("ziel/b (2).pdf")));
        }

        [Fact]
        public async Task Move_SameVolume_IsRename_Instant()
        {
            using var t = new TempTree("aitri-move-");
            string ordner = t.Dir("quelle/Ordner");
            t.File("quelle/Ordner/a.txt", "a");
            t.File("quelle/Ordner/sub/b.txt", "bb");
            string einzeln = t.File("quelle/einzeln.txt", "einzeln");
            string ziel = t.Dir("ziel");
            var r = new Recorder();      // Temp liegt auf einem Laufwerk: echtes SameVolume

            var job = await Run(new MoveJob(r.P, Req([ordner, einzeln], ziel)), new ScriptedPrompt());

            Assert.Equal(JobState.Done, job.State);
            Assert.Empty(job.Issues);
            Assert.Equal(new[] { "Ordner/", "Ordner\\a.txt:1", "Ordner\\sub/", "Ordner\\sub\\b.txt:2", "einzeln.txt:7" }, TempTree.Snapshot(ziel));
            Assert.Empty(TempTree.Snapshot(t.P("quelle")));
            // nichts kopiert, nichts gelöscht: je oberstem Eintrag genau ein Umbenennen
            Assert.Equal(0, r.Fs.Calls(nameof(IFileSystem.OpenRead)));
            Assert.Equal(0, r.Fs.Calls(nameof(IFileSystem.Create)));
            Assert.Equal(0, r.Fs.Calls(nameof(IFileSystem.DeleteFile)));
            Assert.Equal(2, r.Fs.Calls(nameof(IFileSystem.Rename)));
        }

        [Fact]
        public async Task Move_SameVolume_ExistingFolder_MergedNotReplaced_NoPrompt()
        {
            using var t = new TempTree("aitri-move-");
            t.File("quelle/D/neu.txt", "neu");
            t.File("quelle/D/sub/x.txt", "x");
            t.File("ziel/D/alt.txt", "alt");
            t.File("ziel/D/sub/y.txt", "y");

            var job = await Run(new MoveJob(TestPlatform.Windows(), Req([t.P("quelle/D")], t.P("ziel"))), new ScriptedPrompt());

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(new[] { "D/", "D\\alt.txt:3", "D\\neu.txt:3", "D\\sub/", "D\\sub\\x.txt:1", "D\\sub\\y.txt:1" }, TempTree.Snapshot(t.P("ziel")));
            Assert.Empty(TempTree.Snapshot(t.P("quelle")));          // geleerte Quellordner entfernt
        }

        [Fact]
        public async Task Move_SameVolume_FileConflict_Overwrite_ReplacesTarget()
        {
            using var t = new TempTree("aitri-move-");
            string a = t.File("quelle/a.txt", "neuer Inhalt");
            t.File("ziel/a.txt", "alt");
            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.Overwrite);

            var job = await Run(new MoveJob(TestPlatform.Windows(), Req([a], t.P("ziel"))), prompt);

            Assert.Equal(JobState.Done, job.State);
            var c = Assert.Single(prompt.Conflicts);
            Assert.False(c.SameFile);
            Assert.Equal(t.P("ziel/a.txt"), c.TargetPath, StringComparer.OrdinalIgnoreCase);
            Assert.Equal("neuer Inhalt", Text(t.P("ziel/a.txt")));
            Assert.False(File.Exists(a));
        }

        [Fact]
        public async Task Move_SameVolume_ConflictSkippedInMerge_SourceAndFolderKept()
        {
            using var t = new TempTree("aitri-move-");
            t.File("quelle/D/a.txt", "quelle a");
            t.File("quelle/D/b.txt", "b");
            t.File("ziel/D/a.txt", "ziel a");
            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.Skip);

            var job = await Run(new MoveJob(TestPlatform.Windows(), Req([t.P("quelle/D")], t.P("ziel"))), prompt);

            Assert.Equal(JobState.Done, job.State);
            Assert.Single(prompt.Conflicts);
            Assert.Equal("ziel a", Text(t.P("ziel/D/a.txt")));
            Assert.Equal("b", Text(t.P("ziel/D/b.txt")));
            Assert.Equal(new[] { "D/", "D\\a.txt:8" }, TempTree.Snapshot(t.P("quelle")));   // nicht leer: bleibt
        }

        [Fact]
        public async Task Move_IntoItself_Rejected()
        {
            using var t = new TempTree("aitri-move-");
            string ordner = t.Dir("Ordner");
            string a = t.File("Ordner/a.txt", "a");
            string unter = t.Dir("Ordner/Unter");
            var cmp = StringComparer.OrdinalIgnoreCase;
            string intoItself = L.T("Ein Ordner kann nicht in sich selbst verschoben werden.");

            Assert.Equal(intoItself, OpChecks.Validate([ordner], unter, cmp, move: true));
            Assert.Equal(intoItself, OpChecks.Validate([ordner], ordner, cmp, move: true));
            Assert.Equal(L.T("Ein Ordner kann nicht in sich selbst kopiert werden."), OpChecks.Validate([ordner], unter, cmp));
            // Verschieben in den eigenen Ordner ist sinnlos (Kopieren dorthin legt „a (2).txt“ an und bleibt erlaubt)
            Assert.Equal(L.T("Quelle und Ziel sind derselbe Ordner."), OpChecks.Validate([a], t.P("ORDNER"), cmp, move: true));
            Assert.Null(OpChecks.Validate([a], ordner, cmp));
            Assert.Equal(L.T("Ein Laufwerk kann nicht als Ganzes verschoben werden."), OpChecks.Validate([Path.GetPathRoot(t.Root)!], t.Root, cmp, move: true));
            Assert.Null(OpChecks.Validate([ordner], t.P("Ordner2"), cmp, move: true));

            var before = TempTree.Snapshot(t.Root);
            foreach (bool sameVolume in new[] { true, false })
            {
                var r = new Recorder(sameVolume);
                var job = await Run(new MoveJob(r.P, Req([ordner], unter)), new ScriptedPrompt());

                Assert.Equal(JobState.Failed, job.State);
                Assert.Contains(job.Issues, i => i.Message == intoItself);
                Assert.Empty(r.Log);                                   // nichts angefasst, nicht einmal gelesen
            }
            Assert.Equal(before, TempTree.Snapshot(t.Root));
        }

        // ---------- Verschieben über Laufwerke ----------

        [Fact]
        public async Task Move_CrossVolume_SourceDeletedOnlyAfterCopy()
        {
            using var t = new TempTree("aitri-move-");
            var files = new Dictionary<string, byte[]>
            {
                ["Baum/a.txt"] = "alpha"u8.ToArray(),
                ["Baum/sub/gross.bin"] = TempTree.Random(2_500_000, 1),     // mehrere Puffer
                ["einzeln.txt"] = "einzeln"u8.ToArray(),
            };
            foreach (var kv in files) t.File("quelle/" + kv.Key, kv.Value);
            t.Dir("quelle/Baum/leer");
            string ziel = t.Dir("ziel");
            var r = new Recorder(sameVolume: false);

            var job = await Run(new MoveJob(r.P, Req([t.P("quelle/Baum"), t.P("quelle/einzeln.txt")], ziel)), new ScriptedPrompt());

            Assert.Equal(JobState.Done, job.State);
            Assert.Empty(job.Issues);
            foreach (var kv in files)
            {
                string src = t.P("quelle/" + kv.Key), dst = t.P("ziel/" + kv.Key);
                Assert.Equal(kv.Value, File.ReadAllBytes(dst));
                Assert.False(File.Exists(src), src);
                // je Datei: Teildatei auf den Datenträger geschrieben, dann unter dem endgültigen Namen, erst danach die Quelle gelöscht
                string part = FileCopier.PartPath(Path.GetDirectoryName(dst)!, Path.GetFileName(dst), job.Id);
                int flush = r.IndexOf("Flush", part), rename = r.IndexOf(nameof(IFileSystem.Rename), part), delete = r.IndexOf(nameof(IFileSystem.DeleteFile), src);
                Assert.True(flush >= 0 && flush < rename && rename < delete, $"{kv.Key}: Flush {flush}, Rename {rename}, Löschen {delete}");
            }
            Assert.True(Directory.Exists(t.P("ziel/Baum/leer")));
            Assert.Empty(TempTree.Snapshot(t.P("quelle")));          // auch die geleerten Ordner sind weg
            Assert.Empty(TempTree.PartFiles(ziel));
            var pr = job.Progress;
            Assert.Equal(files.Count, pr.FilesDone);
            Assert.Equal(pr.BytesTotal, pr.BytesDone);
            // auch die Umbenennung unter den endgültigen Namen steht auf dem Datenträger, bevor die Quelle gelöscht wird
            var renames = r.Fs.Renames;
            Assert.Equal(files.Count, renames.Count);
            Assert.All(renames, x => Assert.True(x.Durable, x.To));
        }

        /// <summary>
        /// Ziel ist über einen anderen Weg die Quelle selbst (hier eine Verzweigung auf den Quellordner; ebenso Netzlaufwerk und UNC-Pfad):
        /// „Überschreiben“ darf nie die Quelle durch sich selbst ersetzen und sie danach löschen.
        /// </summary>
        [Fact]
        public async Task Move_CrossVolume_TargetIsAliasOfSourceFolder_NeverOverwritesOrDeletesTheOnlyCopy()
        {
            using var t = new TempTree("aitri-move-");
            string a = t.File("quelle/a.txt", "einzige Kopie");
            string alias = t.P("alias");
            Junction(alias, t.P("quelle"));
            var r = new Recorder(sameVolume: false);      // wie Z:\x und \\server\freigabe\x: Pfade verschieden, Laufwerk „anders“
            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.Overwrite);

            var job = await Run(new MoveJob(r.P, Req([a], alias)), prompt);

            var c = Assert.Single(prompt.Conflicts);
            Assert.True(c.SameFile);                       // Oberfläche bietet Überschreiben gar nicht an
            Assert.Equal(JobState.Done, job.State);
            // Überschreiben wurde zu Umbenennen: der Inhalt steht unter neuem Namen im selben Ordner, nichts ging verloren
            Assert.Equal(new[] { "a (2).txt:13" }, TempTree.Snapshot(t.P("quelle")));
            Assert.Equal("einzige Kopie", Text(t.P("quelle/a (2).txt")));
            Assert.DoesNotContain(r.Fs.Renames, x => x.Replace);
        }

        [Fact]
        public async Task Move_CrossVolume_FolderIntoAliasOfItsParent_Skip_NothingTouched()
        {
            using var t = new TempTree("aitri-move-");
            string d = t.Dir("quelle/D");
            t.File("quelle/D/x.txt", "x");
            string alias = t.P("alias");
            Junction(alias, t.P("quelle"));
            var r = new Recorder(sameVolume: false);
            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.Skip);

            var job = await Run(new MoveJob(r.P, Req([d], alias)), prompt);

            Assert.Equal(JobState.Done, job.State);
            Assert.True(Assert.Single(prompt.Conflicts).SameFile);   // der Ordner selbst, nicht zusammengeführt
            Assert.Equal(new[] { "D/", "D\\x.txt:1" }, TempTree.Snapshot(t.P("quelle")));
            Assert.Equal(0, r.Fs.Calls(nameof(IFileSystem.DeleteFile)));
            Assert.Equal(0, r.Fs.Calls(nameof(IFileSystem.DeleteEmptyDirectory)));
            Assert.Equal(0, r.Fs.Calls(nameof(IFileSystem.Create)));
        }

        [Fact]
        public async Task Move_CrossVolume_CopyLandedOnSourceItself_SourceNotDeleted()
        {
            using var t = new TempTree("aitri-move-");
            string a = t.File("quelle/a.txt", "einzige Kopie");
            string alias = t.P("alias");
            Junction(alias, t.P("quelle"));
            var r = new Recorder(sameVolume: false);
            // der Weg wird bei der Konfliktfrage nicht erkannt (erste Prüfung „verschieden“), erst danach wieder richtig
            int asked = 0;
            r.Fs.IsSameFileHook = (_, _, real) => Interlocked.Increment(ref asked) == 1 ? false : real;
            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.Overwrite);

            var job = await Run(new MoveJob(r.P, Req([a], alias)), prompt);

            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.False(Assert.Single(prompt.Conflicts).SameFile);
            var issue = Assert.Single(job.Issues);
            Assert.Equal(a, issue.Path, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(L.T("Ziel und Quelle sind dieselbe Datei – die Quelle bleibt erhalten."), issue.Message);
            Assert.Equal("einzige Kopie", Text(a));
            Assert.Equal(0, r.Fs.Calls(nameof(IFileSystem.DeleteFile)));
            Assert.Equal(new[] { "a.txt:13" }, TempTree.Snapshot(t.P("quelle")));
        }

        [Fact]
        public async Task Move_CrossVolume_SourceDeleteFails_Skip_CopyAndSourceKept()
        {
            using var t = new TempTree("aitri-move-");
            string a = t.File("quelle/D/a.txt", "a");
            t.File("quelle/D/b.txt", "b");
            var r = new Recorder(sameVolume: false);
            r.Fs.FailAt(nameof(IFileSystem.DeleteFile), 1, FsError.InUse);
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.Skip);

            var job = await Run(new MoveJob(r.P, Req([t.P("quelle/D")], t.P("ziel"))), prompt);

            Assert.Equal(JobState.DoneWithIssues, job.State);
            var e = Assert.Single(prompt.Errors);
            Assert.Equal(FsError.InUse, e.Error);
            Assert.Equal(a, e.Path, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(a, Assert.Single(job.Issues).Path, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(new[] { "D/", "D\\a.txt:1", "D\\b.txt:1" }, TempTree.Snapshot(t.P("ziel")));
            Assert.Equal(new[] { "D/", "D\\a.txt:1" }, TempTree.Snapshot(t.P("quelle")));   // Quelle bleibt samt Ordner
        }

        [Fact]
        public async Task Move_CrossVolume_CopySkipped_SourceKept()
        {
            using var t = new TempTree("aitri-move-");
            string a = t.File("quelle/D/a.txt", "a");
            t.File("quelle/D/b.txt", "b");
            var r = new Recorder(sameVolume: false);
            r.Fs.FailAt(nameof(IFileSystem.OpenRead), 1, FsError.AccessDenied);
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.Skip);

            var job = await Run(new MoveJob(r.P, Req([t.P("quelle/D")], t.P("ziel"))), prompt);

            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Equal(new[] { "D/", "D\\b.txt:1" }, TempTree.Snapshot(t.P("ziel")));
            Assert.Equal(new[] { "D/", "D\\a.txt:1" }, TempTree.Snapshot(t.P("quelle")));
            Assert.Equal(-1, r.IndexOf(nameof(IFileSystem.DeleteFile), a));
        }

        /// <summary>Über Laufwerke, Konflikt mit „Überspringen“ beantwortet: die Quelle bleibt unverändert liegen, das Ziel auch.</summary>
        [Fact]
        public async Task Move_CrossVolume_ConflictSkip_SourceKeptUnchanged()
        {
            using var t = new TempTree("aitri-move-");
            DateTime t1 = new(2023, 4, 5, 6, 7, 8, DateTimeKind.Utc);
            string a = t.File("quelle/D/a.txt", "quelle a", t1);
            string b = t.File("quelle/D/b.txt", "b");
            t.File("ziel/D/a.txt", "ziel a");
            var r = new Recorder(sameVolume: false);
            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.Skip);

            var job = await Run(new MoveJob(r.P, Req([t.P("quelle/D")], t.P("ziel"))), prompt);

            Assert.Equal(JobState.Done, job.State);
            Assert.Single(prompt.Conflicts);
            Assert.Equal("quelle a", Text(a));
            Assert.Equal(t1, File.GetLastWriteTimeUtc(a));
            Assert.Equal(-1, r.IndexOf(nameof(IFileSystem.DeleteFile), a));
            Assert.Equal("ziel a", Text(t.P("ziel/D/a.txt")));
            Assert.Equal("b", Text(t.P("ziel/D/b.txt")));
            Assert.False(File.Exists(b));                                              // die übrige Datei ist verschoben
            Assert.Equal(new[] { "D/", "D\\a.txt:8" }, TempTree.Snapshot(t.P("quelle")));
            Assert.Empty(TempTree.PartFiles(t.P("ziel")));
        }

        /// <summary>
        /// Über Laufwerke mit „nur neuere überschreiben“: die ältere Quelle wird nicht kopiert und bleibt unverändert liegen; die neuere
        /// ersetzt das Ziel und verschwindet an der Quelle.
        /// </summary>
        [Fact]
        public async Task Move_CrossVolume_OnlyNewer_OlderSourceKept_NewerMoved()
        {
            using var t = new TempTree("aitri-move-");
            DateTime old = new(2020, 1, 2, 3, 4, 6, DateTimeKind.Utc), recent = new(2024, 5, 6, 7, 8, 10, DateTimeKind.Utc);
            string aelter = t.File("quelle/aelter.txt", "Quelle älter", old);
            string neuer = t.File("quelle/neuer.txt", "Quelle neuer", recent);
            t.File("ziel/aelter.txt", "Ziel neuer", recent);
            t.File("ziel/neuer.txt", "Ziel älter", old);
            var r = new Recorder(sameVolume: false);
            var req = new CopyRequest(new List<string> { aelter, neuer }, t.P("ziel"), new CopyDefaults { OnlyNewer = true }, Move: true, StartNow: false);
            var prompt = new ScriptedPrompt();

            var job = await Run(new MoveJob(r.P, req), prompt);

            Assert.Equal(JobState.Done, job.State);
            Assert.Empty(prompt.Conflicts);                                            // im Voraus beantwortet
            Assert.Equal("Quelle älter", Text(aelter));
            Assert.Equal(old, File.GetLastWriteTimeUtc(aelter));
            Assert.Equal(-1, r.IndexOf(nameof(IFileSystem.DeleteFile), aelter));
            Assert.Equal("Ziel neuer", Text(t.P("ziel/aelter.txt")));
            Assert.False(File.Exists(neuer));
            Assert.Equal("Quelle neuer", Text(t.P("ziel/neuer.txt")));
            Assert.Empty(TempTree.PartFiles(t.P("ziel")));
        }

        [Fact]
        public async Task Move_CrossVolume_SourceChangedAfterPlanning_NotDeleted()
        {
            using var t = new TempTree("aitri-move-");
            string a = t.File("quelle/a.txt", "inhalt", new DateTime(2020, 1, 2, 3, 4, 6, DateTimeKind.Utc));
            var r = new Recorder(sameVolume: false);
            // zwischen Planen und Kopieren ändert ein anderes Programm die Datei (hier nur die Zeit)
            r.Also = (m, p) =>
            {
                if (m == nameof(IFileSystem.OpenRead) && string.Equals(p, a, StringComparison.OrdinalIgnoreCase))
                    File.SetLastWriteTimeUtc(a, new DateTime(2024, 5, 6, 7, 8, 10, DateTimeKind.Utc));
            };

            var job = await Run(new MoveJob(r.P, Req([a], t.P("ziel"))), new ScriptedPrompt());

            Assert.Equal(JobState.DoneWithIssues, job.State);
            var issue = Assert.Single(job.Issues);
            Assert.Equal(a, issue.Path, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(L.T("Die Quelle hat sich während des Verschiebens geändert – sie bleibt erhalten."), issue.Message);
            Assert.Equal("inhalt", Text(a));
            Assert.Equal("inhalt", Text(t.P("ziel/a.txt")));
        }

        /// <summary>Review Focus 3: Ziel verschwindet mitten im Verschieben über Laufwerke (USB-Stick abgezogen).</summary>
        [Fact]
        public async Task Move_TargetVanishesMidway_JobFailed_NoFinalPartFile_UncopiedSourcesIntact()
        {
            using var t = new TempTree("aitri-move-");
            var data = Enumerable.Range(1, 5).Select(i => TempTree.Random(1_500_000, i)).ToArray();
            var sources = Enumerable.Range(1, 5).Select(i => t.File($"quelle/f{i}.bin", data[i - 1])).ToArray();
            string ziel = t.Dir("ziel");
            var r = new Recorder(sameVolume: false);
            // je Datei zwei Schreibpuffer (1 MiB + 0,5 MiB): ab dem 6. Puffer – mitten in der 3. Datei – ist das Ziel weg
            r.Fs.OnWrite = n =>
            {
                if (n >= 6) throw new FsException(FsError.NetworkUnreachable, ziel, "Testfehler: Ziel nicht erreichbar");
            };
            r.Fs.FailAt(nameof(IFileSystem.Create), 4, FsError.NetworkUnreachable, persistent: true);
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.Abort);

            var job = await Run(new MoveJob(r.P, Req(sources, ziel)), prompt);

            Assert.Equal(JobState.Failed, job.State);
            Assert.Equal(FsError.NetworkUnreachable, Assert.Single(prompt.Errors).Error);
            // am Ziel nur die fertig verschobenen Dateien – keine Teildatei, schon gar nicht unter dem endgültigen Namen
            Assert.Equal(new[] { "f1.bin:1500000", "f2.bin:1500000" }, TempTree.Snapshot(ziel));
            Assert.Equal(data[0], File.ReadAllBytes(Path.Combine(ziel, "f1.bin")));
            Assert.Equal(data[1], File.ReadAllBytes(Path.Combine(ziel, "f2.bin")));
            // Quellen: verschobene weg, die unterbrochene und die übrigen unberührt
            Assert.False(File.Exists(sources[0]));
            Assert.False(File.Exists(sources[1]));
            for (int i = 2; i < 5; i++) Assert.Equal(data[i], File.ReadAllBytes(sources[i]));
            Assert.Equal(-1, r.IndexOf(nameof(IFileSystem.DeleteFile), sources[2]));
        }

        [Fact]
        public async Task Move_CrossVolume_TopLevelFolderLink_NotMoved_TargetIntact()
        {
            using var t = new TempTree("aitri-move-");
            string echt = t.Dir("echt");
            t.File("echt/wichtig.txt", "wichtig");
            t.Dir("quelle");
            string link = t.P("quelle/Link");
            Junction(link, echt);
            string ziel = t.Dir("ziel");
            var r = new Recorder(sameVolume: false);

            var job = await Run(new MoveJob(r.P, Req([link], ziel)), new ScriptedPrompt());

            Assert.Equal(JobState.DoneWithIssues, job.State);
            var issue = Assert.Single(job.Issues);
            Assert.Equal(link, issue.Path, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(L.T("Ordnerverknüpfung wird über Laufwerke nicht verschoben"), issue.Message);
            Assert.True(Directory.Exists(link));
            Assert.Equal("wichtig", Text(Path.Combine(echt, "wichtig.txt")));
            Assert.Empty(Directory.EnumerateFileSystemEntries(ziel));
            Assert.Equal(0, r.Fs.Calls(nameof(IFileSystem.DeleteFile)));
            Assert.Equal(0, r.Fs.Calls(nameof(IFileSystem.DeleteEmptyDirectory)));
        }

        [Fact]
        public void Titles_NameTargetOrItems()
        {
            var p = TestPlatform.Windows();
            Assert.Equal(L.F("Verschieben nach {0}", "Z"), new MoveJob(p, Req(["x"], "Z")).Title);
            Assert.Equal(L.F("In den Papierkorb: {0}", "a.txt"), new DeleteJob(p, [Path.Combine("C:" + Path.DirectorySeparatorChar, "d", "a.txt")], false).Title);
            Assert.Equal(L.F("Endgültig löschen: {0}", L.F("{0} Elemente", 2)), new DeleteJob(p, ["C:\\a", "C:\\b"], true).Title);
        }

        // ---------- Löschen ----------

        [Fact]
        public async Task Delete_Recycle_FilesGone()
        {
            // landet im echten Papierkorb: einziger Test dieser Art hier, Name nach Absprache
            using var t = new TempTree("aitri-del-");
            string f = t.File("aitri-test-" + Guid.NewGuid().ToString("N") + ".txt", "weg damit");

            var job = await Run(new DeleteJob(TestPlatform.Windows(), [f], permanent: false), new ScriptedPrompt());

            Assert.Equal(JobState.Done, job.State);
            Assert.False(File.Exists(f));
        }

        [Fact]
        public async Task Delete_Recycle_InBlocksOf200_RetryOnlyFailedPath()
        {
            using var t = new TempTree("aitri-del-");
            var shell = new StubShell(TestPlatform.Windows().Shell);
            // gibt es nicht: der Ersatz-Papierkorb fasst ohnehin nichts an
            var paths = Enumerable.Range(0, 450).Select(i => t.P($"x{i:D3}.txt")).ToList();
            string bad = paths[250];
            int badCalls = 0;
            shell.RecycleFunc = ps => ps.Contains(bad) && badCalls++ == 0
                ? new[] { new RecycleFailure(bad, FsError.InUse, "gesperrt") }
                : Array.Empty<RecycleFailure>();
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.Retry);

            var job = await Run(new DeleteJob(new TestPlatform(TestPlatform.Windows().Fs, shell), paths, permanent: false), prompt);

            Assert.Equal(JobState.Done, job.State);
            var e = Assert.Single(prompt.Errors);
            Assert.Equal((bad, FsError.InUse, "gesperrt"), (e.Path, e.Error, e.Message));
            var calls = shell.RecycleCalls;
            Assert.Equal(new[] { 200, 200, 1, 50 }, calls.Select(c => c.Length));
            Assert.Equal(paths.Take(200), calls[0]);
            Assert.Equal(paths.Skip(200).Take(200), calls[1]);
            Assert.Equal(new[] { bad }, calls[2]);                     // Wiederholen: nur der gescheiterte Pfad
            Assert.Equal(paths.Skip(400), calls[3]);
            Assert.Equal(450, job.Progress.FilesDone);
        }

        [Fact]
        public async Task Delete_Recycle_FailureSkipped_ItemStays_NeverDeletedPermanently()
        {
            using var t = new TempTree("aitri-del-");
            string f = t.File("bleibt.txt", "x");
            string d = t.Dir("Ordner");
            t.File("Ordner/y.txt", "y");
            var r = new Recorder(shell: new StubShell(TestPlatform.Windows().Shell)
            {
                RecycleFunc = ps => ps.Select(p => new RecycleFailure(p, FsError.Other, "Kein Papierkorb")).ToArray(),
            });
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.Skip);

            var job = await Run(new DeleteJob(r.P, [f, d], permanent: false), prompt);

            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Equal(2, prompt.Errors.Count);
            Assert.Equal(new[] { (f, "Kein Papierkorb"), (d, "Kein Papierkorb") }, job.Issues.Select(i => (i.Path, i.Message)));
            Assert.True(File.Exists(f));
            Assert.True(File.Exists(Path.Combine(d, "y.txt")));
            Assert.Equal(0, r.Fs.Calls(nameof(IFileSystem.DeleteFile)));
            Assert.Equal(0, r.Fs.Calls(nameof(IFileSystem.DeleteEmptyDirectory)));
        }

        [Fact]
        public async Task Delete_Permanent_TreeRemoved()
        {
            using var t = new TempTree("aitri-del-");
            string baum = t.Dir("Baum");
            t.File("Baum/a.txt", "a");
            t.File("Baum/sub/b.txt", "b");
            t.File("Baum/sub/tief/c.txt", "c");
            string nurlesen = t.File("Baum/sub/nurlesen.txt", "r");
            string versteckt = t.File("Baum/versteckt.txt", "h");
            File.SetAttributes(nurlesen, FileAttributes.ReadOnly);
            File.SetAttributes(versteckt, FileAttributes.Hidden);
            t.Dir("Baum/leer");
            t.Dir("Baum/sub/leer2");
            string einzeln = t.File("einzeln.txt", "e");
            var shell = new StubShell(TestPlatform.Windows().Shell) { RecycleFunc = _ => throw new InvalidOperationException("kein Papierkorb erwartet") };
            var r = new Recorder(shell: shell);

            var job = await Run(new DeleteJob(r.P, [baum, einzeln], permanent: true), new ScriptedPrompt());

            Assert.Equal(JobState.Done, job.State);
            Assert.Empty(job.Issues);
            Assert.Empty(Directory.EnumerateFileSystemEntries(t.Root));
            Assert.Empty(shell.RecycleCalls);
            // erst alle Dateien, dann die Ordner – jeder Ordner vor seinem übergeordneten
            var deletes = r.Log.Where(c => c.Method is nameof(IFileSystem.DeleteFile) or nameof(IFileSystem.DeleteEmptyDirectory)).ToList();
            Assert.Equal(6, deletes.Count(c => c.Method == nameof(IFileSystem.DeleteFile)));
            int lastFile = deletes.FindLastIndex(c => c.Method == nameof(IFileSystem.DeleteFile));
            int firstDir = deletes.FindIndex(c => c.Method == nameof(IFileSystem.DeleteEmptyDirectory));
            Assert.True(lastFile < firstDir, "Ordner vor Dateien gelöscht");
            var dirs = deletes.Where(c => c.Method == nameof(IFileSystem.DeleteEmptyDirectory)).Select(c => c.Path).ToList();
            Assert.Equal(5, dirs.Count);                    // Baum, sub, tief, leer, leer2
            for (int i = 0; i < dirs.Count; i++)
                for (int j = i + 1; j < dirs.Count; j++)
                    Assert.False(FsPath.IsSameOrInside(dirs[i], dirs[j], StringComparer.OrdinalIgnoreCase), dirs[j] + " nach " + dirs[i]);
            var pr = job.Progress;
            Assert.Equal(pr.FilesTotal, pr.FilesDone);
            Assert.Equal(pr.BytesTotal, pr.BytesDone);
        }

        [Fact]
        public async Task Delete_Permanent_FolderJunction_RemovesLinkOnly_TargetIntact()
        {
            using var t = new TempTree("aitri-del-");
            string echt = t.Dir("echt");
            t.File("echt/wichtig.txt", "wichtig");
            t.File("echt/unter/auch.txt", "auch");
            string baum = t.Dir("Baum");
            t.File("Baum/a.txt", "a");
            Junction(t.P("Baum/Link"), echt);
            string link2 = t.P("Link2");
            Junction(link2, echt);           // selbst als oberster Eintrag gewählt

            var job = await Run(new DeleteJob(TestPlatform.Windows(), [baum, link2], permanent: true), new ScriptedPrompt());

            Assert.Equal(JobState.Done, job.State);
            Assert.False(Directory.Exists(baum));
            Assert.False(Directory.Exists(link2));
            Assert.Equal("wichtig", Text(Path.Combine(echt, "wichtig.txt")));
            Assert.Equal("auch", Text(Path.Combine(echt, "unter", "auch.txt")));
        }

        [Fact]
        public async Task Delete_Permanent_LockedFile_Skip_ParentsKept_RestDeleted()
        {
            using var t = new TempTree("aitri-del-");
            string baum = t.Dir("Baum");
            string gesperrt = t.File("Baum/sub/gesperrt.txt", "x");
            string frei = t.File("Baum/sub/frei.txt", "y");
            string b = t.File("Baum/b.txt", "b");
            string leer = t.Dir("Baum/leer");
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.Skip);
            Job job;
            using (new FileStream(gesperrt, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                job = await Run(new DeleteJob(TestPlatform.Windows(), [baum], permanent: true), prompt);
            }

            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Equal(FsError.InUse, Assert.Single(prompt.Errors).Error);        // keine Folgefragen für die nicht leeren Ordner darüber
            Assert.Equal(gesperrt, Assert.Single(job.Issues).Path, StringComparer.OrdinalIgnoreCase);
            Assert.True(File.Exists(gesperrt));
            Assert.False(File.Exists(frei));
            Assert.False(File.Exists(b));
            Assert.False(Directory.Exists(leer));
            Assert.Equal(new[] { "sub/", "sub\\gesperrt.txt:1" }, TempTree.Snapshot(baum));
        }

        [Fact]
        public async Task Delete_RootOrRelativePath_Rejected_NothingTouched()
        {
            var fs = new FaultyFileSystem(new FakeFileSystem());
            int fsCalls = 0;
            fs.BeforeCall = (_, _) => Interlocked.Increment(ref fsCalls);
            var shell = new StubShell(new FakeShell()) { RecycleFunc = _ => Array.Empty<RecycleFailure>() };
            var p = new TestPlatform(fs, shell);
            string root = Path.GetPathRoot(Path.GetTempPath())!;

            foreach (bool permanent in new[] { true, false })
                foreach (var paths in new[] { new[] { root }, new[] { "relativ" + Path.DirectorySeparatorChar + "x.txt" }, new[] { Path.Combine(root, "ok.txt"), "" },
                             new[] { root.Substring(0, 2) + "x.txt" } })     // "C:x.txt": Laufwerk ohne Trennzeichen
                {
                    var job = await Run(new DeleteJob(p, paths, permanent), new ScriptedPrompt());
                    Assert.Equal(JobState.Failed, job.State);
                    Assert.NotEmpty(job.Issues);
                }

            Assert.Equal(0, fsCalls);
            Assert.Empty(shell.RecycleCalls);
        }

        [Fact]
        public void Measure_CountsFilesFoldersBytes()
        {
            using var t = new TempTree("aitri-del-");
            string einzeln = t.File("einzeln.txt", new byte[3]);
            string d = t.Dir("D");
            t.File("D/a.bin", new byte[5]);
            t.File("D/b.bin", new byte[7]);
            t.File("D/sub/c.bin", new byte[11]);
            string leer = t.Dir("Leer");
            string echt = t.Dir("echt");
            t.File("echt/gross.bin", new byte[1000]);
            Junction(t.P("D/Link"), echt);           // zählt als Ordner, wird nicht durchlaufen

            var s = DeleteJob.Measure(TestPlatform.Windows().Fs, [einzeln, d, leer, t.P("fehlt.txt")], Ct);

            // Dateien: einzeln, a, b, c; Ordner: D, sub, Link, Leer; Bytes: 3 + 5 + 7 + 11
            Assert.Equal((4, 4, 26L), (s.Files, s.Folders, s.Bytes));
            Assert.Equal(new[] { FsPath.Name(einzeln), FsPath.Name(d), "Leer", "fehlt.txt" }, s.Names);   // Namen der gewählten Pfade, auch fehlende

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => DeleteJob.Measure(TestPlatform.Windows().Fs, [d], cts.Token));
        }
    }
}
