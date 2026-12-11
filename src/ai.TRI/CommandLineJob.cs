using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// <c>ai.TRI.exe --job "&lt;Name&gt;"</c> (Konzept 5.1 „Kommandozeile“): arbeitet einen Job einmal ab, ohne Fenster, und endet – vor dem
    /// Start von Avalonia (<see cref="RunFromArgs"/>). Ablauf: Job prüfen (fehlt → 2); läuft ein Infobereich-Prozess für diesen Einstellungsort,
    /// führt er den Lauf aus (<see cref="JobChannelClient.TryRunAsync"/> mit Warten); sonst läuft er hier (<see cref="JobHost"/>; läuft der Job
    /// anderswo schon → 3). Ausgabe: Zusammenfassung und Protokollpfad. Rückgabewert nach <see cref="RunOutcome"/> (<see cref="ExitCode"/>). Für
    /// einen Job ohne Zeitplan genügt die Vorautorisierung zum Senden (Auslöser <see cref="RunReason.CommandLine"/>).
    /// </summary>
    public static class CommandLineJob
    {
        /// <summary>Der Schalter auf der Kommandozeile.</summary>
        public const string Option = @"--job";

        /// <summary>Rückgabewert bei falschem Aufruf (wie ein ungültiger Job).</summary>
        const int UsageExit = 2;

        /// <summary>Rückgabewert nach dem Ergebnis: Done 0, DoneWithErrors 1, KiSkipped 4, Busy 3, Failed 1, InvalidJob 2.</summary>
        public static int ExitCode(RunOutcome o) => o switch
        {
            RunOutcome.Done => 0,
            RunOutcome.DoneWithErrors => 1,
            RunOutcome.KiSkipped => 4,
            RunOutcome.Busy => 3,
            RunOutcome.Failed => 1,
            RunOutcome.InvalidJob => 2,
            _ => 1,
        };

        /// <summary>
        /// Arbeitet den Job ab (siehe Klasse) und gibt Zusammenfassung und Protokollpfad aus: alles, was lief (auch mit Fehlern oder ohne
        /// Benennung), auf <paramref name="output"/>; was nicht lief (fehlt, ungültig, läuft schon, gescheitert), auf <paramref name="error"/>.
        /// Läuft nie auf einem UI-Thread.
        /// </summary>
        public static async Task<int> RunAsync(string jobName, HeadlessRuntime rt, TextWriter output, TextWriter error)
        {
            ArgumentNullException.ThrowIfNull(jobName);
            ArgumentNullException.ThrowIfNull(rt);
            ArgumentNullException.ThrowIfNull(output);
            ArgumentNullException.ThrowIfNull(error);

            JobDefinition? job;
            try
            {
                job = await Task.Run(() => rt.Jobs.Get(jobName)).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                error.WriteLine(L.F("Die Jobs ließen sich nicht lesen: {0}", e.Message));
                return ExitCode(RunOutcome.Failed);
            }
            if (job == null)
            {
                error.WriteLine(L.F("Den Job „{0}“ gibt es nicht.", jobName));
                foreach (string problem in rt.Jobs.Problems) error.WriteLine(problem);
                return ExitCode(RunOutcome.InvalidJob);
            }

            RunResult? result = await JobChannelClient.TryRunAsync(rt.PipeName, job.Name, RunReason.CommandLine, wait: true, CancellationToken.None)
                .ConfigureAwait(false);
            bool handedOver = result != null;
            result ??= await rt.Host.RunAsync(job.Name, RunReason.CommandLine, CancellationToken.None).ConfigureAwait(false);

            bool ran = result.Outcome is RunOutcome.Done or RunOutcome.DoneWithErrors or RunOutcome.KiSkipped;
            TextWriter to = ran ? output : error;
            if (handedOver) to.WriteLine(L.T("Ausgeführt vom Infobereich-Prozess."));
            to.WriteLine(result.Summary);
            if (result.LogPath != null) to.WriteLine(L.F("Protokoll: {0}", result.LogPath));
            return ExitCode(result.Outcome);
        }

        /// <summary>
        /// Einstieg aus <c>Program.Main</c> für <c>--job "&lt;Name&gt;"</c>: Laufzeit ohne Fenster aufbauen, Ausgabe in die aufrufende Konsole
        /// leiten, Job abarbeiten. Falscher Aufruf (kein oder mehr als ein Name) → 2 mit Hinweis. Ein unerwarteter Fehler → 1 mit Meldung.
        /// </summary>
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
                return ExitCode(RunOutcome.Failed);
            }
            rt.Platform.Integration.AttachParentConsole();
            try
            {
                if (args.Length != 2 || args[0] != Option || string.IsNullOrWhiteSpace(args[1]))
                {
                    Console.Error.WriteLine(L.T("Aufruf: ai.TRI.exe --job \"<Name des Jobs>\""));
                    return UsageExit;
                }
                if (rt.Place.Warning is { } warning) Console.Error.WriteLine(warning);
                return RunAsync(args[1], rt, Console.Out, Console.Error).GetAwaiter().GetResult();
            }
            catch (Exception e)
            {
                // ohne Fenster nie ein Absturzdialog: Meldung und Rückgabewert
                Trace.TraceError(@"CommandLineJob: " + e.GetType().Name);
                Console.Error.WriteLine(L.F("Lauf gescheitert: {0}", KiSafeMessage.For(e, null)));
                return ExitCode(RunOutcome.Failed);
            }
            finally
            {
                Console.Out.Flush();
                Console.Error.Flush();
            }
        }
    }
}
