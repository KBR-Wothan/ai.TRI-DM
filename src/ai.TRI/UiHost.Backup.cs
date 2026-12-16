using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Resilienz;
using Aitri.Views;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Aitri
{
    public sealed partial class UiHost
    {
        /// <summary>
        /// Die Verschlüsselung für das Fenster „Daten sichern“ (Spec 4.5–4.8) über den Sicherungskern: restic (<see cref="ResticRepo"/>),
        /// Notfallblatt (<see cref="EmergencySheet"/>), Kennwortwechsel (<see cref="PasswordChange"/>) und das Kennwort je Job
        /// (<see cref="IJobSecrets"/>). Jeder Aufruf läuft im Hintergrund; Abbruch über das Token setzt <see cref="Progress.Cancel"/> (restic wird
        /// beendet). Das Kennwort steht in keiner Meldung und keinem Protokoll.
        /// </summary>
        [SupportedOSPlatform("windows")]
        internal sealed class BackupHost(UiHost? ui, JobStore jobs, IJobSecrets secrets) : IBackupHost
        {
            /// <summary>Das Ziel im Kern (verschlüsselt), über die Umwandlung des Laufs (Netzpfade erkannt wie dort).</summary>
            static BackupTarget Target(JobTarget t)
            {
                var j = new BackupJobDefinition { Targets = [new JobTarget { Id = t.Id, Name = t.Name, Kind = t.Kind, Remote = t.Remote, Path = t.Path, Store = TargetStore.Encrypted }] };
                return TargetJobRunner.ToBackupJob(j).Targets[0];
            }

            /// <summary>Fortschritt des Kerns, der beim Abbruch des Tokens restic beendet.</summary>
            static Progress Watch(CancellationToken ct, out CancellationTokenRegistration reg)
            {
                var p = new Progress();
                reg = ct.Register(() => p.Cancel = true);
                return p;
            }

            static string Shown(JobTarget t) => TargetJob.DisplayName(t);

            public Task<RepoProbe> ProbeAsync(JobTarget t, CancellationToken ct) => Task.Run(() =>
            {
                Progress p = Watch(ct, out CancellationTokenRegistration reg);
                using (reg)
                {
                    RepoPlace place;
                    string message;
                    // rclone fehlt oder lässt sich nicht starten: nicht erreichbar, mit Grund
                    try { place = ResticRepo.Probe(Target(t), p, out message); }
                    catch (System.ComponentModel.Win32Exception e) { (place, message) = (RepoPlace.Unreachable, e.Message); }
                    ct.ThrowIfCancellationRequested();
                    return new RepoProbe((TargetFolderState)(int)place, message ?? "", []);
                }
            }, ct);

            public Task<RepoConnect> ConnectAsync(JobTarget t, string password, CancellationToken ct) => Task.Run(() =>
            {
                Progress p = Watch(ct, out CancellationTokenRegistration reg);
                using (reg)
                {
                    BackupTarget bt = Target(t);
                    try
                    {
                        string id = ResticRepo.Open(bt, password, p);
                        List<string> tags = ResticRepo.Tags(bt, password, p);
                        return new RepoConnect(null, id, tags);
                    }
                    catch (ResticException e) when (e.Problem != ResticProblem.Cancelled) { return new RepoConnect(e.Message, "", []); }
                    catch (ResticException) { throw new OperationCanceledException(ct); }
                }
            }, ct);

            public Task<PasswordEntryCheck> CheckPasswordAsync(BackupJobDefinition job, string password, CancellationToken ct) => Task.Run(() =>
            {
                Progress p = Watch(ct, out CancellationTokenRegistration reg);
                using (reg)
                {
                    BackupJob core = TargetJobRunner.ToBackupJob(job);
                    bool bound = false, opened = false;
                    var wrong = new List<string>();
                    var errors = new List<string>();
                    var hits = new List<OldKeyHit>();
                    foreach (JobTarget t in job.Targets.Where(x => x.Store == TargetStore.Encrypted))
                    {
                        RepoBinding? binding;
                        try { binding = ResticRepo.ReadBinding(core.Id, t.Id); }
                        catch (Exception e) when (e is BindingDamagedException or IOException or UnauthorizedAccessException)
                        {
                            errors.Add(L.F("Ziel „{0}“: {1}", Shown(t), e.Message));
                            continue;
                        }
                        if (binding == null) continue;
                        bound = true;
                        BackupTarget bt = core.Targets.First(x => string.Equals(x.Id, t.Id, StringComparison.OrdinalIgnoreCase));
                        try
                        {
                            string id = ResticRepo.Open(bt, password, p);
                            if (!string.Equals(id, binding.RepoId, StringComparison.OrdinalIgnoreCase))
                            {
                                errors.Add(L.F("Ziel „{0}“: dort liegt nicht die gemerkte Sicherung.", Shown(t)));
                                continue;
                            }
                            opened = true;
                            string key = ResticRepo.CurrentKey(bt, password, p);
                            if (OldKeys(core.Id, t.Id).Any(k => SameKey(k, key))) hits.Add(new OldKeyHit(t.Id, Shown(t), key));
                        }
                        catch (ResticException e)
                        {
                            if (e.Problem == ResticProblem.Cancelled) throw new OperationCanceledException(ct);
                            if (e.Problem == ResticProblem.WrongPassword) wrong.Add("„" + Shown(t) + "“");
                            else errors.Add(L.F("Ziel „{0}“: {1}", Shown(t), e.Message));
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                        {
                            errors.Add(L.F("Ziel „{0}“: {1}", Shown(t), e.Message));
                        }
                    }
                    if (!bound) return new PasswordEntryCheck(errors.Count > 0, errors.Count == 0 ? null : string.Join(" ", errors), []);
                    if (wrong.Count > 0)
                        return new PasswordEntryCheck(true, L.F("Das Kennwort öffnet die Sicherung am Ziel {0} nicht. Bitte das Kennwort vom neuesten Notfallblatt eingeben.",
                            string.Join(", ", wrong)), []);
                    if (!opened) return new PasswordEntryCheck(true, L.F("Das Kennwort ließ sich nicht prüfen: {0}", string.Join(" ", errors)), []);
                    return new PasswordEntryCheck(true, null, hits);
                }
            }, ct);

            static string OldKeyPath(string jobId, string targetId) => Path.Combine(BackupPaths.TargetStatePath(jobId, targetId), ResticRunner.OldKeyFile);

            /// <summary>Die vermerkten alten Schlüssel eines Ziels (Format wie im Kern: eine Kennung je Zeile); fehlt die Datei: keine.</summary>
            static List<string> OldKeys(string jobId, string targetId)
            {
                string text;
                try { text = File.ReadAllText(OldKeyPath(jobId, targetId), Encoding.UTF8); }
                catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return []; }
                return text.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            }

            // Kennungen voll oder als Anfang (restic nimmt beides)
            static bool SameKey(string a, string b) =>
                a.Length > 0 && b.Length > 0 && (a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase));

            public Task KeepKeysAsync(Guid jobId, IReadOnlyList<OldKeyHit> keys) => Task.Run(() =>
            {
                string id = jobId.ToString(@"N");
                // erst der neue Kennwortstand (Ziele unbestätigt), dann der Vermerk: so gilt nie ein Blatt mit dem anderen Kennwort als bestätigt
                jobs.Update(jobId, j =>
                {
                    if (j is not BackupJobDefinition b) return false;
                    b.SecretStamp = BackupJobDefinition.NewSecretStamp();
                    return true;
                });
                foreach (IGrouping<string, OldKeyHit> g in keys.GroupBy(k => k.TargetId, StringComparer.OrdinalIgnoreCase))
                {
                    string file = OldKeyPath(id, g.Key);
                    List<string> left = OldKeys(id, g.Key).Where(k => !g.Any(h => SameKey(h.KeyId, k))).ToList();
                    if (left.Count == 0)
                    {
                        File.Delete(file);
                        continue;
                    }
                    string tmp = file + @"." + Guid.NewGuid().ToString(@"N") + @".tmp";
                    try
                    {
                        File.WriteAllText(tmp, string.Join("\n", left) + "\n", new UTF8Encoding(false));
                        File.Move(tmp, file, true);
                    }
                    catch (Exception)
                    {
                        try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Rest bleibt liegen */ }
                        throw;
                    }
                }
            });

            public Task<string> SheetHtmlAsync(BackupJobDefinition job, string password, CancellationToken ct) => Task.Run(() =>
            {
                List<Account>? accounts;
                try { accounts = AccountStore.Load(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { accounts = null; }
                return EmergencySheet.Html(job, password, accounts, DateTime.Now);
            }, ct);

            public Task SaveSheetAsync(string path, string html) => Task.Run(() => EmergencySheet.Save(path, html));

            public Task<JobSecret> ReadSecretAsync(Guid jobId) => Task.Run(() => secrets.Read(jobId));

            public Task WriteSecretAsync(Guid jobId, string password) => Task.Run(() => secrets.Write(jobId, password));

            public Task DeleteSecretAsync(Guid jobId) => Task.Run(() => secrets.Delete(jobId));

            public Task<string?> PasswordChangeBlockerAsync(BackupJobDefinition job) =>
                Task.Run(() => PasswordChange.Blocker(ui?._rt.Services.Host?.IsBusy(job.Name) == true, BackupRunLock.TryAcquire));

            public Task<string> ChangePasswordAsync(Guid jobId, string newPassword, IProgress<string> progress, CancellationToken ct) => Task.Run(() =>
            {
                Progress p = Watch(ct, out CancellationTokenRegistration reg);
                string last = "";
                // der Kern schreibt seinen Fortschritt in Progress.Text: regelmäßig weitergeben
                using var timer = new Timer(_ =>
                {
                    string now = p.Text ?? "";
                    if (now.Length == 0 || now == last) return;
                    last = now;
                    progress.Report(now);
                }, null, 250, 250);
                using (reg)
                {
                    Exception? stored = null;
                    try { PasswordChange.Run(jobs, secrets, jobId, newPassword, p); }
                    catch (PasswordStoredException e) { stored = e; }
                    // ab hier gilt das neue Kennwort: ein Lesefehler danach darf das nicht in „nichts geändert“ verwandeln
                    IReadOnlyList<string>? pending = null;
                    try
                    {
                        if (jobs.All().OfType<BackupJobDefinition>().FirstOrDefault(j => j.Id == jobId) is { } job) pending = PasswordChange.PendingTargets(jobId, job);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Warn(@"Kennwort ändern: Stand danach nicht lesbar: " + e.Message); }
                    return PasswordChange.DoneText(pending, stored);
                }
            });

            public async Task<string?> PickSavePathAsync(Window owner, string suggestedName)
            {
                var html = new FilePickerFileType(L.T("Webseite (HTML)")) { Patterns = [@"*.html"], MimeTypes = [@"text/html"] };
                IStorageFile? file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = L.T("Notfallblatt speichern"), SuggestedFileName = suggestedName, DefaultExtension = @"html", FileTypeChoices = [html],
                    ShowOverwritePrompt = true,
                });
                if (file == null) return null;
                using (file)
                {
                    string? path = file.TryGetLocalPath();
                    if (path == null) ui?.Notify(L.T("Nur Dateien mit einem lokalen Pfad lassen sich verwenden."), true);
                    return path;
                }
            }

            public Task<string?> SameRepositoryAsync(BackupJobDefinition job, JobTarget before, JobTarget after, CancellationToken ct) => Task.Run(() =>
            {
                RepoBinding? binding;
                try { binding = ResticRepo.ReadBinding(job.Id.ToString(@"N"), before.Id); }
                catch (BindingDamagedException e) { return e.Message; }
                // noch keine Sicherung am bisherigen Ort: am neuen Ort richtet sie der erste Lauf von Hand ein
                if (binding == null) return null;
                JobSecret secret = secrets.Read(job.Id);
                if (secret.State != SecretState.Ok || string.IsNullOrEmpty(secret.Value))
                    return secret.State == SecretState.Unreadable ? ResticRunner.PasswordUnreadableText : ResticRunner.PasswordMissingText;
                Progress p = Watch(ct, out CancellationTokenRegistration reg);
                using (reg)
                {
                    try
                    {
                        string id = ResticRepo.Open(Target(after), secret.Value, p);
                        return string.Equals(id, binding.RepoId, StringComparison.OrdinalIgnoreCase)
                            ? null
                            : L.T("Am neuen Ort liegt nicht dieselbe verschlüsselte Sicherung. Den Ort nur ändern, wenn die Sicherung dorthin umgezogen ist – sonst ein neues Ziel anlegen.");
                    }
                    catch (ResticException e)
                    {
                        if (e.Problem == ResticProblem.Cancelled) throw new OperationCanceledException(ct);
                        return L.F("Am neuen Ort lässt sich die Sicherung nicht öffnen: {0}", e.Message);
                    }
                }
            }, ct);

            public Task BindAsync(Guid jobId, string targetId, string repoId, string? tag) => Task.Run(() =>
            {
                string id = jobId.ToString(@"N");
                ResticRepo.WriteBinding(id, targetId, new RepoBinding
                {
                    RepoId = repoId,
                    Tag = string.IsNullOrWhiteSpace(tag) ? ResticRepo.DefaultTag(new BackupJob { Id = id }) : tag,
                });
            });
        }
    }
}
