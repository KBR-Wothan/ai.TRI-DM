using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace Aitri.Views
{
    /// <summary>
    /// Ergebnis von <see cref="EncryptedTargetDialog"/>: das Kennwort (neu oder vom Notfallblatt), bei „verbinden“ Kennung der Sicherung und die
    /// gewählte Marke (null = keine Stände oder nur die eigene – der Job nimmt seine eigene).
    /// </summary>
    public sealed record EncryptedTargetResult(string Password, string? RepoId, string? Tag)
    {
        /// <summary>Ohne das Kennwort (ein Record gäbe es sonst in Meldungen aus).</summary>
        public override string ToString() => RepoId ?? "";
    }

    /// <summary>
    /// Verschlüsseltes Ziel hinzufügen (Spec 4.8), in zwei Fassungen:
    /// <list type="bullet">
    /// <item>Neues Kennwort (erstes verschlüsseltes Ziel eines Jobs, leerer Ordner): erzeugen (Vorgabe) oder zweimal eingeben.</item>
    /// <item>„Vorhandene Sicherung verbinden“ (am Ort liegt eine verschlüsselte Sicherung): hat der Job schon ein Kennwort, wird es ohne Eingabe
    /// geprüft – öffnet es die Sicherung nicht, ist das abgelehnt, mit dem Ausweg eines eigenen Jobs; sonst das Kennwort vom Notfallblatt eingeben
    /// und lesend prüfen. Mehrere Marken: der Nutzer wählt.</item>
    /// </list>
    /// Ergebnis in <see cref="Result"/> (null = abgebrochen). Das Prüfen läuft im Hintergrund; „Abbrechen“ geht jederzeit. Kennwortfelder werden
    /// nach jedem Gebrauch geleert.
    /// </summary>
    public sealed class EncryptedTargetDialog : Window
    {
        readonly IBackupHost? _backup;
        readonly JobTarget? _target;
        readonly string? _known;
        readonly NewPasswordPanel _panel = new();
        readonly TextBox _connectPassword = EncryptionUi.PasswordBox(L.T("Kennwort vom Notfallblatt"));
        readonly StackPanel _connectField;
        readonly ComboBox _tags = new() { MinWidth = 320, IsVisible = false };
        readonly Label _tagsLabel;
        readonly TextBlock _message = EncryptionUi.Message();
        readonly Button _ok;
        readonly Button _cancel = new() { Content = L.T("Ab_brechen"), IsCancel = true };
        CancellationTokenSource? _cts;
        RepoConnect? _opened;
        string? _openedWith;
        bool _refused;

        /// <summary>Neues Kennwort für den Job.</summary>
        public EncryptedTargetDialog()
        {
            Title = L.T("Kennwort für verschlüsselte Ziele");
            EncryptionUi.Dress(this, 560, 420);
            _ok = new Button { Content = L.T("_OK"), IsDefault = true, Classes = { "accent" } };
            _connectField = EncryptionUi.Field(L.T("_Kennwort vom Notfallblatt:"), _connectPassword);
            _tagsLabel = new Label { Content = L.T("_Marke der Stände:"), Target = _tags, IsVisible = false };
            var p = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
            p.Children.Add(EncryptionUi.Text(L.T("Verschlüsselte Ziele brauchen ein Kennwort – eines für alle verschlüsselten Ziele dieses Jobs. Ohne Kennwort lässt sich die Sicherung nicht lesen; darum kommt nach dem Speichern das Notfallblatt.")));
            p.Children.Add(_panel);
            Build(p);
        }

        /// <summary>„Vorhandene Sicherung verbinden“ am Ort von <paramref name="target"/>; <paramref name="jobPassword"/>: das Kennwort des Jobs, null = noch keines.</summary>
        public EncryptedTargetDialog(IBackupHost backup, JobTarget target, string? jobPassword)
        {
            _backup = backup ?? throw new ArgumentNullException(nameof(backup));
            _target = target ?? throw new ArgumentNullException(nameof(target));
            _known = jobPassword;
            Title = L.T("Vorhandene Sicherung verbinden");
            EncryptionUi.Dress(this, 580, 400);
            _ok = new Button { Content = L.T("_Verbinden"), IsDefault = true, Classes = { "accent" } };
            _connectField = EncryptionUi.Field(L.T("_Kennwort vom Notfallblatt:"), _connectPassword);
            _tagsLabel = new Label { Content = L.T("_Marke der Stände:"), Target = _tags, IsVisible = false };
            AutomationProperties.SetName(_tags, L.T("Marke der Stände"));
            var p = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
            p.Children.Add(EncryptionUi.Text(L.F("Am Ort von „{0}“ liegt schon eine verschlüsselte Sicherung. Dieser Job kann sie fortsetzen, wenn ihr Kennwort bekannt ist.",
                TargetJob.DisplayName(target))));
            p.Children.Add(EncryptionUi.Hint(_known == null
                ? L.T("Das Kennwort vom Notfallblatt dieser Sicherung eingeben; es wird lesend geprüft und danach das Kennwort dieses Jobs.")
                : L.T("Der Job hat schon ein Kennwort; es wird gegen die Sicherung geprüft.")));
            _connectField.IsVisible = _known == null;
            p.Children.Add(_connectField);
            p.Children.Add(_tagsLabel);
            p.Children.Add(_tags);
            _tags.SelectionChanged += (_, _) => UpdateOk();
            Build(p);
            Opened += async (_, _) =>
            {
                if (_known != null) await ConnectAsync(_known);
                else _connectPassword.Focus();
            };
        }

        void Build(StackPanel p)
        {
            p.Children.Add(_message);
            _ok.Click += async (_, _) => await OkAsync();
            _cancel.Click += (_, _) => Close();
            var dock = new DockPanel();
            var buttons = EncryptionUi.Buttons(_ok, _cancel);
            buttons.Margin = new Thickness(16, 0, 16, 16);
            DockPanel.SetDock(buttons, Dock.Bottom);
            dock.Children.Add(buttons);
            dock.Children.Add(new ScrollViewer { Content = p });
            Content = dock;
            Closed += (_, _) =>
            {
                _cts?.Cancel();
                _panel.Clear();
                _connectPassword.Text = "";
                _openedWith = null;
            };
        }

        /// <summary>Das Ergebnis; null = abgebrochen.</summary>
        public EncryptedTargetResult? Result { get; private set; }

        bool Connecting => _backup != null;

        /// <summary>Nur für Tests: die Bedienelemente (in der Fassung „verbinden“ ist <c>Password</c> das Feld fürs Notfallblatt).</summary>
        internal (RadioButton Generate, RadioButton Own, TextBox Password, TextBox Repeat, ComboBox Tags, TextBlock Message, Button Ok, Button Cancel) Parts
            => (_panel.Generate, _panel.Own, Connecting ? _connectPassword : _panel.Password, _panel.Repeat, _tags, _message, _ok, _cancel);

        void UpdateOk() => _ok.IsEnabled = !_refused && _cts == null && (_opened == null || _opened.Tags.Count < 2 || _tags.SelectedIndex >= 0);

        async Task OkAsync()
        {
            if (_cts != null || _refused) return;
            if (!Connecting)
            {
                string? pw = _panel.Take(out string? error);
                if (pw == null)
                {
                    _message.Text = error ?? "";
                    return;
                }
                Result = new EncryptedTargetResult(pw, null, null);
                Close();
                return;
            }
            if (_opened != null && _openedWith != null)
            {
                if (_tags.SelectedIndex < 0) return;
                Result = new EncryptedTargetResult(_openedWith, _opened.RepoId, _opened.Tags[_tags.SelectedIndex]);
                Close();
                return;
            }
            // das Kennwort des Jobs: noch einmal versuchen (der letzte Versuch scheiterte nicht am Kennwort, z. B. nicht erreichbar)
            if (_known != null)
            {
                await ConnectAsync(_known);
                return;
            }
            string typed = _connectPassword.Text ?? "";
            _connectPassword.Text = "";
            if (typed.Length == 0)
            {
                _message.Text = L.T("Bitte das Kennwort vom Notfallblatt eingeben.");
                return;
            }
            await ConnectAsync(typed);
        }

        /// <summary>Öffnet die Sicherung lesend mit dem Kennwort (im Hintergrund, abbrechbar).</summary>
        async Task ConnectAsync(string password)
        {
            using var cts = new CancellationTokenSource();
            _cts = cts;
            _connectPassword.IsEnabled = false;
            UpdateOk();
            _message.Text = "";
            RepoConnect r;
            try { r = await _backup!.ConnectAsync(_target!, password, cts.Token).WaitAsync(cts.Token); }
            catch (OperationCanceledException) { return; }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                r = new RepoConnect(e.Message, "", []);
            }
            finally
            {
                _cts = null;
                _connectPassword.IsEnabled = true;
            }
            if (!IsVisible) return;
            if (r.Error != null)
            {
                // nur ein falsches Kennwort lehnt dauerhaft ab; nicht erreichbar, gesperrt, Zeitgrenze: der Grund, „Verbinden“ versucht es noch einmal
                // (Schlussprüfung B-M3)
                if (_known != null && r.WrongPassword)
                {
                    // eine Sicherung mit anderem Kennwort gehört nicht zu diesem Job
                    _refused = true;
                    _message.Text = L.F("{0} Das Kennwort dieses Jobs öffnet die Sicherung dort nicht. Eine Sicherung mit einem anderen Kennwort lässt sich nur in einem eigenen Job verbinden.", r.Error);
                }
                else _message.Text = r.Error;
                UpdateOk();
                return;
            }
            if (r.Tags.Count < 2)
            {
                Result = new EncryptedTargetResult(password, r.RepoId, r.Tags.FirstOrDefault());
                Close();
                return;
            }
            // mehrere Jobs haben in diese Sicherung gesichert: nicht raten
            _opened = r;
            _openedWith = password;
            _connectField.IsVisible = false;
            _tags.ItemsSource = r.Tags.ToList();
            _tags.SelectedIndex = -1;
            _tags.IsVisible = _tagsLabel.IsVisible = true;
            _message.Text = L.T("Die Sicherung enthält Stände mehrerer Jobs. Bitte die Marke wählen, deren Stände dieser Job fortsetzt.");
            UpdateOk();
            _tags.Focus(NavigationMethod.Tab);
        }
    }
}
