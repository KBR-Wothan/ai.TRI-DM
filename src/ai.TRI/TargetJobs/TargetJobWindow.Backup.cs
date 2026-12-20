using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace Aitri.Views
{
    /// <summary>
    /// Fenster „Daten sichern“: Notfallblatt und Kennwort (Spec 4.5, 4.6, 4.12). „Notfallblatt …“ erzeugt das Blatt des gewählten Jobs neu (und
    /// lässt es bestätigen); „Kennwort eingeben …“ steht für jeden Job mit verschlüsselten Zielen bereit: Das Kennwort fehlt auf diesem Rechner,
    /// ist nicht lesbar (die Liste sagt es in einer roten Zeile) oder ist lesbar, öffnet die Sicherung aber nicht mehr (Lauf endet mit
    /// „Kennwort fehlt“, dessen Meldung auf diesen Knopf verweist; Schlussprüfung B-I1). „Wiederherstellen …“ öffnet <see cref="RestoreDialog"/> für den gewählten
    /// Job (Spec 4.9).
    /// </summary>
    public sealed partial class TargetJobWindow
    {
        readonly Button _sheetButton = new() { Content = L.T("Notfallbla_tt …"), IsVisible = false };
        readonly Button _enterPassword = new() { Content = L.T("Kennwort _eingeben …"), IsVisible = false };
        readonly Button _restoreButton = new() { Content = L.T("_Wiederherstellen …"), IsVisible = false };

        /// <summary>Nur für Tests: die Knöpfe der Verschlüsselung.</summary>
        internal (Button Sheet, Button EnterPassword, Button Restore) BackupParts => (_sheetButton, _enterPassword, _restoreButton);

        void WireBackup()
        {
            ToolTip.SetTip(_sheetButton, L.T("Erzeugt das Notfallblatt des gewählten Jobs (Kennwort und Befehle zum Zurückholen ohne ai.TRI); danach speichern und bestätigen."));
            ToolTip.SetTip(_enterPassword, L.T("Das Kennwort vom Notfallblatt eingeben – es wird gegen die Sicherung am Ziel geprüft und dann auf diesem Rechner abgelegt."));
            _sheetButton.Click += async (_, _) => await SheetAsync();
            _enterPassword.Click += async (_, _) => await EnterPasswordAsync();
            ToolTip.SetTip(_restoreButton, L.T("Einen Stand eines verschlüsselten Ziels des gewählten Jobs in einen neuen oder leeren Ordner holen."));
            _restoreButton.Click += async (_, _) => await RestoreAsync();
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
            // auch bei lesbarem Kennwort: ein falsches (Lauf endet mit „Kennwort fehlt“) lässt sich nur hier ersetzen (Schlussprüfung B-I1)
            _enterPassword.IsVisible = on;
            _enterPassword.IsEnabled = on && one && !dry && r is { Busy: false, Job: BackupJobDefinition { HasEncrypted: true } };
            // Wiederherstellen liest die Sicherung nur: auch während eines Laufs
            _restoreButton.IsVisible = on;
            _restoreButton.IsEnabled = on && one && !dry && r?.Job is BackupJobDefinition;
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

        /// <summary>
        /// „Wiederherstellen …“ (Spec 4.9): der gewählte Job (frisch gelesen) mit seinem ersten verschlüsselten Ziel vorgewählt; der Dialog startet
        /// einen Auftrag der Warteschlange.
        /// </summary>
        async Task RestoreAsync()
        {
            if (Selected is not { } r || _host.Backup == null || _starting) return;
            TargetJob? job = await ReadAsync(r.Job.Name);
            if (job is not BackupJobDefinition b || _closed) return;
            _starting = true;
            UpdateButtons();
            try
            {
                if (await new RestoreDialog(_host, b.Id).ShowDialog<bool>(this))
                    ShowStatus(L.F("Wiederherstellen aus „{0}“ gestartet – Fortschritt und Abbruch in der Warteschlange.", b.Name), false);
            }
            finally
            {
                _starting = false;
                UpdateButtons();
            }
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
                    ShowStatus(entry.Warning ?? L.F("Das Kennwort von „{0}“ ist geprüft und gespeichert.", b.Name), entry.Warning != null);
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
