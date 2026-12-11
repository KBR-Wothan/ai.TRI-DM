using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace Aitri
{
    /// <summary>
    /// Eine Meldung zu einem Job: <see cref="Text"/> ohne den Namen (<see cref="Line"/> setzt ihn davor). <see cref="Persisted"/>: es ist die
    /// gespeicherte Meldung des letzten Laufs (<see cref="JobStatus.Notice"/>) – nach dem Zeigen wird sie als gemeldet vermerkt; sonst eine nur
    /// für diesen Augenblick (Zusammenfassung eines Laufs, der gar nicht begann oder von Hand angestoßen wurde).
    /// </summary>
    public sealed record JobNotice(string Job, string Text, bool Persisted)
    {
        /// <summary>„{Job}: {Text}“, wie die Meldung sie zeigt.</summary>
        public string Line => L.F("{0}: {1}", Job, Text);
    }

    /// <summary>
    /// Was nach einem Lauf gemeldet wird (Konzept 5.1 „Protokoll und Meldung“) – für den Infobereich und das Hauptfenster gleich. Die Meldung
    /// eines Laufs schreibt der Lauf selbst in den Zustand (<see cref="JobStatus.Notice"/>, <see cref="JobStatus.Notified"/>); hier wird nur
    /// entschieden, ob und was gezeigt wird. Dateizugriffe: nicht auf dem UI-Thread.
    /// </summary>
    public static class JobNotices
    {
        /// <summary>
        /// Die Meldung nach einem Lauf dieses Prozesses, sonst null. <paramref name="status"/>: der Zustand nach dem Lauf (null, wenn der Lauf
        /// keinen schrieb oder er nicht lesbar war); <paramref name="manual"/>: der Nutzer hat den Lauf selbst angestoßen.
        /// <list type="bullet">
        /// <item>„läuft schon“ (<see cref="RunOutcome.Busy"/>, die Laufsperre hält ein anderer): nie – der Zeitplaner versucht es jede Minute
        /// erneut –, außer von Hand angestoßen (dann mit dem Grund).</item>
        /// <item>Der Lauf schrieb seinen Zustand (Protokoll vorhanden) und dessen Meldung ist noch nicht gezeigt: diese Meldung.</item>
        /// <item>Der Lauf begann gar nicht (kein Protokoll) und ist ungültig oder gescheitert: seine Zusammenfassung.</item>
        /// <item>Sonst nur von Hand angestoßen: die Zusammenfassung (der Nutzer wartet auf ein Ergebnis).</item>
        /// </list>
        /// </summary>
        public static JobNotice? After(string job, RunResult r, JobStatus? status, bool manual)
        {
            ArgumentNullException.ThrowIfNull(job);
            ArgumentNullException.ThrowIfNull(r);
            if (r.Outcome == RunOutcome.Busy) return manual ? new JobNotice(job, r.Summary, false) : null;
            if (r.LogPath != null && status is { Notified: false } s && s.Notice.Length > 0) return new JobNotice(job, s.Notice, true);
            if (r.LogPath == null && r.Outcome is RunOutcome.Failed or RunOutcome.InvalidJob) return new JobNotice(job, r.Summary, false);
            return manual ? new JobNotice(job, r.Summary, false) : null;
        }

        /// <summary>
        /// Die gespeicherten Meldungen aller Jobs, die noch nicht gezeigt wurden (für den Start ohne Infobereich und den Start des Infobereichs).
        /// Sind die Jobs nicht lesbar: keine; ein Job, dessen Zustand nicht lesbar ist, fehlt.
        /// </summary>
        public static IReadOnlyList<JobNotice> Unnotified(JobStore store)
        {
            ArgumentNullException.ThrowIfNull(store);
            var list = new List<JobNotice>();
            IReadOnlyList<JobDefinition> jobs;
            try
            {
                jobs = store.All();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning(@"JobNotices: " + e.GetType().Name);
                return list;
            }
            foreach (JobDefinition j in jobs)
            {
                try
                {
                    JobStatus s = JobStatus.Load(store.DirOf(j.Name));
                    if (!s.Notified && s.Notice.Length > 0) list.Add(new JobNotice(j.Name, s.Notice, true));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    Trace.TraceWarning(@"JobNotices: " + e.GetType().Name);
                }
            }
            return list;
        }

        /// <summary>Nach dem Zeigen: eine gespeicherte Meldung als gemeldet vermerken (<see cref="JobStatus.MarkNotified"/>); scheitert das, bleibt sie offen.</summary>
        public static void MarkNotified(JobStore store, JobNotice n)
        {
            ArgumentNullException.ThrowIfNull(store);
            ArgumentNullException.ThrowIfNull(n);
            if (!n.Persisted) return;
            try
            {
                JobStatus.MarkNotified(store.DirOf(n.Job), n.Text);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Trace.TraceWarning(@"JobNotices: " + e.GetType().Name);   // wird dann beim nächsten Start noch einmal gezeigt
            }
        }
    }
}
