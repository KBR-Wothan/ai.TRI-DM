using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Leseprozesse für Dokumenttext (Konzept 5.2, F7): höchstens zwei für Indexer und Suche ohne Index zusammen; wartende Anfragen der Suche
    /// kommen vor denen des Indexers dran und laufen mit normaler Priorität, die des Indexers mit niedriger. Die Leser hier warten auf ein Tor je
    /// Datei (kein echter Leseprozess).
    /// </summary>
    public sealed class ReaderPoolTests
    {
        static CancellationToken Ct => TestContext.Current.CancellationToken;
        static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

        /// <summary>Tore je Datei, gestartete Lesevorgänge (mit Priorität des Lesers) und lebende Leser.</summary>
        sealed class Readers
        {
            readonly ConcurrentDictionary<string, TaskCompletionSource> _gates = new();
            int _live, _maxLive, _active, _maxActive;

            public ConcurrentQueue<(string Path, bool Low)> Started { get; } = new();
            public ConcurrentQueue<bool> Created { get; } = new();
            public int MaxLive => Volatile.Read(ref _maxLive);
            public int Live => Volatile.Read(ref _live);
            public int MaxActive => Volatile.Read(ref _maxActive);
            /// <summary>So viele der nächsten Leser scheitern beim Lesen (wie ein Leseprozess, der sich nicht starten lässt).</summary>
            public int FailNext;

            public IIndexTextReader Create(bool low)
            {
                Created.Enqueue(low);
                Max(ref _maxLive, Interlocked.Increment(ref _live));
                return new Reader(this, low, Interlocked.Decrement(ref FailNext) >= 0);
            }

            TaskCompletionSource Gate(string path) => _gates.GetOrAdd(path, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

            public void Open(string path) => Gate(path).TrySetResult();

            static void Max(ref int max, int now)
            {
                int seen;
                while (now > (seen = Volatile.Read(ref max)) && Interlocked.CompareExchange(ref max, now, seen) != seen) { }
            }

            sealed class Reader(Readers owner, bool low, bool fails) : IIndexTextReader, IAsyncDisposable
            {
                int _disposed;

                public async Task<IndexText> ReadAsync(string path, CancellationToken ct)
                {
                    if (fails) throw new FsException(FsError.NotFound, path, "Leseprogramm fehlt");
                    Max(ref owner._maxActive, Interlocked.Increment(ref owner._active));
                    owner.Started.Enqueue((path, low));
                    try
                    {
                        await owner.Gate(path).Task.WaitAsync(ct);
                        return new IndexText(["Text von " + path], Paged: true, Truncated: false, TextState.Indexed, null);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref owner._active);
                    }
                }

                public ValueTask DisposeAsync()
                {
                    if (Interlocked.Exchange(ref _disposed, 1) == 0) Interlocked.Decrement(ref owner._live);
                    return ValueTask.CompletedTask;
                }
            }
        }

        static async Task Until(Func<bool> done, string what)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!done())
            {
                if (sw.Elapsed > Wait) throw new TimeoutException("Nicht erreicht: " + what);
                await Task.Delay(5, Ct);
            }
        }

        [Fact]
        public async Task Pool_AtMostTwoConcurrent_Total()
        {
            var r = new Readers();
            await using var pool = new ReaderPool(r.Create);
            var reads = new List<Task<IndexText>>();
            for (int i = 0; i < 4; i++) reads.Add(pool.ReadAsync("index" + i + ".pdf", interactive: false, Ct));
            for (int i = 0; i < 2; i++) reads.Add(pool.ReadAsync("suche" + i + ".pdf", interactive: true, Ct));

            await Until(() => r.Started.Count == 2, "zwei Lesevorgänge");
            await Task.Delay(100, Ct);
            Assert.Equal(2, r.Started.Count);                       // Indexer und Suche zusammen: zwei
            for (int n = 0; n < 6; n++)
            {
                string path = r.Started.ElementAt(n).Path;
                r.Open(path);
                await Until(() => r.Started.Count >= Math.Min(6, n + 3), "nächster Lesevorgang");
            }
            IndexText[] texts = await Task.WhenAll(reads).WaitAsync(Wait, Ct);
            Assert.Equal("Text von index0.pdf", texts[0].Pages[0]);
            Assert.Equal(2, r.MaxActive);
            Assert.InRange(r.MaxLive, 1, 2);                        // nie mehr als zwei Leser (Prozesse) zugleich
        }

        [Fact]
        public async Task Pool_InteractiveBeforeBackground()
        {
            var r = new Readers();
            await using var pool = new ReaderPool(r.Create);
            Task<IndexText> b1 = pool.ReadAsync("b1.pdf", interactive: false, Ct), b2 = pool.ReadAsync("b2.pdf", interactive: false, Ct);
            await Until(() => r.Started.Count == 2, "beide Plätze belegt");
            Task<IndexText> b3 = pool.ReadAsync("b3.pdf", interactive: false, Ct);   // wartet zuerst …
            await Task.Delay(20, Ct);
            Task<IndexText> i1 = pool.ReadAsync("i1.pdf", interactive: true, Ct);    // … die Suche kommt trotzdem vorher dran
            await Task.Delay(20, Ct);

            r.Open("b1.pdf");
            await Until(() => r.Started.Count == 3, "nächster Lesevorgang");
            Assert.Equal("i1.pdf", r.Started.ElementAt(2).Path);
            r.Open("b2.pdf");
            await Until(() => r.Started.Count == 4, "danach der Indexer");
            Assert.Equal("b3.pdf", r.Started.ElementAt(3).Path);
            r.Open("i1.pdf");
            r.Open("b3.pdf");
            await Task.WhenAll(b1, b2, b3, i1).WaitAsync(Wait, Ct);
            Assert.InRange(r.MaxLive, 1, 2);
        }

        /// <summary>
        /// F7: die Suche liest mit normaler Priorität, der Indexer mit niedriger – im selben Pool von zwei Plätzen. Sind beide Plätze mit ruhenden
        /// Lesern des Indexers belegt, wird einer davon für die Suche ersetzt; ruhende Leser passender Priorität werden wiederverwendet.
        /// </summary>
        [Fact]
        public async Task Pool_InteractiveRunsAtNormalPriority()
        {
            var r = new Readers();
            await using var pool = new ReaderPool(r.Create);
            foreach (string p in new[] { "suche.pdf", "suche2.pdf", "i3.pdf" }) r.Open(p);

            Task<IndexText> i1 = pool.ReadAsync("i1.pdf", interactive: false, Ct), i2 = pool.ReadAsync("i2.pdf", interactive: false, Ct);
            await Until(() => r.Started.Count == 2, "beide Plätze belegt");
            r.Open("i1.pdf");
            r.Open("i2.pdf");
            await Task.WhenAll(i1, i2);
            Assert.Equal(new[] { true, true }, r.Created.ToArray());   // zwei Leser des Indexers, beide ruhen jetzt
            await pool.ReadAsync("suche.pdf", interactive: true, Ct);   // ein ruhender Indexer-Leser weicht
            await pool.ReadAsync("suche2.pdf", interactive: true, Ct);  // der Leser der Suche wird wiederverwendet
            await pool.ReadAsync("i3.pdf", interactive: false, Ct);     // der übrige des Indexers auch

            Assert.Equal(new[] { true, true, false }, r.Created.ToArray());
            Assert.Equal(new[] { ("suche.pdf", false), ("suche2.pdf", false), ("i3.pdf", true) }, r.Started.Skip(2).ToArray());
            Assert.Equal(2, r.Live);
            Assert.Equal(2, r.MaxLive);
        }

        /// <summary>S4-R3: lässt sich der Leseprozess nicht starten, kommt die FsException an; der Leser wird verworfen, der nächste Versuch bekommt einen frischen.</summary>
        [Fact]
        public async Task Pool_ReaderFails_Discarded_NextReadFresh()
        {
            var r = new Readers { FailNext = 1 };
            await using var pool = new ReaderPool(r.Create);
            r.Open("a.pdf");

            await Assert.ThrowsAsync<FsException>(() => pool.ReadAsync("a.pdf", interactive: false, Ct));
            Assert.Equal(0, r.Live);
            IndexText t = await pool.ReadAsync("a.pdf", interactive: false, Ct);
            Assert.Equal("Text von a.pdf", t.Pages[0]);
            Assert.Equal(2, r.Created.Count);
        }

        /// <summary>Ein ruhender Leser hält einen Leseprozess: nach der Ruhezeit wird er beendet.</summary>
        [Fact]
        public async Task Pool_IdleReader_EndedAfterIdleTimeout()
        {
            var r = new Readers();
            await using var pool = new ReaderPool(r.Create) { IdleTimeout = TimeSpan.FromMilliseconds(50) };
            r.Open("a.pdf");
            await pool.ReadAsync("a.pdf", interactive: false, Ct);
            await Until(() => r.Live == 0, "ruhender Leser beendet");
        }

        /// <summary>Eine wartende Anfrage lässt sich abbrechen; die übrigen laufen weiter.</summary>
        [Fact]
        public async Task Pool_WaitingRequest_Cancelled()
        {
            var r = new Readers();
            await using var pool = new ReaderPool(r.Create);
            Task<IndexText> a = pool.ReadAsync("a.pdf", false, Ct), b = pool.ReadAsync("b.pdf", false, Ct);
            await Until(() => r.Started.Count == 2, "beide Plätze belegt");
            using var cts = new CancellationTokenSource();
            Task<IndexText> c = pool.ReadAsync("c.pdf", false, cts.Token);
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => c);
            r.Open("a.pdf");
            r.Open("b.pdf");
            await Task.WhenAll(a, b).WaitAsync(Wait, Ct);
            Assert.Equal(2, r.Started.Count);
        }
    }
}
