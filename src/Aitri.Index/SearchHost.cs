using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri;

/// <summary>
/// Der Suchindex eines Hauptfensters (Konzept 5.2): Ort, Schreibsperre, Leser oder Schreiber. <see cref="Start"/> kehrt sofort zurück (F10); im
/// Hintergrund wird der Ort bestimmt (<see cref="IndexPlace.Resolve"/> fragt Laufwerke ab), die Sperre versucht und der Index geöffnet (samt
/// <c>quick_check</c>). Wer die Sperre bekommt, schreibt: <see cref="Indexer"/> mit Erstaufbau, Überwachung und Abgleich. Alle anderen Fenster
/// öffnen nur lesend und versuchen alle <see cref="TakeOverPoll"/>, das Schreiben zu übernehmen – sobald das schreibende Fenster endet. Bis der
/// Index offen ist, ist <see cref="Index"/> null (gesucht wird ohne Index). Der Infobereich-Prozess (<c>--tray</c>) legt keinen an.
/// <para>Hinweise für den Nutzer (beschädigt und beiseitegelegt, nicht lesbar, nicht anlegbar) gehen übersetzt an <c>notice</c>, jeder einmal.</para>
/// </summary>
public sealed class SearchHost : IIndexControl, IAsyncDisposable
{
    public static readonly TimeSpan TakeOverPoll = TimeSpan.FromSeconds(30);

    /// <summary>So lange wartet das Beenden höchstens auf den Lauf im Hintergrund.</summary>
    static readonly TimeSpan StopWait = TimeSpan.FromSeconds(3);

    readonly Func<IndexPlace> _resolve;
    readonly IPlatform _platform;
    readonly ReaderPool _readers;
    readonly IClock _clock;
    readonly Func<SearchSettings> _settings;
    readonly Action<string> _notice;
    readonly CancellationTokenSource _stop = new();
    readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly object _lock = new();
    volatile IndexStore? _store;
    volatile IndexPlace? _place;
    Indexer? _indexer;
    IDisposable? _writerLock;
    string? _lastNotice;
    volatile string? _failure;
    Task _run = Task.CompletedTask;
    bool _disposed;

    SearchHost(Func<IndexPlace> resolve, IPlatform platform, ReaderPool readers, IClock clock, Func<SearchSettings> settings, Action<string> notice)
    {
        _resolve = resolve;
        _platform = platform;
        _readers = readers;
        _clock = clock;
        _settings = settings;
        _notice = notice;
    }

    /// <summary>
    /// Beginnt im Hintergrund und kehrt sofort zurück. <paramref name="place"/> bestimmt den Ort (läuft im Hintergrund, darf dauern).
    /// <paramref name="settings"/>: die aktuellen Einstellungen der Suche (das Einstellungsfenster ersetzt sie, statt sie zu ändern, F9).
    /// </summary>
    public static SearchHost Start(Func<IndexPlace> place, IPlatform platform, ReaderPool readers, IClock clock, Func<SearchSettings> settings,
        Action<string> notice)
    {
        ArgumentNullException.ThrowIfNull(place);
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(readers);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(notice);
        var host = new SearchHost(place, platform, readers, clock, settings, notice);
        host._run = Task.Run(() => host.RunAsync(host._stop.Token));
        return host;
    }

    /// <summary>Wie <see cref="Start(Func{IndexPlace}, IPlatform, ReaderPool, IClock, Func{SearchSettings}, Action{string})"/> mit festem Ort.</summary>
    public static SearchHost Start(IndexPlace place, IPlatform platform, ReaderPool readers, IClock clock, Func<SearchSettings> settings,
        Action<string> notice)
    {
        ArgumentNullException.ThrowIfNull(place);
        return Start(() => place, platform, readers, clock, settings, notice);
    }

    public IndexPlace? Place => _place;

    public ISearchIndex? Index => _store;

    public bool Ready => _ready.Task.IsCompleted;

    /// <summary>Für Tests: fertig, wenn der erste Versuch, den Index zu öffnen, abgeschlossen ist.</summary>
    public Task WhenReady => _ready.Task;

    public bool IsWriter => _store is { IsWriter: true };

    public string? Failure => _failure;

    public IndexProgress Progress => _indexer?.Progress ?? IndexProgress.Idle;

    public event Action? Changed;

