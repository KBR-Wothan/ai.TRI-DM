using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Aitri
{
    /// <summary>Zustand des Symbols im Infobereich: ruhend, läuft, Belege warten, Fehler.</summary>
    public enum TrayState { Idle, Running, Waiting, Error }

    /// <summary>
    /// Der Infobereich-Prozess (<c>ai.TRI.exe --tray</c>, Konzept 5.1 „Nach Zeitplan“): kein Hauptfenster, ein Symbol im Infobereich; er führt
    /// alle Läufe des Einstellungsorts aus – nach Zeitplan (<see cref="JobScheduler"/>, verpasste Termine einmal nachgeholt), beim Anmelden
    /// (<c>--autostart</c>: Jobs mit <see cref="ScheduleKind.AtLogon"/>), von Hand über sein Menü und im Auftrag von Hauptfenster und <c>--job</c>
    /// über den Kanal (<see cref="JobChannelServer"/>).
    /// <list type="bullet">
    /// <item>Eine Instanz je Einstellungsort: <see cref="TryAcquireInstance"/> (&lt;Einstellungsort&gt;\tray.lock) – ein zweiter Start endet sofort
    /// mit 0 (<see cref="TrayMode"/>).</item>
    /// <item>Symbol (<see cref="State"/>): läuft (ein Lauf dauert länger als <see cref="RunningDelay"/> – ein sofortiges „läuft schon“ des
    /// Zeitplaners, der es jede Minute erneut versucht, lässt es nicht aufblinken), Fehler (letzter Lauf eines Jobs gescheitert, mit Fehlern oder
    /// ungültig), Belege warten (offene Vorschläge oder Benennung entfallen), sonst ruhend. Tooltip: die letzte Zusammenfassung.</item>
    /// <item>Menü: „Jetzt abarbeiten“ (Untermenü je Job, wenn mehrere), „Belegeingang öffnen“, „Beenden“. Jobs und Zustände liest er beim Start und
    /// alle <see cref="RefreshInterval"/> neu, den Zustand eines Jobs auch nach jedem seiner Läufe.</item>
    /// <item>Meldung (<see cref="NotificationWindow"/>) nach Läufen mit etwas zu melden (<see cref="JobNotices.After"/>; nie für „läuft
    /// schon“ ohne Zutun des Nutzers) und bei jedem Neulesen für gespeicherte, noch nicht gezeigte Meldungen (z. B. von Läufen ohne Infobereich);
    /// als gemeldet vermerkt nur, was wirklich gezeigt wurde. Klick → <c>ai.TRI.exe --inbox "&lt;Job&gt;"</c> als eigener Prozess über die Plattform
    /// (<see cref="ISystemIntegration.StartProgram"/>); ein Doppelklick aufs Symbol startet höchstens ein Fenster.</item>
    /// <item>MCP-Server für KI-Programme (Konzept 5.6.2): eigene Pipe neben dem Kanal (<see cref="McpPipeServer"/>, je Verbindung eine
    /// <see cref="McpSession"/> mit dem Gastgeber <see cref="TrayMcp"/>, der Werkzeuge, Index und Datenbank erst beim ersten Aufruf baut); der
    /// Schalter „MCP-Server erlauben“ wird vor jeder Anfrage geprüft. Schlägt ein KI-Programm einen Plan vor, kommt eine Meldung; ihr Klick (bzw.
    /// „Pläne von KI-Programmen prüfen“ im Menü) öffnet das <see cref="PlanWindow"/> – nicht modal, der Infobereich bleibt bedienbar.</item>
    /// <item>Beenden (<see cref="Exit"/>): zuerst MCP-Pipe und Kanal zu, dann Zeitplaner aus und alle Läufe abgebrochen (<see cref="JobHost.CancelAll"/>,
    /// höchstens <see cref="ExitWait"/> auf ihr Aufräumen gewartet), tray.lock frei, dann <see cref="Exited"/> – auch wenn ein Schritt scheitert.
    /// Beim Abmelden: <see cref="Dispose"/> (dasselbe ohne Warten).</item>
    /// </list>
    /// Ereignisse des Hosts kommen auf Threads des Pools und gehen über den Dispatcher auf den UI-Thread; Dateien, Kanal und Prozesse nie auf dem
    /// UI-Thread (außer der Endabwicklung in <see cref="Dispose"/>). Wird auf dem UI-Thread angelegt und bedient.
    /// </summary>
    public sealed partial class TrayHost : IDisposable
    {
        /// <summary>Sperrpfad im Einstellungsort (<see cref="FileLock"/> hängt „.lock“ an: tray.lock).</summary>
        public const string LockName = @"tray";

        /// <summary>Erst wenn ein Lauf so lange dauert, zeigt das Symbol „läuft“ (kein Aufblinken für „läuft schon“).</summary>
        internal static readonly TimeSpan RunningDelay = TimeSpan.FromSeconds(1);

        /// <summary>So oft liest der Infobereich Jobs und Zustände neu (Jobs angelegt, umbenannt; Belege im Fenster freigegeben).</summary>
        internal static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30);

        /// <summary>So lange wartet Beenden höchstens, bis abgebrochene Läufe aufgeräumt haben.</summary>
        internal static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(5);

        /// <summary>Höchstlänge des Tooltips (Windows: 127 Zeichen).</summary>
        const int MaxToolTip = 120;

        /// <summary>Ein Klick auf das Symbol so bald nach dem vorigen öffnet nichts Neues (ein Doppelklick startet höchstens ein Fenster).</summary>
        internal static readonly TimeSpan ClickPause = TimeSpan.FromSeconds(2);

        readonly JobStore _jobs;
        readonly JobHost _host;
        readonly string _settingsDir;
        readonly JobScheduler _scheduler;
        readonly IClock _clock;
        readonly Action<IReadOnlyList<string>> _startSelf;
        readonly Dispatcher _ui = Dispatcher.UIThread;   // beim Anlegen (UI-Thread) festgehalten
        readonly CancellationTokenSource _cts = new();
        readonly Dictionary<TrayState, WindowIcon> _icons = new();
        readonly Dictionary<string, View> _views = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, long> _running = new(StringComparer.OrdinalIgnoreCase);   // Job → Beginn (Stopwatch), nur UI-Thread
        readonly HashSet<string> _manual = new(StringComparer.OrdinalIgnoreCase);              // von Hand angestoßen, unter _sync
        readonly Dictionary<string, string> _shownOnce = new(StringComparer.OrdinalIgnoreCase); // nicht gespeicherte Meldungen, zuletzt gezeigt
        readonly object _sync = new();
        IDisposable? _instance;
        JobChannelServer? _server;
        readonly IMcpHost _mcp;
        McpPipeServer? _mcpServer;   // die MCP-Pipe für KI-Programme (eigene Pipe neben dem Kanal), unter _sync
        List<string> _jobNames = new();
        IReadOnlyList<string> _jobProblems = [];   // Job-Dateien, die sich nicht laden ließen (I2); nur UI-Thread
        string _shownProblems = "";                 // zuletzt gemeldet (je Änderung einmal); nur UI-Thread
        TaskSummary _taskSummary = new(0, 0);       // überfällige und bald fällige Aufgaben (Stufe B); nur UI-Thread
        string _shownTasks = "";                    // zuletzt gemeldete Aufgaben (je Änderung einmal); nur UI-Thread
        Task _checks = Task.CompletedTask;
        int _openRuns;
        long _lastClick;          // Zeitpunkt (Stopwatch) des letzten Klicks aufs Symbol, der etwas öffnete; nur UI-Thread
        volatile bool _exiting;   // beendet sich: keine Meldungen mehr, kein Kanal (gesetzt unter _sync, gelesen auch im Hintergrund)
        bool _started, _disposed;

        /// <summary>Was das Symbol von einem Job weiß: letztes Ergebnis, offene Belege, Zusammenfassung, Zeitpunkt.</summary>
        sealed class View
        {
            public RunOutcome? Outcome;
            public int Pending;
            public string Summary = "";
            public DateTime When;
            /// <summary>Aus einem Lauf, der keinen Zustand schrieb (ungültig, gescheitert): gilt, bis ein neuerer Lauf einen schreibt.</summary>
            public bool Sticky;
        }

        /// <param name="jobs">Die Jobs des Einstellungsorts.</param>
        /// <param name="host">Führt die Läufe aus (mit frischen KI-Einstellungen je Lauf, <see cref="HeadlessRuntime"/>).</param>
        /// <param name="settingsDir">Der Einstellungsort (Kanal, Sperre).</param>
        /// <param name="clock">Uhr des Zeitplaners.</param>
        /// <param name="startSelf">Startet ai.TRI mit diesen Argumenten als eigenen Prozess (Tests: nur aufzeichnen).</param>
        /// <param name="instance">Die Sperre tray.lock (<see cref="TryAcquireInstance"/>); wird beim Beenden freigegeben.</param>
        /// <param name="mcp">Gastgeber des MCP-Servers (Konzept 5.6.2); ohne: <see cref="TrayMcp"/> des Einstellungsorts (baut nichts vor dem
        /// ersten Aufruf). Wird beim Beenden freigegeben.</param>
        /// <param name="volumes">Meldet angesteckte Laufwerke (Sichern beim Anstecken, Spec 4.11); ohne: keine Meldungen.</param>
        /// <param name="hasBinding">Hat ein verschlüsseltes Ziel (Job-Id, Ziel-Id) eine lokale Bindung? Ohne: <see cref="Resilienz.DriveArrival.HasBinding"/>.</param>
        public TrayHost(JobStore jobs, JobHost host, string settingsDir, IClock clock, Action<IReadOnlyList<string>> startSelf, IDisposable? instance,
            IMcpHost? mcp = null, IVolumeWatcher? volumes = null, Func<Guid, string, bool>? hasBinding = null)
        {
            ArgumentNullException.ThrowIfNull(jobs);
            ArgumentNullException.ThrowIfNull(host);
            ArgumentException.ThrowIfNullOrEmpty(settingsDir);
            ArgumentNullException.ThrowIfNull(clock);
            ArgumentNullException.ThrowIfNull(startSelf);
            _jobs = jobs;
            _host = host;
            _settingsDir = settingsDir;
            _startSelf = startSelf;
            _instance = instance;
            _mcp = mcp ?? new TrayMcp(settingsDir);
            _clock = clock;
            _volumes = volumes ?? NullVolumeWatcher.Instance;
            _hasBinding = hasBinding ?? Resilienz.DriveArrival.HasBinding;
            _retry = new ArrivalRetry(clock);
            _scheduler = new JobScheduler(jobs, clock, host);
            foreach (TrayState s in Enum.GetValues<TrayState>()) _icons[s] = LoadIcon(s);
            Icon = new TrayIcon { Icon = _icons[TrayState.Idle], ToolTipText = AppInfo.Name, IsVisible = false, Menu = new NativeMenu() };
            Icon.Clicked += (_, _) => OnIconClicked();
            if (_mcp is TrayMcp tm) tm.PlanAdded += OnPlanAdded;   // kostet nichts: die Pläne entstehen erst beim ersten Bedarf
            BuildMenu();
        }

        /// <summary>Die Sperre der einen Instanz je Einstellungsort (&lt;Einstellungsort&gt;\tray.lock); null = es läuft schon eine. Dispose gibt sie frei.</summary>
        public static IDisposable? TryAcquireInstance(string settingsDir) => FileLock.TryAcquire(Path.Combine(settingsDir, LockName));

        /// <summary>
        /// Baut den Infobereich für den Prozess <c>--tray</c> (UI-Thread): Host mit frischen KI-Einstellungen, Uhr des Rechners; neue Prozesse
        /// (ai.TRI mit <c>--inbox</c>) startet die Plattform (<see cref="ISystemIntegration.StartProgram"/> – unter der Sperre der Hilfsprozesse,
        /// damit das neue Fenster keine Leitung eines laufenden Hilfsprozesses erbt). Der MCP-Gastgeber bekommt die lesenden Datei-Werkzeuge
        /// (<see cref="TrayMcp.ForTray"/>; Index und Leseprozesse erst beim ersten Bedarf).
        /// </summary>
        internal static TrayHost Create(TrayStart start)
        {
            ISystemIntegration system = start.Runtime.Platform.Integration;
            string exe = AppInfo.ExePath;
            JobStore jobs = start.Runtime.Jobs;
            TrayMcp mcp = TrayMcp.ForTray(start.Runtime.SettingsDir, start.Runtime.Platform, jobs);
            return new(jobs, start.Runtime.Host, start.Runtime.SettingsDir, SystemClock.Instance, args => system.StartProgram(exe, args),
                start.Instance, mcp, start.Runtime.Platform.Volumes);
        }

        /// <summary>Das Symbol im Infobereich.</summary>
        public TrayIcon Icon { get; }

        /// <summary>Zustand des Symbols (UI-Thread).</summary>
        public TrayState State { get; private set; } = TrayState.Idle;

        /// <summary><see cref="State"/> hat sich geändert (UI-Thread).</summary>
        public event Action? StateChanged;

        /// <summary>„Beenden“ ist erledigt (alles gestoppt, Sperre frei): der Prozess soll enden (UI-Thread).</summary>
        public event Action? Exited;

        /// <summary>Die Jobs im Menü, nach Namen sortiert (UI-Thread).</summary>
        public IReadOnlyList<string> JobNames => _jobNames;

        /// <summary>Die offene Meldung oder null (UI-Thread).</summary>
        public NotificationWindow? Notification { get; private set; }

        // für Tests
        internal bool Loaded { get; private set; }
        internal Task NoticeChecks { get { lock (_sync) return _checks; } }
        internal WindowIcon IconOf(TrayState s) => _icons[s];

        /// <summary>
        /// Startet den Betrieb (UI-Thread): Symbol sichtbar, Kanal für Hauptfenster und <c>--job</c>, Zeitplaner, mit <paramref name="atLogon"/>
        /// die Jobs „beim Anmelden“, dann Jobs und Zustände lesen (ungemeldete Meldungen zeigen) und alle <see cref="RefreshInterval"/> wieder.
        /// </summary>
        public void Start(bool atLogon)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started) throw new InvalidOperationException(@"TrayHost already started");
            _started = true;
            Icon.IsVisible = true;
            _host.Started += OnStarted;
            _host.Finished += OnFinished;
            CancellationToken ct = _cts.Token;
            Observe(Task.Run(StartChannel, ct));
            Observe(_scheduler.RunAsync(ct));
            if (atLogon) Observe(Task.Run(() => RunAtLogon(ct), ct));
            Observe(Task.Run(() => RefreshLoopAsync(ct), ct));
            StartArrivals(ct);
        }

        /// <summary>
        /// Den Kanal für Hauptfenster und <c>--job</c> und daneben die MCP-Pipe für KI-Programme öffnen (Thread des Pools; die MCP-Werkzeuge
        /// entstehen erst beim ersten Aufruf); endet der Infobereich inzwischen, gleich wieder zu.
        /// </summary>
        void StartChannel()
        {
            StartJobChannel();
            StartMcp();
        }

        void StartJobChannel()
        {
            var server = new JobChannelServer(JobChannelClient.PipeName(_settingsDir), _host)
            {
                // vor einem Update aus dem Programm: wie „Beenden“ im Menü
                QuitRequested = () => _ui.Post(Exit),
            };
            try
            {
                server.Start();
            }
            catch (IOException e)
            {
                // bedient schon ein anderer Prozess den Kanal: Läufe nach Zeitplan gehen trotzdem, nur Aufträge von außen nicht
                Trace.TraceError(@"TrayHost: channel " + e.GetType().Name);
                server.Dispose();
                return;
            }
            lock (_sync)
            {
                if (!_exiting)
                {
                    _server = server;
                    return;
                }
            }
            server.Dispose();
        }

        /// <summary>Die MCP-Pipe (<see cref="McpProtocol.PipeName"/>): je Verbindung eine Sitzung mit dem Gastgeber dieses Infobereichs.</summary>
        void StartMcp()
        {
            var server = new McpPipeServer(McpProtocol.PipeName(_settingsDir), send => new McpSession(_mcp, send));
            try
            {
                server.Start();
            }
            catch (IOException e)
            {
                // bedient schon ein anderer Prozess die MCP-Pipe: der Infobereich läuft ohne MCP weiter
                Trace.TraceError(@"TrayHost: mcp " + e.GetType().Name);
                server.Dispose();
                return;
            }
            lock (_sync)
            {
                if (!_exiting)
                {
                    _mcpServer = server;
                    return;
                }
            }
            server.Dispose();
        }

        /// <summary>
        /// Jobs „beim Anmelden“ anstellen (Thread des Pools) – über den Zeitplaner, der einen Lauf mit unerreichbarem Eingang später wiederholt
        /// (<see cref="JobScheduler.StartAtLogon"/>); ihre Ergebnisse kommen wie alle über die Ereignisse des Hosts.
        /// </summary>
        void RunAtLogon(CancellationToken ct) => _scheduler.StartAtLogon(ct);

        // ---------- Menü ----------

        /// <summary>
        /// „Jetzt abarbeiten“ für einen Job (von Hand): sein Ergebnis kommt immer als Meldung. Der Infobereich hat kein Fenster, das nachfragen
        /// könnte – darum übernimmt dieser Lauf keinen Zielordner, der noch nicht für den Job eingerichtet ist (<see cref="JobRunOptions.NoClaim"/>,
        /// Ruling T3): ein fremdes Laufwerk mit demselben Buchstaben bleibt unberührt.
        /// </summary>
        public void RunNow(string job)
        {
            ArgumentNullException.ThrowIfNull(job);
            if (_exiting || _disposed) return;
            lock (_sync) _manual.Add(job);
            Observe(_host.RunAsync(job, RunReason.Manual, ManualOptions, null, _cts.Token));
        }

        /// <summary>
        /// Klick auf das Symbol (UI-Thread): „Belegeingang öffnen“ – aber höchstens einmal je <see cref="ClickPause"/>, damit ein Doppelklick
        /// (zwei Klicks) nicht zwei Fenster startet.
        /// </summary>
        internal void OnIconClicked()
        {
            long now = Stopwatch.GetTimestamp();
            if (_lastClick != 0 && Stopwatch.GetElapsedTime(_lastClick, now) < ClickPause) return;
            _lastClick = now;
            OpenInbox(_jobNames.Count == 1 ? _jobNames[0] : null);
        }

        /// <summary>„Belegeingang öffnen“ bzw. Klick auf eine Meldung: <c>ai.TRI.exe --inbox "&lt;Job&gt;"</c> (ohne Job: das Fenster lässt wählen).</summary>
        public void OpenInbox(string? job)
            => StartSelf(string.IsNullOrEmpty(job) ? [Program.InboxOption] : [Program.InboxOption, job], job);

        /// <summary>„Aufgaben öffnen“ bzw. Klick auf die Meldung der Aufgaben: <c>ai.TRI.exe --tasks</c>.</summary>
        public void OpenTasks() => StartSelf([Program.TasksOption], null);

        /// <summary>Der Name, unter dem die Meldung der Aufgaben steht (ein Klick darauf öffnet das Aufgabenfenster, nicht den Belegeingang).</summary>
        internal static string TasksNoticeName => L.T("Aufgaben und Fristen");

        /// <summary>Ein Klick auf eine Meldung: die der Aufgaben öffnet das Aufgabenfenster, jede andere den Belegeingang ihres Jobs.</summary>
        void OnNoticeChosen(string job)
        {
            if (job == TasksNoticeName) OpenTasks();
            else OpenInbox(job);
        }

        void StartSelf(string[] args, string? job)
        {
            if (_exiting || _disposed) return;
            Observe(Task.Run(() =>
            {
                try
                {
                    _startSelf(args);
                }
                catch (Exception e)
                {
                    // bewusst jede Ausnahme: das Starten scheiterte (Datei weg, keine Rechte) – sagen, nicht abstürzen
                    Trace.TraceError(@"TrayHost: start " + e.GetType().Name);
                    string why = e.Message;
                    _ui.Post(() => Show([new JobNotice(job ?? AppInfo.Name, L.F("ai.TRI ließ sich nicht öffnen: {0}", why), false)]));
                }
            }));
        }

        /// <summary>Menü neu: „Jetzt abarbeiten“ (ein Job direkt, mehrere als Untermenü, keiner gesperrt), „Belegeingang öffnen“, „Beenden“.</summary>
        void BuildMenu()
        {
            var menu = new NativeMenu();
            var runNow = new NativeMenuItem(L.T("Jetzt abarbeiten"));
            if (_jobNames.Count == 1)
            {
                string only = _jobNames[0];
                runNow.Command = new MenuCommand(() => RunNow(only));
            }
            else if (_jobNames.Count > 1)
            {
                var sub = new NativeMenu();
                foreach (string name in _jobNames)
                {
                    string job = name;
                    sub.Items.Add(new NativeMenuItem(job) { Command = new MenuCommand(() => RunNow(job)) });
                }
                runNow.Menu = sub;
            }
            else runNow.IsEnabled = false;
            menu.Items.Add(runNow);
            menu.Items.Add(new NativeMenuItem(L.T("Belegeingang öffnen"))
            {
                Command = new MenuCommand(() => OpenInbox(_jobNames.Count == 1 ? _jobNames[0] : null)),
            });
            menu.Items.Add(new NativeMenuItem(L.T("Aufgaben öffnen")) { Command = new MenuCommand(OpenTasks) });
            if (_mcp is TrayMcp { HasPlans: true })
                menu.Items.Add(new NativeMenuItem(L.T("Pläne von KI-Programmen prüfen")) { Command = new MenuCommand(() => OpenPlans(null)) });
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(new NativeMenuItem(L.T("Beenden")) { Command = new MenuCommand(Exit) });
            Icon.Menu = menu;
        }

        /// <summary>Befehl eines Menüeintrags (immer ausführbar).</summary>
        sealed class MenuCommand(Action run) : ICommand
        {
            public event EventHandler? CanExecuteChanged { add { } remove { } }
            public bool CanExecute(object? parameter) => true;
            public void Execute(object? parameter) => run();
        }

        // ---------- Läufe ----------

        /// <summary>Ein Lauf beginnt (Thread des Pools): „läuft“ erst nach <see cref="RunningDelay"/>.</summary>
        void OnStarted(string job)
        {
            Interlocked.Increment(ref _openRuns);
            long started = Stopwatch.GetTimestamp();
            _ui.Post(() =>
            {
                if (!_disposed) _running[job] = started;
            });
            // nach der Wartezeit neu bestimmen (läuft er dann noch, zeigt das Symbol „läuft“)
            Observe(Task.Delay(RunningDelay).ContinueWith(_ => _ui.Post(Recompute), TaskScheduler.Default));
        }

        /// <summary>
        /// Ein Lauf ist zu Ende (Thread des Pools): Symbol nachführen (nicht für „läuft schon“) und – außer beim Beenden – prüfen, ob es etwas zu
        /// melden gibt (<see cref="JobNotices.After"/>; liest den Zustand, nicht auf dem UI-Thread). Die Prüfungen laufen nacheinander.
        /// </summary>
        void OnFinished(string job, RunResult r)
        {
            bool manual;
            lock (_sync) manual = _manual.Remove(job);
            Interlocked.Decrement(ref _openRuns);
            if (_exiting)
            {
                _ui.Post(() => _running.Remove(job));
                return;
            }
            if (r.Outcome == RunOutcome.Busy && !manual)
            {
                _ui.Post(() =>
                {
                    _running.Remove(job);
                    Recompute();
                });
                return;
            }
            lock (_sync) _checks = _checks.ContinueWith(_ => AfterRunAsync(job, r, manual), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }

        /// <summary>Nach einem Lauf (Thread des Pools): Zustand lesen, dann auf dem UI-Thread Symbol und Meldung; fertig, wenn beides gezeigt ist.</summary>
        async Task AfterRunAsync(string job, RunResult r, bool manual)
        {
            JobStatus? status = null;
            if (r.LogPath != null && r.Outcome != RunOutcome.Busy)
            {
                try
                {
                    status = JobStatus.Load(_jobs.DirOf(job));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    Trace.TraceWarning(@"TrayHost: " + e.GetType().Name);
                }
            }
            JobNotice? notice = JobNotices.After(job, r, status, manual);
            bool show = false;
            await _ui.InvokeAsync(() =>
            {
                _running.Remove(job);
                if (r.Outcome != RunOutcome.Busy) Update(job, r, status);
                Recompute();
                if (notice == null || _exiting || _disposed) return;
                // eine nicht gespeicherte Meldung (Lauf begann gar nicht) nur, wenn sie sich geändert hat oder der Nutzer den Lauf anstieß
                if (!notice.Persisted && !manual)
                {
                    if (_shownOnce.TryGetValue(job, out string? last) && last == notice.Text) return;
                    _shownOnce[job] = notice.Text;
                }
                show = Show([notice]);
            });
            if (show && notice!.Persisted) JobNotices.MarkNotified(_jobs, notice);   // nur, was wirklich gezeigt wurde
        }

        /// <summary>Was das Symbol von dem Job weiß, nach einem Lauf (UI-Thread).</summary>
        void Update(string job, RunResult r, JobStatus? status)
        {
            if (!_views.TryGetValue(job, out View? v)) _views[job] = v = new View();
            v.Outcome = r.Outcome;
            v.Summary = r.Summary;
            v.When = DateTime.UtcNow;
            if (status != null)
            {
                v.Pending = status.Pending;
                v.Sticky = false;
            }
            else v.Sticky = r.LogPath == null;
        }

        /// <summary>Zustand und Tooltip neu bestimmen (UI-Thread).</summary>
        void Recompute()
        {
            if (_disposed) return;
            long now = Stopwatch.GetTimestamp();
            TimeSpan shown = RunningDelay - TimeSpan.FromMilliseconds(50);   // die Uhr der Wartezeit geht nicht genau gleich
            string? runningJob = _running.Where(kv => Stopwatch.GetElapsedTime(kv.Value, now) >= shown).Select(kv => kv.Key).FirstOrDefault();
            TrayState s = runningJob != null ? TrayState.Running
                : _jobProblems.Count > 0 || _views.Values.Any(v => v.Outcome is RunOutcome.Failed or RunOutcome.DoneWithErrors or RunOutcome.InvalidJob) ? TrayState.Error
                : _views.Values.Any(v => v.Pending > 0 || v.Outcome == RunOutcome.KiSkipped) || _taskSummary.Total > 0 ? TrayState.Waiting
                : TrayState.Idle;
            Icon.ToolTipText = ToolTip(runningJob);
            if (s == State) return;
            State = s;
            Icon.Icon = _icons[s];
            StateChanged?.Invoke();
        }

        /// <summary>
        /// „ai.TRI“ und darunter der laufende Job, sonst eine Job-Datei, die sich nicht laden lässt (I2: der Job liefe sonst still nicht), sonst
        /// die letzte Zusammenfassung – gekürzt auf die Grenze des Infobereichs.
        /// </summary>
        string ToolTip(string? runningJob)
        {
            string? line = runningJob != null ? L.F("{0}: läuft …", runningJob)
                : _jobProblems.Count > 0 ? string.Join(" ", _jobProblems)
                : _views.Where(kv => kv.Value.Summary.Length > 0).OrderByDescending(kv => kv.Value.When).Select(kv => L.F("{0}: {1}", kv.Key, kv.Value.Summary))
                    .FirstOrDefault();
            string text = line == null ? AppInfo.Name : AppInfo.Name + "\n" + line;
            if (_taskSummary.Total > 0) text += "\n" + _taskSummary.Text();
            return text.Length <= MaxToolTip ? text : text.Substring(0, MaxToolTip - 1) + "…";
        }

        // ---------- Meldung ----------

        /// <summary>
        /// Zeigt Meldungen (UI-Thread): in der offenen oder einer neuen; Klick auf eine Zeile öffnet den Belegeingang. False: nichts gezeigt
        /// (der Infobereich endet) – dann bleibt eine gespeicherte Meldung ungemeldet.
        /// </summary>
        bool Show(IReadOnlyList<JobNotice> notices)
        {
            if (_exiting || _disposed || notices.Count == 0) return false;
            Track(NotificationWindow.Show(Notification, notices, OnNoticeChosen));
            return true;
        }

        /// <summary>Merkt sich das Fenster, das die Meldungen zeigt (UI-Thread).</summary>
        void Track(NotificationWindow w)
        {
            if (w == Notification) return;
            Notification = w;
            w.Closed += (_, _) =>
            {
                if (Notification == w) Notification = null;
            };
        }

        // ---------- Pläne von KI-Programmen (MCP, Konzept 5.6.5) ----------

        /// <summary>Das offene Planfenster oder null (UI-Thread).</summary>
        internal PlanWindow? Plans { get; private set; }

        bool _openingPlans;   // das Planfenster wird gerade aufgebaut (UI-Thread)

        /// <summary>
        /// Ein KI-Programm hat einen Plan vorgeschlagen (Thread des Vorschlags): Meldung „{Programm} schlägt einen Plan vor ({n} Aktionen)“ – auch
        /// ohne Hauptfenster; ein offenes Planfenster liest neu.
        /// </summary>
        void OnPlanAdded(Plan p)
        {
            if (_exiting || _disposed) return;
            string id = p.Id, client = DisplayText.Visible(p.Client);
            int count = p.Actions.Count;
            _ui.Post(() =>
            {
                if (_exiting || _disposed) return;
                Track(NotificationWindow.ShowPlan(Notification, id, L.F("{0} schlägt einen Plan vor ({1} Aktionen)", client, count), () => OpenPlans(id)));
                Plans?.Reload(null);   // nur die Liste: der gezeigte Plan wechselt nicht unter den Händen
            });
        }

        /// <summary>
        /// Öffnet das Planfenster (UI-Thread; Klick auf die Meldung bzw. Menü) – mit <paramref name="planId"/> gleich bei diesem Plan. Pläne und
        /// Ausführung holt es im Hintergrund (Dateien); steht es schon, kommt es nach vorn.
        /// </summary>
        public void OpenPlans(string? planId)
        {
            if (_exiting || _disposed || _mcp is not TrayMcp mcp) return;
            if (Plans is { } open)
            {
                if (planId != null) open.Reload(planId);
                open.Activate();
                return;
            }
            if (_openingPlans) return;
            _openingPlans = true;
            Observe(Task.Run(() =>
            {
                (PlanRunner Runner, PlanStore Store, Func<PlanContext> Context, Func<Overviews.Data?> Data)? parts = null;
                try
                {
                    parts = mcp.PlanParts();
                }
                finally
                {
                    _ui.Post(() =>
                    {
                        _openingPlans = false;
                        if (parts is not { } x || _exiting || _disposed) return;
                        var w = new PlanWindow(x.Runner, x.Store, x.Context, x.Data, planId);
                        Plans = w;
                        w.Closed += (_, _) =>
                        {
                            if (Plans == w) Plans = null;
                        };
                        w.Show();
                        w.Activate();
                    });
                }
            }));
        }

        // ---------- Jobs und Zustände lesen ----------

        /// <summary>Jobs und Zustände jetzt neu lesen (im Hintergrund).</summary>
        internal void Refresh() => Observe(Task.Run(RefreshOnceAsync));

        async Task RefreshLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                await RefreshOnceAsync().ConfigureAwait(false);
                try { await Task.Delay(RefreshInterval, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }

        /// <summary>
        /// Liest Jobs und Zustände (Thread des Pools) und führt Menü und Symbol nach (UI-Thread); jede gespeicherte Meldung, die noch nicht
        /// gezeigt ist (etwa von <c>--job</c> oder einem Fenster ohne Infobereich, oder weil das Zeigen eben nicht ging), zeigt es – danach ist sie
        /// gemeldet und kommt nicht wieder. Job-Dateien, die sich nicht laden lassen (I2), stehen im Tooltip, färben das Symbol „Fehler“ und
        /// kommen als Meldung – einmal je Änderung. Sind die Jobs nicht lesbar, bleibt alles, wie es ist.
        /// </summary>
        async Task RefreshOnceAsync()
        {
            IReadOnlyList<JobDefinition> jobs;
            IReadOnlyList<string> problems;
            try
            {
                jobs = _jobs.All();
                problems = _jobs.Problems;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning(@"TrayHost: " + e.GetType().Name);
                await _ui.InvokeAsync(() => Loaded = true);
                return;
            }
            var statuses = new List<(string Name, JobStatus? Status)>();
            foreach (JobDefinition j in jobs)
            {
                JobStatus? s = null;
                try { s = JobStatus.Load(_jobs.DirOf(j.Name)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { Trace.TraceWarning(@"TrayHost: " + e.GetType().Name); }
                statuses.Add((j.Name, s));
            }
            TaskSummary tasks = ReadTasks();
            List<JobNotice> notices = statuses.Where(x => x.Status is { Notified: false } s && s.Notice.Length > 0)
                .Select(x => new JobNotice(x.Name, x.Status!.Notice, true)).ToList();
            bool shown = false;
            await _ui.InvokeAsync(() =>
            {
                if (_disposed) return;
                _jobProblems = problems;
                _taskSummary = tasks;
                Merge(statuses);
                Loaded = true;
                if (notices.Count > 0) shown = Show(notices);
                ShowProblems();
                ShowTasks();
            });
            if (shown)
                foreach (JobNotice n in notices) JobNotices.MarkNotified(_jobs, n);   // nur, was wirklich gezeigt wurde
        }

        /// <summary>
        /// Job-Dateien, die sich nicht laden lassen, als Meldung (UI-Thread) – nur, wenn sie sich seit der letzten gezeigten geändert haben (nicht
        /// bei jedem Neulesen); sind sie behoben, wird beim nächsten Mal wieder gemeldet.
        /// </summary>
        void ShowProblems()
        {
            string text = string.Join(" ", _jobProblems);
            if (text.Length == 0)
            {
                _shownProblems = "";
                return;
            }
            if (text != _shownProblems && Show([new JobNotice(AppInfo.Name, text, false)])) _shownProblems = text;
        }

        /// <summary>
        /// Überfällige und bald fällige Aufgaben (Thread des Pools; Konzept Stufe B: Erinnerung am Symbol im Infobereich). Ohne Belegdaten oder
        /// nicht lesbar: keine – das Symbol hängt nie an den Aufgaben.
        /// </summary>
        TaskSummary ReadTasks()
        {
            try
            {
                return DocStore.For(_jobs) is { } docs ? docs.Summary(DateOnly.FromDateTime(DateTime.Now)) : new TaskSummary(0, 0);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning(@"TrayHost: tasks " + e.GetType().Name);
                return new TaskSummary(0, 0);
            }
        }

        /// <summary>
        /// Die fälligen Aufgaben als Meldung (UI-Thread) – einmal je Änderung von „überfällig / bald fällig“ (nicht bei jedem Neulesen); ein Klick
        /// öffnet das Aufgabenfenster.
        /// </summary>
        void ShowTasks()
        {
            string text = _taskSummary.Text();
            if (text.Length == 0)
            {
                _shownTasks = "";
                return;
            }
            if (text != _shownTasks && Show([new JobNotice(TasksNoticeName, text, false)])) _shownTasks = text;
        }

        /// <summary>Übernimmt gelesene Jobs und Zustände (UI-Thread): Menü bei neuen Namen, Ergebnisse aus dem Zustand, außer ein neuerer Lauf ohne Zustand gilt noch.</summary>
        void Merge(List<(string Name, JobStatus? Status)> statuses)
        {
            List<string> names = statuses.Select(x => x.Name).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
            if (!names.SequenceEqual(_jobNames, StringComparer.Ordinal))
            {
                _jobNames = names;
                BuildMenu();
            }
            foreach (string gone in _views.Keys.Where(k => !names.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList()) _views.Remove(gone);
            foreach ((string name, JobStatus? s) in statuses)
            {
                if (s == null || _running.ContainsKey(name)) continue;
                if (!_views.TryGetValue(name, out View? v)) _views[name] = v = new View();
                v.Pending = s.Pending;
                DateTime last = s.LastRunUtc is DateTime t ? DateTime.SpecifyKind(t, DateTimeKind.Utc) : DateTime.MinValue;
                if (v.Sticky && last <= v.When) continue;   // ein neuerer Lauf, der keinen Zustand schrieb, gilt noch
                v.Sticky = false;
                v.Outcome = Enum.TryParse(s.LastOutcome, out RunOutcome o) && Enum.IsDefined(o) ? o : null;
                v.Summary = s.LastSummary;
                v.When = last;
            }
            Recompute();
        }

        // ---------- Beenden ----------

        /// <summary>
        /// „Beenden“ (UI-Thread): Symbol und Meldung weg, keine Meldungen und Menübefehle mehr; im Hintergrund zuerst der Kanal zu (kein neuer
        /// Auftrag von außen), dann Zeitplaner aus und alle Läufe abgebrochen, höchstens <see cref="ExitWait"/> warten, bis sie aufgeräumt haben;
        /// tray.lock frei; dann <see cref="Exited"/> – beides auch dann, wenn ein Schritt davor scheitert.
        /// </summary>
        public void Exit()
        {
            if (_exiting || _disposed) return;
            (JobChannelServer? server, McpPipeServer? mcp, IDisposable? instance) = Take();
            Icon.IsVisible = false;
            Notification?.Close();
            Plans?.Close();
            _ = FinishExitAsync(server, mcp, instance);
        }

        /// <summary>Kanal zu, Läufe ab, warten, Sperre frei – im Hintergrund; danach (UI-Thread) immer <see cref="Dispose"/> und <see cref="Exited"/>.</summary>
        async Task FinishExitAsync(JobChannelServer? server, McpPipeServer? mcp, IDisposable? instance)
        {
            try
            {
                await Task.Run(async () =>
                {
                    try
                    {
                        Halt(server, mcp);
                        var sw = Stopwatch.StartNew();
                        while (Volatile.Read(ref _openRuns) > 0 && sw.Elapsed < ExitWait) await Task.Delay(50).ConfigureAwait(false);
                    }
                    finally
                    {
                        instance?.Dispose();   // die Sperre ist frei, was auch geschah
                    }
                });
            }
            catch (Exception e)
            {
                // bewusst jede Ausnahme: Beenden endet immer
                Trace.TraceError(@"TrayHost: exit " + e.GetType().Name);
            }
            finally
            {
                try { Dispose(); }
                finally { Exited?.Invoke(); }
            }
        }

        /// <summary>
        /// Übernimmt Kanal, MCP-Pipe und Sperre (nur einmal: danach null) und setzt „endet“: keine Meldungen, keine Menübefehle, kein neuer Kanal mehr.
        /// </summary>
        (JobChannelServer? Server, McpPipeServer? Mcp, IDisposable? Instance) Take()
        {
            lock (_sync)
            {
                _exiting = true;
                JobChannelServer? server = _server;
                McpPipeServer? mcp = _mcpServer;
                IDisposable? instance = _instance;
                _server = null;
                _mcpServer = null;
                _instance = null;
                return (server, mcp, instance);
            }
        }

        /// <summary>
        /// In dieser Reihenfolge, jeder Schritt auch, wenn der vorige scheitert: Laufwerksmeldungen aus, MCP-Pipe zu (bricht die Aufrufe der KI-Programme ab) und der
        /// MCP-Gastgeber frei (einmal), Kanal zu (kein neuer Auftrag von außen), Zeitplaner aus (er startet nichts mehr), alle Läufe dieses Hosts
        /// abgebrochen.
        /// </summary>
        void Halt(JobChannelServer? server, McpPipeServer? mcp)
        {
            try
            {
                StopArrivals();   // kein Anstecken startet mehr etwas
            }
            finally
            {
                HaltRest(server, mcp);
            }
        }

        void HaltRest(JobChannelServer? server, McpPipeServer? mcp)
        {
            try
            {
                try { mcp?.Dispose(); }
                finally
                {
                    if (Interlocked.Exchange(ref _mcpReleased, 1) == 0) (_mcp as IDisposable)?.Dispose();
                }
            }
            finally
            {
                try { server?.Dispose(); }
                finally
                {
                    try { _cts.Cancel(); }
                    finally { _host.CancelAll(); }
                }
            }
        }

        int _mcpReleased;

        /// <summary>
        /// Wie <see cref="Exit"/>, ohne zu warten (Abmelden, Ende des Prozesses, Tests): Kanal zu, Läufe ab, tray.lock frei, Symbol weg (UI-Thread).
        /// Die Sperre ist frei, auch wenn ein Schritt davor scheitert.
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            (JobChannelServer? server, McpPipeServer? mcp, IDisposable? instance) = Take();
            try
            {
                Halt(server, mcp);
            }
            finally
            {
                try
                {
                    instance?.Dispose();
                }
                finally
                {
                    _host.Started -= OnStarted;
                    _host.Finished -= OnFinished;
                    if (_mcp is TrayMcp tm) tm.PlanAdded -= OnPlanAdded;
                    Notification?.Close();
                    Plans?.Close();
                    Plans = null;
                    Notification = null;
                    Icon.IsVisible = false;
                    Icon.Dispose();
                }
            }
        }

        // ---------- Hilfen ----------

        static WindowIcon LoadIcon(TrayState s)
        {
            string file = s switch
            {
                TrayState.Running => @"tray-running.png",
                TrayState.Waiting => @"tray-waiting.png",
                TrayState.Error => @"tray-error.png",
                _ => @"tray-idle.png",
            };
            using Stream png = AssetLoader.Open(new Uri(@"avares://ai.TRI/Assets/Tray/" + file));
            return new WindowIcon(png);
        }

        /// <summary>Eine Aufgabe im Hintergrund: ihr Fehler wird protokolliert, nie geworfen.</summary>
        static void Observe(Task t) => t.ContinueWith(x =>
        {
            if (x.Exception?.GetBaseException() is { } e and not OperationCanceledException) Trace.TraceError(@"TrayHost: " + e.GetType().Name);
        }, TaskContinuationOptions.NotOnRanToCompletion);
    }
}
