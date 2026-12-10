using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    public class FolderSummaryTests
    {
        static FileEntry Link(string name, bool dir) => new()
        {
            Name = name, Kind = dir ? EntryKind.Directory : EntryKind.File, Size = 777, IsLink = true,
        };

        [Fact]
        public async Task Measure_Recursive_SkipsLinks_Cancellable()
        {
            var fs = new FakeFileSystem()
                .AddDir(@"C:\q", FakeFileSystem.File("a.txt", 10), FakeFileSystem.Dir("u"), Link("lnk", dir: true), Link("flnk", dir: false))
                .AddDir(@"C:\q\u", FakeFileSystem.File("b.txt", 100), FakeFileSystem.Dir("v"))
                .AddDir(@"C:\q\u\v", FakeFileSystem.File("c.txt", 1000))
                .AddDir(@"C:\q\lnk", FakeFileSystem.File("nie.txt", 5));   // hinter der Verknüpfung: darf nicht gezählt werden

            var r = await FolderSummary.MeasureAsync(fs, @"C:\q", CancellationToken.None);

            // Dateien: a, b, c und die Datei-Verknüpfung (zählt als Eintrag, ihre Größe nicht); Ordner: u, v – die Ordner-Verknüpfung wird nicht betreten
            Assert.Equal((4, 2, 1110L, false), (r.Files, r.Folders, r.Bytes, r.Incomplete));

            // abbrechbar: Lesen hängt in einem Unterordner, Abbruch beendet die Messung
            var gate = fs.Block(@"C:\q\u");
            using var cts = new CancellationTokenSource();
            Task<(int Files, int Folders, long Bytes, bool Incomplete)> run = FolderSummary.MeasureAsync(fs, @"C:\q", cts.Token);
            await Task.Delay(100, TestContext.Current.CancellationToken);
            Assert.False(run.IsCompleted);
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
            gate.Set();
        }

        [Fact]
        public void Measure_RunsOffCallingThread()
        {
            var fs = new FakeFileSystem().AddDir(@"C:\q", FakeFileSystem.File("a", 1));
            // eigener Thread: ein Pool-Thread kann die Arbeit nach dem await selbst übernehmen und wäre dann kein Beleg
            int me = -1;
            var caller = new Thread(() => { me = Environment.CurrentManagedThreadId; FolderSummary.MeasureAsync(fs, @"C:\q", CancellationToken.None).GetAwaiter().GetResult(); });
            caller.Start();
            caller.Join();
            Assert.DoesNotContain(me, fs.EnumerateThreads);
            Assert.NotEmpty(fs.EnumerateThreads);
        }

        [Fact]
        public async Task Measure_SubfolderFails_Incomplete_NotAbort()
        {
            var fs = new FakeFileSystem()
                .AddDir(@"C:\q", FakeFileSystem.File("a", 10), FakeFileSystem.Dir("zu"), FakeFileSystem.Dir("ok"))
                .AddDir(@"C:\q\zu")
                .AddDir(@"C:\q\ok", FakeFileSystem.File("b", 20));
            fs.Fail(@"C:\q\zu");

            var r = await FolderSummary.MeasureAsync(fs, @"C:\q", CancellationToken.None);

            Assert.Equal((2, 2, 30L, true), (r.Files, r.Folders, r.Bytes, r.Incomplete));
        }

        [Fact]
        public async Task Measure_RootUnreadable_Throws()
        {
            var fs = new FakeFileSystem().AddDir(@"C:\q");
            fs.Fail(@"C:\q");
            await Assert.ThrowsAsync<FsException>(() => FolderSummary.MeasureAsync(fs, @"C:\q", CancellationToken.None));
        }
    }
}
