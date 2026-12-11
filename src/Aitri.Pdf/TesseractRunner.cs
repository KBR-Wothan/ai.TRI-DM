using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Startet Tesseract auf der Seite von ai.TRI über <see cref="IProcessLauncher"/> mit Speichergrenze (<see cref="MemoryLimit"/>), schließt
    /// die Eingabe sofort, verwirft die Ausgabe und beendet den Prozess nach der Zeitgrenze. Tesseract liest das Seitenbild und schreibt seine
    /// Ergebnisse (<c>&lt;base&gt;.osd</c>, <c>.pdf</c>, <c>.txt</c>) nur im Arbeitsordner; Sprachdaten immer über <c>--tessdata-dir</c>.
    /// </summary>
    internal sealed class TesseractRunner(IProcessLauncher launcher, string tesseractDir)
    {
        /// <summary>So viel Speicher darf Tesseract belegen (1 GB).</summary>
        public const long MemoryLimit = 1L << 30;

        /// <summary>
        /// Eine erkannte Lage (90/180/270°) gilt erst ab dieser „Orientation confidence“ von Tesseract. Abgestimmt mit den Testbildern
        /// (A5, sechs Zeilen 12 Punkt, 200 dpi): gedrehte Seiten 8,2–11,4, gerade 11,4; Leerseiten liefern keine Lage.
        /// </summary>
        public const double OsdMinConfidence = 5.0;

        public string Program => ToolPaths.TesseractExeIn(tesseractDir);

        public string Tessdata => ToolPaths.TessdataIn(tesseractDir);

        /// <summary>Testhaken: bekommt die Nummer jedes gestarteten Prozesses.</summary>
        internal Action<int>? Started { get; init; }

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
        /// Führt Tesseract aus und kehrt zurück, wenn es beendet ist. Lässt es sich nicht starten: die Ausnahme des Launchers. Abbruch über
        /// <paramref name="ct"/> beendet es sofort (<see cref="OperationCanceledException"/>).
        /// </summary>
        public async Task<Outcome> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeLimit, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            ILimitedProcess process = launcher.Start(Program, arguments, new ProcessLimits(MemoryLimit));
            using (process)
            {
                Started?.Invoke(process.Id);
                // Tesseract liest nichts von der Eingabe
                try { process.Input.Dispose(); }
                catch (IOException) { }
                (bool _, bool timedOut, int exit) = await ProcessTimeLimit.RunAsync(process, timeLimit, ct, () => DiscardAsync(process.Output))
                    .ConfigureAwait(false);
                return new Outcome(exit, timedOut, process.MemoryLimitHit);
            }
        }

        /// <summary>Liest die Ausgabe bis zu ihrem Ende und verwirft sie (fester Puffer).</summary>
        static async Task<bool> DiscardAsync(Stream output)
        {
            try { await output.CopyToAsync(Stream.Null).ConfigureAwait(false); }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            return true;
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

    /// <summary>
    /// Zeitgrenze der Hilfsprozesse (PDF-Hilfsprogramm, Tesseract) – an genau dieser Stelle, bis der Launcher sie selbst kann (Task 6a):
    /// eigener Zeitgeber ab dem Aufruf, danach <see cref="ILimitedProcess.Kill"/>.
    /// </summary>
    internal static class ProcessTimeLimit
    {
        /// <summary>
        /// Führt <paramref name="exchange"/> (Ein- und Ausgabe) aus und wartet auf das Ende des Prozesses. Nach <paramref name="limit"/> oder
        /// bei Abbruch über <paramref name="ct"/> wird er beendet (dann <see cref="OperationCanceledException"/>). Kehrt erst zurück, wenn er
        /// beendet ist: Ergebnis von <paramref name="exchange"/>, ob die Zeitgrenze abgelaufen ist, Exit-Code.
        /// </summary>
        public static async Task<(T Value, bool TimedOut, int ExitCode)> RunAsync<T>(ILimitedProcess process, TimeSpan limit, CancellationToken ct,
            Func<Task<T>> exchange)
        {
            using var timeout = new CancellationTokenSource(limit);
            using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            T value;
            // Abbruch und Zeitgrenze beenden den Prozess; damit enden auch seine Ein- und Ausgabe
            using (either.Token.Register(process.Kill))
            {
                value = await exchange().ConfigureAwait(false);
                try { await process.WaitForExitAsync(either.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }   // schon beendet (Kill oben)
            }
            int exit = await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);   // kein Prozess bleibt übrig
            ct.ThrowIfCancellationRequested();
            return (value, timeout.IsCancellationRequested, exit);
        }
    }
}
