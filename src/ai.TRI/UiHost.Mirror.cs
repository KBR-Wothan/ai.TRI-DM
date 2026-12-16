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
        MirrorWindow? _mirror;

        /// <summary>
        /// „Daten verteilen › Spiegeln“ (Plan U4): das Fenster der Spiegel-Jobs; ist es offen, kommt es nach vorn. <paramref name="newJob"/>
        /// (<c>mirror.new</c>): danach gleich einen neuen Job anlegen. Nur unter Windows (der Spiegel-Lauf ruft Windows direkt auf).
        /// </summary>
        public async Task OpenMirrorAsync(bool newJob = false)
        {
            if (!OperatingSystem.IsWindows())
            {
                Notify(L.T("Spiegeln gibt es bisher nur unter Windows."), error: true);
                return;
            }
            if (_rt.Services.Jobs is not { } jobs)
            {
                Notify(L.T("Jobs lassen sich hier nicht einrichten."), error: true);
                return;
            }
            if (_mirror is not { IsVisible: true } w)
            {
                w = new MirrorWindow(new MirrorHost(this, jobs));
                w.Closed += (_, _) =>
                {
                    if (ReferenceEquals(_mirror, w)) _mirror = null;
                };
                _mirror = w;
                w.Show();
            }
            else
            {
                if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
                w.Activate();
            }
            if (newJob) await w.NewAsync();
        }

        /// <summary>Das offene Spiegel-Fenster, sonst null (für Tests).</summary>
        internal MirrorWindow? MirrorWindow => _mirror is { IsVisible: true } w ? w : null;

        /// <summary>
        /// Was das Spiegel-Fenster von ai.TRI bekommt: Jobs, Läufe und Probeläufe mit Laufoptionen in diesem Prozess (Warteschlange, E18), Verlauf
        /// über den Sicherungskern.
        /// </summary>
        [SupportedOSPlatform("windows")]
        sealed class MirrorHost : IMirrorHost
        {
            readonly UiHost _ui;

            public MirrorHost(UiHost ui, JobStore jobs)
            {
                _ui = ui;
                Jobs = jobs;
                if (ui._rt.Services.Host is { } host)
                {
                    host.Started += name => RunChanged?.Invoke(name);
                    host.Finished += (name, _) => RunChanged?.Invoke(name);
                }
            }

            public JobStore Jobs { get; }

            public event Action<string>? RunChanged;

            public bool IsBusy(string jobName) => _ui._rt.Services.Host?.IsBusy(jobName) == true;

            public Task StartRunAsync(string jobName, JobRunOptions options)
            {
                JobRuns.StartHere(_ui._rt.Services, jobName, options, (t, e) => _ui.Notify(t, e));
                return Task.CompletedTask;
            }

            public void CancelRun(string jobName) => _ui._rt.Services.Host?.Cancel(jobName);

            public async Task<IReadOnlyList<MirrorPreview>> DryRunAsync(MirrorJob job, IReadOnlyCollection<string>? targets, bool full, Action<string> progress,
                CancellationToken ct)
            {
                // alle Ziele: ein Probelauf des Jobs; sonst je gewähltes Ziel einer (die übrigen Ziele bleiben unberührt)
                bool all = targets == null || job.Targets.All(t => targets.Contains(t.Id, StringComparer.OrdinalIgnoreCase));
                List<string?> runs = all ? [null] : [.. job.Targets.Where(t => targets!.Contains(t.Id, StringComparer.OrdinalIgnoreCase)).Select(t => t.Id)];
                var list = new List<MirrorPreview>();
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
            static MirrorPreview Preview(TargetResult t)
            {
                string outcome = MirrorJobRunner.OutcomeText(t.Outcome);
                bool ok = t.Outcome is TargetOutcome.Ok or TargetOutcome.Warnings;
                var lines = new List<string> { L.F("— {0}: {1} – {2} neu, {3} geändert, {4} gelöscht", t.TargetName, outcome, t.New, t.Changed, t.Deleted) };
                lines.AddRange(t.Plan ?? []);
                lines.Add("");
                return new MirrorPreview(t.TargetId, t.TargetName, t.Fingerprint ?? "", ok ? outcome : L.F("{0}: {1}", outcome, t.Detail), ok, t.New,
                    t.Changed, t.Deleted, [.. (t.PlannedDeletes ?? []).Take(MirrorPreview.MaxShown)], lines);
            }

            public IReadOnlyList<MirrorTargetState> History(MirrorJob job)
            {
                string id = job.Id.ToString(@"N");
                var list = new List<MirrorTargetState>();
                foreach (MirrorTarget t in job.Targets)
                    if (RunHistory.LastReal(id, t.Id) is { } e)
                        list.Add(new MirrorTargetState(t.Id, BackupLog.ResultText(e.Result), e.End.Year > 1 ? e.End : e.Start,
                            string.IsNullOrEmpty(e.LogPath) ? null : e.LogPath, e.Result is BackupResult.Ok or BackupResult.Warnings));
                return list;
            }

            public IReadOnlyList<MirrorAccount> Accounts() =>
                AccountStore.Load().Select(a => new MirrorAccount(a.Name.Length > 0 ? a.Name : a.Remote, (MirrorTargetKind)(int)a.Kind, a.Remote)).ToList();

            public IReadOnlyList<string> Check(MirrorJob job)
            {
                BackupJob b = MirrorJobRunner.ToBackupJob(job);
                b.Name = b.Id;   // Namen prüft JobStore (Aufträge alter Art heißen womöglich gleich)
                List<BackupJob>? others;
                try { others = BackupJobStore.LoadForConflicts(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { others = null; }
                return JobCheck.Validate(b, others);
            }

            public string SourceName(string path, IEnumerable<string> taken) => SourceScan.SourceName(path, taken);

            public void Forget(MirrorJob job)
            {
                string state = Path.Combine(BackupPaths.DataDir, @"stand", job.Id.ToString(@"N"));
                try { if (Directory.Exists(state)) Directory.Delete(state, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Warn(@"Spiegel: Stand nicht entfernt: " + e.Message); }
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

            public bool FullPending(MirrorJob job) => MirrorJobRunner.FullPending(job);

            public IMirrorLogin NewLogin(MirrorTargetKind kind, string name, string? clientId, string? clientSecret) =>
                new MirrorLogin(CloudLogin.New((TargetKind)(int)kind, name, clientId, clientSecret));

            public IMirrorLogin Relogin(MirrorAccount account) =>
                new MirrorLogin(new CloudLogin(new Account { Remote = account.Remote, Name = account.Name, Kind = (TargetKind)(int)account.Kind }, true, null, null));

            public string? SignOut(MirrorAccount account)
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

            public string LoginHint(MirrorTargetKind kind) =>
                kind == MirrorTargetKind.GoogleDrive ? TargetSetup.GoogleGuide() : TargetSetup.RcloneHint((TargetKind)(int)kind);
        }

        /// <summary>Die Anmeldung des Sicherungskerns (<see cref="CloudLogin"/>) für das Kontofenster; fängt auch einen fehlenden rclone ab.</summary>
        [SupportedOSPlatform("windows")]
        sealed class MirrorLogin(CloudLogin login) : IMirrorLogin
        {
            string? _error;

            public MirrorAccount Account { get; } = new(login.Account.Name, (MirrorTargetKind)(int)login.Account.Kind, login.Account.Remote);

            public MirrorLoginPhase Phase => _error != null ? MirrorLoginPhase.Failed : login.Phase switch
            {
                LoginPhase.Ask => MirrorLoginPhase.Ask,
                LoginPhase.Auto => MirrorLoginPhase.Auto,
                LoginPhase.Done => MirrorLoginPhase.Done,
                LoginPhase.Cancelled => MirrorLoginPhase.Cancelled,
                _ => MirrorLoginPhase.Failed,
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
