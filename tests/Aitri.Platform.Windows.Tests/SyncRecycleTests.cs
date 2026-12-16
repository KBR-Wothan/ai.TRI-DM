using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Platform.Windows.Tests
{
    /// <summary>
    /// Angleichen mit dem echten Papierkorb (Task 13): Überschreiben legt das alte Ziel zuerst in den Papierkorb des Laufwerks, auf dem der
    /// Temp-Ordner liegt. Hat das Laufwerk keinen Papierkorb, wird übersprungen (<see cref="Assert.Skip(string)"/>). Was der Test im Papierkorb
    /// zurücklässt, holt er am Ende zurück und löscht es endgültig.
    /// </summary>
    public class SyncRecycleTests
    {
        static readonly DateTime T0 = new(2026, 3, 2, 10, 0, 0, DateTimeKind.Utc);

        sealed class SkipAll : IJobPrompt
        {
            public Task<ConflictAnswer> AskConflictAsync(Job j, ConflictInfo c) => Task.FromResult(new ConflictAnswer(ConflictChoice.Skip, true));
            public Task<ErrorAnswer> AskErrorAsync(Job j, ErrorInfo e) => Task.FromResult(ErrorAnswer.Abort);
            public Task<bool> AskLowSpaceAsync(Job j, long missingBytes) => Task.FromResult(false);
        }

        sealed class Platform : IPlatform
        {
            public IFileSystem Fs { get; } = new WinFileSystem();
            public IShell Shell { get; } = new WinShell();
            public ISecretStore Secrets => throw new NotSupportedException();
            public IProcessLauncher Processes => throw new NotSupportedException();
            public ISystemIntegration Integration => throw new NotSupportedException();
            public IEverything? Everything => null;
            public IVolumeWatcher Volumes => NullVolumeWatcher.Instance;
        }

        [Fact]
        public async Task SyncJob_Overwrite_OldTargetInRecycleBin()
        {
            using var t = new TempDir();
            var p = new Platform();
            if (!p.Shell.CanRecycle(t.Path)) Assert.Skip("Das Laufwerk des Temp-Ordners hat keinen Papierkorb");
            string left = t.P("links"), right = t.P("rechts");
            Directory.CreateDirectory(left);
            Directory.CreateDirectory(right);
            string name = "aitri-test-" + Guid.NewGuid().ToString("N") + ".txt";
            string src = Path.Combine(left, name), dst = Path.Combine(right, name);
            File.WriteAllText(src, "neue Fassung");
            File.SetLastWriteTimeUtc(src, T0.AddHours(2));
            File.WriteAllText(dst, "alte Fassung");
            File.SetLastWriteTimeUtc(dst, T0);
            try
            {
                CancellationToken ct = TestContext.Current.CancellationToken;
                IReadOnlyList<CompareRow> rows = await FolderCompare.RunAsync(new FsCompareSide(p.Fs, left), new FsCompareSide(p.Fs, right),
                    new CompareOptions(true, false, false, false, []), null, null, ct);
                IReadOnlyList<SyncItem> items = SyncPlanner.Plan(rows, SyncTemplate.BothComplete);
                Assert.Equal(SyncAction.CopyToRight, Assert.Single(items).Action);
                DateTime before = DateTime.UtcNow;
                var job = new SyncJob(p, left, right, items, undo: null, new CopyDefaults());
                var queue = new JobQueue(new SkipAll(), TimeSpan.FromMilliseconds(100));
                queue.Enqueue(job);
                await job.Completion.WaitAsync(TimeSpan.FromSeconds(60), ct);

                Assert.Equal(JobState.Done, job.State);
                Assert.Equal("neue Fassung", File.ReadAllText(dst));
                Assert.True(p.Shell.CanRestoreFromRecycleBin(dst, before));   // das alte Ziel liegt im Papierkorb
                File.Delete(dst);
                Assert.Null(p.Shell.RestoreFromRecycleBin(dst, before));
                Assert.Equal("alte Fassung", File.ReadAllText(dst));
            }
            finally
            {
                for (int i = 0; i < 20; i++)
                {
                    if (File.Exists(dst)) File.Delete(dst);
                    if (p.Shell.RestoreFromRecycleBin(dst, DateTime.MinValue) != null) break;
                }
                if (File.Exists(dst)) File.Delete(dst);
            }
        }
    }
}
