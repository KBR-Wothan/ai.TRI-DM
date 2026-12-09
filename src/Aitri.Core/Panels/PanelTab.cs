using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    public enum LoadState { Idle, Loading, Slow, Failed }

    /// <summary>
    /// Ein Tab eines Panels: Ordner, Ansicht, Verlauf und Ladezustand. Der Ordner wird über <see cref="IShell.Watch"/> beobachtet.
    /// <para>
    /// Threads: Laden und Ordnerüberwachung laufen im Hintergrund. Jede Änderung an <see cref="View"/>, am Zustand und jedes
    /// <see cref="Changed"/> geht durch den Dispatcher <c>post</c> (Oberfläche: deren UI-Thread; Standard: sofort, unter einer Sperre).
    /// <c>NavigateAsync</c>, <c>GoUpAsync</c>, <c>RefreshAsync</c>, <c>CancelLoad</c> und <c>Dispose</c> ruft man vom Dispatcher-Thread aus auf.
    /// </para>
    /// </summary>
    public sealed class PanelTab : IDisposable
    {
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
        bool _disposed;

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
        public LoadState State { get; private set; } = LoadState.Idle;
        /// <summary>Übersetzte Meldung des letzten Fehlers; null, wenn <see cref="State"/> nicht Failed ist.</summary>
        public string? Error { get; private set; }

        public event Action? Changed;
        /// <summary>Ein neuer Ordner wurde angezeigt (nicht beim Aktualisieren); für die Besuchsstatistik.</summary>
        public event Action<string>? Visited;

        // ---- Befehle ----

        /// <summary>Öffnet einen Ordner; ein laufendes Laden wird abgebrochen. Bei einem Fehler bleibt der alte Inhalt stehen und <see cref="State"/> ist Failed.</summary>
        public Task NavigateAsync(string path, bool addToHistory = true) => StartLoad(path, addToHistory, null);

        /// <summary>Geht in den übergeordneten Ordner; der Cursor steht dann auf dem verlassenen Ordner.</summary>
        public Task GoUpAsync()
        {
            string? parent = FsPath.Parent(_path);
            return parent == null ? Task.CompletedTask : StartLoad(parent, true, FsPath.Name(_path));
        }

        public Task RefreshAsync() => StartLoad(_path, false, null);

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
            }
        }

        // ---- Laden ----

        Task StartLoad(string target, bool addToHistory, string? selectName)
        {
            int gen;
            CancellationTokenSource cts;
            IDirWatcher? pending = null;
            bool sameDir;
            lock (_gate)
            {
                if (_disposed) return Task.CompletedTask;
                _cts?.Cancel();
                _pending?.Dispose();
                _pending = null;
                gen = ++_gen;
                cts = _cts = new CancellationTokenSource();
                _dirty = false;
                sameDir = _loaded && _fs.NameComparer.Equals(target, _path);
                if (!sameDir) _pending = pending = TryWatch(target);
            }
            return RunLoad(gen, cts, target, addToHistory, selectName, sameDir, pending);
        }

        IDirWatcher? TryWatch(string dir)
        {
            IDirWatcher w;
            try { w = _shell.Watch(dir); }
            catch (Exception) { return null; }   // Ordner nicht beobachtbar: das Laden meldet den eigentlichen Fehler
            w.Changed += changes => OnWatched(w, changes);
            return w;
        }

        async Task RunLoad(int gen, CancellationTokenSource cts, string target, bool addToHistory, string? selectName, bool sameDir, IDirWatcher? pendingWatcher)
        {
            bool Stale() => gen != _gen || cts.IsCancellationRequested;
            // Beim Aktualisieren desselben Ordners bleibt die alte Ansicht stehen, bis alles gelesen ist; dann ersetzt ein einziges
            // SetEntries sie (Markierungen und Cursor bleiben dabei über die Namen erhalten, auch wenn Einträge in späteren Blöcken liegen).
            var collected = sameDir ? new List<FileEntry>() : null;
            bool committed = false;       // nur im Dispatcher-Kontext gelesen und geschrieben
            string? autoCursor = null;    // Name, auf den wir den Cursor selbst gesetzt haben (solange der Nutzer ihn nicht bewegt)
            bool selected = selectName == null;
            bool hasParent = FsPath.Parent(target) != null;

            Post(() =>
            {
                if (Stale()) return;
                State = LoadState.Loading;
                Error = null;
                Raise();
            });

            void OnChunk(IReadOnlyList<FileEntry> chunk) => Post(() =>
            {
                if (Stale()) return;
                if (collected != null) { collected.AddRange(chunk); return; }
                if (!committed)
                {
                    committed = true;
                    View.UnmarkAll();
                    View.SetEntries(chunk, hasParent);
                    View.Cursor = 0;
                    CommitPath(target, addToHistory, pendingWatcher);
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

            Exception? failure = null;
            try { await _loader.LoadAsync(target, OnChunk, OnSlow, cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { failure = new OperationCanceledException(); }
            catch (Exception ex) { failure = ex; }

            Task? follow = await PostAsync(() =>
            {
                if (_disposed || gen != _gen) return null;   // ein neuerer Ladevorgang hat übernommen
                if (failure is OperationCanceledException)
                {
                    // vom Nutzer abgebrochen: Zustand zurück, vorhandener Inhalt bleibt
                    if (!committed) DropPending(pendingWatcher);
                    State = LoadState.Idle;
                    Raise();
                    return null;
                }
                if (failure != null)
                {
                    if (!committed) DropPending(pendingWatcher);
                    if (sameDir && failure is FsException { Error: FsError.NotFound })
                        return GoToExistingParent();      // der angezeigte Ordner ist weg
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
                Raise();
                if (_dirty) { _dirty = false; _ = StartLoad(_path, false, null); }
                return null;
            }).ConfigureAwait(false);
            if (follow != null) await follow.ConfigureAwait(false);
        }

        /// <summary>Übernimmt den neuen Ordner (läuft im Dispatcher-Kontext, beim ersten Block).</summary>
        void CommitPath(string target, bool addToHistory, IDirWatcher? pendingWatcher)
        {
            _watcher?.Dispose();
            _watcher = pendingWatcher;
            if (ReferenceEquals(_pending, pendingWatcher)) _pending = null;
            _path = target;
            _loaded = true;
            if (addToHistory) History.Visit(target);
            Visited?.Invoke(target);
        }

        void DropPending(IDirWatcher? w)
        {
            if (w == null) return;
            if (ReferenceEquals(_pending, w)) _pending = null;
            w.Dispose();
        }

        /// <summary>Der angezeigte Ordner existiert nicht mehr: zum nächsten vorhandenen Elternordner wechseln.</summary>
        Task? GoToExistingParent()
        {
            string child = FsPath.Name(_path);
            string? p = FsPath.Parent(_path);
            while (p != null && !Exists(p)) { child = FsPath.Name(p); p = FsPath.Parent(p); }
            if (p == null)
            {
                State = LoadState.Failed;
                Error = new FsException(FsError.NotFound, _path, "").Message;
                Raise();
                return null;
            }
            return StartLoad(p, true, child);
        }

        bool Exists(string path)
        {
            try { return _fs.Stat(path) != null; }
            catch (Exception) { return true; }   // nicht lesbar heißt nicht "weg"
        }

        // ---- Ordnerüberwachung ----

        void OnWatched(IDirWatcher w, IReadOnlyList<DirChange> changes) => Post(() =>
        {
            if (_disposed) return;
            bool isPending = ReferenceEquals(w, _pending);
            if (!isPending && !ReferenceEquals(w, _watcher)) return;   // veraltet (auch eine nach Dispose noch laufende Auslieferung)
            if (isPending || State is LoadState.Loading or LoadState.Slow) { _dirty = true; return; }
            bool overflow = false;
            foreach (var c in changes) if (c.Kind == DirChangeKind.Overflow) overflow = true;
            if (overflow || !Exists(_path))
            {
                _ = StartLoad(_path, false, null);   // neu lesen; ist der Ordner weg, wechselt das Laden zum Elternordner
                return;
            }
            string dir = _path;
            View.Apply(changes, name => _fs.Stat(FsPath.Combine(dir, name)));
            Raise();
        });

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

        void Raise() => Changed?.Invoke();
    }
}
