using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Aitri.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace Aitri.Reports
{
    /// <summary>
    /// Übersichten aus den Belegdaten (Konzept „Daten aus Belegen“, Stufe C): Rechnungen (Liste und je Jahr nach Absender, Kostenstelle,
    /// Objekt, Kategorie), Fixkosten, Zähler, Ablesungen, Verbrauch und Arbeitspreis je Jahr – gefiltert nach Mandant und (bei Rechnungen)
    /// Zahlungsstand. Jede Zeile mit Beleg öffnet ihn (F3 oder Doppelklick). Export als CSV für Excel; Einlesen der Zähler- und der
    /// Fixkostenliste (.xlsx/.csv). Gerechnet wird im Hintergrund (<see cref="Overviews"/>); F5 rechnet neu, Esc schließt.
    /// <para>
    /// Stand 5 (Konzept 5.5): unter den eingebauten die Gruppe „Eigene Übersichten“ (Kopfeintrag nicht wählbar; nicht lesbare Dateien als
    /// „{0} (nicht lesbar)“ mit Fehlertext, löschbar) mit denselben Möglichkeiten (Mandant, F3, CSV). Probleme einer eigenen Übersicht stehen
    /// oben über der Tabelle mit „Bearbeiten“. Neu (Strg+N), Bearbeiten (F4; Mac Cmd+E) im <see cref="OverviewEditorWindow"/>, Kopieren
    /// (Strg+D; eingebaute nur, wenn <see cref="OverviewTemplates.CanCopy"/>), Umbenennen (F2; Mac Cmd+R), Löschen (Entf; Mac Cmd+Rück, mit
    /// Rückfrage, in den Papierkorb) und Rückgängig (Strg+Z; Mac Cmd+Z) über den Verlauf von <see cref="OverviewStore"/>. Alle
    /// Speicherzugriffe und das Rechnen eigener Übersichten laufen im Hintergrund.
    /// </para>
    /// </summary>
    public sealed class OverviewWindow : Window
    {
        /// <summary>Ein Eintrag der Auswahl: eingebaute Übersicht, Kopf der Gruppe, Platzhalter (keine eigenen) oder eigene Übersicht.</summary>
        sealed record Entry(OverviewKind? Builtin, StoredOverview? Custom, bool Selectable);

        readonly ITasksWindowHost _host;
        readonly ComboBox _kindBox = new() { MinWidth = 280 };
        readonly ComboBox _clientBox = new() { MinWidth = 150 };
        readonly ComboBox _stateBox = new() { MinWidth = 120 };
        readonly Grid _header = new();
        readonly ListBox _list = new();
        readonly TextBlock _notes = new() { TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
        readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 18 };
        readonly TextBlock _problems = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Classes = { @"warning" } };
        readonly DockPanel _problemsPanel = new() { IsVisible = false, Margin = new Thickness(0, 0, 0, 8) };
        readonly Button _problemsEditButton = new() { Content = L.T("_Bearbeiten"), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        readonly Button _viewButton = new() { Content = L.T("Beleg an_sehen (F3)") };
        readonly Button _exportButton = new() { Content = L.T("_CSV exportieren …") };
        readonly Button _metersButton = new() { Content = L.T("_Zählerliste einlesen …") };
        readonly Button _costsButton = new() { Content = L.T("_Fixkostenliste einlesen …") };
        readonly Button _newButton = new() { Content = L.T("_Neu …") };
        readonly Button _editButton = new() { Content = L.T("_Bearbeiten …") };
        readonly Button _copyButton = new() { Content = L.T("_Kopieren …") };
        readonly Button _renameButton = new() { Content = L.T("_Umbenennen …") };
        readonly Button _deleteButton = new() { Content = L.T("_Löschen") };
        readonly Button _undoButton = new() { IsVisible = false };
        readonly List<Entry> _entries = [];
        Overviews.Data? _data;
        ReportTable? _table;
        IReadOnlyList<StoredOverview> _customs = [];
        OverviewChange? _undoable;
        OverviewEditorWindow? _editor;
        bool _updating;
        int _busy, _lastIndex, _buildGen;

        public OverviewWindow(ITasksWindowHost host)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            Title = L.T("Übersichten");
            Width = 1200;
            Height = 700;
            MinWidth = 640;
            MinHeight = 360;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (Application.Current?.TryFindResource(@"AitriWindowBackground", out object? bg) == true && bg is IBrush b) Background = b;

            FillKinds(null);
            foreach (string s in new[] { L.T("Alle"), L.T("offen"), L.T("bezahlt"), L.T("unbekannt") }) _stateBox.Items.Add(s);
            _stateBox.SelectedIndex = 0;
            AutomationProperties.SetName(_kindBox, L.T("Übersicht"));
            AutomationProperties.SetName(_clientBox, L.T("Mandant"));
            AutomationProperties.SetName(_stateBox, L.T("Zahlungsstand"));
            AutomationProperties.SetName(_list, L.T("Tabelle der Übersicht"));
            AutomationProperties.SetName(_problems, L.T("Probleme der eigenen Übersicht"));
            _kindBox.SelectionChanged += (_, _) => OnKindChanged();
            _clientBox.SelectionChanged += (_, _) => { if (!_updating) ShowSelection(); };
            _stateBox.SelectionChanged += (_, _) => { if (!_updating) ShowSelection(); };
            _list.SelectionChanged += (_, _) => UpdateButtons();
            _list.DoubleTapped += (_, _) => Run(ViewAsync);
            _viewButton.Click += (_, _) => Run(ViewAsync);
            _exportButton.Click += (_, _) => Run(ExportAsync);
            _metersButton.Click += (_, _) => Run(() => ImportAsync(meters: true));
            _costsButton.Click += (_, _) => Run(() => ImportAsync(meters: false));
            _newButton.Click += (_, _) => Run(NewAsync);
            _editButton.Click += (_, _) => Run(EditAsync);
            _problemsEditButton.Click += (_, _) => Run(EditAsync);
            _copyButton.Click += (_, _) => Run(CopyAsync);
            _renameButton.Click += (_, _) => Run(RenameAsync);
            _deleteButton.Click += (_, _) => Run(DeleteAsync);
            _undoButton.Click += (_, _) => Run(UndoAsync);

            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
            head.Children.Add(new Label { Content = L.T("_Übersicht"), Target = _kindBox, VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(_kindBox);
            head.Children.Add(new Label { Content = L.T("_Mandant"), Target = _clientBox, VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(_clientBox);
            head.Children.Add(new Label { Content = L.T("Zahlungs_stand"), Target = _stateBox, VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(_stateBox);
            DockPanel.SetDock(head, Dock.Top);

            // Probleme einer eigenen Übersicht: oben über der Tabelle, mit „Bearbeiten“
            DockPanel.SetDock(_problemsEditButton, Dock.Right);
            _problemsPanel.Children.Add(_problemsEditButton);
            _problemsPanel.Children.Add(_problems);
            DockPanel.SetDock(_problemsPanel, Dock.Top);

            var hint = new TextBlock { Text = HintText(), TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 6, 0, 0), Classes = { "muted" } };
            DockPanel.SetDock(hint, Dock.Bottom);
            _status.Margin = new Thickness(0, 6, 0, 0);
            DockPanel.SetDock(_status, Dock.Bottom);
            var custom = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
            custom.Children.Add(new TextBlock { Text = L.T("Eigene Übersichten:"), VerticalAlignment = VerticalAlignment.Center });
            foreach (Button x in new[] { _newButton, _editButton, _copyButton, _renameButton, _deleteButton, _undoButton }) custom.Children.Add(x);
            DockPanel.SetDock(custom, Dock.Bottom);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
            buttons.Children.Add(_viewButton);
            buttons.Children.Add(_exportButton);
            buttons.Children.Add(_metersButton);
            buttons.Children.Add(_costsButton);
            DockPanel.SetDock(buttons, Dock.Bottom);
            _notes.Margin = new Thickness(0, 6, 0, 0);
            DockPanel.SetDock(_notes, Dock.Bottom);

            var table = new DockPanel();
            DockPanel.SetDock(_header, Dock.Top);
            _header.Margin = new Thickness(12, 0, 0, 4);
            table.Children.Add(_header);
            table.Children.Add(_list);
            var scroll = new ScrollViewer
            {
                Content = table, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };

            var root = new DockPanel { Margin = new Thickness(10) };
            root.Children.Add(head);
            root.Children.Add(_problemsPanel);
            root.Children.Add(hint);
            root.Children.Add(_status);
            root.Children.Add(custom);
            root.Children.Add(buttons);
            root.Children.Add(_notes);
            root.Children.Add(scroll);
            Content = root;

            AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
            Opened += (_, _) => _kindBox.Focus(NavigationMethod.Tab);
            UpdateButtons();
            _ = ReloadAsync();
        }

        // ---- für Tests ----

        internal ReportTable? Table => _table;
        internal bool Idle => _busy == 0 && Ready;
        internal bool Ready { get; private set; }
        internal string Status => _status.Text ?? "";
        internal ListBox List => _list;
        internal void SetKind(OverviewKind k) => _kindBox.SelectedIndex = _entries.FindIndex(e => e.Builtin == k);
        internal Func<bool, Task<string?>>? PickFile { get; set; }   // Tests: statt des Dateidialogs (save → Pfad)
        /// <summary>Die Texte der Auswahl in ihrer Reihenfolge (eingebaute, Kopf „Eigene Übersichten“, eigene).</summary>
        internal IReadOnlyList<string> KindTexts => [.. _kindBox.Items.OfType<ComboBoxItem>().Select(i => i.Content as string ?? "")];
        internal ComboBox KindBox => _kindBox;
        internal ComboBox ClientBox => _clientBox;
        /// <summary>Wählt die eigene Übersicht mit diesem Namen (bzw. Anzeigetext bei nicht lesbaren).</summary>
        internal void SelectCustom(string label) => _kindBox.SelectedIndex = _entries.FindIndex(e => e.Custom != null && LabelOf(e.Custom) == label);
        internal string? CurrentCustomName => Current?.Custom?.Def?.Name;
        internal bool ProblemsShown => _problemsPanel.IsVisible;
        internal string ProblemsText => _problems.Text ?? "";
        internal Button ProblemsEditButton => _problemsEditButton;
        internal Button NewButton => _newButton;
        internal Button EditButton => _editButton;
        internal Button CopyButton => _copyButton;
        internal Button RenameButton => _renameButton;
        internal Button DeleteButton => _deleteButton;
        internal Button UndoButton => _undoButton;
        /// <summary>Das offene Formular einer eigenen Übersicht, sonst null.</summary>
        internal OverviewEditorWindow? Editor => _editor is { IsVisible: true } e ? e : null;

        bool Mac => _host.Services.Keys.Template == KeyMapTemplates.Mac;

        string KeyText(Mods mods, string key) => new KeyChord(mods, key).Display(KeyDisplay.Mac);

        string CmdKey(string key) => KeyText(Mac ? Mods.Meta : Mods.Ctrl, key);

        string HintText()
        {
            bool mac = Mac;
            return L.T("Gerechnet aus den gespeicherten Belegdaten – ohne Gewähr. Doppelklick oder F3: Beleg ansehen · F5: neu rechnen · Esc: schließen")
                + "\n" + L.F("Eigene Übersichten – {0}: neu · {1}: bearbeiten · {2}: kopieren · {3}: umbenennen · {4}: löschen · {5}: rückgängig",
                    CmdKey(@"N"), mac ? KeyText(Mods.Meta, @"E") : KeyText(Mods.None, @"F4"), CmdKey(@"D"), mac ? KeyText(Mods.Meta, @"R") : KeyText(Mods.None, @"F2"),
                    mac ? KeyText(Mods.Meta, @"Back") : KeyText(Mods.None, @"Delete"), CmdKey(@"Z"));
        }

        void OnKeyDown(object? sender, KeyEventArgs e)
        {
            bool mac = Mac;
            KeyModifiers cmd = mac ? KeyModifiers.Meta : KeyModifiers.Control;
            Func<Task>? action = null;
            if (e.KeyModifiers == KeyModifiers.None)
            {
                switch (e.Key)
                {
                    case Key.Escape: e.Handled = true; Close(); return;
                    case Key.F3: action = ViewAsync; break;
                    case Key.F5: action = ReloadAsync; break;
                    case Key.F4 when !mac: action = EditAsync; break;
                    case Key.F2 when !mac: action = RenameAsync; break;
                    case Key.Delete when !mac: action = DeleteAsync; break;
                }
            }
            else if (e.KeyModifiers == cmd)
            {
                action = e.Key switch
                {
                    Key.N => NewAsync,
                    Key.D => CopyAsync,
                    Key.Z => UndoAsync,
                    Key.E when mac => EditAsync,
                    Key.R when mac => RenameAsync,
                    Key.Back when mac => DeleteAsync,
                    _ => null,
                };
            }
            if (action == null) return;
            e.Handled = true;
            Run(action);
        }

        async void Run(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception e)
            {
                // bewusst jede Ausnahme: das Fenster bleibt bedienbar
                ShowStatus(e.Message, error: true);
            }
        }

        // ---------- Laden, Auswahl ----------

        /// <summary>Der neueste nicht zurückgenommene Eintrag des Verlaufs (was Strg+Z zurücknähme); Hintergrund.</summary>
        static OverviewChange? Undoable(OverviewStore? store) => store?.History().FirstOrDefault(c => !c.Undone);

        async Task ReloadAsync()
        {
            if (_host.Docs is not { } docs)
            {
                ShowStatus(L.T("Übersichten gibt es hier nicht (kein Einstellungsort zum Schreiben)."), error: true);
                Ready = true;
                return;
            }
            OverviewStore? store = _host.Overviews;
            _busy++;
            try
            {
                (_data, _customs, _undoable) = await Task.Run(() =>
                    (new Overviews.Data(docs.All(), docs.Tasks(), docs.Meters(), docs.Readings(), docs.FixedCosts(), docs.PaidShas()),
                        store?.LoadAll() ?? [], Undoable(store)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ShowStatus(L.F("Die Belegdaten ließen sich nicht lesen: {0}", e.Message), error: true);
            }
            finally
            {
                _busy--;
            }
            _updating = true;
            string? client = _clientBox.SelectedIndex > 0 ? _clientBox.SelectedItem as string : null;
            _clientBox.Items.Clear();
            _clientBox.Items.Add(L.T("Alle Mandanten"));
            if (_data != null)
                foreach (string c in _data.Docs.Select(d => d.Client).Concat(_data.Meters.Select(m => m.Client)).Concat(_data.FixedCosts.Select(f => f.Client))
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase))
                    _clientBox.Items.Add(c);
            int at = client == null ? 0 : _clientBox.Items.IndexOf(client);
            _clientBox.SelectedIndex = at < 0 ? 0 : at;
            _updating = false;
            FillKinds(null);
            ShowSelection();
            Ready = true;
        }

        /// <summary>Liest die eigenen Übersichten neu (Hintergrund) und wählt danach <paramref name="select"/> (Name; null = die bisherige Wahl, sonst „Rechnungen“).</summary>
        async Task ReloadCustomAsync(string? select, string? fallback = null)
        {
            if (_host.Overviews is not { } store) return;
            _busy++;
            try
            {
                (_customs, _undoable) = await Task.Run(() => (store.LoadAll(), Undoable(store)));
            }
            finally
            {
                _busy--;
            }
            FillKinds(select, fallback);
            ShowSelection();
        }

        static string LabelOf(StoredOverview s) => s.Def?.Name.Trim() ?? L.F("{0} (nicht lesbar)", Path.GetFileNameWithoutExtension(s.File));

        Entry? Current => _kindBox.SelectedIndex is int i && i >= 0 && i < _entries.Count ? _entries[i] : null;

        /// <summary>
        /// Baut die Auswahl: die eingebauten, dann (wenn es den Speicher gibt) der Kopf „Eigene Übersichten“ und die eigenen. Gewählt wird
        /// <paramref name="select"/> (Name einer eigenen), sonst <paramref name="fallback"/>, sonst die bisherige Wahl, sonst „Rechnungen“.
        /// </summary>
        void FillKinds(string? select, string? fallback = null)
        {
            Entry? before = Current;
            _updating = true;
            _kindBox.Items.Clear();
            _entries.Clear();
            foreach ((OverviewKind kind, string name) in Overviews.Kinds)
            {
                _kindBox.Items.Add(new ComboBoxItem { Content = name });
                _entries.Add(new Entry(kind, null, true));
            }
            if (_host.Overviews != null)
            {
                _kindBox.Items.Add(new ComboBoxItem { Content = L.T("Eigene Übersichten"), IsEnabled = false, FontWeight = FontWeight.SemiBold });
                _entries.Add(new Entry(null, null, false));
                if (_customs.Count == 0)
                {
                    _kindBox.Items.Add(new ComboBoxItem { Content = L.F("(noch keine – {0}: neu)", CmdKey(@"N")), IsEnabled = false, Padding = new Thickness(24, 4, 8, 4) });
                    _entries.Add(new Entry(null, null, false));
                }
                foreach (StoredOverview s in _customs)
                {
                    var item = new ComboBoxItem { Content = LabelOf(s), Padding = new Thickness(24, 4, 8, 4) };
                    string? tip = s.Def != null ? (s.Def.Description.Trim().Length > 0 ? s.Def.Description.Trim() : null) : s.Error;
                    ToolTip.SetTip(item, tip);
                    _kindBox.Items.Add(item);
                    _entries.Add(new Entry(null, s, true));
                }
            }
            int at = -1;
            foreach (string? name in new[] { select, fallback })
                if (at < 0 && name != null)
                    at = _entries.FindIndex(e => e.Custom?.Def != null && string.Equals(e.Custom.Def.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (at < 0 && before != null)
                at = before.Builtin is { } k ? _entries.FindIndex(e => e.Builtin == k)
                    : before.Custom is { } c ? _entries.FindIndex(e => e.Custom != null && string.Equals(e.Custom.File, c.File, StringComparison.OrdinalIgnoreCase)) : -1;
            _kindBox.SelectedIndex = at < 0 ? 0 : at;
            _lastIndex = _kindBox.SelectedIndex;
            _updating = false;
        }

        /// <summary>Der Kopf der Gruppe (und der Platzhalter) ist nicht wählbar: die Wahl springt in Richtung der Bewegung weiter.</summary>
        void OnKindChanged()
        {
            if (_updating) return;
            int i = _kindBox.SelectedIndex;
            if (i >= 0 && i < _entries.Count && !_entries[i].Selectable)
            {
                int dir = i >= _lastIndex ? 1 : -1, j = i;
                do j += dir; while (j >= 0 && j < _entries.Count && !_entries[j].Selectable);
                if (j < 0 || j >= _entries.Count) j = _lastIndex >= 0 && _lastIndex < _entries.Count ? _lastIndex : 0;
                _updating = true;
                _kindBox.SelectedIndex = j;
                _updating = false;
            }
            _lastIndex = _kindBox.SelectedIndex;
            ShowSelection();
        }

        void ShowSelection()
        {
            if (_data is not { } data || Current is not { } entry) return;
            string? client = _clientBox.SelectedIndex > 0 ? _clientBox.SelectedItem as string : null;
            int gen = ++_buildGen;
            if (entry.Builtin is { } kind)
            {
                bool invoices = kind <= OverviewKind.InvoicesByCategory;
                _stateBox.IsEnabled = invoices;
                PayState? state = !invoices ? null : _stateBox.SelectedIndex switch { 1 => PayState.Open, 2 => PayState.Paid, 3 => PayState.Unknown, _ => null };
                ShowProblems(null);
                ShowTable(Overviews.Build(kind, data, client, state));
                return;
            }
            _stateBox.IsEnabled = false;   // eigene Übersichten filtern selbst
            if (entry.Custom is not { } stored) return;
            if (stored.Def is not { } def)
            {
                ShowProblems([L.F("Die Datei „{0}“ lässt sich nicht lesen: {1}", stored.File, stored.Error ?? ""),
                    L.F("Sie lässt sich nur löschen ({0}).", Mac ? KeyText(Mods.Meta, @"Back") : KeyText(Mods.None, @"Delete"))], editable: false);
                ShowTable(null);
                return;
            }
            _ = BuildCustomAsync(def, data, client, gen);
        }

        /// <summary>Rechnet eine eigene Übersicht im Hintergrund; ein Ergebnis, das inzwischen nicht mehr gefragt ist, wird verworfen.</summary>
        async Task BuildCustomAsync(OverviewDef def, Overviews.Data data, string? client, int gen)
        {
            _busy++;
            OverviewResult result;
            try
            {
                DateOnly today = DateOnly.FromDateTime(DateTime.Today);
                result = await Task.Run(() => CustomOverviews.Build(def, data, client, today));
            }
            catch (Exception e)
            {
                // bewusst jede Ausnahme: eine Übersicht, die sich nicht rechnen lässt, darf das Fenster nicht mitreißen
                if (gen == _buildGen) ShowStatus(e.Message, error: true);
                return;
            }
            finally
            {
                _busy--;
            }
            if (gen != _buildGen) return;
            ShowProblems(result.Problems);
            ShowTable(result.Table);
        }

        void ShowTable(ReportTable? t)
        {
            _table = t;
            RenderTable(t, _header, _list);
            _notes.Text = t == null ? "" : string.Join(" ", t.Notes);
            UpdateButtons();
        }

        void ShowProblems(IReadOnlyList<string>? problems, bool editable = true)
        {
            _problemsPanel.IsVisible = problems is { Count: > 0 };
            _problems.Text = problems is { Count: > 0 } ? "⚠ " + string.Join("\n⚠ ", problems) : "";
            _problemsEditButton.IsVisible = editable;
        }

        /// <summary>Kopf und Zeilen mit gleichen Spaltenbreiten (aus der längsten Zelle geschätzt); null leert beides. Auch für die Vorschau des Formulars.</summary>
        internal static void RenderTable(ReportTable? t, Grid header, ListBox list)
        {
            header.Children.Clear();
            if (t == null)
            {
                list.ItemsSource = null;
                return;
            }
            var widths = t.Columns.Select((c, i) =>
                Math.Clamp(Math.Max(c.Name.Length, t.Rows.Select(r => i < r.Cells.Count ? r.Cells[i].Length : 0).DefaultIfEmpty(0).Max()) * 7.5 + 18, 48, 360)).ToList();
            ColumnDefinitions Cols() => new(string.Join(',', widths.Select(w => ((int)w).ToString(System.Globalization.CultureInfo.InvariantCulture))));
            header.ColumnDefinitions = Cols();
            for (int i = 0; i < t.Columns.Count; i++)
            {
                var tb = new TextBlock
                {
                    Text = t.Columns[i].Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0),
                    TextAlignment = t.Columns[i].Numeric ? TextAlignment.Right : TextAlignment.Left,
                };
                Grid.SetColumn(tb, i);
                header.Children.Add(tb);
            }
            var items = new List<Control>();
            foreach (ReportRow r in t.Rows)
            {
                var g = new Grid { ColumnDefinitions = Cols() };
                for (int i = 0; i < t.Columns.Count && i < r.Cells.Count; i++)
                {
                    var tb = new TextBlock
                    {
                        Text = i == 0 && r.Warning ? "⚠ " + r.Cells[i] : r.Cells[i], TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0),
                        TextAlignment = t.Columns[i].Numeric ? TextAlignment.Right : TextAlignment.Left,
                        FontWeight = r.Total ? FontWeight.SemiBold : FontWeight.Normal,
                    };
                    ToolTip.SetTip(tb, r.Cells[i].Length > 30 ? r.Cells[i] : null);
                    Grid.SetColumn(tb, i);
                    g.Children.Add(tb);
                }
                AutomationProperties.SetName(g, string.Join(", ", r.Cells.Where(c => c.Length > 0)));
                items.Add(g);
            }
            list.ItemsSource = items;
            list.SelectedIndex = items.Count > 0 ? 0 : -1;
        }

        ReportRow? CurrentRow => _table != null && _list.SelectedIndex is int i && i >= 0 && i < _table.Rows.Count ? _table.Rows[i] : null;

        void UpdateButtons()
        {
            _viewButton.IsEnabled = CurrentRow?.DocPath != null;
            _exportButton.IsEnabled = _table is { Rows.Count: > 0 };
            bool store = _host.Overviews != null;
            Entry? e = Current;
            bool own = e?.Custom?.Def != null;
            _newButton.IsEnabled = store;
            _editButton.IsEnabled = own;
            _copyButton.IsEnabled = store && (own || e?.Builtin is { } k && OverviewTemplates.CanCopy(k));
            ToolTip.SetTip(_copyButton, store && e?.Builtin is { } b && !OverviewTemplates.CanCopy(b)
                ? L.T("Diese eingebaute Übersicht lässt sich nicht mit den Bausteinen beschreiben – Kopieren gibt es nur für die Rechnungsübersichten.") : null);
            _renameButton.IsEnabled = own;
            _deleteButton.IsEnabled = e?.Custom != null;
            _undoButton.IsVisible = store && _undoable != null;
            _undoButton.Content = _undoable == null ? null : L.F("_Rückgängig: {0}", Describe(_undoable).Replace("_", "__", StringComparison.Ordinal));
            ToolTip.SetTip(_undoButton, CmdKey(@"Z"));
        }

        /// <summary>Eine Änderung in Worten, z. B. „„Strom“ angelegt“ (mit Herkunft, wenn sie nicht aus diesem Fenster stammt).</summary>
        internal static string Describe(OverviewChange c)
        {
            string what = c.Kind switch
            {
                OverviewChangeKind.Created => L.F("„{0}“ angelegt", c.Name),
                OverviewChangeKind.Changed => L.F("„{0}“ geändert", c.Name),
                OverviewChangeKind.Renamed => L.F("„{0}“ umbenannt in „{1}“", c.OldName ?? "", c.Name),
                _ => L.F("„{0}“ gelöscht", c.Name),
            };
            return c.Origin.Length > 0 && c.Origin != OverviewEditorWindow.Origin ? what + " " + L.F("(von {0})", c.Origin) : what;
        }

        void ShowStatus(string text, bool error)
        {
            _status.Text = text;
            _status.Classes.Set("error", error);
        }

        // ---------- eigene Übersichten: Neu, Bearbeiten, Kopieren, Umbenennen, Löschen, Rückgängig ----------

        /// <summary>Ein Name „Kopie von …“, der unter den eigenen noch frei ist (sonst mit „(2)“, „(3)“ …).</summary>
        string FreeCopyName(string name)
        {
            string first = OverviewTemplates.CopyName(name.Trim()), candidate = first;
            for (int n = 2; Taken(candidate, null); n++) candidate = first + " (" + n.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";
            return candidate;
        }

        /// <summary>Ist der Name (ohne Groß-/Kleinschreibung, auch als Dateiname) schon von einer anderen eigenen Übersicht belegt?</summary>
        bool Taken(string name, StoredOverview? self)
        {
            string n = name.Trim(), file = OverviewStore.FileNameFor(n);
            return _customs.Any(s => !ReferenceEquals(s, self) && (string.Equals(s.File, file, StringComparison.OrdinalIgnoreCase)
                || (s.Def != null && string.Equals(s.Def.Name.Trim(), n, StringComparison.OrdinalIgnoreCase))));
        }

        async Task OpenEditorAsync(OverviewDef start, string? oldName, DateTime? expected)
        {
            if (_editor is { IsVisible: true } open)
            {
                open.Activate();
                return;
            }
            string? client = _clientBox.SelectedIndex > 0 ? _clientBox.SelectedItem as string : null;
            var editor = new OverviewEditorWindow(_host, start, oldName, expected, _data, client);
            editor.Closed += (_, _) =>
            {
                if (ReferenceEquals(_editor, editor)) _editor = null;
                if (editor.Saved is { } change)
                {
                    ShowStatus(L.F("Gespeichert: {0}", Describe(change)), error: false);
                    Run(() => ReloadCustomAsync(change.Name));
                }
            };
            _editor = editor;
            await editor.ShowDialog(this);
        }

        /// <summary>Eine neue eigene Übersicht: Liste mit Datum, Absender, Typ und Betrag als Anfang.</summary>
        internal static OverviewDef NewDef() => new()
        {
            Layout = OverviewLayout.List,
            Columns = [OverviewFields.Datum, OverviewFields.Absender, OverviewFields.Typ, OverviewFields.Betrag],
            Sort = [new() { By = OverviewFields.Datum }],
            Totals = true,
        };

        Task NewAsync()
        {
            if (_host.Overviews == null) return Task.CompletedTask;
            return OpenEditorAsync(NewDef(), null, null);
        }

        Task EditAsync()
        {
            if (Current?.Custom is not { Def: { } def } stored) return Task.CompletedTask;
            return OpenEditorAsync(Clone(def), def.Name, stored.ChangedUtc);
        }

        Task CopyAsync()
        {
            if (_host.Overviews == null || Current is not { } e) return Task.CompletedTask;
            OverviewDef? copy = null;
            if (e.Builtin is { } kind)
            {
                copy = OverviewTemplates.For(kind);
                if (copy == null)
                {
                    ShowStatus(L.T("Diese eingebaute Übersicht lässt sich nicht mit den Bausteinen beschreiben – Kopieren gibt es nur für die Rechnungsübersichten."), error: true);
                    return Task.CompletedTask;
                }
                copy.Name = FreeCopyName(Overviews.Kinds.First(x => x.Kind == kind).Name);
            }
            else if (e.Custom?.Def is { } def)
            {
                copy = Clone(def);
                copy.Name = FreeCopyName(def.Name);
            }
            return copy == null ? Task.CompletedTask : OpenEditorAsync(copy, null, null);
        }

        /// <summary>Eine eigenständige Kopie der Beschreibung (über das JSON, ohne Dateizugriff).</summary>
        static OverviewDef Clone(OverviewDef d) => OverviewStore.Parse(OverviewStore.Serialize(d), out _) ?? new OverviewDef();

        async Task RenameAsync()
        {
            if (_host.Overviews is not { } store || Current?.Custom is not { Def: { } def } stored) return;
            string old = def.Name.Trim();
            string? Validate(string text)
            {
                string n = text.Trim();
                // die Prüfung des Namens wie im Formular (leer, zu lang, Steuerzeichen) – an einer sonst gültigen Beschreibung
                IReadOnlyList<string> errors = CustomOverviews.Validate(new OverviewDef { Name = text, Layout = OverviewLayout.List, Columns = [OverviewFields.Datum] });
                if (errors.Count > 0) return errors[0];
                return Taken(n, stored) ? L.T("Ein ähnlicher Name ist schon vergeben.") : null;
            }
            var dialog = new NameDialog(L.F("Eigene Übersicht „{0}“ umbenennen", old), old, Validate);
            if (await OverlayWindow.ShowAsync(this, dialog) is not string name || name.Trim() == old) return;
            OverviewDef renamed = Clone(def);
            renamed.Name = name.Trim();
            _busy++;
            OverviewChange change;
            try
            {
                change = await Task.Run(() => store.Save(renamed, old, OverviewEditorWindow.Origin, stored.ChangedUtc));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                ShowStatus(L.F("Nicht umbenannt: {0}", e.Message), error: true);
                await ReloadCustomAsync(null);
                return;
            }
            finally
            {
                _busy--;
            }
            ShowStatus(L.F("Umbenannt: {0}", Describe(change)), error: false);
            await ReloadCustomAsync(change.Name);
        }

        async Task DeleteAsync()
        {
            if (_host.Overviews is not { } store || Current?.Custom is not { } stored) return;
            string label = LabelOf(stored);
            bool yes = await ConfirmDialog.AskAsync(this,
                L.F("Die eigene Übersicht „{0}“ löschen?", label) + "\n" + L.F("Sie kommt in den Papierkorb; {0} im Übersichtsfenster holt sie zurück.", CmdKey(@"Z")),
                L.T("_Löschen"), L.T("_Zurück"), yesIsDefault: true);
            if (!yes) return;
            // danach die Nachbarin wählen (die nächste eigene, sonst die vorige)
            int i = _customs.ToList().IndexOf(stored);
            string? neighbour = _customs.Skip(i + 1).Concat(_customs.Take(Math.Max(0, i)).Reverse()).FirstOrDefault(s => s.Def != null)?.Def?.Name;
            string key = stored.Def?.Name ?? stored.File;
            _busy++;
            OverviewChange change;
            try
            {
                change = await Task.Run(() => store.Delete(key, OverviewEditorWindow.Origin, stored.ChangedUtc));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                ShowStatus(L.F("Nicht gelöscht: {0}", e.Message), error: true);
                await ReloadCustomAsync(null);
                return;
            }
            finally
            {
                _busy--;
            }
            ShowStatus(L.F("Gelöscht: {0} – {1}: rückgängig.", label, CmdKey(@"Z")), error: false);
            await ReloadCustomAsync(neighbour);
        }

        /// <summary>
        /// Strg+Z: nimmt genau die Änderung zurück, die „Rückgängig: …“ zeigt (Id-Prüfung im Speicher unter der Sperre). Ist inzwischen eine
        /// andere die jüngste (MCP-Plan, zweites Fenster) oder zeigt das Fenster keine, wird nichts zurückgenommen; die Liste und der
        /// Knopf werden neu gelesen, damit die nächste Strg+Z das Angezeigte betrifft.
        /// </summary>
        async Task UndoAsync()
        {
            if (_host.Overviews is not { } store) return;
            if (_undoable is not { } shown)
            {
                ShowStatus(L.T("Es gibt nichts, was sich zurücknehmen ließe."), error: false);
                await ReloadCustomAsync(null);
                return;
            }
            Guid expected = shown.Id;
            _busy++;
            (OverviewChange? Change, string? Problem) r;
            try
            {
                r = await Task.Run(() =>
                {
                    OverviewChange? c = store.UndoLast(expected, out string? problem);
                    return (c, problem);
                });
            }
            catch (Exception e)
            {
                // bewusst jede Ausnahme (z. B. „nur halb gelungen“): sagen und den Stand neu lesen
                ShowStatus(L.F("Nicht rückgängig gemacht: {0}", e.Message), error: true);
                r = (null, null);
            }
            finally
            {
                _busy--;
            }
            if (r.Change == null && r.Problem == null)
            {
                await ReloadCustomAsync(null);
                return;
            }
            if (r.Change is not { } change)
            {
                await ReloadCustomAsync(null);
                ShowStatus(L.F("Nicht rückgängig gemacht: {0}", r.Problem ?? "")
                    + (_undoable is { } now && now.Id != expected ? " " + L.F("Rückgängig betrifft jetzt: {0}", Describe(now)) : ""), error: true);
                return;
            }
            ShowStatus(L.F("Rückgängig gemacht: {0}", Describe(change)), error: false);
            string? select = change.Kind switch
            {
                OverviewChangeKind.Renamed => change.OldName,
                OverviewChangeKind.Created => null,
                _ => change.Name,
            };
            await ReloadCustomAsync(select);
        }

        // ---------- Beleg ansehen, Export, Einlesen ----------

        async Task ViewAsync()
        {
            if (CurrentRow?.DocPath is not { } path) return;
            IShell shell = _host.Platform.Shell;
            ToolRule? rule = _host.Services.Settings.Tools.ViewerFor(FsPath.Name(path));
            string dir = FsPath.Parent(path) ?? path;
            try
            {
                if (rule != null) await Task.Run(() => shell.OpenWith(rule.Program, rule.Arguments, path, dir));
                else await Task.Run(() => shell.OpenWithDefault(path));
            }
            catch (Exception e)
            {
                // bewusst jede Ausnahme: ein Programm, das nicht startet, darf das Fenster nicht mitreißen
                ShowStatus(L.F("{0} lässt sich nicht ansehen: {1}", FsPath.Name(path), e.Message), error: true);
            }
        }

        async Task ExportAsync()
        {
            if (_table is not { } t) return;
            string? path = PickFile != null ? await PickFile(true) : await PickAsync(save: true, t.Title);
            if (path == null) return;
            string text = TableFiles.Csv(t);
            try
            {
                await Task.Run(() => File.WriteAllText(path, text, TableFiles.CsvEncoding));
                ShowStatus(L.F("Exportiert: {0}", path), error: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ShowStatus(L.F("Die Datei ließ sich nicht schreiben: {0}", e.Message), error: true);
            }
        }

        /// <summary>Zähler- bzw. Fixkostenliste einlesen: Datei wählen, lesen, übernehmen; Meldung nennt Anzahl und übersprungene Zeilen.</summary>
        async Task ImportAsync(bool meters)
        {
            if (_host.Docs is not { } docs) return;
            string? path = PickFile != null ? await PickFile(false) : await PickAsync(save: false, null);
            if (path == null) return;
            string client = _clientBox.SelectedIndex > 0 && _clientBox.SelectedItem is string c ? c : DocTypes.DefaultClient;
            string message;
            bool error;
            try
            {
                (message, error) = await Task.Run(() =>
                {
                    List<string[]> rows = TableFiles.Read(path);
                    if (meters)
                    {
                        ImportResult<MeterInfo> r = MasterImport.Meters(rows, client);
                        if (r.Problem != null && r.Items.Count == 0) return (r.Problem, true);
                        (int m, int n) = docs.SaveMeters(r.Items, r.Readings);
                        return (L.F("{0} Zähler und {1} Ablesungen eingelesen.", m, n) + Skipped(r.Skipped), false);
                    }
                    ImportResult<FixedCost> f = MasterImport.FixedCosts(rows, client);
                    if (f.Problem != null && f.Items.Count == 0) return (f.Problem, true);
                    int k = docs.SaveFixedCosts(f.Items);
                    return (L.F("{0} Fixkosten eingelesen.", k) + Skipped(f.Skipped), false);
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException)
            {
                (message, error) = (L.F("Die Liste ließ sich nicht einlesen: {0}", e.Message), true);
            }
            ShowStatus(message, error);
            if (!error)
            {
                SetKind(meters ? OverviewKind.Meters : OverviewKind.FixedCosts);
                await ReloadAsync();
                ShowStatus(message, error);
            }
        }

        static string Skipped(IReadOnlyList<string> skipped)
            => skipped.Count == 0 ? "" : " " + L.F("Übersprungen: {0}", string.Join(" ", skipped.Take(5))) + (skipped.Count > 5 ? " …" : "");

        async Task<string?> PickAsync(bool save, string? title)
        {
            IStorageFile? file;
            if (save)
            {
                var csv = new FilePickerFileType(L.T("CSV für Excel")) { Patterns = ["*.csv"], MimeTypes = ["text/csv"] };
                file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = L.T("Übersicht exportieren"), SuggestedFileName = (title ?? AppInfo.Name) + @".csv", DefaultExtension = @"csv",
                    FileTypeChoices = [csv], ShowOverwritePrompt = true,
                });
            }
            else
            {
                var table = new FilePickerFileType(L.T("Tabelle (Excel oder CSV)")) { Patterns = ["*.xlsx", "*.csv"] };
                file = (await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = L.T("Liste einlesen"), AllowMultiple = false, FileTypeFilter = [table] }))
                    .FirstOrDefault();
            }
            if (file == null) return null;
            using (file)
            {
                string? path = file.TryGetLocalPath();
                if (path == null) ShowStatus(L.T("Nur Dateien mit einem lokalen Pfad lassen sich verwenden."), error: true);
                return path;
            }
        }
    }
}
