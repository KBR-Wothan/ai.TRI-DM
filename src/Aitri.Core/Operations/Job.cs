using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    public enum JobState { Waiting, Running, Paused, WaitingForAnswer, Done, DoneWithIssues, Failed, Cancelled }

    /// <summary>
    /// Fortschritt eines Auftrags. Der Auftrag ändert ihn nur über <see cref="JobContext.Report"/>;
    /// <see cref="Job.Progress"/> liefert eine Momentaufnahme, die man gefahrlos von jedem Thread lesen kann.
    /// </summary>
    public sealed class JobProgress
    {
        public long BytesDone, BytesTotal;
        public int FilesDone, FilesTotal;
        public string CurrentFile = "";
        public double BytesPerSecond;
        public TimeSpan? Remaining;

        internal JobProgress Clone() => (JobProgress)MemberwiseClone();
    }

    /// <summary>Etwas, das der Auftrag nicht erledigen konnte (übersprungen nach Fehler, abgebrochen …). Message ist bereits übersetzt.</summary>
    public sealed record JobIssue(string Path, string Message);

    /// <summary>
    /// Ein Auftrag der Warteschlange (Kopieren, Verschieben, Löschen …). Läuft auf dem Thread-Pool; Zustand, Fortschritt und
    /// Probleme lassen sich von jedem Thread lesen. Den Zustand setzt nur die <see cref="JobQueue"/>.
    /// </summary>
    public abstract class Job
    {
        readonly object _sync = new();
        readonly JobProgress _progress = new();
        readonly List<JobIssue> _issues = new();
        readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        volatile JobState _state = JobState.Waiting;

        public Guid Id { get; } = Guid.NewGuid();
        public abstract string Title { get; }
        public JobState State => _state;

        /// <summary>Mit <see cref="JobQueue.StartNow"/> gestartet: läuft neben der Reihe statt in ihr.</summary>
        public bool Parallel { get; internal set; }

        public JobProgress Progress { get { lock (_sync) return _progress.Clone(); } }

        /// <summary>Momentaufnahme der bisherigen Probleme.</summary>
        public IReadOnlyList<JobIssue> Issues { get { lock (_sync) return _issues.ToArray(); } }

        /// <summary>Erfüllt, sobald der Auftrag einen Endzustand erreicht hat (Done, DoneWithIssues, Failed, Cancelled).</summary>
        public Task Completion => _done.Task;

        public bool IsFinished => _state is JobState.Done or JobState.DoneWithIssues or JobState.Failed or JobState.Cancelled;

        /// <summary>
        /// Pfade, die der Auftrag verschoben, umbenannt oder entfernt hat (für die Listen-Tabs, <see cref="OwnChanges"/>); gültig, sobald er
        /// fertig ist (<see cref="IsFinished"/>), auch nach Abbruch oder Fehler für das bis dahin Erledigte. Neu Angelegtes fehlt.
        /// <para>
        /// Vertrag: die Liste ist <b>eine gleichzeitige Abbildung alter auf endgültige Pfade</b> (<see cref="DirectoryView.ApplyPathChanges"/>
        /// wendet sie in einem Durchgang an – so stimmen auch Tausch und Ringe aus <see cref="RenameBatch"/>). Je ursprünglichem Pfad höchstens
        /// ein Eintrag, mit seinem <b>letzten</b> Ort (<c>To</c>) bzw. null, wenn er weg ist; Zwischenschritte (A→B, dann B→C) meldet der
        /// Auftrag als A→C, nicht als zwei Einträge. Ein Ordner steht für alles darunter; ein Eintrag für einen tieferen Pfad hat Vorrang.
        /// </para>
        /// <para>
        /// Liefern: <see cref="MoveJob"/>, <see cref="DeleteJob"/>, <see cref="RenameJob"/>, <see cref="UndoJob"/>, <see cref="OrganizeJob"/>.
        /// Noch nicht: das Ablegen des
        /// Belegeingangs (FilingJob) und die Läufe der Jobs (JobRunJob, z. B. Löschen im Spiegel) – auch das sind Änderungen durch ai.TRI selbst;
        /// bis sie liefern, sehen Listen-Tabs sie erst nach Strg+R.
        /// </para>
        /// </summary>
        public virtual IReadOnlyList<PathChange> PathChanges => [];

        /// <summary>
        /// Die eigentliche Arbeit. Normales Ende = Done bzw. DoneWithIssues (wenn <see cref="Issues"/> nicht leer ist);
        /// Abbruch über <see cref="JobContext.Token"/> = Cancelled; jede andere Ausnahme = Failed.
        /// </summary>
        protected internal abstract Task RunAsync(JobContext ctx);

        protected internal void AddIssue(JobIssue issue)
        {
            lock (_sync) _issues.Add(issue);
        }

        // ---------- von JobQueue und JobContext verwaltet ----------
        internal object Sync => _sync;
        /// <summary>Nur unter <see cref="Sync"/> ändern.</summary>
        internal JobProgress LiveProgress => _progress;
        internal int IssueCount { get { lock (_sync) return _issues.Count; } }
        internal void SetState(JobState s) => _state = s;
        internal void Complete() => _done.TrySetResult();

        // Laufzeitdaten der Warteschlange (geschützt durch deren Sperre)
        internal JobQueue? Owner;
        internal readonly CancellationTokenSource Cts = new();
        internal bool Started;
        internal volatile bool PauseRequested;
        internal TaskCompletionSource? ResumeSignal;

        // Drosselung der Changed-Ereignisse (geschützt durch ThrottleLock)
        internal readonly object ThrottleLock = new();
        internal long LastRaised = long.MinValue / 2;
        internal bool Dirty, TimerArmed;
        internal Timer? FlushTimer;
    }

    /// <summary>Beendet einen Auftrag als <see cref="JobState.Failed"/> (Antwort „Abbrechen“ oder ungültige Anfrage); der Grund steht in den Issues.</summary>
    internal sealed class JobAbortedException : Exception
    {
    }
}
