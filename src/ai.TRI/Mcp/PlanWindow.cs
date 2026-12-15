using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Aitri.Reports;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Aitri
{
    /// <summary>
    /// Das Planfenster des Infobereichs (Konzept 5.6.5): links die Pläne, die auf Bestätigung warten (Programm, Zeit, Zahl der Aktionen), rechts
    /// der gewählte – Kopf „von {Programm} · {Zeit} · {n} Aktionen“, je Aktion eine Zeile mit Häkchen, Art und „Quelle → Ziel“ (nur
    /// Anzeigeschreibweise) und darunter bei eigenen Übersichten die Vorschau der Tabelle (aktuelle Belegdaten, nur freigegebene Mandanten) und
    /// „Was sich ändert“. Tasten wie die Vorschau von „Ordner aufräumen“: ↑/↓, Leertaste ab-/anwählen, Strg+A (Mac: Cmd+A) alle, Enter bzw.
    /// „Ausführen ({0})“ (Standard; Eingaben gleich nach dem Erscheinen eines Plans zählen nicht, <see cref="Overlay.PromptInputGuard"/>),
    /// „Ablehnen“; Esc schließt ohne Entscheidung (der Plan wartet weiter). Ausgeführt wird genau, was gezeigt wurde: der
    /// <see cref="PlanStore.Fingerprint"/> des gezeigten Plans geht an <see cref="PlanRunner.ExecuteAsync"/>; hat sich die Plan-Datei
    /// inzwischen geändert, geschieht nichts, das Fenster sagt es und liest neu. Fortschritt und Ergebnis je Aktion stehen in den Zeilen; das
    /// Fenster ist nicht modal (der Infobereich bleibt bedienbar). Abgelaufene Pläne verschwinden mit Hinweis (neu gelesen alle
    /// <see cref="RefreshInterval"/>, bei jedem neuen Plan und nach jeder Entscheidung; ist der gezeigte Plan unverändert, wird dabei keine Zeile
    /// neu gebaut). Die Liste zeigt höchstens <see cref="PageSize"/> Zeilen zugleich (ein Plan kann 10.000 Aktionen haben), „Quelle → Ziel“
    /// bricht um, darunter stehen Quelle und Ziel der Aktion unter dem Cursor vollständig. Dateien und Belegdaten nur im Hintergrund.
    /// </summary>
    public sealed partial class PlanWindow : Window
    {
        /// <summary>So oft wird die Liste neu gelesen (Ablauf nach 24 h).</summary>
        internal static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30);

        /// <summary>
        /// So viele Aktionen zeigt die Liste höchstens zugleich als Zeilen (eine Seite); ein Plan kann 10.000 haben. ↑/↓, Bild↑/↓, Pos1 und Ende
        /// blättern über die Seitengrenzen hinweg.
        /// </summary>
        internal const int PageSize = 200;

        /// <summary>Breite der Spalte „Ergebnis“: schmal, solange der Plan wartet (sie ist dann leer), breit für Fortschritt und Ergebnis.</summary>
        const double ResultNarrow = 120, ResultWide = 260;

        /// <summary>So oft zeigt das Fenster den Fortschritt eines laufenden Plans (nur Speicher).</summary>
        static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(150);

        const string Checked = @"☑", Unchecked = @"☐", MutedClass = @"muted", ErrorClass = @"error";

        readonly PlanRunner _runner;
        readonly PlanStore _store;
        readonly Func<PlanContext> _ctx;
        readonly Func<Overviews.Data?> _data;
        readonly ListBox _planList = new() { MinWidth = 240 };
        readonly PickList _actions = new() { Focusable = true, MinHeight = 96 };
        readonly TextBlock _header = new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 18 };
        readonly TextBlock _notice = new() { TextWrapping = TextWrapping.Wrap, Classes = { @"warning" }, IsVisible = false };
        readonly Button _executeButton = new() { Classes = { @"accent" }, MinWidth = 130, IsDefault = true };
        readonly Button _rejectButton = new() { Content = L.T("A_blehnen"), MinWidth = 96 };
        readonly StackPanel _previewPanel = new() { Spacing = 4, IsVisible = false };
        readonly TextBlock _previewState = new() { TextWrapping = TextWrapping.Wrap, Classes = { MutedClass } };
        readonly Grid _previewHeader = new() { Margin = new Thickness(12, 0, 0, 4) };
        readonly ListBox _previewList = new() { MaxHeight = 200 };
        readonly StackPanel _diffPanel = new() { Spacing = 2 };
        readonly TextBlock _diffLabel = new() { Text = L.T("Was sich ändert"), FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) };
        readonly List<TextBlock[]> _cells = [];   // Zellen der gezeigten Seite: _cells[i] gehört zur Plan-Zeile _pageStart + i
        readonly Grid _columns = new() { Margin = new Thickness(10, 6, 10, 0) };   // Spaltenköpfe
        readonly TextBlock _pageInfo = new() { TextWrapping = TextWrapping.Wrap, Classes = { MutedClass }, FontSize = 12, IsVisible = false };
        readonly TextBlock _detail = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 6, 10, 0) };
        int _pageStart;       // erste Plan-Zeile der gezeigten Seite (höchstens <see cref="PageSize"/> Zeilen als Steuerelemente)
        int _rowsBuilt;       // für Tests: so viele Zeilen wurden bisher als Steuerelemente gebaut
        readonly Grid _right = new();   // rechte Seite: Kopf, Aktionen, Vorschau (gedimmt, solange ein anderer Plan geladen wird)
        string? _pending;              // angeforderter Plan, der noch nicht gezeigt ist: bis dahin keine Entscheidung
        IReadOnlyList<PlanItem> _items = [];
        Shown? _shown;
        bool _finished;       // der gezeigte Plan ist entschieden (Ergebnis steht in den Zeilen)
        bool _running;
        bool _rejecting;      // „Ablehnen“ läuft: bis es fertig ist, keine weitere Entscheidung
        bool _updatingList;
        bool _closed;
        int _loads, _loadVersion;
        long _shownAt;        // Zeitpunkt (Stopwatch), seit dem der gezeigte Plan steht; 0 = keiner

        /// <param name="runner">Führt aus bzw. lehnt ab (Thread-Pool).</param>
        /// <param name="store">Die Pläne (Dateien – nur im Hintergrund gelesen).</param>
        /// <param name="ctx">Prüfkontext, je Aufruf frisch (liest die Einstellungen – nur im Hintergrund).</param>
        /// <param name="data">Die Belegdaten der freigegebenen Mandanten für die Vorschau eigener Übersichten (null = keine; nur im Hintergrund).</param>
        /// <param name="select">Gleich diesen Plan zeigen (sonst den ältesten).</param>
        public PlanWindow(PlanRunner runner, PlanStore store, Func<PlanContext> ctx, Func<Overviews.Data?> data, string? select = null)
        {
            _runner = runner ?? throw new ArgumentNullException(nameof(runner));
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
            _data = data ?? throw new ArgumentNullException(nameof(data));
            ExecuteCall = (id, selected, fingerprint) => _runner.ExecuteAsync(id, selected, CancellationToken.None, fingerprint);
            RejectCall = id => _runner.Reject(id);
            Title = L.T("Pläne von KI-Programmen");
            Width = 1100;
            Height = 680;
            MinWidth = 640;
            MinHeight = 400;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (Application.Current?.TryFindResource(@"AitriWindowBackground", out object? bg) == true && bg is IBrush b) Background = b;

            AutomationProperties.SetName(_planList, L.T("Wartende Pläne"));
            AutomationProperties.SetName(_actions, L.T("Aktionen des Plans"));
            AutomationProperties.SetName(_previewList, L.T("Vorschau der Tabelle"));
            _planList.SelectionChanged += (_, _) => OnPlanChosen();
            _actions.AddHandler(KeyDownEvent, OnActionsKeyDown, RoutingStrategies.Tunnel);
            _actions.RowClicked += _ => CursorMoved();
            _executeButton.Click += (_, _) => TryExecute();
            _rejectButton.Click += (_, _) => TryReject();
            ToolTip.SetShowOnDisabled(_executeButton, true);

            Content = BuildLayout();
            AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
            Opened += (_, _) => _actions.Focus(NavigationMethod.Tab);
            Closed += (_, _) => _closed = true;
            _ = RefreshLoopAsync();
            UpdateButtons();
            Reload(select);
        }

        // ---- für Tests ----

        internal IReadOnlyList<string> PlanLines => _items.Select(i => i.Line).ToList();
        internal string Header => _header.Text ?? "";
        internal IReadOnlyList<string[]> Rows => _cells.Select(c => c.Select(t => t.Text ?? "").ToArray()).ToList();
        internal IReadOnlyList<bool> Checks => _shown?.Rows.Select(r => r.Selected).ToList() ?? [];
        internal string? ShownPlanId => _shown?.Id;
        internal int CurrentRow => CursorIndex;
        internal string Detail => _detail.Text ?? "";
        internal string PageInfo => _pageInfo.IsVisible ? _pageInfo.Text ?? "" : "";
        internal int RowsBuilt => _rowsBuilt;
        internal double ResultColumnWidth => _columns.ColumnDefinitions[3].Width.Value;
        internal string Status => _status.Text ?? "";
        internal string Notice => _notice.IsVisible ? _notice.Text ?? "" : "";
        internal Button ExecuteButton => _executeButton;
        internal Button RejectButton => _rejectButton;
        internal PickList ActionList => _actions;
        internal ListBox PlanList => _planList;
        internal ReportTable? PreviewTable => _previewPanel.IsVisible ? CurrentPreview?.Result?.Table : null;
        internal string PreviewState => _previewPanel.IsVisible ? _previewState.Text ?? "" : "";
        internal IReadOnlyList<string[]> DiffRows => _previewPanel.IsVisible ? CurrentPreview?.Diff ?? [] : [];
        internal bool Idle => _loads == 0 && !_running;
        internal bool Running => _running;
        /// <summary>Was ein Bildschirmleser je Zeile der gezeigten Seite sagt.</summary>
        internal IReadOnlyList<string> RowNames => _cells.Select(c => c[0].Parent is Control g ? AutomationProperties.GetName(g) ?? "" : "").ToList();
        /// <summary>Ausführen über den Runner (Plan, gewählte Aktionen, Fingerabdruck) – Tests ersetzen es (z. B. durch einen unerwarteten Fehler).</summary>
        internal Func<string, HashSet<int>, string, Task> ExecuteCall;
        /// <summary>Ablehnen über den Runner (läuft im Thread-Pool) – Tests ersetzen es (z. B. durch ein langsames Ablehnen).</summary>
        internal Action<string> RejectCall;

        /// <summary>Die Sperre nach dem Erscheinen eines Plans ist abgelaufen (wie <see cref="Overlay.AcceptsInput"/>).</summary>
        internal bool AcceptsInput => _pending == null && _shownAt != 0 && Stopwatch.GetElapsedTime(_shownAt) >= Overlay.PromptInputGuard;

        /// <summary>Die Plan-Zeile unter dem Cursor (-1 = keine); die Liste zeigt nur eine Seite ab <see cref="_pageStart"/>.</summary>
        int CursorIndex => _actions.SelectedIndex < 0 ? -1 : _pageStart + _actions.SelectedIndex;

        ActionRow? CursorRow => _shown != null && CursorIndex is int i && i >= 0 && i < _shown.Rows.Count ? _shown.Rows[i] : null;

        OverviewPreview? CurrentPreview => CursorRow?.Preview;

        bool CanDecide => _pending == null && _shown != null && !_finished && !_running && !_rejecting && _shown.State == PlanState.Waiting;

        // ---- Aufbau ----

        Control BuildLayout()
        {
            var help = new TextBlock
            {
                Text = KeyDisplay.Mac
                    ? L.T("↑/↓: Aktion · Leertaste: ab- oder anwählen · ⌘A: alle wählen · Eingabe: ausführen · Esc: schließen (der Plan wartet weiter)")
                    : L.T("↑/↓: Aktion · Leertaste: ab- oder anwählen · Strg+A: alle wählen · Eingabe: ausführen · Esc: schließen (der Plan wartet weiter)"),
                TextWrapping = TextWrapping.Wrap, FontSize = 12, Classes = { MutedClass }, Margin = new Thickness(0, 6, 0, 0),
            };
            DockPanel.SetDock(help, Dock.Bottom);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
            buttons.Children.Add(_executeButton);
            buttons.Children.Add(_rejectButton);
            DockPanel.SetDock(buttons, Dock.Bottom);
            DockPanel.SetDock(_status, Dock.Bottom);
            _status.Margin = new Thickness(0, 6, 0, 0);
            DockPanel.SetDock(_notice, Dock.Bottom);
            _notice.Margin = new Thickness(0, 6, 0, 0);

            var left = new DockPanel { Margin = new Thickness(0, 0, 10, 0) };
            var plansLabel = new Label { Content = L.T("_Pläne"), Target = _planList, FontWeight = FontWeight.SemiBold, Padding = new Thickness(0, 0, 0, 4) };
            DockPanel.SetDock(plansLabel, Dock.Top);
            left.Children.Add(plansLabel);
            left.Children.Add(_planList);

            Grid columns = _columns;
            columns.ColumnDefinitions = Columns(ResultNarrow);
            AddHead(columns, L.T("Art"), 1);
            AddHead(columns, L.T("Quelle → Ziel"), 2);
            AddHead(columns, L.T("Ergebnis"), 3);
            var actionsLabel = new Label { Content = L.T("A_ktionen"), Target = _actions, FontWeight = FontWeight.SemiBold, Padding = new Thickness(0, 6, 0, 0) };

            _previewPanel.Children.Add(new TextBlock { Text = L.T("Vorschau der Tabelle (aktuelle Belegdaten, nur freigegebene Mandanten)"), FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
            _previewPanel.Children.Add(_previewState);
            var table = new DockPanel();
            DockPanel.SetDock(_previewHeader, Dock.Top);
            table.Children.Add(_previewHeader);
            table.Children.Add(_previewList);
            _previewPanel.Children.Add(new ScrollViewer
            {
                Content = table, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            });
            _previewPanel.Children.Add(_diffLabel);
            _previewPanel.Children.Add(_diffPanel);

            Grid right = _right;
            right.RowDefinitions = new RowDefinitions(@"Auto,Auto,Auto,*,Auto,Auto");
            right.Children.Add(_header);
            Grid.SetRow(actionsLabel, 1);
            right.Children.Add(actionsLabel);
            Grid.SetRow(columns, 2);
            right.Children.Add(columns);
            Grid.SetRow(_actions, 3);
            right.Children.Add(_actions);
            // unter der Liste: welche Seite (bei mehr als PageSize Aktionen) und Quelle und Ziel der Aktion unter dem Cursor vollständig – auch
            // allein mit der Tastatur lesbar (die Zeilen brechen um, das Tooltip gibt es nur für die Maus)
            _pageInfo.Margin = new Thickness(10, 4, 10, 0);
            AutomationProperties.SetName(_detail, L.T("Quelle und Ziel der gewählten Aktion"));
            var below = new StackPanel();
            below.Children.Add(_pageInfo);
            below.Children.Add(_detail);
            Grid.SetRow(below, 4);
            right.Children.Add(below);
            var previewScroll = new ScrollViewer { Content = _previewPanel, MaxHeight = 330 };
            Grid.SetRow(previewScroll, 5);
            right.Children.Add(previewScroll);

            var middle = new Grid { ColumnDefinitions = new ColumnDefinitions(@"280,*") };
            middle.Children.Add(left);
            Grid.SetColumn(right, 1);
            middle.Children.Add(right);

            var root = new DockPanel { Margin = new Thickness(10) };
            root.Children.Add(help);
            root.Children.Add(buttons);
            root.Children.Add(_status);
            root.Children.Add(_notice);
            root.Children.Add(middle);
            return root;
        }

        static void AddHead(Grid g, string text, int column)
        {
            var t = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, Classes = { MutedClass } };
            Grid.SetColumn(t, column);
            g.Children.Add(t);
        }

        // ---- Lesen ----

        /// <summary>
        /// Liest Liste und gezeigten Plan neu (im Hintergrund): <paramref name="select"/> zeigt diesen Plan; ohne bleibt der gezeigte (ein
        /// entschiedener mit seinem Ergebnis) bzw. kommt der älteste. Während ein Plan läuft, nur die Liste. Wird ein anderer Plan angefordert,
        /// gilt bis zu seinem Erscheinen keine Entscheidung (Ausführen, Ablehnen, Enter) – die rechte Seite ist gedimmt; ein Neulesen dazwischen
        /// bleibt bei dem angeforderten Plan.
        /// </summary>
        internal void Reload(string? select)
        {
            if (_closed) return;
            if (select != null && !_running && (select != _shown?.Id || _finished)) BeginPending(select);
            _ = ReloadAsync(select ?? _pending);
        }

        /// <summary>Ein anderer Plan ist angefordert: keine Entscheidung mehr über den bisher gezeigten, rechte Seite gedimmt.</summary>
        void BeginPending(string id)
        {
            _pending = id;
            _shownAt = 0;
            _right.Opacity = 0.4;
            _right.IsHitTestVisible = false;
            _header.Text = L.T("Plan wird geladen …");
            UpdateButtons();
        }

        /// <summary>Der angeforderte Plan ist da (oder es gibt ihn nicht mehr): die rechte Seite gilt wieder.</summary>
        void EndPending()
        {
            _pending = null;
            _right.Opacity = 1;
            _right.IsHitTestVisible = true;
        }

        async Task ReloadAsync(string? select)
        {
            if (_closed) return;
            int version = ++_loadVersion;
            _loads++;
            // ein laufender Plan bleibt immer stehen, ein entschiedener, bis ein anderer gewählt wird
            bool keep = _running || (select == null && _finished);
            string? want = select ?? (keep ? null : _shown?.Id);
            IReadOnlyList<PlanItem> known = _items;
            try
            {
                Snapshot snap;
                try
                {
                    snap = await Task.Run(() => Load(_store, _runner, _ctx, _data, want, known));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    Trace.TraceWarning(@"PlanWindow: load " + e.GetType().Name);
                    if (!_closed && version == _loadVersion)
                    {
                        SetStatus(L.F("Die Pläne ließen sich nicht lesen: {0}", e.Message), error: true);
                        if (_pending != null)
                        {
                            // der angeforderte Plan ließ sich nicht lesen: der bisherige gilt nicht mehr als gezeigt
                            EndPending();
                            ShowPlan(null, finished: false);
                        }
                    }
                    return;
                }
                // nur das neueste Lesen zählt: ein älteres ersetzt nie ein neueres
                if (_closed || version != _loadVersion) return;
                if (_pending != null && !keep) EndPending();
                ApplyList(snap.Waiting, keep ? _shown?.Id : snap.Plan?.Id);
                if (snap.Expired.Count > 0)
                {
                    _notice.Text = string.Join("\n", snap.Expired);
                    _notice.IsVisible = true;
                }
                if (keep || _running) return;
                ShowPlan(snap.Plan, finished: false);
            }
            finally
            {
                _loads--;
                UpdateButtons();
            }
        }

        void ApplyList(IReadOnlyList<PlanItem> items, string? selected)
        {
            bool sameLines = items.Select(i => i.Line).SequenceEqual(_items.Select(i => i.Line)) && _planList.ItemsSource != null;
            // neue Zeilen ersetzen die Einträge samt dem, der den Fokus hatte: danach den Fokus wieder in die Liste
            bool hadFocus = !sameLines && _planList.IsKeyboardFocusWithin;
            _items = items;
            _updatingList = true;
            try
            {
                // unverändert: die Einträge bleiben (der Fokus bleibt in der Liste)
                if (!sameLines) _planList.ItemsSource = items.Select(i => i.Line).ToList();
                int at = items.ToList().FindIndex(i => i.Id == selected);
                _planList.SelectedIndex = at;
            }
            finally
            {
                _updatingList = false;
            }
            if (hadFocus) FocusPlanList();
        }

        /// <summary>Den Fokus auf den gewählten Eintrag der Planliste (sobald er angelegt ist), sonst auf die Liste selbst.</summary>
        void FocusPlanList()
        {
            // ohne Navigationsart: das Fokussieren ändert die Auswahl nicht (kein anderer Plan wird gezeigt)
            _planList.Focus();
            Dispatcher.UIThread.Post(() =>
            {
                if (_closed) return;
                int i = _planList.SelectedIndex;
                if (i >= 0 && _planList.ContainerFromIndex(i) is Control item) item.Focus();
                else if (!_planList.IsKeyboardFocusWithin) _planList.Focus();
            }, DispatcherPriority.Loaded);
        }

        /// <summary>Ein anderer Plan in der Liste gewählt (Pfeiltasten, Klick): ihn zeigen – nicht während einer läuft.</summary>
        void OnPlanChosen()
        {
            if (_updatingList || _running || _closed) return;
            int i = _planList.SelectedIndex;
            if (i < 0 || i >= _items.Count) return;
            string id = _items[i].Id;
            if (id == _shown?.Id && !_finished) return;
            Reload(id);
        }

        /// <summary>
        /// Zeigt <paramref name="plan"/>: ein anderer Plan oder ein geänderter Stand (anderer Fingerabdruck) beginnt neu mit der Sperre nach dem
        /// Erscheinen; derselbe behält die Häkchen. Derselbe Plan mit demselben Fingerabdruck (das Neulesen alle 30 s, ein neuer Plan eines
        /// anderen Programms) baut keine Zeile neu: nur Häkchen und Ergebnis werden übernommen, Cursor und Fokus bleiben.
        /// </summary>
        void ShowPlan(Shown? plan, bool finished)
        {
            Shown? old = _shown;
            bool same = plan != null && old != null && plan.Id == old.Id && plan.Fingerprint == old.Fingerprint && !_finished;
            if (same)
                foreach (ActionRow r in plan!.Rows)
                    r.Selected = old!.Rows[r.Index].Selected;
            else if (plan != null && old != null && plan.Id == old.Id && plan.Fingerprint != old.Fingerprint && !_finished)
                SetStatus(L.T("Der Plan hat sich geändert – bitte erneut prüfen."), error: true);
            _shown = plan;
            _finished = finished;
            // neu erschienen (auch nach einer Anforderung, die beim selben Plan endet): die Sperre beginnt neu
            if (!same || _shownAt == 0) _shownAt = plan != null && !finished ? Stopwatch.GetTimestamp() : 0;
            if (same && _cells.Count > 0)
            {
                RefreshCells();
                if (CurrentPreview != null) ShowPreview();   // die Belegdaten der Vorschau können sich geändert haben
                return;
            }
            Render(0);
        }

        // ---- Zeilen ----

        /// <summary>Kopf und die Seite mit der Plan-Zeile <paramref name="select"/> neu aufbauen (Cursor auf ihr).</summary>
        void Render(int select)
        {
            if (_shown is not { } p)
            {
                _header.Text = _items.Count == 0 ? L.T("Keine Pläne warten auf Bestätigung.") : L.T("Kein Plan gewählt.");
                _cells.Clear();
                _pageStart = 0;
                _actions.SetRows([], 0);
                _pageInfo.IsVisible = false;
                ApplyResultWidth();
                CursorMoved();
                UpdateButtons();
                return;
            }
            string head = L.F("von {0} · {1} · {2} Aktionen", p.Client, Time(p.CreatedUtc), p.Rows.Count);
            if (_finished || p.State != PlanState.Waiting)
                head += @" · " + (p.State switch
                {
                    PlanState.Done => L.T("ausgeführt"),
                    PlanState.Partial => L.T("teilweise ausgeführt"),
                    PlanState.Rejected => L.T("abgelehnt"),
                    PlanState.Expired => L.T("abgelaufen"),
                    PlanState.Running => L.T("läuft …"),
                    _ => "",
                });
            _header.Text = head;
            ApplyResultWidth();
            BuildPage(Math.Max(0, Math.Min(select, p.Rows.Count - 1)));
            UpdateButtons();
        }

        /// <summary>
        /// Baut die Seite (höchstens <see cref="PageSize"/> Zeilen), auf der die Plan-Zeile <paramref name="cursor"/> liegt, und setzt den Cursor
        /// darauf. So entstehen auch bei 10.000 Aktionen nie mehr als eine Seite Steuerelemente auf dem UI-Thread.
        /// </summary>
        void BuildPage(int cursor)
        {
            _cells.Clear();
            var content = new List<(Control, bool)>();
            if (_shown is not { } p || p.Rows.Count == 0)
            {
                _pageStart = 0;
                _actions.SetRows(content, 0);
                _pageInfo.IsVisible = false;
                CursorMoved();
                return;
            }
            _pageStart = cursor / PageSize * PageSize;
            int end = Math.Min(p.Rows.Count, _pageStart + PageSize);
            for (int i = _pageStart; i < end; i++)
            {
                ActionRow r = p.Rows[i];
                int index = r.Index;
                var grid = new Grid { ColumnDefinitions = Columns(ResultWidth) };
                TextBlock[] cells =
                [
                    Cell(r.Selected ? Checked : Unchecked, 0),
                    Cell(r.Art, 1),
                    Cell(r.What, 2, wrap: true),
                    Cell(StateText(r, _running), 3),
                ];
                foreach (TextBlock c in cells) grid.Children.Add(c);
                cells[0].PointerPressed += (_, _) => Dispatcher.UIThread.Post(() =>
                {
                    if (!_closed && AcceptsInput && CursorIndex == index) Toggle();
                });
                _cells.Add(cells);
                Style(r, cells);
                AutomationProperties.SetName(grid, RowName(r, cells));
                content.Add((grid, true));
            }
            _rowsBuilt += end - _pageStart;
            _actions.SetRows(content, cursor - _pageStart);
            _pageInfo.IsVisible = p.Rows.Count > PageSize;
            if (_pageInfo.IsVisible)
                _pageInfo.Text = KeyDisplay.Mac
                    ? L.F("Aktionen {0} bis {1} von {2} – ↑/↓, ⇞/⇟, ↖ und ↘ blättern weiter.", _pageStart + 1, end, p.Rows.Count)
                    : L.F("Aktionen {0} bis {1} von {2} – ↑/↓, Bild↑/↓, Pos1 und Ende blättern weiter.", _pageStart + 1, end, p.Rows.Count);
            CursorMoved();
        }

        /// <summary>Den Cursor auf die Plan-Zeile <paramref name="row"/> (begrenzt); liegt sie auf einer anderen Seite, wird diese gebaut.</summary>
        void SetCursor(int row)
        {
            if (_shown is not { } p || p.Rows.Count == 0) return;
            row = Math.Clamp(row, 0, p.Rows.Count - 1);
            if (row < _pageStart || row >= _pageStart + _cells.Count) BuildPage(row);
            else
            {
                _actions.Select(row - _pageStart);
                CursorMoved();
            }
        }

        /// <summary>Der Cursor steht auf einer anderen Aktion: Quelle und Ziel vollständig darunter, die Vorschau dazu.</summary>
        void CursorMoved()
        {
            ActionRow? r = CursorRow;
            _detail.Text = r == null ? ""
                : r.Target is { Length: > 0 } target ? L.F("Quelle: {0}", r.Source) + "\n" + L.F("Ziel: {0}", target)
                : L.F("Quelle: {0}", r.Source);
            _detail.IsVisible = r != null;
            ShowPreview();
        }

        static ColumnDefinitions Columns(double result) => new(@"28,160,*," + result.ToString(System.Globalization.CultureInfo.InvariantCulture));

        /// <summary>Solange der Plan wartet, ist „Ergebnis“ leer: schmal; während und nach dem Ausführen breit.</summary>
        double ResultWidth => _running || _finished || (_shown != null && _shown.State != PlanState.Waiting) ? ResultWide : ResultNarrow;

        /// <summary>Die Breite von „Ergebnis“ in Kopf und Zeilen der Seite anpassen (höchstens eine Seite).</summary>
        void ApplyResultWidth()
        {
            var width = new GridLength(ResultWidth);
            if (_columns.ColumnDefinitions.Count > 3 && _columns.ColumnDefinitions[3].Width == width) return;
            if (_columns.ColumnDefinitions.Count > 3) _columns.ColumnDefinitions[3].Width = width;
            foreach (TextBlock[] c in _cells)
                if (c[0].Parent is Grid g && g.ColumnDefinitions.Count > 3) g.ColumnDefinitions[3].Width = width;
        }

        static TextBlock Cell(string text, int column, bool wrap = false)
        {
            var t = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            if (wrap) t.TextWrapping = TextWrapping.Wrap;   // „Quelle → Ziel“ ganz: das ist, was bestätigt wird
            else
            {
                t.TextTrimming = TextTrimming.CharacterEllipsis;
                ToolTip.SetTip(t, text.Length > 30 ? text : null);
            }
            Grid.SetColumn(t, column);
            return t;
        }

        /// <summary>Was ein Bildschirmleser für eine Zeile sagt: angehakt oder nicht, dann Art, „Quelle → Ziel“ und Ergebnis.</summary>
        static string RowName(ActionRow r, TextBlock[] cells)
            => string.Join(@", ", new[] { r.Selected ? L.T("angehakt") : L.T("nicht angehakt") }
                .Concat(cells.Skip(1).Select(c => c.Text ?? "")).Where(t => t.Length > 0));

        static void Style(ActionRow r, TextBlock[] cells)
        {
            bool muted = !r.Selected || r.Outcome == ActionOutcome.Deselected;
            foreach (TextBlock c in cells) c.Classes.Set(MutedClass, muted);
            cells[3].Classes.Set(ErrorClass, r.Outcome is ActionOutcome.Failed or ActionOutcome.Skipped);
        }

        /// <summary>Häkchen und Ergebnis der Zeilen der Seite neu (ohne die Liste neu aufzubauen).</summary>
        void RefreshCells()
        {
            if (_shown is not { } p) return;
            ApplyResultWidth();
            for (int i = 0; _pageStart + i < p.Rows.Count && i < _cells.Count; i++)
            {
                ActionRow r = p.Rows[_pageStart + i];
                TextBlock[] c = _cells[i];
                c[0].Text = r.Selected ? Checked : Unchecked;
                string state = StateText(r, _running);
                c[3].Text = state;
                ToolTip.SetTip(c[3], state.Length > 30 ? state : null);
                Style(r, c);
                if (c[0].Parent is Control row) AutomationProperties.SetName(row, RowName(r, c));
            }
            UpdateButtons();
        }

        /// <summary>Vorschau und „Was sich ändert“ für die Aktion unter dem Cursor (nur eigene Übersichten).</summary>
        void ShowPreview()
        {
            OverviewPreview? pv = CurrentPreview;
            _previewPanel.IsVisible = pv != null;
            if (pv == null)
            {
                OverviewWindow.RenderTable(null, _previewHeader, _previewList);
                return;
            }
            OverviewWindow.RenderTable(pv.Result?.Table, _previewHeader, _previewList);
            _previewState.Text = pv.Result is { } r
                ? L.F("{0} Zeilen – gerechnet aus den aktuellen Belegdaten der freigegebenen Mandanten.", r.Table.Rows.Count)
                  + (r.Problems.Count > 0 ? "\n⚠ " + string.Join("\n⚠ ", r.Problems) : "")
                : pv.Missing ?? "";
            _diffPanel.Children.Clear();
            _diffLabel.IsVisible = pv.Diff.Count > 0;
            foreach (string[] d in pv.Diff)
            {
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions(@"150,*,*"), ColumnSpacing = 8 };
                for (int i = 0; i < 3; i++)
                {
                    var t = new TextBlock { Text = i == 1 ? L.F("vorher: {0}", d[1]) : i == 2 ? L.F("nachher: {0}", d[2]) : d[0], TextWrapping = TextWrapping.Wrap };
                    if (i == 0) t.FontWeight = FontWeight.SemiBold;
                    Grid.SetColumn(t, i);
                    g.Children.Add(t);
                }
                AutomationProperties.SetName(g, L.F("{0}: vorher {1}, nachher {2}", d[0], d[1], d[2]));
                _diffPanel.Children.Add(g);
            }
        }

        void UpdateButtons()
        {
            int chosen = _shown?.Rows.Count(r => r.Selected) ?? 0;
            _executeButton.Content = L.F("_Ausführen ({0})", chosen);
            string? why = _running ? L.T("Der Plan wird ausgeführt …")
                : _shown == null ? L.T("Kein Plan gewählt.")
                : !CanDecide ? L.T("Der Plan wartet nicht mehr auf Bestätigung.")
                : chosen == 0 ? L.T("Keine Aktion gewählt.")
                : null;
            _executeButton.IsEnabled = why == null;
            ToolTip.SetTip(_executeButton, why);
            _rejectButton.IsEnabled = CanDecide;
        }

        void SetStatus(string text, bool error)
        {
            _status.Text = text;
            _status.Classes.Set(ErrorClass, error);
        }

        // ---- Tasten ----

        void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Handled) return;
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
            {
                e.Handled = true;
                Close();   // ohne Entscheidung: der Plan wartet weiter
                return;
            }
            if (e.Key == Key.A && e.KeyModifiers == (KeyDisplay.Mac ? KeyModifiers.Meta : KeyModifiers.Control))
            {
                e.Handled = true;
                SelectAll();
                return;
            }
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
            {
                // Enter auf einem anderen Knopf (Ablehnen) gehört dem Knopf – aber erst nach der Sperre
                if (!AcceptsInput) e.Handled = true;
                else if (e.Source is Button b && b != _executeButton) return;
                else
                {
                    e.Handled = true;
                    TryExecute();
                }
            }
        }

        void OnActionsKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
            int last = (_shown?.Rows.Count ?? 0) - 1;
            switch (e.Key)
            {
                // in Plan-Zeilen gezählt, über die Seiten hinweg
                case Key.Down: SetCursor(CursorIndex + 1); break;
                case Key.Up: SetCursor(CursorIndex - 1); break;
                case Key.PageDown: SetCursor(CursorIndex + _actions.RowsPerPage); break;
                case Key.PageUp: SetCursor(CursorIndex - _actions.RowsPerPage); break;
                case Key.Home: SetCursor(0); break;
                case Key.End: SetCursor(last); break;
                case Key.Space: Toggle(); break;
                default: return;
            }
            e.Handled = true;
        }

        /// <summary>Leertaste: die Aktion unter dem Cursor ab- bzw. wieder anwählen (nur solange der Plan wartet).</summary>
        void Toggle()
        {
            if (!CanDecide || CursorRow is not { } r) return;
            r.Selected = !r.Selected;
            RefreshCells();
        }

        /// <summary>Strg+A: alle Aktionen wählen.</summary>
        void SelectAll()
        {
            if (!CanDecide || _shown == null) return;
            foreach (ActionRow r in _shown.Rows) r.Selected = true;
            RefreshCells();
        }

        // ---- Entscheiden ----

        /// <summary>„Ausführen“: die angehakten Aktionen des gezeigten Plans – genau so, wie er gezeigt wurde (Fingerabdruck).</summary>
        void TryExecute()
        {
            if (!AcceptsInput || !CanDecide || _shown is not { } p) return;
            var selected = p.Rows.Where(r => r.Selected).Select(r => r.Index).ToHashSet();
            if (selected.Count == 0)
            {
                SetStatus(L.T("Keine Aktion gewählt."), error: false);
                return;
            }
            _ = ExecuteAsync(p, selected);
        }

        async Task ExecuteAsync(Shown p, HashSet<int> selected)
        {
            _running = true;
            SetStatus(L.T("Der Plan wird ausgeführt …"), error: false);
            RefreshCells();
            _ = ProgressLoopAsync();
            Exception? error = null;
            try
            {
                await ExecuteCall(p.Id, selected, p.Fingerprint);
            }
            catch (InvalidOperationException e)
            {
                error = e;   // nicht mehr wartend oder seit der Anzeige geändert: nichts ausgeführt
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                error = e;
            }
            catch (Exception e)
            {
                // bewusst jede weitere Ausnahme: sonst bliebe „Der Plan wird ausgeführt …“ stehen und die Liste würde nicht neu gelesen
                Trace.TraceError(@"PlanWindow: execute " + e.GetType().Name);
                error = e;
            }
            finally
            {
                _running = false;
            }
            if (_closed) return;
            if (error != null)
            {
                SetStatus(error.Message, error: true);
                RefreshCells();
                Reload(p.Id);
                return;
            }
            await ShowResultAsync(p.Id);
        }

        /// <summary>Solange ein Plan läuft: alle <see cref="ProgressInterval"/> den Fortschritt zeigen (UI-Thread, nur Speicher).</summary>
        async Task ProgressLoopAsync()
        {
            while (_running && !_closed)
            {
                await Task.Delay(ProgressInterval);
                ShowProgress();
            }
        }

        /// <summary>Alle <see cref="RefreshInterval"/> neu lesen (Ablauf), bis das Fenster schließt.</summary>
        async Task RefreshLoopAsync()
        {
            while (!_closed)
            {
                await Task.Delay(RefreshInterval);
                if (!_closed && _loads == 0 && !_running) Reload(null);
            }
        }

        /// <summary>Den Fortschritt des laufenden Plans in die Zeilen (nur Speicher).</summary>
        void ShowProgress()
        {
            if (!_running || _shown is not { } p || _runner.Progress(p.Id) is not { } states) return;
            for (int i = 0; i < states.Count && i < p.Rows.Count; i++)
            {
                p.Rows[i].Outcome = states[i].Outcome;
                p.Rows[i].Reason = states[i].Reason;
            }
            int done = states.Count(s => s.Outcome is not ActionOutcome.Pending and not ActionOutcome.Deselected);
            SetStatus(L.F("Der Plan wird ausgeführt … {0} von {1} Aktionen erledigt", done, p.Rows.Count(r => r.Selected)), error: false);
            RefreshCells();
        }

        /// <summary>Nach dem Ausführen: Ergebnis je Aktion aus der Plan-Datei (Hintergrund), Zusammenfassung, Liste neu.</summary>
        async Task ShowResultAsync(string id)
        {
            _loads++;
            try
            {
                Plan? done = null;
                try
                {
                    done = await Task.Run(() => _store.Get(id));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Trace.TraceWarning(@"PlanWindow: result " + e.GetType().Name);
                }
                if (_closed || _shown is not { } p || p.Id != id) return;
                if (done != null)
                {
                    p.State = done.State;
                    for (int i = 0; i < done.Actions.Count && i < p.Rows.Count; i++)
                    {
                        p.Rows[i].Selected = done.Actions[i].Selected;
                        p.Rows[i].Outcome = done.Actions[i].Outcome;
                        p.Rows[i].Reason = done.Actions[i].Reason;
                    }
                }
                _finished = true;
                _shownAt = 0;
                int ok = p.Rows.Count(r => r.Outcome == ActionOutcome.Done), skipped = p.Rows.Count(r => r.Outcome == ActionOutcome.Skipped),
                    failed = p.Rows.Count(r => r.Outcome == ActionOutcome.Failed);
                SetStatus(L.F("Fertig: {0} ausgeführt, {1} übersprungen, {2} fehlgeschlagen.", ok, skipped, failed), error: skipped + failed > 0);
                Render(CursorIndex);
            }
            finally
            {
                _loads--;
                UpdateButtons();
            }
            Reload(null);
        }

        /// <summary>„Ablehnen“: nichts wird geändert; danach der nächste wartende Plan.</summary>
        void TryReject()
        {
            if (!AcceptsInput || !CanDecide || _shown is not { } p) return;
            _ = RejectAsync(p);
        }

        async Task RejectAsync(Shown p)
        {
            _loads++;
            _rejecting = true;   // bis es fertig ist: weder Ausführen (Enter) noch ein zweites Ablehnen
            UpdateButtons();
            string? error = null;
            try
            {
                await Task.Run(() => RejectCall(p.Id));
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                error = e.Message;
            }
            catch (Exception e)
            {
                // bewusst jede weitere Ausnahme, wie beim Ausführen: sonst blieben beide Knöpfe ohne Meldung gesperrt bis zum nächsten Neulesen
                Trace.TraceError(@"PlanWindow: reject " + e.GetType().Name);
                error = e.Message;
            }
            finally
            {
                _loads--;
                _rejecting = false;
            }
            if (_closed) return;
            if (error != null) SetStatus(error, error: true);
            else SetStatus(L.F("Plan von {0} abgelehnt – nichts geändert.", p.Client), error: false);
            _finished = false;
            _shown = null;
            Reload(null);
        }
    }
}
