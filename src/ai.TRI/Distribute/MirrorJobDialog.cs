using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Aitri.Views
{
    /// <summary>
    /// Spiegel-Job anlegen oder bearbeiten (Plan U4): Name, Quellen (Ordner), Ziele (Ordner auf dem Rechner oder im Netz, Cloud-Konto mit Ordner
    /// beim Anbieter), Ausschlüsse, Ballast, Prüfsumme, Online-Dateien, Zeitplan. „Speichern“ prüft Pflichtangaben und Ziele (auch gegen andere
    /// Spiegel-Jobs) und schreibt die Job-Datei; das Ergebnis (<see cref="ShowDialog{TResult}(Window)"/>) ist der gespeicherte Job, null = abgebrochen.
    /// Die Ids der Ziele bleiben beim Bearbeiten gleich (sie binden den Zielordner an den Job).
    /// </summary>
    public sealed class MirrorJobDialog : Window
    {
        const string TimeFormat = @"HH\:mm";

        readonly IMirrorHost _host;
        readonly MirrorJob _draft;
        readonly string? _oldName;
        readonly TextBox _name = new() { Width = 360, HorizontalAlignment = HorizontalAlignment.Left };
        readonly ListBox _sources = new() { Height = 96 };
        readonly ListBox _targets = new() { Height = 96 };
        readonly ComboBox _account = new() { MinWidth = 200 };
        readonly TextBox _cloudPath = new() { Width = 240, PlaceholderText = L.T("z. B. Spiegel/Archiv") };
        readonly TextBox _excludes = new() { AcceptsReturn = true, Height = 72, TextWrapping = TextWrapping.NoWrap };
        readonly CheckBox _junk = new() { Content = L.T("Ball_ast auslassen (Thumbs.db, desktop.ini, ~$…, .tmp)") };
        readonly CheckBox _hash = new() { Content = L.T("Nach dem Kopieren per Prüfsumme _vergleichen") };
        readonly CheckBox _online = new() { Content = L.T("Nur online gespeicherte Dateien _herunterladen") };
        readonly ComboBox _schedule = new() { Width = 200 };
        readonly NumericUpDown _minutes = new() { Minimum = 1, Maximum = 10080, Width = 130, FormatString = "0" };
        readonly TextBox _at = new() { Width = 80, PlaceholderText = "22:00" };
        readonly TextBlock _minutesText = new() { Text = L.T("Minuten"), VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _atText = new() { Text = L.T("Uhr (hh:mm)"), VerticalAlignment = VerticalAlignment.Center };
        readonly CheckBox _onStart = new() { Content = L.T("Beim Öffnen von ai.TRI _prüfen") };
        readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Firebrick, MinHeight = 18 };
        readonly Button _save = new() { Content = L.T("_Speichern"), IsDefault = true, Classes = { "accent" } };
        readonly Button _addCloud = new() { Content = L.T("Clou_d-Ziel hinzufügen") };
        IReadOnlyList<MirrorAccount> _accounts = [];
        bool _saving;

        /// <summary><paramref name="job"/> null = neuer Job; sonst wird eine Kopie bearbeitet.</summary>
        public MirrorJobDialog(MirrorJob? job, IMirrorHost host)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _oldName = job?.Name;
            _draft = job == null ? new MirrorJob() : job.Clone();
            Title = job == null ? L.T("Neuer Spiegel-Job") : L.F("Spiegel-Job „{0}“", job.Name);
            Width = 760;
            Height = 760;
            MinWidth = 600;
            MinHeight = 520;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            if (Application.Current?.TryFindResource(@"AitriWindowBackground", out object? bg) == true && bg is IBrush b) Background = b;

            var p = new StackPanel { Spacing = 6, Margin = new Thickness(16) };
            p.Children.Add(Row(L.T("_Name"), _name));
            ToolTip.SetTip(_name, L.T("Unter diesem Namen steht der Job in der Liste, im Infobereich und für --job."));

            // Quellen
            p.Children.Add(Group(L.T("Quellen")));
            p.Children.Add(Hint(L.T("Jeder Ordner kommt als eigener Unterordner ins Ziel. Was in der Quelle verschwindet, verschwindet auch am Ziel.")));
            p.Children.Add(_sources);
            AutomationProperties.SetName(_sources, L.T("Quellen"));
            var addSource = new Button { Content = L.T("_Quelle hinzufügen …") };
            var removeSource = new Button { Content = L.T("Quelle _entfernen") };
            addSource.Click += async (_, _) => await AddSourceAsync();
            removeSource.Click += (_, _) => Remove(_sources, _draft.Sources);
            p.Children.Add(Buttons(addSource, removeSource));

            // Ziele
            p.Children.Add(Group(L.T("Ziele")));
            p.Children.Add(Hint(L.T("Ein Zielordner gehört genau einem Spiegel-Job; er wird eine genaue Kopie der Quellen.")));
            p.Children.Add(Hint(L.T("Ein neues Ziel – oder ein Ziel, dessen Ort oder Quellen sich ändern – läuft erst nach einer Bestätigung: „Jetzt ausführen“ zeigt dann zuerst einen Probelauf.")));
            p.Children.Add(_targets);
            AutomationProperties.SetName(_targets, L.T("Ziele"));
            var addFolder = new Button { Content = L.T("_Ordner als Ziel …") };
            var removeTarget = new Button { Content = L.T("Ziel ent_fernen") };
            addFolder.Click += async (_, _) => await AddFolderTargetAsync();
            removeTarget.Click += (_, _) => Remove(_targets, _draft.Targets);
            _addCloud.Click += (_, _) => AddCloudTarget();
            AutomationProperties.SetName(_account, L.T("Cloud-Konto"));
            AutomationProperties.SetName(_cloudPath, L.T("Ordner beim Anbieter"));
            ToolTip.SetTip(_cloudPath, L.T("Ordner beim Anbieter, mit „/“ getrennt; leer = oberste Ebene des Kontos"));
            p.Children.Add(Buttons(addFolder, removeTarget));
            var accounts = new Button { Content = L.T("_Konten …") };
            ToolTip.SetTip(accounts, L.T("Cloud-Konten einrichten, neu anmelden oder abmelden"));
            accounts.Click += async (_, _) =>
            {
                await new MirrorAccountsWindow(_host).ShowDialog(this);
                await LoadAccountsAsync();
            };
            p.Children.Add(Buttons(_account, _cloudPath, _addCloud, accounts));

            // Optionen
            p.Children.Add(Group(L.T("Optionen")));
            p.Children.Add(Row(L.T("Ausschl_üsse"), _excludes));
            ToolTip.SetTip(_excludes, L.T("Je Zeile ein Name, Muster (* und ?) oder Teilpfad, der nicht gespiegelt wird"));
            ToolTip.SetTip(_online, L.T("Dateien, die OneDrive „bei Bedarf“ nur online hält, zum Spiegeln herunterladen; sonst werden sie übergangen."));
            p.Children.Add(_junk);
            p.Children.Add(_hash);
            p.Children.Add(_online);

            // Zeitplan
            p.Children.Add(Group(L.T("Zeitplan")));
            _schedule.ItemsSource = new[] { L.T("aus"), L.T("alle … Minuten"), L.T("täglich um …"), L.T("beim Anmelden") };
            _schedule.SelectionChanged += (_, _) => UpdateSchedule();
            AutomationProperties.SetName(_minutes, L.T("Minuten"));
            AutomationProperties.SetName(_at, L.T("Uhrzeit"));
            var sched = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            sched.Children.Add(_schedule);
            sched.Children.Add(_minutes);
            sched.Children.Add(_minutesText);
            sched.Children.Add(_at);
            sched.Children.Add(_atText);
            p.Children.Add(Row(L.T("_Zeitplan"), sched, _schedule));
            ToolTip.SetTip(_onStart, L.T("Bei jedem Start von ai.TRI einmal spiegeln."));
            p.Children.Add(_onStart);

            p.Children.Add(_error);
            var cancel = new Button { Content = L.T("Ab_brechen"), IsCancel = true };
            cancel.Click += (_, _) => Close(null);
            _save.Click += async (_, _) => await SaveAsync();
            var bottom = Buttons(_save, cancel);
            bottom.HorizontalAlignment = HorizontalAlignment.Right;
            p.Children.Add(bottom);
            Content = new ScrollViewer { Content = p };

            Fill();
            Opened += async (_, _) =>
            {
                _name.Focus();
                await LoadAccountsAsync();
            };
        }

        /// <summary>Nur für Tests: die Bedienelemente.</summary>
        internal (TextBox Name, ListBox Sources, ListBox Targets, ComboBox Schedule, TextBox At, TextBlock Error, Button Save, TextBox Excludes) Parts
            => (_name, _sources, _targets, _schedule, _at, _error, _save, _excludes);

        /// <summary>Nur für Tests: der bearbeitete Entwurf.</summary>
        internal MirrorJob Draft => _draft;

        void Fill()
        {
            _name.Text = _draft.Name;
            _excludes.Text = string.Join(Environment.NewLine, _draft.Excludes);
            _junk.IsChecked = _draft.ExcludeJunk;
            _hash.IsChecked = _draft.Hash;
            _online.IsChecked = _draft.DownloadOnline;
            _schedule.SelectedIndex = (int)_draft.Schedule.Kind;
            _minutes.Value = Math.Max(1, _draft.Schedule.Minutes);
            _at.Text = _draft.Schedule.Kind == ScheduleKind.DailyAt || _draft.Schedule.At != default
                ? _draft.Schedule.At.ToString(TimeFormat, CultureInfo.InvariantCulture) : "";
            _onStart.IsChecked = _draft.RunOnAppStart;
            ShowLists();
            UpdateSchedule();
        }

        void ShowLists()
        {
            _sources.ItemsSource = _draft.Sources.Select(s => L.F("{0}  ←  {1}", s.Name, s.Path)).ToList();
            // R4: ein neues Ziel oder ein geänderter Ort bzw. geänderte Quellen brauchen vor dem nächsten echten Lauf eine Bestätigung
            _targets.ItemsSource = _draft.Targets.Select(t => _draft.IsConfirmed(t) ? L.F("{0} – bestätigt", TargetText(t)) : L.F("{0} – nicht bestätigt", TargetText(t))).ToList();
        }

        /// <summary>Anzeige eines Ziels: Name, Art und Ort.</summary>
        internal static string TargetText(MirrorTarget t) => t.IsCloud
            ? L.F("{0} ({1}: {2})", t.Name, KindText(t.Kind), t.Path.Length == 0 ? "/" : t.Path)
            : L.F("{0} ({1}: {2})", t.Name, KindText(t.Kind), t.Path);

        internal static string KindText(MirrorTargetKind k) => k switch
        {
            MirrorTargetKind.Network => L.T("Netz"),
            MirrorTargetKind.Dropbox => @"Dropbox",
            MirrorTargetKind.OneDrive => @"OneDrive",
            MirrorTargetKind.GoogleDrive => @"Google Drive",
            _ => L.T("Ordner"),
        };

        void UpdateSchedule()
        {
            var k = (ScheduleKind)Math.Max(0, _schedule.SelectedIndex);
            _minutes.IsVisible = _minutesText.IsVisible = k == ScheduleKind.EveryMinutes;
            _at.IsVisible = _atText.IsVisible = k == ScheduleKind.DailyAt;
        }

        async Task LoadAccountsAsync()
        {
            string? before = _account.SelectedIndex >= 0 && _account.SelectedIndex < _accounts.Count ? _accounts[_account.SelectedIndex].Remote : null;
            var old = _accounts.Select(a => a.Remote).ToHashSet(StringComparer.OrdinalIgnoreCase);
            try { _accounts = await Task.Run(_host.Accounts); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { _accounts = []; }
            // ein eben eingerichtetes Konto vorwählen, sonst das bisher gewählte
            int keep = _accounts.ToList().FindIndex(a => !old.Contains(a.Remote));
            if (keep < 0 && before != null) keep = _accounts.ToList().FindIndex(a => string.Equals(a.Remote, before, StringComparison.OrdinalIgnoreCase));
            _account.ItemsSource = _accounts.Select(a => L.F("{0} ({1})", a.Name, KindText(a.Kind))).ToList();
            if (_accounts.Count > 0) _account.SelectedIndex = keep >= 0 ? keep : 0;
            bool any = _accounts.Count > 0;
            _account.IsEnabled = _cloudPath.IsEnabled = _addCloud.IsEnabled = any;
            ToolTip.SetTip(_addCloud, any ? L.T("Das gewählte Konto mit dem Ordner beim Anbieter als Ziel") : L.T("Noch kein Cloud-Konto eingerichtet – über „Konten …“ anmelden."));
        }

        async Task AddSourceAsync()
        {
            string? path = await _host.PickFolderAsync(this, L.T("Quelle wählen"));
            if (string.IsNullOrWhiteSpace(path)) return;
            if (_draft.Sources.Any(s => string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase)))
            {
                ShowError(L.F("Die Quelle „{0}“ ist schon eingetragen.", path));
                return;
            }
            _draft.Sources.Add(new MirrorSource { Path = path, Name = _host.SourceName(path, _draft.Sources.Select(s => s.Name)) });
            ShowLists();
            _sources.SelectedIndex = _draft.Sources.Count - 1;
            ShowError(null);
        }

        async Task AddFolderTargetAsync()
        {
            string? path = await _host.PickFolderAsync(this, L.T("Zielordner wählen"));
            if (string.IsNullOrWhiteSpace(path)) return;
            AddTarget(new MirrorTarget
            {
                Name = TargetName(path),
                Kind = path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) ? MirrorTargetKind.Network : MirrorTargetKind.Local,
                Path = path,
            });
        }

        void AddCloudTarget()
        {
            if (_account.SelectedIndex < 0 || _account.SelectedIndex >= _accounts.Count) return;
            MirrorAccount a = _accounts[_account.SelectedIndex];
            string path = (_cloudPath.Text ?? "").Trim().Replace('\\', '/').Trim('/');
            AddTarget(new MirrorTarget { Name = a.Name, Kind = a.Kind, Remote = a.Remote, Path = path });
            _cloudPath.Text = "";
        }

        void AddTarget(MirrorTarget t)
        {
            var taken = _draft.Targets.Select(x => x.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
            string name = t.Name.Length > 0 ? t.Name : L.T("Ziel");
            for (int n = 2; taken.Contains(name); n++) name = L.F("{0} ({1})", t.Name, n);
            t.Name = name;
            _draft.Targets.Add(t);
            ShowLists();
            _targets.SelectedIndex = _draft.Targets.Count - 1;
            ShowError(null);
        }

        /// <summary>Name eines Ordnerziels: der Ordnername, bei einer Laufwerkswurzel das Laufwerk.</summary>
        internal static string TargetName(string path)
        {
            string trimmed = path.TrimEnd('\\', '/');
            string name = Path.GetFileName(trimmed);
            return name.Length > 0 ? name : trimmed.Length > 0 ? trimmed : path;
        }

        void Remove<T>(ListBox box, List<T> list)
        {
            int i = box.SelectedIndex;
            if (i < 0 || i >= list.Count) return;
            list.RemoveAt(i);
            ShowLists();
            box.SelectedIndex = Math.Min(i, list.Count - 1);
        }

        /// <summary>Übernimmt die Eingaben in den Entwurf; Fehler (Uhrzeit) als Text, sonst null.</summary>
        string? Take()
        {
            _draft.Name = (_name.Text ?? "").Trim();
            _draft.Excludes = (_excludes.Text ?? "").Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            _draft.ExcludeJunk = _junk.IsChecked == true;
            _draft.Hash = _hash.IsChecked == true;
            _draft.DownloadOnline = _online.IsChecked == true;
            _draft.RunOnAppStart = _onStart.IsChecked == true;
            var k = (ScheduleKind)Math.Max(0, _schedule.SelectedIndex);
            int minutes = (int)Math.Max(1, _minutes.Value ?? 60);
            TimeOnly at = _draft.Schedule.At;
            if (k == ScheduleKind.DailyAt
                && !TimeOnly.TryParseExact((_at.Text ?? "").Trim(), [@"HH:mm", @"H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out at))
                return L.T("Bitte die Uhrzeit als hh:mm eingeben, z. B. 22:00.");
            _draft.Schedule = new Schedule(k, minutes, at);
            return null;
        }

        async Task SaveAsync()
        {
            if (_saving) return;
            string? problem = Take() ?? _draft.Problem();
            if (problem != null)
            {
                ShowError(problem);
                return;
            }
            _saving = true;
            _save.IsEnabled = false;
            try
            {
                MirrorJob j = _draft;
                JobStore store = _host.Jobs;
                string? oldName = _oldName;
                string? error = await Task.Run(() =>
                {
                    string? e = store.Validate(j, oldName);
                    if (e != null) return e;
                    IReadOnlyList<string> found = _host.Check(j);
                    if (found.Count > 0) return string.Join(Environment.NewLine, found);
                    try
                    {
                        store.Save(j, oldName);
                        return null;
                    }
                    catch (Exception x) when (x is IOException or UnauthorizedAccessException or ArgumentException)
                    {
                        return x.Message;
                    }
                });
                if (error != null)
                {
                    ShowError(error);
                    return;
                }
                Close(j);
            }
            finally
            {
                _saving = false;
                _save.IsEnabled = true;
            }
        }

        void ShowError(string? text) => _error.Text = text ?? "";

        static TextBlock Group(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 0) };

        static TextBlock Hint(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Classes = { "muted" } };

        static StackPanel Buttons(params Control[] items)
        {
            var s = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (Control c in items) s.Children.Add(c);
            return s;
        }

        static Grid Row(string label, Control field, Control? target = null)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions(@"120,*") };
            var l = new Label { Content = label, Target = target ?? field, VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(l);
            Grid.SetColumn(field, 1);
            g.Children.Add(field);
            return g;
        }
    }
}
