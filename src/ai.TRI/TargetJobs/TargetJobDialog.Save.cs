using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace Aitri.Views
{
    /// <summary>Job-Dialog: Eingaben übernehmen und speichern (im Hintergrund, mit Kennwortstand und Bestätigungen aus dem gespeicherten Job).</summary>
    public sealed partial class TargetJobDialog
    {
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

        /// <summary>
        /// Speichern (Spec 4.5–4.8): Pflichtangaben; ein verschlüsseltes Ziel an neuem Ort nur, wenn dort dieselbe Sicherung liegt; Kennwortstand und
        /// Bestätigungen aus dem gespeicherten Job; Ziele prüfen. Dann ein neues Kennwort ablegen – vor dem Job, damit nie ein Kennwortstand ohne
        /// Kennwort gespeichert ist (scheitert danach der Job, wird es wieder entfernt) –, den Job schreiben, verbundene Sicherungen merken und
        /// bei einem neuen Kennwort, einem neuen oder umgezogenen verschlüsselten Ziel das Notfallblatt zeigen.
        /// </summary>
        async Task SaveAsync()
        {
            if (_saving || _working) return;
            string? problem = Take() ?? _draft.Problem();
            if (problem != null)
            {
                ShowError(problem);
                return;
            }
            _saving = true;
            _save.IsEnabled = false;
            UpdateSecretButtons();
            string? password = null;
            try
            {
                TargetJob j = _draft;
                JobStore store = _host.Jobs;
                string? oldName = _oldName;
                IBackupHost? backup = _host.Backup;
                // ein neues Kennwort gilt nur, solange ein verschlüsseltes Ziel es braucht
                password = j is BackupJobDefinition { HasEncrypted: true } ? _pendingPassword : null;
                bool newSecret = password != null && backup != null;
                if (!newSecret && _pendingPassword != null && j is BackupJobDefinition unused) unused.SecretStamp = "";   // gewählt, aber nicht mehr gebraucht
                if (!await SameRepositoriesAsync(j)) return;
                string? error = await Task.Run(() =>
                {
                    try { KeepStored(oldName == null ? null : store.Get(oldName), oldName, j, newSecret); }
                    catch (Exception x) when (x is IOException or UnauthorizedAccessException or InvalidOperationException) { return x.Message; }
                    string? e = store.Validate(j, oldName);
                    if (e != null) return e;
                    IReadOnlyList<string> found = _host.Check(j);
                    return found.Count > 0 ? string.Join(Environment.NewLine, found) : null;
                });
                if (error != null)
                {
                    ShowError(error);
                    return;
                }
                if (newSecret)
                {
                    try { await backup!.WriteSecretAsync(j.Id, password!); }
                    catch (Exception x) when (x is IOException or UnauthorizedAccessException)
                    {
                        ShowError(L.F("Das Kennwort ließ sich nicht ablegen – nichts gespeichert: {0}", x.Message));
                        return;
                    }
                }
                error = await Task.Run(() =>
                {
                    try
                    {
                        // noch einmal unter der Sperre der Jobs: was inzwischen gespeichert wurde (Kennwortwechsel, Bestätigung), bleibt (Review T9 M2)
                        store.Save(j, oldName, stored => KeepStored(stored, oldName, j, newSecret));
                        return null;
                    }
                    catch (Exception x) when (x is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
                    {
                        return x.Message;
                    }
                });
                if (error != null)
                {
                    if (newSecret)
                    {
                        try { await backup!.DeleteSecretAsync(j.Id); }
                        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { AppLog.Warn(@"Job-Dialog: Kennwort nach gescheitertem Speichern nicht entfernt: " + x.Message); }
                    }
                    ShowError(error);
                    return;
                }
                _pendingPassword = null;
                var effects = new List<string>(TargetJobTexts.Effects(_original, j));
                if (backup != null) effects.AddRange(await BindConnectedAsync(backup, j));
                SavedEffects = effects;
                if (backup != null && j is BackupJobDefinition b && b.HasEncrypted
                    && (newSecret || b.Targets.Any(t => t.Store == TargetStore.Encrypted && !b.IsConfirmed(t) && (!Stored(t) || Moved(t) || WasConfirmed(b, t)))))
                    await new EmergencySheetDialog(backup, _host, j.Id, newSecret ? password : null).ShowDialog<bool>(this);
                Close(j);
            }
            finally
            {
                password = null;
                _saving = false;
                _save.IsEnabled = !_working;
                UpdateSecretButtons();
            }
        }

        /// <summary>War das Ziel im gespeicherten Stand bestätigt (und ist es jetzt nicht mehr, z. B. weil eine Quelle auf einer Netzfreigabe die
        /// Befehle des Blatts ändert – dann gleich das Blatt anbieten, Review 0.8.1 I-1)?</summary>
        /// Nur bei gleichem Kennwortstand: einen Kennwortwechsel anderswo führt dessen eigener Weg zum Blatt.
        bool WasConfirmed(BackupJobDefinition saved, JobTarget t) => _original is BackupJobDefinition o
            && string.Equals(o.SecretStamp, saved.SecretStamp, StringComparison.Ordinal)
            && o.Targets.FirstOrDefault(x => string.Equals(x.Id, t.Id, StringComparison.OrdinalIgnoreCase) && x.Store == t.Store) is { } ot && o.IsConfirmed(ot);

        /// <summary>Ort oder Konto eines gespeicherten verschlüsselten Ziels geändert?</summary>
        bool Moved(JobTarget t)
        {
            JobTarget? o = _original?.Targets.FirstOrDefault(x => string.Equals(x.Id, t.Id, StringComparison.OrdinalIgnoreCase) && x.Store == t.Store);
            return o != null && (o.Kind != t.Kind || !string.Equals(o.Remote, t.Remote, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(o.Path, t.Path, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Jedes gespeicherte verschlüsselte Ziel an neuem Ort: liegt dort dieselbe Sicherung (Spec 4.2)? Im Hintergrund, abbrechbar; false = nicht
        /// speichern (Grund im Dialog).
        /// </summary>
        async Task<bool> SameRepositoriesAsync(TargetJob j)
        {
            if (_original is not BackupJobDefinition before || j is not BackupJobDefinition) return true;
            List<JobTarget> moved = j.Targets.Where(t => t.Store == TargetStore.Encrypted && Moved(t)).ToList();
            if (moved.Count == 0) return true;
            // ohne Kennwortspeicher lässt sich nicht prüfen, ob am neuen Ort dieselbe Sicherung liegt: nicht ungeprüft verlegen (Review T10 M7)
            if (_host.Backup is not { } backup)
            {
                ShowError(NoSecretStoreText);
                return false;
            }
            foreach (JobTarget t in moved)
            {
                JobTarget old = before.Targets.First(x => string.Equals(x.Id, t.Id, StringComparison.OrdinalIgnoreCase));
                if (BeginWork() is not { } cts) return false;
                string? why;
                try { why = await backup.SameRepositoryAsync(before, old, t, cts.Token).WaitAsync(cts.Token); }
                catch (OperationCanceledException) { why = L.T("Prüfung abgebrochen – nichts gespeichert."); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception) { why = e.Message; }
                finally { EndWork(cts); }
                if (why == null) continue;
                ShowError(L.F("Ziel „{0}“: {1}", TargetJob.DisplayName(t), why));
                return false;
            }
            return true;
        }

        /// <summary>Verbundene vorhandene Sicherungen für die gespeicherten Ziele merken; Rückgabe: Hinweise, wo das nicht ging.</summary>
        async Task<IReadOnlyList<string>> BindConnectedAsync(IBackupHost backup, TargetJob j)
        {
            var notes = new List<string>();
            foreach ((string id, (string repo, string? tag)) in _connects.ToList())
            {
                JobTarget? t = j.Targets.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase) && x.Store == TargetStore.Encrypted);
                if (t == null) continue;
                try { await backup.BindAsync(j.Id, t.Id, repo, tag); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    notes.Add(L.F("Die verbundene Sicherung am Ziel „{0}“ ließ sich nicht merken: {1}", TargetJob.DisplayName(t), e.Message));
                }
            }
            _connects.Clear();
            return notes;
        }

        /// <summary>
        /// Was der Dialog nicht bearbeitet, kommt aus dem gespeicherten Job (frisch gelesen): Kennwortstand und Bestätigung je Ziel (Id) – ein
        /// Kennwortwechsel oder eine Bestätigung, während der Dialog offen war, bleibt; nie wird ein alter Stand zurückgeschrieben. Ausnahme: ein
        /// im Dialog neu gewähltes Kennwort (<paramref name="newSecret"/>) bringt seinen eigenen Kennwortstand mit – hat der gespeicherte Job
        /// inzwischen selbst einen, ist das ein Widerspruch (<see cref="InvalidOperationException"/>, nichts gespeichert). Hat ein gespeichertes
        /// Ziel eine andere Ablage als das im Entwurf mit derselben Id, bekommt der Entwurf eine neue Id (keine Bindung der alten Ablage wird
        /// weiterbenutzt). Im Hintergrund.
        /// </summary>
        static void KeepStored(JobDefinition? found, string? oldName, TargetJob draft, bool newSecret)
        {
            if (oldName == null) return;
            // den Job gibt es unter dem Namen nicht mehr (gelöscht, anderswo umbenannt) oder dort liegt ein anderer: nichts speichern – der Entwurf
            // trüge sonst einen alten Kennwortstand und alte Bestätigungen (Review T9 M3)
            if (found is not TargetJob stored || stored.Id != draft.Id)
                throw new InvalidOperationException(L.F("Den Job „{0}“ gibt es so nicht mehr (gelöscht oder anderswo umbenannt). Bitte den Dialog schließen und den Job neu öffnen – nichts gespeichert.", oldName));
            if (stored is BackupJobDefinition sb && draft is BackupJobDefinition db)
            {
                if (!newSecret) db.SecretStamp = sb.SecretStamp;
                else if (sb.SecretStamp.Length > 0)
                    throw new InvalidOperationException(L.T("Der Job hat inzwischen anderswo ein Kennwort bekommen. Bitte den Dialog schließen und den Job neu öffnen – nichts gespeichert."));
            }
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
    }
}
