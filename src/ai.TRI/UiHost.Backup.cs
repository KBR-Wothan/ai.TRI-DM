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
        /// <c>backup.restore</c> „Wiederherstellen …“ (Spec 4.9): <see cref="RestoreDialog"/> über alle Sicherungs-Jobs, vor dem Fenster „Daten
        /// sichern“, wenn es offen ist. Nur unter Windows und mit Jobs und Kennwortspeicher.
        /// </summary>
        public async Task OpenRestoreAsync()
        {
            if (!OperatingSystem.IsWindows())
            {
                Notify(L.T("Sichern gibt es bisher nur unter Windows."), error: true);
                return;
            }
            if (_rt.Services.Jobs is not { } jobs)
            {
                Notify(L.T("Jobs lassen sich hier nicht einrichten."), error: true);
                return;
            }
            var host = new TargetJobHost(this, jobs, TargetJobTexts.Backup, followRuns: false);
            if (host.Backup == null)
            {
                Notify(L.T("Verschlüsselte Ziele lassen sich hier nicht öffnen: Der Kennwortspeicher fehlt."), error: true);
                return;
            }
            Window owner = TargetJobWindowOf(TargetJobTexts.Backup) is { } w ? w : _window;
            await new RestoreDialog(host).ShowDialog<bool>(owner);
        }

        /// <summary>Für Tests: liefert den Pfad der ini statt des Dateidialogs (null = abgebrochen).</summary>
        internal Func<Task<string?>>? PickLegacyIni { get; set; }

        /// <summary>Für Tests: Ideenspeicher des ArchiveManagers statt <see cref="LegacyImport.DefaultIdeasDir"/>.</summary>
        internal string? LegacyIdeasDir { get; set; }

        /// <summary>
        /// <c>resilienz.importLegacy</c> (U6, Spec 4.14): Dateiwahl der <c>CSS ArchiveManager.ini</c>; ihre eigenen Abkürzungen kommen als Begriffe nach
        /// Einstellungen → Benennung, wenn die Langform dort noch fehlt (gespeichert wie in <see cref="CheckTermsAsync"/>), der Ideenspeicher
        /// des ArchiveManagers wird nach <c>Pruefen\Woerter</c> kopiert (vorhandene Dateien bleiben). Lesen und Kopieren im Hintergrund; die
        /// Originale bleiben unverändert, Wiederholen schadet nicht. Meldung mit den Anzahlen.
        /// </summary>
        public async Task ImportLegacyAsync()
        {
            if (!OperatingSystem.IsWindows())
            {
                Notify(L.T("Die Übernahme aus dem CSS ArchiveManager gibt es nur unter Windows."), error: true);
                return;
            }
            // ein zweiter Aufruf, solange der erste läuft: nicht noch einmal (Review T15 M3)
            if (_importingLegacy)
            {
                Notify(L.T("Die Übernahme aus dem CSS ArchiveManager läuft schon."));
                return;
            }
            _importingLegacy = true;
            try { await ImportLegacyCoreAsync(); }
            finally { _importingLegacy = false; }
        }

        bool _importingLegacy;

        /// <summary>Ablauf von <see cref="ImportLegacyAsync"/> (der Resilienz-Kern gilt nur unter Windows; Lambdas erben die Prüfung oben nicht).</summary>
        [SupportedOSPlatform("windows")]
        async Task ImportLegacyCoreAsync()
        {
            if (Resilienz.Settings.ReadOnly || !_rt.Store.Place.CanSave)
            {
                Notify(L.T("Hier lässt sich nichts übernehmen: Der Einstellungsort ist nicht beschreibbar."), error: true);
                return;
            }
            string? ini = PickLegacyIni != null ? await PickLegacyIni() : await PickLegacyIniAsync();
            if (ini == null) return;
            string ideasFrom = LegacyIdeasDir ?? LegacyImport.DefaultIdeasDir();
            string ideasTo = Path.Combine(ResilienzPaths.Check, @"Woerter");
            IReadOnlyList<KeyValuePair<string, string>> abbreviations;
            try { abbreviations = await Task.Run(() => LegacyImport.ReadAbbreviations(ini)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Notify(L.F("Die Einstellungen des CSS ArchiveManagers ließen sich nicht lesen: {0}", e.Message), error: true);
                return;
            }
            var naming = new NamingStore(_rt.Store);
            var (_, senders) = await LoadNamingAsync(naming);
            SenderList before = senders.Clone();
            int added = 0, existing = 0;
            foreach (KeyValuePair<string, string> a in abbreviations)
            {
                if (senders.Contains(a.Key))
                {
                    existing++;
                    continue;
                }
                try
                {
                    senders.Add(a.Key, a.Value, term: true);
                    added++;
                }
                catch (ArgumentException e) { AppLog.Warn(@"Übernahme ArchiveManager: Abkürzung ausgelassen: " + e.Message); }   // in Benennung nicht zulässig
            }
            if (added > 0)
            {
                SenderList edited = senders;
                _namingSaved = _rt.Saver.SaveAsync(NamingStore.FileName, () => naming.SaveSenders(edited, before));
                await _namingSaved;
            }

            // der Ideenspeicher erst nach der Benennung: scheitert die, läuft keine Kopie unbeobachtet weiter (Review T15 M2)
            (int copied, int kept) result;
            try { result = await Task.Run(() => LegacyImport.CopyIdeas(ideasFrom, ideasTo)); }
            catch (IdeasCopyException e)
            {
                // was bis dahin kopiert war, zählt mit (Review T15 M4)
                Notify(L.F("{0} Abkürzungen übernommen, {1} schon vorhanden; vom Ideenspeicher {2} Dateien übernommen, {3} schon vorhanden, dann scheiterte das Kopieren: {4}", added, existing, e.Copied, e.Kept, e.Message), error: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Notify(L.F("{0} Abkürzungen übernommen, {1} schon vorhanden; der Ideenspeicher ließ sich nicht kopieren: {2}", added, existing, e.Message), error: true);
                return;
            }
            Notify(L.F("{0} Abkürzungen übernommen, {1} schon vorhanden; {2} Dateien des Ideenspeichers übernommen, {3} schon vorhanden.",
                added, existing, result.copied, result.kept));
        }

        /// <summary>Dateidialog des Systems für die ini des ArchiveManagers; liefert ihren lokalen Pfad (sonst null, mit Hinweis).</summary>
        async Task<string?> PickLegacyIniAsync()
        {
            var ini = new FilePickerFileType(L.T("Einstellungen des CSS ArchiveManagers")) { Patterns = [@"*.ini"] };
            IStorageFile? file = (await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L.T("CSS ArchiveManager.ini wählen"), AllowMultiple = false, FileTypeFilter = [ini, FilePickerFileTypes.All],
            })).FirstOrDefault();
            if (file == null) return null;
            using (file)
            {
                string? path = file.TryGetLocalPath();
                if (path == null) Notify(L.T("Nur Dateien mit einem lokalen Pfad lassen sich verwenden."), true);
                return path;
            }
        }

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
                    return new RepoProbe((TargetFolderState)(int)place, message ?? "");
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
                    catch (ResticException e) when (e.Problem != ResticProblem.Cancelled) { return new RepoConnect(e.Message, "", [], e.Problem == ResticProblem.WrongPassword); }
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
                using var timer = new TextPump(() =>
                {
                    string now = p.Text ?? "";
                    if (now.Length == 0 || now == last) return;
                    last = now;
                    progress.Report(now);
                });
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

            // ---------- Wiederherstellen (Spec 4.9) ----------

            /// <summary>
            /// Job und Ziel, wie sie jetzt gespeichert sind (nie eine veraltete Kopie), im Kern; das Ziel muss verschlüsselt sein. Mit
            /// <paramref name="password"/>: dazu das abgelegte Kennwort – fehlt es oder ist es nicht lesbar, wird restic gar nicht erst gestartet.
            /// Was nicht passt: <see cref="InvalidOperationException"/> mit fertigem Text.
            /// </summary>
            (BackupJob Job, BackupTarget Target, string? Password) Stored(Guid jobId, string targetId, bool password)
            {
                BackupJobDefinition? job;
                try { job = jobs.All().OfType<BackupJobDefinition>().FirstOrDefault(j => j.Id == jobId); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException(L.F("Die Jobs ließen sich nicht lesen: {0}", e.Message), e);
                }
                if (job == null) throw new InvalidOperationException(L.T("Den Job gibt es nicht mehr."));
                JobTarget? t = job.Targets.FirstOrDefault(x => string.Equals(x.Id, targetId, StringComparison.OrdinalIgnoreCase));
                if (t == null) throw new InvalidOperationException(L.F("Das Ziel gibt es im Job „{0}“ nicht mehr.", job.Name));
                if (t.Store != TargetStore.Encrypted) throw new InvalidOperationException(RestoreDialog.UnencryptedHint);
                BackupJob core = TargetJobRunner.ToBackupJob(job);
                BackupTarget bt = core.Targets.First(x => string.Equals(x.Id, t.Id, StringComparison.OrdinalIgnoreCase));
                if (!password) return (core, bt, null);
                JobSecret secret;
                try { secret = secrets.Read(jobId); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException(L.F("Das Kennwort des Jobs ließ sich nicht lesen: {0}", e.Message), e);
                }
                if (secret.State != SecretState.Ok || string.IsNullOrEmpty(secret.Value))
                    throw new InvalidOperationException(secret.State == SecretState.Unreadable ? ResticRunner.PasswordUnreadableText : ResticRunner.PasswordMissingText);
                return (core, bt, secret.Value);
            }

            /// <summary>Fehler von restic als Text für den Nutzer; abgebrochen bleibt abgebrochen.</summary>
            internal static Exception Problem(ResticException e, CancellationToken ct)
            {
                if (e.Problem == ResticProblem.Cancelled) return new OperationCanceledException(ct);
                if (e.Problem == ResticProblem.WrongPassword)
                    return new InvalidOperationException(L.T("Das gespeicherte Kennwort öffnet die Sicherung am Ziel nicht. Im Fenster „Daten sichern“ mit „Kennwort eingeben …“ das Kennwort vom Notfallblatt eingeben."), e);
                if (e.Problem == ResticProblem.Locked)
                    return new InvalidOperationException(e.Message + " " + L.T("Bitte in einer Minute erneut versuchen."), e);
                return new InvalidOperationException(e.Message, e);
            }

            public Task<IReadOnlyList<SnapshotInfo>> SnapshotsAsync(BackupJobDefinition job, JobTarget t, CancellationToken ct) => Task.Run(() =>
            {
                (BackupJob core, BackupTarget bt, string? pw) = Stored(job.Id, t.Id, password: true);
                ct.ThrowIfCancellationRequested();
                Progress p = Watch(ct, out CancellationTokenRegistration reg);
                using (reg)
                {
                    try { return ResticRestore.Snapshots(core, bt, pw!, p); }
                    catch (ResticException e) { throw Problem(e, ct); }
                    catch (TargetException e) { throw new InvalidOperationException(e.Message, e); }
                }
            }, ct);

            public Task<string?> CheckDestinationAsync(BackupJobDefinition job, JobTarget t, string dir) => Task.Run(() =>
            {
                try
                {
                    (BackupJob core, BackupTarget bt, _) = Stored(job.Id, t.Id, password: false);
                    return ResticRestore.CheckDestination(core, bt, dir);
                }
                catch (InvalidOperationException e) { return (string?)e.Message; }
            });

            public void StartRestore(BackupJobDefinition job, JobTarget t, string snapshotId, string? includePath, string dir)
            {
                if (ui?._rt.Services.Queue is not { } queue)
                {
                    ui?.Notify(L.T("Jobs lassen sich hier nicht abarbeiten."), true);
                    return;
                }
                RestoreQueueJob work = NewRestoreJob(job, t, snapshotId, includePath, dir);
                queue.Enqueue(work);
                ui.Notify(L.F("„{0}“ gestartet.", work.Title));
                _ = work.Completion.ContinueWith(_ => ui.Notify(work.ResultText, work.State is JobState.Failed or JobState.Cancelled), TaskScheduler.Default);
            }

            /// <summary>Der Auftrag für <see cref="StartRestore"/> (ohne ihn einzureihen; Tests führen ihn in einer eigenen Warteschlange aus).</summary>
            internal RestoreQueueJob NewRestoreJob(BackupJobDefinition job, JobTarget t, string snapshotId, string? includePath, string dir) =>
                new(job.Name, dir, (progress, warning, ct) =>
                {
                    // beim Start frisch: Job, Ziel und Kennwort, wie sie jetzt gespeichert sind; den Ordner prüft Restore unmittelbar vor restic
                    (BackupJob core, BackupTarget bt, string? pw) = Stored(job.Id, t.Id, password: true);
                    Progress p = Watch(ct, out CancellationTokenRegistration reg);
                    string last = "";
                    // der Kern schreibt seinen Fortschritt in Progress.Text: regelmäßig weitergeben
                    using var timer = new TextPump(() =>
                    {
                        string now = p.Text ?? "";
                        if (now.Length == 0 || now == last) return;
                        last = now;
                        progress(now);
                    });
                    using (reg)
                    {
                        var warnings = new List<string>();
                        try
                        {
                            int n = ResticRestore.Restore(core, bt, pw!, snapshotId, includePath, dir, p, warnings);
                            foreach (string w in warnings) warning(w);
                            return n;
                        }
                        catch (ResticException e) { throw Problem(e, ct); }
                        catch (TargetException e) { throw new InvalidOperationException(e.Message, e); }
                        catch (OperationCanceledException) { throw new OperationCanceledException(ct); }
                    }
                });

            public Task<RepoTags> TagsAsync(BackupJobDefinition job, JobTarget t, CancellationToken ct) => Task.Run(() =>
            {
                (BackupJob core, BackupTarget bt, string? pw) = Stored(job.Id, t.Id, password: true);
                RepoBinding? b;
                try { b = ResticRepo.ReadBinding(core.Id, bt.Id); }
                catch (Exception e) when (e is BindingDamagedException or IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException(e.Message, e);
                }
                if (b == null) throw new InvalidOperationException(L.T("Dieses Ziel hat noch keine verbundene Sicherung – die Marke legt der erste Lauf fest."));
                ct.ThrowIfCancellationRequested();
                Progress p = Watch(ct, out CancellationTokenRegistration reg);
                using (reg)
                {
                    try
                    {
                        string id = ResticRepo.Open(bt, pw!, p);
                        if (!string.Equals(id, b.RepoId, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException(L.T("Am Ort des Ziels liegt nicht mehr die gemerkte Sicherung."));
                        return new RepoTags(b.Tag, ResticRepo.DefaultTag(core), ResticRepo.Tags(bt, pw!, p), OtherTags(job.Id, b.RepoId));
                    }
                    catch (ResticException e) { throw Problem(e, ct); }
                }
            }, ct);

            /// <summary>Marken, unter denen andere Jobs dieses Einstellungsorts in die Sicherung <paramref name="repoId"/> sichern (Marke → Job; Review 0.8.1 M3).
            /// Nicht lesbare Jobs oder Bindungen zählen nicht.</summary>
            Dictionary<string, string> OtherTags(Guid jobId, string repoId)
            {
                var others = new Dictionary<string, string>(StringComparer.Ordinal);
                IReadOnlyList<JobDefinition> all;
                try { all = jobs.All(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return others; }
                foreach (BackupJobDefinition o in all.OfType<BackupJobDefinition>().Where(x => x.Id != jobId))
                    foreach (JobTarget t in o.Targets.Where(x => x.Store == TargetStore.Encrypted))
                    {
                        RepoBinding? ob;
                        try { ob = ResticRepo.ReadBinding(o.Id.ToString(@"N"), t.Id); }
                        catch (Exception e) when (e is BindingDamagedException or IOException or UnauthorizedAccessException) { continue; }
                        if (ob != null && string.Equals(ob.RepoId, repoId, StringComparison.OrdinalIgnoreCase) && !others.ContainsKey(ob.Tag)) others[ob.Tag] = o.Name;
                    }
                return others;
            }

            public Task RetagAsync(Guid jobId, string targetId, string tag) => Task.Run(() =>
            {
                // erst unbestätigt (die Befehle des Blatts nennen die Marke), dann die Marke: scheitert das Zweite, ist das Ziel nur unbestätigt
                bool found = false;
                jobs.Update(jobId, j =>
                {
                    if (j is not BackupJobDefinition b
                        || b.Targets.FirstOrDefault(x => string.Equals(x.Id, targetId, StringComparison.OrdinalIgnoreCase)) is not { Store: TargetStore.Encrypted } t)
                        return false;
                    found = true;
                    if (string.IsNullOrEmpty(t.Confirmed)) return false;
                    t.Confirmed = "";
                    return true;
                });
                if (!found) throw new InvalidOperationException(L.T("Das Ziel gibt es nicht mehr."));
                try { ResticRunner.Retag(jobId.ToString(@"N"), targetId, tag); }
                catch (BindingDamagedException e) { throw new InvalidOperationException(e.Message, e); }
            });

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

        /// <summary>
        /// Gibt alle 250 ms den Fortschrittstext des Kerns weiter. Dispose wartet, bis ein laufender Aufruf fertig ist: nach dem Ende des Auftrags
        /// kommt kein später Fortschritt mehr (Review T11 M3).
        /// </summary>
        internal sealed class TextPump : IDisposable
        {
            readonly Timer _timer;

            public TextPump(Action tick)
            {
                ArgumentNullException.ThrowIfNull(tick);
                _timer = new Timer(_ => tick(), null, 250, 250);
            }

            public void Dispose()
            {
                using var done = new ManualResetEvent(false);
                if (_timer.Dispose(done)) done.WaitOne(TimeSpan.FromSeconds(5));
            }
        }
    }
}
