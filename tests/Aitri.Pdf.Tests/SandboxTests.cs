using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Platform.Windows;
using Xunit;

namespace Aitri.Pdf.Tests
{
    /// <summary>
    /// Abgeschottete Hilfsprozesse der PDF-Arbeit (Task 6a): Tesseract und aitri-pdftool laufen mit niedriger Integritätsstufe und schreiben
    /// nur im Arbeitsordner; Tesseract bekommt nur Pfade relativ zum Arbeitsordner (Ruling R19). Echtes Tesseract aus <c>AITRI_TESSERACT_DIR</c>
    /// (nur gelesen, für die Pfadfälle kopiert), daher dieselbe Sammlung wie die übrigen Texterkennungs-Tests.
    /// </summary>
    [Collection("ToolPathsEnvironment")]
    [SupportedOSPlatform("windows")]
    public sealed class SandboxTests : IDisposable
    {
        const string NotAnsi = "Die Texterkennung kann den Programmordner nicht lesen: Der Pfad enthält Zeichen, die Tesseract nicht verarbeitet. "
            + "Bitte ai.TRI in einen Ordner mit einfachem Namen verschieben.";

        readonly string _dir = Path.Combine(Path.GetTempPath(), "aitri-sandboxtest-" + Guid.NewGuid().ToString("N"));
        readonly string _work;

