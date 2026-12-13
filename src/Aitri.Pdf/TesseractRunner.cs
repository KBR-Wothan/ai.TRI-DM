using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Startet Tesseract auf der Seite von ai.TRI über <see cref="IProcessLauncher"/>: abgeschottet, mit Speichergrenze (<see cref="MemoryLimit"/>)
    /// und Zeitgrenze im Launcher, mit dem Arbeitsordner <paramref name="workDir"/> als Arbeitsverzeichnis. Schließt die Eingabe sofort und
    /// verwirft die Ausgabe. Tesseract liest das Seitenbild und schreibt seine Ergebnisse (<c>&lt;base&gt;.osd</c>, <c>.pdf</c>, <c>.txt</c>)
    /// nur im Arbeitsordner; alle Namen, die es bekommt, sind relativ dazu, auch die Sprachdaten (<c>--tessdata-dir</c>, siehe
    /// <see cref="TessdataArgument"/>) – Tesseract verarbeitet Pfade nur in der ANSI-Codepage (Ruling R19).
    /// </summary>
    internal sealed class TesseractRunner(IProcessLauncher launcher, string tesseractDir, string workDir)
    {
        /// <summary>So viel Speicher darf Tesseract belegen (1 GB).</summary>
        public const long MemoryLimit = 1L << 30;

        /// <summary>
        /// Eine erkannte Lage (90/180/270°) gilt erst ab dieser „Orientation confidence“ von Tesseract. Abgestimmt mit den Testbildern
        /// (A5, sechs Zeilen 12 Punkt, 200 dpi): gedrehte Seiten 8,2–11,4, gerade 11,4; Leerseiten liefern keine Lage.
        /// </summary>
        public const double OsdMinConfidence = 5.0;

        public string Program => ToolPaths.TesseractExeIn(tesseractDir);

        /// <summary>Die Sprachdaten, wie Tesseract sie bekommt: relativ zum Arbeitsordner (<see cref="TessdataArgument"/>).</summary>
        public string Tessdata => TessdataArgument(workDir, ToolPaths.TessdataIn(tesseractDir));

        /// <summary>Testhaken: bekommt die Nummer jedes gestarteten Prozesses.</summary>
        internal Action<int>? Started { get; init; }

        /// <summary>
        /// Der Pfad der Sprachdaten <paramref name="tessdata"/> für <c>--tessdata-dir</c>, relativ zum Arbeitsordner <paramref name="work"/>:
        /// der gemeinsame Anfang (etwa das Benutzerprofil, in dem Temp-Ordner und Programmordner oft liegen) fällt weg. Liegen beide auf
        /// verschiedenen Laufwerken, der vollständige Pfad.
        /// </summary>
        public static string TessdataArgument(string work, string tessdata) => Path.GetRelativePath(work, tessdata);

        /// <summary>
        /// Lässt sich <paramref name="path"/> in der ANSI-Codepage des Systems darstellen (hin und zurück unverändert)? Nur so kann Tesseract
        /// den Pfad öffnen: es wandelt Argumente und Pfade mit der Codepage des Prozesses (GetACP, Gebietsschema des Systems) – nicht mit der
        /// der Formatkultur. Codepage 0 liefert über den CodePages-Provider genau diese (CP_ACP); ist sie UTF-8 (Beta-Option von Windows),
        /// passt alles. Ein nicht darstellbares Zeichen meldet die strenge Umwandlung als Fehler (statt es still durch „?“ zu ersetzen).
        /// Außer unter Windows immer.
        /// </summary>
        public static bool FitsAnsiCodePage(string path)
        {
            if (!OperatingSystem.IsWindows()) return true;
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);   // gehört zur .NET-Laufzeit; mehrfach ist harmlos
            Encoding ansi;
            try { ansi = Encoding.GetEncoding(0, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException) { return Ascii.IsValid(path); }
            try { return ansi.GetString(ansi.GetBytes(path)) == path; }
            catch (Exception e) when (e is EncoderFallbackException or DecoderFallbackException) { return false; }
        }

        /// <summary>Lage der Seite (OSD): schreibt <c><paramref name="outputBase"/>.osd</c>.</summary>
        public IReadOnlyList<string> OrientationArguments(string image, string outputBase)
            => [image, outputBase, @"--psm", @"0", @"-l", @"osd", @"--tessdata-dir", Tessdata];

        /// <summary>
        /// Erkennung: schreibt die unsichtbare Textebene <c><paramref name="outputBase"/>.pdf</c> („textonly“) und den Text <c>.txt</c>. Die
        /// Ausgaben werden über <c>-c</c> eingeschaltet (die Konfigurationsdateien <c>pdf</c>/<c>txt</c> gehören nicht zum Paket).
        /// </summary>
        public IReadOnlyList<string> RecognitionArguments(string image, string outputBase, string languages, int dpi)
            => [image, outputBase, @"-l", languages, @"--psm", @"3", @"--dpi", dpi.ToString(CultureInfo.InvariantCulture), @"--tessdata-dir", Tessdata,
                @"-c", @"textonly_pdf=1", @"-c", @"tessedit_create_pdf=1", @"-c", @"tessedit_create_txt=1"];

        /// <summary>Ausgang eines Laufs: Exit-Code, nach der Zeitgrenze beendet, an der Speichergrenze beendet.</summary>
        public sealed record Outcome(int ExitCode, bool TimedOut, bool MemoryLimitHit);

        /// <summary>
        /// Führt Tesseract aus und kehrt zurück, wenn es beendet ist; nach <paramref name="timeLimit"/> beendet es der Launcher. Lässt es sich
        /// nicht starten: die Ausnahme des Launchers. Abbruch über <paramref name="ct"/> beendet es sofort (<see cref="OperationCanceledException"/>).
        /// </summary>
        public async Task<Outcome> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeLimit, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            ILimitedProcess process = launcher.Start(Program, arguments, new ProcessLimits(MemoryLimit, timeLimit, Sandboxed: true, WorkDir: workDir, LowPriority: true));
            using (process)
            {
                Started?.Invoke(process.Id);
                // Tesseract liest nichts von der Eingabe
                try { process.Input.Dispose(); }
                catch (IOException) { }
                using (ct.Register(process.Kill))
                {
                    await DiscardAsync(process.Output).ConfigureAwait(false);
                    try { await process.WaitForExitAsync(ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }   // schon beendet (Kill oben)
                }
                int exit = await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);   // kein Prozess bleibt übrig
                ct.ThrowIfCancellationRequested();
                return new Outcome(exit, process.TimeLimitHit, process.MemoryLimitHit);
            }
        }

        /// <summary>Liest die Ausgabe bis zu ihrem Ende und verwirft sie (fester Puffer).</summary>
        static async Task DiscardAsync(Stream output)
        {
            try { await output.CopyToAsync(Stream.Null).ConfigureAwait(false); }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }

        /// <summary>
        /// Drehung im Uhrzeigersinn, die die Seite aufrecht stellt, aus der Ausgabe der Lageerkennung („Rotate: 90“): 90, 180 oder 270 nur ab
        /// „Orientation confidence“ <see cref="OsdMinConfidence"/>; sonst (auch unlesbar) 0.
        /// </summary>
        public static int Rotation(string osd)
        {
            int? rotate = null;
            double? confidence = null;
            foreach (string raw in osd.Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith(@"Rotate:", StringComparison.Ordinal)
                    && int.TryParse(line[@"Rotate:".Length..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int r)) rotate = r;
                else if (line.StartsWith(@"Orientation confidence:", StringComparison.Ordinal)
                    && double.TryParse(line[@"Orientation confidence:".Length..].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double c)) confidence = c;
            }
            return rotate is 90 or 180 or 270 && confidence >= OsdMinConfidence ? rotate.Value : 0;
        }
    }
}
