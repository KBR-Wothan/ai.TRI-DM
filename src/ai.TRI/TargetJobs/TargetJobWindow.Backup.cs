using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace Aitri.Views
{
    /// <summary>
    /// Fenster „Daten sichern“: Notfallblatt und Kennwort (Spec 4.5, 4.6, 4.12). „Notfallblatt …“ erzeugt das Blatt des gewählten Jobs neu (und
    /// lässt es bestätigen); „Kennwort eingeben …“ erscheint nur, wenn das Kennwort eines Jobs mit verschlüsselten Zielen auf diesem Rechner fehlt
    /// oder nicht lesbar ist – die Liste sagt es in einer roten Zeile.
    /// </summary>
    public sealed partial class TargetJobWindow
    {
        readonly Button _sheetButton = new() { Content = L.T("Notfallbla_tt …"), IsVisible = false };
        readonly Button _enterPassword = new() { Content = L.T("Kennwort _eingeben …"), IsVisible = false };

        /// <summary>Nur für Tests: die Knöpfe der Verschlüsselung.</summary>
        internal (Button Sheet, Button EnterPassword) BackupParts => (_sheetButton, _enterPassword);

        void WireBackup()
        {
            ToolTip.SetTip(_sheetButton, L.T("Erzeugt das Notfallblatt des gewählten Jobs (Kennwort und Befehle zum Zurückholen ohne ai.TRI); danach speichern und bestätigen."));
            ToolTip.SetTip(_enterPassword, L.T("Das Kennwort vom Notfallblatt eingeben – es wird gegen die Sicherung am Ziel geprüft und dann auf diesem Rechner abgelegt."));
            _sheetButton.Click += async (_, _) => await SheetAsync();
            _enterPassword.Click += async (_, _) => await EnterPasswordAsync();
        }

        /// <summary>Zustand des abgelegten Kennworts eines Jobs mit verschlüsselten Zielen (im Hintergrund gelesen); sonst oder bei Lesefehler null.</summary>
        SecretState? SecretOf(TargetJob j)
        {
            if (_host.Backup is not { } backup || j is not BackupJobDefinition { HasEncrypted: true }) return null;
            try { return backup.ReadSecretAsync(j.Id).GetAwaiter().GetResult().State; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }

        void UpdateBackupButtons(bool one, bool dry)
        {
            bool on = _texts.IsBackup && _host.Backup != null;
            TargetJobRow? r = Selected;
            _sheetButton.IsVisible = on;
            _sheetButton.IsEnabled = on && one && !dry && r is { Busy: false, Job: BackupJobDefinition { HasEncrypted: true }, Secret: SecretState.Ok };
            _enterPassword.IsVisible = on && r?.Secret is SecretState.Missing or SecretState.Unreadable;
            _enterPassword.IsEnabled = _enterPassword.IsVisible && !dry && r?.Busy != true;
        }

        /// <summary>„Notfallblatt …“: der gespeicherte Job (frisch gelesen), Blatt erzeugen, speichern, bestätigen.</summary>
        async Task SheetAsync()
        {
            if (Selected is not { } r || _host.Backup is not { } backup || _starting) return;
            TargetJob? job = await ReadAsync(r.Job.Name);
            if (job is not BackupJobDefinition b || _closed) return;
            _starting = true;
            UpdateButtons();
            try
            {
                if (await new EmergencySheetDialog(backup, _host, b.Id, null).ShowDialog<bool>(this))
                    ShowStatus(L.F("Notfallblatt von „{0}“ bestätigt.", b.Name), false);
            }
            finally
            {
                _starting = false;
                UpdateButtons();
            }
            await ReloadAsync();
        }

        /// <summary>„Kennwort eingeben …“: geprüft gegen die Sicherung, dann abgelegt.</summary>
        async Task EnterPasswordAsync()
        {
            if (Selected is not { } r || _host.Backup is not { } backup || _starting) return;
            TargetJob? job = await ReadAsync(r.Job.Name);
            if (job is not BackupJobDefinition b || _closed) return;
            _starting = true;
            UpdateButtons();
            try
            {
                var entry = new PasswordEntryDialog(backup, b);
                if (await entry.ShowDialog<bool>(this))
                {
                    ShowStatus(L.F("Das Kennwort von „{0}“ ist geprüft und gespeichert.", b.Name), false);
                    // ein früheres Kennwort: das bestätigte Blatt gehört zu einem anderen – das Blatt zum abgelegten Kennwort jetzt erzeugen
                    if (entry.NeedsSheet) await new EmergencySheetDialog(backup, _host, b.Id, null).ShowDialog<bool>(this);
                }
            }
            finally
            {
                _starting = false;
                UpdateButtons();
            }
            await ReloadAsync();
        }
    }
}
