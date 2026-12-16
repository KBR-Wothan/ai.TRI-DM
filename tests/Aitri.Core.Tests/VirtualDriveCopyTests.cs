using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Kopieren und Verschieben auf Laufwerke eines virtuellen Dateisystems (Cloud-Einbindungen wie CloudMounter): sie können einzelne
    /// Schritte nicht (Fehler 1 „Unzulässige Funktion“ → <see cref="FsError.NotSupported"/>). Nachgestellt mit <see cref="FaultyFileSystem"/>
    /// am echten Dateisystem (Temp-Ordner). Immer gilt: Erfolg nur mit allen Byte unter dem endgültigen Namen, nie eine halbe Datei unter
    /// dem endgültigen Namen, die Quelle eines Verschiebens nur nach nachgewiesen vollständigem Ziel gelöscht.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class VirtualDriveCopyTests
    {
        public VirtualDriveCopyTests() => L.Init("de");

        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
        static readonly DateTime T0 = new(2021, 3, 4, 5, 6, 8, DateTimeKind.Utc);

        static CopyRequest Req(IEnumerable<string> sources, string target, bool move = false, bool verify = false)
            => new(sources.ToList(), target, new CopyDefaults { Verify = verify }, Move: move, StartNow: false);

        static async Task<Job> Run(Job job, IJobPrompt prompt)
        {
            var queue = new JobQueue(prompt, TimeSpan.FromMilliseconds(100));
            queue.Enqueue(job);
            await job.Completion.WaitAsync(Timeout, TestContext.Current.CancellationToken);
            return job;
        }

        /// <summary>Echtes Dateisystem mit Fehlern; alle Aufrufe (Methode, Pfad) der Reihe nach in <paramref name="log"/>.</summary>
        static (FaultyFileSystem Fs, IPlatform P) Faulty(List<(string Method, string Path)>? log = null, bool? sameVolume = null)
        {
            var win = TestPlatform.Windows();
            var fs = new FaultyFileSystem(win.Fs) { SameVolumeResult = sameVolume };
            if (log != null) fs.BeforeCall = (m, p) => { lock (log) log.Add((m, p)); };
            return (fs, new TestPlatform(fs, win.Shell));
        }

        static int IndexOf(List<(string Method, string Path)> log, string method, string path)
        {
            lock (log) return log.FindIndex(c => c.Method == method && string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase));
        }

        // ---------- Zuordnung der Fehlercodes ----------

        [Fact]
        public void Classify_IOExceptionWithInvalidFunction_IsNotSupported_WithReadableMessage()
        {
            foreach (int code in new[] { 1, 50, 120 })
            {
                var fe = JobErrors.Classify(new IOException("Unzulässige Funktion.", unchecked((int)0x80070000) | code), @"Y:\a.txt");
                Assert.NotNull(fe);
                Assert.Equal(FsError.NotSupported, fe!.Error);
                Assert.Equal(FsErrors.NotSupportedMessage(code), fe.Message);
            }
            Assert.Equal(FsError.Other, JobErrors.Classify(new IOException("x", unchecked((int)0x80070057)), "p")!.Error);   // 87 bleibt allgemein
        }

        // ---------- Zeiten/Attribute ----------

        /// <summary>Typischer Fall: das zweite Öffnen geht nicht, die Zeiten über den Schreibstrom schon – dann stimmt alles, kein Hinweis.</summary>
        [Fact]
        public async Task SetMetadataNotSupported_Persistent_TimesFromWriteHandle_NoWarning()
        {
            using var t = new TempTree();
            string a = t.File("quelle/a.txt", "alpha", T0), b = t.File("quelle/b.txt", "beta", T0.AddHours(1));
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty();
            fs.FailAt(nameof(IFileSystem.SetMetadata), 1, FsError.NotSupported, persistent: true);
            var prompt = new ScriptedPrompt();

            var job = await Run(new CopyJob(p, Req([a, b], ziel)), prompt);

            Assert.Empty(prompt.Errors);
            Assert.Equal(JobState.Done, job.State);
            Assert.Empty(job.Issues);
            Assert.Equal("alpha", File.ReadAllText(Path.Combine(ziel, "a.txt")));
            Assert.Equal("beta", File.ReadAllText(Path.Combine(ziel, "b.txt")));
            // die Zeiten kamen über den Schreibstrom (wie beim Explorer), nicht über das zweite Öffnen
            Assert.Equal(T0, File.GetLastWriteTimeUtc(Path.Combine(ziel, "a.txt")));
            Assert.Equal((FileAttributes)0, File.GetAttributes(Path.Combine(ziel, "a.txt")) & FileAttributes.Hidden);
            Assert.Empty(TempTree.PartFiles(ziel));
        }

        /// <summary>Weder Zeiten über den Schreibstrom noch danach: genau ein Hinweis „Zeiten …“ für den ganzen Auftrag, die Daten sind vollständig.</summary>
        [Fact]
        public async Task TimesNotSupportedAnywhere_OneTimesWarning()
        {
            using var t = new TempTree();
            string a = t.File("quelle/a.txt", "alpha", T0), b = t.File("quelle/b.txt", "beta", T0);
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty();
            fs.FailAt(nameof(IFileSystem.SetMetadata), 1, FsError.NotSupported, persistent: true);
            fs.FailAt(nameof(IFileSystem.SetTimes), 1, FsError.NotSupported, persistent: true);

            var job = await Run(new CopyJob(p, Req([a, b], ziel)), new ScriptedPrompt());

            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Equal(FileCopier.TimesNotKeptText, Assert.Single(job.Issues).Message);
            Assert.Equal("alpha", File.ReadAllText(Path.Combine(ziel, "a.txt")));
            Assert.Equal("beta", File.ReadAllText(Path.Combine(ziel, "b.txt")));
        }

        /// <summary>Zeiten über den Schreibstrom gesetzt, der Schreibschutz der Quelle aber nicht: nur der Hinweis „Attribute …“.</summary>
        [Fact]
        public async Task AttributesNotSupported_TimesKept_OneAttributesWarning()
        {
            using var t = new TempTree();
            string a = t.File("quelle/a.txt", "alpha", T0);
            File.SetAttributes(a, FileAttributes.ReadOnly);
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty();
            fs.FailAt(nameof(IFileSystem.SetMetadata), 1, FsError.NotSupported, persistent: true);

            var job = await Run(new CopyJob(p, Req([a], ziel)), new ScriptedPrompt());

            Assert.Equal(FileCopier.AttributesNotKeptText, Assert.Single(job.Issues).Message);
            Assert.Equal(T0, File.GetLastWriteTimeUtc(Path.Combine(ziel, "a.txt")));
            File.SetAttributes(a, FileAttributes.Normal);
        }

        /// <summary>Weder Zeiten noch Schreibschutz: der gemeinsame Hinweis „Zeiten/Attribute …“.</summary>
        [Fact]
        public async Task TimesAndAttributesNotSupported_CombinedWarning()
        {
            using var t = new TempTree();
            string a = t.File("quelle/a.txt", "alpha", T0);
            File.SetAttributes(a, FileAttributes.ReadOnly);
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty();
            fs.FailAt(nameof(IFileSystem.SetMetadata), 1, FsError.NotSupported, persistent: true);
            fs.FailAt(nameof(IFileSystem.SetTimes), 1, FsError.NotSupported, persistent: true);

            var job = await Run(new CopyJob(p, Req([a], ziel)), new ScriptedPrompt());

            Assert.Equal(FileCopier.MetadataNotKeptText, Assert.Single(job.Issues).Message);
            Assert.Equal("alpha", File.ReadAllText(Path.Combine(ziel, "a.txt")));
            File.SetAttributes(a, FileAttributes.Normal);
        }

        [Fact]
        public async Task SetMetadataNotSupported_OnlyHideStep_NoWarning_NothingHidden()
        {
            using var t = new TempTree();
            string a = t.File("quelle/a.txt", "alpha", T0);
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty();
            fs.FailAt(nameof(IFileSystem.SetMetadata), 1, FsError.NotSupported);     // nur das Verstecken der Teildatei

            var job = await Run(new CopyJob(p, Req([a], ziel)), new ScriptedPrompt());

            Assert.Equal(JobState.Done, job.State);
            Assert.Empty(job.Issues);
            string dst = Path.Combine(ziel, "a.txt");
            Assert.Equal("alpha", File.ReadAllText(dst));
            Assert.Equal((FileAttributes)0, File.GetAttributes(dst) & FileAttributes.Hidden);
        }

        // ---------- Schreiben bis auf den Datenträger ----------

        [Fact]
        public async Task FlushNotSupported_Move_SourceDeletedOnlyAfterVerifiedHash()
        {
            using var t = new TempTree();
            byte[] data = TempTree.Random(2_500_000, 11);
            string src = t.File("quelle/gross.bin", data);
            string ziel = t.Dir("ziel");
            var log = new List<(string, string)>();
            var (fs, p) = Faulty(log, sameVolume: false);
            fs.FailAt("Flush", 1, FsError.NotSupported, persistent: true);

            var job = await Run(new MoveJob(p, Req([src], ziel, move: true)), new ScriptedPrompt());

            Assert.Equal(JobState.Done, job.State);
            string dst = Path.Combine(ziel, "gross.bin");
            Assert.Equal(data, File.ReadAllBytes(dst));
            Assert.False(File.Exists(src));
            string part = FileCopier.PartPath(ziel, "gross.bin", job.Id);
            int readBack = IndexOf(log, nameof(IFileSystem.OpenRead), part), delete = IndexOf(log, nameof(IFileSystem.DeleteFile), src);
            Assert.True(readBack >= 0 && readBack < delete, $"Prüfsumme der Kopie {readBack}, Löschen der Quelle {delete}");
            Assert.Empty(TempTree.PartFiles(ziel));
        }

        [Fact]
        public async Task FlushNotSupported_Move_CorruptCopy_SourceKept_NoTarget()
        {
            using var t = new TempTree();
            byte[] data = TempTree.Random(2_500_000, 12);
            string src = t.File("quelle/gross.bin", data);
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty(sameVolume: false);
            fs.FailAt("Flush", 1, FsError.NotSupported, persistent: true);
            fs.CorruptWriteNo = 2;
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.Skip);

            var job = await Run(new MoveJob(p, Req([src], ziel, move: true)), prompt);

            var e = Assert.Single(prompt.Errors);
            Assert.Equal(L.T("Prüfsumme stimmt nicht"), e.Message);
            Assert.Equal(FileCopier.StepDetail(CopyStep.Verify), e.Detail);
            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Equal(data, File.ReadAllBytes(src));
            Assert.Empty(TempTree.Snapshot(ziel));
        }

        // ---------- Umbenennen ----------

        [Fact]
        public async Task RenameNotSupported_Once_RetrySucceeds_NoPrompt()
        {
            using var t = new TempTree();
            string a = t.File("quelle/a.txt", "inhalt");
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty();
            fs.FailAt(nameof(IFileSystem.Rename), 1, FsError.NotSupported);
            var prompt = new ScriptedPrompt();

            var job = await Run(new CopyJob(p, Req([a], ziel)), prompt);

            Assert.Equal(JobState.Done, job.State);
            Assert.Empty(prompt.Errors);
            Assert.Empty(job.Issues);
            Assert.Equal(new[] { "a.txt:6" }, TempTree.Snapshot(ziel));
            Assert.Equal(2, fs.Renames.Count);
        }

        [Fact]
        public async Task RenameNotSupported_Persistent_DirectWriteFallback_NoPartNoPartial()
        {
            using var t = new TempTree();
            byte[] big = TempTree.Random(2_500_000, 13);
            string a = t.File("quelle/a.bin", big, T0), b = t.File("quelle/b.txt", "beta", T0);
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty();
            fs.FailAt(nameof(IFileSystem.Rename), 1, FsError.NotSupported, persistent: true);
            var prompt = new ScriptedPrompt();

            var job = await Run(new CopyJob(p, Req([a, b], ziel, verify: true)), prompt);

            Assert.Empty(prompt.Errors);
            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(big, File.ReadAllBytes(Path.Combine(ziel, "a.bin")));
            Assert.Equal("beta", File.ReadAllText(Path.Combine(ziel, "b.txt")));
            Assert.Equal(T0, File.GetLastWriteTimeUtc(Path.Combine(ziel, "b.txt")));
            Assert.Empty(TempTree.PartFiles(ziel));
            Assert.Equal(new[] { "a.bin:2500000", "b.txt:4" }, TempTree.Snapshot(ziel));
            // erste Datei: ein Versuch und drei Wiederholungen; danach schreibt der Auftrag auf diesem Laufwerk direkt
            Assert.Equal(4, fs.Renames.Count);
            var pr = job.Progress;
            Assert.Equal(pr.BytesTotal, pr.BytesDone);
        }

        [Fact]
        public async Task RenameNotSupported_Persistent_Move_SourceDeletedAfterCompleteTarget()
        {
            using var t = new TempTree();
            byte[] data = TempTree.Random(1_500_000, 14);
            string src = t.File("quelle/a.bin", data);
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty(sameVolume: false);
            fs.FailAt(nameof(IFileSystem.Rename), 1, FsError.NotSupported, persistent: true);

            var job = await Run(new MoveJob(p, Req([src], ziel, move: true)), new ScriptedPrompt());

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(data, File.ReadAllBytes(Path.Combine(ziel, "a.bin")));
            Assert.False(File.Exists(src));
            Assert.Empty(TempTree.PartFiles(ziel));
        }

        [Fact]
        public async Task RenameNotSupported_Overwrite_KeepsOldTarget_ErrorNamesRenameStep()
        {
            using var t = new TempTree();
            string a = t.File("quelle/a.txt", "neu");
            string ziel = t.Dir("ziel");
            string alt = t.File("ziel/a.txt", "alt");
            var (fs, p) = Faulty();
            fs.FailAt(nameof(IFileSystem.Rename), 1, FsError.NotSupported, persistent: true);
            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.Overwrite).Error(ErrorAnswer.Skip);

            var job = await Run(new CopyJob(p, Req([a], ziel)), prompt);

            var e = Assert.Single(prompt.Errors);
            Assert.Equal(FsError.NotSupported, e.Error);
            Assert.Equal(FileCopier.StepDetail(CopyStep.Rename), e.Detail);
            Assert.Equal(FsErrors.CopyNotSupportedMessage(1), e.Message);          // beim Kopieren mit der typischen Ursache
            Assert.Equal(Path.Combine(ziel, "a.txt"), e.Path, StringComparer.OrdinalIgnoreCase);
            Assert.Equal("alt", File.ReadAllText(alt));             // nie erst löschen, dann schreiben
            Assert.Empty(TempTree.PartFiles(ziel));
            Assert.Equal(JobState.DoneWithIssues, job.State);
        }

        // ---------- Schreiben scheitert ----------

        [Fact]
        public async Task WriteFailsMidway_NoTarget_ErrorNamesWriteStep()
        {
            using var t = new TempTree();
            string a = t.File("quelle/a.bin", TempTree.Random(3_000_000, 15));
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty();
            fs.OnWrite = n => { if (n == 2) throw new FsException(FsError.NotSupported, Path.Combine(ziel, "x"), "Testfehler"); };
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.Skip);

            var job = await Run(new CopyJob(p, Req([a], ziel)), prompt);

            var e = Assert.Single(prompt.Errors);
            Assert.Equal(FileCopier.StepDetail(CopyStep.Write), e.Detail);
            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Empty(TempTree.Snapshot(ziel));
        }

        [Fact]
        public async Task DirectWriteFallback_WriteFailsMidway_PartialTargetRemoved()
        {
            using var t = new TempTree();
            string a = t.File("quelle/a.bin", TempTree.Random(3_000_000, 16));
            string ziel = t.Dir("ziel");
            var (fs, p) = Faulty();
            fs.FailAt(nameof(IFileSystem.Rename), 1, FsError.NotSupported, persistent: true);
            // Teildatei: Schreibaufrufe 1–3; direkt unter dem endgültigen Namen: 4–6, der zweite davon scheitert
            fs.OnWrite = n => { if (n == 5) throw new FsException(FsError.DiskFull, Path.Combine(ziel, "a.bin"), "Testfehler"); };
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.Skip);

            var job = await Run(new CopyJob(p, Req([a], ziel)), prompt);

            var e = Assert.Single(prompt.Errors);
            Assert.Equal(FsError.DiskFull, e.Error);
            Assert.Equal(FileCopier.StepDetail(CopyStep.Write), e.Detail);
            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Empty(TempTree.Snapshot(ziel));
            Assert.True(File.Exists(a));
        }
    }
}
