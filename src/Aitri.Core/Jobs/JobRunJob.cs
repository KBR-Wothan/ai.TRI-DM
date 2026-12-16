using System;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Ein Lauf eines Jobs als Auftrag der Warteschlange („{Job}: Lauf“, „{Job}: Probelauf“, „{Job}: Abgleichlauf“, für ein einzelnes Ziel mit
    /// dessen Id in Klammern), ausgeführt über den <see cref="JobHost"/> dieses Prozesses (läuft der Job dort schon mit denselben Optionen, ist es
    /// derselbe Lauf). Den Fortschritt des Laufs (Ziel x/y, Bytes) zeigt der Auftrag; Geschwindigkeit und Restzeit rechnet die Warteschlange.
    /// Abbrechen in der Warteschlange beendet das Warten; den Lauf selbst, wenn niemand sonst auf ihn wartet. Ergebnis: <see cref="Result"/>.
    /// Alles erledigt → Done; gelaufen, aber nicht alles (Fehler, Benennung entfallen) oder „läuft schon“ → DoneWithIssues mit der
    /// Zusammenfassung; nicht gelaufen (ungültig, gescheitert) → Failed mit der Zusammenfassung.
    /// </summary>
    public sealed class JobRunJob : Job
    {
        readonly JobHost _host;
        readonly string _jobName;
        readonly RunReason _reason;
        readonly JobRunOptions _options;
        RunResult? _result;

        /// <param name="options">Wie der Lauf laufen soll; null = <see cref="JobRunOptions.Default"/>.</param>
        public JobRunJob(JobHost host, string jobName, RunReason reason, JobRunOptions? options = null)
        {
            ArgumentNullException.ThrowIfNull(host);
            ArgumentNullException.ThrowIfNull(jobName);
            _host = host;
            _jobName = jobName;
            _reason = reason;
            _options = options ?? JobRunOptions.Default;
        }

        /// <summary>Die Optionen des Laufs.</summary>
        public JobRunOptions Options => _options;

        /// <summary>„{Job}: Lauf“, „{Job}: Probelauf“ oder „{Job}: Abgleichlauf“; für ein einzelnes Ziel mit „ ({Ziel})“.</summary>
        public override string Title
        {
            get
            {
                string? target = string.IsNullOrWhiteSpace(_options.TargetId) ? null : _options.TargetId.Trim();
                if (_options.DryRun) return target == null ? L.F("{0}: Probelauf", _jobName) : L.F("{0}: Probelauf ({1})", _jobName, target);
                if (_options.Full) return target == null ? L.F("{0}: Abgleichlauf", _jobName) : L.F("{0}: Abgleichlauf ({1})", _jobName, target);
                return target == null ? L.F("{0}: Lauf", _jobName) : L.F("{0}: Lauf ({1})", _jobName, target);
            }
        }

        /// <summary>Das Ergebnis des Laufs, sobald er zu Ende ist (vorher und nach Abbruch null).</summary>
        public RunResult? Result => Volatile.Read(ref _result);

        protected internal override async Task RunAsync(JobContext ctx)
        {
            RunResult r;
            try { r = await _host.RunAsync(_jobName, _reason, _options, new ToContext(ctx), ctx.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ctx.Token.IsCancellationRequested)
            {
                // der Lauf wurde am Host abgebrochen (JobHost.Cancel, z. B. „Abbrechen“ im Fenster): der Auftrag gilt als abgebrochen wie
                // nach „Abbrechen“ in der Warteschlange, nicht als gescheitert
                Owner?.Cancel(this);
                ctx.Token.ThrowIfCancellationRequested();
                throw;
            }
            Volatile.Write(ref _result, r);
            if (r.Outcome == RunOutcome.Done) return;
            AddIssue(new JobIssue(r.LogPath ?? _jobName, r.Summary));
            if (r.Outcome is RunOutcome.Failed or RunOutcome.InvalidJob) throw new JobAbortedException();
        }

        /// <summary>
        /// Reicht den Fortschritt des Laufs sofort (auf dessen Thread) an den Auftrag weiter: „Ziel x/y: Name – Text“ bzw. „wartet auf anderen
        /// Lauf“ und die Bytes. Die Restzeit rechnet <see cref="JobContext"/> selbst (aus den Bytes).
        /// </summary>
        sealed class ToContext(JobContext ctx) : IProgress<JobRunProgress>
        {
            public void Report(JobRunProgress value)
            {
                ArgumentNullException.ThrowIfNull(value);
                string text = value.WaitingForOther
                    ? L.T("wartet auf anderen Lauf")
                    : L.F("Ziel {0}/{1}: {2} – {3}", value.TargetIndex, value.TargetCount, value.TargetName, value.Text);
                ctx.Report(p =>
                {
                    p.CurrentFile = text;
                    if (value.WaitingForOther) return;
                    p.BytesDone = value.BytesDone;
                    p.BytesTotal = value.BytesTotal;
                });
            }
        }
    }
}
