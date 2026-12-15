using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Befehle des Belegeingangs (Konzept 5.1, 5.8; das Hauptfenster hat kein Menü – die Befehlspalette findet sie, auch über Suchwörter wie
    /// „Scans“): <c>inbox.open</c> öffnet das Belegeingang-Fenster, <c>inbox.runNow</c> arbeitet einen Job jetzt ab, <c>inbox.newJob</c> und
    /// <c>inbox.editJob</c> öffnen das Job-Fenster. Gibt es mehrere Jobs, wird zuerst gewählt (<see cref="IUiHost.PickJobAsync"/>); gibt es
    /// keinen, sagen „öffnen“, „jetzt abarbeiten“ und „bearbeiten“, wie man einen anlegt. Ohne Jobs (z. B. in Befehlstests) sind die Befehle
    /// nicht verfügbar, mit Grund. Jobs werden im Hintergrund gelesen.
    /// </summary>
    public static class InboxCommands
    {
        const string Cat = "Belegeingang";
        const string NewJobName = "Belegeingang: neuer Job …";
        const string Words = "belege scans eingang posteingang texterkennung ocr ablegen archiv";
        const string OverviewWords = "rechnungen fixkosten zähler verbrauch ablesung kosten auswertung jahr excel csv export";
        const string BestandWords = "bestand altbestand archiv auswerten ki nachträglich dubletten prüfliste zählerstände kosten";
        const string PaymentWords = "kontoauszug umsätze bank csv zahlung bezahlt abgleich commerzbank sparkasse lastschrift überweisung offene posten";
        const string SenderWords = "absender absenderliste kurzform langform schreibweise firmen namen belege";
        const string NamingWords = "benennung vorlage dateinamen abkürzungen abkürzung begriffe kürzel hinweise ki umbenennen absender";
        const string TaskWords = "fristen termine erinnerung zahlen rechnung kündigung widerspruch einspruch kalender ical tickets";

        public static void Register(CommandRegistry r)
        {
            r.Add(new CommandDef("inbox.open", "Belegeingang öffnen", Cat, Keywords: Words), HasJobs, OpenAsync, WhyNot);
            r.Add(new CommandDef("inbox.runNow", "Belegeingang: jetzt abarbeiten", Cat, ModifiesFiles: true, Keywords: Words), HasJobs, RunNowAsync, WhyNot);
            r.Add(new CommandDef("inbox.newJob", NewJobName, Cat, Keywords: Words), HasJobs, c => c.Ui.EditJobAsync(null), WhyNot);
            r.Add(new CommandDef("inbox.editJob", "Belegeingang: Job bearbeiten …", Cat, Keywords: Words), HasJobs, EditJobAsync, WhyNot);
            r.Add(new CommandDef("inbox.senders", "Belegeingang: Absenderliste …", Cat, Keywords: SenderWords), HasJobs, EditSendersAsync, WhyNot);
            r.Add(new CommandDef("naming.settings", "Benennung und Abkürzungen …", "Programm", Keywords: NamingWords), _ => true, c => c.Ui.EditNamingAsync(), _ => null);
            r.Add(new CommandDef("tasks.open", "Aufgaben öffnen", "Aufgaben", Keywords: TaskWords), HasJobs, c => c.Ui.OpenTasksAsync(), WhyNot);
            r.Add(new CommandDef("overview.open", "Übersichten öffnen", "Aufgaben", Keywords: OverviewWords), HasJobs, c => c.Ui.OpenOverviewsAsync(), WhyNot);
            r.Add(new CommandDef("bestand.open", "Bestand auswerten", "Aufgaben", Keywords: BestandWords), HasJobs, c => c.Ui.OpenBestandAsync(), WhyNot);
            r.Add(new CommandDef("payments.open", "Kontoumsätze abgleichen", "Aufgaben", Keywords: PaymentWords), HasJobs, c => c.Ui.OpenPaymentsAsync(), WhyNot);
        }

        /// <summary>„Noch kein Belegeingang eingerichtet – mit „Belegeingang: neuer Job …“ anlegen.“</summary>
        public static string NoJobText => L.F("Noch kein Belegeingang eingerichtet – mit „{0}“ anlegen.", L.T(NewJobName));

        /// <summary>
        /// Was „kein Job“ heißt (I2): ließen sich Job-Dateien nicht laden (<see cref="JobStore.Problems"/>), „Kein Job des Belegeingangs geladen:“
        /// mit den Dateien und Gründen – sonst <see cref="NoJobText"/>.
        /// </summary>
        public static string NoJobMessage(IReadOnlyList<string> problems)
        {
            ArgumentNullException.ThrowIfNull(problems);
            return problems.Count == 0 ? NoJobText : L.F("Kein Job des Belegeingangs geladen: {0}", string.Join(" ", problems));
        }

        static bool HasJobs(CommandContext c) => c.Services.Jobs != null;

        static string? WhyNot(CommandContext c) => L.T("Jobs lassen sich hier nicht einrichten.");

        static async Task OpenAsync(CommandContext c)
        {
            if (await ChooseAsync(c) is { } job) await c.Ui.OpenInboxAsync(job.Name);
        }

        static async Task EditJobAsync(CommandContext c)
        {
            if (await ChooseAsync(c) is { } job) await c.Ui.EditJobAsync(job);
        }

        static async Task EditSendersAsync(CommandContext c)
        {
            if (await ChooseAsync(c) is { } job) await c.Ui.EditSendersAsync(job);
        }

        static async Task RunNowAsync(CommandContext c)
        {
            if (await ChooseAsync(c) is { } job) await RunNowAsync(c.Services, job, c.Ui.AuthorizeSendAsync, c.Ui.Notify);
        }

        /// <summary>
        /// Die Jobs des Belegeingangs (im Hintergrund gelesen): keiner → Meldung „Noch kein Belegeingang eingerichtet …“ (ließen sich
        /// Job-Dateien nicht laden: welche und warum, als Fehler – I2); einer → er; mehrere → Wahl. Null = keiner, abgebrochen oder nicht lesbar
        /// (mit Meldung).
        /// </summary>
        static async Task<InboxJob?> ChooseAsync(CommandContext c)
        {
            JobStore jobs = c.Services.Jobs!;
            List<InboxJob> all;
            IReadOnlyList<string> problems;
            try
            {
                (all, problems) = await Task.Run(() => (jobs.All().OfType<InboxJob>().ToList(), jobs.Problems));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                c.Ui.Notify(L.F("Die Jobs ließen sich nicht lesen: {0}", e.Message), error: true);
                return null;
            }
            if (all.Count == 0)
            {
                c.Ui.Notify(NoJobMessage(problems), error: problems.Count > 0);
                return null;
            }
            if (all.Count == 1) return all[0];
            string? name = await c.Ui.PickJobAsync(all.Select(j => j.Name).ToList());
            return name == null ? null : all.FirstOrDefault(j => string.Equals(j.Name, name, StringComparison.Ordinal));
        }

        /// <summary>
        /// „Jetzt abarbeiten“ (Befehl und Belegeingang-Fenster, Konzept 5.1, 5.8):
        /// <list type="number">
        /// <item>Sendet der Job an einen KI-Anbieter und ist dafür noch keine Zustimmung erteilt (Vorautorisierung fürs Senden bzw. Zustimmung des
        /// Jobs im Tor fehlt), fragt zuerst <paramref name="authorize"/> – derselbe Dialog wie im Job-Fenster, nur Senden. Abgelehnt läuft der Lauf
        /// trotzdem: Prüfung und Texterkennung, die Belege warten dann im Transfer (Grundregel 1). Mit „Jedes Mal fragen“ wird nicht gefragt (ohne
        /// Fenster sendet der Lauf dann nie).</item>
        /// <item>Läuft ein Infobereich-Prozess (<see cref="AppServices.JobPipe"/>), bekommt er den Lauf (er führt alle Läufe aus); sonst kommt ein
        /// <see cref="JobRunJob"/> in die Warteschlange (<see cref="JobQueue.StartNow"/>) – läuft der Job hier schon, kein zweiter. „Läuft gerade“
        /// (auch als Ergebnis eines Laufs, den eine andere Sperre aufhält: <see cref="RunOutcome.Busy"/>) ist kein Fehler.</item>
        /// </list>
        /// <paramref name="notify"/> bekommt die übersetzte Meldung (Text, Fehler). Datei- und Kanalzugriffe im Hintergrund; vom UI-Thread aufrufen.
        /// </summary>
        public static async Task RunNowAsync(AppServices s, InboxJob job, Func<InboxJob, Task<bool>> authorize, Action<string, bool> notify)
        {
            ArgumentNullException.ThrowIfNull(s);
            ArgumentNullException.ThrowIfNull(job);
            ArgumentNullException.ThrowIfNull(authorize);
            ArgumentNullException.ThrowIfNull(notify);
            if (s.Ki is { } ki && await Task.Run(() => NeedsSendAuthorization(ki, job))) await authorize(job);
            await StartRunAsync(s, job.Name, notify);
        }

        /// <summary>
        /// Startet einen Lauf des Jobs <paramref name="name"/> von Hand – jeder Art: an den Infobereich-Prozess (<see cref="AppServices.JobPipe"/>),
        /// sonst als <see cref="JobRunJob"/> in die Warteschlange; läuft er hier schon, kein zweiter (kein Fehler). Meldung an
        /// <paramref name="notify"/>. Vom UI-Thread aufrufen.
        /// </summary>
        public static async Task StartRunAsync(AppServices s, string name, Action<string, bool> notify)
        {
            ArgumentNullException.ThrowIfNull(s);
            ArgumentNullException.ThrowIfNull(name);
            ArgumentNullException.ThrowIfNull(notify);
            if (s.JobPipe is { } pipe)
            {
                RunResult? handed = await Task.Run(() => JobChannelClient.TryRunAsync(pipe, name, RunReason.Manual, wait: false, CancellationToken.None));
                if (handed != null)
                {
                    if (handed.Outcome == RunOutcome.Done) notify(L.F("{0}: an ai.TRI im Infobereich übergeben.", name), false);
                    else notify(L.F("{0}: {1}", name, handed.Summary), handed.Outcome != RunOutcome.Busy);
                    return;
                }
            }
            if (s is { Host: { } host, Queue: { } queue })
            {
                if (host.IsBusy(name))
                {
                    // läuft (oder wartet) hier schon: kein zweiter Auftrag – kein Fehler
                    notify(L.F("{0}: läuft gerade – die Liste zeigt das Ergebnis, sobald der Lauf fertig ist.", name), false);
                    return;
                }
                queue.StartNow(new JobRunJob(host, name, RunReason.Manual));
                notify(L.F("{0}: Lauf gestartet.", name), false);
                return;
            }
            notify(L.T("Jobs lassen sich hier nicht abarbeiten."), true);
        }

        /// <summary>
        /// Braucht „Jetzt abarbeiten“ (bzw. „Neu vorschlagen“ im Belegeingang-Fenster) zuerst die Zustimmung fürs Senden? Ja, wenn der Job einen eingerichteten Anbieter benutzt (nicht „Jedes Mal
        /// fragen“) und die Vorautorisierung das Senden nicht deckt (<see cref="InboxJob.PreauthCovers(KiSettings, bool)"/>) oder die Zustimmung des
        /// Jobs im Tor fehlt. Liest Schlüssel und Zustimmungen – nie auf dem UI-Thread.
        /// </summary>
        public static bool NeedsSendAuthorization(KiService ki, InboxJob job)
        {
            KiSettings ks = ki.Settings;
            if (job.EffectiveRoute(ks) is { AskEveryTime: true }) return false;
            JobPreauth needs = job.Needs(ks);
            if (needs.ProviderId.Length == 0 || !ki.IsAvailable(KiFeature.Inbox, job.Route)) return false;
            if (!job.PreauthCovers(ks, autoFiling: false)) return true;
            KiGateResult g = ki.Check(KiFeature.Inbox, needs.Sends, false, job.Id.ToString(@"N"), job.Route);
            return g is KiGateResult.Denied or KiGateResult.NeedsConsent;
        }
    }
}
