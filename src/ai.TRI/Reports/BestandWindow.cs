using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Aitri.Inbox;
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
    /// Bestandsauswertung (Konzept „Daten aus Belegen“, Stufe D): sucht die PDFs unter der Archivwurzel eines Belegeingang-Jobs (Dubletten:
    /// gleicher Inhalt an mehreren Orten), schätzt die Kosten vor dem Start (Dokumente, Tokens, Preis, Monatslimit), fragt die eigene Zustimmung
    /// für das Senden der Archivtexte, wertet in Häppchen aus (Anzahl und Budget je Lauf, jederzeit anhaltbar, setzt beim nächsten offenen
    /// Dokument fort) und zeigt die Ergebnisse als Prüfliste: einzeln übernehmen oder verwerfen, alle sicheren gesammelt übernehmen. Erst die
    /// Übernahme schreibt in die Belegdaten (Aufgaben, Übersichten und Zählerstände folgen daraus). Dateien werden nie geändert.
    /// </summary>
    public sealed class BestandWindow : Window
    {
        /// <summary>Filter der Liste.</summary>
        internal enum View { Proposals, Safe, Open, NoText, Failed, Taken, Rejected, Duplicates, All }

        readonly ITasksWindowHost _host;
        readonly ComboBox _jobBox = new() { MinWidth = 220 };
        readonly ComboBox _viewBox = new() { MinWidth = 200 };
        readonly NumericUpDown _countBox = new() { Minimum = 1, Maximum = 5000, Value = 50, Increment = 10, FormatString = "0", Width = 130 };
        readonly TextBox _budgetBox = new() { Width = 90, PlaceholderText = L.T("ohne") };
        readonly TextBlock _estimate = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
        readonly TextBlock _consent = new() { TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
        readonly ListBox _list = new();
        readonly TextBlock _detail = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 48 };
        readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 18 };
        readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 1, Height = 6, IsVisible = false };
        readonly Button _scanButton = new() { Content = L.T("Archiv _durchsuchen") };
        readonly Button _consentButton = new() { Content = L.T("_Zustimmung erteilen …") };
        readonly Button _runButton = new() { Content = L.T("_Auswerten starten") };
        readonly Button _stopButton = new() { Content = L.T("An_halten"), IsEnabled = false };
        readonly Button _takeButton = new() { Content = L.T("Ü_bernehmen") };
        readonly Button _takeSafeButton = new() { Content = L.T("Alle _sicheren übernehmen") };
        readonly Button _rejectButton = new() { Content = L.T("_Verwerfen") };
        readonly Button _retryButton = new() { Content = L.T("_Erneut versuchen") };
        readonly Button _viewButton = new() { Content = L.T("Ansehen (F_3)") };
        readonly Button _exportButton = new() { Content = L.T("Dubletten als _CSV …") };
        List<InboxJob> _jobs = [];
        IReadOnlyList<BestandEntry> _all = [];
        List<BestandEntry> _shown = [];
        CancellationTokenSource? _cts;
        int _busy;

        public BestandWindow(ITasksWindowHost host)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            Title = L.T("Bestand auswerten");
            Width = 1200;
            Height = 760;
            MinWidth = 700;
            MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (Application.Current?.TryFindResource(@"AitriWindowBackground", out object? bg) == true && bg is IBrush b) Background = b;

            foreach (string v in new[]
            {
                L.T("Prüfliste (Vorschläge)"), L.T("Nur sichere Vorschläge"), L.T("Offen"), L.T("Ohne Text"), L.T("Fehler"), L.T("Übernommen"),
                L.T("Verworfen"), L.T("Dubletten"), L.T("Alle"),
            }) _viewBox.Items.Add(v);
            _viewBox.SelectedIndex = 0;
            AutomationProperties.SetName(_jobBox, L.T("Job"));
            AutomationProperties.SetName(_viewBox, L.T("Anzeigen"));
            AutomationProperties.SetName(_countBox, L.T("Dokumente je Lauf"));
            AutomationProperties.SetName(_budgetBox, L.T("Budget je Lauf in USD"));
            AutomationProperties.SetName(_list, L.T("Dokumente des Bestands"));
            _jobBox.SelectionChanged += (_, _) => Run(ReloadAsync);
            _viewBox.SelectionChanged += (_, _) => ShowList();
            _list.SelectionChanged += (_, _) => ShowDetail();
            _list.DoubleTapped += (_, _) => Run(ViewAsync);
            _scanButton.Click += (_, _) => Run(ScanAsync);
            _consentButton.Click += (_, _) => Run(ConsentAsync);
            _runButton.Click += (_, _) => Run(RunAsync);
            _stopButton.Click += (_, _) => _cts?.Cancel();
            _takeButton.Click += (_, _) => Run(TakeAsync);
            _takeSafeButton.Click += (_, _) => Run(TakeSafeAsync);
            _rejectButton.Click += (_, _) => Run(() => SetStateAsync(BestandState.Rejected));
            _retryButton.Click += (_, _) => Run(() => SetStateAsync(BestandState.Open));
            _viewButton.Click += (_, _) => Run(ViewAsync);
            _exportButton.Click += (_, _) => Run(ExportAsync);

            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
            head.Children.Add(new Label { Content = L.T("_Job"), Target = _jobBox, VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(_jobBox);
            head.Children.Add(_scanButton);
            head.Children.Add(_consentButton);
            head.Children.Add(new Label { Content = L.T("Dokumente je _Lauf"), Target = _countBox, VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(_countBox);
            head.Children.Add(new Label { Content = L.T("B_udget (USD)"), Target = _budgetBox, VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(_budgetBox);
            head.Children.Add(_runButton);
            head.Children.Add(_stopButton);

            var top = new StackPanel { Spacing = 2 };
            top.Children.Add(head);
            top.Children.Add(_estimate);
            top.Children.Add(_consent);
            top.Children.Add(_progress);
            var filter = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 6) };
            filter.Children.Add(new Label { Content = L.T("A_nzeigen"), Target = _viewBox, VerticalAlignment = VerticalAlignment.Center });
            filter.Children.Add(_viewBox);
            top.Children.Add(filter);
            DockPanel.SetDock(top, Dock.Top);

            var hint = new TextBlock
            {
                Text = L.T("Nichts wird ohne Prüfung gespeichert: erst „Übernehmen“ schreibt in die Belegdaten. Dateien werden nie geändert. F3: ansehen · F5: neu laden · Esc: schließen"),
                TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 6, 0, 0), Classes = { "muted" },
            };
            DockPanel.SetDock(hint, Dock.Bottom);
            _status.Margin = new Thickness(0, 6, 0, 0);
            DockPanel.SetDock(_status, Dock.Bottom);
            var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            foreach (Button x in new[] { _takeButton, _takeSafeButton, _rejectButton, _retryButton, _viewButton, _exportButton })
            {
                x.Margin = new Thickness(0, 0, 8, 4);
                buttons.Children.Add(x);
            }
            DockPanel.SetDock(buttons, Dock.Bottom);
            var detail = new Border { Child = _detail, Padding = new Thickness(6), Margin = new Thickness(0, 6, 0, 0), BorderThickness = new Thickness(1), BorderBrush = Brushes.Gray };
            DockPanel.SetDock(detail, Dock.Bottom);

            var root = new DockPanel { Margin = new Thickness(10) };
            root.Children.Add(top);
            root.Children.Add(hint);
            root.Children.Add(_status);
            root.Children.Add(buttons);
            root.Children.Add(detail);
            root.Children.Add(_list);
            Content = root;

            AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
            Opened += (_, _) => _jobBox.Focus(NavigationMethod.Tab);
            Closing += (_, _) => _cts?.Cancel();
            LoadJobs();
            UpdateButtons();
            if (_jobs.Count == 0) Ready = true;
        }

        // ---- für Tests ----

        internal bool Idle => _busy == 0 && Ready;
        internal bool Ready { get; private set; }
        internal string Status => _status.Text ?? "";
        internal string EstimateText => _estimate.Text ?? "";
        internal ListBox List => _list;
        internal IReadOnlyList<BestandEntry> Shown => _shown;
        internal void SetView(View v) => _viewBox.SelectedIndex = (int)v;
        internal void SetCount(int n) => _countBox.Value = n;
        internal Func<Task<string?>>? PickFile { get; set; }   // Tests: statt des Dateidialogs
        internal Func<Task<bool>>? AskConsent { get; set; }    // Tests: statt der Rückfrage
        internal Task ScanForTestAsync() => ScanAsync();
        internal Task RunForTestAsync() => RunAsync();
        internal Task ConsentForTestAsync() => ConsentAsync();
        internal Task TakeForTestAsync() => TakeAsync();
        internal Task TakeSafeForTestAsync() => TakeSafeAsync();
        internal Task SetStateForTestAsync(BestandState s) => SetStateAsync(s);
        internal Task ExportForTestAsync() => ExportAsync();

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

        InboxJob? Job => _jobBox.SelectedIndex is int i && i >= 0 && i < _jobs.Count ? _jobs[i] : null;

        void LoadJobs()
        {
            _jobs = _host.Services.Jobs?.All().OfType<InboxJob>().OrderBy(j => j.Name, StringComparer.CurrentCultureIgnoreCase).ToList() ?? [];
            _jobBox.Items.Clear();
            foreach (InboxJob j in _jobs) _jobBox.Items.Add(j.Name);
            if (_jobs.Count == 0)
            {
                ShowStatus(L.T("Es gibt noch keinen Belegeingang-Job – die Archivwurzel und die KI-Route kommen aus einem Job."), error: true);
                return;
            }
            _jobBox.SelectedIndex = 0;
        }

        SenderList Senders(InboxJob job)
        {
            JobStore? jobs = _host.Services.Jobs;
            return jobs == null ? new SenderList() : JobSenders.For(job, jobs.DirOf(job.Name)).Load();
        }

        BestandRunner? Runner(InboxJob job, DocStore docs)
            => _host.Services.Ki is { } ki && _host.Services.Documents is { } reader ? new BestandRunner(ki, docs, reader, job, Senders(job)) : null;

        /// <summary>Liest die Liste, die Schätzung und den Stand der Zustimmung neu (im Hintergrund).</summary>
        async Task ReloadAsync()
        {
            if (_host.Docs is not { } docs)
            {
                ShowStatus(L.T("Die Bestandsauswertung gibt es hier nicht (kein Einstellungsort zum Schreiben)."), error: true);
                Ready = true;
                return;
            }
            InboxJob? job = Job;
            _busy++;
            try
            {
                (IReadOnlyList<BestandEntry> all, string estimate, string consent) = await Task.Run(() =>
                {
                    IReadOnlyList<BestandEntry> list = docs.Bestand();
                    if (job == null) return (list, "", "");
                    if (Runner(job, docs) is not { } runner) return (list, L.T("Für die Auswertung fehlt die KI oder der Dokumentleser."), "");
                    string est = list.Count == 0 ? L.T("Noch nichts gesucht – zuerst „Archiv durchsuchen“.") : runner.Estimate().Describe();
                    string cons = runner.Check() switch
                    {
                        KiGateResult.Allowed => L.T("Zustimmung für das Senden der Archivtexte liegt vor."),
                        KiGateResult.Denied => L.T("Für das Senden der Archivtexte fehlt die Zustimmung (eigene, unabhängig vom Belegeingang)."),
                        KiGateResult.LimitReached => L.T("Das Monatslimit für KI-Anfragen ist erreicht."),
                        _ => L.T("Für diesen Job ist kein KI-Anbieter eingerichtet."),
                    };
                    return (list, est, cons);
                });
                _all = all;
                _estimate.Text = estimate;
                _consent.Text = consent;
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
            View v = (View)Math.Max(0, _viewBox.SelectedIndex);
            _shown = _all.Where(e => v switch
            {
                View.Proposals => e.State == BestandState.Proposed,
                View.Safe => e.State == BestandState.Proposed && e.Safe,
                View.Open => e.State == BestandState.Open,
                View.NoText => e.State == BestandState.NoText,
                View.Failed => e.State == BestandState.Failed,
                View.Taken => e.State is BestandState.Taken or BestandState.Known,
                View.Rejected => e.State == BestandState.Rejected,
                View.Duplicates => e.Others.Count > 0,
                _ => true,
            }).ToList();
            string root = Job?.ArchiveRoot ?? "";
            var items = new List<Control>();
            foreach (BestandEntry e in _shown)
            {
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions(@"360,110,180,170,100,100,60,*") };
                string[] cells =
                [
                    Relative(root, e.Path) + (e.Others.Count > 0 ? " (+" + e.Others.Count.ToString(CultureInfo.CurrentCulture) + ")" : ""),
                    StateName(e.State), e.Sender ?? "", e.Data == null ? "" : DocTypes.TypeName(e.Data.Type),
                    e.Data?.Value(@"belegdatum") is { } d ? Day(d) : "", e.Data?.Value(@"brutto") is { } a ? Money(a) : "",
                    e.State == BestandState.Proposed ? (e.Safe ? L.T("ja") : L.T("prüfen")) : "", e.Message,
                ];
                for (int i = 0; i < cells.Length; i++)
                {
                    var tb = new TextBlock { Text = cells[i], TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0), TextAlignment = i == 5 ? TextAlignment.Right : TextAlignment.Left };
                    Grid.SetColumn(tb, i);
                    g.Children.Add(tb);
                }
                AutomationProperties.SetName(g, string.Join(", ", cells.Where(c => c.Length > 0)));
                items.Add(g);
            }
            _list.ItemsSource = items;
            _list.SelectedIndex = items.Count > 0 ? 0 : -1;
            int proposed = _all.Count(e => e.State == BestandState.Proposed);
            int safe = _all.Count(e => e.State == BestandState.Proposed && e.Safe);
            _takeSafeButton.Content = L.F("Alle _sicheren übernehmen ({0})", safe);
            if (_all.Count > 0 && _cts == null)
                ShowStatus(L.F("{0} Dokumente im Bestand · {1} offen · {2} in der Prüfliste ({3} sicher) · {4} übernommen · {5} ohne Text · {6} Fehler · {7} Dublettengruppen",
                    _all.Count, _all.Count(e => e.State == BestandState.Open), proposed, safe, _all.Count(e => e.State is BestandState.Taken or BestandState.Known),
                    _all.Count(e => e.State == BestandState.NoText), _all.Count(e => e.State == BestandState.Failed), _all.Count(e => e.Others.Count > 0)), error: false);
            ShowDetail();
        }

        BestandEntry? Current => _list.SelectedIndex is int i && i >= 0 && i < _shown.Count ? _shown[i] : null;

        void ShowDetail()
        {
            UpdateButtons();
            if (Current is not { } e)
            {
                _detail.Text = "";
                return;
            }
            var lines = new List<string> { e.Path };
            lines.AddRange(e.Others.Select(o => L.F("Gleicher Inhalt auch: {0}", o)));
            if (e.Sender != null) lines.Add(L.F("Absender: {0}", e.Sender));
            lines.AddRange(DocDataText.Lines(e.Data, e.Data == null && e.Message.Length > 0 ? e.Message : null));
            if (e.CostUsd is { } c) lines.Add(L.F("Kosten der Anfrage: {0} USD", c.ToString(@"N4", CultureInfo.CurrentCulture)));
            _detail.Text = string.Join("\n", lines);
        }

        void UpdateButtons()
        {
            bool running = _cts != null;
            BestandEntry? e = Current;
            _scanButton.IsEnabled = !running && Job != null;
            _consentButton.IsEnabled = !running && Job != null;
            _runButton.IsEnabled = !running && Job != null && _all.Any(x => BestandRunner.Sendable(x, Job.SendPageImages));
            _stopButton.IsEnabled = running;
            _takeButton.IsEnabled = !running && e is { State: BestandState.Proposed };
            _takeSafeButton.IsEnabled = !running && _all.Any(x => x.State == BestandState.Proposed && x.Safe);
            _rejectButton.IsEnabled = !running && e is { State: BestandState.Proposed or BestandState.Failed or BestandState.Open };
            _retryButton.IsEnabled = !running && e is { State: BestandState.Failed or BestandState.Rejected or BestandState.NoText };
            _viewButton.IsEnabled = e != null;
            _exportButton.IsEnabled = _all.Any(x => x.Others.Count > 0);
        }

        void ShowStatus(string text, bool error)
        {
            _status.Text = text;
            _status.Classes.Set("error", error);
        }

        static string Relative(string root, string path)
        {
            string r = root.TrimEnd('/', '\\');
            return r.Length > 0 && path.StartsWith(r, StringComparison.OrdinalIgnoreCase) && path.Length > r.Length + 1 ? path.Substring(r.Length + 1) : path;
        }

        static string Day(string iso)
            => DateTime.TryParseExact(iso, @"yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d) ? d.ToString(@"d", CultureInfo.CurrentCulture) : iso;

        static string Money(string v)
            => decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal m) ? m.ToString(@"N2", CultureInfo.CurrentCulture) : v;

        internal static string StateName(BestandState s) => s switch
        {
            BestandState.Open => L.T("offen"),
            BestandState.NoText => L.T("ohne Text"),
            BestandState.Known => L.T("schon erfasst"),
            BestandState.Failed => L.T("Fehler"),
            BestandState.Proposed => L.T("Vorschlag"),
            BestandState.Taken => L.T("übernommen"),
            _ => L.T("verworfen"),
        };

        /// <summary>Archiv durchsuchen: PDFs, Prüfsummen, Text lesen (nur lokal), in die Liste aufnehmen. Anhaltbar.</summary>
        async Task ScanAsync()
        {
            if (Job is not { } job || _host.Docs is not { } docs) return;
            if (_host.Services.Documents is not { } reader)
            {
                ShowStatus(L.T("Für die Auswertung fehlt die KI oder der Dokumentleser."), error: true);
                return;
            }
            if (string.IsNullOrWhiteSpace(job.ArchiveRoot))
            {
                ShowStatus(L.T("Der Job hat keine Archivwurzel."), error: true);
                return;
            }
            using CancellationTokenSource cts = Begin();
            try
            {
                var progress = new Progress<BestandProgress>(Report);
                int maxPages = Math.Max(1, job.Naming?.MaxPages ?? 1);
                BestandMergeResult r = await Task.Run(async () =>
                {
                    IReadOnlyList<BestandFound> found = await BestandScan.ScanAsync(job.ArchiveRoot, job.Excluded, reader, maxPages, docs.BestandGet,
                        sha => docs.Get(sha) != null, progress, cts.Token);
                    return docs.BestandMerge(found);
                });
                End();
                await ReloadAsync();
                ShowStatus(L.F("Suche fertig: {0} neu, {1} schon bekannt, {2} bereits in den Belegdaten, {3} Dublettengruppen.", r.Added, r.Updated, r.Known, r.DuplicateGroups), error: false);
            }
            catch (OperationCanceledException)
            {
                End();
                ShowStatus(L.T("Suche angehalten – nichts übernommen."), error: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                End();
                ShowStatus(e.Message, error: true);
            }
            finally
            {
                End();   // auch bei unerwarteten Fehlern wieder bedienbar
            }
        }

        /// <summary>Eigene Zustimmung für das Senden der Archivtexte (Kennung <see cref="BestandRunner.ConsentId"/>).</summary>
        async Task ConsentAsync()
        {
            if (Job is not { } job || _host.Services.Ki is not { } ki) return;
            JobPreauth needs = job.Needs(ki.Settings);
            if (needs.ProviderId.Length == 0)
            {
                ShowStatus(L.T("Für diesen Job ist kein KI-Anbieter eingerichtet."), error: true);
                return;
            }
            KiData sends = BestandRequest.Sends(job.SendPageImages);
            bool ok;
            if (AskConsent != null) ok = await AskConsent();
            else
            {
                string send = ki.DescribeSend(KiFeature.Inbox, sends, job.Route);
                string details = L.T("Gesendet wird je Dokument des Archivs (nicht nur des Eingangs) der Text der ersten Seiten, der Dateiname und die Absenderliste – ohne Ordnerpfade. Seitenbilder nur, wenn der Job „Seitenbilder senden“ hat. Diese Zustimmung gilt nur für die Bestandsauswertung dieses Jobs.");
                ok = await OverlayWindow.ShowAsync(this, new PreauthDialog(send, details, false, false)) is true;
            }
            if (!ok) return;
            try
            {
                await Task.Run(() => ki.Gate.Confirm(new KiConsent(KiFeature.Inbox, needs.ProviderId, sends, DateTime.UtcNow, BestandRunner.ConsentId(job))));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ShowStatus(L.F("Die Erlaubnis ließ sich nicht speichern: {0}", e.Message), error: true);
                return;
            }
            await ReloadAsync();
            ShowStatus(L.T("Zustimmung gespeichert."), error: false);
        }

        /// <summary>Ein Lauf: höchstens „Dokumente je Lauf“, bis zum Budget; Anhalten wirkt zwischen zwei Dokumenten.</summary>
        async Task RunAsync()
        {
            if (Job is not { } job || _host.Docs is not { } docs || Runner(job, docs) is not { } runner) return;
            decimal? budget = null;
            string b = (_budgetBox.Text ?? "").Trim();
            if (b.Length > 0)
            {
                if (!decimal.TryParse(b, NumberStyles.Number, CultureInfo.CurrentCulture, out decimal v) || v <= 0)
                {
                    ShowStatus(L.T("Das Budget ist keine positive Zahl."), error: true);
                    return;
                }
                budget = v;
            }
            int max = (int)(_countBox.Value ?? 50);
            KiGateResult g = await Task.Run(runner.Check);
            if (g == KiGateResult.Denied)
            {
                await ConsentAsync();
                g = await Task.Run(runner.Check);
                if (g != KiGateResult.Allowed) return;
            }
            if (g != KiGateResult.Allowed)
            {
                ShowStatus(new KiBlockedException(g).Message, error: true);
                return;
            }
            BestandRunResult r;
            using (CancellationTokenSource cts = Begin())
            {
                try
                {
                    r = await Task.Run(() => runner.RunAsync(max, budget, new Progress<BestandProgress>(Report), cts.Token));
                }
                finally
                {
                    End();
                }
            }
            await ReloadAsync();
            string text = L.F("Lauf fertig: {0} Vorschläge, {1} Fehler, {2} ohne Text, Kosten ca. {3} USD, noch offen: {4}.", r.Proposed, r.Failed, r.NoText,
                r.CostUsd.ToString(@"N2", CultureInfo.CurrentCulture), r.Remaining);
            if (r.Stop != null) text += " " + L.F("Beendet: {0}", r.Stop);
            ShowStatus(text, error: r.Stop != null && r.Stop != L.T("angehalten") && !r.Stop.StartsWith(L.T("Budget"), StringComparison.Ordinal));
        }

        CancellationTokenSource Begin()
        {
            _cts = new CancellationTokenSource();
            _busy++;
            _progress.IsVisible = true;
            _progress.Value = 0;
            UpdateButtons();
            return _cts;
        }

        void End()
        {
            if (_cts == null) return;
            _cts = null;
            _busy--;
            _progress.IsVisible = false;
            UpdateButtons();
        }

        void Report(BestandProgress p)
        {
            _progress.Maximum = Math.Max(1, p.Total);
            _progress.Value = p.Done;
            ShowStatus(p.Step + ": " + p.Done.ToString(CultureInfo.CurrentCulture) + " / " + p.Total.ToString(CultureInfo.CurrentCulture)
                + (p.Current != null ? " – " + p.Current : "") + (p.CostUsd > 0 ? " – " + L.F("Kosten ca. {0} USD", p.CostUsd.ToString(@"N2", CultureInfo.CurrentCulture)) : ""), error: false);
        }

        async Task TakeAsync()
        {
            if (Current is not { State: BestandState.Proposed } e || _host.Docs is not { } docs) return;
            string job = Job?.Name ?? "";
            bool ok = await Task.Run(() => docs.BestandTake(e.Sha, job));
            int at = _list.SelectedIndex;
            await ReloadAsync();
            if (_list.ItemCount > 0) _list.SelectedIndex = Math.Min(at, _list.ItemCount - 1);
            ShowStatus(ok ? L.F("Übernommen: {0}", FsPath.Name(e.Path)) : L.T("Der Vorschlag ist nicht mehr da."), error: !ok);
        }

        async Task TakeSafeAsync()
        {
            if (_host.Docs is not { } docs) return;
            string job = Job?.Name ?? "";
            int n = await Task.Run(() => BestandRunner.TakeAllSafe(docs, job));
            await ReloadAsync();
            ShowStatus(L.F("{0} sichere Vorschläge übernommen.", n), error: false);
        }

        async Task SetStateAsync(BestandState state)
        {
            if (Current is not { } e || _host.Docs is not { } docs) return;
            int at = _list.SelectedIndex;
            await Task.Run(() => docs.BestandSetState(e.Sha, state));
            await ReloadAsync();
            if (_list.ItemCount > 0) _list.SelectedIndex = Math.Min(at, _list.ItemCount - 1);
        }

        async Task ViewAsync()
        {
            if (Current is not { } e) return;
            string path = new[] { e.Path }.Concat(e.Others).FirstOrDefault(File.Exists) ?? e.Path;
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
            ReportTable t = BestandRunner.Duplicates(_all);
            if (t.Rows.Count == 0) return;
            string? path = PickFile != null ? await PickFile() : await PickAsync(t.Title);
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

        async Task<string?> PickAsync(string title)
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
