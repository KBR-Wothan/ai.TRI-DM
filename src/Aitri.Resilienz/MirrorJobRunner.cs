#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Resilienz
{
    /// <summary>
    /// Führt einen Job „Spiegeln“ (<see cref="MirrorJob"/>) aus – Daten verteilen, U4. Je Ziel ein Lauf des übernommenen Sicherungskerns in der
    /// Ablageart „Spiegel“ (<see cref="BackupRunner"/> → MirrorRunner): Sperre je Windows-Benutzer, Ziel prüfen und an den Job binden, erst
    /// löschen, dann kopieren, am Ziel prüfen. Dazu wie jeder Job: Laufsperre und CSV-Protokoll im Job-Ordner, Zustand (letzter Lauf, Meldung).
    /// Das ausführliche Protokoll je Ziel und der Verlauf liegen im Datenordner der Sicherung (&lt;Einstellungsort&gt;\Sicherung).
    /// </summary>
    public sealed class MirrorJobRunner : IJobRunner
    {
        /// <summary>Die Art in der Job-Datei („art“).</summary>
        public const string KindName = @"spiegeln";

        const string Step = @"Spiegeln";

        readonly JobStore _store;
        readonly Func<DateTime> _utcNow;

        public MirrorJobRunner(JobStore store, Func<DateTime>? utcNow = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        public string Kind => KindName;

        /// <summary>
        /// Macht die Spiegel-Jobs von <paramref name="store"/> für die Zielprüfung jedes Laufs sichtbar (<see cref="BackupJobStore.OtherJobs"/>):
        /// kein Ziel darf im Ziel eines anderen Jobs liegen. Sind die Jobs nicht lesbar, zählen sie nicht.
        /// </summary>
        public static void Register(JobStore store)
        {
            ArgumentNullException.ThrowIfNull(store);
            BackupJobStore.OtherJobs = () =>
            {
                try { return store.All().OfType<MirrorJob>().Select(ToBackupJob).ToList(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
            };
        }

        /// <summary>Der Auftrag des Sicherungskerns zu einem Spiegel-Job: dieselbe Id (ohne Bindestriche), alle Ziele als „Spiegel“.</summary>
        public static BackupJob ToBackupJob(MirrorJob j)
        {
            ArgumentNullException.ThrowIfNull(j);
            var b = new BackupJob
            {
                Id = j.Id.ToString(@"N"),
                Name = j.Name,
                Excludes = [.. j.Excludes],
                ExcludeJunk = j.ExcludeJunk,
                Hash = j.Hash,
                DownloadOnline = j.DownloadOnline,
            };
            foreach (MirrorSource s in j.Sources) b.Sources.Add(new BackupSource { Path = s.Path, Name = s.Name });
            foreach (MirrorTarget t in j.Targets)
                b.Targets.Add(new BackupTarget
                {
                    Id = t.Id,
                    Name = t.Name,
                    Path = t.Path,
                    Kind = (TargetKind)(int)t.Kind,
                    Remote = t.Remote,
                    Mode = StoreMode.Mirror,
                });
            BackupJobStore.Normalize(b);
            return b;
        }

        public Task<RunResult> RunAsync(JobDefinition job, RunReason reason, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(job);
            if (job is not MirrorJob m) return Task.FromResult(NotRun(RunOutcome.InvalidJob, L.F("„{0}“ ist kein Job zum Spiegeln.", job.Name)));
            return Task.Run(() => Run(m, reason, ct), CancellationToken.None);
        }

        RunResult Run(MirrorJob j, RunReason reason, CancellationToken ct)
        {
            string? problem = j.Problem();
            if (problem != null) return NotRun(RunOutcome.InvalidJob, problem);

            string jobDir = _store.DirOf(j.Name);
            IDisposable? runLock;
            RunLog log;
            DateTime start = _utcNow();
            try
            {
                runLock = RunLock.TryAcquire(jobDir);
                if (runLock == null) return NotRun(RunOutcome.Busy, L.F("Der Job „{0}“ läuft gerade – dieser Lauf entfällt.", j.Name));
                try { log = new RunLog(jobDir, start.ToLocalTime()); }
                catch
                {
                    runLock.Dispose();
                    throw;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return NotRun(RunOutcome.Failed, L.F("Der Lauf ließ sich nicht beginnen: {0}", e.Message));
            }

            using (runLock)
            using (log)
            {
                log.Add("", Step, L.T("gestartet"), reason.Text());
                BackupJob job = ToBackupJob(j);
                var reports = new List<(BackupTarget Target, RunReport Report)>();
                foreach (BackupTarget t in job.Targets)
                {
                    ct.ThrowIfCancellationRequested();
                    var p = new Progress();
                    RunReport rep;
                    using (ct.Register(() => p.Cancel = true))
                        rep = BackupRunner.Run(job, t, new RunOptions(), p);
                    string? detail = null;
                    try { detail = BackupLog.WriteLocal(rep); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Add(t.Name, Step, L.T("Protokoll nicht geschrieben"), e.Message); }
                    try { RunHistory.Append(job.Id, t.Id, RunKind.Regular, rep, detail); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Add(t.Name, Step, L.T("Verlauf nicht geschrieben"), e.Message); }
                    log.Add(t.Name, Step, BackupLog.ResultText(rep.Result), Reason(rep), target: detail ?? "");
                    if (rep.Cancelled && ct.IsCancellationRequested)
                    {
                        log.Add("", Step, L.T("abgebrochen"), L.T("Was erledigt ist, bleibt; der nächste Lauf setzt fort."));
                        throw new OperationCanceledException(ct);
                    }
                    reports.Add((t, rep));
                }

                RunResult result = Result(reports, log.Path);
                log.Add("", Step, L.T("beendet"), result.Outcome.ToString());
                SaveStatus(jobDir, start, result, Notice(reports), log);
                return result;
            }
        }

        /// <summary>Grund einer Protokollzeile: Zahlen, dann die erste Fehlermeldung bzw. Warnung.</summary>
        static string Reason(RunReport r)
        {
            string counts = L.F("{0} neu, {1} geändert, {2} gelöscht", r.New, r.Changed, r.Deleted);
            string? first = r.Errors.FirstOrDefault() ?? r.Warnings.FirstOrDefault();
            return first == null ? counts : counts + @" – " + first;
        }

        static bool Succeeded(BackupResult r) => r is BackupResult.Ok or BackupResult.Warnings;

        static bool Unreachable(BackupResult r) => r is BackupResult.TargetUnreachable or BackupResult.AuthExpired or BackupResult.AuthMissing;

        /// <summary>
        /// Ergebnis über alle Ziele: alle in Ordnung → Done; alle gelungen, aber mit Warnungen, oder nur ein Teil gelungen → DoneWithErrors;
        /// keines gelungen → Busy (alle: Lauf läuft bereits), sonst Failed – nicht erreichbare Ziele (Netz noch nicht verbunden, Anmeldung)
        /// zählen dann nicht als Termin (<see cref="RunResult.InputUnreachable"/>), der Zeitplaner versucht es bald erneut.
        /// </summary>
        internal static RunResult Result(IReadOnlyList<(BackupTarget Target, RunReport Report)> reports, string? logPath)
        {
            int ok = reports.Count(x => Succeeded(x.Report.Result));
            int errors = reports.Sum(x => x.Report.Errors.Count) + reports.Count(x => !Succeeded(x.Report.Result) && x.Report.Errors.Count == 0);
            RunOutcome outcome;
            bool unreachable = false;
            if (ok == reports.Count) outcome = reports.All(x => x.Report.Result == BackupResult.Ok) ? RunOutcome.Done : RunOutcome.DoneWithErrors;
            else if (ok > 0) outcome = RunOutcome.DoneWithErrors;
            else if (reports.All(x => x.Report.Result == BackupResult.AlreadyRunning)) outcome = RunOutcome.Busy;
            else
            {
                outcome = RunOutcome.Failed;
                unreachable = reports.All(x => Unreachable(x.Report.Result));
            }
            var lines = reports.Select(x => L.F("{0}: {1} ({2})", Display(x.Target),
                BackupLog.ResultText(x.Report.Result), Reason(x.Report)));
            return new RunResult(outcome, 0, 0, 0, errors, 0, 0, 0, null, string.Join(Environment.NewLine, lines), logPath, unreachable);
        }

        /// <summary>
        /// Meldung nach dem Lauf: je Ziel, das nicht ganz in Ordnung war, Name und Ergebnis – ohne Zahlen, damit dieselbe Lage nicht bei jedem
        /// Lauf (Zeitplan) neu gemeldet wird. Leer = nichts zu melden.
        /// </summary>
        internal static string Notice(IReadOnlyList<(BackupTarget Target, RunReport Report)> reports) =>
            string.Join(Environment.NewLine, reports.Where(x => x.Report.Result != BackupResult.Ok)
                .Select(x => L.F("{0}: {1}", Display(x.Target), BackupLog.ResultText(x.Report.Result))));

        static string Display(BackupTarget t) => t.Name.Length > 0 ? t.Name : t.Path;

        /// <summary>Zustand des Jobs: letzter Lauf (nicht bei unerreichbarem Ziel), Ergebnis, Meldung bei Fehlern.</summary>
        static void SaveStatus(string jobDir, DateTime start, RunResult r, string notice, RunLog log)
        {
            try
            {
                JobStatus.Update(jobDir, s =>
                {
                    if (!r.InputUnreachable) s.LastRunUtc = start;
                    s.LastOutcome = r.Outcome.ToString();
                    s.LastSummary = r.Summary;
                    s.Errors = r.Errors;
                    if (notice.Length == 0) s.Notified = true;
                    else if (!string.Equals(s.Notice, notice, StringComparison.Ordinal)) s.Notified = false;
                    s.Notice = notice;
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log.Add("", Step, L.T("Zustand nicht gespeichert"), e.Message);
            }
        }

        static RunResult NotRun(RunOutcome o, string summary) => new(o, 0, 0, 0, 0, 0, 0, 0, null, summary, null);
    }
}
