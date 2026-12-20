using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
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
        // ein Fenster je Art („spiegeln“, „sichern“)
        readonly Dictionary<string, TargetJobWindow> _targetJobWindows = new(StringComparer.Ordinal);

        /// <summary>
        /// „Daten verteilen › Spiegeln“ (Plan U4) – leitet an <see cref="OpenTargetJobsAsync"/> weiter. <paramref name="newJob"/> (<c>mirror.new</c>):
        /// danach gleich einen neuen Job anlegen.
        /// </summary>
        public Task OpenMirrorAsync(bool newJob = false) => OpenTargetJobsAsync(TargetJobTexts.Mirror, newJob);

        /// <summary>„Resilienz › Daten sichern“ (Spec 4.12) – leitet an <see cref="OpenTargetJobsAsync"/> weiter (<c>backup.open</c>, <c>backup.new</c>).</summary>
        public Task OpenBackupAsync(bool newJob = false) => OpenTargetJobsAsync(TargetJobTexts.Backup, newJob);

        /// <summary>
        /// Das Fenster der Jobs mit Zielen der Art <paramref name="kind"/> („spiegeln“ oder „sichern“), eines je Art; ist es offen, kommt es nach
        /// vorn. <paramref name="newJob"/>: danach gleich einen neuen Job anlegen. Nur unter Windows (der Lauf ruft Windows direkt auf).
        /// </summary>
        public async Task OpenTargetJobsAsync(string kind, bool newJob = false)
        {
            if (!OperatingSystem.IsWindows())
            {
                Notify(kind == TargetJobTexts.Backup ? L.T("Sichern gibt es bisher nur unter Windows.") : L.T("Spiegeln gibt es bisher nur unter Windows."),
                    error: true);
                return;
            }
            if (_rt.Services.Jobs is not { } jobs)
            {
                Notify(L.T("Jobs lassen sich hier nicht einrichten."), error: true);
                return;
            }
            if (!_targetJobWindows.TryGetValue(kind, out TargetJobWindow? w) || !w.IsVisible)
            {
                var host = new TargetJobHost(this, jobs, kind);
                var created = new TargetJobWindow(host);
                created.Closed += (_, _) =>
                {
                    if (OperatingSystem.IsWindows()) host.Dispose();   // die Anmeldung am Host gehört zum Fenster (Review T9 M7)
                    if (_targetJobWindows.TryGetValue(kind, out TargetJobWindow? open) && ReferenceEquals(open, created)) _targetJobWindows.Remove(kind);
                };
                _targetJobWindows[kind] = w = created;
                w.Show();
            }
            else
            {
                if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
                w.Activate();
            }
            if (newJob) await w.NewAsync();
        }

        /// <summary>Das offene Fenster der Art <paramref name="kind"/>, sonst null (für Tests).</summary>
        internal TargetJobWindow? TargetJobWindowOf(string kind) => _targetJobWindows.TryGetValue(kind, out TargetJobWindow? w) && w.IsVisible ? w : null;

        /// <summary>
        /// Was das Fenster der Jobs mit Zielen einer Art („spiegeln“, „sichern“) von ai.TRI bekommt: Jobs, Läufe und Probeläufe mit Laufoptionen in
        /// diesem Prozess (Warteschlange, E18; von Hand gestartet, also <see cref="RunReason.Manual"/>), Verlauf über den Sicherungskern.
        /// </summary>
        [SupportedOSPlatform("windows")]
        sealed class TargetJobHost : ITargetJobHost, IDisposable
        {
            readonly UiHost _ui;
            readonly JobHost? _runs;
            readonly Action<string>? _started;
            readonly Action<string, RunResult>? _finished;

            /// <param name="followRuns">Läufe des Hosts melden (<see cref="RunChanged"/>): für ein Fenster; ein Dialog, der nur Jobs und Ordnerwahl braucht
            /// (Wiederherstellen über den Befehl), meldet sich nicht an – sonst bliebe je Aufruf eine Anmeldung am Host zurück.</param>
            public TargetJobHost(UiHost ui, JobStore jobs, string kind, bool followRuns = true)
            {
                _ui = ui;
                Jobs = jobs;
                Kind = kind;
                Backup = kind == TargetJobTexts.Backup && ui._rt.Services.JobSecrets is { } secrets ? new BackupHost(ui, jobs, secrets) : null;
                if (followRuns && ui._rt.Services.Host is { } host)
                {
                    _runs = host;
                    _started = name => RunChanged?.Invoke(name);
                    _finished = (name, _) => RunChanged?.Invoke(name);
                    host.Started += _started;
                    host.Finished += _finished;
                }
            }

            /// <summary>Vom Host abmelden (beim Schließen des Fensters): ein geschlossenes Fenster bleibt nicht über die Anmeldung erreichbar.</summary>
            public void Dispose()
            {
                if (_runs == null) return;
                _runs.Started -= _started;
                _runs.Finished -= _finished;
            }

            public string Kind { get; }

            public TargetJob NewJob() => Kind == TargetJobTexts.Backup ? new BackupJobDefinition() : new MirrorJob();

            public IBackupHost? Backup { get; }

            public string NotConfirmedText(TargetJob job, JobTarget target) => TargetJobRunner.NotConfirmedText(job, target);

            public JobStore Jobs { get; }

            public event Action<string>? RunChanged;

            public bool IsBusy(string jobName) => _ui._rt.Services.Host?.IsBusy(jobName) == true;

            public Task<RunResult?> StartRunAsync(string jobName, JobRunOptions options)
            {
                JobRunJob? job = JobRuns.StartHere(_ui._rt.Services, jobName, options, (t, e) => _ui.Notify(t, e));
                return job == null ? Task.FromResult<RunResult?>(null) : Finished(job);
            }

            /// <summary>Das Ergebnis des Auftrags, sobald er endet (abgebrochen: null).</summary>
            static async Task<RunResult?> Finished(JobRunJob job)
            {
                try { await job.Completion.ConfigureAwait(false); }
                catch (OperationCanceledException) { return null; }
                return job.Result;
            }

            public void CancelRun(string jobName) => _ui._rt.Services.Host?.Cancel(jobName);

            public async Task<IReadOnlyList<TargetPreview>> DryRunAsync(TargetJob job, IReadOnlyCollection<string>? targets, bool full, Action<string> progress,
                CancellationToken ct)
            {
                // alle Ziele: ein Probelauf des Jobs; sonst je gewähltes Ziel einer (die übrigen Ziele bleiben unberührt)
                bool all = targets == null || job.Targets.All(t => targets.Contains(t.Id, StringComparer.OrdinalIgnoreCase));
                List<string?> runs = all ? [null] : [.. job.Targets.Where(t => targets!.Contains(t.Id, StringComparer.OrdinalIgnoreCase)).Select(t => t.Id)];
                var list = new List<TargetPreview>();
                foreach (string? id in runs)
                {
                    // über Warteschlange und Host: Laufsperre, Fortschritt in der Warteschlange, Verlauf „Probelauf“; Zustand und Termin bleiben
                    var options = new JobRunOptions(DryRun: true, Full: full, TargetId: id);
                    RunResult r = await JobRuns.RunHereAsync(_ui._rt.Services, job.Name, RunReason.Manual, options, progress, ct);
                    if (r.Targets is not { Count: > 0 } results) throw new InvalidOperationException(r.Summary);
                    list.AddRange(results.Select(Preview));
                }
                return list;
            }

            /// <summary>Vorschau eines Ziels aus seinem Ergebnis im Probelauf (Fingerabdruck, Zahlen, erste Löschungen, Zeilen für die Anzeige).</summary>
            static TargetPreview Preview(TargetResult t)
            {
                string outcome = TargetJobRunner.OutcomeText(t.Outcome);
                bool ok = t.Outcome is TargetOutcome.Ok or TargetOutcome.Warnings;
                var lines = new List<string> { L.F("— {0}: {1} – {2} neu, {3} geändert, {4} gelöscht", t.TargetName, outcome, t.New, t.Changed, t.Deleted) };
                lines.AddRange(t.Plan ?? []);
                lines.Add("");
                return new TargetPreview(t.TargetId, t.TargetName, t.Fingerprint ?? "", ok ? outcome : L.F("{0}: {1}", outcome, t.Detail), ok, t.New,
                    t.Changed, t.Deleted, [.. (t.PlannedDeletes ?? []).Take(TargetPreview.MaxShown)], lines);
            }

            public IReadOnlyList<TargetRunState> History(TargetJob job)
            {
                string id = job.Id.ToString(@"N");
                var list = new List<TargetRunState>();
                foreach (JobTarget t in job.Targets)
                    if (RunHistory.LastReal(id, t.Id) is { } e)
                        list.Add(new TargetRunState(t.Id, BackupLog.ResultText(e.Result), e.End.Year > 1 ? e.End : e.Start,
                            string.IsNullOrEmpty(e.LogPath) ? null : e.LogPath, e.Result is BackupResult.Ok or BackupResult.Warnings, Stands(job, t)));
                return list;
            }

            /// <summary>Verschlüsseltes Ziel: Zahl und letzter Stand, wie der letzte gelungene Lauf sie vorfand (staende.txt, ohne restic).</summary>
            static string? Stands(TargetJob job, JobTarget t)
            {
                if (t.Store != TargetStore.Encrypted || ResticRunner.LastInfo(job.Id.ToString(@"N"), t.Id) is not { } info) return null;
                DateTime? last = info.Last is DateTime d ? (d.Kind == DateTimeKind.Utc ? d.ToLocalTime() : d) : null;
                return TargetRunState.StandsText(info.Snapshots, last);
            }

            public IReadOnlyList<CloudAccount> Accounts() =>
                AccountStore.Load().Select(a => new CloudAccount(a.Name.Length > 0 ? a.Name : a.Remote, (JobTargetKind)(int)a.Kind, a.Remote)).ToList();

            public IReadOnlyList<string> Check(TargetJob job)
            {
                BackupJob b = TargetJobRunner.ToBackupJob(job);
                b.Name = b.Id;   // Namen prüft JobStore
                List<BackupJob>? others;
                try { others = BackupJobStore.LoadForConflicts(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { others = null; }
                return JobCheck.Validate(b, others);
            }

            public string SourceName(string path, IEnumerable<string> taken) => SourceScan.SourceName(path, taken);

            public void Forget(TargetJob job)
            {
                string state = Path.Combine(BackupPaths.DataDir, @"stand", job.Id.ToString(@"N"));
                try { if (Directory.Exists(state)) Directory.Delete(state, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Warn(@"Job mit Zielen: Stand nicht entfernt: " + e.Message); }
                // „sichern“: das Kennwort entfernt das Fenster danach über IBackupHost.DeleteSecretAsync (Spec 4.5)
            }

            public async Task<string?> PickFolderAsync(Window owner, string title)
            {
                IStorageFolder? folder = (await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false }))
                    .FirstOrDefault();
                if (folder == null) return null;
                using (folder)
                {
                    string? path = folder.TryGetLocalPath();
                    if (path == null) Notify(L.T("Nur Ordner mit einem lokalen Pfad lassen sich verwenden."), true);
                    return path;
                }
            }

            public void Open(string path)
            {
                if (Directory.Exists(path))
                {
                    _ui._window.BringToFront();
                    _ = _ui._rt.Ws.Active.Active.NavigateAsync(path);
                    return;
                }
                try { _ui._rt.Platform.Shell.OpenWithDefault(path); }
                catch (Exception e) when (e is FsException or IOException or InvalidOperationException) { Notify(e.Message, true); }
            }

            public void Notify(string text, bool error) => _ui.Notify(text, error);

            public bool FullPending(TargetJob job) => TargetJobRunner.FullPending(job);

            public IAccountLogin NewLogin(JobTargetKind kind, string name, string? clientId, string? clientSecret) =>
                new AccountLogin(CloudLogin.New((TargetKind)(int)kind, name, clientId, clientSecret));

            public IAccountLogin Relogin(CloudAccount account) =>
                new AccountLogin(new CloudLogin(new Account { Remote = account.Remote, Name = account.Name, Kind = (TargetKind)(int)account.Kind }, true, null, null));

            public string? SignOut(CloudAccount account)
            {
                Account? a = AccountStore.Load().FirstOrDefault(x => string.Equals(x.Remote, account.Remote, StringComparison.OrdinalIgnoreCase));
                if (a == null) return null;
                try
                {
                    TargetSetup.SignOut(a, BackupJobStore.LoadForConflicts());
                    return null;
                }
                catch (InvalidOperationException e) { return e.Message; }
            }

            public string LoginHint(JobTargetKind kind) =>
                kind == JobTargetKind.GoogleDrive ? TargetSetup.GoogleGuide() : TargetSetup.RcloneHint((TargetKind)(int)kind);

            public ITargetCompareSource? CompareSource(TargetJob job, JobTarget t, out string? whyNot)
            {
                ArgumentNullException.ThrowIfNull(job);
                ArgumentNullException.ThrowIfNull(t);
                // verschlüsselt: ablehnen, bevor etwas gelesen wird (der Vergleich ginge Datei für Datei und kann es nicht)
                if (!TargetJobTexts.Comparable(t))
                {
                    whyNot = TargetJobTexts.CompareEncrypted;
                    return null;
                }
                try
                {
                    whyNot = null;
                    return new TargetCompareSource(Jobs, job.Id, t.Id);
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException
                    or NotSupportedException)
                {
                    whyNot = e.Message;
                    return null;
                }
            }

            public void OpenCompare(ITargetCompareSource source)
            {
                ArgumentNullException.ThrowIfNull(source);
                _ui._window.BringToFront();
                _ui._window.ShowCompareTarget(source);
            }
        }

        /// <summary>Nur für Tests: ein Host für die Fenster der Art <paramref name="kind"/> (ohne Anmeldung an die Läufe).</summary>
        [SupportedOSPlatform("windows")]
        internal ITargetJobHost? TargetJobHostFor(string kind) =>
            _rt.Services.Jobs is { } jobs ? new TargetJobHost(this, jobs, kind, followRuns: false) : null;

        /// <summary>Die Anmeldung des Sicherungskerns (<see cref="CloudLogin"/>) für das Kontofenster; fängt auch einen fehlenden rclone ab.</summary>
        [SupportedOSPlatform("windows")]
        sealed class AccountLogin(CloudLogin login) : IAccountLogin
        {
            string? _error;

            public CloudAccount Account { get; } = new(login.Account.Name, (JobTargetKind)(int)login.Account.Kind, login.Account.Remote);

            public AccountLoginPhase Phase => _error != null ? AccountLoginPhase.Failed : login.Phase switch
            {
                LoginPhase.Ask => AccountLoginPhase.Ask,
                LoginPhase.Auto => AccountLoginPhase.Auto,
                LoginPhase.Done => AccountLoginPhase.Done,
                LoginPhase.Cancelled => AccountLoginPhase.Cancelled,
                _ => AccountLoginPhase.Failed,
            };

            public string Error => _error ?? login.Error;

            public string Question
            {
                get
                {
                    string q = CloudLogin.Hint(login.Step);
                    string? said = login.Step?.Error;
                    return string.IsNullOrWhiteSpace(said) ? q : q + Environment.NewLine + Environment.NewLine + L.F("rclone: {0}", said.Trim());
                }
            }

            public IReadOnlyList<KeyValuePair<string, string>> Choices => CloudLogin.Choices(login.Step);

            public string? Default => login.Step?.Default;

            public bool Secret => TargetSetup.IsSecret(login.Step);

            public bool OpensBrowser => login.OpensBrowser;

            public void Start() => Guard(login.Start);

            public void Send(string? answer) => Guard(() => login.Send(answer));

            public void Cancel() => login.Cancel();

            public void CleanUp() => login.CleanUp();

            // rclone fehlt, lässt sich nicht starten …: als gescheiterte Anmeldung zeigen statt den Ablauf abzubrechen
            void Guard(Action a)
            {
                try { a(); }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    _error = e.Message;
                }
            }
        }
    }
}
