using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    // Listen-Tabs (Konzept 5.1): statt eines Ordners zeigt der Tab die Einträge einer Listenquelle (Suchergebnis, flache Ansicht), jeden mit
    // seinem vollen Pfad. Solange er das tut, ist die Ordnerüberwachung aus; eigene Änderungen führt ApplyPathChanges nach, Strg+R führt die
    // Quelle erneut aus. Jede Navigation in einen Ordner verlässt die Liste. Threads wie im übrigen Tab: die Quelle läuft im Hintergrund,
    // ihre Blöcke kommen über den Dispatcher.
    public sealed partial class PanelTab
    {
        ListSource? _list;
        bool _cancelled;
        SortKey _folderSort = SortKey.Name;   // Sortierung des Ordners, bevor die Liste kam (gilt nach dem Verlassen wieder)
        bool _folderDescending;
        string? _folderPath;                  // Ordner des Tabs, bevor die Liste kam
        // eigene Änderungen, die während eines Laufs der Quelle kamen (je Stapel, in ihrer Reihenfolge): die Quelle sah noch den alten Stand –
        // nach jedem Übernehmen aus dem Lauf (Block, Ersetzen, Ende des erneuten Laufs) werden sie auf das Übernommene noch einmal angewandt
        readonly List<IReadOnlyList<PathChange>> _runChanges = new();
        bool _listRunning;

        /// <summary>Die Quelle der gezeigten Liste; null, wenn der Tab einen Ordner zeigt.</summary>
        public ListSource? List => _list;

        public bool IsList => _list != null;

        /// <summary>
        /// Favoritenreiter (Doppelklick auf den Reiter): steht links, öffnet bei jedem Start wieder – auch wenn er vorher geschlossen wurde –
        /// und bleibt bei „Andere schließen“ stehen. Nur Ordner-Tabs (<see cref="PanelSide.ToggleFavorite"/>).
        /// </summary>
        public bool IsFavorite { get; set; }

        /// <summary>Das Einlesen der Liste wurde abgebrochen (Esc): sie ist unvollständig (Teilliste). Gilt bis zum nächsten vollständigen Lauf.</summary>
        public bool Cancelled => _cancelled;

        /// <summary>
        /// Warum die Liste nach einem zu Ende gelaufenen Lauf trotzdem unvollständig ist – von der Quelle (<see cref="IListSink.Incomplete"/>,
        /// z. B. „Nicht lesbar: B\C – Liste unvollständig“), für die Statuszeile; dann ist auch <see cref="Partial"/> gesetzt. Null: vollständig,
        /// abgebrochen (<see cref="Cancelled"/>), gescheitert oder kein Listen-Tab. Gilt bis zum nächsten vollständigen Lauf.
        /// </summary>
        public string? IncompleteReason { get; private set; }

        /// <summary>Voller Pfad eines Eintrags: in einer Liste sein eigener Ordner, sonst der Ordner des Tabs, dann der Name.</summary>
        public string PathOf(FileItem item) => item.FullPath ?? FsPath.Combine(_path, item.Entry.Name);

        /// <summary>
        /// Der echte Ordner des Tabs: <see cref="Path"/>, in einer Liste deren <see cref="ListSource.HomeDir"/> (im zip der Ordner, in dem das
        /// Archiv liegt – <see cref="Path"/> ist dort ein Pfad im Archiv). Für alles, was einen Ordner auf dem Datenträger braucht (neuer Tab,
        /// Arbeitsordner der Befehlszeile, Verlassen der Liste).
        /// </summary>
        public string FolderPath => _list?.HomeDir is { Length: > 0 } home ? FsPath.Normalize(home) : _path;

        /// <summary>
        /// Zeigt die Einträge von <paramref name="source"/> statt des Ordners: Ordnerüberwachung aus, Filter und Markierung leer, sortiert nach
        /// <see cref="ListSource.InitialSort"/> (Ordner; die Ordneransicht eines zip nach Name – wechselt sie nur den Ordner im Archiv, bleibt die
        /// Sortierung); <see cref="Path"/> wird der Ausgangsordner der Quelle (ohne einen bleibt er). Die Blöcke erscheinen, sobald sie kommen. Die
        /// Aufgabe endet, wenn die Quelle fertig, abgebrochen (<see cref="Cancelled"/>) oder gescheitert ist (<see cref="LoadState.Failed"/>).
        /// </summary>
        public Task ShowListAsync(ListSource source)
        {
            int gen;
            CancellationTokenSource cts;
            StopMeasure();
            lock (_gate)
            {
                if (_disposed) return Task.CompletedTask;
                _cts?.Cancel();
                _pending?.Dispose();
                _pending = null;
                _watcher?.Dispose();          // die Liste beobachtet keinen Ordner
                _watcher = null;
                gen = ++_gen;
                cts = _cts = new CancellationTokenSource();
                _dirty = false;
            }
            if (_list == null)
            {
                _folderSort = View.Sort;
                _folderDescending = View.Descending;
                _folderPath = _path;
            }
            bool keepSort = _list is { Kind: ListKind.Zip } before && source.Kind == ListKind.Zip && before.InitialSort == source.InitialSort;
            _list = source;
            _cancelled = false;
            IncompleteReason = null;
            if (source.BaseDir is { Length: > 0 } baseDir) _path = FsPath.Normalize(baseDir);
            View.UnmarkAll();
            View.ClearFilters();
            View.SetListEntries(Array.Empty<ListEntry>(), source.BaseDir);
            if (!keepSort) View.SetSort(source.InitialSort, false);
            View.Cursor = 0;
            State = LoadState.Loading;
            Error = null;
            Partial = true;      // bis die Quelle vollständig fertig ist
            _runChanges.Clear();
            _listRunning = true;
            Raise();
            return RunList(gen, cts, source, rerun: false);
        }

        /// <summary>
        /// Verlässt die Liste: zurück zur Ordneransicht von <see cref="FolderPath"/> (Sortierung wie vor der Liste; ein zip: der Ordner, in dem
        /// es liegt). Liegt <paramref name="cursorPath"/> darunter, steht der Cursor auf dem obersten Eintrag dort, der ihn enthält (beim zip:
        /// <see cref="ZipSource.ZipFile"/> – der Cursor auf dem Archiv). Zeigt der Tab keine Liste: nichts.
        /// </summary>
        public Task LeaveListAsync(string? cursorPath = null)
        {
            if (_list == null) return Task.CompletedTask;
            string target = FolderPath;
            string? select = cursorPath == null ? null : FsPath.TopBelow(target, cursorPath, _fs.NameComparer);
            // zurück in den Ordner, aus dem die Liste kam: kein neuer Besuch
            if (_folderPath != null && _fs.NameComparer.Equals(FsPath.Normalize(_folderPath), FsPath.Normalize(target))) SkipNextVisit(target);
            return StartLoad(target, HistoryStep.Add, select);
        }

        /// <summary>
        /// Eigene Änderungen (<see cref="OwnChanges"/>) nachführen: nur in einer Liste (einen Ordner hält seine Ordnerüberwachung aktuell),
        /// siehe <see cref="DirectoryView.ApplyPathChanges"/>. Läuft die Quelle gerade (erster Lauf, Strg+R, vor einem Ersetzen), merkt sich der
        /// Tab den Stapel und wendet ihn auf alles an, was der Lauf noch übernimmt – sonst brächte dessen alter Stand Gelöschtes zurück bzw.
        /// Verschobenes an den alten Ort. Vom Dispatcher-Thread.
        /// </summary>
        public void ApplyPathChanges(IReadOnlyList<PathChange> changes)
        {
            if (_list == null || changes.Count == 0) return;
            if (_listRunning) _runChanges.Add(changes);
            View.ApplyPathChanges(changes, _fs.NameComparer);
            Raise();
        }

        /// <summary>Beim Übernehmen eines Ordners (Dispatcher): zeigte der Tab eine Liste, ist sie verlassen; die Sortierung des Ordners gilt wieder.</summary>
        void EndList()
        {
            if (_list == null) return;
            _list = null;
            _cancelled = false;
            IncompleteReason = null;
            _folderPath = null;
            View.SetSort(_folderSort, _folderDescending);
        }

        /// <summary>Strg+R in einer Liste: die Quelle läuft erneut; die alte Liste bleibt stehen, bis alles da ist, dann ersetzt sie die neue.</summary>
        Task RerunListAsync()
        {
            ListSource source = _list!;
            int gen;
            CancellationTokenSource cts;
            StopMeasure();
            lock (_gate)
            {
                if (_disposed) return Task.CompletedTask;
                _cts?.Cancel();
                _pending?.Dispose();
                _pending = null;
                gen = ++_gen;
                cts = _cts = new CancellationTokenSource();
            }
            State = LoadState.Loading;
            Error = null;
            _runChanges.Clear();
            _listRunning = true;
            Raise();
            return RunList(gen, cts, source, rerun: true);
        }

        /// <summary>
        /// Ein Lauf der Quelle auf dem Thread-Pool. Erster Lauf: jeder Block erscheint gleich (der Cursor bleibt oben, solange der Nutzer ihn
        /// nicht bewegt). Erneuter Lauf (<paramref name="rerun"/>): gesammelt, am Ende ersetzt ein einziges SetListEntries die Liste
        /// (Markierungen und Cursor bleiben über den Pfad). Abbruch: der erste Lauf behält die Teilliste (<see cref="Cancelled"/>), ein
        /// erneuter die alte Liste.
        /// </summary>
        async Task RunList(int gen, CancellationTokenSource cts, ListSource source, bool rerun)
        {
            // verfallen nur, wenn ein neuerer Lauf, ein Ordner oder das Schließen übernommen hat; nach Esc (nur abgebrochen) gehört, was die
            // Quelle bis zu ihrem Ende noch liefert (z. B. den Rest ihres Puffers), zur Teilliste – „Gefundenes bleibt“
            bool Stale() => gen != _gen;
            string? baseDir = source.BaseDir;
            List<ListEntry>? collected = rerun ? new List<ListEntry>() : null;
            string? autoCursor = null;   // Pfad, auf den wir den Cursor selbst gesetzt haben (solange der Nutzer ihn nicht bewegt)
            // Grund der Quelle, warum die Liste unvollständig bleibt: gesetzt im Lauf (vor dessen Ende), gelesen erst nach dem Ende
            string? incomplete = null;

            var sink = new Sink(
                chunk => Post(() =>
                {
                    if (Stale()) return;
                    if (collected != null)
                    {
                        collected.AddRange(chunk);
                        return;
                    }
                    View.AddListEntries(chunk, baseDir, _runChanges);
                    string? now = View.Current?.Key;
                    if (now == null || autoCursor == null || string.Equals(now, autoCursor, StringComparison.Ordinal))
                    {
                        View.Cursor = 0;
                        autoCursor = View.Current?.Key;
                    }
                    Raise();
                }),
                all => Post(() =>
                {
                    if (Stale()) return;
                    if (collected != null)
                    {
                        collected.Clear();
                        collected.AddRange(all);
                        return;
                    }
                    View.SetListEntries(all, baseDir, _runChanges);
                    Raise();
                }),
                reason => incomplete = reason);

            Exception? failure = null;
            try { await Task.Run(() => source.RunAsync(sink, cts.Token), cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { failure = new OperationCanceledException(); }
            catch (Exception ex) { failure = Unexpected(ex); }
            if (failure == null && cts.IsCancellationRequested) failure = new OperationCanceledException();   // die Quelle hörte still auf

            await PostAsync(() =>
            {
                if (_disposed || gen != _gen) return false;   // ein neuerer Lauf oder ein Ordner hat übernommen
                _listRunning = false;
                if (failure != null) _runChanges.Clear();   // abgebrochen oder gescheitert: das Gezeigte ist schon nachgeführt
                if (failure is OperationCanceledException)
                {
                    if (collected == null)
                    {
                        _cancelled = true;   // Teilliste
                        Partial = true;
                    }
                    View.PrepareSort();
                    State = LoadState.Idle;
                    Raise();
                    return false;
                }
                if (failure != null)
                {
                    State = LoadState.Failed;
                    Error = failure.Message;
                    Raise();
                    return false;
                }
                if (collected != null) View.SetListEntries(collected, baseDir, _runChanges);
                _runChanges.Clear();   // alles übernommen: ab jetzt gilt das Nachführen allein
                View.PrepareSort();   // Ränge für das Sortieren einmal am Ende des Ladens (Konzept 5.8), nicht beim ersten Sortieren
                State = LoadState.Idle;
                Error = null;
                IncompleteReason = incomplete;   // z. B. ein Ordner war nicht lesbar: unvollständig, obwohl der Lauf zu Ende ging
                Partial = incomplete != null;
                _cancelled = false;
                Raise();
                return true;
            }).ConfigureAwait(false);
        }

        /// <summary>Gibt die Blöcke der Quelle weiter (leere fallen weg).</summary>
        sealed class Sink(Action<IReadOnlyList<ListEntry>> add, Action<IReadOnlyList<ListEntry>> replace, Action<string> incomplete) : IListSink
        {
            public void Add(IReadOnlyList<ListEntry> chunk)
            {
                if (chunk.Count > 0) add(chunk);
            }

            public void Replace(IReadOnlyList<ListEntry> all) => replace(all);

            public void Incomplete(string reason)
            {
                ArgumentException.ThrowIfNullOrEmpty(reason);
                incomplete(reason);
            }
        }

        /// <summary>
        /// Ein Abbruch, den niemand angefordert hat (der Tab hat nicht abgebrochen, z. B. ein interner Zeitablauf), ist kein „Abgebrochen“:
        /// er wird als Fehler mit Grund gemeldet, damit die Statuszeile nicht behauptet, der Nutzer habe die Liste gestoppt.
        /// </summary>
        internal static Exception Unexpected(Exception ex) => ex is OperationCanceledException
            ? new InvalidOperationException(L.T("Die Liste wurde unerwartet beendet (interner Abbruch, nicht von Ihnen) – Liste unvollständig."), ex)
            : ex;
    }
}
