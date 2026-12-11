using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Start-Hooks des Hauptfensters (Konzept 5.1 „Beim Öffnen von ai.TRI prüfen“, „ohne Infobereich zeigt ai.TRI es beim nächsten Start“;
    /// 5.3 „Ohne Papierkorb“), nach dem ersten Bild, auf dem UI-Thread mit allen Datei- und Kanalzugriffen im Hintergrund:
    /// <list type="number">
    /// <item>Jobs mit <see cref="JobDefinition.RunOnAppStart"/>: läuft ein Infobereich-Prozess, geht der Lauf an ihn (Auslöser Programmstart,
    /// ohne Warten); sonst als <see cref="JobRunJob"/> in die Warteschlange dieses Fensters (neben den Dateiaufträgen – ein Lauf mit Texterkennung
    /// und KI dauert, und der <see cref="JobHost"/> führt Läufe ohnehin nacheinander aus).</item>
    /// <item>Ohne Infobereich-Prozess: die gespeicherten, noch nicht gezeigten Meldungen (<see cref="JobNotices.Unnotified"/>) als dieselbe
    /// Meldung wie im Infobereich; danach gemeldet. (Läuft einer, hat er sie gezeigt bzw. zeigt er sie.)</item>
    /// <item>Vorgemerkte Originale ohne Papierkorb (<see cref="JobStatus.OriginalsToDelete"/>): erneut geprüft (<see cref="ExpiredOriginals.Due"/>),
    /// dann je Job „{n} Originale älter als {d} Tage endgültig löschen?“ – Standard Nein; nur nach „Ja“ endgültig gelöscht (erneut geprüft).</item>
    /// </list>
    /// Ohne beschreibbaren Einstellungsort (Selbsttest) geschieht nichts – kein Lauf, keine Meldung, nichts gelöscht.
    /// </summary>
    internal sealed class StartupJobs
    {
        readonly AppServices _services;
        readonly string _pipeName;
        readonly IUiHost _ui;
        readonly Func<IReadOnlyList<JobNotice>, bool> _showNotices;
        readonly IFileSystem _fs;
        readonly IClock _clock;

        /// <param name="services">Jobs, Host und Warteschlange des Fensters (gelesen, wenn die Hooks laufen).</param>
        /// <param name="pipeName">Kanal zum Infobereich-Prozess dieses Einstellungsorts.</param>
        /// <param name="ui">Rückfrage und Meldungszeile.</param>
        /// <param name="showNotices">Zeigt Meldungen (UI-Thread); false = nicht gezeigt (dann bleiben sie ungemeldet).</param>
        public StartupJobs(AppServices services, string pipeName, IUiHost ui, Func<IReadOnlyList<JobNotice>, bool> showNotices, IFileSystem fs, IClock clock)
        {
            _services = services;
            _pipeName = pipeName;
            _ui = ui;
            _showNotices = showNotices;
            _fs = fs;
            _clock = clock;
        }

        /// <summary>Die Hooks (siehe Klasse); vom UI-Thread aufrufen. Wirft nie (Fehler im Trace bzw. in der Meldungszeile).</summary>
        public async Task RunAsync()
        {
            if (_services is not { Jobs: { CanSave: true } jobs }) return;
            try
            {
                IReadOnlyList<JobDefinition> all = await Task.Run(() => AllJobs(jobs));
                if (all.Count == 0) return;
                List<string> onStart = all.Where(j => j.RunOnAppStart).Select(j => j.Name).ToList();
                IReadOnlyList<JobNotice> notices = await Task.Run(() => JobNotices.Unnotified(jobs));
                bool tray = (onStart.Count > 0 || notices.Count > 0)
                    && await Task.Run(() => JobChannelClient.TryPingAsync(_pipeName, CancellationToken.None));

                foreach (string name in onStart) await StartAsync(name, tray);

                if (!tray && notices.Count > 0 && _showNotices(notices))   // gemeldet nur, was wirklich gezeigt wurde
                {
                    await Task.Run(() =>
                    {
                        foreach (JobNotice n in notices) JobNotices.MarkNotified(jobs, n);
                    });
                }

                foreach (InboxJob job in all.OfType<InboxJob>()) await OfferOriginalsAsync(jobs, job);
            }
            catch (Exception e)
            {
                // bewusst jede Ausnahme: ein Start-Hook darf das Fenster nie stören
                Trace.TraceError(@"StartupJobs: " + e);
            }
        }

        static IReadOnlyList<JobDefinition> AllJobs(JobStore jobs)
        {
            try
            {
                return jobs.All();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning(@"StartupJobs: " + e.GetType().Name);
                return [];
            }
        }

        /// <summary>„Beim Öffnen prüfen“: an den Infobereich übergeben oder in die eigene Warteschlange.</summary>
        async Task StartAsync(string name, bool tray)
        {
            if (tray)
            {
                RunResult? handed = await Task.Run(() => JobChannelClient.TryRunAsync(_pipeName, name, RunReason.AppStart, wait: false, CancellationToken.None));
                if (handed != null)
                {
                    // übergeben (oder unklar, ob dort angestellt – dann nicht noch einmal hier: die Laufsperre schützt ohnehin)
                    if (handed.Outcome != RunOutcome.Done) _ui.Notify(L.F("{0}: {1}", name, handed.Summary), error: true);
                    return;
                }
            }
            if (_services is { Host: { } host, Queue: { } queue }) queue.StartNow(new JobRunJob(host, name, RunReason.AppStart));
        }

        /// <summary>Vorgemerkte Originale des Jobs: erneut prüfen, fragen (Standard Nein), nach „Ja“ endgültig löschen.</summary>
        async Task OfferOriginalsAsync(JobStore jobs, InboxJob job)
        {
            string dir;
            IReadOnlyList<string> due;
            try
            {
                dir = jobs.DirOf(job.Name);
                due = await Task.Run(() => ExpiredOriginals.Due(_fs, job, dir, _clock));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Trace.TraceWarning(@"StartupJobs: " + e.GetType().Name);
                return;
            }
            if (due.Count == 0) return;
            string question = due.Count == 1
                ? L.F("1 Original älter als {0} Tage endgültig löschen?", job.KeepDays)
                : L.F("{0} Originale älter als {1} Tage endgültig löschen?", due.Count, job.KeepDays);
            // jeder Ordner, aus dem gelöscht würde (der jetzige und ein bisheriger Originale-Ordner), mit seiner Zahl: bestätigt wird genau das
            IEnumerable<string> folders = due.GroupBy(p => FsPath.Normalize(FsPath.Parent(p) ?? p), _fs.NameComparer)
                .Select(g => L.F("Ordner ohne Papierkorb: {0} ({1})", g.Key, g.Count()));
            question = L.F("{0}: {1}", job.Name, question) + "\n" + string.Join("\n", folders);
            if (!await _ui.ConfirmAsync(question, L.T("Endgültig _löschen"), L.T("_Nein"), yesIsDefault: false)) return;

            OriginalsDeletion r;
            try
            {
                r = await Task.Run(() => ExpiredOriginals.Delete(_fs, job, dir, due, _clock));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _ui.Notify(L.F("Die Originale ließen sich nicht löschen: {0}", e.Message), error: true);
                return;
            }
            string done = r.Deleted == 1 ? L.T("1 Original endgültig gelöscht.") : L.F("{0} Originale endgültig gelöscht.", r.Deleted);
            if (r.Problems.Count > 0) done += " " + L.F("Nicht gelöscht: {0}", string.Join("; ", r.Problems));
            _ui.Notify(done, error: r.Problems.Count > 0);
        }
    }
}
