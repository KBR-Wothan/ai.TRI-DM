using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri;

/// <summary>
/// Hält den Suchindex aktuell (Konzept 5.2) – nur im Prozess, der die Schreibsperre hält (<see cref="SearchHost"/>).
/// <list type="bullet">
/// <item><b>Suchorte</b> kommen aus den Einstellungen (F21: maßgeblich): beim Start werden fehlende angelegt und Ausschlüsse übernommen;
/// Suchorte im Index, die dort nicht stehen, werden weder durchsucht noch gelöscht (die Einstellungen könnten eine ältere Kopie sein).
/// Je Durchgang eine Momentaufnahme der Einstellungen (F9).</item>
/// <item><b>Abgleich</b> beim Start und alle <see cref="ReconcileEvery"/> – unabhängig vom Lesen der Dokumenttexte (angehalten oder ein
/// langer Rückstau halten ihn nicht auf): Erreichbarkeit (<see cref="IFileSystem.Stat"/> mit <see cref="RootTimeout"/>), dann ein voller
/// Durchlauf ohne übersprungene Ordner (Review Focus 1) mit <see cref="TreeWalker"/> (versteckte und Systemordner nach
/// <see cref="SearchSettings.SkipHidden"/>, Ausschlüsse und innere Suchorte nicht betreten), Vergleich von Größe und Änderungszeit
/// (<see cref="IndexStore.UpsertMeta"/>), danach werden verschwundene Einträge entfernt – nur nach einem Durchlauf, der den Ordner
/// vollständig gelesen hat, und nie unter einem Ordner, der sich nicht (ganz) lesen ließ.</item>
/// <item><b>Nicht erreichbar</b>: Stat liefert nichts, scheitert oder dauert länger als <see cref="RootTimeout"/>, oder das Aufzählen kommt
/// <see cref="RootTimeout"/> lang nicht weiter (Warten auf die Datenbank zählt nicht; Review Focus 2) → <see cref="IndexRoot.Reachable"/> =
/// false, nichts wird entfernt, die Überwachung endet; der nächste Abgleich prüft erneut.</item>
/// <item><b>Überwachung</b> je erreichbarem Suchort über <see cref="IShell.WatchTree"/>, Änderungen <see cref="WatchDelay"/> gebündelt und je
/// Suchort auf einem eigenen Thread übernommen (ein hängendes Netzlaufwerk hält die übrigen Suchorte nicht auf): neu/geändert → Metadaten (und
/// Text, wenn nötig), gelöscht oder „nicht gefunden“ → entfernt, umbenannt → nachgeführt. Lässt sich ein Pfad gerade nicht fragen (Netz,
/// Zugriff), bleibt alles, und der Suchort wird abgeglichen. Überlauf oder Fehler der Überwachung → sie wird neu angelegt und der Suchort
/// abgeglichen. Dazu der Ordner der erkannten Texte (<see cref="OcrStore"/>): ein neuer oder geänderter Text gilt für alle Einträge mit
/// dieser Prüfsumme.</item>
/// <item><b>Dokumenttext</b> liest der <see cref="ReaderPool"/> (niedrige Priorität, Vorrang hat die Suche ohne Index), höchstens zwei
/// zugleich; anhaltbar (<see cref="Pause"/>, nur das Lesen). Ohne Textebene: SHA-256 der Datei (hier, nur die Prüfsumme) – steht sie im
/// <see cref="OcrStore"/>, kommt der Text von dort. Lässt sich der Leseprozess nicht starten (<see cref="FsException"/>, S4-R3), bleiben die
/// Dokumente zu lesen, <see cref="IndexProgress.Problem"/> sagt warum, und der nächste Abgleich versucht es wieder.</item>
/// <item>Ein Suchort gilt als vollständig (<see cref="IndexRoot.Complete"/>), wenn sein letzter Durchlauf ganz gelesen hat und der letzte Text
/// da ist – gesetzt am Ende eines Lesedurchgangs.</item>
/// </list>
/// Threads: Erreichbarkeit, Durchlauf, Übernahme der Änderungen und die Prüfsumme laufen auf eigenen Threads niedriger Priorität (F35: die
/// Priorität von Pool-Threads wird nie geändert; ein hängendes Netzlaufwerk hält dort keinen Thread des Pools fest). Die Bytes einer Datei für
/// den Leseprozess liest der <see cref="ReaderPool"/> bzw. <c>DocReaderSession</c> auf einem Thread des Pools – hängt dort ein Netzlaufwerk,
/// hält das einen Pool-Thread, bis das System den Aufruf beendet. Nichts davon auf dem UI-Thread.
/// </summary>
public sealed class Indexer : IAsyncDisposable
{
    /// <summary>Abgleich alle 15 Minuten; nicht erreichbar nach 10 s ohne Antwort; Änderungen der Überwachung 2 s gebündelt (Konzept 5.2).</summary>
    public static readonly TimeSpan ReconcileEvery = TimeSpan.FromMinutes(15), RootTimeout = TimeSpan.FromSeconds(10), WatchDelay = TimeSpan.FromSeconds(2);

    /// <summary>So viele Metadaten werden in einem Stapel (einer Transaktion) geschrieben.</summary>
    const int WalkBatch = 500;

    /// <summary>So viele zu lesende Dokumente werden je Abfrage geholt.</summary>
    const int TextBatch = 64;

    /// <summary>So viele Dokumente liest der Indexer zugleich (der Pool begrenzt die Leseprozesse ohnehin).</summary>
    const int Workers = 2;

    /// <summary>Schlüssel der Übernahme-Warteschlange für erkannte Texte (die übrigen heißen wie ihr Suchort).</summary>
    const string OcrLane = "";

    readonly IndexStore _store;
    readonly IPlatform _platform;
    readonly ReaderPool _readers;
    readonly OcrStore _ocr;
    readonly IClock _clock;
    readonly Func<SearchSettings> _settings;
    readonly CancellationTokenSource _stop = new();
    /// <summary>Ein Durchlauf (Abgleich, Entfernen, Löschen) zur Zeit.</summary>
    readonly SemaphoreSlim _pass = new(1, 1);
    readonly object _lock = new();
    /// <summary>Überwachung je erreichbarem Suchort (nach Pfad).</summary>
    readonly Dictionary<string, IDirWatcher> _watchers;
    /// <summary>Suchorte, die beim letzten Prüfen erreichbar waren – nur deren Dokumente werden gelesen.</summary>
    readonly HashSet<string> _reachable;
    /// <summary>Suchorte, deren letzter Durchlauf vollständig gelesen hat: vollständig, sobald kein Text mehr fehlt.</summary>
    readonly HashSet<string> _walkedComplete;
    IDirWatcher? _ocrWatcher;
    /// <summary>Gesammelte Änderungen der Überwachung (Suchort, Änderung) und erkannte Texte, bis zum nächsten Bündel.</summary>
    readonly List<(string Root, DirChange Change)> _changes = [];
    readonly HashSet<string> _ocrChanges = new(StringComparer.Ordinal);
    bool _ocrOverflow, _flushScheduled;
    /// <summary>Übernahme der Änderungen je Suchort (und für erkannte Texte) nacheinander auf je einem eigenen Thread.</summary>
    readonly Dictionary<string, Lane> _lanes;
    // Lesen von Dokumenttext
    readonly SemaphoreSlim _textSignal = new(0, 1);
    List<TaskCompletionSource> _textWaiters = [];
    bool _paused;
    TaskCompletionSource _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
    // Stand
    int _done, _total, _walking;
    bool _reading;
    string? _root, _problem;
    Task? _loop, _pump;
    bool _started, _workers, _disposed;

