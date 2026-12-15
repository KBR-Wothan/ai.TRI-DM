using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Führt die Läufe eines Prozesses aus (Konzept 5.1 „Laufsperre“): nacheinander, in der Reihenfolge der Anfragen, je Lauf mit der passenden
    /// Ausführung (<see cref="IJobRunner.Kind"/> = Art des Jobs). Wird ein Job angefragt, der hier schon läuft oder wartet, gibt es keinen zweiten
    /// Lauf: die Anfrage bekommt dasselbe Ergebnis (Namen ohne Groß-/Kleinschreibung) – aber nur bei gleichen Laufoptionen
    /// (<see cref="JobRunOptions"/>, E22); eine Anfrage mit anderen Optionen wird hinten angestellt, ein Probelauf bekommt nie das Ergebnis eines
    /// echten Laufs. Den Fortschritt bekommt die Anfrage, die den Lauf angestellt hat. Über Prozesse schützt die Laufsperre der Ausführung
    /// (<see cref="RunLock"/>): läuft der Job in einem anderen Prozess, ist das Ergebnis <see cref="RunOutcome.Busy"/> – das hinterlässt weder
    /// Protokoll noch Zustand und wird nur über das Ergebnis sichtbar (<see cref="Finished"/>, Rückgabewert der Kommandozeile).
    /// <para>Der Job wird erst gelesen, wenn sein Lauf beginnt (<see cref="JobStore.Get"/>): gibt es ihn nicht, ist das Ergebnis
    /// <see cref="RunOutcome.InvalidJob"/>, ohne Ausführung für seine Art ebenso; sind die Jobs nicht lesbar, <see cref="RunOutcome.Failed"/>. Ein
    /// Fehler der Ausführung wird zu <see cref="RunOutcome.Failed"/> – der Host arbeitet weiter.</para>
    /// <para>Abbruch: Wessen <c>ct</c> abbricht, der hört auf zu warten (<see cref="OperationCanceledException"/>); abgebrochen wird der Lauf erst,
    /// wenn niemand mehr auf ihn wartet; <see cref="Cancel"/> bricht die Läufe eines Jobs ab, <see cref="CancelAll"/> alle (Prozess endet).
    /// <see cref="Started"/> und <see cref="Finished"/> kommen paarweise auf einem Thread des Pools (die Oberfläche wechselt selbst auf ihren
    /// Thread); bei Abbruch meldet <see cref="Finished"/> ein Ergebnis „abgebrochen“
    /// (<see cref="RunOutcome.Failed"/>). Läufe und Dateizugriffe nie auf dem aufrufenden Thread.</para>
    /// </summary>
    public sealed class JobHost
    {
        readonly JobStore _store;
        readonly IJobRunner[] _runners;
        readonly object _sync = new();
        /// <summary>Die angefragten Läufe, die noch laufen oder warten (nur unter _sync); Schlüssel: Name ohne Groß-/Kleinschreibung und Optionen.</summary>
        readonly List<Entry> _entries = new();
        readonly Queue<Entry> _queue = new();
        bool _working;

        /// <summary>Ein angefragter Lauf: wartet in der Reihe oder läuft. <see cref="Progress"/>: von der Anfrage, die ihn angestellt hat.</summary>
        sealed class Entry(string name, RunReason reason, JobRunOptions options, IProgress<JobRunProgress>? progress)
        {
            public readonly string Name = name;
            public readonly RunReason Reason = reason;
            public readonly JobRunOptions Options = options;
            public readonly IProgress<JobRunProgress>? Progress = progress;
            public readonly TaskCompletionSource<RunResult> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public readonly CancellationTokenSource Cts = new();
            /// <summary>Wie viele Anfragen auf das Ergebnis warten (nur unter _sync).</summary>
            public int Waiters;

            /// <summary>Ein Lauf dieses Jobs (Name ohne Groß-/Kleinschreibung), mit beliebigen Optionen.</summary>
            public bool Is(string jobName) => string.Equals(Name, jobName, StringComparison.OrdinalIgnoreCase);

            /// <summary>Ein Lauf dieses Jobs mit genau diesen Optionen (E22).</summary>
            public bool Is(string jobName, JobRunOptions runOptions) => Is(jobName) && Options == runOptions;
        }

        /// <param name="store">Die Jobs des Einstellungsorts.</param>
        /// <param name="runners">Je Art eines Jobs eine Ausführung.</param>
        public JobHost(JobStore store, IReadOnlyList<IJobRunner> runners)
        {
            ArgumentNullException.ThrowIfNull(store);
            ArgumentNullException.ThrowIfNull(runners);
            _store = store;
            _runners = runners.ToArray();
        }

        /// <summary>Ein Lauf beginnt (Name des Jobs, wie angefragt). Auf einem Thread des Pools.</summary>
        public event Action<string>? Started;

        /// <summary>Ein Lauf ist zu Ende, mit seinem Ergebnis. Auf einem Thread des Pools.</summary>
        public event Action<string, RunResult>? Finished;

        /// <summary>
        /// Bricht alle Läufe dieses Hosts ab – den laufenden und die wartenden, gleich wer auf sie wartet (Infobereich endet). Wer wartet, bekommt
        /// <see cref="OperationCanceledException"/>; der laufende meldet <see cref="Finished"/> „abgebrochen“. Danach angefragte Läufe laufen normal.
        /// </summary>
        public void CancelAll()
        {
            List<Entry> all;
            lock (_sync)
            {
                all = _entries.ToList();
                _entries.Clear();
            }
            foreach (Entry e in all) e.Cts.Cancel();
        }

        /// <summary>
        /// Bricht die Läufe eines Jobs ab – den laufenden und die wartenden, mit allen Optionen, gleich wer auf sie wartet (Name ohne
        /// Groß-/Kleinschreibung). Wer wartet, bekommt <see cref="OperationCanceledException"/>; der laufende meldet <see cref="Finished"/>
        /// „abgebrochen“. True, wenn es einen solchen Lauf gab.
        /// </summary>
        public bool Cancel(string jobName)
        {
            ArgumentNullException.ThrowIfNull(jobName);
            List<Entry> hit;
            lock (_sync)
            {
                hit = _entries.Where(e => e.Is(jobName)).ToList();
                _entries.RemoveAll(e => e.Is(jobName));
            }
            foreach (Entry e in hit) e.Cts.Cancel();
            return hit.Count > 0;
        }

        /// <summary>Läuft oder wartet der Job in diesem Prozess (mit beliebigen Optionen)? (Läufe anderer Prozesse sieht nur die Laufsperre.)</summary>
        public bool IsBusy(string jobName)
        {
            ArgumentNullException.ThrowIfNull(jobName);
            lock (_sync) return _entries.Exists(e => e.Is(jobName));
        }

        /// <summary>
        /// Stellt einen echten Lauf aller Ziele an (<see cref="JobRunOptions.Default"/>, ohne Fortschritt) und liefert sein Ergebnis; siehe
        /// <see cref="RunAsync(string, RunReason, JobRunOptions, IProgress{JobRunProgress}?, CancellationToken)"/>.
        /// </summary>
        public Task<RunResult> RunAsync(string jobName, RunReason reason, CancellationToken ct)
            => RunAsync(jobName, reason, JobRunOptions.Default, null, ct);

        /// <summary>
        /// Stellt einen Lauf des Jobs mit <paramref name="options"/> an (siehe Klasse) und liefert sein Ergebnis. Läuft oder wartet der Job schon
        /// mit denselben Optionen, kommt kein zweiter Lauf dazu: das Ergebnis ist dasselbe (es gelten Auslöser und Fortschritt der ersten Anfrage).
        /// Ungültige Optionen (<see cref="JobRunOptions.Problem"/>) → <see cref="RunOutcome.InvalidJob"/> ohne Lauf. <paramref name="progress"/>
        /// wird auf dem Thread des Laufs gemeldet. <paramref name="ct"/> beendet nur das Warten dieser Anfrage.
        /// </summary>
        public Task<RunResult> RunAsync(string jobName, RunReason reason, JobRunOptions options, IProgress<JobRunProgress>? progress,
            CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(jobName);
            ArgumentNullException.ThrowIfNull(options);
            if (ct.IsCancellationRequested) return Task.FromCanceled<RunResult>(ct);
            if (options.Problem() is { } problem) return Task.FromResult(NotRun(RunOutcome.InvalidJob, problem));
            options = options.Normalized();
            Entry? e;
            bool start = false;
            lock (_sync)
            {
                e = _entries.Find(x => x.Is(jobName, options));
                if (e == null)
                {
                    e = new Entry(jobName, reason, options, progress);
                    _entries.Add(e);
                    _queue.Enqueue(e);
                    if (!_working) _working = start = true;
                }
                e.Waiters++;
            }
            if (start) _ = Task.Run(WorkAsync);
            return WaitAsync(e, ct);
        }

        Task<RunResult> WaitAsync(Entry e, CancellationToken ct) => ct.CanBeCanceled ? WaitOrLeaveAsync(e, ct) : e.Done.Task;

        /// <summary>
        /// Wartet auf das Ergebnis oder auf den Abbruch über <paramref name="ct"/>. Das Abmelden (<see cref="Leave"/>) geschieht im Rückruf des
        /// Abbruchs selbst – nicht nach dem Aufwachen des Wartenden, das (synchron im Abbruch fortgesetzt) den Rückruf sonst austragen könnte, bevor
        /// er lief.
        /// </summary>
        async Task<RunResult> WaitOrLeaveAsync(Entry e, CancellationToken ct)
        {
            var left = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using (ct.Register(() =>
            {
                Leave(e);
                left.TrySetResult();
            }))
            {
                Task first = await Task.WhenAny(e.Done.Task, left.Task).ConfigureAwait(false);
                if (first != e.Done.Task) throw new OperationCanceledException(ct);
            }
            return await e.Done.Task.ConfigureAwait(false);
        }

        /// <summary>Eine Anfrage wartet nicht mehr; war es die letzte, wird der Lauf abgebrochen (eine neue Anfrage stellt dann einen neuen an).</summary>
        void Leave(Entry e)
        {
            bool cancel;
            lock (_sync)
            {
                cancel = --e.Waiters == 0 && !e.Done.Task.IsCompleted;
                if (cancel) _entries.Remove(e);
            }
            if (cancel) e.Cts.Cancel();
        }

        /// <summary>Arbeitet die Reihe ab, einen Lauf nach dem anderen, bis sie leer ist.</summary>
        async Task WorkAsync()
        {
            while (true)
            {
                Entry e;
                lock (_sync)
                {
                    if (_queue.Count == 0)
                    {
                        _working = false;
                        return;
                    }
                    e = _queue.Dequeue();
                }
                if (e.Cts.IsCancellationRequested)
                {
                    e.Done.TrySetCanceled(e.Cts.Token);   // niemand wartet mehr, bevor er begann
                    continue;
                }
                Raise(() => Started?.Invoke(e.Name));
                AppLog.Info(@"Job „" + e.Name + @"“ beginnt (" + e.Reason + (e.Options.IsDefault ? "" : @", " + e.Options) + @")");
                var watch = Stopwatch.StartNew();
                RunResult? result = await RunOneAsync(e).ConfigureAwait(false);
                LogEnd(e.Name, result, watch.Elapsed);
                lock (_sync)
                {
                    _entries.Remove(e);
                }
                Raise(() => Finished?.Invoke(e.Name, result ?? NotRun(RunOutcome.Failed, L.T("Lauf abgebrochen."))));
                if (result != null) e.Done.TrySetResult(result);
                else e.Done.TrySetCanceled(e.Cts.Token);
            }
        }

        /// <summary>Ende eines Laufs ins Programmprotokoll: Ergebnis, Zahlen, Dauer; die Zusammenfassung nur, wenn er nicht gelang.</summary>
        static void LogEnd(string name, RunResult? r, TimeSpan took)
        {
            string head = @"Job „" + name + @"“ ";
            string secs = ((long)took.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture) + @" s";
            if (r == null)
            {
                AppLog.Info(head + @"abgebrochen nach " + secs);
                return;
            }
            string line = head + r.Outcome + @" nach " + secs + @": Transfer " + r.ToTransfer + @", Vorschläge " + r.Proposed + @", abgelegt "
                + r.AutoFiled + @", Fehler " + r.Errors + @", wartend " + r.Waiting + @", Tokens " + r.InputTokens + @"/" + r.OutputTokens
                + (r.InputUnreachable ? @", Eingang nicht erreichbar" : "");
            if (r.Outcome is RunOutcome.Failed or RunOutcome.InvalidJob) AppLog.Warn(line + @" – " + r.Summary);
            else AppLog.Info(line);
        }

        /// <summary>Ein Lauf: Job lesen, Ausführung wählen, ausführen. Null = abgebrochen.</summary>
        async Task<RunResult?> RunOneAsync(Entry e)
        {
            CancellationToken ct = e.Cts.Token;
            try
            {
                JobDefinition? job;
                try
                {
                    job = _store.Get(e.Name);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return NotRun(RunOutcome.Failed, L.F("Die Jobs ließen sich nicht lesen: {0}", ex.Message));
                }
                if (job == null) return NotRun(RunOutcome.InvalidJob, L.F("Den Job „{0}“ gibt es nicht.", e.Name));
                IJobRunner? runner = RunnerFor(job);
                if (runner == null) return NotRun(RunOutcome.InvalidJob, L.F("Für den Job „{0}“ gibt es hier keine Ausführung.", job.Name));
                return await runner.RunAsync(job, e.Reason, e.Options, e.Progress, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: ein Lauf ohne Fenster darf den Prozess (Infobereich) nie beenden; ins Ergebnis nur, was sicher ist
                Trace.TraceError(@"JobHost: " + ex.GetType().Name);
                return NotRun(RunOutcome.Failed, L.F("Lauf gescheitert: {0}", KiSafeMessage.For(ex, null)));
            }
        }

        /// <summary>Die Ausführung für die Art des Jobs (wie „art“ in seiner Datei), sonst null.</summary>
        IJobRunner? RunnerFor(JobDefinition job)
        {
            string? kind = KindOf(job.GetType());
            return kind == null ? null : Array.Find(_runners, r => string.Equals(r.Kind, kind, StringComparison.Ordinal));
        }

        static readonly ConcurrentDictionary<Type, string?> Kinds = new();

        /// <summary>Die Art eines Jobs: der Wert von „art“ aus <see cref="JsonDerivedTypeAttribute"/> an <see cref="JobDefinition"/>.</summary>
        internal static string? KindOf(Type t) => Kinds.GetOrAdd(t, type => typeof(JobDefinition)
            .GetCustomAttributes<JsonDerivedTypeAttribute>(false)
            .FirstOrDefault(a => a.DerivedType == type)?.TypeDiscriminator as string);

        /// <summary>Ein Ergebnis ohne Lauf: keine Zahlen, kein Protokoll, keine Ziele (leer).</summary>
        static RunResult NotRun(RunOutcome o, string summary) => new(o, 0, 0, 0, 0, 0, 0, 0, 0m, summary, null, Targets: []);

        /// <summary>Ereignisse: ein Fehler eines Empfängers hält die Reihe nicht an.</summary>
        static void Raise(Action a)
        {
            try { a(); }
            catch (Exception ex) { Trace.TraceError(@"JobHost: Ereignis warf " + ex.GetType().Name); }
        }
    }
}
