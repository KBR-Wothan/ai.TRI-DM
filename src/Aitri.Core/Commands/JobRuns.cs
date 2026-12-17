using System;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Läufe eines Jobs mit Laufoptionen in diesem Prozess (E18): als Auftrag der Warteschlange (<see cref="JobRunJob"/>) über den
    /// <see cref="JobHost"/> – so erscheinen Fortschritt (Ziel x/y, Datei, Bytes) und Abbruch in der Warteschlange; Laufsperren schützen vor
    /// einem zweiten Lauf in einem anderen Prozess (dort: „läuft gerade“).
    /// </summary>
    public static class JobRuns
    {
        /// <summary>
        /// Startet einen Lauf von Hand mit <paramref name="options"/> und kehrt gleich zurück; das Ergebnis zeigt die Warteschlange. Läuft oder
        /// wartet der Job hier schon, kommt kein zweiter Auftrag dazu. Rückgabe: der gestartete Auftrag (sein Ende: <c>Completion</c>, Ergebnis:
        /// <see cref="JobRunJob.Result"/>), null = nicht gestartet.
        /// </summary>
        public static JobRunJob? StartHere(AppServices s, string name, JobRunOptions options, Action<string, bool> notify)
        {
            ArgumentNullException.ThrowIfNull(s);
            ArgumentNullException.ThrowIfNull(name);
            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(notify);
            if (s is not { Host: { } host, Queue: { } queue })
            {
                notify(L.T("Jobs lassen sich hier nicht abarbeiten."), true);
                return null;
            }
            if (host.IsBusy(name))
            {
                notify(L.F("{0}: läuft gerade – die Liste zeigt das Ergebnis, sobald der Lauf fertig ist.", name), false);
                return null;
            }
            var job = new JobRunJob(host, name, RunReason.Manual, options);
            queue.StartNow(job);
            notify(L.F("„{0}“ gestartet.", job.Title), false);
            return job;
        }

        /// <summary>
        /// Führt einen Lauf mit <paramref name="options"/> hier aus und wartet auf sein Ergebnis (z. B. einen Probelauf, dessen Ergebnis je Ziel
        /// das Fenster braucht). <paramref name="progress"/>: der Fortschrittstext des Auftrags (beliebiger Thread). <paramref name="ct"/> bricht
        /// den Auftrag ab; abgebrochen (auch in der Warteschlange) → <see cref="OperationCanceledException"/>. Ohne Warteschlange oder Host:
        /// <see cref="InvalidOperationException"/>.
        /// </summary>
        public static async Task<RunResult> RunHereAsync(AppServices s, string name, RunReason reason, JobRunOptions options, Action<string>? progress,
            CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(s);
            ArgumentNullException.ThrowIfNull(name);
            ArgumentNullException.ThrowIfNull(options);
            if (s is not { Host: { } host, Queue: { } queue }) throw new InvalidOperationException(L.T("Jobs lassen sich hier nicht abarbeiten."));
            ct.ThrowIfCancellationRequested();
            var job = new JobRunJob(host, name, reason, options);
            void OnChanged(Job j)
            {
                if (!ReferenceEquals(j, job) || progress == null) return;
                string text = j.Progress.CurrentFile;
                if (text.Length > 0) progress(text);
            }
            queue.Changed += OnChanged;
            try
            {
                using (ct.Register(() => queue.Cancel(job)))
                {
                    queue.StartNow(job);
                    await job.Completion.ConfigureAwait(false);
                }
            }
            finally { queue.Changed -= OnChanged; }
            return job.Result ?? throw new OperationCanceledException(L.T("Lauf abgebrochen."), ct);
        }
    }
}
