using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace Aitri.Views
{
    /// <summary>
    /// Job-Dialog „sichern“: verschlüsselte Ziele (Spec 4.5–4.8). Ein neues verschlüsseltes Ziel wird erst im Hintergrund geprüft
    /// (<see cref="IBackupHost.ProbeAsync"/>, abbrechbar, der Dialog sperrt dabei seine Knöpfe): leer → ggf. neues Kennwort; verschlüsselte
    /// Sicherung → verbinden; alles andere abgelehnt. Ein neues Kennwort lebt bis „Speichern“ nur im Dialog. „Kennwort ändern …“ und
    /// „Notfallblatt neu erzeugen …“ gelten für den gespeicherten Job (ohne ungespeicherte Änderungen bzw. ohne Blocker); danach kommen
    /// Kennwortstand und Bestätigungen frisch aus dem gespeicherten Job.
    /// </summary>
    public sealed partial class TargetJobDialog
    {
        readonly Button _changePassword = new() { Content = L.T("Kenn_wort ändern …") };
        readonly Button _sheet = new() { Content = L.T("Notfallb_latt neu erzeugen …") };
        readonly TextBlock _passwordHint = Hint("");
        readonly Button _probeCancel = new() { Content = L.T("Prüf_ung abbrechen"), IsVisible = false };
        // neues Kennwort des Jobs (erstes verschlüsseltes Ziel): nur im Speicher, bis „Speichern“ es ablegt
        string? _pendingPassword;
        // verbundene vorhandene Sicherungen je Ziel-Id: Kennung und Marke, gemerkt erst beim Speichern
        readonly Dictionary<string, (string RepoId, string? Tag)> _connects = new(StringComparer.OrdinalIgnoreCase);
        CancellationTokenSource? _work;
        bool _working;
        string? _blocker;
        bool _blockerKnown;
        string _baseline = "";

        static readonly JsonSerializerOptions SnapshotJson = new() { IncludeFields = true };

        /// <summary>Nur für Tests: läuft gerade eine Prüfung (Probe, Verbinden, Ort)?</summary>
        internal bool Working => _working;

        /// <summary>Nur für Tests: Knöpfe und Hinweis der Verschlüsselung.</summary>
        internal (Button ChangePassword, Button Sheet, TextBlock PasswordHint, Button ProbeCancel) Encryption
            => (_changePassword, _sheet, _passwordHint, _probeCancel);

        Control EncryptionRow()
        {
            bool on = _texts.IsBackup && _host.Backup != null;
            var s = new StackPanel { Spacing = 4, IsVisible = on };
            s.Children.Add(Buttons(_changePassword, _sheet));
            s.Children.Add(_passwordHint);
            ToolTip.SetShowOnDisabled(_changePassword, true);
            ToolTip.SetTip(_sheet, L.T("Erzeugt das Notfallblatt des gespeicherten Jobs neu (z. B. nach einem neuen Namen); eine Bestätigung bleibt, wie sie ist."));
            ToolTip.SetTip(_probeCancel, L.T("Bricht die Prüfung des Zielorts ab; es wird kein Ziel hinzugefügt."));
            _changePassword.Click += async (_, _) => await ChangePasswordAsync();
            _sheet.Click += async (_, _) => await RegenerateSheetAsync();
            _probeCancel.Click += (_, _) => _work?.Cancel();
            return s;
        }

        /// <summary>Beginnt eine Prüfung im Hintergrund: Knöpfe gesperrt, „Prüfung abbrechen“ sichtbar. Null = es läuft schon eine.</summary>
        CancellationTokenSource? BeginWork()
        {
            if (_working) return null;
            _work = new CancellationTokenSource();
            SetWorking(true);
            return _work;
        }

        void EndWork(CancellationTokenSource cts)
        {
            if (ReferenceEquals(_work, cts)) _work = null;
            cts.Dispose();
            SetWorking(false);
        }

        void SetWorking(bool on)
        {
            _working = on;
            _probeCancel.IsVisible = on;
            _save.IsEnabled = !on && !_saving;
            _addFolder.IsEnabled = _removeTarget.IsEnabled = !on;
            _addCloud.IsEnabled = !on && _accounts.Count > 0;
            UpdateTargetButtons();
            UpdateSecretButtons();
        }

        /// <summary>
        /// Ein verschlüsseltes Ziel hinzufügen bzw. (bei <paramref name="replace"/>) ein eben hinzugefügtes an einen neuen Ort legen: Kennwort des
        /// Jobs bereitstellen, den Ort prüfen, dann neues Kennwort, verbinden oder ablehnen (Spec 4.8).
        /// </summary>
        async Task AddEncryptedAsync(JobTarget t, int? replace)
        {
            if (_draft is not BackupJobDefinition job) return;
            if (_host.Backup is not { } backup)
            {
                // nie still nichts tun (Review T10 M7): der Grund steht da
                ShowError(NoSecretStoreText);
                return;
            }
            if (BeginWork() is not { } cts) return;
            CancellationToken ct = cts.Token;
            string? password = _pendingPassword;
            ShowError(null);
            try
            {
                // das Kennwort des Jobs: im Dialog neu gewählt, sonst das abgelegte (der gespeicherte Job hat einen Kennwortstand)
                if (password == null && job.SecretStamp.Length > 0)
                {
                    JobSecret s = await backup.ReadSecretAsync(job.Id).WaitAsync(ct);
                    if (s.State != SecretState.Ok || string.IsNullOrEmpty(s.Value))
                    {
                        ShowError(L.T("Das Kennwort des Jobs fehlt auf diesem Rechner oder ist nicht lesbar. Erst im Fenster „Daten sichern“ mit „Kennwort eingeben …“ das Kennwort vom Notfallblatt eingeben."));
                        return;
                    }
                    password = s.Value;
                }
                if (_pendingPassword != null && job.SecretStamp.Length == 0) job.SecretStamp = BackupJobDefinition.NewSecretStamp();
                RepoProbe probe = await backup.ProbeAsync(t, ct).WaitAsync(ct);
                switch (probe.State)
                {
                    case TargetFolderState.Empty:
                        if (password == null)
                        {
                            var d = new EncryptedTargetDialog();
                            await d.ShowDialog(this);
                            if (d.Result is not { } r) return;
                            SetPending(job, r.Password);
                        }
                        _connects.Remove(t.Id);
                        break;
                    case TargetFolderState.Repository:
                        {
                            var d = new EncryptedTargetDialog(backup, t, password);
                            await d.ShowDialog(this);
                            if (d.Result is not { RepoId: { } repo } r) return;
                            if (password == null) SetPending(job, r.Password);
                            _connects[t.Id] = (repo, r.Tag);
                            break;
                        }
                    case TargetFolderState.Foreign:
                        ShowError((probe.Message + " " + L.T("Bitte einen neuen, leeren Ordner wählen.")).Trim());
                        return;
                    default:
                        ShowError(L.F("Der Zielort ist nicht erreichbar: {0}", probe.Message));
                        return;
                }
                if (replace is int i && i < _draft.Targets.Count)
                {
                    _draft.Targets[i] = t;
                    ShowLists();
                    _targets.SelectedIndex = i;
                    ShowError(null);
                }
                else AddTarget(t);
            }
            catch (OperationCanceledException)
            {
                if (IsVisible) ShowError(L.T("Prüfung abgebrochen – kein Ziel hinzugefügt."));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                ShowError(e.Message);
            }
            finally
            {
                password = null;
                EndWork(cts);
            }
        }

        /// <summary>Ohne geschützten Ort für das Kennwort (keine <see cref="IBackupHost"/>) gibt es keine verschlüsselten Ziele.</summary>
        static string NoSecretStoreText => L.T("Verschlüsselte Ziele gehen hier nicht: Es gibt keinen geschützten Ort für das Kennwort.");

        /// <summary>Neues Kennwort des Jobs (noch nicht abgelegt) mit neuem Kennwortstand.</summary>
        void SetPending(BackupJobDefinition job, string password)
        {
            _pendingPassword = password;
            job.SecretStamp = BackupJobDefinition.NewSecretStamp();
        }

        /// <summary>Der gespeicherte Job hat ein Kennwort (Kennwortstand) und verschlüsselte Ziele.</summary>
        bool StoredWithPassword => _original is BackupJobDefinition { SecretStamp.Length: > 0, HasEncrypted: true };

        /// <summary>Ungespeicherte Änderungen (Kennwortstand und Bestätigungen zählen nicht – sie kommen beim Speichern aus dem gespeicherten Job)?</summary>
        bool Dirty()
        {
            Take();
            return _pendingPassword != null || !string.Equals(Snapshot(_draft), _baseline, StringComparison.Ordinal);
        }

        static string Snapshot(TargetJob j)
        {
            TargetJob c = j.CloneJob();
            if (c is BackupJobDefinition b) b.SecretStamp = "";
            foreach (JobTarget t in c.Targets) t.Confirmed = "";
            return JsonSerializer.Serialize(c, c.GetType(), SnapshotJson);
        }

        /// <summary>„Kennwort ändern …“ nur für den gespeicherten Job ohne ungespeicherte Änderungen und ohne Blocker (Spec 4.7), mit Grund.</summary>
        void UpdateSecretButtons()
        {
            if (!_texts.IsBackup || _host.Backup == null || !_filled) return;
            string? why;
            if (!StoredWithPassword) why = L.T("Kennwort ändern und Notfallblatt gibt es, sobald der Job mit einem verschlüsselten Ziel gespeichert ist.");
            else if (_working || _saving) why = "";
            else if (Dirty()) why = L.T("Erst speichern: Kennwort ändern gilt für den gespeicherten Job.");
            else if (_blocker != null) why = _blocker;
            else why = _blockerKnown ? null : "";
            _changePassword.IsEnabled = why == null;
            _sheet.IsEnabled = StoredWithPassword && !_working && !_saving;
            _passwordHint.Text = why ?? "";
            ToolTip.SetTip(_changePassword, why is { Length: > 0 }
                ? why
                : L.T("Ändert das Kennwort an allen verschlüsselten Zielen dieses Jobs; danach ist das neue Notfallblatt zu speichern und zu bestätigen."));
        }

        /// <summary>Fragt, ob gerade etwas gegen einen Kennwortwechsel spricht (Job läuft, Sicherung läuft).</summary>
        async Task RefreshBlockerAsync()
        {
            if (_host.Backup is not { } backup || _original is not BackupJobDefinition o || !StoredWithPassword) return;
            try { _blocker = await backup.PasswordChangeBlockerAsync(o); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { _blocker = e.Message; }
            _blockerKnown = true;
            UpdateSecretButtons();
        }

        /// <summary>
        /// „Kennwort ändern …“: Blocker frisch prüfen, <see cref="PasswordChangeDialog"/> (speichert selbst), dann Kennwortstand und Bestätigungen
        /// aus dem gespeicherten Job übernehmen und zum neuen Notfallblatt führen – mit dem neuen Kennwort.
        /// </summary>
        async Task ChangePasswordAsync()
        {
            if (_host.Backup is not { } backup || _original is not BackupJobDefinition o || _working || _saving || Dirty()) return;
            await RefreshBlockerAsync();
            if (_blocker != null || !IsVisible) return;
            var d = new PasswordChangeDialog(backup, o);
            await d.ShowDialog(this);
            if (d.Result is not { } r) return;
            await RefreshStoredSecretsAsync();
            await new EmergencySheetDialog(backup, _host, o.Id, r.Password, r.Text).ShowDialog<bool>(this);
            await RefreshStoredSecretsAsync();
        }

        /// <summary>
        /// „Marke der Stände …“ (Jobs immer änderbar, Schlussprüfung B-M10): die Marken der verbundenen Sicherung lesen (im Hintergrund,
        /// abbrechbar), wählen lassen, dann gilt die neue Marke sofort für das gespeicherte Ziel (wie „Kennwort ändern …“): das Notfallblatt ist
        /// unbestätigt und wird gleich angeboten. Die übrigen Eingaben des Dialogs bleiben ungespeichert, wie sie sind.
        /// </summary>
        async Task ChooseTagAsync()
        {
            int i = _targets.SelectedIndex;
            if (_host.Backup is not { } backup || _original is not BackupJobDefinition o || _saving || i < 0 || i >= _draft.Targets.Count) return;
            JobTarget t = _draft.Targets[i];
            if (t.Store != TargetStore.Encrypted || !Stored(t) || Moved(t)) return;
            // wie beim Kennwortwechsel: nicht, während der Job oder eine Sicherung läuft – der Lauf schriebe sonst die Zahl der Stände der alten
            // Marke zurück (Review 0.8.1 M1)
            string? blocker;
            try { blocker = await backup.PasswordChangeBlockerAsync(o); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { blocker = e.Message; }
            if (blocker != null)
            {
                ShowError(L.F("Die Marke lässt sich gerade nicht ändern: {0}", blocker));
                return;
            }
            if (BeginWork() is not { } cts) return;
            ShowError(null);
            RepoTags tags;
            try { tags = await backup.TagsAsync(o, t, cts.Token).WaitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                if (IsVisible) ShowError(L.T("Prüfung abgebrochen – die Marke bleibt."));
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                ShowError(e.Message);
                return;
            }
            finally { EndWork(cts); }
            if (!IsVisible) return;
            string? chosen = await new TagChoiceDialog(TargetJob.DisplayName(t), tags).ShowDialog<string?>(this);
            if (chosen == null || chosen == tags.Current || !IsVisible) return;
            try { await backup.RetagAsync(o.Id, t.Id, chosen); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException
                or System.Text.Json.JsonException or NotSupportedException)
            {
                ShowError(L.F("Die Marke ließ sich nicht ändern: {0}", e.Message));
                await RefreshStoredSecretsAsync();
                return;
            }
            await RefreshStoredSecretsAsync();
            ShowError(L.F("Ziel „{0}“ setzt jetzt die Stände der Marke {1} fort. Bitte das Notfallblatt neu speichern und bestätigen.", TargetJob.DisplayName(t), chosen));
            await new EmergencySheetDialog(backup, _host, o.Id, null).ShowDialog<bool>(this);
            await RefreshStoredSecretsAsync();
        }

        /// <summary>„Notfallblatt neu erzeugen …“ für den gespeicherten Job (ändert keine Bestätigung; bestätigen geht im Blatt).</summary>
        async Task RegenerateSheetAsync()
        {
            if (_host.Backup is not { } backup || _original is not BackupJobDefinition o || _working || _saving) return;
            await new EmergencySheetDialog(backup, _host, o.Id, null).ShowDialog<bool>(this);
            await RefreshStoredSecretsAsync();
        }

        /// <summary>
        /// Kennwortstand und Bestätigungen je Ziel aus dem gespeicherten Job (frisch gelesen) in Entwurf und Ausgangsstand übernehmen – nach einem
        /// Kennwortwechsel oder einer Bestätigung, die der Dialog selbst angestoßen hat. Sonst bleibt der Entwurf, wie er ist.
        /// </summary>
        async Task RefreshStoredSecretsAsync()
        {
            if (_oldName == null) return;
            JobStore store = _host.Jobs;
            string name = _oldName;
            TargetJob? stored;
            try { stored = await Task.Run(() => store.Get(name) as TargetJob); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
            if (stored is not BackupJobDefinition s || s.Id != _draft.Id) return;
            foreach (TargetJob j in new[] { _draft, _original }.OfType<TargetJob>())
            {
                if (j is BackupJobDefinition b) b.SecretStamp = s.SecretStamp;
                foreach (JobTarget t in j.Targets)
                    if (s.Targets.FirstOrDefault(x => string.Equals(x.Id, t.Id, StringComparison.OrdinalIgnoreCase) && x.Store == t.Store) is { } st)
                        t.Confirmed = st.Confirmed;
            }
            ShowLists();
            await RefreshBlockerAsync();
        }
    }
}
