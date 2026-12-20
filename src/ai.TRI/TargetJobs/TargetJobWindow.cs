using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Aitri.Views
{
    /// <summary>
    /// Eine Zeile der Liste: der Job, sein Zustand, Stand je Ziel, läuft er gerade. <paramref name="Reasons"/>: je nicht bestätigtem Ziel (Id) der
    /// Grund, wie ihn der Lauf nennt (bei „sichern“; ein Spiegel erklärt die Bestätigung selbst).
    /// </summary>
    public sealed record TargetJobRow(TargetJob Job, JobStatus? Status, IReadOnlyList<TargetRunState> Targets, bool Busy, bool FullPending = false,
        IReadOnlyDictionary<string, string>? Reasons = null, SecretState? Secret = null)
    {
        /// <summary>
        /// Bei „sichern“ mit verschlüsselten Zielen: fehlt das Kennwort auf diesem Rechner oder ist es nicht lesbar? Dann der Text für die Liste
        /// (Spec 4.5), sonst null. <see cref="Secret"/> null = nicht gelesen (kein verschlüsseltes Ziel oder Lesefehler).
        /// </summary>
        public string? SecretText => Secret switch
        {
            SecretState.Missing => L.T("Kennwort fehlt – „Kennwort eingeben …“ mit dem Kennwort vom Notfallblatt"),
            SecretState.Unreadable => L.T("Kennwort auf diesem Rechner nicht lesbar – „Kennwort eingeben …“ mit dem Kennwort vom Notfallblatt"),
            _ => null,
        };

        /// <summary>
        /// Die Ziele, die vor dem nächsten echten Lauf bestätigt werden müssen (R4; bei „sichern“ nur verschlüsselte: Notfallblatt) – ein Lauf
        /// ohne Fenster lässt sie aus.
        /// </summary>
        public IReadOnlyList<TargetUnconfirmed> Unconfirmed { get; } = Job.Targets.Where(t => !Job.IsConfirmed(t))
            .Select(t => new TargetUnconfirmed(t.Id, TargetJob.DisplayName(t), t.Confirmed.Length > 0, Job is BackupJobDefinition,
                Reasons != null && Reasons.TryGetValue(t.Id, out string? why) ? why : null)).ToList();

        /// <summary>Kopfzeile: Name, bei einem Lauf „läuft …“.</summary>
        public string Head => Busy ? L.F("{0} – läuft …", Job.Name) : Job.Name;

        /// <summary>Quellen → Ziele.</summary>
        public string Route => L.F("{0}  →  {1}", string.Join(", ", Job.Sources.Select(s => s.Name.Length > 0 ? s.Name : s.Path)),
            string.Join(", ", Job.Targets.Select(t => t.Name)));

        /// <summary>Letzter Lauf und Zeitplan.</summary>
        public string Last => L.F("{0} · {1}", Status?.LastRunUtc is DateTime t
            ? L.F("zuletzt {0}: {1}", t.ToLocalTime().ToString("g", CultureInfo.CurrentCulture), OutcomeText(Status.LastOutcome))
            : L.T("noch nie gelaufen"), ScheduleText(Job));

        internal static string OutcomeText(string outcome) => outcome switch
        {
            nameof(RunOutcome.Done) => L.T("in Ordnung"),
            nameof(RunOutcome.DoneWithErrors) => L.T("mit Fehlern oder Warnungen"),
            nameof(RunOutcome.Busy) => L.T("lief schon"),
            nameof(RunOutcome.InvalidJob) => L.T("ungültig"),
            "" => L.T("unbekannt"),
            _ => L.T("gescheitert"),
        };

        internal static string ScheduleText(JobDefinition j) => j.Schedule.Kind switch
        {
            ScheduleKind.EveryMinutes => L.F("alle {0} Minuten", j.Schedule.Minutes),
            ScheduleKind.DailyAt => L.F("täglich um {0}", j.Schedule.At.ToString(@"HH\:mm", CultureInfo.InvariantCulture)),
            ScheduleKind.AtLogon => L.T("beim Anmelden"),
            _ => j.RunOnAppStart ? L.T("beim Öffnen von ai.TRI") : L.T("ohne Zeitplan"),
        };
    }

    /// <summary>
    /// Ein noch nicht bestätigtes Ziel (R4): neu (nie bestätigt) oder seit der Bestätigung an Ort bzw. Quellen geändert. <paramref name="Sheet"/>:
    /// verschlüsseltes Ziel von „sichern“ – bestätigt wird das Notfallblatt. <paramref name="Reason"/>: Grund vom Lauf (null = der des Spiegels).
    /// </summary>
    public sealed record TargetUnconfirmed(string TargetId, string Name, bool Changed, bool Sheet = false, string? Reason = null)
    {
        /// <summary>Kurz für die Liste.</summary>
        public string Text => Sheet ? L.F("{0}: Notfallblatt nicht bestätigt", Name) : L.F("{0}: nicht bestätigt", Name);

        /// <summary>Warum, und was zu tun ist (Tooltip, Detail, Bildschirmleser).</summary>
        public string Why => Reason ?? ((Changed
            ? L.T("Ort oder Quellen haben sich seit der Bestätigung geändert.")
            : L.T("Neues Ziel – noch nie bestätigt."))
            + " " + L.T("Ein Spiegel löscht am Ziel, was nicht in der Quelle ist: Ein echter Lauf (auch nach Zeitplan) lässt dieses Ziel aus, bis „Jetzt ausführen“ einen Probelauf gezeigt hat und er bestätigt ist."));
    }

    /// <summary>
    /// Fenster der Jobs mit Zielen, eines je Art (<see cref="ITargetJobHost.Kind"/>; Texte aus <see cref="TargetJobTexts"/>): „Daten verteilen ›
    /// Spiegeln“ (Plan U4) bzw. „Resilienz › Daten sichern“ (Spec 4.12). Die Jobs der Art mit letztem Lauf und Zeitplan, darunter der Stand je
    /// Ziel. Neu, Bearbeiten
    /// (<see cref="TargetJobDialog"/>), Jetzt ausführen und Abgleichlauf (Lauf mit Laufoptionen in diesem Prozess über die Warteschlange, E18:
    /// Fortschritt dort, „Abbrechen“ bricht ihn ab), Probelauf (zeigt, was ein Lauf täte, ohne etwas zu ändern; abbrechbar), Löschen, Protokoll und
    /// Zielordner öffnen. Die Liste folgt den Läufen von selbst.
    /// Erstlauf-Bestätigung (R4): Hat der Job unbestätigte Ziele, starten „Jetzt ausführen“ und „Abgleichlauf“ zuerst einen Probelauf für sie
    /// und zeigen <see cref="TargetConfirmDialog"/>; erst nach „Bestätigen“ wird der Fingerabdruck gespeichert (nur wenn er noch dem des
    /// Probelaufs entspricht) und der Lauf gestartet. Die Liste nennt unbestätigte Ziele mit Grund.
    /// „sichern“: Zeitreise-Ziele laufen ohne Probelauf und ohne Bestätigung (U10; der Lauf von Hand richtet ein neues Ziel ein, F1); ein
    /// verschlüsseltes Ziel ohne bestätigtes Notfallblatt lässt der Lauf aus (Grund vom Host). Die Zielzeile nennt die Ablage, bei
    /// verschlüsselten Zielen Zahl und letzten Stand.
    /// </summary>
    public sealed partial class TargetJobWindow : Window
    {
        readonly ITargetJobHost _host;
        readonly TargetJobTexts _texts;
        readonly ListBox _list = new();
        readonly TextBlock _detail = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 36 };
        readonly TextBox _dry = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, FontFamily = new FontFamily(@"Consolas, Menlo, monospace"), IsVisible = false, Height = 220 };
        readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 18 };
        readonly Button _new = new() { Content = L.T("_Neu …") };
        readonly Button _edit = new() { Content = L.T("_Bearbeiten …") };
        readonly Button _run = new() { Content = L.T("_Jetzt ausführen") };
        readonly Button _dryRun = new() { Content = L.T("_Probelauf") };
        readonly Button _full = new() { Content = L.T("_Abgleichlauf") };
        readonly Button _accounts = new() { Content = L.T("_Konten …") };
        readonly Button _cancel = new() { Content = L.T("Abbre_chen"), IsEnabled = false };
        readonly Button _delete = new() { Content = L.T("_Löschen …") };
        readonly Button _log = new() { Content = L.T("Pr_otokoll öffnen") };
        readonly Button _target = new() { Content = L.T("_Ziel öffnen") };
        readonly Button _close = new() { Content = L.T("_Schließen") };
        IReadOnlyList<TargetJobRow> _rows = [];
        CancellationTokenSource? _dryCts;
        // Läufe im Infobereich-Prozess melden sich hier nicht: die Liste liest sich deshalb auch regelmäßig neu
        readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(15) };
        bool _closed, _loading, _reload;
        // ein Start von Hand läuft (Laden, Probelauf, Bestätigung, Speichern, Starten): kein zweiter Klick dazwischen
        bool _starting;

        public TargetJobWindow(ITargetJobHost host)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _texts = TargetJobTexts.For(host.Kind);
            Title = _texts.WindowTitle;
            Width = 980;
            Height = 680;
            MinWidth = 640;
            MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (Application.Current?.TryFindResource(@"AitriWindowBackground", out object? bg) == true && bg is IBrush b) Background = b;

            AutomationProperties.SetName(_list, _texts.ListName);
            AutomationProperties.SetName(_dry, L.T("Probelauf"));
            _list.ItemTemplate = new FuncDataTemplate<TargetJobRow>((r, _) =>
            {
                var s = new StackPanel { Margin = new Thickness(2, 3) };
                if (r == null) return s;
                s.Children.Add(new TextBlock { Text = r.Head, FontWeight = FontWeight.SemiBold });
                s.Children.Add(new TextBlock { Text = r.Route, TextTrimming = TextTrimming.CharacterEllipsis });
                s.Children.Add(new TextBlock { Text = r.Last, FontSize = 12, Classes = { "muted" } });
                if (r.SecretText is { } secret)
                    s.Children.Add(new TextBlock { Text = secret, FontSize = 12, Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap });
                foreach (TargetUnconfirmed u in r.Unconfirmed)
                {
                    var mark = new TextBlock { Text = u.Text, FontSize = 12, Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap };
                    ToolTip.SetTip(mark, u.Why);
                    AutomationProperties.SetHelpText(mark, u.Why);
                    s.Children.Add(mark);
                }
                return s;
            });
            _list.SelectionChanged += (_, _) => ShowDetail();
            _list.DoubleTapped += async (_, _) => await EditAsync();

            ToolTip.SetTip(_run, _texts.RunTip);
            ToolTip.SetTip(_dryRun, _texts.DryRunTip);
            ToolTip.SetTip(_full, _texts.FullTip);
            ToolTip.SetTip(_accounts, L.T("Cloud-Konten einrichten, neu anmelden oder abmelden"));
            ToolTip.SetTip(_log, L.T("Das ausführliche Protokoll des letzten Laufs zum gewählten Ziel"));
            _new.Click += async (_, _) => await NewAsync();
            _edit.Click += async (_, _) => await EditAsync();
            _run.Click += async (_, _) => await RunAsync();
            _dryRun.Click += async (_, _) => await DryRunAsync();
            _full.Click += async (_, _) => await FullRunAsync();
            _accounts.Click += async (_, _) => await new AccountsWindow(_host).ShowDialog(this);
            _cancel.Click += (_, _) => CancelClicked();
            _delete.Click += async (_, _) => await DeleteAsync();
            _log.Click += (_, _) => OpenLog();
            _target.Click += (_, _) => OpenTarget();
            _close.Click += (_, _) => Close();

            var buttons = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
            foreach (Button x in new[] { _new, _edit, _run, _dryRun, _full, _cancel, _delete, _log, _target, _compare, _accounts, _sheetButton, _restoreButton, _enterPassword, _close })
                buttons.Children.Add(x);
            WireBackup();
            WireCompare();

            var grid = new Grid { RowDefinitions = new RowDefinitions(@"*,Auto,Auto,Auto,Auto"), Margin = new Thickness(16), RowSpacing = 8 };
            grid.Children.Add(_list);
            Grid.SetRow(_detail, 1);
            grid.Children.Add(_detail);
            Grid.SetRow(_dry, 2);
            grid.Children.Add(_dry);
            Grid.SetRow(_status, 3);
            grid.Children.Add(_status);
            Grid.SetRow(buttons, 4);
            grid.Children.Add(buttons);
            Content = grid;

            _host.RunChanged += OnRunChanged;
            _refresh.Tick += async (_, _) => await ReloadAsync();
            Closed += (_, _) =>
            {
                _closed = true;
                _refresh.Stop();
                _host.RunChanged -= OnRunChanged;
                _dryCts?.Cancel();
            };
            Opened += async (_, _) =>
            {
                _refresh.Start();
                await ReloadAsync();
            };
            UpdateButtons();
        }

        /// <summary>Nur für Tests: die Zeilen und Bedienelemente.</summary>
        internal IReadOnlyList<TargetJobRow> Rows => _rows;

        internal (ListBox List, TextBlock Detail, TextBox DryRun, TextBlock Status, Button Run, Button DryRunButton, Button Delete, Button Full, Button Cancel) Parts
            => (_list, _detail, _dry, _status, _run, _dryRun, _delete, _full, _cancel);

        /// <summary>Nur für Tests: wartet, bis das Neuladen fertig ist.</summary>
        internal bool Loading => _loading;

        void OnRunChanged(string name) => Dispatcher.UIThread.Post(() => { if (!_closed) _ = ReloadAsync(); });

        TargetJobRow? Selected => _list.SelectedItem as TargetJobRow;

        /// <summary>Liest die Spiegel-Jobs mit Zustand und Stand je Ziel neu (im Hintergrund); die Wahl bleibt auf demselben Job.</summary>
        public async Task ReloadAsync(Guid? select = null)
        {
            if (_loading)
            {
                _reload = true;
                return;
            }
            _loading = true;
            try
            {
                do
                {
                    _reload = false;
                    Guid? keep = select ?? Selected?.Job.Id;
                    JobStore store = _host.Jobs;
                    IReadOnlyList<TargetJobRow> rows;
                    try
                    {
                        rows = await Task.Run(() => store.All().OfType<TargetJob>().Where(Mine)
                            .Select(j => new TargetJobRow(j, Status(store, j), History(j), _host.IsBusy(j.Name), FullPending(j), Reasons(j), SecretOf(j))).ToList());
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        ShowStatus(L.F("Die Jobs ließen sich nicht lesen: {0}", e.Message), true);
                        return;
                    }
                    if (_closed) return;
                    _rows = rows;
                    _list.ItemsSource = rows;
                    int i = keep is Guid id ? rows.ToList().FindIndex(r => r.Job.Id == id) : -1;
                    _list.SelectedIndex = i >= 0 ? i : rows.Count > 0 ? 0 : -1;
                    if (rows.Count == 0) ShowStatus(_texts.Empty, false);
                    ShowDetail();
                }
                while (_reload && !_closed);
            }
            finally
            {
                _loading = false;
                UpdateButtons();
            }
        }

        /// <summary>Ein Job der Art dieses Fensters?</summary>
        bool Mine(TargetJob j) => TargetJobTexts.KindOf(j) == _texts.Kind;

        /// <summary>Bei „sichern“: je nicht bestätigtem Ziel der Grund, wie ihn der Lauf nennt; sonst null (der Spiegel erklärt es selbst).</summary>
        IReadOnlyDictionary<string, string>? Reasons(TargetJob j)
        {
            if (j is not BackupJobDefinition) return null;
            var reasons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (JobTarget t in j.Unconfirmed()) reasons[t.Id] = _host.NotConfirmedText(j, t);
            return reasons;
        }

        static JobStatus? Status(JobStore store, TargetJob j)
        {
            try { return JobStatus.Load(store.DirOf(j.Name)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        }

        IReadOnlyList<TargetRunState> History(TargetJob j)
        {
            try { return _host.History(j); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
        }

        bool FullPending(TargetJob j)
        {
            try { return _host.FullPending(j); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }

        void ShowDetail()
        {
            UpdateButtons();
            if (Selected is not { } r)
            {
                _detail.Text = "";
                return;
            }
            var lines = new List<string>();
            foreach (JobTarget t in r.Job.Targets)
            {
                TargetRunState? s = r.Targets.FirstOrDefault(x => x.TargetId == t.Id);
                // bei „sichern“ mit der Ablage (Spec 4.12), bei verschlüsselten Zielen dazu Zahl und letzter Stand
                string target = _texts.IsBackup
                    ? L.F("{0} – {1}", TargetJobDialog.TargetText(t), TargetJobTexts.StoreText(t.Store))
                    : TargetJobDialog.TargetText(t);
                string line = s == null
                    ? string.Format(CultureInfo.CurrentCulture, _texts.NeverRun, target)
                    : L.F("{0}: {1} ({2})", target, s.Result,
                        s.When is DateTime w ? w.ToString("g", CultureInfo.CurrentCulture) : "–");
                if (s?.Stands is { Length: > 0 } stands) line = L.F("{0} – {1}", line, stands);
                if (r.Unconfirmed.FirstOrDefault(u => u.TargetId == t.Id) is { } open) line = L.F("{0} – nicht bestätigt: {1}", line, open.Why);
                lines.Add(line);
            }
            if (r.FullPending) lines.Add(L.T("Der nächste Lauf ist ein Abgleichlauf (vollständiger Vergleich)."));
            if (r.Status is { LastSummary.Length: > 0 } st && r.Status.LastOutcome != nameof(RunOutcome.Done)) lines.Add(st.LastSummary);
            _detail.Text = string.Join(Environment.NewLine, lines);
        }

        void UpdateButtons()
        {
            bool one = Selected != null, dry = _dryCts != null || _starting;
            _edit.IsEnabled = _delete.IsEnabled = one && !dry && Selected?.Busy != true;
            _run.IsEnabled = one && !dry && Selected?.Busy != true;
            _dryRun.IsEnabled = _full.IsEnabled = one && !dry && Selected?.Busy != true;
            _cancel.IsEnabled = _dryCts != null || Selected?.Busy == true;
            _log.IsEnabled = one && Selected!.Targets.Any(t => t.LogPath != null);
            _target.IsEnabled = one && Selected!.Job.Targets.Any(t => !t.IsCloud);
            _new.IsEnabled = !dry;
            UpdateBackupButtons(one, dry);
            UpdateCompareButton(one, dry);
        }

        void ShowStatus(string text, bool error)
        {
            _status.Text = text;
            _status.Foreground = error ? Brushes.Firebrick : null;
        }

        /// <summary>Neuer Job (auch über <c>mirror.new</c> bzw. <c>backup.new</c>): Dialog, danach die Liste mit ihm gewählt.</summary>
        public async Task NewAsync()
        {
            var d = new TargetJobDialog(null, _host);
            TargetJob? j = await d.ShowDialog<TargetJob?>(this);
            if (j == null) return;
            Saved(j, d.SavedEffects);
            await ReloadAsync(j.Id);
        }

        /// <summary>
        /// Bearbeiten: auf dem gespeicherten Stand (frisch gelesen, nicht dem der Liste – z. B. nach einem Kennwortwechsel mit neuem Kennwortstand).
        /// </summary>
        async Task EditAsync()
        {
            if (Selected is not { } r || r.Busy) return;
            TargetJob? job = await ReadAsync(r.Job.Name);
            if (job == null || _closed) return;
            var d = new TargetJobDialog(job, _host);
            TargetJob? j = await d.ShowDialog<TargetJob?>(this);
            if (j == null) return;
            Saved(j, d.SavedEffects);
            await ReloadAsync(j.Id);
        }

        /// <summary>Statuszeile nach dem Speichern: gespeichert, dazu was die Änderung mit Vorhandenem macht (Spec 4.2).</summary>
        void Saved(TargetJob j, IReadOnlyList<string> effects) =>
            ShowStatus(string.Join(" ", [L.F("„{0}“ gespeichert.", j.Name), .. effects]), false);

        /// <summary>Liest den gespeicherten Job dieser Art (im Hintergrund); fehlt er oder ist er nicht lesbar: Grund in der Statuszeile, null.</summary>
        async Task<TargetJob?> ReadAsync(string name)
        {
            JobStore store = _host.Jobs;
            TargetJob? job;
            try { job = await Task.Run(() => store.Get(name) as TargetJob); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ShowStatus(L.F("Die Jobs ließen sich nicht lesen: {0}", e.Message), true);
                return null;
            }
            if (_closed) return null;
            if (job == null || !Mine(job))
            {
                ShowStatus(L.F("Den Job „{0}“ gibt es nicht mehr.", name), true);
                await ReloadAsync();
                return null;
            }
            return job;
        }

        /// <summary>Abbrechen: den Probelauf des Fensters, sonst die Läufe des gewählten Jobs in diesem Prozess (was erledigt ist, bleibt).</summary>
        void CancelClicked()
        {
            if (_dryCts != null)
            {
                _dryCts.Cancel();
                return;
            }
            if (Selected is not { Busy: true } r) return;
            _host.CancelRun(r.Job.Name);
            ShowStatus(L.F("{0}: wird abgebrochen …", r.Job.Name), false);
        }

        async Task RunAsync() => await StartAsync(full: false);

        /// <summary>Abgleichlauf: ein Lauf mit der Option <see cref="JobRunOptions.Full"/> (jedes Ziel vergleicht Quelle und Ziel vollständig).</summary>
        async Task FullRunAsync() => await StartAsync(full: true);

        /// <summary>
        /// Echter Lauf von Hand (<paramref name="full"/>: als Abgleich). Unbestätigte Ziele (R4): zuerst ihr Probelauf, dann die Bestätigung –
        /// abgebrochen, gescheitert oder inzwischen geändert: nichts gespeichert, nichts gestartet.
        /// </summary>
        async Task StartAsync(bool full)
        {
            if (Selected is not { } r || r.Busy || _dryCts != null || _starting) return;
            _starting = true;
            UpdateButtons();
            try { await StartCoreAsync(r, full); }
            finally
            {
                _starting = false;
                UpdateButtons();
            }
        }

        async Task StartCoreAsync(TargetJobRow r, bool full)
        {
            JobStore store = _host.Jobs;
            TargetJob? job = await ReadAsync(r.Job.Name);   // der gespeicherte Stand, nicht der der Liste
            if (job == null || _closed) return;
            IReadOnlyList<JobTarget> open = job.Problem() == null ? job.Unconfirmed() : [];
            if (job is BackupJobDefinition)
            {
                // „sichern“: Zeitreise-Ziele laufen ohne Probelauf und ohne Bestätigung (U10; der Lauf von Hand richtet ein neues Ziel ein, F1).
                // Ein verschlüsseltes Ziel ohne bestätigtes Notfallblatt lässt der Lauf aus – läuft sonst keines, wird nichts gestartet.
                if (open.Count > 0)
                {
                    string why = string.Join(" ", open.Select(t => _host.NotConfirmedText(job, t)));
                    if (open.Count == job.Targets.Count)
                    {
                        ShowStatus(why, true);
                        return;
                    }
                    ShowStatus(why, false);
                }
            }
            else if (open.Count > 0 && !await ConfirmFirstRunAsync(store, job, open, full)) return;
            if (job is BackupJobDefinition)
            {
                // Ruling T3: auch der Lauf aus dem Fenster übernimmt keinen Zielordner, der noch nicht für den Job eingerichtet ist; erst die
                // Rückfrage danach richtet ihn ein (fremdes Laufwerk mit demselben Buchstaben)
                Task<RunResult?> done = _host.StartRunAsync(job.Name, new JobRunOptions(Full: full, NoClaim: true));
                await ReloadAsync();
                _ = OfferClaimAsync(job.Name, full, done);
                return;
            }
            _ = _host.StartRunAsync(job.Name, full ? new JobRunOptions(Full: true) : JobRunOptions.Default);
            await ReloadAsync();
        }

        /// <summary>Nur für Tests: die Rückfrage nach Zielen, die noch nicht eingerichtet sind, ist fertig.</summary>
        internal Task ClaimOffer { get; private set; } = Task.CompletedTask;

        Task OfferClaimAsync(string name, bool full, Task<RunResult?> done) => ClaimOffer = OfferClaimCoreAsync(name, full, done);

        /// <summary>
        /// Nach einem Lauf ohne Übernahme (<see cref="JobRunOptions.NoClaim"/>): je Ziel, das noch nicht eingerichtet oder nicht wiedererkannt
        /// ist, eine Rückfrage mit Name und Ort (aus dem frisch gelesenen Job). Ja: ein Lauf nur dieses Ziels mit Übernahme, nach dem Ende das
        /// nächste. Nein: dort wird nichts geschrieben. Ein verschlüsseltes Ziel ohne bestätigtes Notfallblatt ist kein solcher Fall.
        /// </summary>
        async Task OfferClaimCoreAsync(string name, bool full, Task<RunResult?> done)
        {
            RunResult? result;
            try { result = await done; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return; }
            if (_closed || result?.Targets is not { Count: > 0 } targets) return;
            List<string> ids = [.. targets.Where(t => t.Outcome == TargetOutcome.NotConfirmed).Select(t => t.TargetId)];
            if (ids.Count == 0) return;
            await ReloadAsync();
            foreach (string id in ids)
            {
                TargetJob? job = await ReadAsync(name);
                if (job == null || _closed) return;
                JobTarget? t = job.Targets.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
                if (t == null || !job.IsConfirmed(t)) continue;   // entfernt, oder das Notfallblatt fehlt (das sagt die Liste)
                bool yes = await ConfirmDialog.AskAsync(this,
                    L.F("Das Ziel „{0}“ ist für den Job „{1}“ noch nicht eingerichtet oder wurde nicht wiedererkannt – z. B. weil ein anderes Laufwerk denselben Buchstaben bekommen hat. Ort: {2}\n\nNur einrichten, wenn dort wirklich das Ziel dieses Jobs liegt. Hier einrichten und sichern?",
                        TargetJob.DisplayName(t), job.Name, TargetJobDialog.TargetText(t)),
                    L.T("_Einrichten und sichern"), L.T("Abbrechen"), yesIsDefault: false);
                if (_closed) return;
                if (!yes)
                {
                    ShowStatus(L.F("Das Ziel „{0}“ wurde nicht eingerichtet – dort wurde nichts geschrieben.", TargetJob.DisplayName(t)), false);
                    continue;
                }
                RunResult? claimed = await _host.StartRunAsync(job.Name, new JobRunOptions(Full: full, TargetId: t.Id));
                if (_closed) return;
                await ReloadAsync();
                if (claimed == null) return;   // nicht gestartet oder abgebrochen: keine weiteren Rückfragen
            }
        }

        /// <summary>
        /// Probelauf der unbestätigten Ziele, dann <see cref="TargetConfirmDialog"/>. Bestätigt: die Fingerabdrücke der Ziele mit gelungenem
        /// Probelauf speichern – nur, wenn jeder noch dem gespeicherten Job entspricht (E15). true = jetzt laufen lassen.
        /// </summary>
        async Task<bool> ConfirmFirstRunAsync(JobStore store, TargetJob job, IReadOnlyList<JobTarget> open, bool full)
        {
            IReadOnlyList<TargetPreview>? previews = await PreviewAsync(job, open.Select(t => t.Id).ToList(), full);
            if (previews == null || _closed) return false;
            ShowStatus(L.T("Probelauf fertig – bitte bestätigen."), false);
            bool yes = await new TargetConfirmDialog(job.Name, previews).ShowDialog<bool>(this);
            if (!yes)
            {
                ShowStatus(L.T("Nicht bestätigt – es wurde nichts gespiegelt."), false);
                return false;
            }
            var ok = previews.Where(x => x.Ok).ToList();
            string? error = await Task.Run(() => StoreConfirmation(store, job.Id, ok));
            if (error == null) return true;
            ShowStatus(error, true);
            await ReloadAsync();
            return false;
        }

        /// <summary>Speichert die Bestätigung (Fingerabdruck des Probelaufs) der Ziele auf dem frisch gelesenen Job; Fehlertext oder null.</summary>
        internal static string? StoreConfirmation(JobStore store, Guid jobId, IReadOnlyList<TargetPreview> confirmed)
        {
            bool stale = false;
            try
            {
                bool written = store.Update(jobId, j =>
                {
                    if (j is not MirrorJob m || confirmed.Any(x => !m.Confirm(x.TargetId, x.Fingerprint)))
                    {
                        stale = true;
                        return false;   // nichts schreiben, auch keine schon gesetzte Bestätigung
                    }
                    return true;
                });
                if (stale) return L.T("Ort oder Quellen haben sich seit dem Probelauf geändert – nichts bestätigt, nichts gespiegelt. Bitte noch einmal starten.");
                return written ? null : L.T("Die Bestätigung ließ sich nicht speichern – nichts gespiegelt.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or NotSupportedException)
            {
                // auch eine beschädigte oder nicht schreibbare Job-Datei: Grund statt einer Ausnahme aus dem Klick (Schlussprüfung B-M8)
                return L.F("Die Bestätigung ließ sich nicht speichern: {0}", e.Message);
            }
        }

        async Task DryRunAsync()
        {
            if (Selected is not { } r) return;
            if (await PreviewAsync(r.Job, null, false) != null && !_closed) ShowStatus(L.T("Probelauf fertig – geändert wurde nichts."), false);
        }

        /// <summary>
        /// Probelauf mit Fortschritt und Abbruch; zeigt seine Zeilen im Fenster. null = abgebrochen oder gescheitert (Grund in der Statuszeile).
        /// </summary>
        async Task<IReadOnlyList<TargetPreview>?> PreviewAsync(TargetJob job, IReadOnlyCollection<string>? targets, bool full)
        {
            using var cts = new CancellationTokenSource();
            _dryCts = cts;
            UpdateButtons();
            _dry.IsVisible = true;
            _dry.Text = "";
            ShowStatus(L.T("Probelauf …"), false);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            string progress = "";
            timer.Tick += (_, _) => { if (progress.Length > 0) ShowStatus(progress, false); };
            timer.Start();
            try
            {
                IReadOnlyList<TargetPreview> previews = await _host.DryRunAsync(job, targets, full, t => progress = t, cts.Token);
                if (_closed) return null;
                _dry.Text = string.Join(Environment.NewLine, previews.SelectMany(x => x.Lines));
                if (!cts.IsCancellationRequested) return previews;
                ShowStatus(L.T("Probelauf abgebrochen."), false);
            }
            catch (OperationCanceledException)
            {
                ShowStatus(L.T("Probelauf abgebrochen."), false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                ShowStatus(L.F("Probelauf gescheitert: {0}", e.Message), true);
            }
            finally
            {
                timer.Stop();
                _dryCts = null;
                UpdateButtons();
            }
            return null;
        }

        async Task DeleteAsync()
        {
            if (Selected is not { } r || r.Busy) return;
            // Frage und Löschen mit dem gespeicherten Stand, nicht dem der Liste (bis 15 s alt, andere Prozesse; Schlussprüfung B-M7)
            TargetJob? job = await ReadAsync(r.Job.Name);
            if (job == null || _closed) return;
            string question = string.Format(CultureInfo.CurrentCulture, _texts.DeleteQuestion, job.Name);
            // mit dem Job geht sein Kennwort (Spec 4.5): das muss die Frage sagen – auch wenn kein Ziel mehr verschlüsselt ist, das Kennwort (der
            // Kennwortstand) aber noch da ist: eine früher entfernte verschlüsselte Sicherung bliebe sonst ohne Hinweis nur mit dem Notfallblatt lesbar
            if (job is BackupJobDefinition { HasEncrypted: true })
                question += " " + L.T("Die Sicherung am Ziel bleibt und ist nur noch mit dem Notfallblatt lesbar.");
            else if (job is BackupJobDefinition { SecretStamp.Length: > 0 })
                question += " " + L.T("Das Kennwort des Jobs wird mit gelöscht: frühere verschlüsselte Sicherungen dieses Jobs sind danach nur noch mit dem Notfallblatt lesbar.");
            bool yes = await ConfirmDialog.AskAsync(this, question, L.T("_Löschen"), L.T("B_ehalten"), yesIsDefault: false);
            if (!yes) return;
            JobStore store = _host.Jobs;
            try
            {
                await Task.Run(() =>
                {
                    store.Delete(job);
                    _host.Forget(job);
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ShowStatus(e.Message, true);
                await ReloadAsync();
                return;
            }
            // „sichern“: das Kennwort geht mit dem Job (Spec 4.5; die Frage hat es gesagt). Scheitert das, ist der Job trotzdem gelöscht.
            string done = L.F("„{0}“ gelöscht.", job.Name);
            bool failed = false;
            if (job is BackupJobDefinition && _host.Backup is { } backup)
            {
                try { await backup.DeleteSecretAsync(job.Id); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    done = L.F("„{0}“ gelöscht; das Kennwort des Jobs ließ sich aber nicht entfernen: {1}", job.Name, e.Message);
                    failed = true;
                }
            }
            // erst neu laden: eine leere Liste schriebe sonst ihren Hinweis über die Meldung
            await ReloadAsync();
            ShowStatus(done, failed);
        }

        /// <summary>Protokoll: zum ersten Ziel mit Protokoll (in der Reihenfolge der Ziele).</summary>
        void OpenLog()
        {
            if (Selected is not { } r) return;
            foreach (JobTarget t in r.Job.Targets)
                if (r.Targets.FirstOrDefault(x => x.TargetId == t.Id)?.LogPath is { } log)
                {
                    _host.Open(log);
                    return;
                }
        }

        void OpenTarget()
        {
            if (Selected?.Job.Targets.FirstOrDefault(t => !t.IsCloud) is { } t) _host.Open(t.Path);
        }
    }
}
