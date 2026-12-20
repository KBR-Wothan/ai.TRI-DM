using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Aitri.Views
{
    /// <summary>
    /// „Kennwort eingeben“ (Spec 4.5): das Kennwort des Jobs fehlt auf diesem Rechner, ist nicht lesbar oder öffnet die Sicherung nicht mehr
    /// (Schlussprüfung B-I1). Eingabe vom Notfallblatt, lesend
    /// geprüft gegen die gemerkten Sicherungen der verschlüsselten Ziele (<see cref="IBackupHost.CheckPasswordAsync"/>), erst dann abgelegt – ein
    /// nicht lesbares Kennwort wird nie ohne geprüfte Eingabe ersetzt. Ohne gemerkte Sicherung lässt sich nichts prüfen: dann zweimal eingeben,
    /// mit Warnung (F25). Ist der Schlüssel des Kennworts als alter Schlüssel vermerkt (ein früheres Kennwort), warnt der Dialog und speichert erst
    /// nach „Trotzdem speichern“ – dann bleibt dieser Schlüssel gültig. Ergebnis: true = abgelegt.
    /// </summary>
    public sealed class PasswordEntryDialog : Window
    {
        readonly IBackupHost _backup;
        readonly BackupJobDefinition _job;
        readonly TextBox _password = EncryptionUi.PasswordBox(L.T("Kennwort vom Notfallblatt"));
        readonly TextBox _repeat = EncryptionUi.PasswordBox(L.T("Kennwort wiederholen"));
        readonly StackPanel _repeatField;
        readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 18 };
        readonly Button _store = new() { Content = L.T("Prüfen und _speichern"), IsDefault = true, Classes = { "accent" } };
        readonly Button _cancel = new() { Content = L.T("Ab_brechen"), IsCancel = true };
        CancellationTokenSource? _cts;
        bool _unbound;
        // ein früheres Kennwort: bis „Trotzdem speichern“ nur im Speicher
        string? _warned;
        IReadOnlyList<OldKeyHit> _hits = [];

        public PasswordEntryDialog(IBackupHost backup, BackupJobDefinition job)
        {
            _backup = backup ?? throw new ArgumentNullException(nameof(backup));
            _job = job ?? throw new ArgumentNullException(nameof(job));
            Title = L.F("Kennwort von „{0}“ eingeben", job.Name);
            EncryptionUi.Dress(this, 580, 400);
            var p = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
            p.Children.Add(EncryptionUi.Text(L.T("Das Kennwort dieses Jobs fehlt auf diesem Rechner, ist nicht lesbar (z. B. neuer Rechner) oder öffnet die Sicherung nicht mehr (z. B. nach einem Kennwortwechsel auf einem anderen Rechner). Bitte das Kennwort vom Notfallblatt eingeben – es wird gegen die Sicherung am Ziel geprüft und erst dann gespeichert.")));
            p.Children.Add(EncryptionUi.Field(L.T("_Kennwort vom Notfallblatt:"), _password));
            _repeatField = EncryptionUi.Field(L.T("_Wiederholen:"), _repeat);
            _repeatField.IsVisible = false;
            p.Children.Add(_repeatField);
            p.Children.Add(_message);
            _store.Click += async (_, _) => await StoreAsync();
            _cancel.Click += (_, _) => Close(false);
            var buttons = EncryptionUi.Buttons(_store, _cancel);
            buttons.Margin = new Thickness(16, 0, 16, 16);
            var dock = new DockPanel();
            DockPanel.SetDock(buttons, Dock.Bottom);
            dock.Children.Add(buttons);
            dock.Children.Add(new ScrollViewer { Content = p });
            Content = dock;
            Opened += (_, _) => _password.Focus();
            _password.TextChanged += (_, _) =>
            {
                if (_warned != null && !string.Equals(_password.Text, _warned, StringComparison.Ordinal)) ResetWarning();
            };
            Closed += (_, _) =>
            {
                _cts?.Cancel();
                Clear();
                _warned = null;
            };
        }

        /// <summary>Nur für Tests: die Bedienelemente.</summary>
        internal (TextBox Password, TextBox Repeat, TextBlock Message, Button Store, Button Cancel) Parts
            => (_password, _repeat, _message, _store, _cancel);

        void Clear()
        {
            _password.Text = "";
            _repeat.Text = "";
        }

        void Busy(bool on)
        {
            _store.IsEnabled = _password.IsEnabled = _repeat.IsEnabled = !on;
        }

        async Task StoreAsync()
        {
            if (_cts != null) return;
            if (_warned is { } earlier && string.Equals(_password.Text, earlier, StringComparison.Ordinal))
            {
                // „Trotzdem speichern“ mit genau dem gewarnten Kennwort im Feld: es gilt wieder, sein Schlüssel ist kein alter Schlüssel mehr
                IReadOnlyList<OldKeyHit> hits = _hits;
                Clear();
                await WriteAsync(earlier, hits);
                return;
            }
            ResetWarning();
            string typed = _password.Text ?? "", again = _repeat.Text ?? "";
            Clear();
            if (typed.Length == 0)
            {
                _message.Text = L.T("Bitte das Kennwort vom Notfallblatt eingeben.");
                return;
            }
            if (_unbound)
            {
                // nichts zu prüfen: zweimal gleich, und ein gültiges Kennwort
                if (!string.Equals(typed, again, StringComparison.Ordinal))
                {
                    _message.Text = L.T("Die beiden Eingaben stimmen nicht überein. Bitte noch einmal.");
                    return;
                }
                if (JobPasswords.EntryError(typed) is { } bad)
                {
                    _message.Text = bad;
                    return;
                }
                await WriteAsync(typed, []);
                return;
            }
            using var cts = new CancellationTokenSource();
            _cts = cts;
            Busy(true);
            _message.Text = L.T("Das Kennwort wird gegen die Sicherung am Ziel geprüft …");
            PasswordEntryCheck check;
            try { check = await _backup.CheckPasswordAsync(_job, typed, cts.Token).WaitAsync(cts.Token); }
            catch (OperationCanceledException) { return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                check = new PasswordEntryCheck(true, e.Message, []);
            }
            finally
            {
                _cts = null;
                Busy(false);
            }
            if (!IsVisible) return;
            if (!check.AnyBound)
            {
                _unbound = true;
                _repeatField.IsVisible = true;
                _message.Text = L.T("Der Job hat noch keine Sicherung, gegen die sich das Kennwort prüfen ließe – es lässt sich nicht prüfen. Bitte zweimal genau so eingeben, wie es auf dem Notfallblatt steht.");
                return;
            }
            if (check.Error != null)
            {
                _message.Text = check.Error;
                return;
            }
            if (check.OldKeys.Count > 0)
            {
                _warned = typed;
                _hits = check.OldKeys;
                _password.Text = typed;   // „Trotzdem“ speichert genau, was im Feld steht; jede Änderung prüft neu
                _store.Content = L.T("_Trotzdem speichern");
                _message.Text = L.F("Das ist ein früheres Kennwort: Nach einem Kennwortwechsel öffnet es die Sicherung am Ziel {0} nur noch übergangsweise. Besser das Kennwort vom neuesten Notfallblatt eingeben. Wird dieses trotzdem gespeichert, bleibt es gültig.",
                    string.Join(", ", check.OldKeys.Select(h => "„" + h.TargetName + "“").Distinct()));
                return;
            }
            await WriteAsync(typed, []);
        }

        void ResetWarning()
        {
            if (_warned == null) return;
            _warned = null;
            _hits = [];
            _store.Content = L.T("Prüfen und _speichern");
            _message.Text = "";
        }

        /// <summary>Nach „Trotzdem speichern“: Das bestätigte Notfallblatt gehört zu einem anderen Kennwort – der Aufrufer zeigt das neue Blatt.</summary>
        public bool NeedsSheet { get; private set; }

        /// <summary>Abgelegt, aber der neue Kennwortstand fehlt (siehe <see cref="WriteAsync"/>): der Satz für die Statuszeile; sonst null.</summary>
        public string? Warning { get; private set; }

        /// <summary>
        /// Erst das Kennwort ablegen, dann (bei einem früheren Kennwort) seine Schlüssel aus dem Vermerk nehmen und einen neuen Kennwortstand setzen.
        /// Scheitert das Ablegen, bleibt alles, wie es war; scheitert danach das Zweite, ist das Kennwort abgelegt und der Schlüssel bleibt vermerkt
        /// (der Lauf warnt dann nur).
        /// </summary>
        async Task WriteAsync(string password, IReadOnlyList<OldKeyHit> keep)
        {
            Busy(true);
            try { await _backup.WriteSecretAsync(_job.Id, password); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _message.Text = L.F("Das Kennwort ließ sich nicht speichern: {0}", e.Message);
                Busy(false);
                return;
            }
            if (keep.Count > 0)
            {
                NeedsSheet = true;
                try { await _backup.KeepKeysAsync(_job.Id, keep); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException
                    or NotSupportedException or ArgumentException)
                {
                    // das Kennwort ist abgelegt, aber das bestätigte Blatt (zu einem anderen Kennwort) gilt noch als bestätigt: der Aufrufer sagt es
                    // und zeigt gleich das Blatt (Nachprüfung T10, Schlussprüfung B-M8)
                    AppLog.Warn(@"Kennwort eingeben: alter Schlüssel nicht aus dem Vermerk genommen: " + e.Message);
                    Warning = L.F("Das Kennwort ist gespeichert, aber der neue Kennwortstand ließ sich nicht vermerken: {0} Das bisher bestätigte Notfallblatt gehört zu einem anderen Kennwort – bitte das Notfallblatt jetzt neu erzeugen und bestätigen.", e.Message);
                }
            }
            Busy(false);
            _warned = null;
            Close(true);
        }
    }
}
