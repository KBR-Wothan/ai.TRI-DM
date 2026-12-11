using System;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Ein Lauf eines Jobs als Auftrag der Warteschlange („{Job}: Lauf“), ausgeführt über den <see cref="JobHost"/> dieses Prozesses (läuft der
    /// Job dort schon, ist es derselbe Lauf). Abbrechen in der Warteschlange beendet das Warten; den Lauf selbst, wenn niemand sonst auf ihn
    /// wartet. Ergebnis: <see cref="Result"/>. Alles erledigt → Done; gelaufen, aber nicht alles (Fehler, Benennung entfallen) oder „läuft schon“
    /// → DoneWithIssues mit der Zusammenfassung; nicht gelaufen (ungültig, gescheitert) → Failed mit der Zusammenfassung.
    /// </summary>
    public sealed class JobRunJob : Job
    {
        readonly JobHost _host;
        readonly string _jobName;
        readonly RunReason _reason;
        RunResult? _result;

        public JobRunJob(JobHost host, string jobName, RunReason reason)
        {
            ArgumentNullException.ThrowIfNull(host);
            ArgumentNullException.ThrowIfNull(jobName);
            _host = host;
            _jobName = jobName;
            _reason = reason;
        }

        /// <summary>„{Job}: Lauf“.</summary>
        public override string Title => L.F("{0}: Lauf", _jobName);

        /// <summary>Das Ergebnis des Laufs, sobald er zu Ende ist (vorher und nach Abbruch null).</summary>
        public RunResult? Result => Volatile.Read(ref _result);

        protected internal override async Task RunAsync(JobContext ctx)
        {
            RunResult r = await _host.RunAsync(_jobName, _reason, ctx.Token).ConfigureAwait(false);
            Volatile.Write(ref _result, r);
            if (r.Outcome == RunOutcome.Done) return;
            AddIssue(new JobIssue(r.LogPath ?? _jobName, r.Summary));
            if (r.Outcome is RunOutcome.Failed or RunOutcome.InvalidJob) throw new JobAbortedException();
        }
    }
}
