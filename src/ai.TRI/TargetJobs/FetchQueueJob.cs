using System;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Views
{
    /// <summary>
    /// „Kopie holen“ aus dem Zielvergleich als Auftrag der Warteschlange (Spec 4.10; Muster <see cref="RestoreQueueJob"/>): Fortschritt als Text
    /// und Bytes, Abbruch in der Warteschlange. Die Arbeit kommt von der Quelle des Vergleichs (<see cref="ITargetCompareSource.FetchAsync"/>; der
    /// Auftrag kennt den Sicherungskern nicht). Ergebnis: Done mit der Zahl der Dateien (<see cref="Files"/>); abgebrochen: Cancelled (dann ist
    /// nichts abgelegt); Fehler: Failed mit dem Grund.
    /// </summary>
    public sealed class FetchQueueJob : Job
    {
        /// <summary>Die Arbeit: holt und liefert die Zahl der abgelegten Dateien; Abbruch über <c>ct</c>.</summary>
        public delegate Task<int> Work(IProgress<JobRunProgress> progress, CancellationToken ct);

        readonly string _target, _what;
        readonly Work _work;
        int _files = -1;

        /// <param name="target">Das Ziel (Anzeige).</param>
        /// <param name="what">Was geholt wird (Pfad in der Ansicht).</param>
        /// <param name="dir">Der Ordner, in den geholt wird.</param>
        public FetchQueueJob(string target, string what, string dir, Work work)
        {
            _target = target ?? throw new ArgumentNullException(nameof(target));
            _what = what ?? throw new ArgumentNullException(nameof(what));
            Dir = dir ?? throw new ArgumentNullException(nameof(dir));
            _work = work ?? throw new ArgumentNullException(nameof(work));
        }

        /// <summary>Der Ordner, in den geholt wird.</summary>
        public string Dir { get; }

        public override string Title => L.F("Kopie holen: {0} nach {1}", _what, Dir);

        /// <summary>Zahl der abgelegten Dateien, sobald der Auftrag fertig ist; vorher, nach Abbruch oder Fehler null.</summary>
        public int? Files => Volatile.Read(ref _files) is int n and >= 0 ? n : null;

        /// <summary>Was der Nutzer nach dem Ende erfährt (Hinweis im Hauptfenster); vor dem Ende leer.</summary>
        public string ResultText => State switch
        {
            JobState.Done or JobState.DoneWithIssues => L.F("Kopie geholt: {0} Dateien von {1} in {2}.", Files ?? 0, _target, Dir),
            JobState.Cancelled => L.T("Kopie holen abgebrochen – es wurde nichts abgelegt."),
            JobState.Failed => L.F("Kopie holen gescheitert: {0}", Issues.Count > 0 ? Issues[^1].Message : ""),
            _ => "",
        };

        protected override async Task RunAsync(JobContext ctx)
        {
            ctx.Report(p => p.CurrentFile = L.T("Lese das Ziel …"));
            int n = await _work(new ToContext(ctx), ctx.Token).ConfigureAwait(false);
            Volatile.Write(ref _files, n);
        }

        /// <summary>Fortschritt der Quelle an den Auftrag: Text und Bytes (die Restzeit rechnet <see cref="JobContext"/> selbst).</summary>
        sealed class ToContext(JobContext ctx) : IProgress<JobRunProgress>
        {
            public void Report(JobRunProgress value)
            {
                ArgumentNullException.ThrowIfNull(value);
                ctx.Report(p =>
                {
                    if (value.Text.Length > 0) p.CurrentFile = value.Text;
                    p.BytesDone = value.BytesDone;
                    p.BytesTotal = value.BytesTotal;
                });
            }
        }
    }
}
