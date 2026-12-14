using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Aitri.Controls;
using Aitri.Dialogs;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Aitri
{
    /// <summary>
    /// Fenster „MCP-Verlauf“ (Konzept 5.6.7; Befehl <c>mcp.history</c>, Knopf in „KI-Programme (MCP)“) als Überlagerung: je Anfrage eine Zeile
    /// mit Zeit, Programm, Werkzeug, Pfaden bzw. Abfrage, Treffern, Dauer, Ergebnis, Plan und Entscheidung – nie Inhalte (die stehen gar nicht
    /// im Verlauf). Filter nach Programm, Werkzeug und Zeitraum; „Als CSV exportieren …“ schreibt die gezeigten Zeilen (<see cref="McpHistory.ToCsv"/>).
    /// Gelesen und geschrieben wird nur im Hintergrund; gefiltert wird im Speicher. Ganz per Tastatur: Zugriffstasten, Esc schließt.
    /// </summary>
    public sealed class McpHistoryWindow : Overlay
    {
        /// <summary>Die Zeiträume des Filters (Tage; 0 = alles).</summary>
        static readonly int[] PeriodDays = [7, 30, 365, 0];

        readonly McpHistory _history;
        readonly Func<DateTime> _utcNow;
        IReadOnlyList<McpLogEntry> _all = [];
        List<McpLogEntry> _shown = [];
        bool _updating;

        readonly ComboBox _client = new() { MinWidth = 160 };
        readonly ComboBox _tool = new() { MinWidth = 160 };
        readonly ComboBox _period = new() { MinWidth = 140 };
        readonly ListBox _list = new() { MinHeight = 200, MaxHeight = 420 };
        readonly TextBlock _count = new() { Classes = { @"muted" } };
        readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 18 };
        readonly Button _export = new() { Content = L.T("Als _CSV exportieren …") };
        readonly Button _close = new() { Content = L.T("Sc_hließen"), Classes = { @"accent" }, MinWidth = 96, IsDefault = true };   // C gehört „Als CSV exportieren“

        /// <param name="history">Der Verlauf im Einstellungsort.</param>
        /// <param name="utcNow">Jetzt (für den Zeitraum).</param>
        /// <param name="pickPath">Dateidialog zum Speichern (vorgeschlagener Name → Pfad oder null).</param>
        public McpHistoryWindow(McpHistory history, Func<DateTime> utcNow, Func<string, Task<string?>> pickPath)
        {
            _history = history ?? throw new ArgumentNullException(nameof(history));
            _utcNow = utcNow ?? throw new ArgumentNullException(nameof(utcNow));
            PickPath = pickPath ?? throw new ArgumentNullException(nameof(pickPath));
            HorizontalAlignment = HorizontalAlignment.Center;
            VerticalAlignment = VerticalAlignment.Top;
            Margin = new Thickness(0, 16, 0, 16);
            Width = 860;
            AutomationProperties.SetName(this, L.T("MCP-Verlauf"));
            AutomationProperties.SetName(_list, L.T("MCP-Verlauf"));
            Content = Build();

            _period.ItemsSource = new[] { L.T("Letzte 7 Tage"), L.T("Letzte 30 Tage"), L.T("Letzte 12 Monate"), L.T("Alles") };
            _period.SelectedIndex = 1;
            _client.SelectionChanged += (_, _) => Filter();
            _tool.SelectionChanged += (_, _) => Filter();
            _period.SelectionChanged += (_, _) => Filter();
            _export.Click += (_, _) => Exporting = ExportAsync();
            _close.Click += (_, _) => Cancel();
            Loading = LoadAsync();
        }

        /// <summary>Dateidialog zum Speichern der CSV-Datei (Tests setzen einen Ersatz).</summary>
        internal Func<string, Task<string?>> PickPath { get; set; }

        // für Tests
        internal Task Loading { get; }
        internal Task Exporting { get; private set; } = Task.CompletedTask;
        internal ComboBox ClientBox => _client;
        internal ComboBox ToolBox => _tool;
        internal ComboBox PeriodBox => _period;
        internal ListBox List => _list;
        internal Button ExportButton => _export;
        internal IReadOnlyList<McpLogEntry> Shown => _shown;
        internal IReadOnlyList<string> ShownLines => _list.Items.OfType<string>().ToList();
        internal string CountText => _count.Text ?? "";
        internal string StatusText => _status.Text ?? "";

        public override void FocusInitial()
        {
            Control target = _list.ItemCount > 0 ? _list : _period;
            if (target.Focus(NavigationMethod.Tab)) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsClosed) target.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Loaded);
        }

        Control Build()
        {
            static Label LabelFor(string text, Control target) => new() { Content = text, Target = target, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(0) };

            var filters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            filters.Children.AddRange([LabelFor(L.T("_Programm"), _client), _client, LabelFor(L.T("_Werkzeug"), _tool), _tool, LabelFor(L.T("_Zeitraum"), _period), _period]);
            var header = new TextBlock
            {
                Classes = { @"muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                Text = L.T("Zeit · Programm · Werkzeug · Pfade bzw. Abfrage · Treffer · Dauer · Ergebnis · Plan · Entscheidung"),
            };
            var bottom = new Grid { ColumnDefinitions = new ColumnDefinitions(@"*,Auto,Auto"), ColumnSpacing = 8, Margin = new Thickness(0, 10, 0, 0) };
            _status.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(_export, 1);
            Grid.SetColumn(_close, 2);
            bottom.Children.AddRange([_status, _export, _close]);

            var panel = new StackPanel { Spacing = 6 };
            panel.Children.AddRange(
            [
                new TextBlock { Text = L.T("MCP-Verlauf"), FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = L.T("Jede Anfrage eines KI-Programms – ohne Inhalte."), Classes = { @"muted" }, FontSize = 12 },
                filters,
                header,
                _list,
                _count,
                bottom,
            ]);
            return new Border { Classes = { @"overlay" }, Padding = new Thickness(14, 12), Child = panel };
        }

        async Task LoadAsync()
        {
            _count.Text = L.T("Verlauf wird gelesen …");
            IReadOnlyList<McpLogEntry> all;
            try
            {
                all = await Task.Run(() => _history.Read(DateTime.MinValue, DateTime.MaxValue, null, null));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (!IsClosed) Status(L.F("Der Verlauf ließ sich nicht lesen: {0}", e.Message), error: true);
                all = [];
            }
            if (IsClosed) return;
            _all = all;
            _updating = true;
            try
            {
                _client.ItemsSource = new[] { L.T("Alle Programme") }.Concat(Distinct(all.Select(e => e.Client))).ToList();
                _tool.ItemsSource = new[] { L.T("Alle Werkzeuge") }.Concat(Distinct(all.Select(e => e.Tool))).ToList();
                _client.SelectedIndex = 0;
                _tool.SelectedIndex = 0;
            }
            finally { _updating = false; }
            Filter();
        }

        static IEnumerable<string> Distinct(IEnumerable<string> values)
            => values.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);

        /// <summary>Zeigt die Einträge nach den Filtern, neueste zuerst.</summary>
        void Filter()
        {
            if (_updating) return;
            string? client = _client.SelectedIndex > 0 ? _client.SelectedItem as string : null;
            string? tool = _tool.SelectedIndex > 0 ? _tool.SelectedItem as string : null;
            int days = PeriodDays[Math.Clamp(_period.SelectedIndex, 0, PeriodDays.Length - 1)];
            DateTime from = days == 0 ? DateTime.MinValue : _utcNow().AddDays(-days);
            _shown = _all.Where(e => e.Utc >= from
                    && (client == null || string.Equals(e.Client, client, StringComparison.OrdinalIgnoreCase))
                    && (tool == null || string.Equals(e.Tool, tool, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(e => e.Utc).ToList();
            _list.ItemsSource = _shown.Select(Line).ToList();
            _count.Text = _shown.Count == 1 ? L.T("1 Eintrag") : L.F("{0} Einträge", _shown.Count.ToString(@"N0", FileColumns.Culture));
            _export.IsEnabled = _shown.Count > 0;
        }

        static string Line(McpLogEntry e)
        {
            var parts = new List<string>
            {
                DateTime.SpecifyKind(e.Utc, DateTimeKind.Utc).ToLocalTime().ToString(@"G", FileColumns.Culture),
                e.Client,
                e.Tool,
            };
            string where = e.Paths.Count > 0 ? string.Join(@", ", e.Paths) : e.Query ?? "";
            if (where.Length > 0) parts.Add(where);
            if (e.Hits is int hits) parts.Add(hits == 1 ? L.T("1 Treffer") : L.F("{0} Treffer", hits));
            parts.Add(L.F("{0} ms", e.Ms));
            parts.Add(ResultText(e.Result));
            if (e.Plan != null) parts.Add(e.Plan);
            if (e.Decision != null) parts.Add(DecisionText(e.Decision));
            return string.Join(@"  ·  ", parts);
        }

        static string ResultText(string r) => r switch
        {
            McpLogEntry.Ok => L.T("ok"),
            McpLogEntry.Denied => L.T("abgelehnt"),
            McpLogEntry.Failed => L.T("fehlgeschlagen"),
            _ => r,
        };

        static string DecisionText(string d) => d switch
        {
            @"proposed" => L.T("vorgeschlagen"),
            @"waiting" => L.T("wartet"),
            @"running" => L.T("läuft"),
            @"done" or @"executed" => L.T("ausgeführt"),
            @"partial" => L.T("teilweise ausgeführt"),
            @"rejected" => L.T("abgelehnt"),
            @"expired" => L.T("abgelaufen"),
            _ => d,
        };

        /// <summary>„Als CSV exportieren …“: die gezeigten Zeilen, geschrieben im Hintergrund (UTF-8 mit BOM, damit Tabellenprogramme Umlaute lesen).</summary>
        async Task ExportAsync()
        {
            if (_shown.Count == 0) return;
            string? path;
            try { path = await PickPath(@"MCP-Verlauf.csv"); }
            catch (Exception e)
            {
                // der Dateidialog des Systems scheiterte: nichts geschrieben
                Trace.TraceWarning(@"McpHistoryWindow: pick " + e.GetType().Name);
                path = null;
            }
            if (path == null || IsClosed) return;
            string csv = McpHistory.ToCsv(_shown);
            try
            {
                await Task.Run(() => File.WriteAllText(path, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)));
                if (!IsClosed) Status(L.F("Gespeichert: {0}", path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (!IsClosed) Status(L.F("Die Datei ließ sich nicht schreiben: {0}", e.Message), error: true);
            }
        }

        void Status(string text, bool error = false)
        {
            _status.Text = text;
            _status.Classes.Set(@"error", error);
        }
    }
}
