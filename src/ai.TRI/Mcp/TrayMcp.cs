using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Der MCP-Gastgeber im Infobereich-Prozess (Konzept 5.6.2): liest mcp.json vor jeder Anfrage – neu nur, wenn sich die Datei geändert hat
    /// (Zeitstempel, Größe) –, führt den Verlauf im Einstellungsort und baut die Werkzeuge erst beim ersten Bedarf (Index, Leser und Datenbank
    /// hängen an den Werkzeugen und entstehen erst bei deren erstem Aufruf; Tasks 13–16 füllen die Liste). Anlegen kostet nichts: der Start des
    /// Infobereichs bleibt, wie er war. Für mehrere Threads.
    /// </summary>
    internal sealed class TrayMcp : IMcpHost, IDisposable
    {
        readonly string _settingsDir;
        readonly Func<IReadOnlyList<IMcpTool>> _buildTools;
        readonly object _sync = new();
        McpSettings? _settings;
        (bool Exists, DateTime Written, DateTime Created, long Length) _stamp;
        IReadOnlyList<IMcpTool>? _tools;

        /// <param name="settingsDir">Der Einstellungsort (mcp.json, MCP-Verlauf, MCP-Pläne).</param>
        /// <param name="buildTools">Baut die Werkzeuge (einmal, beim ersten Bedarf); ohne: noch keine.</param>
        public TrayMcp(string settingsDir, Func<IReadOnlyList<IMcpTool>>? buildTools = null)
        {
            ArgumentException.ThrowIfNullOrEmpty(settingsDir);
            _settingsDir = settingsDir;
            _buildTools = buildTools ?? (() => []);
            History = new McpHistory(settingsDir, () => DateTime.UtcNow);
            _plans = new Lazy<PlanStore>(() =>
            {
                var store = new PlanStore(settingsDir, SystemClock.Instance, History);
                ExpireWaiting(store);   // Start: was aus einem früheren Lauf noch wartet, ist abgelaufen
                store.Added += p => PlanAdded?.Invoke(p);
                return store;
            }, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);
        }

        /// <summary>
        /// Ein KI-Programm hat einen Plan vorgeschlagen (Thread des Vorschlags): der Infobereich meldet ihn. Abonnieren kostet nichts – die
        /// Pläne entstehen erst beim ersten Bedarf.
        /// </summary>
        public event Action<Plan>? PlanAdded;

        /// <summary>Gibt es hier Pläne zum Bestätigen (Gastgeber des Infobereichs, <see cref="ForTray"/>)?</summary>
        internal bool HasPlans => _runner != null;

        Func<PlanContext>? _planContext;
        Func<Overviews.Data?>? _sharedData;

        /// <summary>
        /// Was das Planfenster braucht: Ausführung, Pläne, Prüfkontext (je Aufruf frisch) und die Belegdaten der freigegebenen Mandanten für die
        /// Vorschau eigener Übersichten (null = keine). Der erste Aufruf liest Dateien – nie auf dem UI-Thread. Null ohne Pläne.
        /// </summary>
        internal (PlanRunner Runner, PlanStore Store, Func<PlanContext> Context, Func<Overviews.Data?> Data)? PlanParts()
        {
            if (_runner == null || _planContext == null || _sharedData == null) return null;
            return (_runner.Value, Plans, _planContext, _sharedData);
        }

        public McpHistory History { get; }

        readonly Lazy<PlanStore> _plans;

        /// <summary>
        /// Die Pläne (<c>MCP-Plaene</c>); beim ersten Zugriff – nicht auf dem UI-Thread – werden die noch wartenden eines früheren Laufs
        /// abgelaufen (Konzept 5.6.2: endet ai.TRI, gelten offene Pläne als abgelaufen). Vorher kostet nichts.
        /// </summary>
        internal PlanStore Plans => _plans.Value;

        /// <summary>
        /// Die eigene Warteschlange für bestätigte Dateipläne (Konzept 5.6.2): ohne Konfliktdialog – ein belegtes Ziel wird übersprungen, ein
        /// Fehler ebenso (<see cref="AutoSkipPrompt"/>). Anlegen kostet nichts.
        /// </summary>
        internal JobQueue PlanQueue { get; } = new(new AutoSkipPrompt(), TimeSpan.FromMilliseconds(250));

        Lazy<PlanRunner>? _runner;

        /// <summary>Führt bestätigte Pläne aus (Planfenster); null ohne Werkzeuge (Gastgeber ohne <see cref="ForTray"/>).</summary>
        internal PlanRunner? Runner => _runner?.Value;

        static void ExpireWaiting(PlanStore store)
        {
            try { store.ExpireAllWaiting(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning(@"TrayMcp: plans " + e.GetType().Name);
            }
        }

        /// <summary>Für Tests: so oft wurde mcp.json wirklich gelesen.</summary>
        internal int SettingsReads { get; private set; }

        /// <summary>Für Tests: die Werkzeuge sind gebaut.</summary>
        internal bool ToolsBuilt
        {
            get { lock (_sync) return _tools != null; }
        }

        /// <summary>Die Einstellungen – gelesen, wenn sich mcp.json seit dem letzten Lesen geändert hat (auch: entstanden, gelöscht).</summary>
        public McpSettings LoadSettings()
        {
            var file = new FileInfo(Path.Combine(_settingsDir, McpSettings.FileName));
            (bool, DateTime, DateTime, long) stamp = file.Exists ? (true, file.LastWriteTimeUtc, file.CreationTimeUtc, file.Length) : (false, default, default, 0);
            lock (_sync)
            {
                if (_settings != null && stamp == _stamp) return _settings;
            }
            McpSettings s = McpSettings.Load(_settingsDir);
            lock (_sync)
            {
                _settings = s;
                _stamp = stamp;
                SettingsReads++;
                return s;
            }
        }

        public IReadOnlyList<IMcpTool> Tools(McpSettings s)
        {
            lock (_sync) return _tools ??= _buildTools();
        }

        /// <summary>Was die Werkzeuge außer sich selbst halten (Index, Leseprozesse); wird mit freigegeben.</summary>
        IDisposable? _owned;

        /// <summary>
        /// Der Gastgeber des Infobereichs mit den lesenden Datei-Werkzeugen (<see cref="FileTools"/>) und den lesenden Belegdaten-Werkzeugen
        /// (<see cref="DocTools"/>): Index nur lesend und eigene Leseprozesse (<see cref="TrayFiles"/>, beides erst beim ersten Bedarf),
        /// Sucheinstellungen je Suche frisch aus settings.json, Belegdaten <b>nur lesend</b> (<see cref="DocStore.ReadOnlyFor"/> – der Infobereich
        /// schreibt über MCP nie in die Datenbank) und die eigenen Übersichten (nur <see cref="OverviewStore.LoadAll"/>), je Aufruf frisch.
        /// </summary>
        internal static TrayMcp ForTray(string settingsDir, IPlatform platform, JobStore jobs)
        {
            ArgumentNullException.ThrowIfNull(platform);
            ArgumentNullException.ThrowIfNull(jobs);
            var files = new TrayFiles(settingsDir, platform);
            Func<DocStore?> docs = () => DocStore.ReadOnlyFor(jobs);
            Func<OverviewStore?> overviews = () => jobs.CanSave ? new OverviewStore(jobs.SettingsDir, null) : null;
            // Pläne: Rückgängig über das gemeinsame undo.jsonl (Strg+Z auch im Hauptfenster); Übersichten über einen Speicher mit Papierkorb, der
            // von der Prüfung beim Vorschlag bis zum Ausführen derselbe bleibt
            UndoJournal? undo = jobs.CanSave ? new UndoJournal(jobs.SettingsDir) : null;
            var planOverviews = new Lazy<OverviewStore?>(() => jobs.CanSave ? new OverviewStore(jobs.SettingsDir, platform.Shell) : null);
            TrayMcp? self = null;
            PlanContext PlanContext()
            {
                McpSettings s = self!.LoadSettings();
                return new PlanContext(new ShareGuard(platform.Fs, s.Shares), platform, planOverviews.Value, s);
            }
            self = new TrayMcp(settingsDir, () =>
                [.. FileTools.Create(files.Deps(docs)), .. DocTools.Create(docs, overviews, s => new ShareGuard(platform.Fs, s.Shares), SystemClock.Instance),
                    .. PlanTools.Create(self!.Plans, self.PlanKinds, PlanContext)])
            {
                _owned = files,
            };
            self.PlanKinds = [new FilePlanKind(self.PlanQueue, undo), new OverviewPlanKind()];
            self._runner = new Lazy<PlanRunner>(() => new PlanRunner(self.Plans, self.PlanKinds, PlanContext));
            self._planContext = PlanContext;
            // Vorschau im Planfenster: dieselbe Filterung auf freigegebene Mandanten wie die Belegdaten-Werkzeuge
            self._sharedData = () =>
            {
                McpSettings s = self.LoadSettings();
                return s.DocsVisible && docs() is { } store ? DocTools.SharedData(store, s) : null;
            };
            return self;
        }

        /// <summary>Die Aktionsarten der Pläne (Datei, eigene Übersicht).</summary>
        internal IReadOnlyList<IPlanActionKind> PlanKinds { get; private set; } = [];

        /// <summary>Eine Sitzung für eine Verbindung der Pipe.</summary>
        public McpSession NewSession(Func<string, Task> sendLine) => new(this, sendLine);

        /// <summary>
        /// Gibt frei, was die Werkzeuge an Index, Lesern und Datenbank halten; laufende Pläne werden abgebrochen, wartende laufen ab (im
        /// Hintergrund – nie auf dem UI-Thread; was dabei nicht mehr geschieht, holt der nächste Start nach).
        /// </summary>
        public void Dispose()
        {
            IReadOnlyList<IMcpTool>? tools;
            lock (_sync)
            {
                tools = _tools;
                _tools = [];
            }
            PlanQueue.Cancel(null);
            if (_plans.IsValueCreated)
            {
                PlanStore plans = _plans.Value;
                _ = Task.Run(() => ExpireWaiting(plans));
            }
            _owned?.Dispose();
            if (tools == null) return;
            foreach (IMcpTool t in tools) (t as IDisposable)?.Dispose();
        }
    }

    /// <summary>
    /// Index und Leseprozesse der Datei-Werkzeuge im Infobereich (Konzept 5.6.2, Festlegungen zu 5.6.4): der Index wird nur lesend geöffnet
    /// (<see cref="IndexStore.Open"/> mit <c>writer: false</c>) – beim ersten Aufruf, der ihn braucht, auf dem Thread des Aufrufs, nie auf dem
    /// UI-Thread; gibt es (noch) keinen oder ist er nicht lesbar, wird ohne Index gesucht und frühestens nach <see cref="Retry"/> erneut
    /// versucht. Eigene <see cref="ReaderPool"/> mit 2 Plätzen (der Infobereich hat sonst keine); sie startet Leseprozesse erst beim Lesen.
    /// </summary>
    internal sealed class TrayFiles(string settingsDir, IPlatform platform) : IDisposable
    {
        static readonly TimeSpan Retry = TimeSpan.FromMinutes(1);

        readonly object _sync = new(), _opening = new();
        ReaderPool? _readers;
        IndexStore? _index;
        DateTime _nextTry;
        bool _disposed;

        /// <summary>Die Abhängigkeiten der Werkzeuge (beim Bauen der Werkzeuge, einmal).</summary>
        public McpFiles Deps(Func<DocStore?> docs)
        {
            ReaderPool readers;
            lock (_sync)
            {
                string program = IsolatedDocumentReader.ProgramIn(AppContext.BaseDirectory);
                readers = _readers ??= new ReaderPool(low => new DocReaderSession(platform.Processes, platform.Fs, program) { LowPriority = low }, 2);
            }
            return new McpFiles(platform, Index, readers, Search, platform.Everything, SystemClock.Instance, docs);
        }

        /// <summary>Der Index, nur lesend; null = ohne Index.</summary>
        ISearchIndex? Index()
        {
            lock (_sync)
                if (_disposed || _index != null) return _index;
            lock (_opening)
            {
                lock (_sync)
                {
                    if (_disposed || _index != null) return _index;
                    if (DateTime.UtcNow < _nextTry) return null;
                    _nextTry = DateTime.UtcNow + Retry;
                }
                IndexStore? store;
                try
                {
                    string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    if (string.IsNullOrEmpty(local)) local = settingsDir;
                    IndexPlace place = IndexPlace.Resolve(settingsDir, platform.Fs, local);
                    store = IndexStore.Open(place, platform.Fs, writer: false, out string? notice);
                    if (notice != null) System.Diagnostics.Trace.TraceWarning(@"TrayFiles: Index: " + notice);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or FsException or Microsoft.Data.Sqlite.SqliteException)
                {
                    System.Diagnostics.Trace.TraceWarning(@"TrayFiles: Index nicht lesbar: " + e.GetType().Name);
                    return null;
                }
                lock (_sync)
                {
                    if (_disposed)
                    {
                        store?.Dispose();
                        return null;
                    }
                    return _index = store;
                }
            }
        }

        /// <summary>Die Sucheinstellungen aus settings.json, je Suche frisch und nur gelesen (nichts wird geschrieben).</summary>
        SearchSettings Search()
        {
            try
            {
                return new SettingsStore(new SettingsPlace(settingsDir, false, false, null)).Load<AppSettings>(SettingsStore.SettingsFile).Search
                    ?? new SearchSettings();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning(@"TrayFiles: settings.json " + e.GetType().Name);
                return new SearchSettings();
            }
        }

        public void Dispose()
        {
            ReaderPool? readers;
            IndexStore? index;
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                readers = _readers;
                index = _index;
                _readers = null;
                _index = null;
            }
            index?.Dispose();
            // Leseprozesse im Hintergrund beenden: nie auf dem UI-Thread warten
            if (readers != null) _ = Task.Run(() => readers.DisposeAsync().AsTask());
        }
    }
}
