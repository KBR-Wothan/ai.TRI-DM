using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Liest Dokumente in einem eigenen Prozess (<see cref="ProgramName"/> im Programmordner, darin <see cref="DocumentReader"/>): ein Absturz
    /// der Bibliotheken (z. B. ein Stapelüberlauf in PdfPig), zu viel Speicher (<see cref="MemoryLimit"/>, der Prozess wird an der Grenze
    /// beendet) oder zu lange Arbeit (<see cref="TimeLimit"/> je Datei) trifft nur ihn – ai.TRI meldet es als <see cref="FsException"/> mit
    /// klarer Meldung und läuft weiter. Ein Abbruch über ct beendet den Prozess sofort. Die Datei öffnet der Leseprozess selbst über sein
    /// Dateisystem (lange Pfade, Fehler wie gesperrt oder fehlt kommen wie im Dateisystem zurück). Plattformneutral: gestartet wird über
    /// <see cref="IProcessLauncher"/>.
    /// </summary>
    public sealed class IsolatedDocumentReader(IProcessLauncher launcher, string program) : IDocumentReader
    {
        /// <summary>Name des Leseprogramms (unter Windows mit „.exe“), siehe <see cref="ProgramIn"/>.</summary>
        public const string ProgramName = @"aitri-docreader";

        /// <summary>So viel Speicher darf der Leseprozess belegen (768 MB).</summary>
        public const long DefaultMemoryLimit = 768L << 20;

        /// <summary>So lange darf das Lesen einer Datei dauern (60 s ab dem Start des Leseprozesses).</summary>
        public static readonly TimeSpan DefaultTimeLimit = TimeSpan.FromSeconds(60);

        public long MemoryLimit { get; init; } = DefaultMemoryLimit;

        public TimeSpan TimeLimit { get; init; } = DefaultTimeLimit;

        /// <summary>Testhaken: bekommt die Nummer des Leseprozesses, sobald er läuft.</summary>
        internal Action<int>? Started { get; init; }

        /// <summary>Pfad des Leseprogramms im Ordner <paramref name="dir"/> (es liegt neben ai.TRI).</summary>
        public static string ProgramIn(string dir) => FsPath.Combine(dir, OperatingSystem.IsWindows() ? ProgramName + @".exe" : ProgramName);

        public async Task<DocumentContent> ReadAsync(string path, int maxPages, int maxChars, bool imagesIfNoText, CancellationToken ct)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxPages, 1);
            ArgumentOutOfRangeException.ThrowIfNegative(maxChars);
            // unbekannter Typ, Bild ohne Wunsch nach Bildern: ohne Leseprozess
            if (DocumentReader.WithoutReading(path, imagesIfNoText) is { } nothing) return nothing;
            ct.ThrowIfCancellationRequested();
            byte[] request = DocReaderProtocol.WriteRequest(new(path, maxPages, maxChars, imagesIfNoText, L.Current));
            ILimitedProcess process;
            try
            {
                process = launcher.Start(program, [], new ProcessLimits(MemoryLimit));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw new FsException(FsError.Other, path, L.F("Das Programm zum Lesen von Dokumenten ({0}) lässt sich nicht starten: {1}", ProgramName, e.Message));
            }
            using (process)
            {
                Started?.Invoke(process.Id);
                using var timeout = new CancellationTokenSource(TimeLimit);
                using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
                byte[]? answer;
                // Abbruch und Zeitgrenze beenden den Prozess; damit endet auch seine Ausgabe
                using (either.Token.Register(process.Kill))
                {
                    answer = await ExchangeAsync(process, request, DocReaderProtocol.MaxAnswerBytes(maxChars)).ConfigureAwait(false);
                    if (answer == null) process.Kill();   // mehr als eine gültige Antwort: nicht weiter zuhören
                    try { await process.WaitForExitAsync(either.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }   // schon beendet (Kill oben)
                }
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);   // kein Prozess bleibt übrig
                ct.ThrowIfCancellationRequested();
                if (process.MemoryLimitHit)
                    throw new FsException(FsError.Other, path, L.F("Die Datei lässt sich nicht lesen: das Lesen braucht zu viel Speicher (über {0}).",
                        Format.Size(MemoryLimit, CultureInfo.CurrentCulture)));
                if (answer != null)
                {
                    try { return DocReaderProtocol.ReadAnswer(answer, path, maxChars); }
                    catch (InvalidDataException) { }   // unvollständig: Absturz oder Zeitgrenze
                }
                if (timeout.IsCancellationRequested)
                    throw new FsException(FsError.Other, path, L.F("Die Datei lässt sich nicht lesen: das Lesen dauert zu lange (über {0} s).",
                        Math.Max(1, (int)Math.Round(TimeLimit.TotalSeconds))));
                Trace.TraceWarning(@"IsolatedDocumentReader: Leseprozess ohne gültige Antwort beendet");
                throw new FsException(FsError.Other, path, L.T("Die Datei lässt sich nicht lesen: zu groß, zu aufwendig oder beschädigt."));
            }
        }

        /// <summary>
        /// Schickt die Anfrage und liest die Ausgabe bis zu ihrem Ende (Prozess fertig oder beendet). Null, wenn sie länger würde als
        /// <paramref name="max"/>. Ist der Prozess schon weg, scheitert das Schreiben still – die Ausgabe ist dann leer.
        /// </summary>
        static async Task<byte[]?> ExchangeAsync(ILimitedProcess process, byte[] request, long max)
        {
            try
            {
                await process.Input.WriteAsync(request).ConfigureAwait(false);
                await process.Input.FlushAsync().ConfigureAwait(false);
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            var answer = new MemoryStream();
            var buffer = new byte[81920];
            try
            {
                int n;
                while ((n = await process.Output.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                {
                    if (answer.Length + n > max) return null;
                    answer.Write(buffer, 0, n);
                }
            }
            catch (IOException) { }   // Leitung abgerissen: was bis dahin kam, wird geprüft
            return answer.ToArray();
        }
    }
}
