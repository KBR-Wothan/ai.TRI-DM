using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Core.Tests;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Aitri;

/// <summary>
/// Der Suchindex eines Fensters (Konzept 5.2, F10): <see cref="SearchHost.Start(IndexPlace, IPlatform, ReaderPool, IClock, Func{SearchSettings}, Action{string})"/>
/// kehrt sofort zurück, der Rest läuft im Hintergrund; nur ein Fenster schreibt, weitere lesen und übernehmen, sobald es endet. Die Uhr
/// treibt der Test (Übernahmeversuch alle 30 s), nie wird echt gewartet.
/// </summary>
public sealed class SearchHostTests : IAsyncLifetime
{
    static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    readonly TempTree _t = new("aitri-host-");
    readonly FakeFileSystem _fs = new();
    readonly SearchSettings _settings = new();
    readonly ConcurrentQueue<string> _notices = new();
    IndexPlace _place = null!;

    public ValueTask InitializeAsync()
    {
        _place = new IndexPlace(_t.P("Index"), false);
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        _t.Dispose();
        return ValueTask.CompletedTask;
    }

    static FakeClock Clock() => new(new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc)) { HoldDelays = true };

    static ReaderPool Pool() => new(_ => throw new InvalidOperationException("Ohne Suchorte wird nichts gelesen."));

    SearchHost Start(FakeClock clock, ReaderPool pool, Func<IndexPlace>? place = null)
        => place == null
            ? SearchHost.Start(_place, new FakePlatform(_fs), pool, clock, () => _settings, _notices.Enqueue)
            : SearchHost.Start(place, new FakePlatform(_fs), pool, clock, () => _settings, _notices.Enqueue);

    static async Task Until(Func<bool> done, string what)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            if (sw.Elapsed > Wait) throw new TimeoutException("Nicht erreicht: " + what);
            await Task.Delay(5, Ct);
        }
    }

    /// <summary>
    /// Das erste Fenster schreibt; ein zweites öffnet den Index nur lesend (Suche geht dort normal), pflegen kann es ihn nicht. Endet das erste,
    /// übernimmt das zweite beim nächsten Versuch (alle 30 s) das Schreiben.
    /// </summary>
    [Fact]
    public async Task Host_SecondInstance_ReadOnly_TakesOverAfterFirstDisposed()
    {
        FakeClock clockA = Clock(), clockB = Clock();
        await using ReaderPool poolA = Pool(), poolB = Pool();
        SearchHost a = Start(clockA, poolA);
        await a.WhenReady.WaitAsync(Wait, Ct);
        Assert.True(a.IsWriter);
        Assert.True(a.Index!.IsWriter);
        Assert.Equal(_place, a.Place);

        SearchHost b = Start(clockB, poolB);
        int changed = 0;
        b.Changed += () => Interlocked.Increment(ref changed);
        try
        {
            await b.WhenReady.WaitAsync(Wait, Ct);
            Assert.False(b.IsWriter);
            Assert.NotNull(b.Index);                                   // lesend: Suche mit Index geht auch hier
            Assert.False(b.Index!.IsWriter);
            Assert.Equal(_place, b.Place);
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => b.UpdateNowAsync());
            Assert.Equal("Der Index wird von einem anderen ai.TRI-Fenster gepflegt.", ex.Message);
            await Assert.ThrowsAsync<InvalidOperationException>(() => b.AddLocationAsync(new SearchLocation { Path = _t.P("Archiv") }));

            await a.DisposeAsync();                                     // das erste Fenster schließt
            Assert.Null(a.Index);
            Assert.False(b.IsWriter);                                   // erst beim nächsten Versuch
            await Until(() => clockB.Waiting(SearchHost.TakeOverPoll) == 1, "Übernahmeversuch geplant");
            Assert.Equal(TimeSpan.FromSeconds(30), SearchHost.TakeOverPoll);
            clockB.Advance(SearchHost.TakeOverPoll);

            await Until(() => b.IsWriter, "Übernahme");
            Assert.True(b.Index!.IsWriter);
            Assert.True(changed > 0);
            Assert.Empty(_notices);
        }
        finally
        {
            await a.DisposeAsync();
            await b.DisposeAsync();
        }
    }

    /// <summary>F10: Start kehrt sofort zurück, auch wenn das Bestimmen des Orts hängt (Laufwerke abfragen); bis dahin gibt es keinen Index.</summary>
    [Fact]
    public async Task Host_Start_ReturnsAtOnce_PlaceResolvedInBackground()
    {
        using var gate = new ManualResetEventSlim();
        await using ReaderPool pool = Pool();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        SearchHost h = Start(Clock(), pool, () =>
        {
            gate.Wait(Ct);
            return _place;
        });
        try
        {
            Assert.True(sw.ElapsedMilliseconds < 1000);
            Assert.Null(h.Place);
            Assert.Null(h.Index);
            Assert.False(h.Ready);
            Assert.False(h.IsWriter);
            Assert.Equal(IndexProgress.Idle, h.Progress);

            gate.Set();
            await h.WhenReady.WaitAsync(Wait, Ct);
            Assert.Equal(_place, h.Place);
            Assert.True(h.IsWriter);
            Assert.True(h.Ready);
        }
        finally
        {
            gate.Set();
            await h.DisposeAsync();
        }
    }

    /// <summary>
    /// M5: lässt sich der Index gar nicht anlegen (hier liegt eine Datei, wo sein Ordner hin soll), nennt das Fenster den Grund
    /// (<see cref="IIndexControl.Failure"/>) – es ist kein lesendes Fenster neben einem schreibenden.
    /// </summary>
    [Fact]
    public async Task Host_PlaceUnusable_FailureReported()
    {
        File.WriteAllText(_place.Dir, "kein Ordner");
        await using ReaderPool pool = Pool();
        SearchHost h = Start(Clock(), pool);
        try
        {
            await h.WhenReady.WaitAsync(Wait, Ct);
            Assert.False(h.IsWriter);
            Assert.Null(h.Index);
            Assert.NotNull(h.Failure);
            Assert.Contains(_place.Dir, h.Failure);
            Assert.Equal(h.Failure, Assert.Single(_notices));
        }
        finally
        {
            await h.DisposeAsync();
        }
    }
}
