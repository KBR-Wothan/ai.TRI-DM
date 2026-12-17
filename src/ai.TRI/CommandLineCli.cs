using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace Aitri
{
    /// <summary>
    /// <c>ai.TRI.exe --cli job &lt;Name|Id&gt; [ziel=…] [full=1] [dryrun=1] [data=…] [lang=de|en]</c>: die Kommandozeile des ArchiveManagers
    /// (Plan U4, Spec 4.13), damit Aufgabenplanung und Skripte weiterlaufen. Jeder Job mit Zielen (<see cref="TargetJob"/>: „spiegeln“ und
    /// „sichern“) aus den Jobs von ai.TRI läuft über <see cref="Resilienz.TargetJobRunner"/> seiner Art mit Laufoptionen
    /// (<see cref="JobRunOptions"/>: ziel, full, dryrun – beide zusammen ein Probelauf des Abgleichs; Laufsperre, Protokoll, Zustand wie jeder
    /// Lauf, im eigenen Prozess). Ohne Fenster: nie ein Zielordner beansprucht (<see cref="JobRunOptions.NoClaim"/>, F1), nie nach einem Kennwort
    /// gefragt – das Kennwort verschlüsselter Ziele kommt nur aus <see cref="IJobSecrets"/>. Aufträge aus <c>jobs.json</c> werden nicht mehr
    /// gelesen (U13), <c>data=</c> nicht mehr ausgewertet (U21). Rückgabewerte wie beim ArchiveManager: 0 in Ordnung, 2 falscher Aufruf, 3 Job
    /// bzw. Ziel nicht gefunden, 4 rclone fehlt bzw. restic fehlt (nur wenn ein verschlüsseltes, bestätigtes Ziel laufen soll), 5 Jobs nicht
    /// lesbar, 13 Fehler, 14 Ziel nicht erreichbar, 15 läuft bereits, 16 Anmeldung, 17 Speicher voll, 18 gesperrt, 19 Ziel nicht bestätigt bzw.
    /// nicht eingerichtet, 20 Kennwort fehlt, ist nicht lesbar oder falsch, 21 Sicherung am Ziel fehlt oder ist eine andere. Nur unter Windows.
    /// </summary>
    public static class CommandLineCli
    {
        /// <summary>Der Schalter auf der Kommandozeile.</summary>
        public const string Option = @"--cli";

        internal const int UsageExit = 2, NotFoundExit = 3, RcloneMissingExit = 4, UnreadableExit = 5, FailedExit = 13, UnreachableExit = 14,
            BusyExit = 15, AuthExit = 16, QuotaExit = 17, BlockedExit = 18, NotConfirmedExit = 19, PasswordExit = 20, RepoMismatchExit = 21;

        /// <summary>Vorrang der Rückgabewerte über alle Ziele (vorn gewinnt); 0 nur, wenn alle Ziele in Ordnung sind.</summary>
        static readonly int[] Precedence =
            [AuthExit, QuotaExit, BlockedExit, PasswordExit, RepoMismatchExit, NotConfirmedExit, UnreachableExit, BusyExit, FailedExit];

        /// <summary>
        /// Die Auftragsdatei des ArchiveManagers im Datenordner der Sicherung (<see cref="Resilienz.ResilienzPaths.Backup"/>; Tests:
        /// <see cref="Resilienz.BackupPaths.DataDirOverride"/>). Sie wird nie gelesen, geändert oder gelöscht – liegt sie vor, sagt ein unbekannter
        /// Name, dass ihre Aufträge neu anzulegen sind (U13).
        /// </summary>
        internal static string LegacyJobsFile
        {
            get
            {
                string? dir = Resilienz.BackupPaths.DataDirOverride;
                return Path.Combine(string.IsNullOrEmpty(dir) ? Resilienz.ResilienzPaths.Backup : dir, @"jobs.json");
            }
        }

        /// <summary>Zerlegt die Angaben nach <c>--cli</c>: Befehl „job“, Name, dann Schlüssel=Wert. false = falscher Aufruf.</summary>
        internal static bool TryParse(IReadOnlyList<string> args, out string name, out Dictionary<string, string> options)
        {
            name = "";
            options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (args.Count < 3 || args[0] != Option || !string.Equals(args[1], @"job", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(args[2])) return false;
            name = args[2].Trim();
            for (int i = 3; i < args.Count; i++)
            {
                int eq = args[i].IndexOf('=');
                if (eq <= 0) return false;
                options[args[i][..eq].Trim()] = args[i][(eq + 1)..].Trim();
            }
            return true;
        }

        /// <summary>Der Job zu Name oder Id (mit oder ohne Bindestriche).</summary>
        internal static JobDefinition? Find(JobStore jobs, string nameOrId)
        {
            JobDefinition? byName = jobs.Get(nameOrId);
            if (byName != null) return byName;
            return Guid.TryParse(nameOrId, out Guid id) ? jobs.All().FirstOrDefault(j => j.Id == id) : null;
        }

        /// <summary>Einstieg aus <c>Program</c>: Laufzeit ohne Fenster, Ausgabe in die aufrufende Konsole.</summary>
        internal static int RunFromArgs(string[] args)
        {
            HeadlessRuntime rt;
            try
            {
                rt = HeadlessRuntime.Create(AppContext.BaseDirectory);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e.Message);
                return FailedExit;
            }
            rt.Platform.Integration.AttachParentConsole();
            try
            {
                if (!TryParse(args, out string name, out Dictionary<string, string> options))
                {
                    Console.Error.WriteLine(L.T("Aufruf: ai.TRI.exe --cli job \"<Name oder Id>\" [ziel=<Ziel>] [full=1] [dryrun=1]"));
                    return UsageExit;
                }
                if (options.TryGetValue(@"lang", out string? lang) && lang is @"de" or @"en") L.Init(lang);
                if (rt.Place.Warning is { } warning) Console.Error.WriteLine(warning);
                return Run(name, options, rt.Jobs, Console.Out, Console.Error, rt.JobSecrets);
            }
            catch (Exception e)
            {
                Trace.TraceError(@"CommandLineCli: " + e.GetType().Name);
                Console.Error.WriteLine(L.F("Lauf gescheitert: {0}", e.Message));
                return FailedExit;
            }
            finally
            {
                Console.Out.Flush();
                Console.Error.Flush();
            }
        }

        /// <summary>
        /// Führt den Lauf aus (siehe Klasse) und gibt je Ziel Ergebnis, Grund (nicht bestätigt bzw. eingerichtet, Kennwort, Sicherung am Ziel) und
        /// Protokollpfad aus. <paramref name="secrets"/>: Kennwörter der Jobs „sichern“ (null = keine; ein verschlüsseltes Ziel endet dann mit 20).
        /// </summary>
        internal static int Run(string name, Dictionary<string, string> options, JobStore jobs, TextWriter output, TextWriter error,
            IJobSecrets? secrets = null)
        {
            if (!OperatingSystem.IsWindows())
            {
                error.WriteLine(L.T("Spiegeln und Sichern gibt es bisher nur unter Windows."));
                return FailedExit;
            }
            // U21: data= gehörte zu jobs.json; alte Aufrufe brechen nicht ab, es gilt der Einstellungsort
            if (options.ContainsKey(@"data")) error.WriteLine(L.T("data= wird nicht mehr ausgewertet; es gilt der Einstellungsort."));
            JobDefinition? job;
            try { job = Find(jobs, name); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                error.WriteLine(L.F("Die Jobs ließen sich nicht lesen: {0}", e.Message));
                return UnreadableExit;
            }
            if (job == null)
            {
                // U13: kein Rückfall auf jobs.json; die Datei bleibt unberührt
                error.WriteLine(L.F("Job nicht gefunden: {0}", name));
                if (File.Exists(LegacyJobsFile))
                    error.WriteLine(L.T("Aufträge aus jobs.json (CSS ArchiveManager) werden nicht mehr gelesen; bitte als Job „Daten sichern“ neu anlegen."));
                return NotFoundExit;
            }
            if (job is not TargetJob tj)
            {
                error.WriteLine(L.F("„{0}“ ist kein Job zum Spiegeln oder Sichern – dafür: ai.TRI.exe --job \"{0}\"", job.Name));
                return NotFoundExit;
            }

            options.TryGetValue(@"ziel", out string? target);
            JobTarget? only = null;
            if (!string.IsNullOrWhiteSpace(target) && (only = Resilienz.TargetJobRunner.FindTarget(tj, target)) == null)
            {
                error.WriteLine(L.F("Ziel nicht gefunden: {0}", target));
                return NotFoundExit;
            }
            // F1: ohne Fenster nie einen Zielordner beanspruchen (der Lauf selbst tut es ohnehin nur von Hand)
            var run = new JobRunOptions(
                DryRun: options.TryGetValue(@"dryrun", out string? d) && d == @"1",
                Full: options.TryGetValue(@"full", out string? f) && f == @"1",
                TargetId: string.IsNullOrWhiteSpace(target) ? null : target,
                NoClaim: true);
            if (run.Problem() is { } problem)
            {
                error.WriteLine(problem);
                return UnreadableExit;
            }
            if (!File.Exists(Resilienz.BackupPaths.Rclone))
            {
                error.WriteLine(L.F("rclone fehlt: {0}", Resilienz.BackupPaths.Rclone));
                return RcloneMissingExit;
            }
            // restic nur, wenn ein verschlüsseltes Ziel wirklich laufen soll – eines ohne bestätigtes Notfallblatt lehnt der Lauf ab (19)
            IEnumerable<JobTarget> runs = only != null ? [only] : tj.Targets;
            if (runs.Any(t => t.Store == TargetStore.Encrypted && tj.IsConfirmed(t)) && !File.Exists(Resilienz.BackupPaths.Restic))
            {
                error.WriteLine(L.F("restic fehlt: {0}", Resilienz.BackupPaths.Restic));
                return RcloneMissingExit;
            }

            // derselbe Lauf mit Optionen wie überall (Laufsperre, Protokoll, Zustand, Bestätigung); hier im eigenen Prozess
            Resilienz.TargetJobRunner runner = tj is MirrorJob
                ? new Resilienz.TargetJobRunner(jobs, Resilienz.TargetJobRunner.MirrorKind)
                : new Resilienz.TargetJobRunner(jobs, Resilienz.TargetJobRunner.BackupKind, secrets);
            RunResult result = runner.RunAsync(tj, RunReason.CommandLine, run, null, CancellationToken.None).GetAwaiter().GetResult();
            IReadOnlyList<TargetResult> targets = result.Targets ?? [];
            foreach (TargetResult t in targets)
            {
                output.WriteLine(L.F("{0} -> {1}: {2}", tj.Name, t.TargetName, Resilienz.TargetJobRunner.OutcomeText(t.Outcome)));
                if ((t.Outcome is TargetOutcome.NotConfirmed or TargetOutcome.PasswordMissing or TargetOutcome.RepoMismatch)
                    && !string.IsNullOrEmpty(t.Detail)) output.WriteLine(t.Detail);
                if (t.LogPath != null) output.WriteLine(t.LogPath);
            }
            if (result.LogPath != null) output.WriteLine(L.F("Protokoll: {0}", result.LogPath));
            if (targets.Count == 0)
            {
                error.WriteLine(result.Summary);
                return result.Outcome == RunOutcome.Busy ? BusyExit : FailedExit;
            }
            return ExitCode(targets);
        }

        /// <summary>
        /// Rückgabewert über alle Ziele: 16 &gt; 17 &gt; 18 &gt; 20 &gt; 21 &gt; 19 &gt; 14 &gt; 15 &gt; 13 &gt; 0 (wie beim ArchiveManager; 19 = Ziel nicht
        /// bestätigt bzw. nicht eingerichtet, 20 = Kennwort fehlt, ist nicht lesbar oder falsch, 21 = Sicherung am Ziel fehlt oder ist eine andere;
        /// Warnungen, Fehler und abgebrochen 13).
        /// </summary>
        internal static int ExitCode(IReadOnlyList<TargetResult> targets)
        {
            ArgumentNullException.ThrowIfNull(targets);
            int best = 0;
            foreach (TargetResult t in targets)
            {
                int code = t.Outcome switch
                {
                    TargetOutcome.Ok => 0,
                    TargetOutcome.AuthExpired or TargetOutcome.AuthMissing => AuthExit,
                    TargetOutcome.QuotaFull => QuotaExit,
                    TargetOutcome.Blocked => BlockedExit,
                    TargetOutcome.PasswordMissing => PasswordExit,
                    TargetOutcome.RepoMismatch => RepoMismatchExit,
                    TargetOutcome.NotConfirmed => NotConfirmedExit,
                    TargetOutcome.Unreachable => UnreachableExit,
                    TargetOutcome.AlreadyRunning => BusyExit,
                    _ => FailedExit,   // Warnungen, Fehler, abgebrochen
                };
                if (code != 0 && (best == 0 || Array.IndexOf(Precedence, code) < Array.IndexOf(Precedence, best))) best = code;
            }
            return best;
        }
    }
}
