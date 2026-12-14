using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Controls;
using Aitri.Views;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Kopier-/Verschiebedialog (F5/F6): zuerst die Quelle (Namen der Quellen, bis zu fünf, und ihr Ordner; aus der Auswahl, B3), dann „{n} markierte Elemente ({Größe}) nach:“ (ein Eintrag: sein Name), darunter das Ziel – vorbelegt mit dem
    /// Vorschlag (Ordner des anderen Panels), bearbeitbar, mit Ordnervorschlägen (↓/↑ wählen, Tab übernimmt; gelesen nie auf dem UI-Thread,
    /// erst wenn das Tippen ruht) – und die Kästchen Prüfsumme, Zeiten, Attribute, Nur neuere überschreiben (vorbelegt aus dem Vorschlag).
    /// „Kopieren“ bzw. „Verschieben“ (Enter, in die Warteschlange) oder „Sofort starten“ (Alt+S, sofort und parallel) liefern die geänderte <see cref="CopyRequest"/>, Esc null. Die Größe wird
    /// im Hintergrund gezählt und nachgetragen; Enter wartet nicht darauf. Relative Ziele gelten vom Ordner der Quellen aus, aus einer Liste
    /// von ihrem Ausgangsordner (<see cref="CopyRequest.ListBaseDir"/>; ohne einen nur vollständige Pfade).
    /// Aus einem Listen-Tab (<see cref="CopyRequest.FromList"/>, Konzept 5.1) gibt es den Schalter „Ordnerstruktur beibehalten“ (Alt+B,
    /// Vorgabe aus): an, liefert der Dialog die Unterordner des Vorschlags (<see cref="CopyRequest.TargetSubdirs"/>); aus, keine – flach.
    /// </summary>
    public partial class CopyDialog : Overlay
    {
        const int MaxSuggestions = 50;
        static readonly TimeSpan SuggestDelay = TimeSpan.FromMilliseconds(150);

        readonly CancellationTokenSource _closed = new();
        readonly List<string> _suggestions = new();
        CopyRequest? _proposal;
        IFileSystem? _fs;
        bool _showHidden;
        string _what = "", _size = "…";
        string? _quietText;          // vom Programm gesetzter Text: dessen (verzögerte) Änderung löst keine Vorschläge aus
        string _suggestDir = "";
        bool _picked;                // ein Vorschlag wurde mit ↓/↑ gewählt (Enter übernimmt ihn statt zu bestätigen)
        CancellationTokenSource? _suggestCts;
        int _suggestGen;

        public CopyDialog()
        {
            InitializeComponent();
            QueueButton.Click += (_, _) => Submit(startNow: false);
            ParallelButton.Click += (_, _) => Submit(startNow: true);
            CancelButton.Click += (_, _) => Cancel();
            Target.AddHandler(KeyDownEvent, OnTargetKeyDown, RoutingStrategies.Tunnel);
            Target.TextChanged += (_, _) =>
            {
                TargetError.IsVisible = false;
                if (_quietText != null && Target.Text == _quietText)
                {
                    _quietText = null;
                    return;
                }
                _quietText = null;
                StartSuggestions();
            };
            Suggestions.RowClicked += Accept;
            _ = Result.ContinueWith(_ => _closed.Cancel(), TaskScheduler.Default);   // Zählen und Vorschläge enden mit dem Dialog
        }

        /// <param name="proposal">Quellen, vorgeschlagenes Ziel, Optionen (eigene Kopie – der Dialog ändert sie nicht).</param>
        /// <param name="fs">Für Größe und Ordnervorschläge (nur im Hintergrund benutzt).</param>
        /// <param name="showHidden">Versteckte Ordner vorschlagen.</param>
        public CopyDialog(CopyRequest proposal, IFileSystem fs, bool showHidden) : this()
        {
            _proposal = proposal;
            _fs = fs;
            _showHidden = showHidden;
            string heading = proposal.Move ? L.T("Verschieben") : L.T("Kopieren");
            HeadingText.Text = heading;
            AutomationProperties.SetName(this, heading);
            QueueButton.Content = proposal.Move ? L.T("_Verschieben") : L.T("_Kopieren");
            ExplainBlock.Text = proposal.Move
                ? L.T("Verschieben reiht den Auftrag in die Warteschlange ein; Sofort starten läuft gleich und parallel zu anderen.")
                : L.T("Kopieren reiht den Auftrag in die Warteschlange ein; Sofort starten läuft gleich und parallel zu anderen.");
            _what = proposal.Sources.Count == 1 ? Format.Shorten(FsPath.Name(proposal.Sources[0])) : "";
            ShowSource(proposal, fs.NameComparer);
            ShowSummary();
            SetTarget(proposal.TargetDir);
            CopyDefaults o = proposal.Options;
            Verify.IsChecked = o.Verify;
            KeepTimes.IsChecked = o.KeepTimes;
            KeepAttributes.IsChecked = o.KeepAttributes;
            OnlyNewer.IsChecked = o.OnlyNewer;
            KeepStructure.IsVisible = proposal.FromList;
            KeepStructure.IsChecked = false;   // Konzept 5.1: standardmäßig flach
            _ = MeasureAsync(fs, proposal.Sources, _closed.Token);
        }

        // für Tests
        internal TextBox TargetBox => Target;
        internal string SummaryText => Summary.Text ?? "";
        internal string SourceText => SourceBlock.Text ?? "";
        internal string HelpText => ExplainBlock.Text ?? "";
        internal CheckBox VerifyBox => Verify;
        internal CheckBox KeepTimesBox => KeepTimes;
        internal CheckBox KeepAttributesBox => KeepAttributes;
        internal CheckBox OnlyNewerBox => OnlyNewer;
        internal CheckBox KeepStructureBox => KeepStructure;
        internal string TargetErrorText => TargetError.IsVisible ? TargetError.Text ?? "" : "";
        internal IReadOnlyList<string> SuggestionNames => _suggestions;

        public override void FocusInitial()
        {
            Target.Focus(NavigationMethod.Tab);
            Target.SelectAll();
        }

        void ShowSummary()
        {
            int n = _proposal?.Sources.Count ?? 0;
            Summary.Text = n == 1 ? L.F("„{0}“ ({1}) nach:", _what, _size) : L.F("{0} markierte Elemente ({1}) nach:", n, _size);
        }

        /// <summary>Die Quelle (Konzept 5.4): die Namen der Quellen (<see cref="Format.Names"/>) und ihre Herkunft (<see cref="From"/>) – aus der Auswahl, ohne Dateizugriff.</summary>
        void ShowSource(CopyRequest proposal, StringComparer cmp)
        {
            IReadOnlyList<string> sources = proposal.Sources;
            if (sources.Count == 0) return;
            string names = Format.Names(sources.Select(FsPath.Name).ToList());
            SourceBlock.Text = From(proposal, cmp) is { } from ? names + "\n" + from : names;
        }

        /// <summary>
        /// „aus …“: der Ordner der Quellen. Aus einer Liste mit Quellen in mehreren Ordnern (S4-R14): liegen alle unter ihrem Ausgangsordner
        /// in der flachen Ansicht, „aus {Ausgangsordner} und Unterordnern“; ein Suchergebnis (und jede andere Liste) sagt immer „aus {n} Ordnern“.
        /// Null bei einer Wurzel als Quelle.
        /// </summary>
        static string? From(CopyRequest p, StringComparer cmp)
        {
            var dirs = new HashSet<string>(cmp);
            foreach (string s in p.Sources) dirs.Add(FsPath.Normalize(FsPath.Parent(s) ?? s));
            if (!p.FromList || dirs.Count == 1) return FsPath.Parent(p.Sources[0]) is { } dir ? L.F("aus {0}", dir) : null;
            if (p.FromListKind == ListKind.Flat && p.ListBaseDir is { } baseDir && p.Sources.All(s => FsPath.IsSameOrInside(baseDir, s, cmp))) return L.F("aus {0} und Unterordnern", baseDir);
            return L.F("aus {0} Ordnern", dirs.Count);
        }

        /// <summary>Hintergrund: Größe aller Quellen (samt Ordnerinhalt); erscheint, sobald gezählt, solange der Dialog offen ist.</summary>
        async Task MeasureAsync(IFileSystem fs, IReadOnlyList<string> sources, CancellationToken ct)
        {
            try
            {
                DeleteSummary s = await Task.Run(() => DeleteJob.Measure(fs, sources, ct), ct);
                if (ct.IsCancellationRequested) return;
                _size = Format.Size(s.Bytes, FileColumns.Culture);
                ShowSummary();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: ohne Größe bleibt der Dialog bedienbar
                Trace.TraceWarning("CopyDialog: Größe: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        void SetTarget(string text)
        {
            _quietText = text;
            Target.Text = text;
            Target.CaretIndex = text.Length;
        }

        void Submit(bool startNow)
        {
            if (_proposal == null) return;
            // relative Ziele: vom Ordner der Quellen aus; aus einer Liste von ihrem Ausgangsordner – ohne einen (Suche über mehrere Orte) gibt
            // es keinen Bezug, dann nur vollständige Pfade
            string text = Target.Text ?? "";
            string? baseDir = _proposal.FromList ? _proposal.ListBaseDir : FsPath.Parent(_proposal.Sources.FirstOrDefault() ?? "") ?? _proposal.TargetDir;
            if (baseDir == null && text.Trim().Length > 0 && !PathBar.IsAbsolute(text))
            {
                ShowTargetError(L.T("Die Liste stammt aus mehreren Orten – bitte einen vollständigen Zielordner angeben."));
                return;
            }
            string? target = PathBar.Resolve(text, baseDir ?? "");
            if (target == null)
            {
                ShowTargetError(L.T("Bitte einen Zielordner angeben."));
                return;
            }
            var options = new CopyDefaults
            {
                Verify = Verify.IsChecked == true,
                KeepTimes = KeepTimes.IsChecked == true,
                KeepAttributes = KeepAttributes.IsChecked == true,
                OnlyNewer = OnlyNewer.IsChecked == true,
            };
            // die Unterordner je Quelle nur mit „Ordnerstruktur beibehalten“; sonst flach (F24)
            IReadOnlyList<string>? subdirs = _proposal.FromList && KeepStructure.IsChecked == true ? _proposal.TargetSubdirs : null;
            Close(_proposal with { TargetDir = target, Options = options, StartNow = startNow, TargetSubdirs = subdirs });
        }

        void ShowTargetError(string message)
        {
            TargetError.Text = message;
            TargetError.IsVisible = true;
            Target.Focus(NavigationMethod.Tab);
        }

        void OnTargetKeyDown(object? sender, KeyEventArgs e)
        {
            bool open = Suggestions.IsVisible && _suggestions.Count > 0;
            switch (e.Key)
            {
                case Key.Enter when e.KeyModifiers == KeyModifiers.None:
                    if (open && _picked) Accept(Suggestions.SelectedIndex);
                    else Submit(startNow: false);
                    break;
                case Key.Down when open:
                    if (_picked) Suggestions.Move(1);
                    _picked = true;
                    break;
                case Key.Up when open:
                    Suggestions.Move(-1);
                    _picked = true;
                    break;
                case Key.Tab when open && e.KeyModifiers == KeyModifiers.None:
                    Accept(Math.Max(Suggestions.SelectedIndex, 0));
                    break;
                case Key.Escape when open:
                    CloseSuggestions();
                    break;
                default:
                    return;
            }
            e.Handled = true;
        }

        /// <summary>Übernimmt einen Vorschlag ins Feld, mit Trennzeichen am Ende (zum Weitertippen; zeigt die Ordner darin).</summary>
        void Accept(int i)
        {
            if (i < 0 || i >= _suggestions.Count) return;
            string path = FsPath.Combine(_suggestDir, _suggestions[i]);
            CloseSuggestions();
            Target.Text = path + Path.DirectorySeparatorChar;
            Target.CaretIndex = Target.Text.Length;
            Target.Focus(NavigationMethod.Tab);
        }

        void StartSuggestions()
        {
            _suggestCts?.Cancel();
            if (_fs == null || !PathBar.CompletionQuery(Target.Text ?? "", out string dir, out string prefix))
            {
                CloseSuggestions();
                return;
            }
            var cts = _suggestCts = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
            int gen = ++_suggestGen;
            _ = SuggestAsync(gen, _fs, dir, prefix, _showHidden, cts.Token);
        }

        async Task SuggestAsync(int gen, IFileSystem fs, string dir, string prefix, bool hidden, CancellationToken ct)
        {
            List<string> names;
            try
            {
                await Task.Delay(SuggestDelay, ct);
                names = await Task.Run(() => PathBar.SubFolders(fs, dir, hidden, prefix, ct), ct);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: ein nicht lesbarer Ordner hat einfach keine Vorschläge
                Trace.TraceWarning("CopyDialog: Vorschläge für " + dir + ": " + ex.GetType().Name + ": " + ex.Message);
                names = [];
            }
            if (gen != _suggestGen || IsClosed) return;
            if (names.Count > MaxSuggestions) names.RemoveRange(MaxSuggestions, names.Count - MaxSuggestions);
            _suggestDir = dir;
            _suggestions.Clear();
            _suggestions.AddRange(names);
            _picked = false;
            Suggestions.SetRows(names.Select(n => ((Control)new TextBlock { Text = n, VerticalAlignment = VerticalAlignment.Center }, true)).ToList(), 0);
            Suggestions.IsVisible = names.Count > 0;
        }

        void CloseSuggestions()
        {
            _suggestGen++;
            _suggestions.Clear();
            _picked = false;
            Suggestions.IsVisible = false;
        }
    }
}
