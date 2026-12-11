using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// PDF-Arbeit des Belegeingangs auf der Seite von ai.TRI. Die PDF selbst öffnet nur der Hilfsprozess (<see cref="ProgramName"/> im
    /// Programmordner, darin <see cref="PdfInspector"/>), gestartet über <see cref="IProcessLauncher"/> mit Speichergrenze
    /// (<see cref="MemoryLimit"/>): ein Absturz der Bibliotheken, zu viel Speicher oder zu lange Arbeit trifft nur ihn, die Datei gilt dann als
    /// beschädigt. ai.TRI prüft Endung und Größe selbst, liest die Datei über <paramref name="fs"/> (lange Pfade, Netzlaufwerke, Fehler wie
    /// überall) und schickt die Bytes im Auftrag – der Hilfsprozess öffnet keine Datei und braucht keine Plattform. Die Texte für den Nutzer
    /// entstehen hier aus der Antwort (der Hilfsprozess kennt keine Sprache).
    /// </summary>
    public sealed class IsolatedPdfTools(IProcessLauncher launcher, IFileSystem fs, string program, string tesseractDir) : IPdfTools
    {
        /// <summary>Name des Hilfsprogramms (unter Windows mit „.exe“), siehe <see cref="ProgramIn"/>.</summary>
        public const string ProgramName = @"aitri-pdftool";

        /// <summary>So viel Speicher darf der Hilfsprozess belegen (768 MB).</summary>
        public const long DefaultMemoryLimit = 768L << 20;

        /// <summary>So lange darf die Prüfung einer Datei dauern (60 s ab dem Start des Hilfsprozesses).</summary>
        public static readonly TimeSpan DefaultInspectTimeLimit = TimeSpan.FromSeconds(60);

        public long MemoryLimit { get; init; } = DefaultMemoryLimit;

        /// <summary>Ordner von Tesseract (Texterkennung); die Prüfung braucht ihn nicht.</summary>
        public string TesseractDir { get; } = tesseractDir;

        /// <summary>Testhaken: Zeitgrenze der Prüfung.</summary>
        internal TimeSpan InspectTimeLimit { get; init; } = DefaultInspectTimeLimit;

        /// <summary>Testhaken: bekommt die Nummer des Hilfsprozesses, sobald er läuft.</summary>
        internal Action<int>? Started { get; init; }

        /// <summary>Pfad des Hilfsprogramms im Ordner <paramref name="dir"/> (es liegt neben ai.TRI).</summary>
        public static string ProgramIn(string dir) => FsPath.Combine(dir, OperatingSystem.IsWindows() ? ProgramName + @".exe" : ProgramName);

        public async Task<PdfCheck> InspectAsync(string path, long maxBytes, int maxPages, CancellationToken ct)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
            ArgumentOutOfRangeException.ThrowIfLessThan(maxPages, 1);
            if (!string.Equals(Path.GetExtension(FsPath.Name(path)), @".pdf", StringComparison.OrdinalIgnoreCase))
                return Rejected(PdfVerdict.NotPdf, L.T("die Endung ist nicht .pdf"));
            ct.ThrowIfCancellationRequested();
            long limit = Math.Min(maxBytes, PdfToolProtocol.MaxPdfBytes);
            FileEntry? entry = fs.Stat(path);
            if (entry == null || entry.IsDir) throw new FsException(FsError.NotFound, path, L.T("Nicht (mehr) vorhanden"));
            // zu groß: nichts gelesen, kein Hilfsprozess
            if (entry.Size > limit) return TooLarge(entry.Size, limit);
            ReadOnlyMemory<byte>? pdf = await ReadAsync(path, entry.Size, limit, ct).ConfigureAwait(false);
            if (pdf == null) return TooLarge(limit + 1, limit);   // beim Lesen über die Grenze gewachsen

            Run run = await RunAsync(path, PdfToolProtocol.InspectRequest(pdf.Value, maxPages), PdfToolProtocol.MaxAnswerBytes, InspectTimeLimit, ct)
                .ConfigureAwait(false);
            if (run.Answer != null)
            {
                try
                {
                    PdfInspection inspection = PdfToolProtocol.ReadInspectAnswer(run.Answer);
                    // zu wenig Speicher, bevor die Speichergrenze den Prozess beendet hat (der GC meldet es zuerst): wie die Grenze
                    if (inspection.Reason == PdfReason.CheckFailed && inspection.Message == nameof(OutOfMemoryException))
                        return Rejected(PdfVerdict.Damaged, Aborted(run with { MemoryLimitHit = true }));
                    return inspection.ToCheck(maxPages);
                }
                catch (PdfToolUnavailableException e)
                {
                    throw new FsException(FsError.Other, path, L.F("Das Programm zur PDF-Prüfung ({0}) ist unvollständig: {1} fehlt.",
                        ProgramName, PdfInspection.Shown(e.Message)));
                }
                catch (InvalidDataException) { }   // unvollständig: Absturz, Grenze oder unpassende Antwort
            }
            return Rejected(PdfVerdict.Damaged, Aborted(run));
        }

        static PdfCheck Rejected(PdfVerdict verdict, string detail) => new(verdict, detail, 0, false, false, false, null);

        static PdfCheck TooLarge(long size, long limit)
            => Rejected(PdfVerdict.TooLarge, L.F("{0} (höchstens {1})", Format.Size(size, CultureInfo.CurrentCulture), Format.Size(limit, CultureInfo.CurrentCulture)));

        /// <summary>Text, warum die Prüfung keine gültige Antwort brachte: Speichergrenze, Zeitgrenze oder Absturz.</summary>
        string Aborted(Run run)
        {
            if (run.MemoryLimitHit)
                return L.F("Prüfung abgebrochen: braucht zu viel Speicher (über {0})", Format.Size(MemoryLimit, CultureInfo.CurrentCulture));
            if (run.TimedOut)
                return L.F("Prüfung abgebrochen: dauert zu lange (über {0} s)", Math.Max(1, (int)Math.Round(run.TimeLimit.TotalSeconds)));
            Trace.TraceWarning(@"IsolatedPdfTools: Hilfsprozess ohne gültige Antwort beendet");
            return L.T("Prüfung abgebrochen: das Prüfprogramm hat keine gültige Antwort gegeben");
        }

        /// <summary>
        /// Liest die Datei über das Dateisystem von ai.TRI. Null, wenn sie dabei größer als <paramref name="limit"/> wird. Fehler als
        /// <see cref="FsException"/> mit dem Pfad.
        /// </summary>
        async Task<ReadOnlyMemory<byte>?> ReadAsync(string path, long size, long limit, CancellationToken ct)
        {
            try
            {
                using Stream s = fs.OpenRead(path);
                var data = new MemoryStream((int)Math.Min(size, limit));
                var buffer = new byte[81920];
                int n;
                while ((n = await s.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    if (data.Length + n > limit) return null;
                    data.Write(buffer, 0, n);
                }
                return new ReadOnlyMemory<byte>(data.GetBuffer(), 0, (int)data.Length);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && e is not FsException)
            {
                throw new FsException(e switch
                {
                    FileNotFoundException or DirectoryNotFoundException => FsError.NotFound,
                    UnauthorizedAccessException => FsError.AccessDenied,
                    PathTooLongException => FsError.PathTooLong,
                    _ => FsError.Other,
                }, path, e.Message);
            }
        }

        // ---------- Hilfsprozess ----------
        // Die Zeitgrenze steht nur hier (eigener Zeitgeber, danach Kill); sobald der Launcher sie selbst kann, wandert sie dorthin.

        /// <summary>Ein Lauf des Hilfsprozesses: seine Ausgabe (null = länger als erlaubt) und warum er ggf. beendet wurde.</summary>
        sealed record Run(byte[]? Answer, bool MemoryLimitHit, bool TimedOut, TimeSpan TimeLimit);

        /// <summary>
        /// Startet den Hilfsprozess, schickt den Auftrag und liest die Antwort. Zeitgrenze ab dem Start, danach wird er beendet; ein Abbruch
        /// über <paramref name="ct"/> beendet ihn sofort (dann <see cref="OperationCanceledException"/>). Kehrt erst zurück, wenn er beendet
        /// ist. Lässt er sich nicht starten: <see cref="FsException"/>.
        /// </summary>
        async Task<Run> RunAsync(string path, IReadOnlyList<ReadOnlyMemory<byte>> request, int maxAnswer, TimeSpan timeLimit, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            ILimitedProcess process;
            try
            {
                process = launcher.Start(program, [], new ProcessLimits(MemoryLimit));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw new FsException(FsError.Other, path, L.F("Das Programm zur PDF-Prüfung ({0}) lässt sich nicht starten: {1}", ProgramName, e.Message));
            }
            using (process)
            {
                Started?.Invoke(process.Id);
                using var timeout = new CancellationTokenSource(timeLimit);
                using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
                byte[]? answer;
                // Abbruch und Zeitgrenze beenden den Prozess; damit enden auch seine Ein- und Ausgabe
                using (either.Token.Register(process.Kill))
                {
                    answer = await ExchangeAsync(process, request, maxAnswer).ConfigureAwait(false);
                    if (answer == null) process.Kill();   // mehr als eine gültige Antwort: nicht weiter zuhören
                    try { await process.WaitForExitAsync(either.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }   // schon beendet (Kill oben)
                }
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);   // kein Prozess bleibt übrig
                ct.ThrowIfCancellationRequested();
                return new Run(answer, process.MemoryLimitHit, timeout.IsCancellationRequested, timeLimit);
            }
        }

        /// <summary>
        /// Schickt den Auftrag und liest die Ausgabe bis zu ihrem Ende (Prozess fertig oder beendet). Null, wenn sie länger würde als
        /// <paramref name="max"/>. Ist der Prozess schon weg, scheitert das Schreiben still – die Ausgabe ist dann leer.
        /// </summary>
        static async Task<byte[]?> ExchangeAsync(ILimitedProcess process, IReadOnlyList<ReadOnlyMemory<byte>> request, int max)
        {
            try
            {
                foreach (ReadOnlyMemory<byte> part in request) await process.Input.WriteAsync(part).ConfigureAwait(false);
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
            catch (ObjectDisposedException) { }
            return answer.ToArray();
        }
    }
}
