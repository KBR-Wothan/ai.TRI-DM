using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Aitri.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace Aitri.Reports
{
    /// <summary>
    /// Kontoumsätze abgleichen (Konzept „Daten aus Belegen“, Stufe F): CSV-Exporte des Online-Bankings einlesen (mehrere Dateien, doppelte
    /// Umsätze werden erkannt), danach gleicht ai.TRI die Abgänge mit den Rechnungen ab. Eindeutige sichere Treffer sind sofort zugeordnet und
    /// erledigen die Zahlungsaufgabe; alles andere steht als Vorschlag zum Bestätigen oder Ablehnen. Dazu die Abgänge ohne Beleg und die
    /// Rechnungen ohne Zahlung, jede Ansicht als CSV. Nur lesen, erinnern, zeigen, exportieren: kein Bankzugang, kein Buchen.
    /// </summary>
    public sealed class PaymentsWindow : Window
    {
        readonly ITasksWindowHost _host;
        readonly ComboBox _viewBox = new() { MinWidth = 220 };
        readonly ListBox _list = new();
        readonly TextBlock _detail = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 48 };
        readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 18 };
        readonly Button _importButton = new() { Content = L.T("Umsätze _einlesen …") };
        readonly Button _rematchButton = new() { Content = L.T("Neu _abgleichen") };
        readonly Button _confirmButton = new() { Content = L.T("_Bestätigen") };
        readonly Button _rejectButton = new() { Content = L.T("Ab_lehnen") };
        readonly Button _viewButton = new() { Content = L.T("Beleg ansehen (F_3)") };
        readonly Button _exportButton = new() { Content = L.T("Als _CSV …") };
        IReadOnlyList<PaymentEntry> _entries = [];
        IReadOnlyList<DocRecord> _docs = [];
        IReadOnlyList<TaskItem> _tasks = [];
        ReportTable? _table;
        IReadOnlyList<PaymentViewRow> _rows = [];
        int _busy;

        public PaymentsWindow(ITasksWindowHost host)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            Title = L.T("Kontoumsätze abgleichen");
            Width = 1200;
            Height = 720;
            MinWidth = 700;
            MinHeight = 400;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (Application.Current?.TryFindResource(@"AitriWindowBackground", out object? bg) == true && bg is IBrush b) Background = b;

            foreach ((PaymentView _, string name) in PaymentViews.Kinds) _viewBox.Items.Add(name);
            _viewBox.SelectedIndex = 0;
            AutomationProperties.SetName(_viewBox, L.T("Anzeigen"));
            AutomationProperties.SetName(_list, L.T("Kontoumsätze"));
            _viewBox.SelectionChanged += (_, _) => ShowList();
            _list.SelectionChanged += (_, _) => ShowDetail();
            _list.DoubleTapped += (_, _) => Run(ViewAsync);
            _importButton.Click += (_, _) => Run(ImportAsync);
            _rematchButton.Click += (_, _) => Run(RematchAsync);
            _confirmButton.Click += (_, _) => Run(ConfirmAsync);
            _rejectButton.Click += (_, _) => Run(RejectAsync);
            _viewButton.Click += (_, _) => Run(ViewAsync);
            _exportButton.Click += (_, _) => Run(ExportAsync);

            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
            head.Children.Add(_importButton);
            head.Children.Add(_rematchButton);
            head.Children.Add(new Label { Content = L.T("A_nzeigen"), Target = _viewBox, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) });
            head.Children.Add(_viewBox);
            DockPanel.SetDock(head, Dock.Top);

            var hint = new TextBlock
            {
                Text = L.T("CSV-Export aus dem Online-Banking (z. B. Commerzbank: Umsätze → Export CSV). Kein Bankzugang, keine Buchung: ai.TRI liest nur. F3: Beleg ansehen · F5: neu laden · Esc: schließen"),
                TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 6, 0, 0), Classes = { "muted" },
            };
            DockPanel.SetDock(hint, Dock.Bottom);
            _status.Margin = new Thickness(0, 6, 0, 0);
            DockPanel.SetDock(_status, Dock.Bottom);
            var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            foreach (Button x in new[] { _confirmButton, _rejectButton, _viewButton, _exportButton })
            {
                x.Margin = new Thickness(0, 0, 8, 4);
                buttons.Children.Add(x);
            }
            DockPanel.SetDock(buttons, Dock.Bottom);
            var detail = new Border { Child = _detail, Padding = new Thickness(6), Margin = new Thickness(0, 6, 0, 0), BorderThickness = new Thickness(1), BorderBrush = Brushes.Gray };
            DockPanel.SetDock(detail, Dock.Bottom);

            var root = new DockPanel { Margin = new Thickness(10) };
            root.Children.Add(head);
            root.Children.Add(hint);
            root.Children.Add(_status);
            root.Children.Add(buttons);
            root.Children.Add(detail);
            root.Children.Add(_list);
            Content = root;

            AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
            Opened += (_, _) => _importButton.Focus(NavigationMethod.Tab);
            UpdateButtons();
            Run(ReloadAsync);
        }

        // ---- für Tests ----

        internal bool Idle => _busy == 0 && Ready;
        internal bool Ready { get; private set; }
        internal string Status => _status.Text ?? "";
        internal ReportTable? Table => _table;
        internal IReadOnlyList<PaymentViewRow> Rows => _rows;
        internal ListBox List => _list;
        internal void SetView(PaymentView v) => _viewBox.SelectedIndex = PaymentViews.Kinds.Select(k => k.View).ToList().IndexOf(v);
        internal Func<Task<IReadOnlyList<string>>>? PickImport { get; set; }   // Tests: statt des Dateidialogs
        internal Func<Task<string?>>? PickExport { get; set; }
        internal Task ImportForTestAsync() => ImportAsync();
        internal Task ConfirmForTestAsync() => ConfirmAsync();
        internal Task RejectForTestAsync() => RejectAsync();
        internal Task ExportForTestAsync() => ExportAsync();
        internal Task ReloadForTestAsync() => ReloadAsync();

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

        PaymentView View => PaymentViews.Kinds[Math.Max(0, _viewBox.SelectedIndex)].View;

        async Task ReloadAsync()
        {
            if (_host.Docs is not { } docs)
            {
                ShowStatus(L.T("Der Zahlungsabgleich ist hier nicht möglich (kein Einstellungsort zum Schreiben)."), error: true);
                Ready = true;
                return;
            }
            _busy++;
            try
            {
                (_entries, _docs, _tasks) = await Task.Run(() => (docs.Payments(), docs.All(), docs.Tasks()));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ShowStatus(L.F("Die Belegdaten ließen sich nicht lesen: {0}", e.Message), error: true);
            }
            finally
            {
                _busy--;
            }
            ShowList();
            Ready = true;
        }

        void ShowList()
        {
            int at = Math.Max(0, _list.SelectedIndex);
            (_table, _rows) = PaymentViews.Build(View, _entries, _docs, _tasks);
            var items = new List<Control>();
            string widths = _table.Columns.Count switch
            {
                8 => @"90,100,200,*,220,100,100,260",
                7 => @"90,240,160,100,90,90,90",
                _ => @"90,100,220,*,180,240",
            };
            foreach (ReportRow r in _table.Rows)
            {
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions(widths) };
                for (int i = 0; i < r.Cells.Count; i++)
                {
                    var tb = new TextBlock
                    {
                        Text = r.Cells[i], TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0),
                        TextAlignment = _table.Columns[i].Numeric ? TextAlignment.Right : TextAlignment.Left,
                    };
                    Grid.SetColumn(tb, i);
                    g.Children.Add(tb);
                }
                AutomationProperties.SetName(g, string.Join(", ", r.Cells.Where(c => c.Length > 0)));
                items.Add(g);
            }
            _list.ItemsSource = items;
            _list.SelectedIndex = items.Count > 0 ? Math.Min(at, items.Count - 1) : -1;
            int proposals = _entries.Sum(e => e.Proposals.Count());
            ShowStatus(_entries.Count == 0
                ? L.T("Noch keine Umsätze – „Umsätze einlesen …“ und die CSV-Datei des Online-Bankings wählen.")
                : L.F("{0} Umsätze · {1} zugeordnet · {2} Vorschläge zu prüfen · {3} Abgänge ohne Beleg", _entries.Count, _entries.Count(e => e.Confirmed != null),
                    proposals, _entries.Count(e => e.Tx.Outgoing && e.Confirmed == null && !e.Proposals.Any())), error: false);
            ShowDetail();
        }

        PaymentViewRow? Current => _list.SelectedIndex is int i && i >= 0 && i < _rows.Count ? _rows[i] : null;

        void ShowDetail()
        {
            UpdateButtons();
            if (Current is not { } row)
            {
                _detail.Text = "";
                return;
            }
            var lines = new List<string>();
            if (_entries.FirstOrDefault(e => e.Tx.Id == row.TxId) is { } e)
            {
                lines.Add(L.F("Umsatz vom {0}: {1} {2} – {3}", e.Tx.Date.ToString(@"d", System.Globalization.CultureInfo.CurrentCulture),
                    e.Tx.Amount.ToString(@"N2", System.Globalization.CultureInfo.CurrentCulture), e.Tx.Currency, e.Tx.Counterparty));
                if (e.Tx.Purpose.Length > 0) lines.Add(e.Tx.Purpose);
                if (e.Tx.CreditorId.Length > 0 || e.Tx.Mandate.Length > 0) lines.Add(L.F("Gläubiger-ID {0} · Mandat {1}", e.Tx.CreditorId, e.Tx.Mandate));
                if (row.Sha != null && e.Links.FirstOrDefault(l => l.Sha == row.Sha) is { } l) lines.Add(L.F("Zuordnung: {0} – {1}", PaymentViews.CertaintyName(l.Certainty), l.Reason));
            }
            if (row.Sha != null && _docs.FirstOrDefault(d => d.Sha == row.Sha) is { } doc)
            {
                lines.Add(L.F("Beleg: {0}", PaymentViews.DocName(doc, doc.Sha)));
                lines.Add(doc.Path);
            }
            _detail.Text = string.Join("\n", lines);
        }

        void UpdateButtons()
        {
            PaymentViewRow? row = Current;
            bool idle = _busy == 0;
            _importButton.IsEnabled = idle;
            _rematchButton.IsEnabled = idle && _entries.Count > 0;
            _confirmButton.IsEnabled = idle && row is { State: PaymentLinkState.Proposed, Sha: not null };
            _rejectButton.IsEnabled = idle && row is { State: PaymentLinkState.Proposed or PaymentLinkState.Confirmed, Sha: not null };
            _viewButton.IsEnabled = row?.Sha != null && _docs.Any(d => d.Sha == row.Sha);
            _exportButton.IsEnabled = _table is { Rows.Count: > 0 };
        }

        void ShowStatus(string text, bool error)
        {
            _status.Text = text;
            _status.Classes.Set("error", error);
        }

        async Task ImportAsync()
        {
            if (_host.Docs is not { } docs) return;
            IReadOnlyList<string> files = PickImport != null ? await PickImport() : await PickImportAsync();
            if (files.Count == 0) return;
            _busy++;
            UpdateButtons();
            var texts = new List<string>();
            bool error = false;
            try
            {
                foreach (string f in files)
                {
                    try
                    {
                        PaymentImportResult r = await Task.Run(() => docs.ImportPayments(BankStatement.Read(f), Path.GetFileName(f)));
                        texts.Add(Path.GetFileName(f) + ": " + r.Text());
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        texts.Add(L.F("{0} ließ sich nicht einlesen: {1}", Path.GetFileName(f), e.Message));
                        error = true;
                    }
                }
            }
            finally
            {
                _busy--;
            }
            await ReloadAsync();
            ShowStatus(string.Join("\n", texts), error);
        }

        async Task RematchAsync()
        {
            if (_host.Docs is not { } docs) return;
            (int auto, int proposed) = await Task.Run(docs.Rematch);
            await ReloadAsync();
            ShowStatus(L.F("Neu abgeglichen: {0} Zahlungen sicher zugeordnet, {1} Vorschläge zu prüfen", auto, proposed), error: false);
        }

        async Task ConfirmAsync()
        {
            if (Current is not { Sha: { } sha, TxId: > 0 } row || _host.Docs is not { } docs) return;
            await Task.Run(() => docs.ConfirmPayment(row.TxId, sha));
            await ReloadAsync();
        }

        async Task RejectAsync()
        {
            if (Current is not { Sha: { } sha, TxId: > 0 } row || _host.Docs is not { } docs) return;
            await Task.Run(() => docs.RejectPayment(row.TxId, sha));
            await ReloadAsync();
        }

        async Task ViewAsync()
        {
            if (Current?.Sha is not { } sha || _docs.FirstOrDefault(d => d.Sha == sha) is not { } doc) return;
            string path = doc.Path;
            IShell shell = _host.Platform.Shell;
            ToolRule? rule = _host.Services.Settings.Tools.ViewerFor(FsPath.Name(path));
            string dir = FsPath.Parent(path) ?? path;
            try
            {
                if (rule != null) await Task.Run(() => shell.OpenWith(rule.Program, rule.Arguments, path, dir));
                else await Task.Run(() => shell.OpenWithDefault(path));
            }
            catch (Exception x)
            {
                // bewusst jede Ausnahme: ein Programm, das nicht startet, darf das Fenster nicht mitreißen
                ShowStatus(L.F("{0} lässt sich nicht ansehen: {1}", FsPath.Name(path), x.Message), error: true);
            }
        }

        async Task ExportAsync()
        {
            if (_table is not { Rows.Count: > 0 } t) return;
            string? path = PickExport != null ? await PickExport() : await PickExportAsync(t.Title);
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

        async Task<IReadOnlyList<string>> PickImportAsync()
        {
            var table = new FilePickerFileType(L.T("Umsätze (CSV oder Excel)")) { Patterns = ["*.csv", "*.txt", "*.xlsx"] };
            IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L.T("Umsätze einlesen"), AllowMultiple = true, FileTypeFilter = [table],
            });
            var paths = new List<string>();
            foreach (IStorageFile f in files)
                using (f)
                {
                    if (f.TryGetLocalPath() is { } p) paths.Add(p);
                    else ShowStatus(L.T("Nur Dateien mit einem lokalen Pfad lassen sich verwenden."), error: true);
                }
            return paths;
        }

        async Task<string?> PickExportAsync(string title)
        {
            var csv = new FilePickerFileType(L.T("CSV für Excel")) { Patterns = ["*.csv"], MimeTypes = ["text/csv"] };
            IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = L.T("Übersicht exportieren"), SuggestedFileName = title + @".csv", DefaultExtension = @"csv", FileTypeChoices = [csv], ShowOverwritePrompt = true,
            });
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