        public SandboxTests()
        {
            _work = Path.Combine(_dir, "temp");
            Directory.CreateDirectory(_work);
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        static CancellationToken Ct => TestContext.Current.CancellationToken;

        static string TesseractDir => ToolPaths.TesseractDir(AppContext.BaseDirectory);

        static string HelperProgram => IsolatedPdfTools.ProgramIn(AppContext.BaseDirectory);

        static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

        /// <summary>
        /// Tesseract schreibt abgeschottet nur in seinen Arbeitsordner: mit relativem Namen entsteht das Ergebnis dort, mit einem Pfad
        /// außerhalb gar nichts. Gegenprobe: ohne Abschottung schreibt derselbe Aufruf außerhalb.
        /// </summary>
        [Fact]
        public async Task Tesseract_Sandboxed_WritesOnlyInWorkDir()
        {
            var launcher = new RecordingLauncher(new WinProcessLauncher(_work));
            string work = launcher.CreateWorkDir();
            try
            {
                File.WriteAllBytes(Path.Combine(work, "seite.jpg"), TestPdfs.DrawOcrScan(new TestPdfs.ScanSpec()).Image);
                string outside = Path.Combine(_dir, "draussen");
                var tesseract = new TesseractRunner(launcher, TesseractDir, work);

                TesseractRunner.Outcome inside = await tesseract.RunAsync(tesseract.RecognitionArguments("seite.jpg", "drinnen", "eng", TestPdfs.OcrDpi), Limit, Ct);
                await tesseract.RunAsync(tesseract.RecognitionArguments("seite.jpg", outside, "eng", TestPdfs.OcrDpi), Limit, Ct);

                Assert.Equal(0, inside.ExitCode);
                Assert.Contains("Rechnungsnummer", File.ReadAllText(Path.Combine(work, "drinnen.txt")));
                Assert.True(File.Exists(Path.Combine(work, "drinnen.pdf")));
                Assert.False(File.Exists(outside + ".txt"));
                Assert.False(File.Exists(outside + ".pdf"));
                Assert.All(launcher.Starts, s => Assert.Equal(new ProcessLimits(TesseractRunner.MemoryLimit, Limit, Sandboxed: true, WorkDir: work, LowPriority: true), s.Limits));

                var open = new RecordingLauncher(new WinProcessLauncher(_work), limits: (_, l) => l with { Sandboxed = false });
                var unsandboxed = new TesseractRunner(open, TesseractDir, work);
                await unsandboxed.RunAsync(unsandboxed.RecognitionArguments("seite.jpg", outside, "eng", TestPdfs.OcrDpi), Limit, Ct);
                Assert.True(File.Exists(outside + ".txt"), "Gegenprobe ohne Abschottung");
            }
            finally
            {
                WorkDirs.Delete(work);
            }
        }

        /// <summary>
        /// Die Prüfung im abgeschotteten Hilfsprozess kommt zu denselben Ergebnissen wie ohne Abschottung (sie braucht keinen Zugriff auf
        /// Dateien: die PDF kommt als Bytes). Die abgeschotteten Läufe waren es wirklich.
        /// </summary>
        [Fact]
        public async Task PdfTool_Sandboxed_SameVerdicts()
        {
            var sandboxed = new RecordingLauncher(new WinProcessLauncher(_work));
            var open = new RecordingLauncher(new WinProcessLauncher(_work), limits: (_, l) => l with { Sandboxed = false });
            string[] names = ["scan", "text", "gemischt", "kennwort", "rechteschutz", "javascript", "facturx", "exe", "signiert", "abgeschnitten",
                "zu-viele-seiten"];

            foreach (string name in names)
            {
                (Func<byte[]> build, int maxPages) = TestPdfs.Cases[name];
                string path = Path.Combine(_dir, name + ".pdf");
                File.WriteAllBytes(path, build());
                PdfCheck a = await new IsolatedPdfTools(sandboxed, new WinFileSystem(), HelperProgram, "").InspectAsync(path, 100L << 20, maxPages, Ct);
                PdfCheck b = await new IsolatedPdfTools(open, new WinFileSystem(), HelperProgram, "").InspectAsync(path, 100L << 20, maxPages, Ct);
                Assert.True(a == b, $"{name}: {a} | {b}");
            }

            Assert.Equal(names.Length, sandboxed.Starts.Count);
            Assert.All(sandboxed.Starts, s => Assert.True(s.Limits.Sandboxed));
            Assert.All(open.Starts, s => Assert.False(s.Limits.Sandboxed));
        }

        /// <summary>
        /// Ruling R19: Tesseract verarbeitet nur Pfade in der ANSI-Codepage. Liegen Arbeitswurzel und Programmordner unter einem gemeinsamen
        /// Ordner mit „Ł“, fällt dieser Teil im relativen Pfad weg – die Erkennung geht. Bleibt das Zeichen im Pfad zu den Sprachdaten
        /// (Arbeitswurzel woanders), meldet <see cref="IPdfTools.Unavailable"/> das, ohne etwas zu starten, und die Texterkennung versucht es
        /// gar nicht. Gegenprobe: dieselbe Lage ohne relative Pfade (vollständiger Pfad zu den Sprachdaten) lässt Tesseract scheitern.
        /// </summary>
        [Fact]
        public async Task Tesseract_NonAnsiFolders_RelativeTessdata_OrUnavailable()
        {
            if (NonAnsiChar() is not { } c)
            {
                Assert.Skip("Die Codepage des Systems ist UTF-8: jedes Zeichen ist darstellbar, der Fall entsteht nicht");
                return;
            }
            string common = Path.Combine(_dir, c + "odz-ordner");
            string tess = CopyTesseract(Path.Combine(common, "programm", "tesseract"));
            string nearRoot = Path.Combine(common, "temp"), farRoot = Path.Combine(_dir, "anderswo");
            Directory.CreateDirectory(nearRoot);
            Directory.CreateDirectory(farRoot);
            string source = Path.Combine(common, "scan.pdf");
            File.WriteAllBytes(source, TestPdfs.OcrScan(new TestPdfs.ScanSpec(ContentRotation: 90)));

            // gemeinsamer Teil mit „Ł“: relativ ohne das Zeichen, Erkennung mit Lage und Text geht
            var near = new RecordingLauncher(new WinProcessLauncher(nearRoot));
            var tools = new IsolatedPdfTools(near, new WinFileSystem(), HelperProgram, tess);
            Assert.Null(tools.Unavailable());
            OcrResult r = await tools.MakeSearchableAsync(source, Path.Combine(common, "ziel.pdf"), OcrOptions.Default with { Dpi = TestPdfs.OcrDpi }, Ct);
            Assert.True(r.OcrDone);
            Assert.Equal(new[] { 1 }, r.RotatedPages);
            Assert.Contains("Rechnungsnummer 4711", r.Text);
            List<RecordingLauncher.Start> runs = near.Starts.Where(s => s.Program == ToolPaths.TesseractExeIn(tess)).ToList();
            Assert.Equal(2, runs.Count);
            foreach (RecordingLauncher.Start s in runs)
            {
                Assert.Equal(Path.Combine("..", "..", "programm", "tesseract", "tessdata"), s.Arguments[s.Arguments.ToList().IndexOf("--tessdata-dir") + 1]);
                Assert.DoesNotContain(s.Arguments, a => a.Contains(c));
            }
            Assert.Empty(Directory.EnumerateFileSystemEntries(nearRoot));

            // das Zeichen bleibt im relativen Pfad: Meldung, kein Start, kein Arbeitsordner bleibt zurück
            var far = new RecordingLauncher(new WinProcessLauncher(farRoot));
            var farTools = new IsolatedPdfTools(far, new WinFileSystem(), HelperProgram, tess);
            Assert.Equal(NotAnsi, farTools.Unavailable());
            Assert.Empty(far.Starts);
            Assert.Empty(Directory.EnumerateFileSystemEntries(farRoot));
            var e = await Assert.ThrowsAsync<PdfToolsUnavailableException>(() => farTools.MakeSearchableAsync(source, Path.Combine(common, "ziel2.pdf"), OcrOptions.Default, Ct));
            Assert.Equal(NotAnsi, e.Message);
            Assert.DoesNotContain(far.Starts, s => s.Program == ToolPaths.TesseractExeIn(tess));
            Assert.False(File.Exists(Path.Combine(common, "ziel2.pdf")));
            Assert.Empty(Directory.EnumerateFileSystemEntries(farRoot));

            // Gegenprobe: mit vollständigem Pfad zu den Sprachdaten scheitert Tesseract an dem Zeichen
            string work = near.CreateWorkDir();
            try
            {
                File.WriteAllBytes(Path.Combine(work, "seite.jpg"), TestPdfs.DrawOcrScan(new TestPdfs.ScanSpec()).Image);
                ILimitedProcess p = new WinProcessLauncher(nearRoot).Start(ToolPaths.TesseractExeIn(tess),
                    ["seite.jpg", "seite", "-l", "eng", "--tessdata-dir", ToolPaths.TessdataIn(tess)], new ProcessLimits(TesseractRunner.MemoryLimit, Limit, WorkDir: work));
                using (p)
                {
                    p.Input.Dispose();
                    await p.Output.CopyToAsync(Stream.Null, Ct);
                    Assert.NotEqual(0, await p.WaitForExitAsync(Ct));
                }
                Assert.False(File.Exists(Path.Combine(work, "seite.txt")));
            }
            finally
            {
                WorkDirs.Delete(work);
            }
        }

        /// <summary>
        /// Es zählt die ANSI-Codepage des Systems (die Tesseract benutzt), nicht die der Formatkultur: auf einem System mit 1252 ist „Ł“
        /// auch dann nicht darstellbar, wenn die Formatkultur Polnisch ist (1250, dort wäre es darstellbar). Ein nicht darstellbares Zeichen
        /// wird erkannt und nicht still durch „?“ ersetzt; „ü“ passt in 1252.
        /// </summary>
        [Fact]
        public void FitsAnsiCodePage_SystemCodePage_NotFormatCulture()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            int system = Encoding.GetEncoding(0).CodePage;
            if (system != 1252)
            {
                Assert.Skip($"Die Codepage des Systems ist {system}; der Fall braucht 1252 (Westeuropa)");
                return;
            }
            CultureInfo before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("pl-PL");
                if (CultureInfo.CurrentCulture.TextInfo.ANSICodePage != 1250)
                {
                    Assert.Skip($"Polnisch meldet hier die Codepage {CultureInfo.CurrentCulture.TextInfo.ANSICodePage} statt 1250");
                    return;
                }

                Assert.False(TesseractRunner.FitsAnsiCodePage("Łodz"));
                Assert.False(TesseractRunner.FitsAnsiCodePage(Path.Combine("..", "..", "Łodz-ordner", "tesseract", "tessdata")));
                Assert.False(TesseractRunner.FitsAnsiCodePage("Москва"));
                Assert.True(TesseractRunner.FitsAnsiCodePage(Path.Combine("..", "..", "Grüße-ordner", "tesseract", "tessdata")));
                Assert.True(TesseractRunner.FitsAnsiCodePage("a?b"));   // ein echtes „?“ ist darstellbar, nur ein ersetztes Zeichen nicht
            }
            finally
            {
                CultureInfo.CurrentCulture = before;
            }
        }

