using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    public enum LoadState { Idle, Loading, Slow, Failed }

    /// <summary>
    /// Ein Tab eines Panels: Ordner, Ansicht, Verlauf und Ladezustand. Der Ordner wird über <see cref="IShell.Watch"/> beobachtet. Statt
    /// eines Ordners kann der Tab eine Liste zeigen (Suchergebnis, flache Ansicht: <see cref="ShowListAsync"/>, PanelTab.List.cs).
    /// <para>
    /// Threads: Laden und Ordnerüberwachung laufen im Hintergrund. Jede Änderung an <see cref="View"/>, am Zustand und jedes
    /// <see cref="Changed"/> geht durch den Dispatcher <c>post</c> (Oberfläche: deren UI-Thread; Standard: sofort, unter einer Sperre).
    /// <c>NavigateAsync</c>, <c>GoUpAsync</c>, <c>RefreshAsync</c>, <c>CancelLoad</c>, <c>ShowListAsync</c>, <c>LeaveListAsync</c>,
    /// <c>ApplyPathChanges</c> und <c>Dispose</c> ruft man vom Dispatcher-Thread aus auf.
    /// In einer über <c>post</c> ausgeführten Aktion läuft nie ein Aufruf ins Dateisystem oder in die Shell (Stat, Watch, Aufzählen):
    /// das geschieht auf dem Thread-Pool bzw. dem Thread der Ordnerüberwachung, der Dispatcher bekommt nur fertige Ergebnisse.
    /// </para>
    /// </summary>
    public sealed partial class PanelTab : IDisposable
    {
        /// <summary>Ab so vielen geänderten Namen in einem Stapel wird neu gelesen, statt jeden einzeln zu prüfen.</summary>
        const int MaxStatPerBatch = 500;

        enum HistoryStep { None, Add, Back, Forward }

        readonly IFileSystem _fs;
        readonly IShell _shell;
        readonly Action<Action> _post;
        readonly DirectoryLoader _loader;
        readonly object _gate = new();

        string _path;
        bool _loaded;                 // _path wurde schon einmal geladen (sonst ist der Anfangspfad nur ein Vorschlag)
        int _gen;                     // Nummer des laufenden Ladevorgangs; ältere Rückmeldungen verfallen
        CancellationTokenSource? _cts;
        IDirWatcher? _watcher;        // beobachtet _path
        IDirWatcher? _pending;        // beobachtet das Ziel eines laufenden Ladevorgangs
        bool _dirty;                  // beim Laden kamen Änderungen, die der Lauf eventuell verpasst hat
        string? _quietVisit;          // das erste Anzeigen dieses Ordners zählt nicht als Besuch (Duplikat eines Tabs)
        bool _disposed;
        volatile LoadState _state = LoadState.Idle;

        public PanelTab(IPlatform platform, string path, Action<Action>? post = null, DirectoryLoader? loader = null)
        {
            _fs = platform.Fs;
            _shell = platform.Shell;
            _path = path;
            _post = post ?? (a => { lock (_gate) a(); });
            _loader = loader ?? new DirectoryLoader(_fs, TimeSpan.FromSeconds(3), 2000);
            View = new DirectoryView(_fs.NameComparer);
            History = new NavHistory(_fs.NameComparer);
        }

        public string Path => _path;
        public DirectoryView View { get; }
        public NavHistory History { get; }
        public LoadState State { get => _state; private set => _state = value; }
        /// <summary>Übersetzte Meldung des letzten Fehlers; null, wenn <see cref="State"/> nicht Failed ist.</summary>
        public string? Error { get; private set; }

        /// <summary>
        /// Die angezeigte Liste ist unvollständig: der Ordner wird gerade gelesen, oder das Lesen wurde abgebrochen bzw. scheiterte, nachdem
        /// schon Einträge angezeigt wurden (langsames Netzlaufwerk). Gilt bis zum nächsten vollständigen Laden; ein abgebrochenes Laden vor
        /// dem ersten Block oder ein abgebrochenes Neu-Laden lässt die alte Liste samt dieser Angabe stehen.
        /// </summary>
        public bool Partial { get; private set; }

        public event Action? Changed;
        /// <summary>Ein neuer Ordner wurde angezeigt (nicht beim Aktualisieren); für die Besuchsstatistik.</summary>
        public event Action<string>? Visited;

        // ---- Befehle ----

        /// <summary>
        /// Öffnet einen Ordner (zeigt der Tab eine Liste, verlässt er sie, sobald der Ordner da ist); ein laufendes Laden wird abgebrochen.
        /// Mit <paramref name="select"/> steht der Cursor danach auf dem Eintrag dieses Namens. Bei einem Fehler bleibt der alte Inhalt stehen
        /// und <see cref="State"/> ist Failed.
        /// </summary>
        public Task NavigateAsync(string path, bool addToHistory = true, string? select = null)
            => StartLoad(path, addToHistory ? HistoryStep.Add : HistoryStep.None, select);

        /// <summary>
        /// Das nächste Anzeigen von <paramref name="path"/> meldet keinen <see cref="Visited"/> (ein duplizierter Tab ist kein neuer Besuch).
        /// Gilt nur für das erste Übernehmen eines Ordners danach; ist es ein anderer, zählt er wie immer.
        /// </summary>
        internal void SkipNextVisit(string path) => _quietVisit = path;

        /// <summary>Geht in den übergeordneten Ordner; der Cursor steht dann auf dem verlassenen Ordner.</summary>
        public Task GoUpAsync()
        {
            string? parent = FsPath.Parent(_path);
            return parent == null ? Task.CompletedTask : StartLoad(parent, HistoryStep.Add, FsPath.Name(_path));
        }

        /// <summary>Einen Schritt im Verlauf zurück; der Verlauf rückt erst weiter, wenn der Ordner wirklich angezeigt wird.</summary>
        public Task GoBackAsync()
        {
            string? p = History.PeekBack();
            return p == null ? Task.CompletedTask : StartLoad(p, HistoryStep.Back, null);
        }

        public Task GoForwardAsync()
        {
            string? p = History.PeekForward();
            return p == null ? Task.CompletedTask : StartLoad(p, HistoryStep.Forward, null);
        }

        /// <summary>Liest den Ordner neu; in einem Listen-Tab führt es die Quelle erneut aus (Markierung und Cursor bleiben über den Pfad).</summary>
        public Task RefreshAsync() => _list != null ? RerunListAsync() : StartLoad(_path, HistoryStep.None, null);

        public void CancelLoad()
        {
            lock (_gate) _cts?.Cancel();
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _gen++;
                _cts?.Cancel();
                _watcher?.Dispose();
                _pending?.Dispose();
                _watcher = _pending = null;
                StopMeasure();
            }
        }

        // ---- Laden ----

        Task StartLoad(string target, HistoryStep step, string? selectName)
        {
            int gen;
            CancellationTokenSource cts;
            bool sameDir;
            StopMeasure();   // Ordnerwechsel und Neuladen brechen die Berechnung von Ordnergrößen ab (die Zeilen werden ersetzt)
            lock (_gate)
            {
                if (_disposed) return Task.CompletedTask;
                _cts?.Cancel();
                _pending?.Dispose();
                _pending = null;
                gen = ++_gen;
                cts = _cts = new CancellationTokenSource();
                _dirty = false;
                // eine Liste zeigt nicht den Ordner: ihn zu laden ist kein Neu-Laden, sondern ein Wechsel
                sameDir = _loaded && _list == null && _fs.NameComparer.Equals(target, _path);
            }
            return RunLoad(gen, cts, target, step, selectName, sameDir);
        }

        IDirWatcher? TryWatch(string dir)
        {
            IDirWatcher w;
            try { w = _shell.Watch(dir); }
            catch (Exception) { return null; }   // Ordner nicht beobachtbar: das Laden meldet den eigentlichen Fehler
            w.Changed += changes => OnWatched(w, changes);
            return w;
        }

        async Task RunLoad(int gen, CancellationTokenSource cts, string target, HistoryStep step, string? selectName, bool sameDir)
        {
            bool Stale() => gen != _gen || cts.IsCancellationRequested;
            // Beim Aktualisieren desselben Ordners bleibt die alte Ansicht stehen, bis alles gelesen ist; dann ersetzt ein einziges
            // SetEntries sie (Markierungen und Cursor bleiben dabei über die Namen erhalten, auch wenn Einträge in späteren Blöcken liegen).
            var collected = sameDir ? new List<FileEntry>() : null;
            bool committed = false;       // nur im Dispatcher-Kontext gelesen und geschrieben
            string? autoCursor = null;    // Name, auf den wir den Cursor selbst gesetzt haben (solange der Nutzer ihn nicht bewegt)
            bool selected = selectName == null;
            bool hasParent = FsPath.Parent(target) != null;
            IDirWatcher? pendingWatcher = null;

            Post(() =>
            {
                if (Stale()) return;
                State = LoadState.Loading;
                Error = null;
                Raise();
            });

            // Die Überwachung des Ziels wird vor dem Lesen geöffnet (so geht keine Änderung dazwischen verloren), aber nicht auf dem Dispatcher.
            // Auch sie kann hängen (getrenntes Netzlaufwerk): dann meldet dieselbe Wartezeit wie beim Lesen "antwortet nicht", und
            // Abbrechen wartet nicht auf sie – kommt sie später doch zurück, wird sie gleich wieder freigegeben.
            Exception? failure = null;
            if (!sameDir)
            {
                Task<IDirWatcher?> watching = Task.Run(() => TryWatch(target));
                IDirWatcher? w = null;
                using (new Timer(_ => OnSlow(), null, _loader.SlowAfter, Timeout.InfiniteTimeSpan))
                {
                    try { w = await watching.WaitAsync(cts.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (cts.IsCancellationRequested)
                    {
                        failure = new OperationCanceledException();
                        _ = watching.ContinueWith(t => t.Result?.Dispose(), CancellationToken.None,
                            TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
                    }
                }
                lock (_gate)
                {
                    if (_disposed || gen != _gen) { w?.Dispose(); w = null; }
                    else _pending = w;
                }
                pendingWatcher = w;
            }

            void OnChunk(IReadOnlyList<FileEntry> chunk) => Post(() =>
            {
                if (Stale()) return;
                if (collected != null) { collected.AddRange(chunk); return; }
                if (!committed)
                {
                    committed = true;
                    Partial = true;      // bis das Lesen vollständig fertig ist
                    View.UnmarkAll();
                    if (View.Filter.Length > 0 || View.Criteria != null) View.ClearFilters();   // anderer Ordner: alte Filter gelten nicht mehr
                    View.SetEntries(chunk, hasParent);
                    EndList();           // zeigte der Tab eine Liste, ist sie jetzt verlassen
                    View.Cursor = 0;
                    CommitPath(target, step, pendingWatcher);
                }
                else View.AddEntries(chunk);
                if (!selected) selected = View.TrySelect(selectName!);
                else if (selectName == null)
                {
                    // Cursor oben halten, solange der Nutzer nichts bewegt hat und Einträge davor eintrudeln
                    string? now = View.Current?.Entry.Name;
                    if (now == null || now == autoCursor || autoCursor == null) { View.Cursor = 0; autoCursor = View.Current?.Entry.Name; }
                }
                Raise();
            });

            void OnSlow() => Post(() =>
            {
                if (Stale() || State != LoadState.Loading) return;
                State = LoadState.Slow;
                Raise();
            });

            if (failure == null)
            {
                try { await _loader.LoadAsync(target, OnChunk, OnSlow, cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (cts.IsCancellationRequested) { failure = new OperationCanceledException(); }
                catch (Exception ex) { failure = ex; }
            }

            // Der angezeigte Ordner ist weg: den nächsten vorhandenen Elternordner suchen (Dateisystemzugriffe, daher hier und nicht im Dispatcher)
            string? upTarget = null, upChild = null;
            if (sameDir && failure is FsException { Error: FsError.NotFound })
                upTarget = FindExistingParent(target, out upChild);

            Task? follow = await PostAsync(() =>
            {
                if (_disposed || gen != _gen) return null;   // ein neuerer Ladevorgang hat übernommen
                if (failure is OperationCanceledException)
                {
                    // vom Nutzer abgebrochen: Zustand zurück, vorhandener Inhalt bleibt (nach dem ersten Block unvollständig: Partial bleibt gesetzt)
                    if (!committed) DropPending(pendingWatcher);
                    State = LoadState.Idle;
                    Raise();
                    return null;
                }
                if (failure != null)
                {
                    if (!committed) DropPending(pendingWatcher);
                    if (sameDir && failure is FsException { Error: FsError.NotFound } && upTarget != null)
                        return StartLoad(upTarget, HistoryStep.Add, upChild);
                    State = LoadState.Failed;
                    Error = failure.Message;
                    Raise();
                    return null;
                }
                if (collected != null)
                {
                    View.SetEntries(collected, hasParent);
                    if (selectName != null) View.TrySelect(selectName);
                }
                State = LoadState.Idle;
                Error = null;
                Partial = false;
                Raise();
                if (_dirty) { _dirty = false; _ = StartLoad(_path, HistoryStep.None, null); }
                return null;
            }).ConfigureAwait(false);
            if (follow != null) await follow.ConfigureAwait(false);
        }

        /// <summary>Übernimmt den neuen Ordner (läuft im Dispatcher-Kontext, beim ersten Block).</summary>
        void CommitPath(string target, HistoryStep step, IDirWatcher? pendingWatcher)
        {
            lock (_gate)
            {
                _watcher?.Dispose();
                _watcher = pendingWatcher;
                if (ReferenceEquals(_pending, pendingWatcher)) _pending = null;
            }
            _path = target;
            _loaded = true;
            switch (step)
            {
                case HistoryStep.Add: History.Visit(target); break;
                case HistoryStep.Back: History.Back(); break;
                case HistoryStep.Forward: History.Forward(); break;
            }
            bool quiet = string.Equals(_quietVisit, target, StringComparison.Ordinal);
            _quietVisit = null;
            if (quiet) return;
            try { Visited?.Invoke(target); }
            catch (Exception ex) { Trace.TraceError("PanelTab: Visited-Handler warf " + ex.GetType().Name + ": " + ex.Message); }
        }

        void DropPending(IDirWatcher? w)
        {
            if (w == null) return;
            lock (_gate) { if (ReferenceEquals(_pending, w)) _pending = null; }
            w.Dispose();
        }

        /// <summary>Nächster vorhandener Elternordner (null, wenn keiner); <paramref name="child"/> ist der zuletzt verlassene Name. Nicht im Dispatcher aufrufen.</summary>
        string? FindExistingParent(string path, out string child)
        {
            child = FsPath.Name(path);
            string? p = FsPath.Parent(path);
            while (p != null && !Exists(p)) { child = FsPath.Name(p); p = FsPath.Parent(p); }
            return p;
        }

        bool Exists(string path)
        {
            try { return _fs.Stat(path) != null; }
            catch (Exception) { return true; }   // nicht lesbar heißt nicht "weg"
        }

        // ---- Ordnerüberwachung ----

        /// <summary>Läuft auf dem Thread der Ordnerüberwachung. Alle Dateisystemzugriffe geschehen hier; der Dispatcher bekommt nur das Ergebnis.</summary>
        void OnWatched(IDirWatcher w, IReadOnlyList<DirChange> changes)
        {
            try
            {
                string dir;
                lock (_gate)
                {
                    if (_disposed) return;
                    bool isPending = ReferenceEquals(w, _pending);
                    if (!isPending && !ReferenceEquals(w, _watcher)) return;   // veraltet (auch eine nach Dispose noch laufende Auslieferung)
                    if (isPending || State is LoadState.Loading or LoadState.Slow) { _dirty = true; return; }
                    dir = _path;
                }

                bool refresh = false;
                foreach (var c in changes) if (c.Kind == DirChangeKind.Overflow) refresh = true;
                if (!refresh && !Exists(dir)) refresh = true;   // neu lesen; ist der Ordner weg, wechselt das Laden zum Elternordner

                Dictionary<string, FileEntry?>? stats = null;
                if (!refresh)
                {
                    stats = new Dictionary<string, FileEntry?>(_fs.NameComparer);
                    try
                    {
                        foreach (var c in changes)
                        {
                            if (c.Kind is DirChangeKind.Deleted || stats.ContainsKey(c.Name)) continue;
                            if (stats.Count >= MaxStatPerBatch) { refresh = true; break; }
                            stats[c.Name] = _fs.Stat(FsPath.Combine(dir, c.Name));
                        }
                    }
                    catch (Exception) { refresh = true; }   // nicht lesbarer Eintrag: lieber den ganzen Ordner neu lesen
                }

                Post(() =>
                {
                    if (_disposed || !ReferenceEquals(w, _watcher)) return;
                    if (State is LoadState.Loading or LoadState.Slow) { _dirty = true; return; }
                    if (refresh || stats == null) { _ = StartLoad(_path, HistoryStep.None, null); return; }
                    View.Apply(changes, n => stats.TryGetValue(n, out var e) ? e : null);
                    Raise();
                });
            }
            catch (Exception ex)
            {
                Trace.TraceError("PanelTab: Ordnerüberwachung warf " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        // ---- Dispatcher ----

        void Post(Action a) => _post(a);

        Task<T> PostAsync<T>(Func<T> f)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            _post(() =>
            {
                try { tcs.SetResult(f()); }
                catch (Exception ex) { tcs.SetException(ex); }
            });
            return tcs.Task;
        }

        /// <summary>Ein Fehler in einem Abonnenten darf weder den Dispatcher noch ein Laden stören.</summary>
        void Raise()
        {
            try { Changed?.Invoke(); }
            catch (Exception ex) { Trace.TraceError("PanelTab: Changed-Handler warf " + ex.GetType().Name + ": " + ex.Message); }
        }
    }
}
