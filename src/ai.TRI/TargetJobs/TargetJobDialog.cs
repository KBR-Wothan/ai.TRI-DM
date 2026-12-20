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
    public sealed partial class TargetJobDialog : Window
    {
        const string TimeFormat = @"HH\:mm";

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
        readonly Button _tag = new() { Content = L.T("_Marke der Stände …"), IsEnabled = false, IsVisible = false };
        readonly TextBlock _effects = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Firebrick, MinHeight = 18 };
        readonly Button _save = new() { Content = L.T("_Speichern"), IsDefault = true, Classes = { "accent" } };
        readonly Button _addCloud = new() { Content = L.T("Clou_d-Ziel hinzufügen") };
        readonly Button _addFolder = new() { Content = L.T("_Ordner als Ziel …") };
        readonly Button _removeTarget = new() { Content = L.T("Ziel ent_fernen") };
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
            if (_host.Backup == null)
            {
                // ohne Kennwortspeicher (z. B. ohne Windows) keine verschlüsselten Ziele
                _storeEncrypted.IsEnabled = false;
                ToolTip.SetTip(_storeEncrypted, L.T("Verschlüsselte Ziele gehen hier nicht: Es gibt keinen geschützten Ort für das Kennwort."));
                ToolTip.SetShowOnDisabled(_storeEncrypted, true);
            }
            p.Children.Add(_store);
            _addFolder.Click += async (_, _) => await AddFolderTargetAsync(NewStore());
            _removeTarget.Click += (_, _) => Remove(_targets, _draft.Targets);
            _addCloud.Click += async (_, _) => await AddCloudTargetAsync();
            _relocate.Click += async (_, _) => await RelocateAsync();
            _otherStore.Click += async (_, _) => await OtherStoreAsync();
            _otherStore.IsVisible = backup;
            _tag.Click += async (_, _) => await ChooseTagAsync();
            _tag.IsVisible = backup && _host.Backup != null;
            ToolTip.SetShowOnDisabled(_tag, true);
            ToolTip.SetTip(_relocate, L.T("Ordnerziel: einen anderen Ordner wählen. Cloud-Ziel: Konto und Ordner beim Anbieter unten eintragen."));
            ToolTip.SetTip(_otherStore, L.T("Die Ablage eines vorhandenen Ziels lässt sich nicht umschalten – dafür ein neues Ziel mit der anderen Ablage anlegen."));
            AutomationProperties.SetName(_account, L.T("Cloud-Konto"));
            AutomationProperties.SetName(_cloudPath, L.T("Ordner beim Anbieter"));
            _cloudPath.PlaceholderText = _texts.CloudPlaceholder;
            ToolTip.SetTip(_cloudPath, L.T("Ordner beim Anbieter, mit „/“ getrennt; leer = oberste Ebene des Kontos"));
            p.Children.Add(Buttons(_addFolder, _removeTarget, _relocate, _otherStore, _tag, _probeCancel));
            var accounts = new Button { Content = L.T("_Konten …") };
            ToolTip.SetTip(accounts, L.T("Cloud-Konten einrichten, neu anmelden oder abmelden"));
            accounts.Click += async (_, _) =>
            {
                await new AccountsWindow(_host).ShowDialog(this);
                await LoadAccountsAsync();
            };
            p.Children.Add(Buttons(_account, _cloudPath, _addCloud, accounts));
            // „sichern“: Kennwort ändern und Notfallblatt (Spec 4.12)
            p.Children.Add(EncryptionRow());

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
            Take();
            _baseline = Snapshot(_draft);
            UpdateSecretButtons();
            Opened += async (_, _) =>
            {
                _name.Focus();
                await Task.WhenAll(LoadAccountsAsync(), RefreshBlockerAsync());
            };
            // ein neues Kennwort lebt nur bis hier (Spec 4.5); eine laufende Prüfung endet mit dem Dialog
            Closed += (_, _) =>
            {
                _work?.Cancel();
                _pendingPassword = null;
            };
        }

        /// <summary>Nur für Tests: die Bedienelemente.</summary>
        internal (TextBox Name, ListBox Sources, ListBox Targets, ComboBox Schedule, TextBox At, TextBlock Error, Button Save, TextBox Excludes) Parts
            => (_name, _sources, _targets, _schedule, _at, _error, _save, _excludes);

        /// <summary>Nur für Tests: Optionen, Ablage, Anstecken, Hinweise und was das Speichern bewirkt.</summary>
        internal (CheckBox Junk, CheckBox Hash, CheckBox Online, CheckBox OnStart, CheckBox DriveArrival, TextBlock DriveHint, TextBlock HashHint,
            TextBlock Effects, RadioButton TimeTravel, RadioButton Encrypted, Button OtherStore, Button Relocate, NumericUpDown Minutes, Button Tag) Options
            => (_junk, _hash, _online, _onStart, _drive, _driveHint, _hashHint, _effects, _storeTime, _storeEncrypted, _otherStore, _relocate, _minutes, _tag);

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

        void UpdateSchedule()
        {
            var k = (ScheduleKind)Math.Max(0, _schedule.SelectedIndex);
            _minutes.IsVisible = _minutesText.IsVisible = k == ScheduleKind.EveryMinutes;
            _at.IsVisible = _atText.IsVisible = k == ScheduleKind.DailyAt;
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
