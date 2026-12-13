using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// PDF-Arbeit des Belegeingangs auf der Seite von ai.TRI. Die PDF selbst öffnet nur der Hilfsprozess (<see cref="ProgramName"/> im
    /// Programmordner, darin <see cref="PdfInspector"/>, <see cref="PageRenderer"/> und <see cref="TextLayerWriter"/>), gestartet über
    /// <see cref="IProcessLauncher"/> abgeschottet, mit Speichergrenze (<see cref="MemoryLimit"/>) und Zeitgrenze im Launcher: ein Absturz der
    /// Bibliotheken, zu viel Speicher oder zu lange Arbeit trifft nur ihn, und schreiben kann er nur im Arbeitsordner. ai.TRI liest die
    /// Dateien des Nutzers über <paramref name="fs"/> (lange Pfade, Netzlaufwerke, Fehler wie überall) und schickt die Bytes im Auftrag bzw.
    /// legt sie in einen Arbeitsordner des Launchers (<see cref="IProcessLauncher.CreateWorkDir"/>), der Arbeitsverzeichnis der Hilfsprozesse
    /// ist; Ergebnisse schreibt es über <paramref name="fs"/> an ihr Ziel. Tesseract startet es ebenso über den Launcher
    /// (<see cref="TesseractRunner"/>, nur relative Pfade). Die Texte für den Nutzer entstehen hier aus den Antworten (der Hilfsprozess kennt
    /// keine Sprache).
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

        /// <summary>Testhaken: bekommt die Nummer jedes Hilfsprozesses (auch Tesseract), sobald er läuft.</summary>
        internal Action<int>? Started { get; init; }

        /// <summary>Die Sprachen, die <see cref="Unavailable"/> verlangt.</summary>
        static readonly string[] RequiredLanguages = [@"deu", @"eng", @"osd"];

        /// <summary>Sprachen für Tesseract: Namen aus Buchstaben, Ziffern und „_“, mit „+“ verbunden (z. B. <c>deu+eng</c>).</summary>
        static readonly Regex LanguagePattern = new(@"\A[A-Za-z0-9_]+(\+[A-Za-z0-9_]+)*\z", RegexOptions.CultureInvariant);

        /// <summary>Höchstgröße der Lage- und Textdateien von Tesseract, die ai.TRI liest.</summary>
        const int MaxOsdBytes = 64 << 10, MaxTextBytes = 4 << 20;

        /// <summary>Pfad des Hilfsprogramms im Ordner <paramref name="dir"/> (es liegt neben ai.TRI).</summary>
        public static string ProgramIn(string dir) => FsPath.Combine(dir, OperatingSystem.IsWindows() ? ProgramName + @".exe" : ProgramName);

        // ---------- Prüfung ----------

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

            // startet der Hilfsprozess nicht oder ist er unvollständig, ist nicht die Datei schuld: PdfToolsUnavailableException (eine FsException)
            Run run = await RunAsync(PdfToolProtocol.InspectRequest(pdf.Value, maxPages), PdfToolProtocol.MaxAnswerBytes, null, InspectTimeLimit, ct,
                e => new PdfToolsUnavailableException(path, L.F("Das Programm zur PDF-Prüfung ({0}) lässt sich nicht starten: {1}", ProgramName, e.Message)))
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
                    throw new PdfToolsUnavailableException(path, L.F("Das Programm zur PDF-Prüfung ({0}) ist unvollständig: {1} fehlt.",
                        ProgramName, PdfInspection.Shown(e.Message)));
                }
                catch (InvalidDataException) { }   // unvollständig: Absturz, Grenze oder unpassende Antwort
            }
            return Rejected(PdfVerdict.Damaged, Aborted(run));
        }

        static PdfCheck Rejected(PdfVerdict verdict, string detail) => new(verdict, detail, 0, false, false, false, null);

        static PdfCheck TooLarge(long size, long limit) => Rejected(PdfVerdict.TooLarge, SizeOver(size, limit));

        static string SizeOver(long size, long limit)
            => L.F("{0} (höchstens {1})", Format.Size(size, CultureInfo.CurrentCulture), Format.Size(limit, CultureInfo.CurrentCulture));

        /// <summary>Text, warum die Prüfung keine gültige Antwort brachte: Speichergrenze, Zeitgrenze oder Absturz.</summary>
        string Aborted(Run run)
        {
            if (run.MemoryLimitHit)
                return L.F("Prüfung abgebrochen: braucht zu viel Speicher (über {0})", Format.Size(MemoryLimit, CultureInfo.CurrentCulture));
            if (run.TimedOut)
                return L.F("Prüfung abgebrochen: dauert zu lange (über {0} s)", Seconds(run.TimeLimit));
            Trace.TraceWarning(@"IsolatedPdfTools: Hilfsprozess ohne gültige Antwort beendet");
            return L.T("Prüfung abgebrochen: das Prüfprogramm hat keine gültige Antwort gegeben");
        }

        static int Seconds(TimeSpan t) => Math.Max(1, (int)Math.Round(t.TotalSeconds));

        // ---------- Werkzeuge vorhanden? ----------

        public string? Unavailable() => ProgramMissing() ?? TesseractMissing(RequiredLanguages) ?? TessdataUnreachable();

        string? ProgramMissing() => File.Exists(program) ? null : L.F("Das PDF-Hilfsprogramm ({0}) fehlt.", ProgramName);

        /// <summary>
        /// Kann Tesseract die Sprachdaten vom Arbeitsordner aus öffnen (Ruling R19)? Dafür legt der Launcher kurz einen Arbeitsordner an
        /// (dort, wo auch die Texterkennung arbeitet) und löscht ihn gleich wieder; gestartet wird nichts. Null = ja, sonst die Meldung.
        /// </summary>
        string? TessdataUnreachable()
        {
            string probe;
            try { probe = launcher.CreateWorkDir(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return L.F("Die Texterkennung kann keinen Arbeitsordner anlegen: {0}", e.Message);
            }
            try { return TessdataProblem(probe); }
            finally { WorkDirs.Delete(probe); }
        }

        /// <summary>
        /// Null, wenn Tesseract die Sprachdaten vom Arbeitsordner <paramref name="work"/> aus öffnen kann: der Pfad, den es dafür bekommt
        /// (relativ, <see cref="TesseractRunner.TessdataArgument"/>), lässt sich in der ANSI-Codepage darstellen. Sonst die Meldung.
        /// </summary>
        string? TessdataProblem(string work)
            => TesseractRunner.FitsAnsiCodePage(TesseractRunner.TessdataArgument(work, ToolPaths.TessdataIn(TesseractDir))) ? null
                : L.T("Die Texterkennung kann den Programmordner nicht lesen: Der Pfad enthält Zeichen, die Tesseract nicht verarbeitet. "
                    + "Bitte ai.TRI in einen Ordner mit einfachem Namen verschieben.");

        /// <summary>Null, wenn Tesseract und die Sprachdaten zu <paramref name="languages"/> da sind; sonst die Meldung, was fehlt.</summary>
        string? TesseractMissing(IEnumerable<string> languages)
        {
            if (string.IsNullOrWhiteSpace(TesseractDir) || !File.Exists(ToolPaths.TesseractExeIn(TesseractDir)))
                return L.T("Das Programm zur Texterkennung (Tesseract) fehlt.");
            string tessdata = ToolPaths.TessdataIn(TesseractDir);
            List<string> missing = languages.Distinct(StringComparer.Ordinal)
                .Where(l => !File.Exists(Path.Combine(tessdata, l + @".traineddata"))).ToList();
            return missing.Count == 0 ? null : L.F("Für die Texterkennung (Tesseract) fehlen Sprachdaten: {0}", string.Join(@", ", missing));
        }

        // ---------- Texterkennung ----------

        public async Task<OcrResult> MakeSearchableAsync(string source, string target, OcrOptions o, CancellationToken ct)
        {
            bool targetCreated = false, done = false;
            try
            {
                return await WithPreparedSourceAsync(source, o, recognizeKept: false, PdfToolProtocol.MaxOcrPages, ct, async (work, data, prep) =>
                {
                    PdfInspection check = prep.Check;
                    if (prep.Rendered.Count == 0)
                    {
                        string text = Join(prep.Pages.Select(p => p.Text));
                        // ohne Rechteschutz (bzw. signiert, E-Rechnung): Byte für Byte, ohne den Inhalt zu lesen
                        if (prep.Keep || !check.RightsProtected)
                        {
                            await WriteTargetAsync(target, s => s.WriteAsync(data, ct).AsTask(), () => targetCreated = true).ConfigureAwait(false);
                            done = true;
                            return new OcrResult(text, false, [], [], false, prep.Keep && !check.TextOnEveryPage);
                        }
                        // Text überall, aber Rechteschutz: neu geschrieben (ohne Textebene), damit der Schutz wegfällt
                        await GraftAsync(work, Enumerable.Repeat(new PdfToolProtocol.GraftPage(0, false), prep.Pages.Count).ToList(), ct).ConfigureAwait(false);
                        await CopyTargetAsync(work, target, () => targetCreated = true, ct).ConfigureAwait(false);
                        done = true;
                        return new OcrResult(text, false, [], [], true, false);
                    }
                    Recognition recognition = await RecognizeAsync(work, prep.Pages, prep.Rendered, o, ct).ConfigureAwait(false);
                    await GraftAsync(work, Enumerable.Range(0, prep.Pages.Count)
                        .Select(k => new PdfToolProtocol.GraftPage(recognition.Rotation[k], prep.Pages[k].Dpi > 0)).ToList(), ct).ConfigureAwait(false);
                    await CopyTargetAsync(work, target, () => targetCreated = true, ct).ConfigureAwait(false);
                    done = true;
                    return new OcrResult(Join(recognition.Texts), true, recognition.Rotated, recognition.Blank, check.RightsProtected, false);
                }).ConfigureAwait(false);
            }
            finally
            {
                if (!done && targetCreated) DeleteTarget(target);
            }
        }

        /// <summary>
        /// Der Text jeder Seite, ohne etwas zu schreiben: derselbe Weg bis zur Erkennung wie <see cref="MakeSearchableAsync"/>
        /// (<see cref="WithPreparedSourceAsync"/>), aber ohne Zusammensetzen und ohne Ziel – darum auch für signierte PDFs und E-Rechnungen (F14).
        /// Mehr als <see cref="IndexLimits.MaxPages"/> Seiten (so viele behält der Index): <see cref="OcrException"/>, es wird nichts erkannt.
        /// </summary>
        public Task<IReadOnlyList<string>> RecognizePagesAsync(string source, OcrOptions o, CancellationToken ct)
            => WithPreparedSourceAsync<IReadOnlyList<string>>(source, o, recognizeKept: true, IndexLimits.MaxPages, ct, async (work, _, prep) =>
            {
                string[] texts = prep.Pages.Select(p => p.Text).ToArray();
                if (prep.Rendered.Count > 0)
                    texts = (await RecognizeAsync(work, prep.Pages, prep.Rendered, o, ct).ConfigureAwait(false)).Texts;
                // wie der Text von MakeSearchable: je Seite begrenzt, insgesamt höchstens MaxAllText Zeichen
                return Join(texts).Split('\f');
            });

        /// <summary>Die Vorbereitung einer PDF zur Erkennung: Prüfung, Seiten (Text, Größe, Bilder) und welche Seiten erkannt werden.</summary>
        sealed record Prepared(PdfInspection Check, IReadOnlyList<PdfToolProtocol.PreparedPage> Pages, List<int> Rendered, bool Keep);

        /// <summary>Das Ergebnis der Erkennung: Text je Seite, Drehung je Seite (Grad), gedrehte und leere Seiten (ab 1).</summary>
        sealed record Recognition(string[] Texts, int[] Rotation, List<int> Rotated, List<int> Blank);

        /// <summary>
        /// Der gemeinsame Weg von <see cref="MakeSearchableAsync"/> und <see cref="RecognizePagesAsync"/> (F34): Optionen prüfen, Quelle über
        /// das Dateisystem lesen, in einen Arbeitsordner legen, prüfen, Seitenbilder erzeugen – dann <paramref name="body"/>; der Arbeitsordner
        /// wird immer gelöscht. <paramref name="recognizeKept"/>: auch signierte PDFs und E-Rechnungen erkennen (nur sinnvoll, wenn nichts
        /// geschrieben wird). Fehlende, nicht startbare oder unvollständige Werkzeuge: <see cref="PdfToolsUnavailableException"/>, nie
        /// <see cref="OcrException"/> (kein Fehlversuch der Datei).
        /// </summary>
        async Task<T> WithPreparedSourceAsync<T>(string source, OcrOptions o, bool recognizeKept, int maxPages, CancellationToken ct,
            Func<string, ReadOnlyMemory<byte>, Prepared, Task<T>> body)
        {
            Validate(o);
            ct.ThrowIfCancellationRequested();
            if (ProgramMissing() is { } noProgram) throw new PdfToolsUnavailableException(program, noProgram);
            ReadOnlyMemory<byte> data = await ReadSourceAsync(source, ct).ConfigureAwait(false);
            string work = CreateWorkDir();
            try
            {
                await WriteWorkFileAsync(Path.Combine(work, PdfToolProtocol.SourceName), data, ct).ConfigureAwait(false);
                // dieselbe Prüfung wie im Eingang: Seitenzahl, Signatur, E-Rechnung, Rechteschutz, Text auf jeder Seite
                PdfInspection check = await InspectForOcrAsync(data, maxPages, ct).ConfigureAwait(false);
                // signiert oder E-Rechnung: nie neu geschrieben, keine Erkennung (Konzept 5.4); nur der vorhandene Text wird gelesen
                bool keep = check.Signed || check.EInvoiceXml != null;
                PdfToolProtocol.PageImages images = (keep && !recognizeKept) || (check.TextOnEveryPage && o.SkipIfText) ? PdfToolProtocol.PageImages.None
                    : o.SkipIfText ? PdfToolProtocol.PageImages.WithoutText : PdfToolProtocol.PageImages.All;
                // Tesseract fehlt, Sprachdaten der eingestellten Sprachen fehlen, Pfad nicht darstellbar: wie Unavailable()
                if (images != PdfToolProtocol.PageImages.None
                    && (TesseractMissing(o.Languages.Split('+').Concat(o.AutoRotate ? new[] { @"osd" } : Array.Empty<string>())) ?? TessdataProblem(work))
                    is { } noTesseract)
                    throw new PdfToolsUnavailableException(ToolPaths.TesseractExeIn(TesseractDir), noTesseract);
                IReadOnlyList<PdfToolProtocol.PreparedPage> pages = await PrepareAsync(work, check.Pages, o.Dpi, images, ct).ConfigureAwait(false);
                List<int> rendered = Enumerable.Range(0, pages.Count).Where(k => pages[k].Dpi > 0).ToList();
                return await body(work, data, new Prepared(check, pages, rendered, keep)).ConfigureAwait(false);
            }
            finally
            {
                await DeleteWorkDirAsync(work).ConfigureAwait(false);
            }
        }

        static void Validate(OcrOptions o)
        {
            ArgumentNullException.ThrowIfNull(o);
            if (o.Languages == null || o.Languages.Length > 200 || !LanguagePattern.IsMatch(o.Languages))
                throw new ArgumentException(@"Languages", nameof(o));
            ArgumentOutOfRangeException.ThrowIfLessThan(o.Dpi, OcrOptions.MinDpi);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(o.Dpi, OcrOptions.MaxDpi);
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(o.PageTimeout, TimeSpan.Zero);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(o.PageTimeout, TimeSpan.FromDays(1));
        }

        /// <summary>
        /// Erkennt die gerenderten Seiten: bei <see cref="OcrOptions.AutoRotate"/> zuerst die Lage jeder Seite (Tesseract OSD), gedrehte Seiten
        /// rendert der Hilfsprozess gedreht neu; dann je Seite die Erkennung (Text je Seite). Zusammengesetzt wird hier nicht (das tut nur
        /// <see cref="MakeSearchableAsync"/>).
        /// </summary>
        async Task<Recognition> RecognizeAsync(string work, IReadOnlyList<PdfToolProtocol.PreparedPage> pages, List<int> rendered, OcrOptions o,
            CancellationToken ct)
        {
            var tesseract = new TesseractRunner(launcher, TesseractDir, work) { Started = Started };
            string[] texts = pages.Select(p => p.Text).ToArray();
            bool[] bright = pages.Select(p => p.Bright).ToArray();
            int[] rotation = new int[pages.Count];
            var rotated = new List<int>();
            if (o.AutoRotate)
            {
                var turns = new List<PdfToolProtocol.PageTurn>();
                foreach (int k in rendered)
                {
                    // Tesseract bekommt nur Namen im Arbeitsordner (sein Arbeitsverzeichnis), gelesen wird über den vollständigen Pfad
                    string image = PdfToolProtocol.PageImageName(k), outputBase = PdfToolProtocol.PageBase(k);
                    TesseractRunner.Outcome osd = await TesseractAsync(tesseract, tesseract.OrientationArguments(image, outputBase), k, o.PageTimeout, ct)
                        .ConfigureAwait(false);
                    // kein Ergebnis (zu wenig Schrift, z. B. leere Seite): die Seite bleibt, wie sie ist
                    if (osd.ExitCode != 0) continue;
                    int turn = TesseractRunner.Rotation(ReadSmallText(Path.Combine(work, outputBase + @".osd"), MaxOsdBytes) ?? "");
                    if (turn != 0) turns.Add(new PdfToolProtocol.PageTurn(k, turn, pages[k].Dpi));
                }
                if (turns.Count > 0)
                {
                    IReadOnlyList<PdfToolProtocol.RenderedPage> again = await RenderAsync(work, turns, ct).ConfigureAwait(false);
                    for (int t = 0; t < turns.Count; t++)
                    {
                        rotation[turns[t].Page] = turns[t].Rotation;
                        bright[turns[t].Page] = again[t].Bright;
                        rotated.Add(turns[t].Page + 1);
                    }
                }
            }
            var blank = new List<int>();
            foreach (int k in rendered)
            {
                string image = PdfToolProtocol.PageImageName(k), outputBase = PdfToolProtocol.PageBase(k);
                TesseractRunner.Outcome recognized = await TesseractAsync(tesseract,
                    tesseract.RecognitionArguments(image, outputBase, o.Languages, pages[k].Dpi), k, o.PageTimeout, ct).ConfigureAwait(false);
                if (recognized.ExitCode != 0)
                    throw new OcrException(OcrAborted(L.F("Tesseract hat Seite {0} nicht erkannt (Fehlercode {1})", k + 1, recognized.ExitCode)));
                string written = Path.Combine(work, outputBase);
                string? text = File.Exists(written + @".pdf") ? ReadSmallText(written + @".txt", MaxTextBytes) : null;
                if (text == null) throw new OcrException(OcrAborted(L.F("Tesseract hat für Seite {0} kein Ergebnis geschrieben", k + 1)));
                texts[k] = PageText(text);
                if (bright[k] && !texts[k].Any(char.IsLetterOrDigit)) blank.Add(k + 1);
            }
            return new Recognition(texts, rotation, rotated, blank);
        }

        /// <summary>
        /// Ein Lauf von Tesseract für Seite <paramref name="page"/> (ab 0); Speicher- oder Zeitgrenze → <see cref="OcrException"/>. Startet
        /// Tesseract gar nicht (gesperrt, beschädigt): <see cref="PdfToolsUnavailableException"/> – die Datei ist nicht schuld.
        /// </summary>
        static async Task<TesseractRunner.Outcome> TesseractAsync(TesseractRunner tesseract, IReadOnlyList<string> arguments, int page, TimeSpan timeLimit,
            CancellationToken ct)
        {
            TesseractRunner.Outcome r;
            try
            {
                r = await tesseract.RunAsync(arguments, timeLimit, ct).ConfigureAwait(false);   // wirft nur beim Start
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw new PdfToolsUnavailableException(tesseract.Program,
                    L.F("Das Programm zur Texterkennung (Tesseract) lässt sich nicht starten: {0}", e.Message));
            }
            if (r.MemoryLimitHit)
                throw new OcrException(OcrAborted(L.F("Tesseract braucht für Seite {0} zu viel Speicher (über {1})", page + 1,
                    Format.Size(TesseractRunner.MemoryLimit, CultureInfo.CurrentCulture))));
            if (r.TimedOut && r.ExitCode != 0)
                throw new OcrException(OcrAborted(L.F("Tesseract braucht für Seite {0} zu lange (über {1} s)", page + 1, Seconds(timeLimit))));
            return r;
        }

        static string OcrAborted(string reason) => L.F("Texterkennung abgebrochen: {0}", reason);

        /// <summary>Die Prüfung im Hilfsprozess; nur eine angenommene PDF wird weiterverarbeitet.</summary>
        async Task<PdfInspection> InspectForOcrAsync(ReadOnlyMemory<byte> data, int maxPages, CancellationToken ct)
        {
            PdfInspection check = await OcrHelperAsync(PdfToolProtocol.InspectRequest(data, maxPages), PdfToolProtocol.MaxAnswerBytes, null,
                InspectTimeLimit, PdfToolProtocol.ReadInspectAnswer, ct).ConfigureAwait(false);
            if (check.Reason == PdfReason.CheckFailed && check.Message == nameof(OutOfMemoryException))
                throw new OcrException(OcrAborted(HelperReason(new Run(null, true, false, InspectTimeLimit))));
            if (check.Reason != PdfReason.None)
                throw new OcrException(L.F("Texterkennung nicht möglich: {0}", check.ToCheck(maxPages).Detail));
            return check;
        }

        /// <summary>Text, Größe und Seitenbilder im Arbeitsordner (Hilfsprozess); jede Seite ist genau dann gerendert, wenn verlangt.</summary>
        Task<IReadOnlyList<PdfToolProtocol.PreparedPage>> PrepareAsync(string work, int pages, int dpi, PdfToolProtocol.PageImages images, CancellationToken ct)
            => OcrHelperAsync(PdfToolProtocol.PrepareRequest(dpi, images), PdfToolProtocol.MaxPrepareAnswerBytes(pages), work, StepTime(pages, 10), data =>
            {
                IReadOnlyList<PdfToolProtocol.PreparedPage> list = PdfToolProtocol.ReadPrepareAnswer(data, pages);
                foreach (PdfToolProtocol.PreparedPage p in list)
                {
                    bool wanted = images == PdfToolProtocol.PageImages.All || (images == PdfToolProtocol.PageImages.WithoutText && !p.HasText);
                    if (wanted != (p.Dpi > 0)) throw new InvalidDataException();
                }
                return list;
            }, ct);

        Task<IReadOnlyList<PdfToolProtocol.RenderedPage>> RenderAsync(string work, IReadOnlyList<PdfToolProtocol.PageTurn> turns, CancellationToken ct)
            => OcrHelperAsync(PdfToolProtocol.RenderRequest(turns), PdfToolProtocol.MaxSmallAnswerBytes(turns.Count), work, StepTime(turns.Count, 10), data =>
            {
                IReadOnlyList<PdfToolProtocol.RenderedPage> list = PdfToolProtocol.ReadRenderAnswer(data, turns.Count);
                for (int t = 0; t < turns.Count; t++) if (list[t].Dpi != turns[t].Dpi) throw new InvalidDataException();
                return list;
            }, ct);

        /// <summary>Setzt die Ziel-PDF im Arbeitsordner zusammen; der Hilfsprozess öffnet sie danach erneut, die Seitenzahl muss stimmen.</summary>
        async Task GraftAsync(string work, IReadOnlyList<PdfToolProtocol.GraftPage> pages, CancellationToken ct)
        {
            int count = await OcrHelperAsync(PdfToolProtocol.GraftRequest(pages), PdfToolProtocol.MaxSmallAnswerBytes(0), work, StepTime(pages.Count, 5),
                PdfToolProtocol.ReadGraftAnswer, ct).ConfigureAwait(false);
            if (count != pages.Count || !File.Exists(Path.Combine(work, PdfToolProtocol.TargetName)))
                throw new OcrException(OcrAborted(L.F("die neue PDF hat {0} statt {1} Seiten", count, pages.Count)));
        }

        /// <summary>Zeitgrenze eines Schritts im Hilfsprozess: 30 s und <paramref name="secondsPerPage"/> je Seite.</summary>
        static TimeSpan StepTime(int pages, int secondsPerPage) => TimeSpan.FromSeconds(30 + (double)secondsPerPage * pages);

        Task<T> OcrHelperAsync<T>(IReadOnlyList<ReadOnlyMemory<byte>> request, int maxAnswer, string? workDir, TimeSpan timeLimit, Func<byte[], T> read,
            CancellationToken ct)
            => HelperAsync(request, maxAnswer, workDir, timeLimit, read, program, message => new OcrException(message), OcrAborted, ct);

        /// <summary>
        /// Ein Auftrag an den Hilfsprozess (Arbeitsverzeichnis <paramref name="workDir"/>, falls er dort arbeitet) und seine ausgewertete
        /// Antwort (<paramref name="read"/>). Lässt er sich nicht starten oder fehlt ihm etwas: <see cref="PdfToolsUnavailableException"/>
        /// (Pfad <paramref name="subject"/>) – das liegt nicht an der Datei. Scheitert er oder antwortet er nicht gültig (Absturz, Speicher- oder
        /// Zeitgrenze): <paramref name="fail"/> mit der Meldung.
        /// </summary>
        async Task<T> HelperAsync<T>(IReadOnlyList<ReadOnlyMemory<byte>> request, int maxAnswer, string? workDir, TimeSpan timeLimit, Func<byte[], T> read,
            string subject, Func<string, Exception> fail, Func<string, string> aborted, CancellationToken ct)
        {
            Run run = await RunAsync(request, maxAnswer, workDir, timeLimit, ct,
                e => new PdfToolsUnavailableException(subject, L.F("Das PDF-Hilfsprogramm ({0}) lässt sich nicht starten: {1}", ProgramName, e.Message)))
                .ConfigureAwait(false);
            if (run.Answer != null)
            {
                try
                {
                    return read(run.Answer);
                }
                catch (PdfToolUnavailableException e)
                {
                    throw new PdfToolsUnavailableException(subject,
                        L.F("Das PDF-Hilfsprogramm ({0}) ist unvollständig: {1} fehlt.", ProgramName, PdfInspection.Shown(e.Message)));
                }
                catch (PdfToolFailedException e) when (e.Message == nameof(OutOfMemoryException))
                {
                    run = run with { MemoryLimitHit = true };   // der GC meldet es, bevor die Speichergrenze den Prozess beendet
                }
                catch (PdfToolFailedException e)
                {
                    throw fail(aborted(L.F("das PDF-Hilfsprogramm meldet einen Fehler ({0})", PdfInspection.Shown(e.Message))));
                }
                catch (InvalidDataException) { }   // unvollständig: Absturz, Grenze oder unpassende Antwort
            }
            throw fail(aborted(HelperReason(run)));
        }

        string HelperReason(Run run)
        {
            if (run.MemoryLimitHit)
                return L.F("das PDF-Hilfsprogramm braucht zu viel Speicher (über {0})", Format.Size(MemoryLimit, CultureInfo.CurrentCulture));
            if (run.TimedOut) return L.F("das PDF-Hilfsprogramm braucht zu lange (über {0} s)", Seconds(run.TimeLimit));
            Trace.TraceWarning(@"IsolatedPdfTools: Hilfsprozess ohne gültige Antwort beendet");
            return L.T("das PDF-Hilfsprogramm hat keine gültige Antwort gegeben");
        }

        /// <summary>Text der Seiten, durch <c>\f</c> getrennt (höchstens <see cref="PdfToolProtocol.MaxAllText"/> Zeichen).</summary>
        static string Join(IEnumerable<string> pages)
        {
            var sb = new StringBuilder();
            bool first = true;
            foreach (string page in pages)
            {
                if (!first) sb.Append('\f');
                first = false;
                sb.Append(page.Replace('\f', '\n'));
                if (sb.Length >= PdfToolProtocol.MaxAllText) break;
            }
            int n = Math.Min(sb.Length, PdfToolProtocol.MaxAllText);
            if (n < sb.Length && n > 0 && char.IsHighSurrogate(sb[n - 1])) n--;
            return sb.ToString(0, n);
        }

        /// <summary>Text einer Seite aus Tesseract: ohne den Seitenwechsel und die Leerzeilen am Ende, höchstens <see cref="PdfToolProtocol.MaxPageText"/> Zeichen.</summary>
        static string PageText(string text)
        {
            string t = text.Replace("\r\n", "\n").TrimEnd('\f', '\n', '\r', ' ', '\t');
            if (t.Length <= PdfToolProtocol.MaxPageText) return t;
            int n = PdfToolProtocol.MaxPageText;
            if (char.IsHighSurrogate(t[n - 1])) n--;
            return t[..n];
        }

        /// <summary>Eine kleine Textdatei von Tesseract aus dem Arbeitsordner (höchstens <paramref name="maxBytes"/>, UTF-8); fehlt sie: null.</summary>
        internal static string? ReadSmallText(string path, int maxBytes)
        {
            try
            {
                using FileStream file = OpenWorkFile(path);
                var buffer = new byte[(int)Math.Min(file.Length, maxBytes)];
                int n = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                return Encoding.UTF8.GetString(buffer, 0, n);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>
        /// Öffnet eine Datei, die ein Hilfsprozess in seinen Arbeitsordner geschrieben hat, zum Lesen – nie eine Verknüpfung (Minor 11): Wo ein
        /// Prozess niedriger Integritätsstufe symbolische Verknüpfungen anlegen darf (Entwicklermodus), brächte ein übernommener Hilfsprozess
        /// ai.TRI sonst dazu, eine Datei des Nutzers in den Transfer oder in den Text für die KI zu kopieren. Geprüft wird vor und nach dem
        /// Öffnen (die Datei selbst und ihr Ordner); ist es eine Verknüpfung: <see cref="IOException"/>, nichts gelesen.
        /// </summary>
        internal static FileStream OpenWorkFile(string path)
        {
            RejectLink(path);
            var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                RejectLink(path);
                return file;
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }

        /// <summary>Ist die Datei oder ihr Ordner eine Verknüpfung (Reparse-Punkt): <see cref="IOException"/>.</summary>
        static void RejectLink(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0
                || (Path.GetDirectoryName(path) is { Length: > 0 } dir && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0))
                throw new IOException(L.F("Im Arbeitsordner liegt eine Verknüpfung statt einer Datei – nicht gelesen: {0}", Path.GetFileName(path)));
        }

        // ---------- Dateien: Quelle, Arbeitsordner, Ziel ----------

        /// <summary>Liest die Quelle über das Dateisystem von ai.TRI (höchstens <see cref="PdfToolProtocol.MaxPdfBytes"/>).</summary>
        async Task<ReadOnlyMemory<byte>> ReadSourceAsync(string source, CancellationToken ct)
        {
            FileEntry? entry = fs.Stat(source);
            if (entry == null || entry.IsDir) throw new FsException(FsError.NotFound, source, L.T("Nicht (mehr) vorhanden"));
            long limit = PdfToolProtocol.MaxPdfBytes;
            if (entry.Size > limit) throw new OcrException(L.F("Texterkennung nicht möglich: {0}", SizeOver(entry.Size, limit)));
            ReadOnlyMemory<byte>? data = await ReadAsync(source, entry.Size, limit, ct).ConfigureAwait(false);
            return data ?? throw new OcrException(L.F("Texterkennung nicht möglich: {0}", SizeOver(limit + 1, limit)));
        }

        /// <summary>
        /// Ein neuer, leerer Arbeitsordner vom Launcher (dort dürfen die abgeschotteten Hilfsprozesse schreiben); scheitert das:
        /// <see cref="PdfToolsUnavailableException"/> mit derselben Meldung wie <see cref="Unavailable"/> – die Datei ist nicht schuld.
        /// </summary>
        string CreateWorkDir()
        {
            try { return launcher.CreateWorkDir(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new PdfToolsUnavailableException(program, L.F("Die Texterkennung kann keinen Arbeitsordner anlegen: {0}", e.Message));
            }
        }

        static async Task WriteWorkFileAsync(string path, ReadOnlyMemory<byte> data, CancellationToken ct)
        {
            try
            {
                using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await file.WriteAsync(data, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new FsException(FsError.Other, path, e.Message);
            }
        }

        /// <summary>
        /// Kopiert die Ziel-PDF aus dem Arbeitsordner über das Dateisystem von ai.TRI nach <paramref name="target"/> – nie über eine Verknüpfung
        /// (<see cref="OpenWorkFile"/>).
        /// </summary>
        async Task CopyTargetAsync(string work, string target, Action created, CancellationToken ct)
        {
            string path = Path.Combine(work, PdfToolProtocol.TargetName);
            FileStream input;
            try { input = OpenWorkFile(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new FsException(FsError.Other, path, e.Message); }
            using (input) await WriteTargetAsync(target, s => input.CopyToAsync(s, ct), created).ConfigureAwait(false);
        }

        /// <summary>Legt <paramref name="target"/> neu an (nie überschreiben), schreibt und bringt es auf den Datenträger.</summary>
        async Task WriteTargetAsync(string target, Func<Stream, Task> write, Action created)
        {
            Stream output = fs.Create(target, overwrite: false);
            created();
            try
            {
                using (output)
                {
                    await write(output).ConfigureAwait(false);
                    if (output is FileStream file) file.Flush(true);
                    else output.Flush();
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && e is not FsException)
            {
                throw new FsException(FsError.Other, target, e.Message);
            }
        }

        void DeleteTarget(string target)
        {
            try { fs.DeleteFile(target); }
            catch (Exception e) when (e is FsException or IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning(@"IsolatedPdfTools: unvollständiges Ziel nicht gelöscht: " + e.GetType().Name);
            }
        }

        /// <summary>
        /// Löscht den Arbeitsordner mit allem, was die Hilfsprozesse darin hinterlassen haben (<see cref="WorkDirs.Delete"/>; Tesseract oder
        /// der Hilfsprozess kann eine Datei noch kurz offen halten: einige Versuche). Bleibt er liegen, räumt ihn ein späteres
        /// <see cref="IProcessLauncher.CreateWorkDir"/> nach einem Tag auf.
        /// </summary>
        static async Task DeleteWorkDirAsync(string dir)
        {
            for (int attempt = 1; !WorkDirs.Delete(dir); attempt++)
            {
                if (attempt >= 5)
                {
                    Trace.TraceWarning(@"IsolatedPdfTools: Arbeitsordner nicht gelöscht");
                    return;
                }
                await Task.Delay(100 * attempt, CancellationToken.None).ConfigureAwait(false);
            }
        }

        // ---------- Seitenbilder für die KI ----------

        public async Task<IReadOnlyList<byte[]>> RenderPagesPngAsync(string path, int maxPages, int dpi, int maxSide, CancellationToken ct)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxPages, 1);
            ArgumentOutOfRangeException.ThrowIfLessThan(dpi, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(dpi, PdfToolProtocol.MaxDpi);
            ArgumentOutOfRangeException.ThrowIfLessThan(maxSide, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(maxSide, PdfToolProtocol.MaxImageSide);
            int pages = Math.Min(maxPages, PdfToolProtocol.MaxImagePages);
            ct.ThrowIfCancellationRequested();
            FileEntry? entry = fs.Stat(path);
            if (entry == null || entry.IsDir) throw new FsException(FsError.NotFound, path, L.T("Nicht (mehr) vorhanden"));
            long limit = PdfToolProtocol.MaxPdfBytes;
            if (entry.Size > limit) throw new FsException(FsError.Other, path, SizeOver(entry.Size, limit));
            ReadOnlyMemory<byte> pdf = await ReadAsync(path, entry.Size, limit, ct).ConfigureAwait(false)
                ?? throw new FsException(FsError.Other, path, SizeOver(limit + 1, limit));
            return await HelperAsync(PdfToolProtocol.ImagesRequest(pdf, pages, dpi, maxSide), PdfToolProtocol.MaxImagesAnswerBytes(pages), null, StepTime(pages, 10),
                data => PdfToolProtocol.ReadImagesAnswer(data, pages), path, message => new FsException(FsError.Other, path, message),
                reason => L.F("Seitenbilder abgebrochen: {0}", reason), ct).ConfigureAwait(false);
        }

        // ---------- Lesen ----------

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

        /// <summary>Ein Lauf des Hilfsprozesses: seine Ausgabe (null = länger als erlaubt) und warum er ggf. beendet wurde.</summary>
        sealed record Run(byte[]? Answer, bool MemoryLimitHit, bool TimedOut, TimeSpan TimeLimit);

        /// <summary>
        /// Startet den Hilfsprozess abgeschottet (Arbeitsverzeichnis <paramref name="workDir"/>, wenn er dort arbeitet), schickt den Auftrag
        /// und liest die Antwort. Nach <paramref name="timeLimit"/> ab dem Start beendet ihn der Launcher; ein Abbruch über
        /// <paramref name="ct"/> beendet ihn sofort (dann <see cref="OperationCanceledException"/>). Kehrt erst zurück, wenn er beendet ist.
        /// Lässt er sich nicht starten (auch nicht abgeschottet – nie ohne): die Ausnahme aus <paramref name="startFailed"/>.
        /// </summary>
        async Task<Run> RunAsync(IReadOnlyList<ReadOnlyMemory<byte>> request, int maxAnswer, string? workDir, TimeSpan timeLimit, CancellationToken ct,
            Func<Exception, Exception> startFailed)
        {
            ct.ThrowIfCancellationRequested();
            ILimitedProcess process;
            try
            {
                process = launcher.Start(program, [], new ProcessLimits(MemoryLimit, timeLimit, Sandboxed: true, WorkDir: workDir, LowPriority: true));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw startFailed(e);
            }
            using (process)
            {
                Started?.Invoke(process.Id);
                byte[]? answer;
                // ein Abbruch beendet den Prozess (die Zeitgrenze beendet ihn der Launcher); damit enden auch Ein- und Ausgabe
                using (ct.Register(process.Kill))
                {
                    answer = await ExchangeAsync(process, request, maxAnswer).ConfigureAwait(false);
                    if (answer == null) process.Kill();   // mehr als eine gültige Antwort: nicht weiter zuhören
                    try { await process.WaitForExitAsync(ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }   // schon beendet (Kill oben)
                }
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);   // kein Prozess bleibt übrig
                ct.ThrowIfCancellationRequested();
                return new Run(answer, process.MemoryLimitHit, process.TimeLimitHit, timeLimit);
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
