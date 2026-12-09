using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    public class LoaderTests
    {
        static readonly string Root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "aitri-fake");
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        [Fact]
        public async Task Load_FirstChunkWithin100ms_For100kEntries()
        {
            var fs = new FakeFileSystem().AddMany(Root, 100_000);
            var loader = new DirectoryLoader(fs, TimeSpan.FromSeconds(3), 2000);
            // Aufwärmen, damit die Messung nicht das JIT-Übersetzen enthält
            await loader.LoadAsync(Root, _ => { }, () => { }, Ct);

            var sw = Stopwatch.StartNew();
            long firstMs = -1;
            int total = 0, chunks = 0;
            await loader.LoadAsync(Root, c =>
            {
                if (firstMs < 0) firstMs = sw.ElapsedMilliseconds;
                total += c.Count; chunks++;
            }, () => { }, Ct);

            Assert.InRange(firstMs, 0, 99);
            Assert.Equal(100_000, total);
            Assert.True(chunks > 2, "in Blöcken geliefert");
        }

        [Fact]
        public async Task Load_ChunkSizes_FirstUpTo500ThenChunkSize()
        {
            var fs = new FakeFileSystem().AddMany(Root, 5000);
            var loader = new DirectoryLoader(fs, TimeSpan.FromSeconds(3), 1000);
            var sizes = new List<int>();
            await loader.LoadAsync(Root, c => sizes.Add(c.Count), () => { }, Ct);
            Assert.Equal(5000, sizes.Sum());
            Assert.True(sizes[0] <= 500, "erster Block " + sizes[0]);
            Assert.All(sizes.Skip(1), s => Assert.True(s <= 1000));
        }

        [Fact]
        public async Task Load_EmptyDir_DeliversOneEmptyChunk()
        {
            var fs = new FakeFileSystem().AddDir(Root);
            var loader = new DirectoryLoader(fs, TimeSpan.FromSeconds(3), 2000);
            var sizes = new List<int>();
            await loader.LoadAsync(Root, c => sizes.Add(c.Count), () => { }, Ct);
            Assert.Equal(new[] { 0 }, sizes);
        }

        [Fact]
        public async Task Load_MissingDir_ThrowsFsException_WithoutChunk()
        {
            var fs = new FakeFileSystem();
            var loader = new DirectoryLoader(fs, TimeSpan.FromSeconds(3), 2000);
            int chunks = 0;
            var ex = await Assert.ThrowsAsync<FsException>(() => loader.LoadAsync(Root, _ => chunks++, () => { }, Ct));
            Assert.Equal(FsError.NotFound, ex.Error);
            Assert.Equal(0, chunks);
        }

        [Fact]
        public async Task Load_SlowDir_CallsOnSlowAfter3s_StaysCancellable()
        {
            // 3 s des Programms, hier verkürzt auf 150 ms; je Eintrag 40 ms, also dauert der Ordner viel länger
            var fs = new FakeFileSystem().AddMany(Root, 200);
            fs.Delay(Root, 40);
            var loader = new DirectoryLoader(fs, TimeSpan.FromMilliseconds(150), 2000);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            using var slow = new ManualResetEventSlim();
            int slowCalls = 0;
            var task = loader.LoadAsync(Root, _ => { }, () => { Interlocked.Increment(ref slowCalls); slow.Set(); }, cts.Token);

            Assert.True(slow.Wait(5000, Ct), "onSlow kam nicht");
            Assert.False(task.IsCompleted, "Ordner sollte noch laden");
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(5), Ct));
            await Task.Delay(300, Ct);
            Assert.Equal(1, slowCalls);
        }

        [Fact]
        public async Task Load_FastDir_NeverCallsOnSlow()
        {
            var fs = new FakeFileSystem().AddMany(Root, 10);
            var loader = new DirectoryLoader(fs, TimeSpan.FromMilliseconds(100), 2000);
            int slowCalls = 0;
            await loader.LoadAsync(Root, _ => { }, () => Interlocked.Increment(ref slowCalls), Ct);
            await Task.Delay(300, Ct);
            Assert.Equal(0, slowCalls);
        }

        [Fact]
        public async Task Load_BlockedDir_CancelStopsPromptly()
        {
            var fs = new FakeFileSystem().AddMany(Root, 10);
            fs.Block(Root);
            var loader = new DirectoryLoader(fs, TimeSpan.FromSeconds(3), 2000);
            using var cts = new CancellationTokenSource();
            var task = loader.LoadAsync(Root, _ => { }, () => { }, cts.Token);
            await Task.Delay(50, Ct);
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        }

        // ---- NavHistory ----

        [Fact]
        public void History_BackForward()
        {
            var h = new NavHistory();
            Assert.False(h.CanBack);
            Assert.False(h.CanForward);
            Assert.Null(h.Back());
            h.Visit("a"); h.Visit("b"); h.Visit("c");
            Assert.True(h.CanBack);
            Assert.False(h.CanForward);
            Assert.Equal("b", h.Back());
            Assert.Equal("a", h.Back());
            Assert.Null(h.Back());
            Assert.True(h.CanForward);
            Assert.Equal("b", h.Forward());
            h.Visit("x");                      // verwirft "c"
            Assert.False(h.CanForward);
            Assert.Equal("b", h.Back());
        }

        [Fact]
        public void History_SameFolderTwice_CountsOnce_AndIgnoresCase()
        {
            var h = new NavHistory();
            h.Visit("a"); h.Visit("A");
            Assert.False(h.CanBack);
        }

        [Fact]
        public void History_KeepsAtMost50()
        {
            var h = new NavHistory();
            for (int i = 0; i < 80; i++) h.Visit("p" + i);
            int back = 0;
            while (h.Back() != null) back++;
            Assert.Equal(49, back);
            Assert.Equal(50, h.Count);
        }
    }
}