        /// <summary>Der PDF-Hilfsprozess kennt keine Plattform (FinalM6): keine eigene Bibliothek, die er lädt, verweist auf Aitri.Platform.Windows.</summary>
        [Fact]
        public void HelperAssemblies_ReferenceNoPlatform()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<string>(["aitri-pdftool"]);
            while (queue.TryDequeue(out string? name))
            {
                if (!seen.Add(name)) continue;
                string file = Path.Combine(AppContext.BaseDirectory, name + ".dll");
                if (!File.Exists(file)) continue;
                using var pe = new PEReader(File.OpenRead(file));
                MetadataReader md = pe.GetMetadataReader();
                foreach (string r in md.AssemblyReferences.Select(h => md.GetString(md.GetAssemblyReference(h).Name)))
                    if (r.StartsWith("Aitri", StringComparison.OrdinalIgnoreCase)) queue.Enqueue(r);
            }

            Assert.Contains("Aitri.Pdf", seen);
            Assert.Contains("Aitri.Core", seen);
            Assert.DoesNotContain("Aitri.Platform.Windows", seen);
            string deps = Path.Combine(AppContext.BaseDirectory, "aitri-pdftool.deps.json");
            Assert.True(File.Exists(deps));
            Assert.DoesNotContain("Aitri.Platform.Windows", File.ReadAllText(deps));
        }

        // ---------- Hilfen ----------

        /// <summary>
        /// Ein Zeichen außerhalb der ANSI-Codepage des Systems (dieselbe Quelle wie Tesseract und <see cref="TesseractRunner.FitsAnsiCodePage"/>):
        /// „Ł“, sonst ein anderes (etwa auf einem polnischen System); null, wenn die Codepage alles darstellt (UTF-8).
        /// </summary>
        static char? NonAnsiChar()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            Encoding ansi = Encoding.GetEncoding(0);
            foreach (char c in "ŁŐЖ中")
                if (ansi.GetString(ansi.GetBytes(c.ToString())) != c.ToString()) return c;
            return null;
        }

        /// <summary>Kopiert Tesseract mit den Sprachdaten deu, eng und osd nach <paramref name="dir"/> (nichts wird geladen).</summary>
        static string CopyTesseract(string dir)
        {
            Directory.CreateDirectory(ToolPaths.TessdataIn(dir));
            File.Copy(ToolPaths.TesseractExeIn(TesseractDir), ToolPaths.TesseractExeIn(dir));
            foreach (string language in new[] { "deu", "eng", "osd" })
                File.Copy(Path.Combine(ToolPaths.TessdataIn(TesseractDir), language + ".traineddata"), Path.Combine(ToolPaths.TessdataIn(dir), language + ".traineddata"));
            return dir;
        }
    }
}
