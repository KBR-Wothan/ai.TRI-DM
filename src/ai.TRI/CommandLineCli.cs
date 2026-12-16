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
    /// (Plan U4), damit Aufgabenplanung und Skripte weiterlaufen. Ein Spiegel-Job aus den Jobs von ai.TRI läuft über
    /// <see cref="Resilienz.TargetJobRunner"/> mit Laufoptionen (<see cref="JobRunOptions"/>: ziel, full, dryrun – beide zusammen ein Probelauf
    /// des Abgleichs; Laufsperre, Protokoll, Zustand wie jeder Lauf, im eigenen Prozess); jeder andere Name geht an den Sicherungskern
    /// (<see cref="Resilienz.BackupCli"/>, Aufträge in jobs.json). Rückgabewerte wie beim ArchiveManager: 0 in Ordnung, 2 falscher Aufruf,
    /// 3 Job/Ziel nicht gefunden, 4 rclone fehlt, 5 Jobs nicht lesbar, 13 Fehler, 14 Ziel nicht erreichbar, 15 läuft bereits,
    /// 16 Anmeldung, 17 Speicher voll, 18 gesperrt, 19 Ziel nicht bestätigt (Erstlauf-Bestätigung, R4). Nur unter Windows.
    /// </summary>
    public static class CommandLineCli
    {
        /// <summary>Der Schalter auf der Kommandozeile.</summary>
        public const string Option = @"--cli";

        internal const int UsageExit = 2, NotFoundExit = 3, RcloneMissingExit = 4, UnreadableExit = 5, FailedExit = 13, BusyExit = 15,
            NotConfirmedExit = 19;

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
                return Run(name, options, rt.Jobs, Console.Out, Console.Error);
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

        /// <summary>Führt den Lauf aus (siehe Klasse) und gibt je Ziel Ergebnis und Protokollpfad aus.</summary>
        internal static int Run(string name, Dictionary<string, string> options, JobStore jobs, TextWriter output, TextWriter error)
        {
            if (!OperatingSystem.IsWindows())
            {
                error.WriteLine(L.T("Spiegeln gibt es bisher nur unter Windows."));
                return FailedExit;
            }
            JobDefinition? job;
            try { job = Find(jobs, name); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                error.WriteLine(L.F("Die Jobs ließen sich nicht lesen: {0}", e.Message));
                return UnreadableExit;
            }
            if (job == null) return Resilienz.BackupCli.Run(name, options);   // Aufträge des Sicherungskerns (jobs.json)
            if (job is not MirrorJob mirror)
            {
                error.WriteLine(L.F("„{0}“ ist kein Job zum Spiegeln – dafür: ai.TRI.exe --job \"{0}\"", job.Name));
                return NotFoundExit;
            }

            options.TryGetValue(@"ziel", out string? target);
            if (!string.IsNullOrWhiteSpace(target) && Resilienz.TargetJobRunner.FindTarget(mirror, target) == null)
            {
                error.WriteLine(L.F("Ziel nicht gefunden: {0}", target));
                return NotFoundExit;
            }
            var run = new JobRunOptions(
                DryRun: options.TryGetValue(@"dryrun", out string? d) && d == @"1",
                Full: options.TryGetValue(@"full", out string? f) && f == @"1",
                TargetId: string.IsNullOrWhiteSpace(target) ? null : target);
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

            // derselbe Lauf mit Optionen wie überall (Laufsperre, Protokoll, Zustand, Bestätigung); hier im eigenen Prozess
            RunResult result = new Resilienz.TargetJobRunner(jobs, Resilienz.TargetJobRunner.MirrorKind).RunAsync(mirror, RunReason.CommandLine, run, null, CancellationToken.None)
                .GetAwaiter().GetResult();
            IReadOnlyList<TargetResult> targets = result.Targets ?? [];
            foreach (TargetResult t in targets)
            {
                output.WriteLine(L.F("{0} -> {1}: {2}", mirror.Name, t.TargetName, Resilienz.TargetJobRunner.OutcomeText(t.Outcome)));
                if (t.Outcome == TargetOutcome.NotConfirmed) output.WriteLine(t.Detail);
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
        /// Rückgabewert über alle Ziele: 16 &gt; 17 &gt; 18 &gt; 19 &gt; 14 &gt; 15 &gt; 13 &gt; 0 (wie beim ArchiveManager; 19 = Ziel nicht bestätigt,
        /// Warnungen 13, abgebrochen 13).
        /// </summary>
        internal static int ExitCode(IReadOnlyList<TargetResult> targets) =>
            Resilienz.BackupCli.ExitCode(targets.Where(t => t.Outcome != TargetOutcome.NotConfirmed).Select(t => Resilienz.TargetJobRunner.ToBackupResult(t.Outcome)),
                targets.Any(t => t.Outcome == TargetOutcome.NotConfirmed));
    }
}
