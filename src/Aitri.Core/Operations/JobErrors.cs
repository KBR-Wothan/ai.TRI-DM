using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Fehler einzelner Dateien eines Auftrags: fragt Wiederholen / Überspringen / Alle überspringen / Abbrechen (bei InUse mit den
    /// sperrenden Programmen), merkt sich „Alle überspringen“ für den Rest des Auftrags und trägt Übersprungenes in die Issues ein.
    /// Für alle Dateiaufträge gedacht (Kopieren, Verschieben, Löschen).
    /// </summary>
    internal sealed class JobErrors(Job job, JobContext ctx, IShell shell)
    {
        bool _skipAll;

        public static FsException NotFound(string path) => new(FsError.NotFound, path, L.T("Nicht (mehr) vorhanden"));

        public static FsException AlreadyExists(string path) => new(FsError.AlreadyExists, path, L.T("Am Ziel existiert bereits ein Element mit diesem Namen"));

        /// <summary>Führt eine Löschaktion aus; ist der Pfad schon weg, gilt sie als erledigt (andere Fehler gehen weiter).</summary>
        public static void IfPresent(string path, Action delete)
        {
            try { delete(); }
            catch (Exception e) when (Classify(e, path)?.Error == FsError.NotFound) { }
        }

        /// <summary>
        /// Ausnahmen des Dateisystems als <see cref="FsException"/> (die Meldung des Systems bleibt erhalten); null für alles andere
        /// (Abbruch, Programmfehler) – das wird nicht als Dateifehler behandelt, sondern beendet den Auftrag.
        /// </summary>
        public static FsException? Classify(Exception e, string path) => e switch
        {
            FsException fe => fe,
            FileNotFoundException or DirectoryNotFoundException => new FsException(FsError.NotFound, path, e.Message),
            PathTooLongException => new FsException(FsError.PathTooLong, path, e.Message),
            UnauthorizedAccessException => new FsException(FsError.AccessDenied, path, e.Message),
            // z. B. FileStream.Flush(true) auf einem virtuellen Laufwerk: „Unzulässige Funktion“ (Code 1) lesbar und als NotSupported
            IOException io when FsErrors.IsNotSupportedCode(FsErrors.Win32Code(io.HResult)) => FsErrors.NotSupported(path, FsErrors.Win32Code(io.HResult)),
            IOException => new FsException(FsError.Other, path, e.Message),
            _ => null,
        };

        /// <summary>Fragt nach (außer nach „Alle überspringen“). True = wiederholen; false = übersprungen und in den Issues. Abbrechen wirft.</summary>
        public async Task<bool> HandleAsync(string displayPath, FsException ex)
        {
            ErrorAnswer answer = ErrorAnswer.Skip;
            if (!_skipAll)
            {
                IReadOnlyList<string> lockedBy = ex.Error == FsError.InUse ? WhoLocks(ex.Path) : Array.Empty<string>();
                answer = await ctx.Prompt.AskErrorAsync(job, new ErrorInfo(displayPath, ex.Error, ex.Message, lockedBy, ex.Detail)).ConfigureAwait(false);
            }
            switch (answer)
            {
                case ErrorAnswer.Retry:
                    return true;
                case ErrorAnswer.SkipAll:
                    _skipAll = true;
                    break;
                case ErrorAnswer.Skip:
                    break;
                default:
                    ctx.Token.ThrowIfCancellationRequested();     // Abbruch des ganzen Auftrags statt Antwort des Nutzers
                    job.AddIssue(new JobIssue(displayPath, ex.Message));
                    throw new JobAbortedException();
            }
            job.AddIssue(new JobIssue(displayPath, ex.Message));
            return false;
        }

        /// <summary>Führt <paramref name="op"/> aus; Dateifehler gehen über <see cref="HandleAsync"/>. Ok = false: übersprungen.</summary>
        public async Task<(bool Ok, T? Value)> TryAsync<T>(string displayPath, Func<T> op)
        {
            while (true)
            {
                ctx.Token.ThrowIfCancellationRequested();
                try
                {
                    return (true, op());
                }
                catch (Exception e) when (Classify(e, displayPath) is { } fe)
                {
                    if (!await HandleAsync(displayPath, fe).ConfigureAwait(false)) return (false, default);
                }
            }
        }

        IReadOnlyList<string> WhoLocks(string path)
        {
            // nur eine Zusatzangabe für die Rückfrage: scheitert sie, wird ohne Programmnamen gefragt
            try { return shell.WhoLocks(path); }
            catch (Exception e) { Trace.WriteLine("JobErrors: WhoLocks warf " + e); return Array.Empty<string>(); }
        }
    }
}
