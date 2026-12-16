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
    }
}
