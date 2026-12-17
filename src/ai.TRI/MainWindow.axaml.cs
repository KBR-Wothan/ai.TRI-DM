using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Controls;
using Aitri.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Aitri
{
    /// <summary>
    /// Hauptfenster: eigene Titelleiste (MainWindow.TitleBar.cs), (ausgeblendete) Bereichsumschaltung, zwei Panels (Ziehen und Ablegen über den
    /// <see cref="DragDropHandler"/>), Auftragsanzeige, Meldungszeile, Befehlszeile, F-Tasten-Leiste und die Fläche für Überlagerungen
    /// (MainWindow.Bars.cs; dort erscheinen auch die Rückfragen der Aufträge, <see cref="UiJobPrompt"/>). Tasten und Text gehen über den
    /// <see cref="KeyRouter"/>; was Einstellungen und Tastenbelegung zur Laufzeit ändern, steht in MainWindow.Settings.cs. Nach dem ersten
    /// Bild laufen die Start-Hooks der Jobs (<see cref="StartupJobs"/>); den Belegeingang öffnet <see cref="UiHost.OpenInboxAsync"/>. Die
    /// Vergleichsansicht (<see cref="ShowCompare"/>) liegt über beiden Panels, die solange ausgeblendet erhalten bleiben. Beim Schließen
    /// wird bei laufenden Aufträgen nachgefragt; danach werden Sitzung, Einstellungen, Tastenbelegung, Favoriten und Verlauf gespeichert.
    /// </summary>
    public partial class MainWindow : Window
    {
        const string ErrorClass = "error";
        const string OpenCommand = "nav.open";
        const string RefreshCommand = "nav.refresh";
        static readonly TimeSpan InfoDuration = TimeSpan.FromSeconds(6), ErrorDuration = TimeSpan.FromSeconds(20);
        /// <summary>So lange wartet das Beenden höchstens darauf, dass abgebrochene Aufträge aufräumen (Teildateien löschen).</summary>
        static readonly TimeSpan CancelWait = TimeSpan.FromSeconds(5);

        readonly AppRuntime? _rt;
        readonly UiHost? _ui;
        readonly KeyRouter? _router;
        readonly HashSet<PanelTab> _watched = new();
        readonly FileColumns? _columns, _listColumns;
        readonly DispatcherTimer _messageTimer = new();
        // beim Anlegen (UI-Thread) festgehalten: Symbole und Aufträge melden sich aus dem Hintergrund (siehe Startup)
        readonly Dispatcher _uiDispatcher = Dispatcher.UIThread;
        WindowPlacement _normal;     // Lage und Größe im Zustand "normal" (nicht maximiert)
        string? _busyText;           // der gezeigte Wartehinweis (ShowBusy), sonst null
        bool _wasMaximized, _syncPosted, _closeAllowed, _askingToClose;

        /// <summary>Nur für den XAML-Lader und den Designer (ohne Laufzeit, Panels leer). Das Programm benutzt <see cref="MainWindow(AppRuntime)"/>.</summary>
        public MainWindow()
        {
            InitializeComponent();
            Title = AppInfo.Title;
            TitleText.Text = Title;
            InitTitleBarLayout();
            _messageTimer.Tick += (_, _) =>
            {
                _messageTimer.Stop();
                MessageBar.IsVisible = false;
            };
        }

        public MainWindow(AppRuntime rt) : this()
        {
            _rt = rt;
            UiHost ui = _ui = new UiHost(this, rt);
            // alle Bedienstellen führen Befehle über den Router bzw. diesen Runner aus: nicht verfügbar heißt Grund in der Meldungszeile
            var runner = new CommandRunner(rt.Commands, NewContext, m => ui.Notify(m));
            _router = new KeyRouter(runner, rt.Services.Keys) { IsBypassed = () => !PanelAreaHasKeyboard() };
            _router.Acted += SyncPanels;
            AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
            AddHandler(TextInputEvent, OnPreviewTextInput, RoutingStrategies.Tunnel);
            InitBars(rt, _router);
            InitTitleBar(_router);
            // Spaltenbreiten der Sitzung (beide Panels und Ordner- wie Listen-Tabs teilen sie); Symbole im Hintergrund, fertig über den UI-Thread
            _columns = new FileColumns(rt.Services.Settings.Columns, rt.Session.ColumnWidths);
            _listColumns = new FileColumns(rt.Services.Settings.ListColumns, rt.Session.ColumnWidths, list: true);
            var icons = new IconCache(rt.Platform.Shell, a => _uiDispatcher.Post(a, DispatcherPriority.Background));
            var dragDrop = new DragDropHandler(rt, _ui);
            foreach ((FilePanel panel, Side side) in new[] { (LeftPanel, Side.Left), (RightPanel, Side.Right) })
            {
                panel.Init(rt.Platform.Fs, rt.Services.Settings, _columns, _listColumns, icons);
                panel.RefreshKey = () => KeyDisplay.First(Keys, RefreshCommand);
                panel.IndexWhyNot = folder => SearchCommands.CreateIndexWhyNot(rt.Services, folder, rt.Platform.Fs.NameComparer);
                panel.Activated += () => OnPanelFocused(side);
                panel.ItemActivated += () => _router.Execute(OpenCommand);
                panel.FileList.DoubleClickTime = () => rt.Platform.Integration.DoubleClickTime;   // Umbenennen per Klick wartet so lange
                panel.CommandRequested += id =>
                {
                    OnPanelFocused(side);
                    _router.Execute(id);
                };
                panel.TabsChanged += SyncPanels;
                FilePanel menuPanel = panel;
                panel.MenuRequested += (kind, item) => ShowPanelMenu(menuPanel, kind, item);
                panel.SystemMenuRequested += (kind, item) => ShowSystemMenuAtMouse(menuPanel, kind, item);
                panel.RecentFolders = () => RecentFolders(rt, side);
                panel.KeyOf = id => KeyDisplay.First(Keys, id);
                panel.CopyTextRequested += text =>
                {
                    OnPanelFocused(side);
                    _ = CopyTextAsync(ui, text);
                };
                panel.CursorMoved += () =>
                {
                    if (rt.Ws.ActiveSide == side) UpdateQuickView();   // nur der Cursor des aktiven Panels wird gefolgt
                };
                dragDrop.Attach(panel, side);
            }
            ApplyCtrlClick();
            Compare.Init(rt.Platform.Fs, () => Keys, ui);
            Compare.Closed += OnCompareClosed;
            Compare.InitSync(rt.Platform, rt.Services, id => _router!.ExecuteFromView(id));
            Compare.InitTarget(ActiveFolder, RefreshFolder);
            Queue.FocusReturnRequested += FocusMain;
            if (rt.Services.Queue is { } queue)
            {
                // Auftragsanzeige und Rückfragen der Aufträge (als Dialoge über dem Fenster)
                queue.Changed += OnJobChanged;
                Queue.Init(queue, rt.JobPrompt);
                ui.AttachExplain(Queue, rt.JobPrompt);   // „Erklären (KI)“ an Auftragszeilen und im Fehlerdialog (Stand 4.1)
                rt.JobPrompt.Attach(Overlays, queue);
                Closed += (_, _) =>
                {
                    queue.Changed -= OnJobChanged;
                    Queue.Detach();
                    rt.JobPrompt.Detach();
                };
            }
            if (rt.Services.IndexControl is { } index)
            {
                // Stand des Suchindex in der Statuszeile („Index: 1.240 von 8.300“, Klick hält an bzw. setzt fort)
                Queue.InitIndex(index);
                Closed += (_, _) => Queue.DetachIndex();
            }
            ApplyPlacement(rt);
            PositionChanged += (_, _) => RememberNormalLater();
            Opened += OnOpened;
            Closing += OnClosing;
            Closed += (_, _) =>
            {
                Compare.CancelRun();
                _notice?.Close();
                Inbox?.Close();   // der Belegeingang gehört zu diesem Fenster
                rt.Dispose();
                DeleteZipTemp(rt.Services);
            };
            SyncPanels();
        }

        /// <summary>
        /// Beim Beenden: der Temp-Ordner der angesehenen zip-Einträge und inneren zips (Konzept 5.1) – gelöscht im Hintergrund, ohne darauf zu
        /// warten (Anti-Freeze: kein Dateizugriff auf dem UI-Thread). Was dabei liegen bleibt (Prozess schon beendet, Datei noch offen), räumt der
        /// nächste Gebrauch des Temp-Ordners nach einem Tag ab (<see cref="WorkDirs.RemoveStale"/>).
        /// </summary>
        static void DeleteZipTemp(AppServices s)
        {
            if (s.ZipTemp is not { } temp) return;
            s.ZipTemp = null;
            _ = Task.Run(temp.Dispose).ContinueWith(t => Trace.TraceError(@"MainWindow: Löschen des zip-Temp-Ordners warf " + t.Exception?.GetBaseException()),
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }

        /// <summary>Das erste Bild ist gezeichnet und der Rest des Starts erledigt (Verlauf geladen, Hinweise gezeigt).</summary>
        public event Action? FirstFrameRendered;

        /// <summary>Lage und Größe für die Sitzung; beim maximierten Fenster die Werte vor dem Maximieren.</summary>
        public WindowPlacement Placement
        {
            get
            {
                RememberNormal();
                bool max = WindowState == WindowState.Maximized || (WindowState == WindowState.Minimized && _wasMaximized);
                return _normal with { Maximized = max };
            }
        }

        /// <summary>Meldung in der Zeile unter den Panels; verschwindet nach einigen Sekunden (Fehler später).</summary>
        public void ShowMessage(string text, bool error)
        {
            MessageText.Text = text;
            MessageText.Classes.Set(ErrorClass, error);
            MessageBar.IsVisible = true;
            _messageTimer.Stop();
            _messageTimer.Interval = error ? ErrorDuration : InfoDuration;
            _messageTimer.Start();
        }

        /// <summary>
        /// Wartehinweis (z. B. „Warte auf die KI …“) in der Meldungszeile, ohne Ablaufzeit, bis er mit null weggenommen wird; eine Meldung
        /// dazwischen ersetzt ihn und bleibt danach stehen.
        /// </summary>
        internal void ShowBusy(string? text)
        {
            if (text != null)
            {
                _busyText = text;
                MessageText.Text = text;
                MessageText.Classes.Set(ErrorClass, false);
                MessageBar.IsVisible = true;
                _messageTimer.Stop();
                return;
            }
            if (_busyText != null && MessageText.Text == _busyText) MessageBar.IsVisible = false;
            _busyText = null;
        }

        /// <summary>Die KI der Oberfläche: Verfügbarkeit je Funktion und der Sendeweg mit Rückfrage.</summary>
        internal KiUi Ki => _ui!.Ki;

        /// <summary>Die Oberfläche der Befehle (für Tests, z. B. der erfundene Benutzerordner von „Fehler erklären“).</summary>
        internal UiHost Host => _ui!;

        /// <summary>Kontext für einen Befehl, je Aufruf frisch (auch für die Verfügbarkeit in der Befehlspalette).</summary>
        internal CommandContext NewContext() => NewContext(currentOnly: false);

        /// <summary>
        /// Wie <see cref="NewContext()"/>; <paramref name="currentOnly"/>: Auswahlbefehle wirken nur auf die Cursorzeile (Rechtsklickmenü);
        /// <paramref name="emptyArea"/>: aus dem Menü der freien Fläche (<see cref="CommandContext.EmptyArea"/>).
        /// </summary>
        internal CommandContext NewContext(bool currentOnly, bool emptyArea = false)
            => new() { Ws = _rt!.Ws, Platform = _rt.Platform, Ui = _ui!, Services = _rt.Services, CurrentOnly = currentOnly, EmptyArea = emptyArea };

        // ---- Start ----

        void OnOpened(object? sender, EventArgs e)
        {
            ActivePanel.FocusList();
            // vor dem nächsten Bild angemeldet, danach (niedrigere Priorität als das Zeichnen) ausgeführt
            RequestAnimationFrame(_ => _uiDispatcher.Post(OnFirstFrame, DispatcherPriority.Background));
        }

        void OnFirstFrame()
        {
            IReadOnlyList<string> notices = _rt!.CompleteStartup(Startup.SinceProcessStart());
            if (notices.Count > 0) _ui!.Notify(string.Join(" ", notices), error: true);
            // Hinweise des Suchindex (z. B. beschädigt und neu aufgebaut), auch solche, die schon vor dem ersten Bild entstanden sind
            _rt.IndexNotices.Attach(text => _ui!.Notify(text, error: true));
            // Jobs: „Beim Öffnen prüfen“, Meldungen ohne Infobereich, vorgemerkte Originale (alles im Hintergrund, Rückfragen als Dialog)
            // dazu der Eintrag in Claude Desktop: zeigt er auf eine andere exe, einmal fragen (nur mit erlaubtem MCP-Server)
            AppRuntime rt = _rt;
            var claude = new StartupJobs.ClaudeCheck(rt.Store.Place, rt.ExePath, rt.ClaudeDirs.AppData, rt.ClaudeDirs.LocalAppData,
                write => rt.Saver.SaveAsync(McpSettings.FileName, write));
            StartJobs = new StartupJobs(_rt.Services, JobChannelClient.PipeName(_rt.Store.Place.Dir), _ui!, ShowNotices, _rt.Platform.Fs, SystemClock.Instance,
                claude).RunAsync();
            // einmaliger Hinweis: Belegarchive, die noch kein Suchort sind (nur im Fenster, das den Index pflegt; nie automatisch)
            ArchiveHint = _ui!.ArchiveHintAsync();
            _ = ArchiveHint.ContinueWith(t => Trace.TraceError(@"MainWindow: archive hint " + t.Exception?.GetBaseException()), CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            // Updates: Reste früherer Updates wegräumen, tägliche Prüfung (nur im echten Programmstart; Fehler bleiben still)
            UpdateWork = _ui!.StartupUpdateWorkAsync();
            FirstFrameRendered?.Invoke();
        }

        /// <summary>Aufräumen und tägliche Prüfung der Updates (für Tests).</summary>
        internal Task? UpdateWork { get; private set; }

        /// <summary>Die Start-Hooks der Jobs (<see cref="StartupJobs"/>), sobald sie laufen (für Tests).</summary>
        internal Task? StartJobs { get; private set; }

        /// <summary>Der einmalige Hinweis auf Belegarchive (<see cref="UiHost.ArchiveHintAsync"/>), sobald er läuft (für Tests).</summary>
        internal Task? ArchiveHint { get; private set; }

        // ---- Belegeingang ----

        /// <summary>Die offene Meldung dieses Fensters (Start ohne Infobereich) oder null.</summary>
        internal NotificationWindow? Notice => _notice is { IsVisible: true } n ? n : null;

        NotificationWindow? _notice;

        /// <summary>
        /// Zeigt Meldungen zu Jobs (eigenes kleines Fenster unten rechts, stiehlt keinen Fokus); Klick öffnet den Belegeingang hier. False: nichts
        /// gezeigt (das Hauptfenster ist zu oder nicht sichtbar) – dann bleiben sie ungemeldet.
        /// </summary>
        bool ShowNotices(IReadOnlyList<JobNotice> notices)
        {
            if (!IsVisible || notices.Count == 0) return false;
            _notice = NotificationWindow.Show(_notice, notices, job => _ = _ui!.OpenInboxAsync(job));
            return true;
        }

        /// <summary>Das offene Belegeingang-Fenster dieses Hauptfensters, sonst null (für Tests).</summary>
        internal Inbox.InboxWindow? Inbox => _ui?.Inbox;

        /// <summary>Das offene Aufgabenfenster, sonst null (für Tests).</summary>
        internal Tasks.TasksWindow? TasksWindow => _ui?.TasksWindow;

        /// <summary>Das offene Übersichtsfenster, sonst null (für Tests).</summary>
        internal Reports.OverviewWindow? OverviewWindow => _ui?.OverviewWindow;
        internal Reports.BestandWindow? BestandWindow => _ui?.BestandWindow;
        internal Reports.PaymentsWindow? PaymentsWindow => _ui?.PaymentsWindow;

        /// <summary>Holt das Hauptfenster nach vorn (minimiert: wiederhergestellt), z. B. bevor der Belegeingang darüber erscheint.</summary>
        internal void BringToFront()
        {
            if (WindowState == WindowState.Minimized) WindowState = _wasMaximized ? WindowState.Maximized : WindowState.Normal;
            Activate();
        }

        /// <summary>
        /// Autostart-Eintrag nach der Regel prüfen (<see cref="AutostartPolicy"/>): nach dem Speichern der Einstellungen und jedes Jobs
        /// (Job-Fenster, Task 14). Im Hintergrund; Fehler in der Meldungszeile.
        /// </summary>
        internal Task ApplyAutostartAsync() => _ui!.ApplyAutostartAsync();

        // ---- Tasten ----

        void OnPreviewKeyDown(object? sender, KeyEventArgs e)
        {
            if (!e.Handled && HandleAreaKeys(e)) e.Handled = true;
            if (!e.Handled && _router!.HandleKeyDown(e)) e.Handled = true;
        }


        void OnPreviewTextInput(object? sender, TextInputEventArgs e)
        {
            if (!e.Handled && e.Text is { } text && _router!.HandleTextInput(text)) e.Handled = true;
        }

        /// <summary>
        /// Hat die Panelfläche die Tastatur (oder niemand)? Ein Textfeld – auch eines in einem Panel – und alles außerhalb nicht; solange
        /// eine Überlagerung offen ist, nie (wo der Fokus auch steht, die Tasten gehören ihr).
        /// </summary>
        bool PanelAreaHasKeyboard()
        {
            if (Overlays.Current != null) return false;
            if (FocusManager?.GetFocusedElement() is not { } focused || ReferenceEquals(focused, this)) return true;
            for (Visual? v = focused as Visual; v != null; v = v.GetVisualParent())
            {
                if (v is TextBox) return false;
                if (ReferenceEquals(v, PanelArea) || ReferenceEquals(v, Compare)) return true;   // die Vergleichsansicht liegt über den Panels
            }
            return false;
        }

        // ---- Vergleichsansicht ----

        /// <summary>Die Vergleichsansicht (für Tests).</summary>
        internal Views.CompareView CompareView => Compare;

        /// <summary>
        /// Zeigt die Vergleichsansicht über beiden Panels (sie bleiben darunter erhalten) und startet den Vergleich. Solange sie offen ist,
        /// bekommt sie jede Taste (<see cref="KeyRouter.ViewKeys"/>); F-Tasten-Leiste und Befehlszeile ruhen.
        /// </summary>
        internal void ShowCompare(string left, string right, CompareOptions o)
        {
            Compare.Open(left, right, o);
            ShowCompareView();
        }

        /// <summary>
        /// Zielvergleich (Spec 4.10): Quellen ↔ Ziel eines Jobs mit Zielen in derselben Ansicht, nur lesen; F5 auf der Zielseite holt eine Kopie
        /// (Vorgabe: Ordner des aktiven Panels), danach liest das Panel mit diesem Ordner neu.
        /// </summary>
        internal void ShowCompareTarget(ITargetCompareSource source)
        {
            Compare.OpenTarget(source);
            ShowCompareView();
        }

        /// <summary>Der Ordner des aktiven Panels (Vorgabe für „Kopie holen“); eine Liste oder kein Ordner: null.</summary>
        string? ActiveFolder() => _rt?.Ws.Active.Active is { IsList: false, Path.Length: > 0 } tab ? tab.Path : null;

        /// <summary>Nach „Kopie holen“ nach <paramref name="dir"/>: jedes Panel, das diesen Ordner oder einen darüber zeigt, liest neu.</summary>
        void RefreshFolder(string dir)
        {
            if (_rt is not { } rt) return;
            StringComparer names = rt.Platform.Fs.NameComparer;
            string target = dir.TrimEnd('\\', '/');
            foreach (PanelSide side in new[] { rt.Ws.Left, rt.Ws.Right })
            {
                PanelTab tab = side.Active;
                if (tab.IsList || tab.Path.Length == 0) continue;
                string shown = tab.Path.TrimEnd('\\', '/');
                bool same = names.Equals(shown, target);
                bool above = target.Length > shown.Length && target[shown.Length] is '\\' or '/' && names.Equals(target[..shown.Length], shown);
                if (same || above) _ = tab.RefreshAsync();
            }
        }

        void ShowCompareView()
        {
            PanelArea.IsVisible = false;
            FKeys.IsEnabled = false;
            CmdLine.IsEnabled = false;
            _router!.ViewKeys = Compare.HandleKey;
            Compare.FocusList();
            // eben sichtbar geworden: nach dem Anordnen noch einmal (vorher nimmt die Liste den Fokus womöglich nicht an)
            _uiDispatcher.Post(FocusMain, DispatcherPriority.Loaded);
        }

        void OnCompareClosed()
        {
            _router!.ViewKeys = null;
            PanelArea.IsVisible = true;
            FKeys.IsEnabled = true;
            CmdLine.IsEnabled = true;
            SyncPanels();
            ActivePanel.FocusList();
            _uiDispatcher.Post(FocusMain, DispatcherPriority.Loaded);
        }

        /// <summary>Tastaturfokus zurück an die offene Vergleichsansicht bzw. die Liste des aktiven Panels (nach Überlagerungen).</summary>
        void FocusMain()
        {
            if (Overlays.Current != null) return;   // inzwischen offen: die Überlagerung behält den Fokus
            if (Compare.IsVisible) Compare.FocusList();
            else ActivePanel.FocusList();
        }

        // ---- Panels ----

        FilePanel ActivePanel => _rt!.Ws.ActiveSide == Side.Left ? LeftPanel : RightPanel;

        const int MaxRecentFolders = 15;

        /// <summary>Die zuletzt besuchten Ordner (Verlauf des Schnellsprungs, neueste zuerst) für "▾" der Pfadleiste, ohne den gerade offenen Ordner der Seite.</summary>
        static IReadOnlyList<string> RecentFolders(AppRuntime rt, Side side)
        {
            VisitStore visits = rt.Services.Visits;
            string current = FsPath.Normalize((side == Side.Left ? rt.Ws.Left : rt.Ws.Right).Active.Path);
            return visits.All
                .OrderByDescending(v => v.LastUtc)
                .Select(v => v.Path)
                .Where(p => !visits.Comparer.Equals(FsPath.Normalize(p), current))
                .Take(MaxRecentFolders)
                .ToList();
        }

        /// <summary>Rechtsklickmenü der Pfadleiste: Ordnerpfad in die Zwischenablage, mit Meldung (auch bei einem Fehler).</summary>
        static async Task CopyTextAsync(UiHost ui, string text)
        {
            try
            {
                await ui.CopyTextAsync(text);
                ui.Notify(L.T("Pfad kopiert"));
            }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: die Zwischenablage kann von einem anderen Programm gesperrt sein; der Grund kommt in die Meldungszeile
                ui.Notify(ex.Message, error: true);
            }
        }

        /// <summary>Klick oder Fokus in einer Liste macht deren Seite aktiv; nur der Rahmen ändert sich, der Klick setzt danach den Cursor.</summary>
        void OnPanelFocused(Side side)
        {
            if (_rt!.Ws.ActiveSide == side) return;
            _rt.Ws.ActiveSide = side;
            LeftPanel.SetActive(side == Side.Left);
            RightPanel.SetActive(side == Side.Right);
            UpdateQuickView();
        }

        /// <summary>
        /// Schnellansicht (Strg+Q): das inaktive Panel zeigt sie statt der Liste und folgt dem Cursor des aktiven; sonst zeigen beide ihre
        /// Liste. Billig und wiederholbar (gleiches Ziel: nichts). Der Pfad kommt aus der Ansicht des Tabs, gelesen wird im Hintergrund.
        /// </summary>
        void UpdateQuickView()
        {
            Workspace ws = _rt!.Ws;
            FilePanel quick = ws.ActiveSide == Side.Left ? RightPanel : LeftPanel;
            ActivePanel.SetQuick(false);
            quick.SetQuick(ws.QuickView);
            if (!ws.QuickView) return;
            PanelTab tab = ws.Active.Active;
            string? path = tab.View.Current is { IsParent: false } cur ? tab.PathOf(cur) : null;   // in einer Liste: Ordner des Eintrags
            if (tab.List is ZipSource zip)
            {
                // im zip: der Eintrag des Archivs (entpackt wird erst nach der Wartezeit, im Hintergrund)
                quick.Quick.FollowZip(path, zip, path == null ? null : zip.NodeOf(path), ZipCommands.Temp(_rt.Services));
                return;
            }
            quick.Quick.Follow(path, tab.View.Current is { IsParent: false, Entry.IsDir: true });
        }

        /// <summary>Ein Tab meldet Änderungen (Laden, Überwachung): einmal je Durchlauf des Dispatchers neu zeigen, nicht je Block.</summary>
        void ScheduleSync()
        {
            if (_syncPosted) return;
            _syncPosted = true;
            _uiDispatcher.Post(() =>
            {
                _syncPosted = false;
                SyncPanels();
            }, DispatcherPriority.Background);
        }

        /// <summary>Zeigt den aktiven Tab beider Seiten. Hatte die Panelfläche die Tastatur, folgt sie dem aktiven Panel.</summary>
        internal void SyncPanels()
        {
            if (_rt == null) return;
            Workspace ws = _rt.Ws;
            WatchTabs(ws);
            LeftPanel.Show(ws.Left, ws.ActiveSide == Side.Left);
            RightPanel.Show(ws.Right, ws.ActiveSide == Side.Right);
            UpdateQuickView();
            CmdLine.SetPrompt(ws.Active.Active.Path);
            RefreshSearchBoxHint();
            FKeys.Refresh();
            if (IsVisible && !Compare.IsVisible && PanelAreaHasKeyboard() && !ActivePanel.ListHasFocus) ActivePanel.FocusList();
        }

        /// <summary>Strg+L: die Pfadleiste des aktiven Panels wird zur Texteingabe.</summary>
        public void EditPath() => ActivePanel.BeginPathEdit();

        /// <summary>Befehl "Zuletzt besuchte Ordner": die Liste von "▾" der Pfadleiste des aktiven Panels.</summary>
        public void ShowRecentFolders() => ActivePanel.ShowRecentFolders();

        /// <summary>Nach geänderten Einstellungen (Spalten, Schrift, Zeilenhöhe, Sprache): beide Listen und die F-Tasten-Leiste neu aufbauen.</summary>
        public void ApplyListSettings()
        {
            if (_rt == null) return;
            _columns?.SetVisible(_rt.Services.Settings.Columns);
            _listColumns?.SetVisible(_rt.Services.Settings.ListColumns);
            LeftPanel.ApplySettings(_rt.Services.Settings);
            RightPanel.ApplySettings(_rt.Services.Settings);
            FKeys.Rebuild();
            SyncPanels();
        }

        /// <summary>Hintergrund (Warteschlange): ist ein Auftrag fertig, zeigen beide Panels den freien Platz neu.</summary>
        void OnJobChanged(Job job)
        {
            if (!job.IsFinished) return;
            _uiDispatcher.Post(() =>
            {
                LeftPanel.RefreshFreeSpace();
                RightPanel.RefreshFreeSpace();
            }, DispatcherPriority.Background);
        }

        /// <summary>Abonniert neue Tabs (auch per Befehl angelegte) und gibt geschlossene frei.</summary>
        void WatchTabs(Workspace ws)
        {
            var now = new HashSet<PanelTab>(ws.Left.Tabs.Concat(ws.Right.Tabs));
            foreach (PanelTab t in now)
                if (_watched.Add(t)) t.Changed += ScheduleSync;
            _watched.RemoveWhere(t =>
            {
                if (now.Contains(t)) return false;
                t.Changed -= ScheduleSync;
                return true;
            });
        }

        // ---- Schließen ----

        void OnClosing(object? sender, WindowClosingEventArgs e)
        {
            if (!_closeAllowed && _rt!.Services.Queue is { } q && q.Jobs.Any(j => !j.IsFinished))
            {
                e.Cancel = true;
                if (!_askingToClose) _ = AskToCloseAsync(q);
                return;
            }
            CancelSystemMenu();
            _rt!.SaveAll(this);
        }

        /// <summary>Aufträge laufen: nachfragen; bei Ja abbrechen, kurz auf ihr Aufräumen warten, dann schließen.</summary>
        async Task AskToCloseAsync(JobQueue q)
        {
            _askingToClose = true;
            try
            {
                bool quit = await _ui!.ConfirmAsync(L.T("Aufträge laufen – abbrechen und beenden?"),
                    L.T("Abbrechen und _beenden"), L.T("_Weiterlaufen lassen"), yesIsDefault: false);
                if (!quit) return;
                ShowMessage(L.T("Aufträge werden abgebrochen …"), error: false);
                List<Task> running = q.Jobs.Where(j => !j.IsFinished).Select(j => j.Completion).ToList();
                q.Cancel(null);
                await Task.WhenAny(Task.WhenAll(running), Task.Delay(CancelWait));
                _closeAllowed = true;
                Close();
            }
            catch (Exception ex)
            {
                Trace.TraceError("Beenden: " + ex);
            }
            finally
            {
                _askingToClose = false;
            }
        }

        // ---- Lage und Größe ----

        void ApplyPlacement(AppRuntime rt)
        {
            SessionState s = rt.Session, d = new();
            double w = double.IsFinite(s.Width) && s.Width >= MinWidth ? s.Width : d.Width;
            double h = double.IsFinite(s.Height) && s.Height >= MinHeight ? s.Height : d.Height;
            Width = w;
            Height = h;
            if (rt.HasSavedSession && IsOnScreen(s.X, s.Y))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = new PixelPoint((int)s.X, (int)s.Y);
            }
            else WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (s.Maximized) WindowState = WindowState.Maximized;
            _normal = new WindowPlacement(s.X, s.Y, w, h, false);
            _wasMaximized = s.Maximized;
        }

        /// <summary>Liegt der obere Rand (zum Greifen) auf einem Bildschirm? Sonst öffnet das Fenster mittig.</summary>
        bool IsOnScreen(double x, double y)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y) || Math.Abs(x) > 1e6 || Math.Abs(y) > 1e6) return false;
            var top = new PixelRect((int)x, (int)y, 160, 32);
            return Screens.All.Any(sc => sc.WorkingArea.Intersects(top));
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == WindowStateProperty && WindowState != WindowState.Minimized) _wasMaximized = WindowState == WindowState.Maximized;
            else if (change.Property == ClientSizeProperty)
            {
                RememberNormalLater();
                UpdatePaletteFieldVisibility();
                UpdateSearchBoxVisibility();
            }
        }

        /// <summary>
        /// Erst nach dem laufenden Fensterereignis merken: beim Maximieren ändern sich Größe und Lage, bevor der Zustand "maximiert"
        /// gemeldet ist – sonst würde die maximierte Größe als normale gespeichert.
        /// </summary>
        void RememberNormalLater() => _uiDispatcher.Post(RememberNormal, DispatcherPriority.Background);

        void RememberNormal()
        {
            if (WindowState == WindowState.Normal && ClientSize.Width > 0 && ClientSize.Height > 0)
                _normal = new WindowPlacement(Position.X, Position.Y, ClientSize.Width, ClientSize.Height, false);
        }
    }
}
