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
    /// Liest Dokumente in einem eigenen, abgeschotteten Prozess (<see cref="ProgramName"/> im Programmordner, darin <see cref="DocumentReader"/>):
    /// ein Absturz der Bibliotheken (z. B. ein Stapelüberlauf in PdfPig), zu viel Speicher (<see cref="MemoryLimit"/>, der Prozess wird an der
    /// Grenze beendet) oder zu lange Arbeit (<see cref="TimeLimit"/> je Datei, im Launcher) trifft nur ihn – ai.TRI meldet es als
    /// <see cref="FsException"/> mit klarer Meldung und läuft weiter. Ein Abbruch über ct beendet den Prozess sofort. Die Datei liest ai.TRI
    /// selbst über <paramref name="fs"/> (<see cref="Load"/>: lange Pfade, Netzlaufwerke, Fehler wie gesperrt oder fehlt wie im Dateisystem)
    /// und schickt nur ihre Bytes und ihren Namen; der Leseprozess öffnet keine Datei des Nutzers, schreibt nur in seinem Arbeitsordner (TEMP,
    /// danach gelöscht) und startet nichts. Plattformneutral: gestartet wird über <see cref="IProcessLauncher"/>.
    /// </summary>
    public sealed class IsolatedDocumentReader(IProcessLauncher launcher, IFileSystem fs, string program) : IDocumentReader
    {
        /// <summary>Name des Leseprogramms (unter Windows mit „.exe“), siehe <see cref="ProgramIn"/>.</summary>
        public const string ProgramName = @"aitri-docreader";

        /// <summary>So viel Speicher darf der Leseprozess belegen (768 MB).</summary>
        public const long DefaultMemoryLimit = 768L << 20;

        /// <summary>
        /// So lange darf das Lesen einer Datei dauern (60 s ab dem Start des Leseprozesses, in einer <see cref="DocReaderSession"/> je Anfrage).
        /// </summary>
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
            // unbekannter Typ, Bild ohne Wunsch nach Bildern: ohne Lesen, ohne Leseprozess
            if (DocumentReader.WithoutReading(path, imagesIfNoText) is { } nothing) return nothing;
            ct.ThrowIfCancellationRequested();
            // Datei- und Prozessaufrufe nie auf dem aufrufenden (UI-)Thread: ein Netzlaufwerk kann hängen
            byte[] content = await Task.Run(() => Load(fs, path, maxChars, ct), ct).ConfigureAwait(false);
            IReadOnlyList<ReadOnlyMemory<byte>> request = DocReaderProtocol.WriteRequest(
                new DocReaderProtocol.Request(content, FsPath.Name(path), maxPages, maxChars, imagesIfNoText, L.Current));
            // ein eigener Arbeitsordner als TEMP: dort darf der abgeschottete Prozess schreiben (das Open XML SDK legt beim Öffnen eine
            // Temp-Datei an); danach wird er gelöscht
            string work;
            try
            {
                work = launcher.CreateWorkDir();
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw StartFailed(path, e);
            }
            try
            {
                return await RunAsync(path, request, maxChars, work, ct).ConfigureAwait(false);
            }
            finally
            {
                WorkDirs.Delete(work);
            }
        }

        internal static FsException StartFailed(string path, Exception e)
            => new(FsError.Other, path, L.F("Das Programm zum Lesen von Dokumenten ({0}) lässt sich nicht starten: {1}", ProgramName, e.Message));

        /// <summary>
        /// Startet den Leseprozess abgeschottet mit Speicher- und Zeitgrenze, niedriger Priorität und dem Arbeitsordner <paramref name="work"/>,
        /// schickt die Anfrage und wertet die Antwort aus; kehrt erst zurück, wenn der Prozess beendet ist.
        /// </summary>
        async Task<DocumentContent> RunAsync(string path, IReadOnlyList<ReadOnlyMemory<byte>> request, int maxChars, string work, CancellationToken ct)
        {
            ILimitedProcess process;
            try
            {
                process = launcher.Start(program, [], new ProcessLimits(MemoryLimit, TimeLimit, Sandboxed: true, WorkDir: work, LowPriority: true));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw StartFailed(path, e);
            }
            using (process)
            {
                Started?.Invoke(process.Id);
                byte[]? answer;
                // ein Abbruch beendet den Prozess (die Zeitgrenze beendet ihn der Launcher); damit enden auch Ein- und Ausgabe
                using (ct.Register(process.Kill))
                {
                    answer = await ExchangeAsync(process, request, DocReaderProtocol.MaxAnswerBytes(maxChars)).ConfigureAwait(false);
                    if (answer == null) process.Kill();   // kein gültiger Rahmen (abgeschnitten, zu lang): nicht weiter zuhören
                    try { await process.WaitForExitAsync(ct).ConfigureAwait(false); }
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
                if (process.TimeLimitHit)
                    throw new FsException(FsError.Other, path, L.F("Die Datei lässt sich nicht lesen: das Lesen dauert zu lange (über {0} s).",
                        Math.Max(1, (int)Math.Round(TimeLimit.TotalSeconds))));
                Trace.TraceWarning(@"IsolatedDocumentReader: Leseprozess ohne gültige Antwort beendet");
                throw new FsException(FsError.Other, path, L.T("Die Datei lässt sich nicht lesen: zu groß, zu aufwendig oder beschädigt."));
            }
        }

        /// <summary>
        /// Liest die Datei für den Leseprozess über das Dateisystem von ai.TRI (Ruling R31: lange Pfade, Netzlaufwerke, Fehler wie überall):
        /// zuerst <see cref="IFileSystem.Stat"/> – fehlt sie, „nicht vorhanden“; ist sie größer als <see cref="DocumentReader.MaxFileBytes"/>,
        /// dieselbe Meldung wie beim Lesen, ohne etwas zu lesen –, dann über <see cref="IFileSystem.OpenRead"/> nur so viel, wie das Lesen
        /// braucht (<see cref="DocumentReader.ReadLimit"/>: bei Text der Anfang). Fehler: <see cref="FsException"/> mit dem Pfad; unbekannter
        /// Typ: <see cref="FsException"/>, ohne die Datei anzufassen.
        /// </summary>
        internal static byte[] Load(IFileSystem fs, string path, int maxChars, CancellationToken ct)
        {
            long limit = DocumentReader.ReadLimit(path, maxChars, out bool cut);
            ct.ThrowIfCancellationRequested();
            FileEntry? entry = fs.Stat(path);
            if (entry == null) throw new FsException(FsError.NotFound, path, L.T("Nicht (mehr) vorhanden"));
            if (!cut && !entry.IsDir && entry.Size > limit) throw DocumentReader.TooLarge(path);
            using Stream s = fs.OpenRead(path);
            return DocumentReader.Load(s, path, limit, cut, ct);
        }

        /// <summary>
        /// Schickt die eine Anfrage, schließt die Eingabe (danach beendet sich der Leseprozess nach seiner Antwort) und liest genau einen
        /// Rahmen (Protokoll v3). Null, wenn keiner vollständig kommt (Absturz, Grenze, Abbruch) oder er länger wäre als <paramref name="max"/>.
        /// Ist der Prozess schon weg, scheitert das Schreiben still – die Ausgabe ist dann leer.
        /// </summary>
        static async Task<byte[]?> ExchangeAsync(ILimitedProcess process, IReadOnlyList<ReadOnlyMemory<byte>> request, long max)
        {
            try
            {
                foreach (ReadOnlyMemory<byte> part in request) await process.Input.WriteAsync(part).ConfigureAwait(false);
                await process.Input.FlushAsync().ConfigureAwait(false);
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            try { process.Input.Dispose(); }
            catch (IOException) { }   // schon beendet: die Leitung ist zu
            try
            {
                return await DocReaderProtocol.ReadFrameAsync(process.Output, max).ConfigureAwait(false);
            }
            catch (InvalidDataException)
            {
                return null;
            }
        }
    }
}