    public Indexer(IndexStore store, IPlatform platform, ReaderPool readers, OcrStore ocr, IClock clock, Func<SearchSettings> settings)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(readers);
        ArgumentNullException.ThrowIfNull(ocr);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(settings);
        if (!store.IsWriter) throw new ArgumentException(@"The indexer needs the writing store.", nameof(store));
        _store = store;
        _platform = platform;
        _readers = readers;
        _ocr = ocr;
        _clock = clock;
        _settings = settings;
        _watchers = new Dictionary<string, IDirWatcher>(Cmp);
        _reachable = new HashSet<string>(Cmp);
        _walkedComplete = new HashSet<string>(Cmp);
        _lanes = new Dictionary<string, Lane>(Cmp);
        _resume.SetResult();
    }

    IFileSystem Fs => _platform.Fs;

    StringComparer Cmp => _platform.Fs.NameComparer;

    /// <summary>Stand für die Statuszeile.</summary>
    public IndexProgress Progress
    {
        get
        {
            lock (_lock)
                return new IndexProgress(_walking > 0 || _reading, _paused, _done, Math.Max(_total, _done), _root, _problem);
        }
    }

    /// <summary><see cref="Progress"/> hat sich geändert (aus beliebigem Thread).</summary>
    public event Action? Changed;

    /// <summary>
    /// Beginnt die Arbeit im Hintergrund: Suchorte aus den Einstellungen übernehmen, fehlende erkannte Texte nachtragen, Abgleich – danach alle
    /// <see cref="ReconcileEvery"/>. Kehrt sofort zurück.
    /// </summary>
    public void Start()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started) return;
            _started = true;
        }
        EnsureWorkers();
        CancellationToken ct = _stop.Token;
        _loop = Task.Run(() => LoopAsync(ct), ct);
    }

    async Task LoopAsync(CancellationToken ct)
    {
        try
        {
            await Task.Run(() =>
            {
                try
                {
                    SyncRoots(Snapshot());
                    WatchOcr();
                    // M1: nur, was noch fehlt (abgelegt, als niemand schrieb) – schon übernommene Texte nicht bei jedem Start neu schreiben
                    foreach (string sha in _ocr.AllShas())
                    {
                        ct.ThrowIfCancellationRequested();
                        IngestOcr(sha, replace: false);
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Trace.TraceError(@"Indexer: Start warf " + e);       // der Abgleich läuft trotzdem
                }
            }, ct).ConfigureAwait(false);
            while (true)
            {
                try
                {
                    // I1: nur der Durchlauf – das Lesen der Texte (angehalten, Rückstau) hält den nächsten Abgleich nicht auf
                    SearchSettings s = Snapshot();
                    List<SearchLocation> all = Locations(s);
                    await WalkPassAsync(all, all, s.SkipHidden, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception e)
                {
                    Trace.TraceError(@"Indexer: Abgleich warf " + e);
                }
                await _clock.Delay(ReconcileEvery, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e)
        {
            Trace.TraceError(@"Indexer: " + e);
        }
    }

    /// <summary>Lesen der Texte im Hintergrund (einmal).</summary>
    void EnsureWorkers()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_workers) return;
            _workers = true;
        }
        CancellationToken ct = _stop.Token;
        _pump = Task.Run(() => PumpAsync(ct), ct);
    }

    // ================================================================ Suchorte und Abgleich

    /// <summary>Eine unabhängige Kopie der Einstellungen (sie gilt für einen ganzen Durchgang).</summary>
    SearchSettings Snapshot() => (_settings() ?? new SearchSettings()).Clone();

    /// <summary>
    /// Ein Suchort in der Form, in der der Indexer mit ihm arbeitet: Pfad und Ausschlüsse normalisiert, leere Ausschlüsse ausgelassen; null für
    /// einen leeren Pfad. Die eine Stelle dafür (Einstellungen und <see cref="AddLocationAsync"/>).
    /// </summary>
    static SearchLocation? Normalized(SearchLocation? l)
    {
        if (l == null || string.IsNullOrWhiteSpace(l.Path)) return null;
        return new SearchLocation
        {
            Path = FsPath.Normalize(l.Path),
            Excluded = (l.Excluded ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(FsPath.Normalize).ToList(),
        };
    }

    /// <summary>Die Suchorte der Einstellungen (normalisiert, leere ausgelassen, jeder einmal).</summary>
    List<SearchLocation> Locations(SearchSettings s)
    {
        var list = new List<SearchLocation>();
        var seen = new HashSet<string>(Cmp);
        foreach (SearchLocation? l in s.Locations ?? [])
            if (Normalized(l) is { } n && seen.Add(n.Path)) list.Add(n);
        return list;
    }

    /// <summary>F21: jeder Suchort der Einstellungen steht im Index, mit ihren Ausschlüssen.</summary>
    void SyncRoots(SearchSettings s)
    {
        foreach (SearchLocation l in Locations(s))
        {
            try { _store.AddRoot(l.Path, l.Excluded); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { Trace.TraceWarning(@"Indexer: Suchort " + l.Path + @": " + e.Message); }
        }
    }

    /// <summary>
    /// Gleicht den Suchort <paramref name="root"/> (null: alle Suchorte der Einstellungen) mit dem Dateisystem ab und liest danach die
    /// Dokumente, deren Text fehlt; fertig, wenn beides durch ist (angehalten: erst nach dem Fortsetzen). Der Abgleich alle 15 Minuten wartet
    /// dagegen nicht auf die Texte. Ein Suchort, der nicht in den Einstellungen steht, wird nicht abgeglichen.
    /// </summary>
    public Task ReconcileAsync(string? root, CancellationToken ct)
    {
        SearchSettings s = Snapshot();
        List<SearchLocation> all = Locations(s);
        return ReconcileCoreAsync(These(all, root), all, s.SkipHidden, ct);
    }

    List<SearchLocation> These(List<SearchLocation> all, string? root)
        => root == null ? all : all.Where(l => Cmp.Equals(l.Path, FsPath.Normalize(root))).ToList();

    /// <summary>Durchlauf und danach die Texte (für ausdrückliche Aufrufe: „fertig“ heißt dann auch „Texte gelesen“).</summary>
    async Task ReconcileCoreAsync(IReadOnlyList<SearchLocation> these, IReadOnlyList<SearchLocation> all, bool skipHidden, CancellationToken ct)
    {
        await WalkPassAsync(these, all, skipHidden, ct).ConfigureAwait(false);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token);
        await TextsAsync().WaitAsync(linked.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// Ein Abgleich ohne die Texte abzuwarten (I1): je Suchort Erreichbarkeit, Durchlauf, Entfernen – dann wird das Lesen geweckt. Ob ein Suchort
    /// vollständig ist, entscheidet das Ende des nächsten Lesedurchgangs (<see cref="MarkComplete"/>).
    /// </summary>
    async Task WalkPassAsync(IReadOnlyList<SearchLocation> these, IReadOnlyList<SearchLocation> all, bool skipHidden, CancellationToken ct)
    {
        EnsureWorkers();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token);
        CancellationToken token = linked.Token;
        await _pass.WaitAsync(token).ConfigureAwait(false);
        lock (_lock)
        {
            if (_walking == 0 && !_reading) _done = _total = 0;   // ein neuer Durchgang zählt von vorn
            _walking++;
        }
        Raise();
        // Programmprotokoll: Anfang und Ende jedes Durchgangs (alle 15 Minuten zwei Zeilen), nicht erreichbare Suchorte, Abbruch
        var watch = Stopwatch.StartNew();
        int unreachable = 0;
        string end = @"abgebrochen";
        AppLog.Info(@"Suchindex: Abgleich beginnt, " + these.Count + @" Suchort(e)");
        try
        {
            foreach (SearchLocation l in these)
            {
                token.ThrowIfCancellationRequested();
                SetRoot(l.Path);
                try
                {
                    _store.AddRoot(l.Path, l.Excluded);   // F21: die Einstellungen gelten (fehlt er, wird er angelegt; Ausschlüsse übernommen)
                    if (!await IsReachableAsync(l.Path, token).ConfigureAwait(false))
                    {
                        Unreachable(l.Path);
                        unreachable++;
                        AppLog.Info(@"Suchindex: Suchort nicht erreichbar: " + l.Path);
                        continue;
                    }
                    Reachable(l.Path);
                    Walked walked = await WalkAsync(l, all, skipHidden, token).ConfigureAwait(false);
                    lock (_lock)
                    {
                        if (walked == Walked.Complete) _walkedComplete.Add(l.Path);
                        else _walkedComplete.Remove(l.Path);
                    }
                    if (walked == Walked.Partial) _store.SetRootState(l.Path, complete: false, reachable: null);
                    else if (walked == Walked.Unreachable) Unreachable(l.Path);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // ein Suchort, der scheitert (z. B. ungültiger Pfad, Index nicht schreibbar), hält die übrigen nicht auf
                    Trace.TraceError(@"Indexer: Abgleich von " + l.Path + @" warf " + e);
                }
            }
            end = @"fertig";
        }
        finally
        {
            AppLog.Info(@"Suchindex: Abgleich " + end + @" nach " + (long)watch.Elapsed.TotalSeconds + @" s" + (unreachable > 0 ? @", " + unreachable + @" Suchort(e) nicht erreichbar" : ""));
            lock (_lock) _walking--;
            SetRoot(null);
            _pass.Release();
            Raise();
        }
        RequestTexts();
    }

    /// <summary>
    /// Am Ende eines Lesedurchgangs: ein Suchort, dessen letzter Durchlauf ganz gelesen hat, der erreichbar ist und dem kein Text mehr fehlt, gilt
    /// als vollständig („Complete erst nach dem letzten Text“).
    /// </summary>
    void MarkComplete()
    {
        List<string> roots;
        lock (_lock) roots = _walkedComplete.Where(_reachable.Contains).ToList();
        foreach (string root in roots)
            if (_store.RootOf(root) is { Pending: 0, Complete: false } r && Cmp.Equals(r.Path, root))
                _store.SetRootState(root, complete: true, reachable: null);
        if (roots.Count > 0) Raise();
    }

    /// <summary>
    /// Erreichbar? <see cref="IFileSystem.Stat"/> auf einem eigenen Thread gegen <see cref="RootTimeout"/> über die Uhr (F12) – ein hängendes
    /// Netzlaufwerk hält den Abgleich höchstens so lange auf. Null, Fehler oder Zeitüberschreitung: nein.
    /// </summary>
    async Task<bool> IsReachableAsync(string root, CancellationToken ct)
    {
        Task<FileEntry?> stat = OnThread(() => Fs.Stat(root), @"aitri-index-stat");
        using (var timer = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            Task timeout = _clock.Delay(RootTimeout, timer.Token);
            Task first = await Task.WhenAny(stat, timeout).ConfigureAwait(false);
            timer.Cancel();   // die Wartezeit endet mit (auch die der Uhr)
            ct.ThrowIfCancellationRequested();
            if (first != stat)
            {
                Observe(stat);
                return false;
            }
        }
        try
        {
            return await stat.ConfigureAwait(false) is { IsDir: true };
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return false;
        }
    }

    void Reachable(string root)
    {
        lock (_lock) _reachable.Add(root);
        _store.SetRootState(root, complete: null, reachable: true);
        Watch(root);
    }

    /// <summary>Index bleibt, nichts wird entfernt; Überwachung aus, Dokumente dort werden nicht gelesen.</summary>
    void Unreachable(string root)
    {
        IDirWatcher? w;
        lock (_lock)
        {
            _reachable.Remove(root);
            _walkedComplete.Remove(root);
            _watchers.Remove(root, out w);
        }
        w?.Dispose();
        _store.SetRootState(root, complete: null, reachable: false);
        Trace.TraceInformation(@"Indexer: Suchort nicht erreichbar: " + root);
    }

    enum Walked { Complete, Partial, Unreachable }

    /// <summary>
    /// Der Durchlauf eines Suchorts auf einem eigenen Thread; dieser Thread wacht: Liest das Aufzählen <see cref="RootTimeout"/> lang keinen
    /// Eintrag, gilt der Suchort als nicht erreichbar – der Durchlauf wird abgebrochen und entfernt nichts. Wartet der Durchlauf gerade auf die
    /// Datenbank (Schreibsperre, langsame Platte), zählt das nicht als Stocken (M3).
    /// </summary>
    async Task<Walked> WalkAsync(SearchLocation l, IReadOnlyList<SearchLocation> all, bool skipHidden, CancellationToken ct)
    {
        using var walkCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var walk = new Walk(this, l, all, skipHidden);
        CancellationToken walkToken = walkCts.Token;
        Task<Walked> run = OnThread(() => walk.Run(walkToken), @"aitri-index-walk");
        long seen = 0;
        while (true)
        {
            Task first;
            using (var timer = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                Task tick = _clock.Delay(RootTimeout, timer.Token);
                first = await Task.WhenAny(run, tick).ConfigureAwait(false);
                timer.Cancel();
            }
            if (first == run) break;
            ct.ThrowIfCancellationRequested();
            long now = walk.Progress;
            if (now == seen && !walk.InStore)
            {
                walkCts.Cancel();   // hängt: aufgeben, was der Thread noch tut, schreibt nichts mehr
                Observe(run);
                return Walked.Unreachable;
            }
            seen = now;
        }
        return await run.ConfigureAwait(false);
    }

    /// <summary>Ein Durchlauf eines Suchorts (auf dem Thread des Durchlaufs).</summary>
    sealed class Walk(Indexer ix, SearchLocation loc, IReadOnlyList<SearchLocation> all, bool skipHidden)
    {
        readonly HashSet<string> _seen = new(ix.Cmp);
        /// <summary>Ordner, deren Inhalt der Durchlauf vollständig gelesen hat.</summary>
        readonly HashSet<string> _visited = new(ix.Cmp);
        readonly List<string> _failed = [];
        readonly List<(string Path, FileEntry Entry)> _batch = new(WalkBatch);
        WalkRules _rules = null!;
        long _progress;
        volatile bool _inStore;

        /// <summary>So viele Schritte hat der Durchlauf gemacht (gelesene Einträge, Prüfungen, Stapel).</summary>
        public long Progress => Interlocked.Read(ref _progress);

        /// <summary>Wartet gerade auf die Datenbank – kein Stocken des Suchorts.</summary>
        public bool InStore => _inStore;

        void Tick() => Interlocked.Increment(ref _progress);

        /// <summary>Ein Aufruf der Datenbank: davor und danach ein Schritt, dazwischen „wartet auf die Datenbank“.</summary>
        void Store(Action work)
        {
            Tick();
            _inStore = true;
            try { work(); }
            finally
            {
                _inStore = false;
                Tick();
            }
        }

        public Walked Run(CancellationToken ct)
        {
            string root = loc.Path;
            // innere Suchorte der Einstellungen gleicht ihr eigener Abgleich ab
            var excluded = new List<string>(loc.Excluded);
            foreach (SearchLocation other in all)
                if (!ix.Cmp.Equals(other.Path, root) && FsPath.IsSameOrInside(root, other.Path, ix.Cmp)) excluded.Add(other.Path);
            _rules = new WalkRules(skipHidden, excluded);
            _visited.Add(root);
            foreach (WalkItem item in TreeWalker.Walk(ix.Fs, root, _rules, includeDirs: true, (dir, _) => _failed.Add(dir), ct))
            {
                Tick();
                string path = FsPath.Combine(item.Dir, item.Entry.Name);
                if (item.Entry.IsDir)
                {
                    if (!item.Entry.IsLink) _visited.Add(path);
                    continue;
                }
                _seen.Add(path);
                _batch.Add((path, item.Entry));
                if (_batch.Count >= WalkBatch) Flush(ct);
            }
            Flush(ct);
            if (_failed.Exists(d => ix.Cmp.Equals(FsPath.Normalize(d), root))) return Walked.Unreachable;   // der Suchort selbst lässt sich nicht lesen
            foreach (string d in _failed) _visited.Remove(FsPath.Normalize(d));
            RemoveGone(ct);
            return _failed.Count == 0 ? Walked.Complete : Walked.Partial;
        }

        void Flush(CancellationToken ct)
        {
            if (_batch.Count == 0) return;
            ct.ThrowIfCancellationRequested();   // aufgegeben (hängt) oder beendet: nichts mehr schreiben
            int docs = 0;
            Store(() => ix._store.Batch(() =>
            {
                foreach ((string path, FileEntry e) in _batch)
                    if (ix._store.UpsertMeta(path, e)) docs++;
            }));
            _batch.Clear();
            ix.AddTotal(docs);
        }

        /// <summary>
        /// Einträge des Suchorts, die der Durchlauf nicht gesehen hat, sind verschwunden – außer unter einem Ordner, der sich nicht (ganz) lesen
        /// ließ, und außer sie gehören einem anderen Suchort. Vor dem Entfernen wird jede Datei noch einmal gefragt (sie kann eben erst
        /// entstanden sein, nachdem ihr Ordner gelesen war).
        /// </summary>
        void RemoveGone(CancellationToken ct)
        {
            string root = loc.Path;
            var candidates = new List<string>();
            Store(() =>
            {
                foreach (IndexedFile f in ix._store.FilesUnder(root, ct))   // zügig: nur die Pfade sammeln
                    if (!_seen.Contains(f.Path)) candidates.Add(f.Path);
            });
            var gone = new List<string>();
            var keep = new List<(string, FileEntry)>();
            foreach (string path in candidates)
            {
                ct.ThrowIfCancellationRequested();
                Tick();
                if (_failed.Exists(d => FsPath.IsSameOrInside(d, path, ix.Cmp))) continue;      // nicht gelesen: bleibt
                if (!ix.Cmp.Equals(Owner(path), root)) continue;                                 // gehört einem anderen Suchort
                switch (Check(path, out FileEntry? e))
                {
                    case true: gone.Add(path); break;
                    case false when e != null: keep.Add((path, e)); break;
                }
            }
            ct.ThrowIfCancellationRequested();
            if (gone.Count == 0 && keep.Count == 0) return;
            Store(() => ix._store.Batch(() =>
            {
                foreach (string p in gone) ix._store.Remove(p);
                foreach ((string p, FileEntry e) in keep) ix._store.UpsertMeta(p, e);
            }));
            if (keep.Count > 0) ix.RequestTexts();
        }

        /// <summary>
        /// Gehört die Datei nicht mehr in den Index? true: weg oder in einem Ordner, den der Durchlauf nach den Regeln nicht betritt (versteckt,
        /// Link, ausgeschlossen); false: sie ist da (<paramref name="entry"/>, z. B. eben in einem neuen Ordner entstanden); null: unklar
        /// (Fehler) – bleibt.
        /// </summary>
        bool? Check(string path, out FileEntry? entry)
        {
            entry = null;
            switch (ix.LookupUnder(loc.Path, path, out FileEntry? e))
            {
                case Found.Unknown: return null;
                case Found.Gone: return true;
            }
            if (e!.IsDir) return true;
            entry = e;
            if (FsPath.Parent(path) is not { } parent || _visited.Contains(parent)) return false;   // Ordner gelesen, Datei kam danach
            // der erste nicht gelesene Ordner auf dem Weg vom Suchort zur Datei: nach den Regeln übersprungen oder neu?
            string? first = parent;
            for (string? p = parent; p != null && !_visited.Contains(p); p = FsPath.Parent(p)) first = p;
            if (first == null) return null;
            switch (ix.LookupUnder(loc.Path, first, out FileEntry? dir))
            {
                case Found.Unknown: return null;
                case Found.Gone: return true;
            }
            return dir!.IsLink || _rules.Skips(dir) || _rules.ExcludedDirs.Any(x => FsPath.IsSameOrInside(x, first, ix.Cmp));
        }

        /// <summary>Der Suchort der Einstellungen, dem <paramref name="path"/> gehört (innerster, der ihn nicht ausschließt); null = keiner.</summary>
        string? Owner(string path)
        {
            SearchLocation? best = null;
            foreach (SearchLocation l in all)
            {
                if (!FsPath.IsSameOrInside(l.Path, path, ix.Cmp)) continue;
                if (l.Excluded.Any(x => FsPath.IsSameOrInside(x, path, ix.Cmp))) continue;
                if (best == null || l.Path.Length > best.Path.Length) best = l;
            }
            return best?.Path;
        }
    }

    /// <summary>Was das Dateisystem zu einem Pfad sagt: da, sicher weg („nicht gefunden“) oder unklar (Netz weg, Zugriff verweigert …).</summary>
    enum Found { Exists, Gone, Unknown }

    Found Lookup(string path, out FileEntry? entry)
    {
        entry = null;
        try
        {
            entry = Fs.Stat(path);
            return entry == null ? Found.Gone : Found.Exists;
        }
        catch (FsException e) when (e.Error == FsError.NotFound)
        {
            return Found.Gone;
        }
        catch (Exception e) when (IsFsError(e))
        {
            return Found.Unknown;
        }
    }

    /// <summary>
    /// Wie <see cref="Lookup"/> für einen Pfad unter dem Suchort <paramref name="root"/> – „nicht gefunden“ gilt aber nur, wenn der Suchort selbst
    /// noch da ist: verschwindet ein Netzlaufwerk samt Laufwerksbuchstaben, meldet Windows für jede Datei darunter „Pfad nicht gefunden“. Ist die
    /// Wurzel nicht (als Ordner) erreichbar, ist das Ergebnis unklar – nichts wird entfernt, der Abgleich des Suchorts klärt.
    /// </summary>
    Found LookupUnder(string root, string path, out FileEntry? entry)
    {
        Found f = Lookup(path, out entry);
        if (f != Found.Gone) return f;
        if (Lookup(root, out FileEntry? r) == Found.Exists && r!.IsDir) return Found.Gone;
        Trace.TraceInformation(@"Indexer: " + path + @" nicht gefunden, der Suchort ist aber nicht erreichbar – bleibt");
        entry = null;
        return Found.Unknown;
    }

    // ================================================================ Überwachung

    void Watch(string root)
    {
        lock (_lock)
            if (_disposed || _watchers.ContainsKey(root)) return;
        IDirWatcher w;
        try
        {
            w = _platform.Shell.WatchTree(root);
        }
        catch (Exception e) when (IsFsError(e) || e is ArgumentException)
        {
            Trace.TraceWarning(@"Indexer: Überwachung von " + root + @" nicht möglich: " + e.Message);
            return;   // der Abgleich alle 15 Minuten holt nach
        }
        w.Changed += changes => OnChanged(root, w, changes);
        bool keep;
        lock (_lock)
        {
            keep = !_disposed && !_watchers.ContainsKey(root);
            if (keep) _watchers[root] = w;
        }
        if (!keep) w.Dispose();
    }

    /// <summary>Überwacht den Ordner der erkannten Texte (der Ordner wird angelegt).</summary>
    void WatchOcr()
    {
        try
        {
            Directory.CreateDirectory(_ocr.Dir);
            IDirWatcher w = _platform.Shell.Watch(_ocr.Dir);
            w.Changed += OnOcrChanged;
            lock (_lock)
            {
                if (_disposed)
                {
                    w.Dispose();
                    return;
                }
                _ocrWatcher = w;
            }
        }
        catch (Exception e) when (IsFsError(e) || e is ArgumentException)
        {
            Trace.TraceWarning(@"Indexer: Überwachung der erkannten Texte nicht möglich: " + e.Message);
        }
    }

    void OnChanged(string root, IDirWatcher from, IReadOnlyList<DirChange> changes)
    {
        lock (_lock)
        {
            // nur die aktuelle Überwachung des Suchorts zählt (eine ersetzte meldet nichts mehr)
            if (_disposed || !_watchers.TryGetValue(root, out IDirWatcher? current) || !ReferenceEquals(current, from)) return;
            foreach (DirChange c in changes) _changes.Add((root, c));
        }
        ScheduleFlush();
    }

    void OnOcrChanged(IReadOnlyList<DirChange> changes)
    {
        lock (_lock)
        {
            if (_disposed) return;
            foreach (DirChange c in changes)
            {
                if (c.Kind == DirChangeKind.Overflow) _ocrOverflow = true;
                else if (c.Kind != DirChangeKind.Deleted && OcrStore.ShaOf(c.Name) is { } sha) _ocrChanges.Add(sha);
            }
        }
        ScheduleFlush();
    }

    /// <summary>Bündelt: <see cref="WatchDelay"/> nach der ersten Änderung wird alles Gesammelte auf einmal übernommen.</summary>
    void ScheduleFlush()
    {
        lock (_lock)
        {
            if (_flushScheduled || _disposed) return;
            _flushScheduled = true;
        }
        _ = FlushLaterAsync(_stop.Token);
    }

    async Task FlushLaterAsync(CancellationToken ct)
    {
        try
        {
            await _clock.Delay(WatchDelay, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        List<(string Root, DirChange Change)> changes;
        List<string> shas;
        bool overflow;
        lock (_lock)
        {
            _flushScheduled = false;
            changes = [.. _changes];
            _changes.Clear();
            shas = [.. _ocrChanges];
            _ocrChanges.Clear();
            overflow = _ocrOverflow;
            _ocrOverflow = false;
            if (_disposed) return;
        }
        // M4: je Suchort eine eigene Warteschlange – hängt ein Netzlaufwerk, warten nur seine Änderungen
        foreach (IGrouping<string, (string Root, DirChange Change)> group in changes.GroupBy(c => c.Root, Cmp))
        {
            string root = group.Key;
            List<DirChange> list = group.Select(c => c.Change).ToList();
            LaneOf(root)?.Post(() => Apply(root, list));
        }
        if (overflow || shas.Count > 0)
            LaneOf(OcrLane)?.Post(() =>
            {
                foreach (string sha in overflow ? _ocr.AllShas() : shas)
                {
                    if (_stop.IsCancellationRequested) return;
                    IngestOcr(sha, replace: true);   // neu oder geändert: auch ein schon übernommener Text wird ersetzt
                }
            });
    }

    /// <summary>Die Warteschlange (mit eigenem Thread) für <paramref name="key"/>; null nach dem Beenden.</summary>
    Lane? LaneOf(string key)
    {
        lock (_lock)
        {
            if (_disposed) return null;
            if (!_lanes.TryGetValue(key, out Lane? lane))
                _lanes[key] = lane = new Lane(key.Length == 0 ? @"aitri-index-ocr" : @"aitri-index-watch", _stop.Token);
            return lane;
        }
    }

    /// <summary>Arbeiten nacheinander auf einem eigenen Thread niedriger Priorität.</summary>
    sealed class Lane : IDisposable
    {
        readonly BlockingCollection<Action> _queue = new();

        public Lane(string name, CancellationToken stop)
        {
            var t = new Thread(() =>
            {
                foreach (Action work in _queue.GetConsumingEnumerable())
                {
                    if (stop.IsCancellationRequested) return;
                    try { work(); }
                    catch (Exception e) when (stop.IsCancellationRequested && e is ObjectDisposedException or OperationCanceledException) { return; }
                    catch (Exception e) { Trace.TraceError(@"Indexer: Überwachung warf " + e); }
                }
            })
            { IsBackground = true, Name = name, Priority = ThreadPriority.BelowNormal };
            t.Start();
        }

        public void Post(Action work)
        {
            try { _queue.Add(work); }
            catch (InvalidOperationException) { }   // beendet
        }

        public void Dispose() => _queue.CompleteAdding();
    }

    /// <summary>Übernimmt Änderungen der Überwachung eines Suchorts (auf seiner Warteschlange).</summary>
    void Apply(string root, List<DirChange> changes)
    {
        if (changes.Count == 0) return;
        SearchSettings s = Snapshot();
        SearchLocation? loc = Locations(s).Find(l => Cmp.Equals(l.Path, root));
        if (loc == null) return;                                       // nicht mehr in den Einstellungen
        var rules = new WalkRules(s.SkipHidden, loc.Excluded);
        var skipped = new Dictionary<string, bool>(Cmp);              // je Ordner: übersprungen? (einmal je Bündel gefragt)
        bool texts = false, renew = false, reconcile = false;
        foreach (DirChange c in changes)
        {
            if (_stop.IsCancellationRequested) return;
            lock (_lock)
                if (!_watchers.ContainsKey(root)) return;              // inzwischen nicht erreichbar oder entfernt
            if (c.Kind == DirChangeKind.Overflow || string.IsNullOrEmpty(c.Name))
            {
                renew = true;                                          // Überlauf oder Fehler: die Überwachung meldet vielleicht nichts mehr
                break;
            }
            string path = FsPath.Combine(root, c.Name);
            try
            {
                Updated u;
                switch (c.Kind)
                {
                    case DirChangeKind.Deleted:
                        _store.Remove(path);
                        continue;
                    case DirChangeKind.Renamed when !string.IsNullOrEmpty(c.OldName):
                        _store.Move(FsPath.Combine(root, c.OldName), path);
                        u = Update(root, path, rules, created: true, skipped);
                        break;
                    default:
                        u = Update(root, path, rules, created: c.Kind is DirChangeKind.Created or DirChangeKind.Renamed, skipped);
                        break;
                }
                texts |= u.Texts;
                reconcile |= u.Unclear;
            }
            catch (Exception e) when (IsFsError(e))
            {
                Trace.TraceWarning(@"Indexer: Änderung an " + path + @" nicht übernommen: " + e.Message);
                reconcile = true;
            }
        }
        if (texts) RequestTexts();
        if (renew)
        {
            // M2: die alte Überwachung weg, der Abgleich legt eine neue an, wenn der Suchort erreichbar ist
            IDirWatcher? old;
            lock (_lock) _watchers.Remove(root, out old);
            old?.Dispose();
        }
        // I2: unklar (Netz, Zugriff) oder Überlauf: der Abgleich des Suchorts klärt – mit den Regeln für nicht erreichbare Orte
        if (renew || reconcile) Background(WalkRootAsync(root), @"Abgleich nach Überwachung");
    }

    /// <summary>Durchlauf eines Suchorts der Einstellungen ohne auf die Texte zu warten.</summary>
    Task WalkRootAsync(string root)
    {
        SearchSettings s = Snapshot();
        List<SearchLocation> all = Locations(s);
        return WalkPassAsync(These(all, root), all, s.SkipHidden, _stop.Token);
    }

    /// <summary>Ergebnis einer übernommenen Änderung: Text muss gelesen werden; unklar (Fehler beim Fragen – nichts entfernt).</summary>
    readonly record struct Updated(bool Texts, bool Unclear);

    /// <summary>
    /// Eine neue oder geänderte Datei bzw. ein neuer Ordner (samt Inhalt, z. B. hineinverschoben): Metadaten übernehmen. Was in einem Ordner liegt,
    /// den die Regeln überspringen, oder „nicht gefunden“ wird, fällt heraus; lässt sich ein Pfad nicht fragen, bleibt alles (unklar).
    /// </summary>
    Updated Update(string root, string path, WalkRules rules, bool created, Dictionary<string, bool> skipped)
    {
        switch (InSkippedFolder(root, path, rules, skipped))
        {
            case null: return new Updated(false, true);
            case true:
                _store.Remove(path);
                return default;
        }
        switch (LookupUnder(root, path, out FileEntry? e))
        {
            case Found.Unknown: return new Updated(false, true);
            case Found.Gone:
                _store.Remove(path);
                return default;
        }
        if (!e!.IsDir) return new Updated(_store.UpsertMeta(path, e), false);
        if (e.IsLink || rules.Skips(e))
        {
            _store.Remove(path);
            return default;
        }
        if (!created) return default;                                  // nur die Ordnerzeit hat sich geändert
        bool texts = false, unclear = false;
        var batch = new List<(string, FileEntry)>();
        foreach (WalkItem item in TreeWalker.Walk(Fs, path, rules, includeDirs: false, (_, _) => unclear = true, _stop.Token))
        {
            batch.Add((FsPath.Combine(item.Dir, item.Entry.Name), item.Entry));
            if (batch.Count >= WalkBatch) texts |= Upsert(batch);
        }
        texts |= Upsert(batch);
        return new Updated(texts, unclear);
    }

    bool Upsert(List<(string Path, FileEntry Entry)> batch)
    {
        int docs = 0;
        if (batch.Count > 0)
            _store.Batch(() =>
            {
                foreach ((string p, FileEntry e) in batch)
                    if (_store.UpsertMeta(p, e)) docs++;
            });
        batch.Clear();
        AddTotal(docs);
        return docs > 0;
    }

    /// <summary>
    /// Liegt <paramref name="path"/> unter dem Suchort in einem Ordner, den der Durchlauf überspringt (versteckt, System, Link)? null: ein
    /// Ordner auf dem Weg ließ sich nicht fragen (unklar).
    /// </summary>
    bool? InSkippedFolder(string root, string path, WalkRules rules, Dictionary<string, bool> skipped)
    {
        for (string? dir = FsPath.Parent(path); dir != null && !Cmp.Equals(dir, root) && FsPath.IsSameOrInside(root, dir, Cmp); dir = FsPath.Parent(dir))
        {
            if (!skipped.TryGetValue(dir, out bool skip))
            {
                switch (Lookup(dir, out FileEntry? e))
                {
                    case Found.Unknown: return null;
                    case Found.Gone: skip = false; break;                  // weg: die Datei darunter auch – das klärt ihr eigener Stat
                    default: skip = e!.IsLink || rules.Skips(e); break;
                }
                skipped[dir] = skip;
            }
            if (skip) return true;
        }
        return false;
    }

    /// <summary>
    /// Ein erkannter Text für alle Einträge mit dieser Prüfsumme: für die ohne eigenen Text (<see cref="TextState.NoTextLayer"/>) und – mit
    /// <paramref name="replace"/> (der Text ist neu oder geändert) – auch für die, die schon einen erkannten Text haben.
    /// </summary>
    void IngestOcr(string sha, bool replace)
    {
        if (!OcrStore.IsSha(sha)) return;
        List<IndexedFile> files = _store.FilesWithSha(sha)
            .Where(f => f.State == TextState.NoTextLayer || (replace && f.State == TextState.Indexed && f.Ocr)).ToList();
        if (files.Count == 0) return;
        IReadOnlyList<string>? pages = _ocr.TryRead(sha);
        if (pages == null) return;
        IndexText t = FromOcr(pages);
        foreach (IndexedFile f in files) _store.SetText(f.Path, t, sha, ocr: true, f.Entry);
        Raise();
    }

    /// <summary>Erkannter Text als Text für den Index – mit den Grenzen je Datei.</summary>
    static IndexText FromOcr(IReadOnlyList<string> pages)
    {
        var list = new List<string>();
        int chars = 0;
        bool truncated = pages.Count > IndexLimits.MaxPages;
        foreach (string p in pages.Take(IndexLimits.MaxPages))
        {
            if (chars + p.Length > IndexLimits.MaxChars)
            {
                list.Add(p[..(IndexLimits.MaxChars - chars)]);
                truncated = true;
                break;
            }
            list.Add(p);
            chars += p.Length;
        }
        return new IndexText(list, Paged: true, truncated, TextState.Indexed, null);
    }

    // ================================================================ Dokumenttext

    /// <summary>Weckt das Lesen der Dokumente; fertig nach einem vollständigen Durchgang, der danach beginnt.</summary>
    Task TextsAsync()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            if (_disposed) tcs.TrySetCanceled();
            else _textWaiters.Add(tcs);
        }
        RequestTexts();
        return tcs.Task;
    }

    void RequestTexts()
    {
        lock (_lock)
        {
            if (_textSignal.CurrentCount > 0) return;
            try { _textSignal.Release(); }
            catch (SemaphoreFullException) { }
        }
    }

    async Task PumpAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await _textSignal.WaitAsync(ct).ConfigureAwait(false);
                List<TaskCompletionSource> waiters;
                lock (_lock)
                {
                    waiters = _textWaiters;
                    _textWaiters = [];
                }
                try
                {
                    await ReadTextsAsync(ct).ConfigureAwait(false);
                    await Task.Run(MarkComplete, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    foreach (TaskCompletionSource w in waiters) w.TrySetCanceled(ct);
                    throw;
                }
                catch (Exception e)
                {
                    Trace.TraceError(@"Indexer: Lesen von Dokumenttext warf " + e);
                }
                foreach (TaskCompletionSource w in waiters) w.TrySetResult();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            List<TaskCompletionSource> rest;
            lock (_lock)
            {
                rest = _textWaiters;
                _textWaiters = [];
            }
            foreach (TaskCompletionSource w in rest) w.TrySetCanceled();
        }
    }

    /// <summary>Ein Durchgang über alle zu lesenden Dokumente erreichbarer Suchorte der Einstellungen.</summary>
    async Task ReadTextsAsync(CancellationToken ct)
    {
        List<string> roots;
        lock (_lock)
        {
            roots = [.. _reachable];
            _problem = null;
        }
        List<SearchLocation> settingsRoots = Locations(Snapshot());
        roots = roots.Where(r => settingsRoots.Exists(l => Cmp.Equals(l.Path, r))).ToList();
        if (roots.Count == 0) return;
        long pending = await Task.Run(() => _store.Roots().Where(r => roots.Exists(x => Cmp.Equals(x, r.Path))).Sum(r => r.Pending), ct)
            .ConfigureAwait(false);
        if (pending == 0) return;
        lock (_lock)
        {
            if (_walking == 0 && !_reading) _done = 0;            // ein neuer Durchgang zählt von vorn
            _reading = true;
            _total = (int)Math.Min(int.MaxValue, _done + pending);
        }
        Raise();
        using var slots = new SemaphoreSlim(Workers);
        var running = new List<Task>();
        var down = new CancellationTokenSource();   // der Leseprozess lässt sich nicht starten: keine weiteren Dateien
        try
        {
            long cursor = 0;
            while (!down.IsCancellationRequested)
            {
                IReadOnlyList<IndexedFile> next = await Task.Run(() => _store.PendingTexts(TextBatch, cursor), ct).ConfigureAwait(false);
                if (next.Count == 0) break;
                cursor = next[^1].Id;
                foreach (IndexedFile f in next)
                {
                    string? root = roots.Find(r => FsPath.IsSameOrInside(r, f.Path, Cmp));
                    if (root == null) continue;
                    await slots.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        await WhenResumedAsync(ct).ConfigureAwait(false);   // angehalten: laufende Dateien werden fertig, keine neue beginnt
                    }
                    catch
                    {
                        slots.Release();
                        throw;
                    }
                    if (down.IsCancellationRequested)
                    {
                        slots.Release();
                        break;
                    }
                    running.Add(ReadOneAsync(f, root, slots, down, ct));
                    running.RemoveAll(t => t.IsCompleted);
                }
            }
        }
        finally
        {
            try { await Task.WhenAll(running).ConfigureAwait(false); }
            finally
            {
                down.Dispose();
                lock (_lock)
                {
                    _reading = false;
                    _root = null;
                }
                Raise();
            }
        }
    }

    async Task ReadOneAsync(IndexedFile f, string root, SemaphoreSlim slots, CancellationTokenSource down, CancellationToken ct)
    {
        try
        {
            SetRoot(root);
            IndexText t;
            try
            {
                t = await _readers.ReadAsync(f.Path, interactive: false, ct).ConfigureAwait(false);
            }
            catch (FsException e)
            {
                // S4-R3: kein Fehler dieser Datei – der Leseprozess lässt sich nicht starten; die Dokumente bleiben zu lesen
                lock (_lock) _problem = L.F("Dokumenttext lässt sich gerade nicht lesen: {0}", e.Message);
                try { down.Cancel(); } catch (ObjectDisposedException) { }
                return;
            }
            string? sha = null;
            bool ocr = false;
            if (t.State == TextState.NoTextLayer)
            {
                sha = await OnThread(() => Hash(f.Path, ct), @"aitri-index-hash").ConfigureAwait(false);
                if (sha != null && _ocr.TryRead(sha) is { } pages)
                {
                    t = FromOcr(pages);
                    ocr = true;
                }
            }
            await Task.Run(() => _store.SetText(f.Path, t, sha, ocr, f.Entry), ct).ConfigureAwait(false);
            lock (_lock) _done++;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            Trace.TraceError(@"Indexer: Text von " + f.Path + @": " + e);
        }
        finally
        {
            slots.Release();
            Raise();
        }
    }

    /// <summary>SHA-256 der Datei (gelesen über das Dateisystem, nur die Prüfsumme); null, wenn sie sich nicht lesen lässt.</summary>
    string? Hash(string path, CancellationToken ct)
    {
        try
        {
            using Stream s = Fs.OpenRead(path);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[81920];
            int n;
            while ((n = s.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                sha.AppendData(buffer, 0, n);
            }
            return Convert.ToHexStringLower(sha.GetHashAndReset());
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null;   // nicht lesbar: ohne Prüfsumme (ein erkannter Text findet die Datei dann erst nach dem nächsten Lesen)
        }
    }

    async Task WhenResumedAsync(CancellationToken ct)
    {
        Task resume;
        lock (_lock) resume = _resume.Task;
        await resume.WaitAsync(ct).ConfigureAwait(false);
    }

    // ================================================================ Bedienung

    /// <summary>Hält das Lesen von Dokumenttext an; laufende Dateien werden fertig gelesen. Abgleich und Überwachung laufen weiter.</summary>
    public void Pause()
    {
        lock (_lock)
        {
            if (_paused) return;
            _paused = true;
            _resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        Raise();
    }

    public void Resume()
    {
        TaskCompletionSource r;
        lock (_lock)
        {
            if (!_paused) return;
            _paused = false;
            r = _resume;
        }
        r.TrySetResult();
        Raise();
    }

    /// <summary>Gleicht alle Suchorte jetzt ab (<see cref="ReconcileAsync"/>), ganz im Hintergrund (der Aufrufer kann der UI-Thread sein).</summary>
    public Task UpdateNowAsync() => Task.Run(() => ReconcileAsync(null, _stop.Token));

    /// <summary>
    /// Nimmt einen Suchort auf (bzw. übernimmt geänderte Ausschlüsse) und beginnt seinen Erstaufbau im Hintergrund; fertig, sobald er im Index
    /// steht. Der Suchort muss <b>vorher</b> in den Einstellungen stehen (F21: sie sind maßgeblich – sonst würden Abgleich, Überwachung und
    /// Lesen ihn übergehen); sonst <see cref="InvalidOperationException"/> mit Grund, und nichts ändert sich. Es gelten Pfad und Ausschlüsse
    /// aus den Einstellungen.
    /// </summary>
    public Task AddLocationAsync(SearchLocation l)
    {
        ArgumentNullException.ThrowIfNull(l);
        ArgumentException.ThrowIfNullOrWhiteSpace(l.Path);
        SearchSettings s = Snapshot();
        List<SearchLocation> all = Locations(s);
        string path = FsPath.Normalize(l.Path);
        SearchLocation loc = all.Find(x => Cmp.Equals(x.Path, path))
            ?? throw new InvalidOperationException(L.F("Der Suchort {0} steht nicht in den Einstellungen.", path));
        return Task.Run(() =>
        {
            _store.AddRoot(loc.Path, loc.Excluded);
            Background(ReconcileCoreAsync([loc], all, s.SkipHidden, _stop.Token), @"Erstaufbau");
        });
    }

    /// <summary>Entfernt einen Suchort samt seiner Einträge (und der erkannten Texte, die nur er benutzt).</summary>
    public Task RemoveLocationAsync(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string root = FsPath.Normalize(path);
        return Task.Run(async () =>
        {
            IDirWatcher? w;
            Lane? lane;
            lock (_lock)
            {
                _reachable.Remove(root);
                _walkedComplete.Remove(root);
                _watchers.Remove(root, out w);
                _lanes.Remove(root, out lane);
            }
            w?.Dispose();
            lane?.Dispose();
            await _pass.WaitAsync(_stop.Token).ConfigureAwait(false);
            try { _store.RemoveRoot(root); }
            finally { _pass.Release(); }
            Raise();
        });
    }

    /// <summary>
    /// Löscht den Index eines Suchorts bzw. den ganzen (null) samt erkannter Texte; was in den Einstellungen steht, wird danach neu aufgebaut.
    /// </summary>
    public Task DeleteIndexAsync(string? location)
    {
        string? root = location == null ? null : FsPath.Normalize(location);
        return Task.Run(async () =>
        {
            await _pass.WaitAsync(_stop.Token).ConfigureAwait(false);
            try
            {
                if (root == null) _store.Clear();
                else _store.RemoveRoot(root);
                lock (_lock)
                {
                    if (root == null) _walkedComplete.Clear();
                    else _walkedComplete.Remove(root);
                }
                SyncRoots(Snapshot());
            }
            finally { _pass.Release(); }
            Raise();
            Background(ReconcileAsync(root, _stop.Token), @"Neuaufbau");
        });
    }

    // ================================================================ Hilfen

    /// <summary>Der Durchlauf hat Dokumente gefunden, deren Text fehlt: sie zählen schon mit („Index: 0 von 1.240“).</summary>
    void AddTotal(int docs)
    {
        if (docs <= 0) return;
        lock (_lock) _total += docs;
        Raise();
    }

    void SetRoot(string? root)
    {
        lock (_lock) _root = root;
    }

    void Raise()
    {
        try { Changed?.Invoke(); }
        catch (Exception e) { Trace.TraceError(@"Indexer: Changed warf " + e); }
    }

    static bool IsFsError(Exception e) => e is FsException or IOException or UnauthorizedAccessException;

    /// <summary>Führt <paramref name="work"/> auf einem eigenen Hintergrundthread niedriger Priorität aus (F35: nie die Priorität des Pools ändern).</summary>
    static Task<T> OnThread<T>(Func<T> work, string name)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            try { tcs.TrySetResult(work()); }
            catch (OperationCanceledException e) { tcs.TrySetCanceled(e.CancellationToken); }
            catch (Exception e) { tcs.TrySetException(e); }
        })
        { IsBackground = true, Name = name, Priority = ThreadPriority.BelowNormal };
        t.Start();
        return tcs.Task;
    }

    /// <summary>Eine aufgegebene Aufgabe (hängt noch): ihre Ausnahme später nicht unbeobachtet lassen.</summary>
    static void Observe(Task t) => t.ContinueWith(static x => _ = x.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);

    static void Background(Task t, string what)
        => t.ContinueWith(x =>
        {
            if (x.Exception?.GetBaseException() is { } e and not OperationCanceledException and not ObjectDisposedException)
                Trace.TraceError(@"Indexer: " + what + @" warf " + e);
        }, TaskScheduler.Default);

    /// <summary>Beendet Überwachung, Abgleich und Lesen (laufende Leseprozesse werden abgebrochen). Speicher und Pool gehören dem Aufrufer.</summary>
    public async ValueTask DisposeAsync()
    {
        List<IDirWatcher> watchers;
        List<Lane> lanes;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            watchers = [.. _watchers.Values];
            _watchers.Clear();
            if (_ocrWatcher != null) watchers.Add(_ocrWatcher);
            _ocrWatcher = null;
            lanes = [.. _lanes.Values];
            _lanes.Clear();
        }
        _stop.Cancel();
        foreach (IDirWatcher w in watchers) w.Dispose();
        foreach (Lane lane in lanes) lane.Dispose();
        var tasks = new List<Task>();
        if (_loop != null) tasks.Add(_loop);
        if (_pump != null) tasks.Add(_pump);
        try { await Task.WhenAll(tasks).ConfigureAwait(false); }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }
    }
}
