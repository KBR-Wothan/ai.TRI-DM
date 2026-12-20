using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Aitri.Views
{
    /// <summary>Ein Eintrag der Wahl „Job und Ziel“: ein Ziel eines Sicherungs-Jobs.</summary>
    public sealed record RestoreChoice(BackupJobDefinition Job, JobTarget Target)
    {
        public bool Encrypted => Target.Store == TargetStore.Encrypted;

        public override string ToString() => L.F("{0} – {1} ({2})", Job.Name, TargetJob.DisplayName(Target), TargetJobTexts.StoreText(Target.Store));
    }

    /// <summary>Ein Stand in der Liste: Datum (Ortszeit), Rechner, kurze Kennung.</summary>
    public sealed record SnapshotRow(SnapshotInfo Info)
    {
        public override string ToString() =>
            L.F("{0} · {1} · {2}", Info.TimeUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture), Info.Host, Info.ShortId);
    }

    /// <summary>
    /// „Wiederherstellen …“ (Spec 4.9, U15) aus einem verschlüsselten Ziel, in einem Dialog mit vier Schritten von oben nach unten: Job und Ziel
    /// → Stände mit der Marke des Ziels (neueste zuerst; im Hintergrund, abbrechbar, auch wenn restic hängt) → „alles“ oder eine Quelle →
    /// Zielordner (neu oder leer, außerhalb der Quellen und des Ziels; der Dialog sagt, wo die Dateien danach liegen: Struktur der Sicherung,
    /// Laufwerk als erster Ordner). „Wiederherstellen“ liest Job und Ziel frisch, lässt den Ordner prüfen und startet einen Auftrag der
    /// Warteschlange (<see cref="IBackupHost.StartRestore"/>); der prüft den Ordner unmittelbar vor restic noch einmal. Spiegel- und
    /// Zeitreise-Ziele: Hinweis auf „Vergleichen“ und „Kopie holen“. Ergebnis: true = gestartet.
    /// </summary>
    public sealed class RestoreDialog : Window
    {
        readonly ITargetJobHost _host;
        readonly IBackupHost _backup;
        readonly Guid? _jobId;
        readonly string? _targetId;
        readonly ComboBox _choice = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
        readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        readonly ListBox _snapshots = new() { Height = 150 };
        readonly Button _loadCancel = new() { Content = L.T("Laden a_nhalten"), IsVisible = false };
        readonly RadioButton _all = new() { Content = L.T("_Alles"), IsChecked = true, GroupName = @"wiederherstellen-umfang" };
        readonly RadioButton _one = new() { Content = L.T("_Eine Quelle:"), GroupName = @"wiederherstellen-umfang" };
        readonly ComboBox _source = new() { MinWidth = 320, IsEnabled = false };
        readonly TextBox _folder = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
        readonly Button _browse = new() { Content = L.T("_Durchsuchen …") };
        readonly TextBlock _structure = EncryptionUi.Hint("");
        readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 18 };
        readonly Button _start = new() { Content = L.T("_Wiederherstellen"), IsDefault = true, Classes = { "accent" } };
        readonly Button _cancel = new() { Content = L.T("Ab_brechen"), IsCancel = true };
        IReadOnlyList<JobSource> _sources = [];
        CancellationTokenSource? _loadCts;
        bool _listing = true, _busy, _closed;

        /// <summary>Text für Spiegel- und Zeitreise-Ziele (Spec 4.9): dort liegen die Dateien lesbar, zurück über Vergleich und „Kopie holen“.</summary>
        public static string UnencryptedHint => L.T("Dieses Ziel ist nicht verschlüsselt: Seine Dateien liegen lesbar am Ziel. Zum Zurückholen im Fenster „Daten sichern“ „Vergleichen“ wählen und dort mit „Kopie holen“ (F5) in einen eigenen Ordner holen.");

        /// <param name="host">Fenster-Host „sichern“ (Jobs, Ordnerwahl) mit <see cref="ITargetJobHost.Backup"/>.</param>
        /// <param name="jobId">Vorgewählter Job (aus dem Fenster); sonst der erste mit einem verschlüsselten Ziel.</param>
        /// <param name="targetId">Vorgewähltes Ziel; sonst das erste verschlüsselte des Jobs.</param>
        public RestoreDialog(ITargetJobHost host, Guid? jobId = null, string? targetId = null)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _backup = host.Backup ?? throw new ArgumentException(@"Fenster-Host ohne Verschlüsselung", nameof(host));
            _jobId = jobId;
            _targetId = targetId;
            Title = L.T("Wiederherstellen");
            EncryptionUi.Dress(this, 720, 640);

            AutomationProperties.SetName(_source, L.T("Quelle"));
            ToolTip.SetTip(_start, L.T("Prüft den Zielordner und holt den gewählten Stand als Auftrag der Warteschlange (Fortschritt und Abbruch dort)."));
            ToolTip.SetTip(_loadCancel, L.T("Das Laden der Stände abbrechen (z. B. wenn das Ziel nicht antwortet)."));

            var p = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
            p.Children.Add(EncryptionUi.Text(L.T("Holt einen Stand eines verschlüsselten Ziels in einen neuen oder leeren Ordner. Vorhandene Dateien werden nie überschrieben, an den Quellen und am Ziel ändert sich nichts.")));
            p.Children.Add(EncryptionUi.Field(L.T("_Job und Ziel:"), _choice));
            p.Children.Add(_hint);
            var standsHead = new DockPanel();
            DockPanel.SetDock(_loadCancel, Dock.Right);
            standsHead.Children.Add(_loadCancel);
            standsHead.Children.Add(new Label { Content = L.T("_Stände:"), Target = _snapshots, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Bottom });
            p.Children.Add(standsHead);
            p.Children.Add(_snapshots);
            p.Children.Add(_all);
            var one = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            one.Children.Add(_one);
            one.Children.Add(_source);
            p.Children.Add(one);
            var folderRow = new DockPanel();
            DockPanel.SetDock(_browse, Dock.Right);
            _browse.Margin = new Thickness(8, 0, 0, 0);
            folderRow.Children.Add(_browse);
            folderRow.Children.Add(_folder);
            // die Beschriftung zeigt auf das Eingabefeld, nicht auf die Zeile mit „Durchsuchen“
            var folderField = new StackPanel { Spacing = 2 };
            folderField.Children.Add(new Label { Content = L.T("_Zielordner:"), Target = _folder, Padding = new Thickness(0) });
            folderField.Children.Add(folderRow);
            p.Children.Add(folderField);
            p.Children.Add(_structure);
            p.Children.Add(_message);

            var buttons = EncryptionUi.Buttons(_start, _cancel);
            buttons.Margin = new Thickness(16, 0, 16, 16);
            var dock = new DockPanel();
            DockPanel.SetDock(buttons, Dock.Bottom);
            dock.Children.Add(buttons);
            dock.Children.Add(new ScrollViewer { Content = p });
            Content = dock;

            _choice.SelectionChanged += async (_, _) => await ChoiceChangedAsync();
            _snapshots.SelectionChanged += (_, _) => UpdateButtons();
            _all.IsCheckedChanged += (_, _) => ScopeChanged();
            _source.SelectionChanged += (_, _) => ShowStructure();
            _folder.TextChanged += (_, _) => ShowStructure();
            _browse.Click += async (_, _) => await BrowseAsync();
            _loadCancel.Click += (_, _) => _loadCts?.Cancel();
            _start.Click += async (_, _) => await StartAsync();
            _cancel.Click += (_, _) => Close(false);
            Opened += async (_, _) => await ListAsync();
            Closed += (_, _) =>
            {
                _closed = true;
                _loadCts?.Cancel();
            };
            ShowStructure();
            UpdateButtons();
        }

        /// <summary>Nur für Tests: die Bedienelemente.</summary>
        internal (ComboBox Choice, TextBlock Hint, ListBox Snapshots, Button LoadCancel, RadioButton All, RadioButton One, ComboBox Source,
            TextBox Folder, Button Browse, TextBlock Structure, TextBlock Message, Button Start, Button Cancel) Parts
            => (_choice, _hint, _snapshots, _loadCancel, _all, _one, _source, _folder, _browse, _structure, _message, _start, _cancel);

        /// <summary>Nur für Tests: werden Jobs oder Stände gerade geladen?</summary>
        internal bool Loading => _listing || _loadCts != null;

        RestoreChoice? Current => _choice.SelectedItem as RestoreChoice;

        void Say(string text, bool error)
        {
            _message.Text = text;
            _message.Foreground = error ? Brushes.Firebrick : null;
        }

        void UpdateButtons()
        {
            bool loading = _loadCts != null;
            bool ready = !_busy && !loading && !_listing && Current is { Encrypted: true } && _snapshots.SelectedItem is SnapshotRow;
            _start.IsEnabled = ready;
            _choice.IsEnabled = !_busy && !_listing;
            _snapshots.IsEnabled = !_busy && Current is { Encrypted: true };
            _all.IsEnabled = _one.IsEnabled = !_busy;
            _source.IsEnabled = !_busy && _one.IsChecked == true && _sources.Count > 0;
            _folder.IsEnabled = _browse.IsEnabled = !_busy;
            _loadCancel.IsVisible = _loadCancel.IsEnabled = loading;
        }

        /// <summary>Alle Ziele der Sicherungs-Jobs (im Hintergrund gelesen); vorgewählt wie im Konstruktor beschrieben.</summary>
        async Task ListAsync()
        {
            JobStore store = _host.Jobs;
            List<RestoreChoice> choices;
            try
            {
                choices = await Task.Run(() => store.All().OfType<BackupJobDefinition>().OrderBy(j => j.Name, StringComparer.CurrentCultureIgnoreCase)
                    .SelectMany(j => j.Targets.Select(t => new RestoreChoice(j, t))).ToList());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _listing = false;
                Say(L.F("Die Jobs ließen sich nicht lesen: {0}", e.Message), true);
                UpdateButtons();
                return;
            }
            if (_closed) return;
            _listing = false;
            if (choices.Count == 0)
            {
                Say(L.T("Es gibt noch keinen Sicherungs-Job mit Zielen."), false);
                UpdateButtons();
                return;
            }
            IEnumerable<RestoreChoice> mine = _jobId is Guid id ? choices.Where(c => c.Job.Id == id) : choices;
            RestoreChoice pick = mine.FirstOrDefault(c => _targetId != null && string.Equals(c.Target.Id, _targetId, StringComparison.OrdinalIgnoreCase))
                ?? mine.FirstOrDefault(c => c.Encrypted) ?? mine.FirstOrDefault() ?? choices.FirstOrDefault(c => c.Encrypted) ?? choices[0];
            _choice.ItemsSource = choices;
            _choice.SelectedItem = pick;   // lädt die Stände (SelectionChanged)
            UpdateButtons();
        }

        /// <summary>Job und Ziel gewechselt: Quellen übernehmen; verschlüsselt → Stände laden, sonst der Hinweis auf „Kopie holen“.</summary>
        async Task ChoiceChangedAsync()
        {
            // die laufende Abfrage gehört zur alten Wahl: abbrechen, ohne Meldung
            CancellationTokenSource? old = _loadCts;
            _loadCts = null;
            old?.Cancel();
            _snapshots.ItemsSource = null;
            Say("", false);
            if (Current is not { } c)
            {
                UpdateButtons();
                return;
            }
            _sources = c.Job.Sources.ToList();
            _source.ItemsSource = _sources.Select(s => L.F("{0} ({1})", s.Name.Length > 0 ? s.Name : Path.GetFileName(s.Path.TrimEnd('\\', '/')), s.Path)).ToList();
            _source.SelectedIndex = _sources.Count > 0 ? 0 : -1;
            ShowStructure();
            _hint.IsVisible = !c.Encrypted;
            _hint.Text = c.Encrypted ? "" : UnencryptedHint;
            UpdateButtons();
            if (c.Encrypted) await LoadAsync(c);
        }

        /// <summary>Die Stände im Hintergrund; „Laden anhalten“ und Schließen brechen ab, auch wenn restic nicht antwortet.</summary>
        async Task LoadAsync(RestoreChoice c)
        {
            var cts = new CancellationTokenSource();
            _loadCts = cts;
            UpdateButtons();
            Say(L.T("Lade die Stände des Ziels …"), false);
            try
            {
                IReadOnlyList<SnapshotInfo> list = await _backup.SnapshotsAsync(c.Job, c.Target, cts.Token).WaitAsync(cts.Token);
                if (_closed || !ReferenceEquals(_loadCts, cts)) return;
                var rows = list.Select(s => new SnapshotRow(s)).ToList();
                _snapshots.ItemsSource = rows;
                _snapshots.SelectedIndex = rows.Count > 0 ? 0 : -1;
                Say(rows.Count > 0 ? "" : L.T("Am Ziel gibt es noch keinen Stand dieses Jobs."), false);
            }
            catch (OperationCanceledException)
            {
                if (!_closed && ReferenceEquals(_loadCts, cts)) Say(L.T("Laden der Stände abgebrochen."), false);
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                if (!_closed && ReferenceEquals(_loadCts, cts)) Say(e.Message, true);
            }
            finally
            {
                if (ReferenceEquals(_loadCts, cts))
                {
                    _loadCts = null;
                    if (!_closed) UpdateButtons();
                }
                cts.Dispose();
            }
        }

        void ScopeChanged()
        {
            UpdateButtons();
            ShowStructure();
        }

        /// <summary>Die gewählten Quellen: eine oder alle.</summary>
        IEnumerable<JobSource> Chosen() =>
            _one.IsChecked == true ? (_source.SelectedIndex >= 0 && _source.SelectedIndex < _sources.Count ? [_sources[_source.SelectedIndex]] : []) : _sources;

        /// <summary>Wo die Dateien danach liegen: Struktur der Sicherung, Laufwerk als erster Ordner (nur Text, kein Dateizugriff).</summary>
        void ShowStructure()
        {
            string dir = (_folder.Text ?? "").Trim();
            bool full;
            try { full = dir.Length > 0 && Path.IsPathFullyQualified(dir); }
            catch (ArgumentException) { full = false; }
            List<string> where = full ? Chosen().Select(s => Restored(dir, s.Path)).ToList() : [];
            _structure.Text = where.Count > 0
                ? L.F("Die Dateien kommen mit der Ordnerstruktur der Sicherung zurück (Laufwerk als erster Ordner): {0}", string.Join(", ", where))
                : L.T("Die Dateien kommen mit der Ordnerstruktur der Sicherung zurück: das Laufwerk als erster Ordner, z. B. „C\\Daten\\Docs“ im gewählten Ordner.");
        }

        /// <summary>„C:\Daten\Docs“ unter <paramref name="dir"/> → „&lt;dir&gt;\C\Daten\Docs“ (so legt restic es an; dieselbe Regel wie der
        /// Sicherungskern, <see cref="SourceVolumes.RestoredPath"/>). Ein Pfad, der weder Laufwerks- noch Netzpfad ist: wie er ist.</summary>
        internal static string Restored(string dir, string source)
        {
            try { return SourceVolumes.RestoredPath(dir, source ?? ""); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return source ?? ""; }
        }

        async Task BrowseAsync()
        {
            string? dir = await _host.PickFolderAsync(this, L.T("Zielordner für das Wiederherstellen (neu oder leer)"));
            if (dir != null && !_closed) _folder.Text = dir;
        }

        /// <summary>Job und Ziel frisch lesen, den Ordner prüfen lassen, dann den Auftrag starten und schließen.</summary>
        async Task StartAsync()
        {
            if (_busy || Current is not { Encrypted: true } c || _snapshots.SelectedItem is not SnapshotRow snap) return;
            string dir = (_folder.Text ?? "").Trim();
            if (dir.Length == 0)
            {
                Say(L.T("Bitte einen Zielordner wählen – einen neuen oder leeren Ordner außerhalb der Quellen und des Ziels."), true);
                return;
            }
            JobSource? source = _one.IsChecked == true ? Chosen().FirstOrDefault() : null;
            if (_one.IsChecked == true && source == null)
            {
                Say(L.T("Bitte eine Quelle wählen."), true);
                return;
            }
            _busy = true;
            UpdateButtons();
            Say(L.T("Prüfe den Zielordner …"), false);
            try
            {
                JobStore store = _host.Jobs;
                // der gespeicherte Stand, nicht der beim Öffnen gelesene
                BackupJobDefinition? job = await Task.Run(() => store.All().OfType<BackupJobDefinition>().FirstOrDefault(j => j.Id == c.Job.Id));
                JobTarget? t = job?.Targets.FirstOrDefault(x => string.Equals(x.Id, c.Target.Id, StringComparison.OrdinalIgnoreCase) && x.Store == TargetStore.Encrypted);
                if (_closed) return;
                if (job == null || t == null)
                {
                    Say(L.T("Den Job oder dieses Ziel gibt es nicht mehr."), true);
                    return;
                }
                string? include = null;
                if (source != null)
                {
                    JobSource? now = job.Sources.FirstOrDefault(s => string.Equals(s.Path, source.Path, StringComparison.OrdinalIgnoreCase));
                    if (now == null)
                    {
                        Say(L.F("Die Quelle „{0}“ gehört nicht mehr zum Job.", source.Path), true);
                        return;
                    }
                    include = now.Path;
                }
                string? why = await _backup.CheckDestinationAsync(job, t, dir);
                if (_closed) return;
                if (why != null)
                {
                    Say(why, true);
                    return;
                }
                _backup.StartRestore(job, t, snap.Info.Id, include, dir);
                Close(true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                if (!_closed) Say(e.Message, true);
            }
            finally
            {
                _busy = false;
                if (!_closed) UpdateButtons();
            }
        }
    }
}
