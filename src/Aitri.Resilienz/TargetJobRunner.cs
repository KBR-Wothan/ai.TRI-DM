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
    /// Führt einen Job mit Zielen aus – eine Fassung je Art (<see cref="Kind"/>): „spiegeln“ (<see cref="MirrorJob"/>, Daten verteilen, U4) oder
    /// „sichern“ (<see cref="BackupJobDefinition"/>, Daten sichern, U5). Je Ziel ein Lauf des übernommenen Sicherungskerns
    /// (<see cref="BackupRunner"/>): Spiegel-Ziele in der Ablageart „Spiegel“ (MirrorRunner: Ziel prüfen und an den Job binden, erst löschen, dann
    /// kopieren, am Ziel prüfen), Sicherungsziele als Zeitreise (aktuell / versionen, Ersetztes und Gelöschtes wandert nach „versionen“; das
    /// Protokoll kommt zusätzlich ans Ziel). Dazu wie jeder Job: Laufsperre und CSV-Protokoll im Job-Ordner, Zustand (letzter Lauf, Meldung). Das
    /// ausführliche Protokoll je Ziel und der Verlauf liegen im Datenordner der Sicherung (&lt;Einstellungsort&gt;\Sicherung).
    /// <para>Zeitreise ohne Fenster (F1): Einen Zielordner ohne Job-Kennung dieses Jobs übernimmt nur ein Lauf von Hand
    /// (<see cref="RunReason.Manual"/>); jeder andere lässt das Ziel unberührt mit <see cref="TargetOutcome.NotConfirmed"/> und dem Weg
    /// dorthin (<see cref="NotConfirmedText"/>) – so landen keine Daten auf einem fremden Laufwerk mit demselben Buchstaben. Ebenso legt ein Lauf
    /// ohne Fenster in einem verschlüsselten Ziel ohne gemerkte Bindung keine Sicherung an.</para>
    /// <para>Verschlüsselte Ziele (Spec 4.3, Review 1): je Ziel in dieser Reihenfolge – Notfallblatt bestätigt (sonst
    /// <see cref="TargetOutcome.NotConfirmed"/>, auch im Probelauf), restic vorhanden (sonst <see cref="TargetOutcome.Failed"/> „restic fehlt“),
    /// Kennwort über <see cref="IJobSecrets"/> lesbar (fehlt oder nicht lesbar: <see cref="TargetOutcome.PasswordMissing"/> mit je eigenem Text;
    /// ein Lesefehler: <see cref="TargetOutcome.Failed"/>). Erst dann bekommt der Kern das Ziel mit dem Kennwort (<see cref="RunOptions.Password"/>);
    /// vorher startet restic nie. Das Kennwort steht in keinem Protokoll, Verlauf oder Ergebnis.</para>
    /// <para>Laufoptionen (<see cref="JobRunOptions"/>, Spec 4.2): Probelauf (ändert nichts, auch nicht den Zustand des Jobs, und zählt nicht als
    /// Termin, E17), Abgleichlauf (vergleicht Quelle und Ziel vollständig; als Probelauf zählt er alles, was der Abgleich löschen würde, auch
    /// am Ziel von Hand Hinzugefügtes), ein einzelnes Ziel (Id oder Name; kein Termin des Jobs – nur die Zeilen seiner Ziele in der Meldung
    /// ändern sich). Ergebnis je Ziel (<see cref="RunResult.Targets"/>), Fortschritt alle 500 ms, Abbruch
    /// über das Token (das laufende Ziel bekommt „abgebrochen“, die übrigen beginnen nicht).</para>
    /// <para>Die rclone-Sperre je Benutzer gilt für den ganzen Job. Hält sie ein anderer Prozess, wartet ein von Hand gestarteter Lauf sichtbar
    /// (abbrechbar, E19); jeder andere endet sofort mit <see cref="RunOutcome.Busy"/> ohne Verlauf, Protokoll und Zustand – der Zeitplaner
    /// versucht es bald erneut. Lässt sich die Sperrdatei nicht öffnen, endet der Lauf mit dem Fehler statt zu warten.</para>
    /// <para>Erstlauf-Bestätigung (R4): Ein echter Lauf lehnt jedes Ziel ab, dessen Fingerabdruck nicht bestätigt ist
    /// (<see cref="TargetJob.IsConfirmed"/>) – gleich wer ihn auslöst, auch als Abgleich oder einzelnes Ziel: kein Aufruf des Sicherungskerns,
    /// kein Verlauf, eine Zeile im CSV-Protokoll, <see cref="TargetOutcome.NotConfirmed"/> und je Ziel eine Zeile „Name: …“ in der Meldung.
    /// Ein Probelauf bestätigt nie etwas und wird nur bei einem verschlüsselten Ziel ohne bestätigtes Notfallblatt abgelehnt.</para>
    /// </summary>
    public sealed class TargetJobRunner : IJobRunner
    {
        /// <summary>Die Arten in der Job-Datei („art“), die ein Lauf annehmen kann.</summary>
        public const string MirrorKind = @"spiegeln", BackupKind = @"sichern";

        /// <summary>Höchstens so viele Einträge in <see cref="TargetResult.PlannedDeletes"/> (Probelauf).</summary>
        public const int MaxPlannedDeletes = 20;

        /// <summary>Höchstens so viele geplante Änderungen in <see cref="TargetResult.Plan"/> (Probelauf).</summary>
        const int MaxPlanLines = 5000;

        /// <summary>Abstand der Fortschrittsmeldungen während eines Ziels.</summary>
        static readonly TimeSpan ProgressEvery = TimeSpan.FromMilliseconds(500);

        /// <summary>Abstand, in dem ein von Hand gestarteter Lauf erneut versucht, die Sperre je Benutzer zu bekommen (Tests: kürzer).</summary>
        internal static TimeSpan WaitPoll = TimeSpan.FromSeconds(2);

        /// <summary>
        /// Holt die Sperre je Benutzer; null = ein anderer Lauf hält sie. Ein Fehler beim Öffnen der Sperrdatei (Datenordner nicht anlegbar,
        /// Zugriff verweigert) kommt als Ausnahme – er heißt nicht „ein anderer Lauf läuft“. Tests: ersetzbar.
        /// </summary>
        internal static Func<IDisposable?> AcquireUserLock = BackupRunLock.TryAcquire;

        /// <summary>
        /// Nur für Tests: wird auf dem Thread des Laufs vor jedem Ziel aufgerufen (Job, wie er dem Lauf übergeben wurde; Id des Ziels). Statisch:
        /// Tests, die ihn setzen, gehören zur Sammlung „BackupPaths“.
        /// </summary>
        internal static Action<TargetJob, string>? BeforeTarget;

        static int _runningHere;

        /// <summary>
        /// Läufe mit Zielen (beider Arten) in diesem Prozess, die gerade laufen oder auf einen anderen Lauf warten (für
        /// <see cref="BackupStatus.BackupRunning"/>). Statisch: Tests, die es berühren, gehören zur nicht parallelen xUnit-Sammlung „BackupPaths“.
        /// </summary>
        public static int RunningHere => Volatile.Read(ref _runningHere);

        readonly JobStore _store;
        readonly string _kind;
        readonly IJobSecrets? _secrets;
        readonly Func<DateTime> _utcNow;

        /// <param name="store">Die Jobs (Ordner für Sperre, CSV-Protokoll und Zustand).</param>
        /// <param name="kind"><see cref="MirrorKind"/> oder <see cref="BackupKind"/>: der Lauf nimmt nur Jobs dieser Art an.</param>
        /// <param name="secrets">Kennwort je Job für verschlüsselte Ziele: die Fassung „sichern“ bekommt die Instanz, „spiegeln“ null (Spec 4.3).</param>
        /// <param name="utcNow">Uhr für den Beginn des Laufs (Tests); null = Systemuhr. Immer benannt übergeben.</param>
        public TargetJobRunner(JobStore store, string kind, IJobSecrets? secrets = null, Func<DateTime>? utcNow = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            if (kind != MirrorKind && kind != BackupKind) throw new ArgumentException(@"kind: " + kind, nameof(kind));
            _kind = kind;
            _secrets = secrets;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        /// <summary>Die Kennwörter verschlüsselter Ziele (Fassung „sichern“); null = ohne.</summary>
        public IJobSecrets? Secrets => _secrets;

        public string Kind => _kind;

        bool Mirrors => _kind == MirrorKind;

        /// <summary>Spalte „Schritt“ im CSV-Protokoll des Jobs.</summary>
        string Step => Mirrors ? @"Spiegeln" : @"Sichern";

        /// <summary>
        /// Macht die Jobs mit Zielen (beider Arten) von <paramref name="store"/> für die Zielprüfung jedes Laufs sichtbar
        /// (<see cref="BackupJobStore.OtherJobs"/>): kein Ziel darf im Ziel eines anderen Jobs liegen. Sind die Jobs nicht lesbar, zählen sie nicht.
        /// </summary>
        public static void Register(JobStore store)
        {
            ArgumentNullException.ThrowIfNull(store);
            BackupJobStore.OtherJobs = () =>
            {
                try { return store.All().OfType<TargetJob>().Select(ToBackupJob).ToList(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
            };
        }

        /// <summary>
        /// Der Auftrag des Sicherungskerns zu einem Job mit Zielen: dieselbe Id (ohne Bindestriche); die Ziele eines Spiegel-Jobs als „Spiegel“,
        /// die eines Sicherungs-Jobs als Zeitreise bzw. verschlüsselt (nach <see cref="JobTarget.Store"/>).
        /// </summary>
        public static BackupJob ToBackupJob(TargetJob j)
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
            foreach (JobSource s in j.Sources) b.Sources.Add(new BackupSource { Path = s.Path, Name = s.Name });
            foreach (JobTarget t in j.Targets)
                b.Targets.Add(new BackupTarget
                {
                    Id = t.Id,
                    Name = t.Name,
                    Path = t.Path,
                    Kind = (TargetKind)(int)t.Kind,
                    Remote = t.Remote,
                    Mode = ModeOf(j, t),
                });
            BackupJobStore.Normalize(b);
            return b;
        }

        /// <summary>Ablageart im Kern: Spiegel-Jobs immer Spiegel; „sichern“ nach der Ablage des Ziels – eine unbekannte nie still als Zeitreise.</summary>
        static StoreMode ModeOf(TargetJob j, JobTarget t)
        {
            if (j is MirrorJob) return StoreMode.Mirror;
            return t.Store switch
            {
                TargetStore.TimeTravel => StoreMode.TimeTravel,
                TargetStore.Encrypted => StoreMode.Encrypted,
                _ => throw new NotSupportedException(@"TargetStore " + t.Store),
            };
        }

        /// <summary>
        /// Das Ziel, das <paramref name="idOrName"/> meint: erst nach Id, dann nach Name, beides ohne Groß-/Kleinschreibung und ohne Leerraum am
        /// Rand. null = gibt es nicht (auch bei leerer Angabe).
        /// </summary>
        public static JobTarget? FindTarget(TargetJob job, string? idOrName)
        {
            ArgumentNullException.ThrowIfNull(job);
            if (string.IsNullOrWhiteSpace(idOrName)) return null;
            string s = idOrName.Trim();
            return job.Targets.FirstOrDefault(t => string.Equals(t.Id, s, StringComparison.OrdinalIgnoreCase))
                ?? job.Targets.FirstOrDefault(t => string.Equals(t.Name, s, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Wartet für mindestens ein Ziel ein Abgleich? Das ist so, wenn ein Abgleichlauf abgebrochen wurde (der Kern hinterlässt dann seine
        /// Marke, der nächste Lauf gleicht ab). Liest Dateien.
        /// </summary>
        public static bool FullPending(TargetJob job)
        {
            ArgumentNullException.ThrowIfNull(job);
            string id = job.Id.ToString(@"N");
            return job.Targets.Any(t => File.Exists(Path.Combine(BackupPaths.DataDir, @"stand", id, t.Id, BackupRunner.FullMark)));
        }

        public Task<RunResult> RunAsync(JobDefinition job, RunReason reason, CancellationToken ct)
            => RunAsync(job, reason, JobRunOptions.Default, null, ct);

        /// <summary>
        /// Ein Lauf mit Optionen und Fortschritt (siehe Klasse). Ungültige Optionen, ein unbekanntes Ziel, ein ungültiger Job, ein Job, der gerade
        /// läuft, oder (außer von Hand) eine belegte Sperre je Benutzer enden ohne Lauf mit leerer Liste <see cref="RunResult.Targets"/>.
        /// Abbruch: <see cref="OperationCanceledException"/>. Läuft im Hintergrund.
        /// </summary>
        public Task<RunResult> RunAsync(JobDefinition job, RunReason reason, JobRunOptions options, IProgress<JobRunProgress>? progress,
            CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(job);
            ArgumentNullException.ThrowIfNull(options);
            TargetJob? m = Mirrors ? job as MirrorJob : job as BackupJobDefinition;
            if (m == null)
                return Task.FromResult(NotRun(RunOutcome.InvalidJob, Mirrors ? L.F("„{0}“ ist kein Job zum Spiegeln.", job.Name)
                    : L.F("„{0}“ ist kein Job zum Sichern.", job.Name)));
            if (options.Problem() is { } bad) return Task.FromResult(NotRun(RunOutcome.InvalidJob, bad));
            // schon vor dem Start des Hintergrund-Threads zählen: wer gleich danach fragt (BackupStatus.BackupRunning), sieht den Lauf
            Interlocked.Increment(ref _runningHere);
            return Task.Run(() =>
            {
                try { return Run(m, reason, options, progress, ct); }
                finally { Interlocked.Decrement(ref _runningHere); }
            }, CancellationToken.None);
        }

        RunResult Run(TargetJob j, RunReason reason, JobRunOptions options, IProgress<JobRunProgress>? progress, CancellationToken ct)
        {
            string? problem = j.Problem();
            if (problem != null) return NotRun(RunOutcome.InvalidJob, problem);

            BackupJob job = ToBackupJob(j);
            List<BackupTarget> targets = job.Targets;
            if (!string.IsNullOrWhiteSpace(options.TargetId))
            {
                JobTarget? one = FindTarget(j, options.TargetId);
                BackupTarget? bt = one == null ? null : job.Targets.FirstOrDefault(t => string.Equals(t.Id, one.Id, StringComparison.OrdinalIgnoreCase));
                if (bt == null) return NotRun(RunOutcome.InvalidJob, L.F("Ziel nicht gefunden: {0}", options.TargetId.Trim()));
                targets = [bt];
            }
            // ein einzelnes Ziel eines Jobs mit mehreren Zielen ist kein Termin des Jobs
            bool single = targets.Count < job.Targets.Count;
            RunKind kind = options.DryRun ? RunKind.DryRun : options.Full ? RunKind.Full : RunKind.Regular;

            // R4: unbestätigte Ziele eines echten Laufs (Fingerabdruck aus dem Job, wie er diesem Lauf übergeben wurde); ein verschlüsseltes Ziel
            // ohne bestätigtes Notfallblatt läuft auch als Probelauf nicht (er läse das Ziel mit dem Kennwort)
            var prints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var refusedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var byId = new Dictionary<string, JobTarget>(StringComparer.OrdinalIgnoreCase);
            foreach (JobTarget mt in j.Targets)
            {
                byId[mt.Id] = mt;
                prints[mt.Id] = j.Fingerprint(mt);
                bool sheet = j is BackupJobDefinition && mt.Store == TargetStore.Encrypted;
                if ((!options.DryRun || sheet) && !j.IsConfirmed(mt)) refusedIds.Add(mt.Id);
            }
            // verschlüsselte Ziele: restic und Kennwort vor jedem Blick aufs Ziel (Spec 4.3); was fehlt, endet ohne Aufruf des Kerns
            var stops = new Dictionary<string, RunReport>(StringComparer.OrdinalIgnoreCase);
            string? password = null;
            foreach (BackupTarget t in targets)
                if (t.Mode == StoreMode.Encrypted && !refusedIds.Contains(t.Id) && Ready(job, t, j.Id, ref password) is { } stop) stops[t.Id] = stop;
            // läuft kein Ziel (alle abgelehnt), braucht es die Sperre je Benutzer nicht
            bool anyRuns = targets.Any(t => !refusedIds.Contains(t.Id) && !stops.ContainsKey(t.Id));

            string jobDir = _store.DirOf(j.Name);
            IDisposable? runLock;
            IDisposable? userLock = null;
            RunLog log;
            DateTime start = _utcNow();
            try
            {
                runLock = RunLock.TryAcquire(jobDir);
                if (runLock == null) return NotRun(RunOutcome.Busy, L.F("Der Job „{0}“ läuft gerade – dieser Lauf entfällt.", j.Name));
                try
                {
                    // Sperre je Benutzer für den ganzen Job. Hält sie ein anderer Prozess und wurde der Lauf nicht von Hand gestartet: Busy
                    // ohne Lauf, Verlauf, Protokoll und Zustand – der Termin bleibt offen, der Zeitplaner versucht es bald erneut (E19)
                    if (anyRuns)
                    {
                        userLock = AcquireUserLock();
                        if (userLock == null && reason != RunReason.Manual)
                        {
                            runLock.Dispose();
                            return NotRun(RunOutcome.Busy, L.T("Gerade läuft ein anderer Lauf (z. B. über die Kommandozeile) – dieser Lauf entfällt."));
                        }
                    }
                    try { log = new RunLog(jobDir, start.ToLocalTime()); }
                    catch
                    {
                        userLock?.Dispose();
                        throw;
                    }
                }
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

            // die Sperre je Benutzer wird frei, wie immer der Lauf endet (auch wenn schon die erste Protokollzeile scheitert)
            var user = new LockHolder { Lock = userLock };
            using (runLock)
            using (log)
            using (user)
            {
                string how = kind switch
                {
                    RunKind.DryRun when options.Full => reason.Text() + @" – " + L.T("Probelauf") + @", " + L.T("Abgleichlauf"),
                    RunKind.DryRun => reason.Text() + @" – " + L.T("Probelauf"),
                    RunKind.Full => reason.Text() + @" – " + L.T("Abgleichlauf"),
                    _ => reason.Text(),
                };
                if (single) how += @", " + L.F("nur Ziel „{0}“", Display(targets[0]));
                log.Add("", Step, L.T("gestartet"), how);

                // von Hand gestartet und die Sperre ist belegt: sichtbar warten (abbrechbar)
                if (anyRuns && user.Lock == null)
                {
                    try { user.Lock = WaitForUserLock(targets.Count, progress, ct, log); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        string why = L.F("Der Lauf ließ sich nicht beginnen: {0}", e.Message);
                        log.Add("", Step, L.T("beendet"), why);
                        return NotRun(RunOutcome.Failed, why);
                    }
                }
                // Schlussprüfung A-M1: unter der Laufsperre zählt der gespeicherte Kennwortstand. Wurde das Kennwort gewechselt, nachdem der
                // übergebene Job gelesen wurde (der Wechsel hält dieselbe Sperre), ist dessen Bestätigung veraltet: kein verschlüsseltes Ziel läuft
                // (sonst entfernte der Lauf den alten Schlüssel, bevor das neue Blatt bestätigt ist)
                if (j is BackupJobDefinition bj && targets.Any(t => t.Mode == StoreMode.Encrypted && !refusedIds.Contains(t.Id)) && StampChanged(bj))
                    foreach (BackupTarget t in targets.Where(t => t.Mode == StoreMode.Encrypted))
                    {
                        refusedIds.Add(t.Id);
                        stops.Remove(t.Id);
                    }
                IDisposable? heldLock = user.Lock;
                var reports = new List<(BackupTarget Target, RunReport Report)>();
                var refused = new List<(BackupTarget Target, string Text)>();
                var results = new List<TargetResult>();
                // F1: nur ein Lauf von Hand übernimmt einen Zielordner ohne Job-Kennung bzw. Bindung – und auch er nicht mit NoClaim (das Fenster
                // fragt dann erst nach, Ruling T3)
                var o = new RunOptions { DryRun = options.DryRun, Full = options.Full, MayClaim = reason == RunReason.Manual && !options.NoClaim };
                for (int i = 0; i < targets.Count; i++)
                {
                    BackupTarget t = targets[i];
                    if (ct.IsCancellationRequested) Cancelled(log, ct);
                    BeforeTarget?.Invoke(j, t.Id);
                    string print = prints.TryGetValue(t.Id, out string? fp) ? fp : "";
                    if (refusedIds.Contains(t.Id))
                    {
                        Refuse(t, NotConfirmedText(j, byId[t.Id]), i, targets.Count, print, log, refused, results, progress);
                        continue;
                    }
                    RunReport rep;
                    if (stops.TryGetValue(t.Id, out RunReport? stopped))
                        rep = stopped;   // verschlüsselt ohne restic oder Kennwort: ohne Aufruf des Kerns, sonst wie ein Lauf (Protokoll, Verlauf)
                    else
                    {
                        var p = new Progress();
                        o.Password = t.Mode == StoreMode.Encrypted ? password : null;
                        try
                        {
                            using (ct.Register(() => p.Cancel = true))
                            using (new Reporter(progress, p, Display(t), i + 1, targets.Count))
                                rep = BackupRunner.Run(job, t, o, p, heldLock);
                        }
                        finally { o.Password = null; }
                    }
                    if (rep.Unclaimed)
                    {
                        // F1: Zielordner ohne Job-Kennung bzw. Bindung, Lauf ohne Fenster – wie ein unbestätigtes Ziel (nichts geändert, kein Verlauf)
                        Refuse(t, NotSetUpText(byId[t.Id]), i, targets.Count, print, log, refused, results, progress);
                        continue;
                    }
                    string? detail = null;
                    try { detail = BackupLog.WriteLocal(rep); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Add(t.Name, Step, L.T("Protokoll nicht geschrieben"), e.Message); }
                    // Zeitreise: das Protokoll auch ans Ziel (_archivemanager/protokolle); Spiegel und verschlüsselte Ziele nie (WriteTarget prüft
                    // die Ablage selbst). Scheitert es, bleibt das Ergebnis – eine Zeile im CSV-Protokoll
                    if (t.Mode == StoreMode.TimeTravel)
                    {
                        try { BackupLog.WriteTarget(rep, t); }
                        catch (Exception e) when (e is not OutOfMemoryException)
                        {
                            log.Add(t.Name, Step, L.T("Protokoll am Ziel nicht geschrieben"), e.Message);
                        }
                    }
                    // Art laut Kern: er gleicht auch ohne Option ab (erster Lauf, Marke eines abgebrochenen oder angeforderten Abgleichs)
                    RunKind done = options.DryRun ? RunKind.DryRun : rep.Full ? RunKind.Full : RunKind.Regular;
                    try { RunHistory.Append(job.Id, t.Id, done, rep, detail); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Add(t.Name, Step, L.T("Verlauf nicht geschrieben"), e.Message); }
                    log.Add(t.Name, Step, BackupLog.ResultText(rep.Result), Reason(rep), target: detail ?? "");
                    // Schlussmeldung des Ziels: sein Ergebnis und alle Bytes (bei kleinen Läufen kam der Takt sonst nie)
                    Report(progress, new JobRunProgress(Display(t), i + 1, targets.Count, BackupLog.ResultText(rep.Result), rep.Bytes, rep.Bytes,
                        null, false));
                    if (rep.Cancelled && ct.IsCancellationRequested) Cancelled(log, ct);
                    reports.Add((t, rep));
                    results.Add(ToResult(t, rep, detail, options.DryRun, print));
                }

                RunResult result = Result(reports, log.Path, refused, results);
                log.Add("", Step, L.T("beendet"), result.Outcome.ToString());
                // Probelauf: der Zustand des Jobs (letzter Lauf, Meldung) bleibt, wie er ist, und der Termin offen (E17). Ein einzelnes Ziel
                // ist kein Termin des Jobs: nur sein Anteil an der Meldung ändert sich
                if (!options.DryRun)
                {
                    if (single) SaveTargetStatus(jobDir, reports, refused, log);
                    else SaveStatus(jobDir, start, result, Notice(reports, refused), log);
                }
                return result;
            }
        }

        /// <summary>
        /// Vorprüfung eines (bestätigten) verschlüsselten Ziels, ohne restic zu starten: restic vorhanden, dann das Kennwort des Jobs lesbar
        /// (einmal je Lauf gelesen, in <paramref name="password"/>). null = bereit; sonst der Bericht, mit dem das Ziel endet –
        /// <see cref="BackupResult.Failed"/> (restic fehlt, Kennwort gerade nicht lesbar: Datei gesperrt, Zugriff verweigert) oder
        /// <see cref="BackupResult.PasswordMissing"/> (fehlt bzw. auf diesem Rechner nicht lesbar – nie überschrieben).
        /// </summary>
        RunReport? Ready(BackupJob job, BackupTarget t, Guid jobId, ref string? password)
        {
            RunReport Stop(BackupResult r, string text)
            {
                var rep = new RunReport { JobId = job.Id, JobName = job.Name, TargetId = t.Id, TargetName = t.Name, Start = DateTime.Now, Result = r };
                rep.Errors.Add(text);
                rep.End = rep.Start;
                return rep;
            }

            string restic = BackupPaths.Restic;
            if (!File.Exists(restic)) return Stop(BackupResult.Failed, L.F("restic fehlt: {0}", restic));
            if (password != null) return null;
            if (_secrets == null) return Stop(BackupResult.PasswordMissing, ResticRunner.PasswordMissingText);
            JobSecret secret;
            try { secret = _secrets.Read(jobId); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // gerade nicht lesbar ist kein Verlust: kein „Kennwort fehlt“, nichts ersetzt
                return Stop(BackupResult.Failed, L.F("Das Kennwort des Jobs ließ sich gerade nicht lesen: {0}", e.Message));
            }
            switch (secret.State)
            {
                case SecretState.Ok when !string.IsNullOrEmpty(secret.Value):
                    password = secret.Value;
                    return null;
                case SecretState.Unreadable: return Stop(BackupResult.PasswordMissing, ResticRunner.PasswordUnreadableText);
                default: return Stop(BackupResult.PasswordMissing, ResticRunner.PasswordMissingText);
            }
        }

        /// <summary>
        /// Steht im gespeicherten Job (gleiche Id) ein anderer Kennwortstand als im übergebenen <paramref name="j"/>? Unter der Laufsperre
        /// aufgerufen. Nicht lesbar oder nicht gespeichert: false (wie bisher zählt dann der übergebene Job).
        /// </summary>
        bool StampChanged(BackupJobDefinition j)
        {
            try
            {
                // über die Id, nicht den Namen: auch ein inzwischen umbenannter Job wird gefunden (Review 0.8.1 M5)
                return _store.All().OfType<BackupJobDefinition>().FirstOrDefault(x => x.Id == j.Id) is { } s
                    && !string.Equals(s.SecretStamp ?? "", j.SecretStamp ?? "", StringComparison.Ordinal);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>Hält die Sperre je Benutzer, auch eine erst nach dem Warten geholte; Dispose gibt sie frei.</summary>
        sealed class LockHolder : IDisposable
        {
            public IDisposable? Lock;

            public void Dispose()
            {
                Lock?.Dispose();
                Lock = null;
            }
        }

        /// <summary>Protokolliert den Abbruch und wirft <see cref="OperationCanceledException"/>.</summary>
        void Cancelled(RunLog log, CancellationToken ct)
        {
            log.Add("", Step, L.T("abgebrochen"), L.T("Was erledigt ist, bleibt; der nächste Lauf setzt fort."));
            throw new OperationCanceledException(ct);
        }

        /// <summary>Meldet Fortschritt; eine fehlerhafte Anzeige darf den Lauf nicht beenden.</summary>
        static void Report(IProgress<JobRunProgress>? to, JobRunProgress value)
        {
            if (to == null) return;
            try { to.Report(value); }
            catch (Exception e) when (e is not OutOfMemoryException) { }
        }

        /// <summary>
        /// Wartet als von Hand gestarteter Lauf, bis ein anderer Prozess die Sperre je Benutzer freigibt: alle <see cref="WaitPoll"/> erneut
        /// versuchen, Fortschritt „wartet auf anderen Lauf“, abbrechbar (dann ohne Änderung abgebrochen, E19). Lässt sich die Sperrdatei nicht
        /// öffnen (kein anderer Lauf, sondern ein Fehler): IOException bzw. UnauthorizedAccessException statt endlos zu warten.
        /// </summary>
        IDisposable WaitForUserLock(int count, IProgress<JobRunProgress>? progress, CancellationToken ct, RunLog log)
        {
            log.Add("", Step, L.T("wartet auf anderen Lauf"), "");
            while (true)
            {
                Report(progress, new JobRunProgress("", 0, count, L.T("wartet auf anderen Lauf"), 0, 0, null, true));
                if (ct.WaitHandle.WaitOne(WaitPoll)) Cancelled(log, ct);
                IDisposable? held = AcquireUserLock();
                if (held != null) return held;
            }
        }

        /// <summary>Meldet den Fortschritt eines Ziels sofort und dann alle 500 ms aus dem <see cref="Progress"/> des Kerns; nach Dispose nie mehr.</summary>
        sealed class Reporter : IDisposable
        {
            readonly IProgress<JobRunProgress>? _to;
            readonly Progress _p;
            readonly string _name;
            readonly int _index, _count;
            readonly object _gate = new();
            readonly Timer? _timer;
            bool _done;

            public Reporter(IProgress<JobRunProgress>? to, Progress p, string name, int index, int count)
            {
                _to = to;
                _p = p;
                _name = name;
                _index = index;
                _count = count;
                if (to == null) return;
                Send();
                _timer = new Timer(_ => Send(), null, ProgressEvery, ProgressEvery);
            }

            void Send()
            {
                lock (_gate)
                {
                    if (_done) return;
                    ProgressAmounts a = _p.Amounts();
                    Report(_to, new JobRunProgress(_name, _index, _count, _p.Text ?? "", a.Known ? a.Done : 0, a.Known ? a.Total : 0,
                        a.Known ? a.Remaining : null, false));
                }
            }

            public void Dispose()
            {
                lock (_gate) _done = true;
                _timer?.Dispose();
            }
        }

        /// <summary>
        /// Das Ergebnis eines Ziels für <see cref="RunResult.Targets"/>. Im Probelauf zählt als gelöscht, was er mit „- “ plant (auch alte
        /// Schreibweisen umbenannter Dateien), dazu die ersten Löschungen und die Zeilen für die Anzeige (Fehler, Warnungen, geplante Änderungen).
        /// </summary>
        static TargetResult ToResult(BackupTarget t, RunReport rep, string? logPath, bool dryRun, string fingerprint)
        {
            if (!dryRun)
                return new TargetResult(t.Id, Display(t), ToOutcome(rep.Result, rep.Cancelled), rep.New, rep.Changed, rep.Deleted, rep.Corrected,
                    rep.Bytes, Reason(rep), logPath, Fingerprint: fingerprint);
            var deletes = rep.Planned.Where(l => l.StartsWith(@"- ", StringComparison.Ordinal)).Select(l => l[2..]).ToList();
            var plan = new List<string>();
            plan.AddRange(rep.Errors.Select(e => L.F("! {0}", e)));
            plan.AddRange(rep.Warnings.Select(e => L.F("! {0}", e)));
            plan.AddRange(rep.Planned.Take(MaxPlanLines));
            if (rep.Planned.Count > MaxPlanLines) plan.Add(L.F("… und {0} weitere", rep.Planned.Count - MaxPlanLines));
            return new TargetResult(t.Id, Display(t), ToOutcome(rep.Result, rep.Cancelled), rep.New, rep.Changed, deletes.Count, rep.Corrected,
                rep.Bytes, Reason(rep), logPath, deletes.Take(MaxPlannedDeletes).ToList(), fingerprint, plan);
        }

        /// <summary>Ergebnis eines Ziels aus dem Ergebnis des Sicherungskerns; ein abgebrochener Lauf ist <see cref="TargetOutcome.Cancelled"/>.</summary>
        public static TargetOutcome ToOutcome(BackupResult r, bool cancelled)
        {
            if (cancelled) return TargetOutcome.Cancelled;
            return r switch
            {
                BackupResult.Ok => TargetOutcome.Ok,
                BackupResult.Warnings => TargetOutcome.Warnings,
                BackupResult.TargetUnreachable => TargetOutcome.Unreachable,
                BackupResult.AuthExpired => TargetOutcome.AuthExpired,
                BackupResult.AuthMissing => TargetOutcome.AuthMissing,
                BackupResult.QuotaFull => TargetOutcome.QuotaFull,
                BackupResult.Blocked => TargetOutcome.Blocked,
                BackupResult.AlreadyRunning => TargetOutcome.AlreadyRunning,
                BackupResult.PasswordMissing => TargetOutcome.PasswordMissing,
                BackupResult.RepoMismatch => TargetOutcome.RepoMismatch,
                _ => TargetOutcome.Failed,
            };
        }

        /// <summary>
        /// Das Ergebnis des Sicherungskerns zu einem Ergebnis je Ziel (für Rückgabewerte und Texte des Kerns); nicht bestätigt und abgebrochen
        /// zählen als gescheitert.
        /// </summary>
        public static BackupResult ToBackupResult(TargetOutcome o) => o switch
        {
            TargetOutcome.Ok => BackupResult.Ok,
            TargetOutcome.Warnings => BackupResult.Warnings,
            TargetOutcome.Unreachable => BackupResult.TargetUnreachable,
            TargetOutcome.AuthExpired => BackupResult.AuthExpired,
            TargetOutcome.AuthMissing => BackupResult.AuthMissing,
            TargetOutcome.QuotaFull => BackupResult.QuotaFull,
            TargetOutcome.Blocked => BackupResult.Blocked,
            TargetOutcome.AlreadyRunning => BackupResult.AlreadyRunning,
            TargetOutcome.PasswordMissing => BackupResult.PasswordMissing,
            TargetOutcome.RepoMismatch => BackupResult.RepoMismatch,
            _ => BackupResult.Failed,
        };

        /// <summary>Das Ergebnis eines Ziels als Text (wie im Protokoll des Kerns; „nicht bestätigt“, „abgebrochen“).</summary>
        public static string OutcomeText(TargetOutcome o) => o switch
        {
            TargetOutcome.NotConfirmed => L.T("nicht bestätigt"),
            TargetOutcome.Cancelled => L.T("abgebrochen"),
            _ => BackupLog.ResultText(ToBackupResult(o)),
        };

        /// <summary>
        /// Warum ein Ziel nicht lief (<see cref="TargetOutcome.NotConfirmed"/>), mit dem Weg dorthin: Spiegel – noch nicht bestätigt (R4);
        /// verschlüsselt – Notfallblatt nicht bestätigt; Zeitreise – der Zielordner ist noch nicht für den Job eingerichtet oder nicht
        /// wiedererkannt, ein Lauf ohne Fenster übernimmt ihn nicht (F1).
        /// </summary>
        public static string NotConfirmedText(TargetJob job, JobTarget t)
        {
            ArgumentNullException.ThrowIfNull(job);
            ArgumentNullException.ThrowIfNull(t);
            string name = TargetJob.DisplayName(t);
            if (job is MirrorJob)
                return L.F("Das Ziel „{0}“ ist noch nicht bestätigt. Einmal im Fenster „Spiegeln (Daten verteilen)“ mit „Jetzt ausführen“ starten und den Probelauf bestätigen.", name);
            if (t.Store == TargetStore.Encrypted)
                return L.F("Das Notfallblatt für das Ziel „{0}“ ist noch nicht bestätigt. Im Fenster „Daten sichern“ das Notfallblatt erzeugen und bestätigen.", name);
            return NotSetUpText(t);
        }

        /// <summary>
        /// Ein Zielordner ohne Kennung bzw. gemerkte Bindung dieses Jobs, den ein Lauf ohne Fenster nicht übernimmt (F1; Zeitreise und
        /// verschlüsselt), mit dem Weg dorthin.
        /// </summary>
        static string NotSetUpText(JobTarget t) =>
            L.F("Das Ziel „{0}“ ist noch nicht eingerichtet oder nicht wiedererkannt (z. B. ein anderes Laufwerk mit demselben Buchstaben). Einmal von Hand im Fenster „Daten sichern“ mit „Jetzt ausführen“ starten.", TargetJob.DisplayName(t));

        /// <summary>Ein abgelehntes Ziel (<see cref="TargetOutcome.NotConfirmed"/>): Zeile im CSV-Protokoll, Meldung, Ergebnis, Fortschritt.</summary>
        void Refuse(BackupTarget t, string why, int i, int count, string print, RunLog log, List<(BackupTarget Target, string Text)> refused,
            List<TargetResult> results, IProgress<JobRunProgress>? progress)
        {
            log.Add(t.Name, Step, L.T("nicht bestätigt"), why);
            refused.Add((t, why));
            results.Add(new TargetResult(t.Id, Display(t), TargetOutcome.NotConfirmed, 0, 0, 0, 0, 0, why, null, Fingerprint: print));
            Report(progress, new JobRunProgress(Display(t), i + 1, count, L.T("nicht bestätigt"), 0, 0, null, false));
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
        /// zählen dann nicht als Termin (<see cref="RunResult.InputUnreachable"/>), der Zeitplaner versucht es bald erneut. Abgelehnte Ziele
        /// (<paramref name="refused"/>, R4, E16): alle betrachteten abgelehnt → InvalidJob; ein Teil → mindestens DoneWithErrors; je ein Fehler.
        /// <paramref name="targets"/>: das Ergebnis je Ziel (<see cref="RunResult.Targets"/>; null = leer).
        /// </summary>
        internal static RunResult Result(IReadOnlyList<(BackupTarget Target, RunReport Report)> reports, string? logPath,
            IReadOnlyList<(BackupTarget Target, string Text)>? refused = null, IReadOnlyList<TargetResult>? targets = null)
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
            return new RunResult(outcome, 0, 0, 0, errors, 0, 0, 0, null, string.Join(Environment.NewLine, lines), logPath, unreachable,
                targets ?? []);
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

        /// <summary>Der angezeigte Name eines Ziels (<see cref="TargetJob.DisplayName(string, string)"/>).</summary>
        static string Display(BackupTarget t) => TargetJob.DisplayName(t.Name ?? "", t.Path ?? "");

        /// <summary>Zustand des Jobs: letzter Lauf (nicht bei unerreichbarem Ziel), Ergebnis, Meldung bei Fehlern.</summary>
        void SaveStatus(string jobDir, DateTime start, RunResult r, string notice, RunLog log)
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

        /// <summary>
        /// Zustand des Jobs nach dem echten Lauf eines einzelnen Ziels: kein Termin – letzter Lauf, Ergebnis und Zusammenfassung des Jobs bleiben;
        /// in der Meldung ersetzt dieser Lauf nur die Zeilen seiner Ziele (<see cref="MergeNotice"/>), auch „nicht bestätigt“.
        /// </summary>
        void SaveTargetStatus(string jobDir, IReadOnlyList<(BackupTarget Target, RunReport Report)> reports,
            IReadOnlyList<(BackupTarget Target, string Text)> refused, RunLog log)
        {
            if (reports.Count == 0 && refused.Count == 0) return;
            try
            {
                JobStatus.Update(jobDir, s =>
                {
                    string old = s.Notice ?? "";
                    var ran = reports.Select(x => Display(x.Target)).Concat(refused.Select(x => Display(x.Target)));
                    string merged = MergeNotice(old, ran, Notice(reports, refused));
                    if (merged.Length == 0) s.Notified = true;
                    else if (Lines(merged).Except(Lines(old), StringComparer.Ordinal).Any()) s.Notified = false;   // etwas Neues zu melden
                    s.Notice = merged;
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log.Add("", Step, L.T("Zustand nicht gespeichert"), e.Message);
            }
        }

        /// <summary>
        /// Meldung nach dem Lauf einzelner Ziele: die Zeilen der übrigen Ziele aus <paramref name="old"/> bleiben, die Zeilen der gelaufenen
        /// Ziele (<paramref name="ran"/>, „Name: …“) ersetzt <paramref name="fresh"/>.
        /// </summary>
        internal static string MergeNotice(string old, IEnumerable<string> ran, string fresh)
        {
            var prefixes = ran.Select(n => n + @": ").ToList();
            var keep = Lines(old).Where(l => !prefixes.Any(p => l.StartsWith(p, StringComparison.Ordinal)));
            return string.Join(Environment.NewLine, keep.Concat(Lines(fresh)));
        }

        static IEnumerable<string> Lines(string s) =>
            (s ?? "").Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0);

        /// <summary>Ende ohne Lauf: keine Ziele, leere Liste.</summary>
        static RunResult NotRun(RunOutcome o, string summary) => new(o, 0, 0, 0, 0, 0, 0, 0, null, summary, null, Targets: []);
    }
}
