using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Platform.Windows;
using Xunit;

namespace Aitri.Pdf.Tests
{
    /// <summary>
    /// <see cref="IsolatedPdfTools.RecognizePagesAsync"/> mit dem echten Hilfsprozess und Tesseract: Text je Seite, nie eine Datei geschrieben
    /// (auch nicht neben der Quelle); signierte PDFs und E-Rechnungen werden erkannt, weil nichts geschrieben wird (F14).
    /// </summary>
    [Collection("ToolPathsEnvironment")]
    [SupportedOSPlatform("windows")]
    public sealed class RecognizePagesTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "aitri-recognize-" + Guid.NewGuid().ToString("N"));
        readonly string _work;

        public RecognizePagesTests()
        {
            _work = Path.Combine(_dir, "temp");
            Directory.CreateDirectory(_work);
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        static CancellationToken Ct => TestContext.Current.CancellationToken;

        static OcrOptions Options(bool skipIfText = true) => new(@"deu+eng", TestPdfs.OcrDpi, true, skipIfText, OcrOptions.DefaultPageTimeout);

        IsolatedPdfTools Tools(IProcessLauncher? launcher = null)
            => new(launcher ?? new WinProcessLauncher(_work), new WinFileSystem(), IsolatedPdfTools.ProgramIn(AppContext.BaseDirectory),
                ToolPaths.TesseractDir(AppContext.BaseDirectory));

        string Write(byte[] content)
        {
            string path = Path.Combine(_dir, "quelle-" + Guid.NewGuid().ToString("N") + ".pdf");
            File.WriteAllBytes(path, content);
            File.SetLastWriteTimeUtc(path, new DateTime(2026, 3, 1, 8, 0, 0, DateTimeKind.Utc));
            return path;
        }

        /// <summary>Erkennt <paramref name="pdf"/>; danach: Quelle byte- und zeitgleich, außer ihr nur der leere Arbeitsordner und keine weitere Datei.</summary>
        async Task<IReadOnlyList<string>> RecognizeAsync(byte[] pdf, OcrOptions o)
        {
            string source = Write(pdf);
            DateTime time = File.GetLastWriteTimeUtc(source);
            IReadOnlyList<string> pages = await Tools().RecognizePagesAsync(source, o, Ct);
            Assert.Equal(pdf, File.ReadAllBytes(source));
            Assert.Equal(time, File.GetLastWriteTimeUtc(source));
            Assert.Equal(new[] { source }, Directory.EnumerateFiles(_dir).ToArray());   // kein Ziel, keine Kopie
            Assert.Empty(Directory.EnumerateFileSystemEntries(_work));                  // Arbeitsordner aufgeräumt
            return pages;
        }

        [Fact]
        public async Task RecognizePages_Scan_TextPerPage_NoFileWritten()
        {
            byte[] pdf = TestPdfs.OcrScan(new TestPdfs.ScanSpec(), new TestPdfs.ScanSpec());

            IReadOnlyList<string> pages = await RecognizeAsync(pdf, Options());

            Assert.Equal(2, pages.Count);
            Assert.All(pages, p => Assert.Contains("Rechnungsnummer 4711", p));
            Assert.All(pages, p => Assert.Contains("Musterstadt", p));
        }

        /// <summary>F14: signiert → keine neue Datei nötig, also wird erkannt (MakeSearchable lässt solche PDFs unberührt und liest nichts).</summary>
        [Fact]
        public async Task RecognizePages_SignedScan_Recognized_FileUnchanged()
        {
            byte[] pdf = TestPdfs.OcrSignedScan();
            Assert.True(PdfInspector.Inspect(pdf, 10, Ct).Signed);

            IReadOnlyList<string> pages = await RecognizeAsync(pdf, Options());

            Assert.Contains("Rechnungsnummer 4711", Assert.Single(pages));
        }

        [Fact]
        public async Task RecognizePages_EInvoiceScan_Recognized_FileUnchanged()
        {
            byte[] pdf = TestPdfs.OcrEInvoice(withText: false, rightsProtected: false);
            Assert.Equal("factur-x.xml", PdfInspector.Inspect(pdf, 10, Ct).EInvoiceXml);

            IReadOnlyList<string> pages = await RecognizeAsync(pdf, Options());

            Assert.Contains("Rechnungsnummer 4711", Assert.Single(pages));
        }

        /// <summary>Mit Textebene und „vorhandenen Text überspringen“: kein Tesseract, der vorhandene Text je Seite.</summary>
        [Fact]
        public async Task RecognizePages_TextLayer_SkipIfText_NoTesseract()
        {
            byte[] pdf = TestPdfs.Signed();
            var launcher = new RecordingLauncher(new WinProcessLauncher(_work));
            string source = Write(pdf);

            IReadOnlyList<string> pages = await Tools(launcher).RecognizePagesAsync(source, Options(), Ct);

            Assert.Contains("Rechnungsnummer 4711", Assert.Single(pages));
            Assert.DoesNotContain(launcher.Starts, s => s.Program == ToolPaths.TesseractExeIn(ToolPaths.TesseractDir(AppContext.BaseDirectory)));
            Assert.Equal(pdf, File.ReadAllBytes(source));
        }

        [Fact]
        public async Task RecognizePages_Cancelled_Throws_NothingLeft()
        {
            string source = Write(TestPdfs.OcrScan(new TestPdfs.ScanSpec()));
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Tools().RecognizePagesAsync(source, Options(), cts.Token));

            Assert.Empty(Directory.EnumerateFileSystemEntries(_work));
            Assert.Equal(new[] { source }, Directory.EnumerateFiles(_dir).ToArray());
        }

        /// <summary>M2: mehr Seiten, als der Index behält (2 000), werden nicht erkannt – die Datei bleibt, wie sie ist, es wird nichts verworfen-erkannt.</summary>
        [Fact]
        public async Task RecognizePages_MoreThanIndexLimitPages_OcrException_NothingRun()
        {
            byte[] pdf = TestPdfs.Scan(IndexLimits.MaxPages + 1);
            var launcher = new RecordingLauncher(new WinProcessLauncher(_work));
            string source = Write(pdf);

            await Assert.ThrowsAsync<OcrException>(() => Tools(launcher).RecognizePagesAsync(source, Options(), Ct));

            Assert.DoesNotContain(launcher.Starts, s => s.Program == ToolPaths.TesseractExeIn(ToolPaths.TesseractDir(AppContext.BaseDirectory)));
            Assert.Empty(Directory.EnumerateFileSystemEntries(_work));
            Assert.Equal(pdf, File.ReadAllBytes(source));
        }
        [Fact]
        public async Task RecognizePages_ToolsMissing_PdfToolsUnavailable()
        {
            string source = Write(TestPdfs.OcrScan(new TestPdfs.ScanSpec()));
            var tools = new IsolatedPdfTools(new WinProcessLauncher(_work), new WinFileSystem(), Path.Combine(_dir, "gibt-es-nicht.exe"),
                ToolPaths.TesseractDir(AppContext.BaseDirectory));

            await Assert.ThrowsAsync<PdfToolsUnavailableException>(() => tools.RecognizePagesAsync(source, Options(), Ct));
        }
    }
}
