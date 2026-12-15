using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Aitri.Views
{
    /// <summary>
    /// Ziel-Assistent für ein Cloud-Konto (Plan U4): Anbieter und Name wählen (bei Google wahlweise eigene Client-ID), dann meldet rclone im
    /// Browser an. Fragen, die das Programm nicht selbst beantwortet, stellt das Fenster. „Neu anmelden“ (abgelaufene Anmeldung) beginnt gleich
    /// mit der Anmeldung. Abbrechen beendet rclone und entfernt ein halb angelegtes Konto. Ergebnis: das angemeldete Konto, null = abgebrochen.
    /// </summary>
    public sealed class MirrorAccountDialog : Window
    {
        static readonly MirrorTargetKind[] Kinds = [MirrorTargetKind.Dropbox, MirrorTargetKind.OneDrive, MirrorTargetKind.GoogleDrive];

        readonly IMirrorHost _host;
        readonly MirrorAccount? _relogin;
        readonly IReadOnlyList<MirrorAccount> _existing;
        readonly StackPanel _setup = new() { Spacing = 6 };
        readonly ComboBox _kind = new() { Width = 220 };
        readonly TextBox _name = new() { Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
        readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        readonly StackPanel _google = new() { Spacing = 6 };
        readonly TextBox _clientId = new() { Width = 420, HorizontalAlignment = HorizontalAlignment.Left };
        readonly TextBox _clientSecret = new() { Width = 420, HorizontalAlignment = HorizontalAlignment.Left, PasswordChar = '•' };
        readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
        readonly StackPanel _ask = new() { Spacing = 6, IsVisible = false };
        readonly TextBlock _question = new() { TextWrapping = TextWrapping.Wrap };
        readonly ComboBox _choice = new() { MinWidth = 300 };
        readonly TextBox _answer = new() { Width = 420, HorizontalAlignment = HorizontalAlignment.Left };
        readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Firebrick };
        readonly Button _login = new() { Content = L.T("_Anmelden"), IsDefault = true, Classes = { "accent" } };
        readonly Button _next = new() { Content = L.T("_Weiter"), IsVisible = false };
        readonly Button _cancel = new() { Content = L.T("Abbre_chen"), IsCancel = true };
        IMirrorLogin? _flow;
        Task? _busy;
        bool _closing, _cancelRequested;

        /// <param name="relogin">Neu anmelden: dieses Konto; null = neues Konto.</param>
        /// <param name="existing">Die eingerichteten Konten (für einen freien Namen).</param>
        public MirrorAccountDialog(IMirrorHost host, MirrorAccount? relogin, IReadOnlyList<MirrorAccount> existing)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _relogin = relogin;
            _existing = existing ?? [];
            Title = relogin == null ? L.T("Cloud-Konto einrichten") : L.F("„{0}“ neu anmelden", relogin.Name);
            Width = 620;
            SizeToContent = SizeToContent.Height;
            MinHeight = 260;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            if (Application.Current?.TryFindResource(@"AitriWindowBackground", out object? bg) == true && bg is IBrush b) Background = b;

            _kind.ItemsSource = Kinds.Select(MirrorJobDialog.KindText).ToList();
            _kind.SelectionChanged += (_, _) => KindChanged();
            AutomationProperties.SetName(_clientSecret, L.T("Client-Geheimnis"));
            _setup.Children.Add(Row(L.T("Anbie_ter"), _kind));
            _setup.Children.Add(Row(L.T("_Name"), _name));
            ToolTip.SetTip(_name, L.T("So heißt das Konto in der Auswahl der Ziele, z. B. „Dropbox privat“."));
            _setup.Children.Add(_hint);
            _google.Children.Add(new TextBlock { Text = L.T("Eigene Client-ID (empfohlen, sonst leer lassen):"), TextWrapping = TextWrapping.Wrap });
            _google.Children.Add(Row(L.T("Client-_ID"), _clientId));
            _google.Children.Add(Row(L.T("Client-_Geheimnis"), _clientSecret));
            _setup.Children.Add(_google);

            AutomationProperties.SetName(_choice, L.T("Antwort"));
            AutomationProperties.SetName(_answer, L.T("Antwort"));
            _ask.Children.Add(_question);
            _ask.Children.Add(_choice);
            _ask.Children.Add(_answer);

            var p = new StackPanel { Spacing = 10, Margin = new Thickness(16) };
            p.Children.Add(_setup);
            p.Children.Add(_status);
            p.Children.Add(_ask);
            p.Children.Add(_error);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(_login);
            buttons.Children.Add(_next);
            buttons.Children.Add(_cancel);
            p.Children.Add(buttons);
            Content = p;

            _login.Click += async (_, _) => await BeginAsync();
            _next.Click += async (_, _) => await AnswerAsync();
            _cancel.Click += async (_, _) => await CancelAsync();
            Closing += (_, e) =>
            {
                // Schließen per Fenster-X während der Anmeldung: wie Abbrechen (rclone beenden, halbes Konto entfernen), dann zu
                if (_closing || _flow == null) return;
                e.Cancel = true;
                _ = CancelAsync();
            };

            if (relogin != null)
            {
                _setup.IsVisible = false;
                _login.IsVisible = false;
                Opened += async (_, _) => await BeginAsync();
            }
            else
            {
                _kind.SelectedIndex = 0;
                Opened += (_, _) => _kind.Focus();
            }
        }

        /// <summary>Nur für Tests: die Bedienelemente.</summary>
        internal (ComboBox Kind, TextBox Name, TextBlock Status, ComboBox Choice, TextBox Answer, TextBlock Error, Button Login, Button Next, Button Cancel) Parts
            => (_kind, _name, _status, _choice, _answer, _error, _login, _next, _cancel);

        /// <summary>Nur für Tests: läuft gerade ein Schritt im Hintergrund?</summary>
        internal Task? Busy => _busy;

        MirrorTargetKind Kind => Kinds[Math.Max(0, _kind.SelectedIndex)];

        void KindChanged()
        {
            MirrorTargetKind k = Kind;
            _name.Text = FreeName(MirrorJobDialog.KindText(k), _existing.Select(a => a.Name));
            _hint.Text = _host.LoginHint(k);
            _google.IsVisible = k == MirrorTargetKind.GoogleDrive;
        }

        /// <summary>Ein freier Name: der Vorschlag, bei Bedarf mit Nummer („Dropbox 2“).</summary>
        internal static string FreeName(string wanted, IEnumerable<string> taken)
        {
            var set = taken.ToHashSet(StringComparer.CurrentCultureIgnoreCase);
            if (!set.Contains(wanted)) return wanted;
            for (int n = 2; ; n++)
            {
                string s = L.F("{0} {1}", wanted, n);
                if (!set.Contains(s)) return s;
            }
        }

        async Task BeginAsync()
        {
            if (_flow != null) return;
            ShowError(null);
            if (_relogin != null) _flow = _host.Relogin(_relogin);
            else
            {
                string name = (_name.Text ?? "").Trim();
                if (name.Length == 0)
                {
                    ShowError(L.T("Bitte einen Namen für das Konto eingeben."));
                    return;
                }
                if (_existing.Any(a => string.Equals(a.Name, name, StringComparison.CurrentCultureIgnoreCase)))
                {
                    ShowError(L.F("Ein Konto „{0}“ gibt es schon.", name));
                    return;
                }
                string id = (_clientId.Text ?? "").Trim(), secret = (_clientSecret.Text ?? "").Trim();
                if (Kind == MirrorTargetKind.GoogleDrive && id.Length > 0 && secret.Length == 0)
                {
                    ShowError(L.T("Zur eigenen Client-ID gehört das Client-Geheimnis."));
                    return;
                }
                _flow = _host.NewLogin(Kind, name, Kind == MirrorTargetKind.GoogleDrive && id.Length > 0 ? id : null,
                    Kind == MirrorTargetKind.GoogleDrive && id.Length > 0 ? secret : null);
            }
            _setup.IsEnabled = false;
            _login.IsVisible = false;
            ShowWorking(L.T("Verbinde mit rclone …"));
            IMirrorLogin flow = _flow;
            await Step(() => flow.Start());
            await DriveAsync();
        }

        async Task AnswerAsync()
        {
            if (_flow is not { Phase: MirrorLoginPhase.Ask } flow || _busy != null) return;
            string answer = _choice.IsVisible
                ? (_choice.SelectedIndex >= 0 && _choice.SelectedIndex < flow.Choices.Count ? flow.Choices[_choice.SelectedIndex].Key : flow.Default ?? "")
                : _answer.Text ?? "";
            ShowWorking(L.T("Anmeldung läuft …"));
            await Step(() => flow.Send(answer));
            await DriveAsync();
        }

        /// <summary>Beantwortet, was das Programm selbst beantwortet, bis eine Frage an den Nutzer kommt oder die Anmeldung endet.</summary>
        async Task DriveAsync()
        {
            IMirrorLogin flow = _flow!;
            while (flow.Phase == MirrorLoginPhase.Auto)
            {
                ShowWorking(flow.OpensBrowser
                    ? L.T("Bitte im Browser anmelden und den Zugriff erlauben. Das Fenster wartet, bis die Anmeldung fertig ist.")
                    : L.T("Anmeldung läuft …"));
                await Step(() => flow.Send(null));
            }
            switch (flow.Phase)
            {
                case MirrorLoginPhase.Ask:
                    ShowQuestion(flow);
                    break;
                case MirrorLoginPhase.Done:
                    _closing = true;
                    Close(flow.Account);
                    break;
                case MirrorLoginPhase.Failed:
                    await FinishAsync(flow, flow.Error);
                    break;
                default:
                    await FinishAsync(flow, null);
                    _closing = true;
                    Close(null);
                    break;
            }
        }

        /// <summary>Nach Abbruch oder Fehler: halbes Konto entfernen; bei einem Fehler zurück zum Anfang, um es noch einmal zu versuchen.</summary>
        async Task FinishAsync(IMirrorLogin flow, string? error)
        {
            string? cleanupError = null;
            await Step(() =>
            {
                try { flow.CleanUp(); }
                catch (Exception e) when (e is InvalidOperationException or System.IO.IOException) { cleanupError = e.Message; }
            });
            _flow = null;
            _ask.IsVisible = _next.IsVisible = false;
            _status.Text = "";
            if (_cancelRequested && error != null)
            {
                _closing = true;
                Close(null);
                return;
            }
            if (error == null) return;
            ShowError(cleanupError == null ? error : error + Environment.NewLine + cleanupError);
            _setup.IsEnabled = true;
            _setup.IsVisible = _relogin == null;
            _login.IsVisible = true;
            _login.Content = L.T("Noch ein_mal");
        }

        async Task CancelAsync()
        {
            if (_flow == null)
            {
                _closing = true;
                Close(null);
                return;
            }
            _cancelRequested = true;
            _cancel.IsEnabled = false;
            ShowWorking(L.T("Breche ab …"));
            _flow.Cancel();
            if (_busy != null) return;   // DriveAsync sieht nach dem laufenden Schritt „abgebrochen“ und schließt
            IMirrorLogin flow = _flow;
            await FinishAsync(flow, null);
            _closing = true;
            Close(null);
        }

        async Task Step(Action a)
        {
            Task t = Task.Run(a);
            _busy = t;
            try { await t; }
            finally { _busy = null; }
        }

        void ShowWorking(string text)
        {
            _status.Text = text;
            _ask.IsVisible = _next.IsVisible = false;
        }

        void ShowQuestion(IMirrorLogin flow)
        {
            _status.Text = "";
            _question.Text = flow.Question;
            IReadOnlyList<KeyValuePair<string, string>> choices = flow.Choices;
            _choice.IsVisible = choices.Count > 0;
            _answer.IsVisible = choices.Count == 0;
            _answer.PasswordChar = flow.Secret ? '•' : default;
            if (choices.Count > 0)
            {
                _choice.ItemsSource = choices.Select(c => c.Value).ToList();
                int d = choices.ToList().FindIndex(c => c.Key == flow.Default);
                _choice.SelectedIndex = Math.Max(0, d);
            }
            else _answer.Text = flow.Secret ? "" : flow.Default ?? "";
            _ask.IsVisible = _next.IsVisible = true;
            _next.IsDefault = true;
            if (choices.Count > 0) _choice.Focus();
            else _answer.Focus();
        }

        void ShowError(string? text) => _error.Text = text ?? "";

        static Grid Row(string label, Control field)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions(@"130,*") };
            var l = new Label { Content = label, Target = field, VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(l);
            Grid.SetColumn(field, 1);
            g.Children.Add(field);
            return g;
        }
    }
}
