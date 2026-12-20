using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Aitri.Views
{
    /// <summary>Ergebnis eines gelungenen Kennwortwechsels: das neue Kennwort (für das neue Notfallblatt) und was geschah.</summary>
    public sealed record PasswordChangeResult(string Password, string Text)
    {
        /// <summary>Ohne das Kennwort.</summary>
        public override string ToString() => Text;
    }

    /// <summary>
    /// Kennwort ändern (Spec 4.7): neues Kennwort erzeugen (Vorgabe) oder zweimal eingeben, dann <see cref="IBackupHost.ChangePasswordAsync"/> im
    /// Hintergrund mit Fortschritt; „Abbrechen“ bricht vor dem Ablegen ab (dann gilt das bisherige). Der Wechsel speichert selbst – ein späteres
    /// „Abbrechen“ des Job-Dialogs nimmt ihn nicht zurück. Gelungen: <see cref="Result"/>; der Aufrufer führt zum neuen Notfallblatt.
    /// </summary>
    public sealed class PasswordChangeDialog : Window
    {
        readonly IBackupHost _backup;
        readonly BackupJobDefinition _job;
        readonly NewPasswordPanel _panel = new();
        readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 18 };
        readonly Button _change = new() { Content = L.T("Kennwort _ändern"), IsDefault = true, Classes = { "accent" } };
        readonly Button _cancel = new() { Content = L.T("Ab_brechen"), IsCancel = true };
        CancellationTokenSource? _cts;

        public PasswordChangeDialog(IBackupHost backup, BackupJobDefinition job)
        {
            _backup = backup ?? throw new ArgumentNullException(nameof(backup));
            _job = job ?? throw new ArgumentNullException(nameof(job));
            Title = L.F("Kennwort von „{0}“ ändern", job.Name);
            EncryptionUi.Dress(this, 580, 460);
            var p = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
            p.Children.Add(EncryptionUi.Text(L.T("Das neue Kennwort gilt für alle verschlüsselten Ziele dieses Jobs. Jedes Ziel muss dafür erreichbar sein.")));
            p.Children.Add(EncryptionUi.Hint(L.T("Danach ist das neue Notfallblatt zu speichern und zu bestätigen; bis dahin sichert der Job nicht in seine verschlüsselten Ziele. Der Wechsel wirkt sofort – ein späteres „Abbrechen“ im Job-Dialog nimmt ihn nicht zurück.")));
            p.Children.Add(_panel);
            p.Children.Add(_message);
            _change.Click += async (_, _) => await ChangeAsync();
            _cancel.Click += (_, _) =>
            {
                if (_cts != null)
                {
                    _cts.Cancel();
                    _message.Text = L.T("Wird abgebrochen …");
                }
                else Close();
            };
            var buttons = EncryptionUi.Buttons(_change, _cancel);
            buttons.Margin = new Thickness(16, 0, 16, 16);
            var dock = new DockPanel();
            DockPanel.SetDock(buttons, Dock.Bottom);
            dock.Children.Add(buttons);
            dock.Children.Add(new ScrollViewer { Content = p });
            Content = dock;
            // während des Wechsels nicht schließen: sein Ergebnis führt zum neuen Notfallblatt
            Closing += (_, e) =>
            {
                if (_cts == null) return;
                e.Cancel = true;
                _cts.Cancel();
            };
            Closed += (_, _) => _panel.Clear();
        }

        /// <summary>Gelungen: neues Kennwort und Meldung; null = nichts geändert.</summary>
        public PasswordChangeResult? Result { get; private set; }

        /// <summary>Nur für Tests: die Bedienelemente.</summary>
        internal (RadioButton Generate, RadioButton Own, TextBox Password, TextBox Repeat, TextBlock Message, Button Change, Button Cancel) Parts
            => (_panel.Generate, _panel.Own, _panel.Password, _panel.Repeat, _message, _change, _cancel);

        async Task ChangeAsync()
        {
            if (_cts != null) return;
            string? pw = _panel.Take(out string? error);
            if (pw == null)
            {
                _message.Text = error ?? "";
                return;
            }
            using var cts = new CancellationTokenSource();
            _cts = cts;
            _change.IsEnabled = _panel.IsEnabled = false;
            _message.Text = L.T("Das Kennwort wird geändert …");
            var progress = new Progress<string>(t => { if (_cts != null && t.Length > 0) _message.Text = t; });
            string? done = null;
            try { done = await _backup.ChangePasswordAsync(_job.Id, pw, progress, cts.Token); }
            catch (OperationCanceledException) { _message.Text = L.T("Abgebrochen – das bisherige Kennwort gilt weiter."); }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException
                or System.ComponentModel.Win32Exception)
            {
                _message.Text = e.Message + " " + L.T("Das bisherige Kennwort gilt weiter.");
            }
            finally
            {
                _cts = null;
                _change.IsEnabled = _panel.IsEnabled = true;
            }
            if (done == null) return;
            Result = new PasswordChangeResult(pw, done);
            Close();
        }
    }
}
