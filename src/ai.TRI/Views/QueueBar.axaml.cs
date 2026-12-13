using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Aitri.Views
{
    /// <summary>
    /// Auftragsanzeige in der Statuszeile: ein schmaler Balken mit Gesamtfortschritt, Geschwindigkeit und Restzeit (unsichtbar, solange
    /// es keine Aufträge gibt). Klick oder <c>app.queue</c> (<see cref="ShowList"/>) klappt darüber die Liste aus: je Auftrag Titel, Zustand,
    /// aktuelle Datei und Fortschritt mit Anhalten/Fortsetzen und Abbrechen; nach dem Ende ✔ bzw. ⚠ mit der Liste der Probleme und
    /// „Ausblenden“ (mit eingerichteter KI-Funktion „Fehler erklären“ und Problemen auch „Erklären (KI)“, <see cref="ExplainRequested"/>). Ein Auftrag mit offener Rückfrage zeigt „wartet auf Antwort“ (ohne Blinken); „Antworten“ holt seinen Dialog nach vorn.
    /// Esc in der Liste klappt sie ein. <see cref="JobQueue.Changed"/> kommt von Hintergrundthreads: gezeigt wird höchstens zehnmal je
    /// Sekunde, auf dem UI-Thread. Rechts daneben der Stand des Suchindex (<see cref="InitIndex"/>), auch ohne Aufträge.
    /// </summary>
    public partial class QueueBar : UserControl
    {
        const int MaxIssues = 20;
        static readonly long Interval = Stopwatch.Frequency / 10;

        readonly Dictionary<Job, JobRow> _rows = new();
        // beim Anlegen (UI-Thread) festgehalten: Aufträge melden sich aus dem Hintergrund (siehe Startup)
        readonly Dispatcher _uiDispatcher = Dispatcher.UIThread;
        JobQueue? _queue;
        UiJobPrompt? _prompt;
        int _posted;                   // 1 = eine Aktualisierung ist eingeplant (jeder Thread)
        long _last = long.MinValue / 2;
        bool _expanded;

        public QueueBar()
        {
            InitializeComponent();
            Header.Click += (_, _) => Toggle();
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Handled || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || !_expanded) return;
                Collapse();
                FocusReturnRequested?.Invoke();
                e.Handled = true;
            }, RoutingStrategies.Bubble);
        }

        /// <summary>Esc in der Liste oder sie hat nichts mehr zu bedienen: das Hauptfenster gibt der Liste des aktiven Panels den Fokus.</summary>
        public event Action? FocusReturnRequested;

        public bool IsExpanded => _expanded;

        // für Tests
        internal string SummaryText => SummaryBlock.Text ?? "";
        internal double Progress => Overall.Value;
        internal string RowText(Job j) => _rows.TryGetValue(j, out JobRow? r) ? r.Text : "";
        internal Button? AnswerButton(Job j) => _rows.TryGetValue(j, out JobRow? r) ? r.Answer : null;
        internal Button? DismissButton(Job j) => _rows.TryGetValue(j, out JobRow? r) ? r.Dismiss : null;
        internal Button? ExplainButton(Job j) => _rows.TryGetValue(j, out JobRow? r) ? r.Explain : null;

        /// <summary>Verbindet mit der Warteschlange und den Rückfragen (UI-Thread).</summary>
        public void Init(JobQueue queue, UiJobPrompt prompt)
        {
            _queue = queue;
            _prompt = prompt;
            queue.Changed += OnJobChanged;
            Refresh();
        }

        /// <summary>„Erklären (KI)“ an einer beendeten Auftragszeile mit Problemen wurde geklickt (Stand 4.1, Fehler erklären).</summary>
        public event Action<Job>? ExplainRequested;

        /// <summary>Ist „Fehler erklären“ eingerichtet? Ohne (oder false) zeigt keine Zeile den Knopf. Aus dem Zwischenspeicher der Oberfläche, ohne Dateizugriff.</summary>
        public Func<bool>? ExplainAvailable { get; set; }

        /// <summary>Die Verfügbarkeit von „Fehler erklären“ hat sich geändert: Knöpfe der Zeilen neu setzen (UI-Thread).</summary>
        public void RefreshExplain() => Refresh();

        public void Detach()
        {
            if (_queue != null) _queue.Changed -= OnJobChanged;
        }

        // ---- Suchindex ----

        IIndexControl? _index;
        int _indexPosted;   // 1 = eine Anzeige des Index ist eingeplant (jeder Thread)

        // für Tests
        internal string IndexText => IndexButton.IsVisible ? IndexBlock.Text ?? "" : "";

        /// <summary>
        /// Zeigt den Stand des Suchindex neben den Aufträgen („Index: 1.240 von 8.300“, Konzept 5.2) – auch ohne Aufträge; ein Klick hält das
        /// Lesen an bzw. setzt es fort (wie <c>index.pause</c>). <see cref="IIndexControl.Changed"/> kommt aus dem Hintergrund (UI-Thread).
        /// </summary>
        public void InitIndex(IIndexControl control)
        {
            ArgumentNullException.ThrowIfNull(control);
            _index = control;
            control.Changed += OnIndexChanged;
            IndexButton.Click += OnIndexClick;
            ShowIndex();
        }

        public void DetachIndex()
        {
            if (_index != null) _index.Changed -= OnIndexChanged;
            IndexButton.Click -= OnIndexClick;
            _index = null;
        }

        void OnIndexClick(object? sender, RoutedEventArgs e)
        {
            if (_index is not { } index) return;
            if (index.Progress.Paused) index.Resume();
            else index.Pause();
            ShowIndex();
        }

        /// <summary>Hintergrund: höchstens eine Anzeige einplanen.</summary>
        void OnIndexChanged()
        {
            if (Interlocked.Exchange(ref _indexPosted, 1) == 1) return;
            _uiDispatcher.Post(() =>
            {
                Volatile.Write(ref _indexPosted, 0);
                ShowIndex();
            }, DispatcherPriority.Background);
        }

        void ShowIndex()
        {
            IndexProgress p = _index?.Progress ?? IndexProgress.Idle;
            string? text = IndexStatus(p, FileColumns.Culture);
            IndexBlock.Text = text ?? "";
            IndexButton.IsVisible = text != null;
            ToolTip.SetTip(IndexButton, p.Problem != null ? p.Problem
                : p.Paused ? L.T("Klicken setzt den Aufbau des Index fort.") : L.T("Klicken hält den Aufbau des Index an."));
            UpdateVisible();
        }

        /// <summary>Text des Index in der Statuszeile; null = nichts zu zeigen (nichts zu lesen).</summary>
        internal static string? IndexStatus(IndexProgress p, CultureInfo culture)
        {
            if (p.Problem != null) return L.F("Index: {0}", p.Problem);
            if (p.Total > 0 && (p.Running || p.Paused))
            {
                string text = L.F("Index: {0} von {1}", p.Done.ToString("N0", culture), p.Total.ToString("N0", culture));
                return p.Paused ? text + " · " + L.T("angehalten") : text;
            }
            return p.Paused ? L.T("Index angehalten") : null;
        }

        /// <summary>
        /// Sprache umgeschaltet: Zeilen (samt Knöpfen) und Zusammenfassung neu aufbauen. Titel und Meldungen der Aufträge bleiben in der
        /// Sprache, in der sie entstanden sind.
        /// </summary>
        public void Retranslate()
        {
            bool hadFocus = IsKeyboardFocusWithin;
            Rows.Children.Clear();
            _rows.Clear();
            Refresh();
            ShowIndex();
            if (hadFocus && _expanded) FocusFirst();
        }

        /// <summary>app.queue: Liste ausklappen und den ersten Knopf fokussieren; false, wenn es keine Aufträge gibt.</summary>
        public bool ShowList()
        {
            Refresh();
            if (_rows.Count == 0) return false;
            Expand();
            UpdateLayout();
            FocusFirst();
            return true;
        }

        void Toggle()
        {
            if (_expanded) Collapse();
            else Expand();
        }

        void Expand()
        {
            _expanded = true;
            ListScroll.IsVisible = true;
            Arrow.Text = "▾";
        }

        void Collapse()
        {
            _expanded = false;
            ListScroll.IsVisible = false;
            Arrow.Text = "▴";
        }

        bool FocusFirst()
        {
            foreach (Control c in Rows.Children)
                if (c is Border { Tag: JobRow row } && row.FirstButton() is { } b)
                {
                    b.Focus(NavigationMethod.Tab);
                    return true;
                }
            return false;
        }

        // ---- Aktualisieren ----

        /// <summary>Hintergrund: höchstens eine Aktualisierung einplanen.</summary>
        void OnJobChanged(Job j)
        {
            if (Interlocked.Exchange(ref _posted, 1) == 1) return;
            _uiDispatcher.Post(Flush, DispatcherPriority.Background);
        }

        void Flush()
        {
            long wait = _last + Interval - Stopwatch.GetTimestamp();
            if (wait > 0)
            {
                _ = FlushLaterAsync(TimeSpan.FromSeconds((double)wait / Stopwatch.Frequency + 0.001));
                return;
            }
            Volatile.Write(ref _posted, 0);   // was ab jetzt kommt, plant neu ein
            Refresh();
        }

        /// <summary>Zu kurz nach der letzten Anzeige: einmal nachholen, sobald die Zeit um ist (die Fortsetzung kommt auf dem UI-Thread).</summary>
        async Task FlushLaterAsync(TimeSpan delay)
        {
            await Task.Delay(delay);
            try { Flush(); }
            catch (Exception ex)
            {
                Trace.TraceError("QueueBar: " + ex);
                Volatile.Write(ref _posted, 0);
            }
        }

        /// <summary>Sichtbar, solange es Aufträge gibt oder der Index etwas zu zeigen hat; der Balken der Aufträge nur mit Aufträgen.</summary>
        void UpdateVisible()
        {
            bool jobs = _queue?.Jobs.Count > 0;
            Header.IsVisible = jobs;
            IsVisible = jobs || IndexButton.IsVisible;
        }

        /// <summary>Zeigt den Stand aller Aufträge (UI-Thread).</summary>
        void Refresh()
        {
            _last = Stopwatch.GetTimestamp();
            if (_queue == null) return;
            bool hadFocus = IsKeyboardFocusWithin;
            IReadOnlyList<Job> jobs = _queue.Jobs;
            var present = new HashSet<Job>(jobs);
            foreach (Job gone in _rows.Keys.Where(j => !present.Contains(j)).ToList())
            {
                Rows.Children.Remove(_rows[gone].Root);
                _rows.Remove(gone);
            }
            CultureInfo culture = FileColumns.Culture;
            foreach (Job j in jobs)
            {
                if (!_rows.TryGetValue(j, out JobRow? row))
                {
                    row = new JobRow(j, this);
                    _rows.Add(j, row);
                    Rows.Children.Add(row.Root);
                }
                row.Update(culture);
            }
            ShowSummary(jobs, culture);
            UpdateVisible();
            if (jobs.Count == 0) Collapse();
            // der fokussierte Knopf ist verschwunden (ausgeblendet): nächsten nehmen, sonst zurück in die Liste
            if (hadFocus && !IsKeyboardFocusWithin && (!_expanded || !FocusFirst()))
            {
                Collapse();
                FocusReturnRequested?.Invoke();
            }
        }

        void ShowSummary(IReadOnlyList<Job> jobs, CultureInfo culture)
        {
            var active = jobs.Where(j => !j.IsFinished).ToList();
            var parts = new List<string>();
            double fraction = 0;
            if (active.Count == 0)
            {
                if (jobs.Count == 1)
                {
                    parts.Add(Glyph(jobs[0].State) + " " + jobs[0].Title);
                    parts.Add(StateText(jobs[0].State));
                }
                else
                {
                    // ab zwei Aufträgen (einer zeigt seinen Titel): Mehrzahl immer richtig
                    int problems = jobs.Count(j => j.State is JobState.DoneWithIssues or JobState.Failed);
                    parts.Add(L.F("{0} Aufträge beendet", jobs.Count));
                    if (problems > 0) parts.Add("⚠ " + L.F("{0} mit Problemen", problems));
                }
                fraction = 1;
            }
            else
            {
                long done = 0, total = 0;
                int filesDone = 0, filesTotal = 0;
                double speed = 0;
                foreach (Job j in active)
                {
                    JobProgress p = j.Progress;
                    done += p.BytesDone;
                    total += p.BytesTotal;
                    filesDone += p.FilesDone;
                    filesTotal += p.FilesTotal;
                    if (j.State == JobState.Running) speed += p.BytesPerSecond;
                }
                fraction = total > 0 ? (double)done / total : filesTotal > 0 ? (double)filesDone / filesTotal : 0;
                parts.Add(active.Count == 1 ? active[0].Title : L.F("{0} Aufträge", active.Count));
                if (total > 0 || filesTotal > 0) parts.Add(string.Format(culture, "{0:0} %", fraction * 100));
                if (speed > 0)
                {
                    parts.Add(Format.Size((long)speed, culture) + "/s");
                    if (total > done) parts.Add(L.F("noch {0}", Duration(TimeSpan.FromSeconds(Math.Min((total - done) / speed, 359_999d)))));
                }
                if (active.Any(j => j.State == JobState.WaitingForAnswer)) parts.Add(L.T("wartet auf Antwort"));
                else if (active.All(j => j.State == JobState.Paused)) parts.Add(L.T("angehalten"));
            }
            SummaryBlock.Text = string.Join(" · ", parts);
            Overall.Value = Math.Clamp(fraction, 0, 1);
        }

        /// <summary>"0:42", "12:05", "1:02:03".</summary>
        internal static string Duration(TimeSpan t)
        {
            if (t.TotalSeconds > 359_999) t = TimeSpan.FromSeconds(359_999);   // höchstens 99:59:59
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            int h = (int)t.TotalHours;
            return h > 0
                ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", h, t.Minutes, t.Seconds)
                : string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", t.Minutes, t.Seconds);
        }

        static string StateText(JobState s) => s switch
        {
            JobState.Waiting => L.T("Wartet"),
            JobState.Running => L.T("Läuft"),
            JobState.Paused => L.T("Angehalten"),
            JobState.WaitingForAnswer => L.T("wartet auf Antwort"),
            JobState.Done => L.T("Fertig"),
            JobState.DoneWithIssues => L.T("Fertig mit Problemen"),
            JobState.Failed => L.T("Fehlgeschlagen"),
            _ => L.T("Abgebrochen"),
        };

        static string Glyph(JobState s) => s switch
        {
            JobState.Done => "✔",
            JobState.DoneWithIssues or JobState.Failed => "⚠",
            JobState.Cancelled => "✖",
            JobState.Paused => "⏸",
            JobState.WaitingForAnswer => "?",
            _ => "▶",
        };

        // ---- eine Zeile je Auftrag ----

        /// <summary>Die Steuerelemente eines Auftrags; werden nur aktualisiert, nicht neu gebaut (der Fokus bleibt auf seinem Knopf).</summary>
        sealed class JobRow
        {
            readonly Job _job;
            readonly QueueBar _owner;
            readonly TextBlock _glyph, _title, _state, _file, _counts, _issues;
            readonly ProgressBar _bar;

            public JobRow(Job job, QueueBar owner)
            {
                _job = job;
                _owner = owner;
                _glyph = new TextBlock { Width = 18, FontSize = 14, VerticalAlignment = VerticalAlignment.Top };
                _title = new TextBlock { FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.PathSegmentEllipsis };
                _state = new TextBlock { Margin = new Thickness(10, 0, 0, 0) };
                _state.Classes.Add("muted");
                _file = new TextBlock { TextTrimming = TextTrimming.PathSegmentEllipsis };
                _file.Classes.Add("muted");
                _counts = new TextBlock();
                _counts.Classes.Add("muted");
                _issues = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
                _issues.Classes.Add("error");
                _bar = new ProgressBar { Minimum = 0, Maximum = 1, Height = 4, MinHeight = 0, Margin = new Thickness(0, 3, 0, 0) };

                Answer = Make(L.T("Antworten"), () => _owner._prompt?.Reopen(_job));
                PauseResume = Make(L.T("Anhalten"), () =>
                {
                    if (_job.State == JobState.Paused) _owner._queue?.Resume(_job);
                    else _owner._queue?.Pause(_job);
                });
                CancelJob = Make(L.T("Abbrechen"), () => _owner._queue?.Cancel(_job));
                Dismiss = Make(L.T("Ausblenden"), () =>
                {
                    _owner._queue?.Dismiss(_job);
                    _owner.Refresh();
                });
                Explain = Make(L.T("Erklären (KI)"), () => _owner.ExplainRequested?.Invoke(_job));

                var head = new DockPanel();
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(10, 0, 0, 0) };
                foreach (Button b in new[] { Answer, PauseResume, CancelJob, Explain, Dismiss }) buttons.Children.Add(b);
                DockPanel.SetDock(buttons, Dock.Right);
                DockPanel.SetDock(_state, Dock.Right);
                head.Children.Add(buttons);
                head.Children.Add(_state);
                head.Children.Add(_title);
                var body = new StackPanel { Spacing = 1, Children = { head, _file, _counts, _bar, _issues } };
                var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
                Grid.SetColumn(body, 1);
                grid.Children.Add(_glyph);
                grid.Children.Add(body);
                Root = new Border { Child = grid, Tag = this };
                Root.Classes.Add("jobrow");
            }

            public Border Root { get; }
            public Button Answer { get; }
            public Button PauseResume { get; }
            public Button CancelJob { get; }
            public Button Dismiss { get; }
            public Button Explain { get; }

            /// <summary>Alles, was die Zeile zeigt (für Tests).</summary>
            public string Text
            {
                get
                {
                    var sb = new StringBuilder();
                    foreach (TextBlock t in new[] { _glyph, _title, _state, _file, _counts, _issues })
                        if (t.IsVisible && !string.IsNullOrEmpty(t.Text)) sb.Append(t.Text).Append(' ');
                    return sb.ToString();
                }
            }

            public Button? FirstButton()
                => new[] { Answer, PauseResume, CancelJob, Explain, Dismiss }.FirstOrDefault(b => b.IsVisible && b.IsEnabled);

            static Button Make(string text, Action click)
            {
                var b = new Button { Content = text };
                b.Click += (_, _) => click();
                return b;
            }

            public void Update(CultureInfo culture)
            {
                JobState s = _job.State;
                JobProgress p = _job.Progress;
                bool finished = _job.IsFinished;
                _glyph.Text = Glyph(s);
                _title.Text = _job.Title;
                ToolTip.SetTip(_title, _job.Title);
                _state.Text = StateText(s);
                _file.Text = finished ? "" : p.CurrentFile;
                _file.IsVisible = !finished && p.CurrentFile.Length > 0;
                _counts.Text = Counts(p, s, culture);
                _counts.IsVisible = _counts.Text.Length > 0;
                _bar.Value = p.BytesTotal > 0 ? (double)p.BytesDone / p.BytesTotal : p.FilesTotal > 0 ? (double)p.FilesDone / p.FilesTotal : 0;
                _bar.IsVisible = !finished;
                IReadOnlyList<JobIssue> issues = finished ? _job.Issues : Array.Empty<JobIssue>();
                _issues.IsVisible = issues.Count > 0;
                _issues.Text = Issues(issues);
                Answer.IsVisible = s == JobState.WaitingForAnswer;
                PauseResume.IsVisible = !finished;
                PauseResume.Content = s == JobState.Paused ? L.T("Fortsetzen") : L.T("Anhalten");
                CancelJob.IsVisible = !finished;
                Dismiss.IsVisible = finished;
                // Fehler erklären (KI): nur beendet mit Problemen und mit eingerichteter Funktion
                Explain.IsVisible = finished && issues.Count > 0 && (s is JobState.DoneWithIssues or JobState.Failed)
                    && _owner.ExplainAvailable?.Invoke() == true;
            }

            static string Counts(JobProgress p, JobState s, CultureInfo culture)
            {
                if (p.FilesTotal == 0 && p.BytesTotal == 0) return "";
                string done = Format.Size(p.BytesDone, culture), total = Format.Size(p.BytesTotal, culture);
                // Einzahl und Mehrzahl als eigene Texte (Ruling R27)
                string text = p.FilesTotal == 1
                    ? L.F("{0} von 1 Datei · {1} von {2}", p.FilesDone, done, total)
                    : L.F("{0} von {1} Dateien · {2} von {3}", p.FilesDone, p.FilesTotal, done, total);
                if (s == JobState.Running && p.BytesPerSecond > 0)
                {
                    text += " · " + Format.Size((long)p.BytesPerSecond, culture) + "/s";
                    if (p.Remaining is { } r) text += " · " + L.F("noch {0}", Duration(r));
                }
                return text;
            }

            static string Issues(IReadOnlyList<JobIssue> issues)
            {
                if (issues.Count == 0) return "";
                var lines = issues.Take(MaxIssues).Select(i => i.Path.Length > 0 ? i.Path + ": " + i.Message : i.Message).ToList();
                if (issues.Count > MaxIssues) lines.Add(L.F("… und {0} weitere", issues.Count - MaxIssues));
                return string.Join("\n", lines);
            }
        }
    }
}
