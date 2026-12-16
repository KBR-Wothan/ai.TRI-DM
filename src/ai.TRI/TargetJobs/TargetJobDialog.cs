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
    /// Job mit Zielen anlegen oder bearbeiten, nach Art (<see cref="ITargetJobHost.Kind"/>; Texte aus <see cref="TargetJobTexts"/>): Name, Quellen
    /// (Ordner), Ziele (Ordner auf dem Rechner oder im Netz, Cloud-Konto mit Ordner beim Anbieter; Ort später änderbar), Ausschlüsse, Ballast,
    /// Prüfsumme, Online-Dateien, Zeitplan. Bei „sichern“ zusätzlich: Ablage je Ziel (nur beim Hinzufügen wählbar; ein vorhandenes Ziel bekommt
    /// statt einer Umschaltung ein neues Ziel mit der anderen Ablage, U12), „Beim Anstecken des Laufwerks sichern“ und was das Speichern mit
    /// Vorhandenem macht (Spec 4.2). „Speichern“ prüft Pflichtangaben und Ziele (auch gegen andere Jobs) und schreibt die Job-Datei; das Ergebnis
    /// (<see cref="ShowDialog{TResult}(Window)"/>) ist der gespeicherte Job, null = abgebrochen. Die Ids der Ziele bleiben beim Bearbeiten gleich
    /// (sie binden den Zielordner an den Job). Kennwortstand und Bestätigungen kommen beim Speichern aus dem gespeicherten Job (ein
    /// Kennwortwechsel, während der Dialog offen war, wird nie mit einem alten Stand überschrieben).
    /// </summary>
    public sealed class TargetJobDialog : Window
    {
        const string TimeFormat = @"HH\:mm";

        /// <summary>
        /// Lassen sich verschlüsselte Ziele schon anlegen? Bis die Oberfläche der Verschlüsselung da ist (Kennwort, Notfallblatt), ist die Wahl
        /// vorhanden, aber gesperrt – mit Grund.
        /// </summary>
        internal static bool EncryptedAvailable => false;

        readonly ITargetJobHost _host;
        readonly TargetJobTexts _texts;
        readonly TargetJob _draft;
        /// <summary>Der Job, wie er beim Öffnen gespeichert war (für „was das Speichern bewirkt“); null = neuer Job.</summary>
        readonly TargetJob? _original;
        readonly string? _oldName;
        readonly TextBox _name = new() { Width = 360, HorizontalAlignment = HorizontalAlignment.Left };
        readonly ListBox _sources = new() { Height = 96 };
        readonly ListBox _targets = new() { Height = 96 };
        readonly ComboBox _account = new() { MinWidth = 200 };
        readonly TextBox _cloudPath = new() { Width = 240 };
        readonly TextBox _excludes = new() { AcceptsReturn = true, Height = 72, TextWrapping = TextWrapping.NoWrap };
        readonly CheckBox _junk = new() { Content = L.T("Ball_ast auslassen (Thumbs.db, desktop.ini, ~$…, .tmp)") };
        readonly CheckBox _hash = new() { Content = L.T("Nach dem Kopieren per Prüfsumme _vergleichen") };
        readonly TextBlock _hashHint = Hint(L.T("Prüfsumme wirkt bei verschlüsselten Zielen nicht (restic vergleicht Inhalte ohnehin)."));
        readonly CheckBox _online = new() { Content = L.T("Nur online gespeicherte Dateien _herunterladen") };
        readonly ComboBox _schedule = new() { Width = 200 };
        readonly NumericUpDown _minutes = new() { Minimum = 1, Maximum = 10080, Width = 130, FormatString = "0" };
        readonly TextBox _at = new() { Width = 80, PlaceholderText = "22:00" };
        readonly TextBlock _minutesText = new() { Text = L.T("Minuten"), VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _atText = new() { Text = L.T("Uhr (hh:mm)"), VerticalAlignment = VerticalAlignment.Center };
        readonly CheckBox _onStart = new() { Content = L.T("Beim Öffnen von ai.TRI _prüfen") };
        readonly CheckBox _drive = new() { Content = L.T("Beim Anstecken des Laufwerks s_ichern") };
        readonly TextBlock _driveHint = Hint(L.T("Dafür muss ai.TRI im Infobereich laufen."));
        readonly RadioButton _storeTime = new() { Content = L.T("mi_t Zeitreise"), IsChecked = true };
        readonly RadioButton _storeEncrypted = new() { Content = L.T("vers_chlüsselt") };
        readonly StackPanel _store = new() { Spacing = 4 };
        readonly Button _otherStore = new() { Content = L.T("Neues Ziel mit anderer Abla_ge …"), IsEnabled = false };
        readonly Button _relocate = new() { Content = L.T("Ort des Ziels ände_rn …"), IsEnabled = false };
        readonly TextBlock _effects = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Firebrick, MinHeight = 18 };
        readonly Button _save = new() { Content = L.T("_Speichern"), IsDefault = true, Classes = { "accent" } };
        readonly Button _addCloud = new() { Content = L.T("Clou_d-Ziel hinzufügen") };
        IReadOnlyList<CloudAccount> _accounts = [];
        bool _saving, _filled;

        /// <summary><paramref name="job"/> null = neuer Job (der Art des Hosts); sonst wird eine Kopie bearbeitet.</summary>
        public TargetJobDialog(TargetJob? job, ITargetJobHost host)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _texts = TargetJobTexts.For(job != null ? TargetJobTexts.KindOf(job) : host.Kind);
            _oldName = job?.Name;
            _original = job?.CloneJob();
            _draft = job == null ? host.NewJob() : job.CloneJob();
            Title = job == null ? _texts.NewTitle : string.Format(CultureInfo.CurrentCulture, _texts.EditTitle, job.Name);
            Width = 760;
            Height = 760;
            MinWidth = 600;
            MinHeight = 520;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            if (Application.Current?.TryFindResource(@"AitriWindowBackground", out object? bg) == true && bg is IBrush b) Background = b;
            bool backup = _texts.IsBackup;

            var p = new StackPanel { Spacing = 6, Margin = new Thickness(16) };
            p.Children.Add(Row(L.T("_Name"), _name));
            ToolTip.SetTip(_name, L.T("Unter diesem Namen steht der Job in der Liste, im Infobereich und für --job."));

            // Quellen
            p.Children.Add(Group(L.T("Quellen")));
            p.Children.Add(Hint(_texts.SourcesHint));
            p.Children.Add(_sources);
            AutomationProperties.SetName(_sources, L.T("Quellen"));
            var addSource = new Button { Content = L.T("_Quelle hinzufügen …") };
            var removeSource = new Button { Content = L.T("Quelle _entfernen") };
            addSource.Click += async (_, _) => await AddSourceAsync();
            removeSource.Click += (_, _) => Remove(_sources, _draft.Sources);
            p.Children.Add(Buttons(addSource, removeSource));

            // Ziele
            p.Children.Add(Group(L.T("Ziele")));
            foreach (string h in _texts.TargetsHints) p.Children.Add(Hint(h));
            p.Children.Add(_targets);
            AutomationProperties.SetName(_targets, L.T("Ziele"));
            _targets.SelectionChanged += (_, _) => UpdateTargetButtons();
            // „sichern“: Ablage neuer Ziele (Spec 4.8: mit je einem Satz zur Wirkung); ein vorhandenes Ziel behält seine Ablage (U12)
            _store.IsVisible = backup;
            var storeChoice = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            storeChoice.Children.Add(new TextBlock { Text = L.T("Ablage neuer Ziele:"), VerticalAlignment = VerticalAlignment.Center });
            storeChoice.Children.Add(_storeTime);
            storeChoice.Children.Add(_storeEncrypted);
            _store.Children.Add(storeChoice);
            _store.Children.Add(Hint(L.T("Mit Zeitreise: am Ziel lesbar; was ersetzt oder gelöscht wird, wandert nach „versionen“.")));
            _store.Children.Add(Hint(L.T("Verschlüsselt: am Ziel nur mit dem Kennwort des Jobs lesbar; der Anbieter sieht weder Datei- noch Ordnernamen.")));
            if (!EncryptedAvailable)
            {
                _storeEncrypted.IsEnabled = false;
                ToolTip.SetTip(_storeEncrypted, L.T("Verschlüsselt – kommt mit dem nächsten Schritt."));
                ToolTip.SetShowOnDisabled(_storeEncrypted, true);
            }
            p.Children.Add(_store);
            var addFolder = new Button { Content = L.T("_Ordner als Ziel …") };
            var removeTarget = new Button { Content = L.T("Ziel ent_fernen") };
            addFolder.Click += async (_, _) => await AddFolderTargetAsync(NewStore());
            removeTarget.Click += (_, _) => Remove(_targets, _draft.Targets);
            _addCloud.Click += (_, _) => AddCloudTarget();
            _relocate.Click += async (_, _) => await RelocateAsync();
            _otherStore.Click += async (_, _) => await OtherStoreAsync();
            _otherStore.IsVisible = backup;
            ToolTip.SetTip(_relocate, L.T("Ordnerziel: einen anderen Ordner wählen. Cloud-Ziel: Konto und Ordner beim Anbieter unten eintragen."));
            ToolTip.SetTip(_otherStore, L.T("Die Ablage eines vorhandenen Ziels lässt sich nicht umschalten – dafür ein neues Ziel mit der anderen Ablage anlegen."));
            AutomationProperties.SetName(_account, L.T("Cloud-Konto"));
            AutomationProperties.SetName(_cloudPath, L.T("Ordner beim Anbieter"));
            _cloudPath.PlaceholderText = _texts.CloudPlaceholder;
            ToolTip.SetTip(_cloudPath, L.T("Ordner beim Anbieter, mit „/“ getrennt; leer = oberste Ebene des Kontos"));
            p.Children.Add(Buttons(addFolder, removeTarget, _relocate, _otherStore));
            var accounts = new Button { Content = L.T("_Konten …") };
            ToolTip.SetTip(accounts, L.T("Cloud-Konten einrichten, neu anmelden oder abmelden"));
            accounts.Click += async (_, _) =>
            {
                await new AccountsWindow(_host).ShowDialog(this);
                await LoadAccountsAsync();
            };
            p.Children.Add(Buttons(_account, _cloudPath, _addCloud, accounts));

            // Optionen
            p.Children.Add(Group(L.T("Optionen")));
            p.Children.Add(Row(L.T("Ausschl_üsse"), _excludes));
            ToolTip.SetTip(_excludes, _texts.ExcludesTip);
            ToolTip.SetTip(_online, _texts.OnlineTip);
            p.Children.Add(_junk);
            p.Children.Add(_hash);
            p.Children.Add(_hashHint);
            p.Children.Add(_online);

            // Zeitplan
            p.Children.Add(Group(L.T("Zeitplan")));
            _schedule.ItemsSource = new[] { L.T("aus"), L.T("alle … Minuten"), L.T("täglich um …"), L.T("beim Anmelden") };
            _schedule.SelectionChanged += (_, _) =>
            {
                UpdateSchedule();
                UpdateEffects();
            };
            AutomationProperties.SetName(_minutes, L.T("Minuten"));
            AutomationProperties.SetName(_at, L.T("Uhrzeit"));
            var sched = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            sched.Children.Add(_schedule);
            sched.Children.Add(_minutes);
            sched.Children.Add(_minutesText);
            sched.Children.Add(_at);
            sched.Children.Add(_atText);
            p.Children.Add(Row(L.T("_Zeitplan"), sched, _schedule));
            ToolTip.SetTip(_onStart, _texts.OnStartTip);
            p.Children.Add(_onStart);
            // „sichern“: beim Anstecken (S7) – das hört nur der Infobereich (Spec 4.11)
            _drive.IsVisible = backup;
            ToolTip.SetTip(_drive, L.T("Sobald das Laufwerk eines Ziels angesteckt wird, sichert ai.TRI in dieses Ziel – nur, wenn es das Ziel an seiner Kennzeichendatei wiedererkennt."));
            _drive.IsCheckedChanged += (_, _) =>
            {
                UpdateHints();
                UpdateEffects();
            };
            p.Children.Add(_drive);
            p.Children.Add(_driveHint);

            p.Children.Add(_effects);
            p.Children.Add(_error);
            var cancel = new Button { Content = L.T("Ab_brechen"), IsCancel = true };
            cancel.Click += (_, _) => Close(null);
            _save.Click += async (_, _) => await SaveAsync();
            var bottom = Buttons(_save, cancel);
            bottom.HorizontalAlignment = HorizontalAlignment.Right;
            p.Children.Add(bottom);
            Content = new ScrollViewer { Content = p };

            Fill();
            // was das Speichern bewirkt, folgt jeder Eingabe
            _name.TextChanged += (_, _) => UpdateEffects();
            _excludes.TextChanged += (_, _) => UpdateEffects();
            _at.TextChanged += (_, _) => UpdateEffects();
            _minutes.ValueChanged += (_, _) => UpdateEffects();
            foreach (CheckBox c in new[] { _junk, _hash, _online, _onStart }) c.IsCheckedChanged += (_, _) => UpdateEffects();
            _filled = true;
            Opened += async (_, _) =>
            {
                _name.Focus();
                await LoadAccountsAsync();
            };
        }

        /// <summary>Nur für Tests: die Bedienelemente.</summary>
        internal (TextBox Name, ListBox Sources, ListBox Targets, ComboBox Schedule, TextBox At, TextBlock Error, Button Save, TextBox Excludes) Parts
            => (_name, _sources, _targets, _schedule, _at, _error, _save, _excludes);

        /// <summary>Nur für Tests: Optionen, Ablage, Anstecken, Hinweise und was das Speichern bewirkt.</summary>
        internal (CheckBox Junk, CheckBox Hash, CheckBox Online, CheckBox OnStart, CheckBox DriveArrival, TextBlock DriveHint, TextBlock HashHint,
            TextBlock Effects, RadioButton TimeTravel, RadioButton Encrypted, Button OtherStore, Button Relocate, NumericUpDown Minutes) Options
            => (_junk, _hash, _online, _onStart, _drive, _driveHint, _hashHint, _effects, _storeTime, _storeEncrypted, _otherStore, _relocate, _minutes);

        /// <summary>Nur für Tests: der bearbeitete Entwurf.</summary>
        internal TargetJob Draft => _draft;

        /// <summary>Nach dem Speichern: was die Änderung mit Vorhandenem macht (Spec 4.2), für die Statuszeile des Fensters; leer = nichts.</summary>
        public IReadOnlyList<string> SavedEffects { get; private set; } = [];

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
            _drive.IsChecked = _draft is BackupJobDefinition { RunOnDriveArrival: true };
            ShowLists();
            UpdateSchedule();
            UpdateHints();
        }

        void ShowLists()
        {
            _sources.ItemsSource = _draft.Sources.Select(s => L.F("{0}  ←  {1}", s.Name, s.Path)).ToList();
            _targets.ItemsSource = _draft.Targets.Select(TargetLine).ToList();
            UpdateTargetButtons();
            UpdateHints();
            UpdateEffects();
        }

        /// <summary>
        /// Zeile eines Ziels im Dialog. Spiegel (R4): bestätigt bzw. nicht bestätigt (ein neues Ziel oder ein geänderter Ort bzw. geänderte Quellen
        /// brauchen vor dem nächsten echten Lauf eine Bestätigung). „sichern“: die Ablage, bei verschlüsselten Zielen ein nicht bestätigtes
        /// Notfallblatt.
        /// </summary>
        string TargetLine(JobTarget t)
        {
            if (!_texts.IsBackup)
                return _draft.IsConfirmed(t) ? L.F("{0} – bestätigt", TargetText(t)) : L.F("{0} – nicht bestätigt", TargetText(t));
            string line = L.F("{0} – {1}", TargetText(t), TargetJobTexts.StoreText(t.Store));
            return _draft.IsConfirmed(t) ? line : L.F("{0} – Notfallblatt nicht bestätigt", line);
        }

        /// <summary>Anzeige eines Ziels: Name, Art und Ort.</summary>
        internal static string TargetText(JobTarget t) => t.IsCloud
            ? L.F("{0} ({1}: {2})", t.Name, KindText(t.Kind), t.Path.Length == 0 ? "/" : t.Path)
            : L.F("{0} ({1}: {2})", t.Name, KindText(t.Kind), t.Path);

        internal static string KindText(JobTargetKind k) => k switch
        {
            JobTargetKind.Network => L.T("Netz"),
            JobTargetKind.Dropbox => @"Dropbox",
            JobTargetKind.OneDrive => @"OneDrive",
            JobTargetKind.GoogleDrive => @"Google Drive",
            _ => L.T("Ordner"),
        };

        void UpdateSchedule()
        {
            var k = (ScheduleKind)Math.Max(0, _schedule.SelectedIndex);
            _minutes.IsVisible = _minutesText.IsVisible = k == ScheduleKind.EveryMinutes;
            _at.IsVisible = _atText.IsVisible = k == ScheduleKind.DailyAt;
        }

        /// <summary>Hinweise: Infobereich beim Einschalten von „Beim Anstecken“, Prüfsumme bei verschlüsselten Zielen.</summary>
        void UpdateHints()
        {
            _driveHint.IsVisible = _texts.IsBackup && _drive.IsChecked == true;
            _hashHint.IsVisible = _texts.IsBackup && _draft.Targets.Any(t => t.Store == TargetStore.Encrypted);
        }

        /// <summary>„Ort ändern“ und „Neues Ziel mit anderer Ablage“ gehören zum gewählten Ziel.</summary>
        void UpdateTargetButtons()
        {
            bool one = _targets.SelectedIndex >= 0 && _targets.SelectedIndex < _draft.Targets.Count;
            _relocate.IsEnabled = _otherStore.IsEnabled = one;
        }

        /// <summary>Was das Speichern mit Vorhandenem macht (nur „sichern“, Spec 4.2), aus dem Stand beim Öffnen und den jetzigen Eingaben.</summary>
        void UpdateEffects()
        {
            if (!_filled || !_texts.IsBackup) return;
            Take();
            _effects.Text = string.Join(Environment.NewLine, TargetJobTexts.Effects(_original, _draft));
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
            _draft.Sources.Add(new JobSource { Path = path, Name = _host.SourceName(path, _draft.Sources.Select(s => s.Name)) });
            ShowLists();
            _sources.SelectedIndex = _draft.Sources.Count - 1;
            ShowError(null);
        }

        /// <summary>Ablage eines neu hinzugefügten Ziels: bei „sichern“ die Wahl „Ablage neuer Ziele“, sonst die Vorgabe.</summary>
        TargetStore NewStore() => _texts.IsBackup && _storeEncrypted.IsChecked == true && EncryptedAvailable ? TargetStore.Encrypted : TargetStore.TimeTravel;

        async Task AddFolderTargetAsync(TargetStore store)
        {
            string? path = await _host.PickFolderAsync(this, L.T("Zielordner wählen"));
            if (string.IsNullOrWhiteSpace(path)) return;
            AddTarget(new JobTarget { Name = TargetName(path), Kind = FolderKind(path), Path = path, Store = store });
        }

        static JobTargetKind FolderKind(string path) =>
            path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) ? JobTargetKind.Network : JobTargetKind.Local;

        /// <summary>Das gewählte Konto mit dem Ordner beim Anbieter; null = kein Konto gewählt.</summary>
        (CloudAccount Account, string Path)? CloudChoice()
        {
            if (_account.SelectedIndex < 0 || _account.SelectedIndex >= _accounts.Count) return null;
            return (_accounts[_account.SelectedIndex], (_cloudPath.Text ?? "").Trim().Replace('\\', '/').Trim('/'));
        }

        void AddCloudTarget()
        {
            if (CloudChoice() is not { } choice) return;
            var (a, path) = choice;
            AddTarget(new JobTarget { Name = a.Name, Kind = a.Kind, Remote = a.Remote, Path = path, Store = NewStore() });
            _cloudPath.Text = "";
        }

        void AddTarget(JobTarget t)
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

        /// <summary>
        /// Ort des gewählten Ziels ändern („Jobs immer änderbar“): ein Ordnerziel bekommt einen anderen Ordner, ein Cloud-Ziel Konto und Ordner aus
        /// den Feldern darunter. Die Id bleibt (Verlauf und Zustand gehören zum Ziel); was das bewirkt, sagt der Dialog (Spec 4.2). Den Ort eines
        /// verschlüsselten Ziels ändert erst die Oberfläche der Verschlüsselung (dort muss dieselbe Sicherung liegen).
        /// </summary>
        async Task RelocateAsync()
        {
            int i = _targets.SelectedIndex;
            if (i < 0 || i >= _draft.Targets.Count) return;
            JobTarget t = _draft.Targets[i];
            if (t.Store == TargetStore.Encrypted && !EncryptedAvailable)
            {
                ShowError(L.T("Den Ort eines verschlüsselten Ziels zu ändern kommt mit dem nächsten Schritt."));
                return;
            }
            if (t.IsCloud)
            {
                if (CloudChoice() is not { } choice)
                {
                    ShowError(L.T("Bitte zuerst unten ein Cloud-Konto wählen und den Ordner beim Anbieter eintragen."));
                    return;
                }
                (t.Kind, t.Remote, t.Path) = (choice.Account.Kind, choice.Account.Remote, choice.Path);
                _cloudPath.Text = "";
            }
            else
            {
                string? path = await _host.PickFolderAsync(this, L.T("Zielordner wählen"));
                if (string.IsNullOrWhiteSpace(path)) return;
                (t.Kind, t.Path) = (FolderKind(path), path);
            }
            ShowLists();
            _targets.SelectedIndex = i;
            ShowError(null);
        }

        /// <summary>
        /// U12: Die Ablage eines vorhandenen Ziels lässt sich nicht umschalten – stattdessen ein neues Ziel (neue Id) mit der anderen Ablage:
        /// „Ablage neuer Ziele“ wechselt, bei einem Ordnerziel geht gleich die Ordnerwahl auf, bei einem Cloud-Ziel wird das Cloud-Ziel darunter
        /// angelegt.
        /// </summary>
        async Task OtherStoreAsync()
        {
            int i = _targets.SelectedIndex;
            if (i < 0 || i >= _draft.Targets.Count) return;
            JobTarget t = _draft.Targets[i];
            TargetStore other = t.Store == TargetStore.Encrypted ? TargetStore.TimeTravel : TargetStore.Encrypted;
            if (other == TargetStore.Encrypted && !EncryptedAvailable)
            {
                ShowError(L.T("Verschlüsselt – kommt mit dem nächsten Schritt."));
                return;
            }
            (other == TargetStore.Encrypted ? _storeEncrypted : _storeTime).IsChecked = true;
            if (t.IsCloud)
            {
                ShowError(L.F("Ablage neuer Ziele: {0} – jetzt unten Konto und Ordner wählen und „Cloud-Ziel hinzufügen“.", TargetJobTexts.StoreText(other)));
                return;
            }
            await AddFolderTargetAsync(other);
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
            if (_draft is BackupJobDefinition b) b.RunOnDriveArrival = _drive.IsChecked == true;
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
                TargetJob j = _draft;
                JobStore store = _host.Jobs;
                string? oldName = _oldName;
                string? error = await Task.Run(() =>
                {
                    try { KeepStored(store, oldName, j); }
                    catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return x.Message; }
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
                SavedEffects = TargetJobTexts.Effects(_original, j);
                Close(j);
            }
            finally
            {
                _saving = false;
                _save.IsEnabled = true;
            }
        }

        /// <summary>
        /// Was der Dialog nicht bearbeitet, kommt aus dem gespeicherten Job (frisch gelesen): Kennwortstand und Bestätigung je Ziel (Id) – ein
        /// Kennwortwechsel oder eine Bestätigung, während der Dialog offen war, bleibt; nie wird ein alter Stand zurückgeschrieben. Hat ein
        /// gespeichertes Ziel eine andere Ablage als das im Entwurf mit derselben Id, bekommt der Entwurf eine neue Id (keine Bindung der alten
        /// Ablage wird weiterbenutzt). Im Hintergrund.
        /// </summary>
        static void KeepStored(JobStore store, string? oldName, TargetJob draft)
        {
            if (oldName == null || store.Get(oldName) is not TargetJob stored || stored.Id != draft.Id) return;
            if (stored is BackupJobDefinition sb && draft is BackupJobDefinition db) db.SecretStamp = sb.SecretStamp;
            foreach (JobTarget t in draft.Targets)
            {
                JobTarget? s = stored.Targets.FirstOrDefault(x => string.Equals(x.Id, t.Id, StringComparison.OrdinalIgnoreCase));
                if (s == null) continue;
                if (s.Store != t.Store)
                {
                    t.Id = new JobTarget().Id;
                    t.Confirmed = "";
                }
                else t.Confirmed = s.Confirmed;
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
