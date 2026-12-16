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
    /// Erstlauf-Bestätigung (R4): Ein echter Lauf lehnt jedes Ziel ab, dessen Fingerabdruck nicht bestätigt ist
    /// (<see cref="MirrorJob.IsConfirmed"/>) – gleich wer ihn auslöst, auch als Abgleich oder einzelnes Ziel: kein Aufruf des Sicherungskerns,
    /// kein Verlauf, eine Zeile im CSV-Protokoll und je Ziel eine Zeile „Name: …“ in der Meldung. Ein Probelauf wird nie abgelehnt.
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
            return Task.Run(() => Run(m, reason, new MirrorRunRequest(), ct, null), CancellationToken.None);
        }

        /// <summary>
        /// Lauf mit Wahl (Kommandozeile <c>--cli job</c>): nur ein Ziel (Id oder Name), Abgleich, Probelauf. Ein Probelauf ändert nichts am Ziel
        /// und nicht den Zustand des Jobs (Zeitplan). <paramref name="reports"/>: je gelaufenem Ziel Bericht und ausführliches Protokoll.
        /// Läuft im aufrufenden Thread.
        /// </summary>
        public RunResult Run(MirrorJob job, RunReason reason, MirrorRunRequest request, List<MirrorTargetReport> reports, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(job);
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(reports);
            return Run(job, reason, request, ct, reports);
        }

        /// <summary>Die Ziele, die <paramref name="target"/> meint (Id oder Name, ohne Groß-/Kleinschreibung); leer/null = alle.</summary>
        public static List<MirrorTarget> Pick(MirrorJob job, string? target)
        {
            ArgumentNullException.ThrowIfNull(job);
            if (string.IsNullOrWhiteSpace(target)) return [.. job.Targets];
            string t = target.Trim();
            return job.Targets.Where(x => string.Equals(x.Id, t, StringComparison.OrdinalIgnoreCase)
                || string.Equals(x.Name, t, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        /// <summary>
        /// Abgleichlauf anfordern: Der nächste Lauf jedes Ziels vergleicht Quelle und Ziel vollständig, statt dem lokalen Stand zu vertrauen
        /// (findet am Ziel von Hand Geändertes oder Gelöschtes). Merkt sich das in der Datei, die auch ein abgebrochener Abgleich hinterlässt;
        /// der Abgleich selbst entfernt sie, wenn er fertig ist. Schreibt in den Datenordner der Sicherung.
        /// </summary>
        public static void RequestFull(MirrorJob job)
        {
            ArgumentNullException.ThrowIfNull(job);
            string id = job.Id.ToString(@"N");
            foreach (MirrorTarget t in job.Targets)
            {
                string mark = Path.Combine(BackupPaths.TargetState(id, t.Id), BackupRunner.FullMark);
                if (!File.Exists(mark)) File.WriteAllText(mark, @"angefordert");
            }
        }

        /// <summary>Wartet für mindestens ein Ziel ein Abgleich (angefordert oder abgebrochen)?</summary>
        public static bool FullPending(MirrorJob job)
        {
            ArgumentNullException.ThrowIfNull(job);
            string id = job.Id.ToString(@"N");
            return job.Targets.Any(t => File.Exists(Path.Combine(BackupPaths.DataDir, @"stand", id, t.Id, BackupRunner.FullMark)));
        }

        RunResult Run(MirrorJob j, RunReason reason, MirrorRunRequest request, CancellationToken ct, List<MirrorTargetReport>? sink)
        {
            string? problem = j.Problem();
            if (problem != null) return NotRun(RunOutcome.InvalidJob, problem);
            var only = new HashSet<string>(Pick(j, request.Target).Select(t => t.Id), StringComparer.OrdinalIgnoreCase);
            if (only.Count == 0) return NotRun(RunOutcome.InvalidJob, L.F("Ziel nicht gefunden: {0}", request.Target ?? ""));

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
                string kind = request.DryRun ? L.T("Probelauf") : request.Full ? L.T("Abgleichlauf") : "";
                log.Add("", Step, L.T("gestartet"), kind.Length == 0 ? reason.Text() : reason.Text() + @" – " + kind);
                BackupJob job = ToBackupJob(j);
                // R4: unbestätigte Ziele eines echten Laufs (Fingerabdruck aus dem Job, wie er diesem Lauf übergeben wurde)
                var refusedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (!request.DryRun)
                    foreach (MirrorTarget mt in j.Targets)
                        if (!j.IsConfirmed(mt)) refusedIds.Add(mt.Id);
                var reports = new List<(BackupTarget Target, RunReport Report)>();
                var refused = new List<(BackupTarget Target, string Text)>();
                foreach (BackupTarget t in job.Targets)
                {
                    if (!only.Contains(t.Id)) continue;
                    ct.ThrowIfCancellationRequested();
                    if (refusedIds.Contains(t.Id))
                    {
                        string why = NotConfirmedText(Display(t));
                        log.Add(t.Name, Step, L.T("nicht bestätigt"), why);
                        var none = new RunReport { JobId = job.Id, JobName = job.Name, TargetId = t.Id, TargetName = t.Name, Result = BackupResult.Failed, Full = request.Full };
                        none.Errors.Add(why);
                        sink?.Add(new MirrorTargetReport(t, none, null, NotConfirmed: true));
                        refused.Add((t, why));
                        continue;
                    }
                    var p = new Progress();
                    RunReport rep;
                    using (ct.Register(() => p.Cancel = true))
                        rep = BackupRunner.Run(job, t, new RunOptions { Full = request.Full, DryRun = request.DryRun }, p);
                    string? detail = null;
                    try { detail = BackupLog.WriteLocal(rep); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Add(t.Name, Step, L.T("Protokoll nicht geschrieben"), e.Message); }
                    sink?.Add(new MirrorTargetReport(t, rep, detail));
                    RunKind rk = request.DryRun ? RunKind.DryRun : rep.Full ? RunKind.Full : RunKind.Regular;
                    try { RunHistory.Append(job.Id, t.Id, rk, rep, detail); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Add(t.Name, Step, L.T("Verlauf nicht geschrieben"), e.Message); }
                    log.Add(t.Name, Step, BackupLog.ResultText(rep.Result), Reason(rep), target: detail ?? "");
                    if (rep.Cancelled && ct.IsCancellationRequested)
                    {
                        log.Add("", Step, L.T("abgebrochen"), L.T("Was erledigt ist, bleibt; der nächste Lauf setzt fort."));
                        throw new OperationCanceledException(ct);
                    }
                    reports.Add((t, rep));
                }

                RunResult result = Result(reports, log.Path, refused);
                log.Add("", Step, L.T("beendet"), result.Outcome.ToString());
                if (!request.DryRun) SaveStatus(jobDir, start, result, Notice(reports, refused), log);
                return result;
            }
        }

        /// <summary>Warum ein Ziel nicht lief (R4): noch nicht bestätigt, mit dem Weg dorthin.</summary>
        public static string NotConfirmedText(string target) =>
            L.F("Das Ziel „{0}“ ist noch nicht bestätigt. Einmal im Fenster „Spiegeln (Daten verteilen)“ mit „Jetzt ausführen“ starten und den Probelauf bestätigen.", target);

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
        /// zählen dann nicht als Termin (<see cref="RunResult.InputUnreachable"/>), der Zeitplaner versucht es bald erneut. Abgelehnte Ziele
        /// (<paramref name="refused"/>, R4, E16): alle betrachteten abgelehnt → InvalidJob; ein Teil → mindestens DoneWithErrors; je ein Fehler.
        /// </summary>
        internal static RunResult Result(IReadOnlyList<(BackupTarget Target, RunReport Report)> reports, string? logPath,
            IReadOnlyList<(BackupTarget Target, string Text)>? refused = null)
        {
            refused ??= [];
            int ok = reports.Count(x => Succeeded(x.Report.Result));
            int errors = reports.Sum(x => x.Report.Errors.Count) + reports.Count(x => !Succeeded(x.Report.Result) && x.Report.Errors.Count == 0)
                + refused.Count;
            RunOutcome outcome;
            bool unreachable = false;
            if (refused.Count > 0 && reports.Count == 0) outcome = RunOutcome.InvalidJob;
            else if (ok == reports.Count)
                outcome = refused.Count == 0 && reports.All(x => x.Report.Result == BackupResult.Ok) ? RunOutcome.Done : RunOutcome.DoneWithErrors;
            else if (ok > 0) outcome = RunOutcome.DoneWithErrors;
            else if (reports.All(x => x.Report.Result == BackupResult.AlreadyRunning)) outcome = RunOutcome.Busy;
            else
            {
                outcome = RunOutcome.Failed;
                unreachable = reports.All(x => Unreachable(x.Report.Result));
            }
            var lines = reports.Select(x => L.F("{0}: {1} ({2})", Display(x.Target),
                BackupLog.ResultText(x.Report.Result), Reason(x.Report))).Concat(refused.Select(x => NoticeLine(x.Target, x.Text)));
            return new RunResult(outcome, 0, 0, 0, errors, 0, 0, 0, null, string.Join(Environment.NewLine, lines), logPath, unreachable);
        }

        /// <summary>
        /// Meldung nach dem Lauf: je Ziel, das nicht ganz in Ordnung war, Name und Ergebnis – ohne Zahlen, damit dieselbe Lage nicht bei jedem
        /// Lauf (Zeitplan) neu gemeldet wird. Leer = nichts zu melden.
        /// </summary>
        internal static string Notice(IReadOnlyList<(BackupTarget Target, RunReport Report)> reports,
            IReadOnlyList<(BackupTarget Target, string Text)>? refused = null) =>
            string.Join(Environment.NewLine, reports.Where(x => x.Report.Result != BackupResult.Ok)
                .Select(x => NoticeLine(x.Target, BackupLog.ResultText(x.Report.Result)))
                .Concat((refused ?? []).Select(x => NoticeLine(x.Target, x.Text))));

        /// <summary>Eine Zeile der Meldung: „Name: Text“.</summary>
        static string NoticeLine(BackupTarget t, string text) => L.F("{0}: {1}", Display(t), text);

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

    /// <summary>Wahl für einen Lauf: Abgleich (vollständiger Vergleich), Probelauf (nichts ändern), nur ein Ziel (Id oder Name).</summary>
    public sealed class MirrorRunRequest
    {
        public bool Full { get; init; }
        public bool DryRun { get; init; }
        public string? Target { get; init; }
    }

    /// <summary>
    /// Bericht eines Ziels nach einem Lauf mit Wahl, mit dem ausführlichen Protokoll (null = nicht geschrieben). <paramref name="NotConfirmed"/>:
    /// das Ziel lief nicht, weil es noch nicht bestätigt ist (R4); der Bericht trägt dann nur die Meldung (Ergebnis Failed).
    /// </summary>
    public sealed record MirrorTargetReport(BackupTarget Target, RunReport Report, string? LogPath, bool NotConfirmed = false);
}
