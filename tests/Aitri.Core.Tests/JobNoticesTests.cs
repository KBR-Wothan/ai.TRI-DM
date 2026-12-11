using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Welche Meldung nach einem Lauf kommt (<see cref="JobNotices"/>, Konzept 5.1): die gespeicherte des Laufs, solange sie nicht gemeldet ist;
    /// „läuft schon“ (Laufsperre, Zeitplaner versucht es jede Minute) nie, außer der Nutzer hat den Lauf selbst angestoßen; ein Lauf, der gar
    /// nicht begann (ungültig, gescheitert), mit seiner Zusammenfassung.
    /// </summary>
    public sealed class JobNoticesTests : IDisposable
    {
        readonly TempTree _t = new("aitri-notices-");

        public void Dispose() => _t.Dispose();

        static RunResult Result(RunOutcome o, string summary, string? log) => new(o, 0, 0, 0, 0, 0, 0, 0, 0m, summary, log);

        static JobStatus Status(string notice, bool notified) => new() { Notice = notice, Notified = notified, LastSummary = "Zusammenfassung" };

        [Fact]
        public void After_Rules()
        {
            const string log = @"C:\Protokoll.csv";
            JobStatus open = Status("3 Belege warten auf Freigabe, 1 Fehler", false);

            JobNotice? n = JobNotices.After("Belege", Result(RunOutcome.DoneWithErrors, "…", log), open, manual: false);
            Assert.Equal(new JobNotice("Belege", "3 Belege warten auf Freigabe, 1 Fehler", true), n);
            Assert.Equal("Belege: 3 Belege warten auf Freigabe, 1 Fehler", n!.Line);

            // schon gemeldet oder nichts zu melden: nichts – außer von Hand angestoßen (dann die Zusammenfassung des Laufs)
            Assert.Null(JobNotices.After("Belege", Result(RunOutcome.Done, "Nichts Neues.", log), Status("3 Belege warten auf Freigabe", true), false));
            Assert.Null(JobNotices.After("Belege", Result(RunOutcome.Done, "Nichts Neues.", log), Status("", true), false));
            Assert.Equal(new JobNotice("Belege", "Nichts Neues.", false),
                JobNotices.After("Belege", Result(RunOutcome.Done, "Nichts Neues.", log), Status("", true), manual: true));

            // läuft schon: nie für Zeitplan und Anmeldung, auch nicht mit offener Meldung; von Hand mit dem Grund
            Assert.Null(JobNotices.After("Belege", Result(RunOutcome.Busy, "läuft gerade", null), open, false));
            Assert.Equal(new JobNotice("Belege", "läuft gerade", false), JobNotices.After("Belege", Result(RunOutcome.Busy, "läuft gerade", null), open, true));

            // begann gar nicht (kein Protokoll): ungültig oder gescheitert mit der Zusammenfassung, nichts davon gespeichert
            Assert.Equal(new JobNotice("Belege", "Den Job gibt es nicht.", false),
                JobNotices.After("Belege", Result(RunOutcome.InvalidJob, "Den Job gibt es nicht.", null), null, false));
            Assert.Equal(new JobNotice("Belege", "Selbsttest", false), JobNotices.After("Belege", Result(RunOutcome.Failed, "Selbsttest", null), null, false));
        }

        [Fact]
        public void Unnotified_AndMarkNotified()
        {
            var store = new JobStore(new SettingsPlace(_t.Dir("Einstellungen"), false, true, null));
            foreach (string name in new[] { "A", "B", "C" })
                store.Save(new InboxJob { Name = name, InputDir = _t.Dir(name + "/Eingang"), ArchiveRoot = _t.Dir(name + "/Archiv") }, null);
            Status("2 Belege warten auf Freigabe", false).Save(store.DirOf("A"));
            Status("Zustimmung fehlt – Belege warten im Transferordner", true).Save(store.DirOf("B"));
            // C: kein Zustand

            JobNotice a = Assert.Single(JobNotices.Unnotified(store));
            Assert.Equal(new JobNotice("A", "2 Belege warten auf Freigabe", true), a);

            JobNotices.MarkNotified(store, a);
            Assert.True(JobStatus.Load(store.DirOf("A")).Notified);
            Assert.Empty(JobNotices.Unnotified(store));

            // eine nicht gespeicherte Meldung ändert keinen Zustand
            JobNotices.MarkNotified(store, new JobNotice("C", "Den Job gibt es nicht.", false));
            Assert.False(System.IO.File.Exists(System.IO.Path.Combine(store.DirOf("C"), JobStatus.FileName)));
        }
    }
}
