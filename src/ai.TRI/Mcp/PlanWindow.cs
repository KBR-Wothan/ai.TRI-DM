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
    /// <see cref="RefreshInterval"/>, bei jedem neuen Plan und nach jeder Entscheidung). Dateien und Belegdaten nur im Hintergrund.
    /// </summary>
    public sealed partial class PlanWindow : Window
    {
        /// <summary>So oft wird die Liste neu gelesen (Ablauf nach 24 h).</summary>
        internal static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30);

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
        readonly List<TextBlock[]> _cells = [];
        readonly Grid _right = new();   // rechte Seite: Kopf, Aktionen, Vorschau (gedimmt, solange ein anderer Plan geladen wird)
        string? _pending;              // angeforderter Plan, der noch nicht gezeigt ist: bis dahin keine Entscheidung
        IReadOnlyList<PlanItem> _items = [];
        Shown? _shown;
        bool _finished;       // der gezeigte Plan ist entschieden (Ergebnis steht in den Zeilen)
        bool _running;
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
            _actions.RowClicked += _ => ShowPreview();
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
        internal int CurrentRow => _actions.SelectedIndex;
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

        /// <summary>Die Sperre nach dem Erscheinen eines Plans ist abgelaufen (wie <see cref="Overlay.AcceptsInput"/>).</summary>
        internal bool AcceptsInput => _pending == null && _shownAt != 0 && Stopwatch.GetElapsedTime(_shownAt) >= Overlay.PromptInputGuard;

        OverviewPreview? CurrentPreview => _shown != null && _actions.SelectedIndex is int i && i >= 0 && i < _shown.Rows.Count ? _shown.Rows[i].Preview : null;

        bool CanDecide => _pending == null && _shown != null && !_finished && !_running && _shown.State == PlanState.Waiting;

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

            var columns = new Grid { ColumnDefinitions = new ColumnDefinitions(@"28,190,*,260"), Margin = new Thickness(10, 6, 10, 0) };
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
            right.RowDefinitions = new RowDefinitions(@"Auto,Auto,Auto,*,Auto");
            right.Children.Add(_header);
            Grid.SetRow(actionsLabel, 1);
            right.Children.Add(actionsLabel);
            Grid.SetRow(columns, 2);
            right.Children.Add(columns);
            Grid.SetRow(_actions, 3);
            right.Children.Add(_actions);
            var previewScroll = new ScrollViewer { Content = _previewPanel, MaxHeight = 330 };
            Grid.SetRow(previewScroll, 4);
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
        /// Erscheinen; derselbe behält die Häkchen.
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
            int row = same ? _actions.SelectedIndex : 0;
            Render(row);
        }

        // ---- Zeilen ----

        void Render(int select)
        {
            _cells.Clear();
            var content = new List<(Control, bool)>();
            if (_shown is not { } p)
            {
                _header.Text = _items.Count == 0 ? L.T("Keine Pläne warten auf Bestätigung.") : L.T("Kein Plan gewählt.");
                _actions.SetRows(content, 0);
                ShowPreview();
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
            foreach (ActionRow r in p.Rows)
            {
                ActionRow row = r;
                var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(@"28,190,*,260") };
                TextBlock[] cells =
                [
                    Cell(r.Selected ? Checked : Unchecked, 0),
                    Cell(r.Art, 1),
                    Cell(r.What, 2),
                    Cell(StateText(r, _running), 3),
                ];
                foreach (TextBlock c in cells) grid.Children.Add(c);
                cells[0].PointerPressed += (_, _) => Dispatcher.UIThread.Post(() =>
                {
                    if (!_closed && AcceptsInput && _actions.SelectedIndex == row.Index) Toggle();
                });
                _cells.Add(cells);
                Style(r, cells);
                AutomationProperties.SetName(grid, string.Join(@", ", cells.Skip(1).Select(c => c.Text).Where(t => !string.IsNullOrEmpty(t))));
                content.Add((grid, true));
            }
            _actions.SetRows(content, Math.Max(0, Math.Min(select, p.Rows.Count - 1)));
            ShowPreview();
            UpdateButtons();
        }

        static TextBlock Cell(string text, int column)
        {
            var t = new TextBlock
            {
                Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
            };
            ToolTip.SetTip(t, text.Length > 30 ? text : null);
            Grid.SetColumn(t, column);
            return t;
        }

        static void Style(ActionRow r, TextBlock[] cells)
        {
            bool muted = !r.Selected || r.Outcome == ActionOutcome.Deselected;
            foreach (TextBlock c in cells) c.Classes.Set(MutedClass, muted);
            cells[3].Classes.Set(ErrorClass, r.Outcome is ActionOutcome.Failed or ActionOutcome.Skipped);
        }

        /// <summary>Häkchen und Ergebnis aller Zeilen neu (ohne die Liste neu aufzubauen).</summary>
        void RefreshCells()
        {
            if (_shown is not { } p) return;
            for (int i = 0; i < p.Rows.Count && i < _cells.Count; i++)
            {
                ActionRow r = p.Rows[i];
                TextBlock[] c = _cells[i];
                c[0].Text = r.Selected ? Checked : Unchecked;
                string state = StateText(r, _running);
                c[3].Text = state;
                ToolTip.SetTip(c[3], state.Length > 30 ? state : null);
                Style(r, c);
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
            switch (e.Key)
            {
                case Key.Down: _actions.Move(1); break;
                case Key.Up: _actions.Move(-1); break;
                case Key.PageDown: _actions.Page(1); break;
                case Key.PageUp: _actions.Page(-1); break;
                case Key.Home: _actions.Select(0); break;
                case Key.End: _actions.Select(_actions.Count - 1); break;
                case Key.Space: Toggle(); break;
                default: return;
            }
            e.Handled = true;
            if (e.Key != Key.Space) ShowPreview();
        }

        /// <summary>Leertaste: die Aktion unter dem Cursor ab- bzw. wieder anwählen (nur solange der Plan wartet).</summary>
        void Toggle()
        {
            if (!CanDecide || _shown == null || _actions.SelectedIndex is not (>= 0 and var i) || i >= _shown.Rows.Count) return;
            _shown.Rows[i].Selected = !_shown.Rows[i].Selected;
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
                await _runner.ExecuteAsync(p.Id, selected, CancellationToken.None, p.Fingerprint);
            }
            catch (InvalidOperationException e)
            {
                error = e;   // nicht mehr wartend oder seit der Anzeige geändert: nichts ausgeführt
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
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
                Render(_actions.SelectedIndex);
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
            string? error = null;
            try
            {
                await Task.Run(() => _runner.Reject(p.Id));
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                error = e.Message;
            }
            finally
            {
                _loads--;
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
