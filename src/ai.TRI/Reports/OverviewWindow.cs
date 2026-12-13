using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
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
    /// </summary>
    public sealed class OverviewWindow : Window
    {
        readonly ITasksWindowHost _host;
        readonly ComboBox _kindBox = new() { MinWidth = 280 };
        readonly ComboBox _clientBox = new() { MinWidth = 150 };
        readonly ComboBox _stateBox = new() { MinWidth = 120 };
        readonly Grid _header = new();
        readonly ListBox _list = new();
        readonly TextBlock _notes = new() { TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
        readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 18 };
        readonly Button _viewButton = new() { Content = L.T("Beleg an_sehen (F3)") };
        readonly Button _exportButton = new() { Content = L.T("_CSV exportieren …") };
        readonly Button _metersButton = new() { Content = L.T("_Zählerliste einlesen …") };
        readonly Button _costsButton = new() { Content = L.T("_Fixkostenliste einlesen …") };
        Overviews.Data? _data;
        ReportTable? _table;
        bool _updating;
        int _busy;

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

            foreach ((OverviewKind _, string name) in Overviews.Kinds) _kindBox.Items.Add(name);
            _kindBox.SelectedIndex = 0;
            foreach (string s in new[] { L.T("Alle"), L.T("offen"), L.T("bezahlt"), L.T("unbekannt") }) _stateBox.Items.Add(s);
            _stateBox.SelectedIndex = 0;
            AutomationProperties.SetName(_kindBox, L.T("Übersicht"));
            AutomationProperties.SetName(_clientBox, L.T("Mandant"));
            AutomationProperties.SetName(_stateBox, L.T("Zahlungsstand"));
            AutomationProperties.SetName(_list, L.T("Tabelle der Übersicht"));
            _kindBox.SelectionChanged += (_, _) => { if (!_updating) ShowSelection(); };
            _clientBox.SelectionChanged += (_, _) => { if (!_updating) ShowSelection(); };
            _stateBox.SelectionChanged += (_, _) => { if (!_updating) ShowSelection(); };
            _list.SelectionChanged += (_, _) => UpdateButtons();
            _list.DoubleTapped += (_, _) => Run(ViewAsync);
            _viewButton.Click += (_, _) => Run(ViewAsync);
            _exportButton.Click += (_, _) => Run(ExportAsync);
            _metersButton.Click += (_, _) => Run(() => ImportAsync(meters: true));
            _costsButton.Click += (_, _) => Run(() => ImportAsync(meters: false));

            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
            head.Children.Add(new Label { Content = L.T("_Übersicht"), Target = _kindBox, VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(_kindBox);
            head.Children.Add(new Label { Content = L.T("_Mandant"), Target = _clientBox, VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(_clientBox);
            head.Children.Add(new Label { Content = L.T("Zahlungs_stand"), Target = _stateBox, VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(_stateBox);
            DockPanel.SetDock(head, Dock.Top);

            var hint = new TextBlock
            {
                Text = L.T("Gerechnet aus den gespeicherten Belegdaten – ohne Gewähr. Doppelklick oder F3: Beleg ansehen · F5: neu rechnen · Esc: schließen"),
                TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 6, 0, 0), Classes = { "muted" },
            };
            DockPanel.SetDock(hint, Dock.Bottom);
            _status.Margin = new Thickness(0, 6, 0, 0);
            DockPanel.SetDock(_status, Dock.Bottom);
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
            root.Children.Add(hint);
            root.Children.Add(_status);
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
        internal void SetKind(OverviewKind k) => _kindBox.SelectedIndex = Overviews.Kinds.Select(x => x.Kind).ToList().IndexOf(k);
        internal Func<bool, Task<string?>>? PickFile { get; set; }   // Tests: statt des Dateidialogs (save → Pfad)

        void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            else if (e.Key == Key.F3) { e.Handled = true; Run(ViewAsync); }
            else if (e.Key == Key.F5) { e.Handled = true; Run(ReloadAsync); }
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

        async Task ReloadAsync()
        {
            if (_host.Docs is not { } docs)
            {
                ShowStatus(L.T("Übersichten gibt es hier nicht (kein Einstellungsort zum Schreiben)."), error: true);
                Ready = true;
                return;
            }
            _busy++;
            try
            {
                _data = await Task.Run(() => new Overviews.Data(docs.All(), docs.Tasks(), docs.Meters(), docs.Readings(), docs.FixedCosts(), docs.PaidShas()));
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
            ShowSelection();
            Ready = true;
        }

        void ShowSelection()
        {
            if (_data == null) return;
            OverviewKind kind = Overviews.Kinds[Math.Max(0, _kindBox.SelectedIndex)].Kind;
            bool invoices = kind <= OverviewKind.InvoicesByCategory;
            _stateBox.IsEnabled = invoices;
            string? client = _clientBox.SelectedIndex > 0 ? _clientBox.SelectedItem as string : null;
            PayState? state = !invoices ? null : _stateBox.SelectedIndex switch { 1 => PayState.Open, 2 => PayState.Paid, 3 => PayState.Unknown, _ => null };
            _table = Overviews.Build(kind, _data, client, state);
            Render(_table);
            _notes.Text = string.Join(" ", _table.Notes);
            UpdateButtons();
        }

        /// <summary>Kopf und Zeilen mit gleichen Spaltenbreiten (aus der längsten Zelle geschätzt).</summary>
        void Render(ReportTable t)
        {
            var widths = t.Columns.Select((c, i) =>
                Math.Clamp(Math.Max(c.Name.Length, t.Rows.Select(r => i < r.Cells.Count ? r.Cells[i].Length : 0).DefaultIfEmpty(0).Max()) * 7.5 + 18, 48, 360)).ToList();
            ColumnDefinitions Cols() => new(string.Join(',', widths.Select(w => ((int)w).ToString(System.Globalization.CultureInfo.InvariantCulture))));
            _header.ColumnDefinitions = Cols();
            _header.Children.Clear();
            for (int i = 0; i < t.Columns.Count; i++)
            {
                var tb = new TextBlock
                {
                    Text = t.Columns[i].Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0),
                    TextAlignment = t.Columns[i].Numeric ? TextAlignment.Right : TextAlignment.Left,
                };
                Grid.SetColumn(tb, i);
                _header.Children.Add(tb);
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
            _list.ItemsSource = items;
            _list.SelectedIndex = items.Count > 0 ? 0 : -1;
        }

        ReportRow? CurrentRow => _table != null && _list.SelectedIndex is int i && i >= 0 && i < _table.Rows.Count ? _table.Rows[i] : null;

        void UpdateButtons()
        {
            _viewButton.IsEnabled = CurrentRow?.DocPath != null;
            _exportButton.IsEnabled = _table is { Rows.Count: > 0 };
        }

        void ShowStatus(string text, bool error)
        {
            _status.Text = text;
            _status.Classes.Set("error", error);
        }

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