    async Task RunAsync(CancellationToken ct)
    {
        try
        {
            IndexPlace place = _resolve();
            _place = place;
            Raise();
            while (!ct.IsCancellationRequested)
            {
                if (TryBecomeWriter(place)) return;    // ab jetzt pflegt der Indexer den Index
                if (_store == null) TryOpenReader(place);
                _ready.TrySetResult();
                await _clock.Delay(TakeOverPoll, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e)
        {
            Trace.TraceError(@"SearchHost: " + e);
            Fail(L.F("Der Suchindex steht nicht zur Verfügung: {0}", e.Message));
        }
        finally
        {
            _ready.TrySetResult();
        }
    }

    /// <summary>Die Sperre bekommen und den Index schreibend öffnen; false = ein anderes Fenster schreibt (oder es ging nicht).</summary>
    bool TryBecomeWriter(IndexPlace place)
    {
        IDisposable? held;
        try
        {
            held = IndexLock.TryAcquireWriter(place);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Fail(L.F("Der Suchindex lässt sich in {0} nicht anlegen: {1}", place.Dir, e.Message));
            return false;
        }
        if (held == null) return false;
        // ein eigener Leser hielte die Datei offen: eine beschädigte ließe sich nicht beiseitelegen
        IndexStore? reader = _store;
        _store = null;
        reader?.Dispose();
        IndexStore? store = null;
        try
        {
            store = IndexStore.Open(place, _platform.Fs, writer: true, out string? notice);
            if (notice != null) Notice(notice);
            if (store == null)
            {
                held.Dispose();
                return false;
            }
            var indexer = new Indexer(store, _platform, _readers, new OcrStore(place.OcrDir), _clock, _settings);
            lock (_lock)
            {
                if (_disposed) throw new OperationCanceledException();
                _writerLock = held;
                _indexer = indexer;
                _store = store;
            }
            indexer.Changed += Raise;
            indexer.Start();
            _failure = null;
            _ready.TrySetResult();
            Raise();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
            or Microsoft.Data.Sqlite.SqliteException)
        {
            store?.Dispose();
            held.Dispose();
            Fail(e.Message);
            return false;
        }
        catch
        {
            store?.Dispose();
            held.Dispose();
            throw;
        }
    }

    void TryOpenReader(IndexPlace place)
    {
        try
        {
            IndexStore? store = IndexStore.Open(place, _platform.Fs, writer: false, out string? notice);
            if (notice != null) Fail(notice);          // beschädigt: in diesem Fenster ohne Index
            if (store == null) return;
            lock (_lock)
            {
                if (_disposed)
                {
                    store.Dispose();
                    return;
                }
                _store = store;
            }
            _failure = null;
            Raise();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Fail(L.F("Der Suchindex ist gerade nicht lesbar – gesucht wird ohne Index: {0}", e.Message));
        }
    }

    /// <summary>Der Indexer dieses Fensters; ohne: der Grund (gescheitert bzw. ein anderes Fenster schreibt) als <see cref="InvalidOperationException"/>.</summary>
    Indexer Writer() => _indexer ?? throw new InvalidOperationException(_failure ?? L.T("Der Index wird von einem anderen ai.TRI-Fenster gepflegt."));

    public Task UpdateNowAsync() => Writer().UpdateNowAsync();

    public void Pause() => _indexer?.Pause();

    public void Resume() => _indexer?.Resume();

    public Task AddLocationAsync(SearchLocation l) => Writer().AddLocationAsync(l);

    public Task RemoveLocationAsync(string path) => Writer().RemoveLocationAsync(path);

    public Task DeleteIndexAsync(string? location) => Writer().DeleteIndexAsync(location);

    /// <summary>Dieses Fenster hat keinen (brauchbaren) Index: Grund merken (<see cref="Failure"/>) und melden.</summary>
    void Fail(string text)
    {
        _failure = text;
        Notice(text);
        Raise();
    }

    void Notice(string text)
    {
        lock (_lock)
        {
            if (text == _lastNotice) return;
            _lastNotice = text;
        }
        try { _notice(text); }
        catch (Exception e) { Trace.TraceError(@"SearchHost: Hinweis warf " + e); }
    }

    void Raise()
    {
        try { Changed?.Invoke(); }
        catch (Exception e) { Trace.TraceError(@"SearchHost: Changed warf " + e); }
    }

    /// <summary>Beendet den Indexer, schließt den Index und gibt die Schreibsperre frei (ein anderes Fenster übernimmt).</summary>
    public async ValueTask DisposeAsync()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _stop.Cancel();
        // hängt das Bestimmen des Orts (Laufwerke), nicht darauf warten: was danach noch käme, verwirft der Lauf selbst (_disposed)
        try { await _run.WaitAsync(StopWait).ConfigureAwait(false); }
        catch (Exception e) when (e is OperationCanceledException or TimeoutException) { }
        Indexer? indexer;
        IndexStore? store;
        IDisposable? held;
        lock (_lock)
        {
            indexer = _indexer;
            store = _store;
            held = _writerLock;
            _indexer = null;
            _store = null;
            _writerLock = null;
        }
        if (indexer != null)
        {
            indexer.Changed -= Raise;
            await indexer.DisposeAsync().ConfigureAwait(false);
        }
        store?.Dispose();
        held?.Dispose();
        Raise();
    }
}
