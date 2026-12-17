using System;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Views
{
    /// <summary>
    /// „Wiederherstellen“ aus einem verschlüsselten Ziel als Auftrag der Warteschlange (Spec 4.9; Muster <see cref="CopyJob"/>): Fortschritt als
    /// Text, Abbruch in der Warteschlange beendet restic. Die Arbeit selbst kommt vom Host (<see cref="Work"/>; der Auftrag kennt den
    /// Sicherungskern nicht). Ergebnis: Done mit der Zahl der Dateien (<see cref="Files"/>); DoneWithIssues, wenn einzelne Einträge nicht
    /// wiederhergestellt wurden; abgebrochen: Cancelled mit dem Hinweis „unvollständig“ (Geholtes bleibt); Fehler: Failed mit dem Grund.
    /// </summary>
    public sealed class RestoreQueueJob : Job
    {
        /// <summary>
        /// Die Arbeit: holt die Dateien und liefert ihre Zahl. <c>progress</c>: Fortschrittstext, <c>warning</c>: ein nicht wiederhergestellter
        /// Eintrag; <c>ct</c>: Abbruch (dann <see cref="OperationCanceledException"/>). Läuft auf dem Thread-Pool.
        /// </summary>
        public delegate int Work(Action<string> progress, Action<string> warning, CancellationToken ct);

        readonly string _jobName;
        readonly Work _work;
        int _files = -1;

        /// <param name="jobName">Name des Sicherungs-Jobs (für den Titel).</param>
        /// <param name="dir">Der Ordner, in den wiederhergestellt wird.</param>
        public RestoreQueueJob(string jobName, string dir, Work work)
        {
            _jobName = jobName ?? throw new ArgumentNullException(nameof(jobName));
            Dir = dir ?? throw new ArgumentNullException(nameof(dir));
            _work = work ?? throw new ArgumentNullException(nameof(work));
        }

        /// <summary>Der Ordner, in den wiederhergestellt wird.</summary>
        public string Dir { get; }

        public override string Title => L.F("{0}: wiederherstellen nach {1}", _jobName, Dir);

        /// <summary>Zahl der wiederhergestellten Dateien, sobald der Auftrag fertig ist; vorher, nach Abbruch oder Fehler null.</summary>
        public int? Files => Volatile.Read(ref _files) is int n and >= 0 ? n : null;

        /// <summary>Meldung nach einem Abbruch (der Auftrag hat sie auch als Problem).</summary>
        public static string CancelledText => L.T("Wiederherstellen abgebrochen – der Ordner ist unvollständig.");

        /// <summary>Was der Nutzer nach dem Ende erfährt (Hinweis im Hauptfenster); vor dem Ende leer.</summary>
        public string ResultText => State switch
        {
            JobState.Done => L.F("Wiederhergestellt: {0} Dateien in {1}.", Files ?? 0, Dir),
            JobState.DoneWithIssues => L.F("Wiederhergestellt: {0} Dateien in {1} – einige Einträge nicht, siehe Warteschlange.", Files ?? 0, Dir),
            JobState.Cancelled => CancelledText,
            JobState.Failed => L.F("Wiederherstellen gescheitert: {0}", Issues.Count > 0 ? Issues[^1].Message : ""),
            _ => "",
        };

        protected override async Task RunAsync(JobContext ctx)
        {
            ctx.Report(p => p.CurrentFile = L.T("Öffne die verschlüsselte Sicherung …"));
            try
            {
                int n = await Task.Run(() => _work(text => ctx.Report(p => p.CurrentFile = text), w => AddIssue(new JobIssue(Dir, w)), ctx.Token),
                    CancellationToken.None).ConfigureAwait(false);
                Volatile.Write(ref _files, n);
            }
            catch (OperationCanceledException) when (ctx.Token.IsCancellationRequested)
            {
                AddIssue(new JobIssue(Dir, CancelledText));
                throw;
            }
        }
    }
}
