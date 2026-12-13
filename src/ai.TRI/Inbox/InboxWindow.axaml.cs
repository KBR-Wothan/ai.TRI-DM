using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Controls;
using Aitri.Dialogs;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Aitri.Inbox
{
    /// <summary>
    /// Was das Belegeingang-Fenster braucht (implementiert von der Oberfläche, <see cref="UiHost"/>). Gerufen wird auf dem UI-Thread; Datei-,
    /// Netz- und Kanalzugriffe macht das Fenster selbst im Hintergrund.
    /// </summary>
    public interface IInboxWindowHost
    {
        /// <summary>Jobs, Warteschlange, Rückgängig-Verlauf, KI, Betrachterregeln, Läufe und Kanal zum Infobereich.</summary>
        AppServices Services { get; }

        /// <summary>Dateisystem und Shell (Papierkorb, Programme, Ordnerüberwachung).</summary>
        IPlatform Platform { get; }

        /// <summary>Der Lauf des Belegeingangs für „Neu vorschlagen“; null = hier nicht möglich.</summary>
        InboxRunner? Proposer { get; }

        /// <summary>Job-Fenster über dem Belegeingang (<paramref name="job"/> null = neuer Job); liefert den zuletzt gespeicherten Stand.</summary>
        Task<InboxJob?> EditJobAsync(Window owner, InboxJob? job);

        /// <summary>Vorautorisierung nur fürs Senden über dem Belegeingang; true = erteilt und gespeichert.</summary>
        Task<bool> AuthorizeSendAsync(Window owner, InboxJob job, Action<string> failed);
    }

    /// <summary>
    /// Das Belegeingang-Fenster mit der Vorschlagsliste (Konzept 5.8, 5.9): ein eigenes Fenster über dem Hauptfenster, je Hauptfenster eines.
    /// <list type="bullet">
    /// <item>Kopf: Job-Auswahl, „Jetzt abarbeiten“ (F9: an den Infobereich-Prozess oder als Lauf in die Warteschlange, beim ersten Mal ohne
    /// Zustimmung vorher die Vorautorisierung nur fürs Senden) und „Job …“ (Job-Fenster darüber).</item>
    /// <item>Liste (virtualisiert): je Beleg im Transfer Kästchen, Scan-Name, Vorschlag (Name, F2; ohne Vorschlag leer zum Benennen von Hand,
    /// Kurzformen der Absenderliste als Vorschläge beim Tippen), Ziel (Strg+O, <see cref="FolderPickDialog"/>), Zustand ✔/⚠, darunter die
    /// Markierungen; unten die Begründung der KI. Vorbelegt sind sichere Vorschläge ohne „alte Einstellungen“ (<see cref="InboxList.Preselected"/>).
    /// Von Hand geänderte Zeilen werden lokal neu geprüft (<see cref="ProposalCheck.Recheck"/>, ohne KI), zeigen ⚠ mit ihren Marken und sind
    /// angekreuzt, solange sie nicht ungültig sind (InboxWindow.Edit.cs).</item>
    /// <item>Tasten (InboxWindow.Actions.cs): Leertaste, Strg+A, F2, Strg+O, F3, Strg+Eingabe (Freigeben → <see cref="FilingJob"/> in der
    /// Warteschlange, Rückgängig mit Strg+Z im Hauptfenster), Strg+R (Neu vorschlagen, mit optionalem Hinweis), Strg+L (Im Transfer lassen), Entf
    /// (Papierkorb mit Rückfrage; ohne Papierkorb „Endgültig löschen“, Standard Nein), Strg+E (Bereich „Fehler“, InboxWindow.Errors.cs), F9,
    /// Esc schließt.</item>
    /// <item>Die Liste folgt dem Transfer- und Fehlerordner und Transfer.json (Ordnerüberwachung, gedrosselt 300 ms, InboxWindow.Live.cs) – auch
    /// was ein Lauf im Infobereich gleichzeitig ändert.</item>
    /// </list>
    /// Ohne KI-Anbieter geht alles außer „Neu vorschlagen“ (Grundregel 1). Keine Datei-, Netz- oder Kanalzugriffe auf dem UI-Thread.
    /// </summary>
    public partial class InboxWindow : Window
    {
        readonly IInboxWindowHost? _host;
        readonly ObservableCollection<InboxRow> _rows = new();
        readonly CancellationTokenSource _closing = new();
        List<InboxJob> _jobs = new();
        IReadOnlyList<string> _jobProblems = [];   // Job-Dateien, die sich nicht laden ließen (Kopf, I2)
        List<ErrorFile> _errors = new();
        InboxJob? _job;
        string? _wanted;               // gewünschter Job (Name); null = der bisherige bzw. der erste
        string _jobDir = "", _version = "";
        SenderList _senders = new();
        int _busy, _loadGen;
        bool _updatingJobBox, _errorsMode, _closed;
        StringComparer _names = StringComparer.OrdinalIgnoreCase;   // Pfade vergleichen wie das Dateisystem

        public InboxWindow()
        {
            InitializeComponent();
            JobLabel.Target = JobBox;
            NameLabel.Target = NameBox;
            EntryList.ItemTemplate = new FuncDataTemplate<InboxRow>((_, _) => new InboxRowView(), supportsRecycling: true);
            EntryList.ItemsSource = _rows;
            EntryList.SelectionChanged += (_, _) => ShowCurrent();
            JobBox.SelectionChanged += (_, _) => OnJobChosen();
            RunButton.Click += (_, _) => Run(RunNowAsync);
            JobButton.Click += (_, _) => Run(EditJobAsync);
            ApproveButton.Click += (_, _) => Run(ApproveAsync);
            ReproposeButton.Click += (_, _) => Run(ProposeAgainAsync);
            DeferButton.Click += (_, _) => Run(DeferAsync);
            DeleteButton.Click += (_, _) => Run(_errorsMode ? DeleteErrorAsync : DeleteAsync);
            ViewButton.Click += (_, _) => Run(ViewAsync);
            RetryButton.Click += (_, _) => Run(RetryAsync);
            ErrorsButton.Click += (_, _) => ShowErrors(ErrorsButton.IsChecked == true);
            FolderButton.Click += (_, _) => Run(() => PickFolderAsync(fromNameBox: false));
            AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
            Closed += (_, _) => OnClosed();
            UpdateButtons();
            ShowCounts();
            ShowKeyHelp();
        }

        /// <param name="host">Dienste, Plattform, Job-Fenster und Vorautorisierung.</param>
        /// <param name="jobName">Der Job, den das Fenster zeigt; null = der erste.</param>
        public InboxWindow(IInboxWindowHost host, string? jobName) : this()
        {
            _host = host;
            _wanted = jobName;
            _names = host.Platform.Fs.NameComparer;
            _inFlight = new HashSet<string>(_names);
            Title = L.T("Belegeingang");
            Opened += (_, _) => EntryList.Focus(NavigationMethod.Tab);
            _ = LoadAsync();
        }

        // ---- für Tests ----

        internal IReadOnlyList<InboxRow> Rows => _rows;
        internal IReadOnlyList<ErrorFile> ErrorFiles => _errors;
        internal InboxJob? Job => _job;
        internal bool Ready { get; private set; }
        internal bool Idle => _busy == 0 && !_reloadPending && Ready;
        internal string Status => StatusText.Text ?? "";
        internal bool ErrorsShown => _errorsMode;
        internal InboxRow? Current => EntryList.SelectedItem as InboxRow;

        // ---- Laden ----

        /// <summary>Was das Fenster im Hintergrund liest: Jobs, der gezeigte Job samt Ordner, Fassung der Einstellungen, Einträge, Absender, Fehler.</summary>
        sealed record Snapshot(List<InboxJob> Jobs, InboxJob? Job, string JobDir, string Version, IReadOnlyList<TransferEntry> Entries,
            SenderList Senders, List<ErrorFile> Errors, string? Problem, IReadOnlyList<string> Watched, IReadOnlyList<string> JobProblems);

        /// <summary>Wechselt zum Job (schon offenes Fenster, <see cref="IUiHost.OpenInboxAsync"/>).</summary>
        public void SelectJob(string name)
        {
            _wanted = name;
            _ = LoadAsync();
        }

        /// <summary>
        /// Liest alles neu (im Hintergrund) und zeigt es; überholte Lesevorgänge werden verworfen. Angekreuzte Zeilen, die Auswahl und von Hand
        /// geänderte, nicht gespeicherte Zeilen bleiben, solange es ihren Beleg gibt; neue Zeilen sind vorbelegt, wenn sie sicher sind.
        /// </summary>
        async Task LoadAsync()
        {
            if (_host is not { } host || host.Services.Jobs is not { } store) return;
            int gen = ++_loadGen;
            _busy++;
            try
            {
                string? wanted = _wanted;
                Guid? shown = _wanted == null ? _job?.Id : null;   // derselbe Job, auch wenn er inzwischen umbenannt ist
                KiSettings ki = host.Services.Ki?.Settings ?? new KiSettings();
                IFileSystem fs = host.Platform.Fs;
                Snapshot snap = await Task.Run(() => Read(store, wanted, shown, ki, fs));
                if (gen != _loadGen || _closed) return;
                Apply(snap);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                if (gen == _loadGen && !_closed) ShowStatus(L.F("Der Belegeingang ließ sich nicht lesen: {0}", e.Message), error: true);
            }
            finally
            {
                _busy--;
                if (gen == _loadGen && !Ready)
                {
                    Ready = true;
                    // erstes Laden: die Liste bekommt den Fokus (ihre Zeilen gibt es erst nach dem Anordnen) – außer, im Fenster hat schon etwas
                    // anderes ihn (der Nutzer war schneller)
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_closed) return;
                        bool elsewhere = FocusManager?.GetFocusedElement() is Visual f && !ReferenceEquals(f, this) && this.IsVisualAncestorOf(f)
                            && !EntryList.IsVisualAncestorOf(f) && !ReferenceEquals(f, EntryList);
                        if (!elsewhere) FocusList();
                    }, DispatcherPriority.Loaded);
                }
            }
        }

        static Snapshot Read(JobStore store, string? wanted, Guid? shown, KiSettings ki, IFileSystem fs)
        {
            List<InboxJob> jobs = store.All().OfType<InboxJob>().ToList();
            IReadOnlyList<string> jobProblems = store.Problems;   // Job-Dateien, die sich nicht laden ließen (I2)
            InboxJob? job = (wanted != null ? jobs.FirstOrDefault(j => string.Equals(j.Name, wanted, StringComparison.Ordinal)) : null)
                ?? (shown != null ? jobs.FirstOrDefault(j => j.Id == shown) : null) ?? jobs.FirstOrDefault();
            if (job == null) return new Snapshot(jobs, null, "", "", [], new SenderList(), [], null, [], jobProblems);
            string dir = store.DirOf(job.Name);
            List<TransferEntry> entries = new TransferStore(dir).Read().Where(InboxList.Shows).ToList();
            SenderList senders;
            try { senders = JobSenders.For(job, dir).Load(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { senders = new SenderList(); }
            List<ErrorFile> errors = [];
            string? problem = null;
            try { errors = InboxErrors.List(fs, job).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                problem = L.F("Der Fehlerordner ließ sich nicht lesen: {0}", e.Message);
            }
            return new Snapshot(jobs, job, dir, job.SettingsVersion(ki), entries, senders, errors, problem, WatchedDirs(fs, job, dir), jobProblems);
        }

        void Apply(Snapshot s)
        {
            bool otherJob = _job == null || s.Job == null || _job.Id != s.Job.Id;
            _jobs = s.Jobs;
            _jobProblems = s.JobProblems;
            JobProblemText.Text = string.Join("\n", _jobProblems);
            JobProblemText.IsVisible = _jobProblems.Count > 0;
            _wanted = null;
            InboxJob? before = _job;
            _job = s.Job;
            _jobDir = s.JobDir;
            _version = s.Version;
            _senders = s.Senders;
            if (otherJob || before == null || s.Job == null || !before.SameSettings(s.Job)) ForgetIndex();   // Wurzel, Vorlage, Ausschlüsse …
            FillJobBox();
            Title = _job == null ? L.T("Belegeingang") : L.F("Belegeingang – {0}", _job.Name);
            if (otherJob) _rows.Clear();
            bool listFocus = EntryList.IsKeyboardFocusWithin;
            MergeRows(s.Entries);
            _errors = s.Errors;
            int errorAt = ErrorList.SelectedIndex;
            bool errorFocus = ErrorList.IsKeyboardFocusWithin;
            ErrorList.ItemsSource = _errors.Select(ErrorLine).ToList();
            ErrorList.SelectedIndex = _errors.Count == 0 ? -1 : Math.Clamp(errorAt, 0, _errors.Count - 1);
            if (errorFocus) Dispatcher.UIThread.Post(() =>
            {
                if (!_closed && _errorsMode && ErrorList.SelectedIndex >= 0) ErrorList.ContainerFromIndex(ErrorList.SelectedIndex)?.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Loaded);
            NameBox.ItemsSource = _senders.Entries.Select(e => e.Short).Distinct(StringComparer.CurrentCultureIgnoreCase)
                .OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).Select(x => x + " - ").ToList();
            if (EntryList.SelectedIndex < 0 && _rows.Count > 0) EntryList.SelectedIndex = 0;
            if (listFocus && !EntryList.IsKeyboardFocusWithin) Dispatcher.UIThread.Post(() =>
            {
                if (!_closed && !_errorsMode) FocusList();   // die Zeile mit dem Fokus ist weg (abgelegt, verworfen): die gewählte bekommt ihn
            }, DispatcherPriority.Loaded);
            string watchKey = string.Join("\n", s.Watched);
            if (otherJob || watchKey != _watchKey)
            {
                _watchKey = watchKey;
                Watch(s.Watched);
            }
            ShowCounts();
            ShowCurrent();
            UpdateButtons();
            if (s.Problem != null) ShowStatus(s.Problem, error: true);
        }

        /// <summary>Zeilen an die gelesenen Einträge angleichen (Reihenfolge wie Transfer.json), ohne die Darstellung neu aufzubauen.</summary>
        void MergeRows(IReadOnlyList<TransferEntry> entries)
        {
            List<TransferEntry> ordered = entries.DistinctBy(InboxRow.Of, _names).ToList();
            var byKey = ordered.ToDictionary(InboxRow.Of, _names);
            for (int i = _rows.Count - 1; i >= 0; i--)
                if (!byKey.ContainsKey(_rows[i].Key)) _rows.RemoveAt(i);
            var existing = _rows.ToDictionary(r => r.Key, _names);
            int at = 0;
            foreach (TransferEntry e in ordered)
            {
                string key = InboxRow.Of(e);
                if (existing.TryGetValue(key, out InboxRow? row))
                {
                    row.Update(e, _version);
                    if (!row.IsOpen) row.Checked = false;
                    int now = _rows.IndexOf(row);
                    if (now != at) _rows.Move(now, at);
                }
                else
                {
                    var added = new InboxRow(e, _version) { Checked = InboxList.Preselected(e, _version) };
                    added.PropertyChanged += (_, _) => UpdateButtons();   // ein Klick aufs Kästchen ändert die Zahl der Freigabe
                    _rows.Insert(at, added);
                }
                at++;
            }
        }

        void FillJobBox()
        {
            _updatingJobBox = true;
            try
            {
                JobBox.ItemsSource = _jobs.Select(j => j.Name).ToList();
                JobBox.SelectedIndex = _job == null ? -1 : _jobs.FindIndex(j => j.Id == _job.Id);
            }
            finally { _updatingJobBox = false; }
        }

        void OnJobChosen()
        {
            if (_updatingJobBox || JobBox.SelectedIndex < 0 || JobBox.SelectedIndex >= _jobs.Count) return;
            InboxJob chosen = _jobs[JobBox.SelectedIndex];
            if (_job != null && chosen.Id == _job.Id) return;
            _wanted = chosen.Name;
            _ = LoadAsync();
        }

        static string ErrorLine(ErrorFile f) => f.Reason.Length > 0 ? FsPath.Name(f.Path) + " – " + f.Reason : FsPath.Name(f.Path);

        void ShowCounts()
        {
            CountText.Text = _job == null ? "" : L.F("{0} im Transfer · {1} im Fehlerordner", _rows.Count, _errors.Count);
            ErrorsButton.Content = L.F("Feh_ler ({0})", _errors.Count);
            if (_job == null)
            {
                EmptyText.Text = InboxCommands.NoJobMessage(_jobProblems);
                EmptyText.IsVisible = true;
            }
            else
            {
                EmptyText.Text = _errorsMode ? L.T("Keine abgewiesenen Dateien.") : L.T("Keine Belege im Transfer.");
                EmptyText.IsVisible = _errorsMode ? _errors.Count == 0 : _rows.Count == 0;
            }
        }

        /// <summary>Begründung, Belegdaten, Name und Ziel der gewählten Zeile in die Felder unter der Liste.</summary>
        void ShowCurrent()
        {
            InboxRow? row = Current;
            var lines = new List<string>();
            if (row is { Reason.Length: > 0 }) lines.Add(L.F("Begründung: {0}", row.Reason));
            if (row?.Proposal is { } proposal) lines.AddRange(DocDataText.Lines(proposal.Data, proposal.DataProblem));
            ReasonText.Text = string.Join("\n", lines);
            if (!NameBox.IsKeyboardFocusWithin) NameBox.Text = row?.NameStem ?? "";
            FolderBox.Text = row?.Folder ?? "";
            UpdateButtons();
        }

        void UpdateButtons()
        {
            int n = _rows.Count(r => r.Checked && r.IsOpen);
            if (n == 0 && Current is { IsOpen: true }) n = 1;
            ApproveButton.Content = L.F("_Freigeben ({0})", n);
            bool job = _job != null;
            foreach (Button b in new[] { ApproveButton, ReproposeButton, DeferButton })
            {
                b.IsVisible = !_errorsMode;
                b.IsEnabled = job;
            }
            RetryButton.IsVisible = _errorsMode;
            RetryButton.IsEnabled = job && _errors.Count > 0;
            DeleteButton.IsEnabled = ViewButton.IsEnabled = RunButton.IsEnabled = job;
            EditPanel.IsVisible = !_errorsMode;
            NameBox.IsEnabled = FolderButton.IsEnabled = job && Current is { IsOpen: true };
        }

        void ShowStatus(string text, bool error)
        {
            StatusText.Text = text;
            StatusText.Classes.Set(RenameRowView.ErrorClass, error);
        }

        void ShowKeyHelp()
            => KeyHelp.Text = _errorsMode
                ? L.T("Strg+Eingabe: erneut versuchen · F3: ansehen · Entf: in den Papierkorb · Strg+E: zurück zur Vorschlagsliste · F9: jetzt abarbeiten · Esc: schließen")
                : L.T("Leertaste: an/ab · Strg+A: alle sicheren · F2: Name · Strg+O: Ziel · F3: PDF ansehen · Strg+Eingabe: freigeben · Strg+R: neu vorschlagen · Strg+L: im Transfer lassen · Entf: Papierkorb · Strg+E: Fehler · F9: jetzt abarbeiten · Esc: schließen");

        void OnClosed()
        {
            _closed = true;
            _closing.Cancel();
            StopWatching();
        }
    }
}
