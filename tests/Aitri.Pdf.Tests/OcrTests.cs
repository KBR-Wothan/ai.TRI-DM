using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Platform.Windows;
using SkiaSharp;
using Xunit;

namespace Aitri.Pdf.Tests
{
    /// <summary>
    /// Texterkennung über <see cref="IsolatedPdfTools.MakeSearchableAsync"/> mit dem echten Hilfsprozess und dem echten Tesseract (Ordner aus
    /// <c>AITRI_TESSERACT_DIR</c>, das <c>tools\test.ps1</c> setzt – hier nur gelesen, nie geändert; Sammlung wie in den Kerntests).
    /// Die Scans sind klein (A5, 200 dpi), damit Tesseract schnell ist.
    /// </summary>
    [Collection("ToolPathsEnvironment")]
    [SupportedOSPlatform("windows")]
    public sealed class OcrTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "aitri-ocrtest-" + Guid.NewGuid().ToString("N"));

        /// <summary>Hier legt der Launcher die Arbeitsordner der Texterkennung an (<see cref="Launcher"/>); danach muss er leer sein.</summary>
        readonly string _work;

        public OcrTests()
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

        static string TesseractExe => ToolPaths.TesseractExeIn(TesseractDir);

        static string HelperProgram => IsolatedPdfTools.ProgramIn(AppContext.BaseDirectory);

        static OcrOptions Options(bool autoRotate = true, bool skipIfText = true, TimeSpan? timeout = null)
            => new(@"deu+eng", TestPdfs.OcrDpi, autoRotate, skipIfText, timeout ?? OcrOptions.DefaultPageTimeout);

        /// <summary>Der echte Launcher mit den Arbeitsordnern unter <see cref="_work"/>.</summary>
        WinProcessLauncher Launcher() => new(_work);

        IsolatedPdfTools Tools(IProcessLauncher? launcher = null, string? program = null, string? tesseractDir = null, Action<int>? started = null)
            => new(launcher ?? Launcher(), new WinFileSystem(), program ?? HelperProgram, tesseractDir ?? TesseractDir)
            {
                Started = started,
            };

        string Write(string name, byte[] content)
        {
            string path = Path.Combine(_dir, name);
            File.WriteAllBytes(path, content);
            return path;
        }

        /// <summary>Texterkennung von <paramref name="pdf"/>; prüft, dass die Quelle unverändert und kein Arbeitsordner übrig ist.</summary>
        async Task<(OcrResult Result, byte[] Target)> OcrAsync(byte[] pdf, OcrOptions o, IsolatedPdfTools? tools = null)
        {
            string source = Write("quelle-" + Guid.NewGuid().ToString("N") + ".pdf", pdf);
            string target = Path.Combine(_dir, "ziel-" + Guid.NewGuid().ToString("N") + ".pdf");
            var sw = Stopwatch.StartNew();
            OcrResult r = await (tools ?? Tools()).MakeSearchableAsync(source, target, o, Ct);
            TestContext.Current.TestOutputHelper?.WriteLine($"Texterkennung in {sw.ElapsedMilliseconds} ms");
            Assert.Equal(pdf, File.ReadAllBytes(source));
            AssertWorkDeleted();
            return (r, File.ReadAllBytes(target));
        }

        void AssertWorkDeleted() => Assert.Empty(Directory.EnumerateFileSystemEntries(_work));

        static void AssertGone(int pid)
        {
            Process p;
            try { p = Process.GetProcessById(pid); }
            catch (ArgumentException) { return; }
            using (p)
            {
                if (p.HasExited || (p.ProcessName != IsolatedPdfTools.ProgramName && p.ProcessName != "tesseract")) return;
                Assert.Fail($"Prozess {pid} ({p.ProcessName}) läuft noch");
            }
        }

        static List<RecordingLauncher.Start> TesseractStarts(RecordingLauncher launcher)
            => launcher.Starts.Where(s => s.Program == TesseractExe).ToList();

        // ---------- Erkennung ----------

        [Fact]
        public async Task Straight_TextFound_PageCountAndSizeUnchanged()
        {
            byte[] pdf = TestPdfs.OcrScan(new TestPdfs.ScanSpec());

            (OcrResult r, byte[] target) = await OcrAsync(pdf, Options());

            Assert.True(r.OcrDone);
            Assert.Contains("Rechnungsnummer 4711", r.Text);
            Assert.Contains("Musterstadt", r.Text);
            Assert.Empty(r.RotatedPages);
            Assert.Empty(r.BlankPages);
            Assert.False(r.RightsRemoved);
            Assert.False(r.LeftUnchanged);
            Assert.Equal(OcrFacts.Layout(pdf), OcrFacts.Layout(target));
            Assert.Contains("Rechnungsnummer", Assert.Single(OcrFacts.PigTexts(target)));
            PdfInspection after = PdfInspector.Inspect(target, 10, Ct);
            Assert.Equal(PdfReason.None, after.Reason);
            Assert.True(after.TextOnEveryPage);
        }

        [Fact]
        public async Task Rotated90_PageRotated_TextFound()
        {
            byte[] pdf = TestPdfs.OcrScan(new TestPdfs.ScanSpec(ContentRotation: 90));

            (OcrResult r, byte[] target) = await OcrAsync(pdf, Options());

            Assert.Equal(new[] { 1 }, r.RotatedPages);
            Assert.Contains("Rechnungsnummer 4711", r.Text);
            // der Inhalt liegt 90° im Uhrzeigersinn gedreht: aufrecht wird er mit /Rotate 270 (im Uhrzeigersinn) angezeigt
            var (mediaBox, cropBox, rotate) = Assert.Single(OcrFacts.Layout(target));
            Assert.Equal(270, rotate);
            Assert.Equal(OcrFacts.Layout(pdf)[0].MediaBox, mediaBox);
            Assert.Equal(OcrFacts.Layout(pdf)[0].CropBox, cropBox);
            Assert.Contains("Rechnungsnummer", Assert.Single(OcrFacts.PigTexts(target)));
            Assert.Equal(OcrFacts.ImageStreams(pdf), OcrFacts.ImageStreams(target));
        }

        [Fact]
        public async Task Rotated180_TextFound()
        {
            byte[] pdf = TestPdfs.OcrScan(new TestPdfs.ScanSpec(ContentRotation: 180));

            (OcrResult r, byte[] target) = await OcrAsync(pdf, Options());

            Assert.Equal(new[] { 1 }, r.RotatedPages);
            Assert.Contains("Rechnungsnummer 4711", r.Text);
            Assert.Equal(180, Assert.Single(OcrFacts.Layout(target)).Rotate);
            Assert.Contains("Rechnungsnummer", Assert.Single(OcrFacts.PigTexts(target)));
            // ohne Drehen erkennt Tesseract die kopfstehende Seite nicht, und die Seite bleibt, wie sie war
            (OcrResult unturned, byte[] same) = await OcrAsync(pdf, Options(autoRotate: false));
            Assert.Empty(unturned.RotatedPages);
            Assert.DoesNotContain("Rechnungsnummer", unturned.Text);
            Assert.Equal(0, Assert.Single(OcrFacts.Layout(same)).Rotate);
        }

        [Fact]
        public async Task Skewed2Degrees_TextFound_ImageUnchanged()
        {
            byte[] pdf = TestPdfs.OcrScan(new TestPdfs.ScanSpec(Skew: 2));

            (OcrResult r, byte[] target) = await OcrAsync(pdf, Options());

            Assert.True(r.OcrDone);
            Assert.Contains("Rechnungsnummer", r.Text);
            Assert.Contains("Musterstadt", r.Text);
            Assert.Empty(r.RotatedPages);
            Assert.Equal(OcrFacts.ImageStreams(pdf), OcrFacts.ImageStreams(target));
            Assert.Equal(OcrFacts.Layout(pdf), OcrFacts.Layout(target));
        }

        [Fact]
        public async Task BlankPage_Marked_NotRemoved()
        {
            byte[] pdf = TestPdfs.OcrScan(new TestPdfs.ScanSpec(), new TestPdfs.ScanSpec(Blank: true));

            (OcrResult r, byte[] target) = await OcrAsync(pdf, Options());

            Assert.Equal(new[] { 2 }, r.BlankPages);
            Assert.Equal(2, OcrFacts.Layout(target).Count);
            string[] pages = r.Text.Split('\f');
            Assert.Equal(2, pages.Length);
            Assert.Contains("Rechnungsnummer", pages[0]);
            Assert.Equal("", pages[1].Trim());
            Assert.Empty(r.RotatedPages);
        }

        // ---------- vorhandener Text, Rechteschutz ----------

        [Fact]
        public async Task ExistingText_Skipped_ByteEqual()
        {
            byte[] pdf = TestPdfs.Text(2);
            var launcher = new RecordingLauncher(Launcher());

            (OcrResult r, byte[] target) = await OcrAsync(pdf, Options(), Tools(launcher));

            Assert.Equal(pdf, target);
            Assert.False(r.OcrDone);
            Assert.False(r.RightsRemoved);
            Assert.False(r.LeftUnchanged);
            string[] pages = r.Text.Split('\f');
            Assert.Equal(2, pages.Length);
            Assert.Contains("Seite 1", pages[0]);
            Assert.Contains("Seite 2", pages[1]);
            Assert.Contains("Rechnungsnummer 4711", pages[1]);
            Assert.Empty(TesseractStarts(launcher));
        }

        [Fact]
        public async Task ExistingText_NotSkipped_RecognizedAgain()
        {
            byte[] pdf = TestPdfs.Text(1);

            (OcrResult r, byte[] target) = await OcrAsync(pdf, Options(skipIfText: false));

            Assert.True(r.OcrDone);
            Assert.Contains("Rechnungsnummer 4711", r.Text);
            Assert.NotEqual(pdf, target);
            Assert.Equal(OcrFacts.Layout(pdf), OcrFacts.Layout(target));
            // der vorhandene Inhalt bleibt Byte für Byte
            HashSet<string> streams = OcrFacts.AllStreams(target);
            Assert.All(OcrFacts.ContentStreams(pdf), c => Assert.Contains(c, streams));
        }

        [Fact]
        public async Task RightsProtected_TextAdded_ProtectionRemoved()
        {
            byte[] pdf = TestPdfs.OcrScanRightsProtected();
            Assert.True(PdfInspector.Inspect(pdf, 10, Ct).RightsProtected);

            (OcrResult r, byte[] target) = await OcrAsync(pdf, Options());

            Assert.True(r.OcrDone);
            Assert.True(r.RightsRemoved);
            Assert.False(r.LeftUnchanged);
            PdfInspection after = PdfInspector.Inspect(target, 10, Ct);
            Assert.False(after.RightsProtected);
            Assert.True(after.TextOnEveryPage);
            Assert.Contains("Rechnungsnummer", Assert.Single(OcrFacts.PigTexts(target)));
            Assert.Equal(OcrFacts.ImageStreams(pdf), OcrFacts.ImageStreams(target));
        }

        [Fact]
        public async Task RightsProtectedWithText_RewrittenWithoutOcr_ProtectionRemoved()
        {
            byte[] pdf = TestPdfs.OwnerOnly();
            var launcher = new RecordingLauncher(Launcher());

            (OcrResult r, byte[] target) = await OcrAsync(pdf, Options(), Tools(launcher));

            Assert.False(r.OcrDone);
            Assert.True(r.RightsRemoved);
            Assert.Contains("Rechnungsnummer 4711", r.Text);
            PdfInspection after = PdfInspector.Inspect(target, 10, Ct);
            Assert.False(after.RightsProtected);
            Assert.True(after.TextOnEveryPage);
            Assert.Empty(TesseractStarts(launcher));
        }

        // ---------- nie neu geschrieben: signiert, E-Rechnung ----------

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Signed_NeverRewritten_ByteEqual(bool withText)
        {
            byte[] pdf = withText ? TestPdfs.Signed() : TestPdfs.OcrSignedScan();
            Assert.True(PdfInspector.Inspect(pdf, 10, Ct).Signed);
            var launcher = new RecordingLauncher(Launcher());

            (OcrResult r, byte[] target) = await OcrAsync(pdf, Options(skipIfText: false), Tools(launcher));

            Assert.Equal(pdf, target);
            Assert.False(r.OcrDone);
            Assert.Equal(!withText, r.LeftUnchanged);
            Assert.False(r.RightsRemoved);
            if (withText) Assert.Contains("Rechnungsnummer 4711", r.Text);
            Assert.Empty(TesseractStarts(launcher));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task EInvoice_NeverRewritten_ByteEqual_XmlKept(bool withText)
        {
            byte[] pdf = TestPdfs.OcrEInvoice(withText, rightsProtected: false);
            Assert.Equal("factur-x.xml", PdfInspector.Inspect(pdf, 10, Ct).EInvoiceXml);
            var launcher = new RecordingLauncher(Launcher());

            (OcrResult r, byte[] target) = await OcrAsync(pdf, Options(skipIfText: false), Tools(launcher));

            Assert.Equal(pdf, target);
            Assert.False(r.OcrDone);
            Assert.Equal(!withText, r.LeftUnchanged);
            Assert.False(r.RightsRemoved);
            Assert.Equal("factur-x.xml", PdfInspector.Inspect(target, 10, Ct).EInvoiceXml);
            Assert.Empty(TesseractStarts(launcher));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task EInvoiceRightsProtected_ProtectionKept_NoRightsRemoved(bool withText)
        {
            byte[] pdf = TestPdfs.OcrEInvoice(withText, rightsProtected: true);
            PdfInspection before = PdfInspector.Inspect(pdf, 10, Ct);
            Assert.True(before.RightsProtected);
            Assert.Equal("factur-x.xml", before.EInvoiceXml);

            (OcrResult r, byte[] target) = await OcrAsync(pdf, Options());

            Assert.Equal(pdf, target);
            Assert.False(r.RightsRemoved);
            Assert.False(r.OcrDone);
            Assert.Equal(!withText, r.LeftUnchanged);
            PdfInspection after = PdfInspector.Inspect(target, 10, Ct);
            Assert.True(after.RightsProtected);
            Assert.Equal("factur-x.xml", after.EInvoiceXml);
        }

        // ---------- Tesseract über den Launcher, Grenzen, Abstürze ----------

        /// <summary>
        /// Tesseract und der Hilfsprozess laufen über den Launcher: abgeschottet, mit Speicher- und Zeitgrenze im Launcher, die Schritte der
        /// Texterkennung mit dem Arbeitsordner als Arbeitsverzeichnis. Tesseract bekommt nur Namen relativ dazu, auch die Sprachdaten
        /// (Ruling R19).
        /// </summary>
        [Fact]
        public async Task Tesseract_StartedViaLauncher_WithMemoryLimit()
        {
            var launcher = new RecordingLauncher(Launcher());

            (OcrResult r, _) = await OcrAsync(TestPdfs.OcrScan(new TestPdfs.ScanSpec(ContentRotation: 180)), Options(), Tools(launcher));

            Assert.True(r.OcrDone);
            string work = Assert.Single(launcher.WorkDirs);
            Assert.Equal(_work, Path.GetDirectoryName(work));
            List<RecordingLauncher.Start> tesseract = TesseractStarts(launcher);
            Assert.Equal(2, tesseract.Count);   // Lage, dann Erkennung der gedrehten Seite
            string tessdata = Path.GetRelativePath(work, ToolPaths.TessdataIn(TesseractDir));
            Assert.False(Path.IsPathRooted(tessdata));
            Assert.All(tesseract, s => Assert.Equal(new ProcessLimits(1L << 30, OcrOptions.DefaultPageTimeout, Sandboxed: true, WorkDir: work, LowPriority: true), s.Limits));
            Assert.Equal(TesseractRunner.MemoryLimit, tesseract[0].Limits.MaxMemoryBytes);
            Assert.All(tesseract, s => Assert.True(s.Process.InputClosedBeforeWait, "Eingabe sofort geschlossen"));
            Assert.Equal(new[] { "p0001.png", "p0001", "--psm", "0", "-l", "osd", "--tessdata-dir", tessdata }, tesseract[0].Arguments);
            Assert.Equal(new[] { "p0001.png", "p0001", "-l", "deu+eng", "--psm", "3", "--dpi", "200", "--tessdata-dir", tessdata,
                "-c", "textonly_pdf=1", "-c", "tessedit_create_pdf=1", "-c", "tessedit_create_txt=1" }, tesseract[1].Arguments);
            // Hilfsprozess: Prüfung (ohne Arbeitsordner), Vorbereitung, Neuzeichnen der gedrehten Seite, Zusammensetzen – jeweils abgeschottet
            // mit seiner Speicher- und Zeitgrenze
            List<RecordingLauncher.Start> helper = launcher.Starts.Where(s => s.Program == HelperProgram).ToList();
            Assert.Equal(4, helper.Count);
            Assert.All(helper, s => Assert.Equal(IsolatedPdfTools.DefaultMemoryLimit, s.Limits.MaxMemoryBytes));
            Assert.All(helper, s => Assert.True(s.Limits.Sandboxed));
            Assert.All(helper, s => Assert.NotNull(s.Limits.MaxRunTime));
            Assert.Equal(new string?[] { null, work, work, work }, helper.Select(s => s.Limits.WorkDir));
            Assert.All(helper, s => Assert.Empty(s.Arguments));
            Assert.Equal(launcher.Starts.Count, tesseract.Count + helper.Count);
        }

        [Fact]
        public async Task Timeout_OcrException_TempDeleted()
        {
            byte[] pdf = TestPdfs.OcrScan(new TestPdfs.ScanSpec());
            string source = Write("scan.pdf", pdf), target = Path.Combine(_dir, "ziel.pdf");
            var pids = new ConcurrentBag<int>();

            var e = await Assert.ThrowsAsync<OcrException>(() => Tools(started: pids.Add)
                .MakeSearchableAsync(source, target, Options(timeout: TimeSpan.FromMilliseconds(1)), Ct));

            Assert.Equal("Texterkennung abgebrochen: Tesseract braucht für Seite 1 zu lange (über 1 s)", e.Message);
            Assert.False(File.Exists(target));
            Assert.Equal(pdf, File.ReadAllBytes(source));
            AssertWorkDeleted();
            Assert.NotEmpty(pids);
            foreach (int pid in pids) AssertGone(pid);
        }

        [Fact]
        public async Task HelperCrashDuringGraft_OcrException_SourceIntact_TargetAndTempDeleted()
        {
            byte[] pdf = TestPdfs.OcrScan(new TestPdfs.ScanSpec());
            string source = Write("scan.pdf", pdf), target = Path.Combine(_dir, "ziel.pdf");
            int helperStarts = 0;
            // Prüfung, Vorbereitung, Zusammensetzen: beim dritten Start kommt von der (echten, vollständigen) Antwort nur der Anfang an
            var launcher = new RecordingLauncher(Launcher(), (program, p)
                => program == HelperProgram && Interlocked.Increment(ref helperStarts) == 3 ? new TruncatedOutputProcess(p, 5) : p);

            var e = await Assert.ThrowsAsync<OcrException>(() => Tools(launcher).MakeSearchableAsync(source, target, Options(autoRotate: false), Ct));

            Assert.Equal("Texterkennung abgebrochen: das PDF-Hilfsprogramm hat keine gültige Antwort gegeben", e.Message);
            Assert.Equal(3, helperStarts);
            Assert.Equal(pdf, File.ReadAllBytes(source));
            Assert.False(File.Exists(target));
            AssertWorkDeleted();
            // danach geht es wieder
            (OcrResult r, _) = await OcrAsync(pdf, Options(autoRotate: false));
            Assert.True(r.OcrDone);
        }

        [Fact]
        public async Task TesseractMissing_UnavailableMessage()
        {
            string empty = Path.Combine(_dir, "ohne-tesseract");
            Directory.CreateDirectory(empty);
            IsolatedPdfTools tools = Tools(tesseractDir: empty);
            const string Missing = "Das Programm zur Texterkennung (Tesseract) fehlt.";

            Assert.Equal(Missing, tools.Unavailable());
            string source = Write("scan.pdf", TestPdfs.OcrScan(new TestPdfs.ScanSpec())), target = Path.Combine(_dir, "ziel.pdf");
            var e = await Assert.ThrowsAsync<PdfToolsUnavailableException>(() => tools.MakeSearchableAsync(source, target, Options(), Ct));
            Assert.Equal(Missing, e.Message);
            Assert.False(File.Exists(target));
            AssertWorkDeleted();
            // Text auf jeder Seite braucht Tesseract nicht
            byte[] text = TestPdfs.Text(1);
            (OcrResult r, byte[] copy) = await OcrAsync(text, Options(), tools);
            Assert.Equal(text, copy);
            Assert.False(r.OcrDone);

            // Programm da, Sprachdaten unvollständig (nur deu)
            string partial = Path.Combine(_dir, "tesseract-teilweise");
            Directory.CreateDirectory(Path.Combine(partial, "tessdata"));
            File.WriteAllBytes(ToolPaths.TesseractExeIn(partial), []);
            File.WriteAllBytes(Path.Combine(partial, "tessdata", "deu.traineddata"), []);
            Assert.Equal("Für die Texterkennung (Tesseract) fehlen Sprachdaten: eng, osd", Tools(tesseractDir: partial).Unavailable());

            Assert.Null(Tools().Unavailable());
        }

        [Fact]
        public async Task PdfToolMissing_UnavailableMessage()
        {
            IsolatedPdfTools tools = Tools(program: Path.Combine(_dir, "aitri-pdftool.exe"));
            const string Missing = "Das PDF-Hilfsprogramm (aitri-pdftool) fehlt.";

            Assert.Equal(Missing, tools.Unavailable());
            string source = Write("text.pdf", TestPdfs.Text(1)), target = Path.Combine(_dir, "ziel.pdf");
            var e = await Assert.ThrowsAsync<PdfToolsUnavailableException>(() => tools.MakeSearchableAsync(source, target, Options(), Ct));
            Assert.Equal(Missing, e.Message);
            Assert.False(File.Exists(target));
            AssertWorkDeleted();
        }

        // Werkzeuge, die da sind, aber nicht starten (AppLocker/WDAC, beschädigt) oder unvollständig sind: nie OcrException (das zählte
        // als Fehlversuch der Datei und brächte sie nach drei Läufen in den Fehlerordner), sondern PdfToolsUnavailableException

        /// <summary>Eine leere Datei unter dem Namen des Programms: liegt da, lässt sich aber nicht starten (wie gesperrt).</summary>
        static string Unstartable(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, []);
            return path;
        }

        [Fact]
        public async Task TesseractCannotStart_UnavailableException_NoTarget()
        {
            string blocked = Path.Combine(_dir, "tesseract-gesperrt");
            Unstartable(ToolPaths.TesseractExeIn(blocked));
            Directory.CreateDirectory(ToolPaths.TessdataIn(blocked));
            foreach (string language in new[] { "deu", "eng", "osd" })
                File.WriteAllBytes(Path.Combine(ToolPaths.TessdataIn(blocked), language + ".traineddata"), []);
            var launcher = new RecordingLauncher(Launcher());
            IsolatedPdfTools tools = Tools(launcher, tesseractDir: blocked);
            Assert.Null(tools.Unavailable());   // alle Dateien da – erst der Start scheitert
            string source = Write("scan.pdf", TestPdfs.OcrScan(new TestPdfs.ScanSpec())), target = Path.Combine(_dir, "ziel.pdf");

            var e = await Assert.ThrowsAsync<PdfToolsUnavailableException>(() => tools.MakeSearchableAsync(source, target, Options(), Ct));

            Assert.StartsWith("Das Programm zur Texterkennung (Tesseract) lässt sich nicht starten:", e.Message);
            Assert.Equal(ToolPaths.TesseractExeIn(blocked), e.Path);
            Assert.Contains(launcher.Starts, s => s.Program == HelperProgram);   // bis zur Erkennung ging es
            Assert.False(File.Exists(target));
            AssertWorkDeleted();
        }

        [Fact]
        public async Task PdfToolCannotStart_DuringOcr_UnavailableException_NoTarget()
        {
            string program = Unstartable(Path.Combine(_dir, "gesperrt", IsolatedPdfTools.ProgramName + ".exe"));
            IsolatedPdfTools tools = Tools(program: program);
            Assert.Null(tools.Unavailable());
            string source = Write("text.pdf", TestPdfs.Text(1)), target = Path.Combine(_dir, "ziel.pdf");

            var e = await Assert.ThrowsAsync<PdfToolsUnavailableException>(() => tools.MakeSearchableAsync(source, target, Options(), Ct));

            Assert.StartsWith("Das PDF-Hilfsprogramm (aitri-pdftool) lässt sich nicht starten:", e.Message);
            Assert.False(File.Exists(target));
            AssertWorkDeleted();
            // ebenso die Prüfung im Eingang
            await Assert.ThrowsAsync<PdfToolsUnavailableException>(() => tools.InspectAsync(source, 100L << 20, 200, Ct));
        }

        [Fact]
        public async Task PdfToolIncomplete_DuringOcr_UnavailableException_NoTarget()
        {
            var launcher = new ReplacingLauncher(Launcher(), HelperProgram,
                () => new FakeProcess(PdfToolProtocol.UnavailableAnswer(PdfToolProtocol.Inspect, "pdfium")));
            string source = Write("scan.pdf", TestPdfs.OcrScan(new TestPdfs.ScanSpec())), target = Path.Combine(_dir, "ziel.pdf");

            var e = await Assert.ThrowsAsync<PdfToolsUnavailableException>(() => Tools(launcher).MakeSearchableAsync(source, target, Options(), Ct));

            Assert.Equal("Das PDF-Hilfsprogramm (aitri-pdftool) ist unvollständig: pdfium fehlt.", e.Message);
            Assert.False(File.Exists(target));
            AssertWorkDeleted();
        }

        [Fact]
        public async Task NoWorkDir_UnavailableException()
        {
            var launcher = new ReplacingLauncher(Launcher(), HelperProgram, () => throw new InvalidOperationException("nicht erwartet"))
            {
                WorkDirFails = new IOException("Datenträger voll"),
            };
            string source = Write("scan.pdf", TestPdfs.OcrScan(new TestPdfs.ScanSpec())), target = Path.Combine(_dir, "ziel.pdf");

            var e = await Assert.ThrowsAsync<PdfToolsUnavailableException>(() => Tools(launcher).MakeSearchableAsync(source, target, Options(), Ct));

            Assert.Equal("Die Texterkennung kann keinen Arbeitsordner anlegen: Datenträger voll", e.Message);
            Assert.False(File.Exists(target));
        }

        [Fact]
        public async Task OcrOptions_Invalid_ArgumentException_NothingStarted()
        {
            var launcher = new RecordingLauncher(Launcher());
            string source = Write("scan.pdf", TestPdfs.OcrScan(new TestPdfs.ScanSpec())), target = Path.Combine(_dir, "ziel.pdf");
            foreach (OcrOptions bad in new[]
            {
                Options() with { Languages = "" },
                Options() with { Languages = "deu --psm 0" },
                Options() with { Languages = "../deu" },
                Options() with { Dpi = 10 },
                Options() with { PageTimeout = TimeSpan.Zero },
            })
            {
                await Assert.ThrowsAnyAsync<ArgumentException>(() => Tools(launcher).MakeSearchableAsync(source, target, bad, Ct));
            }
            Assert.Empty(launcher.Starts);
            Assert.False(File.Exists(target));
            // eine Sprache, die nicht da ist
            var e = await Assert.ThrowsAsync<PdfToolsUnavailableException>(() => Tools(launcher).MakeSearchableAsync(source, target, Options() with { Languages = "deu+fra" }, Ct));
            Assert.Equal("Für die Texterkennung (Tesseract) fehlen Sprachdaten: fra", e.Message);
            Assert.DoesNotContain(launcher.Starts, s => s.Program == TesseractExe);
            AssertWorkDeleted();
        }

        // ---------- Seitenbilder für die KI ----------

        [Fact]
        public async Task RenderPages_RespectsMaxPagesAndMaxSide()
        {
            // A5 hoch, A5 mit /Rotate 90 (quer angezeigt), A5 quer
            string path = Write("seiten.pdf", TestPdfs.OcrScan(new TestPdfs.ScanSpec(), new TestPdfs.ScanSpec(PageRotate: 90),
                new TestPdfs.ScanSpec(WidthPt: TestPdfs.A5Height, HeightPt: TestPdfs.A5Width)));
            IsolatedPdfTools tools = Tools();

            IReadOnlyList<byte[]> two = await tools.RenderPagesPngAsync(path, 2, 150, 1600, Ct);
            IReadOnlyList<byte[]> small = await tools.RenderPagesPngAsync(path, 10, 150, 400, Ct);

            // 150 dpi: 420 × 595 Punkte → 875 × 1240 Bildpunkte
            Assert.Equal(new[] { (875, 1240), (1240, 875) }, two.Select(Size).ToList());
            Assert.Equal(new[] { (282, 400), (400, 282), (400, 282) }, small.Select(Size).ToList());
            Assert.All(two.Concat(small), png => Assert.True(png.Length <= IDocumentReader.MaxImageBytes));
            AssertWorkDeleted();
        }

        [Fact]
        public async Task RenderPages_EachBelowMaxImageBytes()
        {
            // Rauschen lässt sich kaum komprimieren: 1.167 × 1.653 Bildpunkte wären als PNG weit über 3,5 MiB
            string path = Write("rauschen.pdf", TestPdfs.OcrScan(new TestPdfs.ScanSpec(Noise: true), new TestPdfs.ScanSpec()));

            IReadOnlyList<byte[]> images = await Tools().RenderPagesPngAsync(path, 2, TestPdfs.OcrDpi, 2000, Ct);

            Assert.Equal(2, images.Count);
            Assert.All(images, png => Assert.True(png.Length <= IDocumentReader.MaxImageBytes, $"{png.Length} Byte"));
            (int w, int h) = Size(images[0]);
            Assert.True(h < 1653, $"verkleinert: {w} × {h}");
            Assert.Equal((1167, 1653), Size(images[1]));   // die gewöhnliche Seite bleibt in voller Größe
        }

        [Fact]
        public async Task RenderPages_Missing_FsException()
        {
            string path = Path.Combine(_dir, "fehlt.pdf");

            var e = await Assert.ThrowsAsync<FsException>(() => Tools().RenderPagesPngAsync(path, 2, 150, 1600, Ct));

            Assert.Equal(FsError.NotFound, e.Error);
        }

        static (int Width, int Height) Size(byte[] png)
        {
            using SKBitmap bitmap = SKBitmap.Decode(png);
            return (bitmap.Width, bitmap.Height);
        }

        // ---------- Lage (Tesseract OSD) und Protokoll ----------

        [Theory]
        [InlineData("Page number: 0\nOrientation in degrees: 90\nRotate: 270\nOrientation confidence: 8.24\nScript: Latin\nScript confidence: 20.48\n", 270)]
        [InlineData("Page number: 0\nOrientation in degrees: 180\nRotate: 180\nOrientation confidence: 9.91\nScript: Latin\n", 180)]
        [InlineData("Page number: 0\nOrientation in degrees: 270\nRotate: 90\nOrientation confidence: 5.00\n", 90)]
        [InlineData("Page number: 0\nOrientation in degrees: 270\nRotate: 90\nOrientation confidence: 4.99\n", 0)]
        [InlineData("Page number: 0\nOrientation in degrees: 0\nRotate: 0\nOrientation confidence: 11.44\n", 0)]
        [InlineData("Rotate: 45\nOrientation confidence: 20\n", 0)]
        [InlineData("Rotate: 90\n", 0)]
        [InlineData("", 0)]
        [InlineData("Rotate: 90\r\nOrientation confidence: 12.5\r\n", 90)]
        public void Osd_RotationOnlyAboveConfidence(string osd, int expected)
        {
            Assert.Equal(5.0, TesseractRunner.OsdMinConfidence);
            Assert.Equal(expected, TesseractRunner.Rotation(osd));
        }

        [Fact]
        public void Protocol_OcrRequestsRoundTrip()
        {
            // die Schritte der Texterkennung nennen keinen Ordner: der Hilfsprozess arbeitet in seinem Arbeitsverzeichnis (Ruling R19)
            var prepare = Read(PdfToolProtocol.PrepareRequest(300, PdfToolProtocol.PageImages.All));
            Assert.Equal((PdfToolProtocol.Prepare, 300, PdfToolProtocol.PageImages.All), (prepare.Command, prepare.Dpi, prepare.Images));

            PdfToolProtocol.PageTurn[] turns = [new(0, 90, 300), new(4, 270, 150)];
            var render = Read(PdfToolProtocol.RenderRequest(turns));
            Assert.Equal(PdfToolProtocol.Render, render.Command);
            Assert.Equal(turns, render.Turns);

            PdfToolProtocol.GraftPage[] pages = [new(0, true), new(180, false), new(90, true)];
            var graft = Read(PdfToolProtocol.GraftRequest(pages));
            Assert.Equal(PdfToolProtocol.Graft, graft.Command);
            Assert.Equal(pages, graft.Pages);
            foreach (var parts in new[] { PdfToolProtocol.PrepareRequest(300, PdfToolProtocol.PageImages.All), PdfToolProtocol.RenderRequest(turns),
                PdfToolProtocol.GraftRequest(pages) })
                Assert.True(parts.Sum(p => p.Length) < 64, "kleiner Auftrag ohne Pfad");

            byte[] pdf = TestPdfs.Text(1);
            var images = Read(PdfToolProtocol.ImagesRequest(pdf, 2, 150, 1600));
            Assert.Equal((PdfToolProtocol.Images, 2, 150, 1600), (images.Command, images.MaxPages, images.Dpi, images.MaxSide));
            Assert.Equal(pdf, images.Pdf);

            // ungültige Werte: kein Auftrag
            foreach (IReadOnlyList<ReadOnlyMemory<byte>> bad in new[]
            {
                PdfToolProtocol.RenderRequest([new(0, 45, 300)]),
                PdfToolProtocol.GraftRequest([new(30, true)]),
                PdfToolProtocol.PrepareRequest(5, PdfToolProtocol.PageImages.None),
                PdfToolProtocol.PrepareRequest(300, (PdfToolProtocol.PageImages)7),
            })
            {
                Assert.Throws<InvalidDataException>(() => Read(bad));
            }

            static PdfToolProtocol.Request Read(IReadOnlyList<ReadOnlyMemory<byte>> parts)
            {
                var ms = new MemoryStream();
                foreach (ReadOnlyMemory<byte> part in parts) ms.Write(part.Span);
                ms.Position = 0;
                PdfToolProtocol.Request r = PdfToolProtocol.ReadRequest(ms);
                Assert.Equal(ms.Length, ms.Position);
                return r;
            }
        }

        [Fact]
        public void Protocol_OcrAnswers_IncompleteOrUnfittingRejected()
        {
            PdfToolProtocol.PreparedPage[] prepared =
            [
                new(0, 420f, 595f, false, "", 300, false),
                new(90, 842f, 595f, true, "Grüße 😀 aus Musterstadt", 0, false),
                new(0, 420f, 595f, false, "", 200, true),
            ];
            byte[] full = PdfToolProtocol.PrepareAnswer(prepared);
            Assert.Equal(prepared, PdfToolProtocol.ReadPrepareAnswer(full, 3));
            Assert.Throws<InvalidDataException>(() => PdfToolProtocol.ReadPrepareAnswer(full, 2));   // andere Seitenzahl als die Prüfung
            for (int cut = 0; cut < full.Length; cut++)
                Assert.Throws<InvalidDataException>(() => PdfToolProtocol.ReadPrepareAnswer(full[..cut], 3));
            foreach (PdfToolProtocol.PreparedPage bad in new PdfToolProtocol.PreparedPage[]
            {
                new(45, 420f, 595f, false, "", 300, false),          // keine Drehung in 90°-Schritten
                new(0, float.NaN, 595f, false, "", 300, false),      // keine Größe
                new(0, 420f, 0f, false, "", 300, false),
                new(0, 420f, 595f, false, "Text ohne Textebene", 300, false),
                new(0, 420f, 595f, false, "", 0, true),              // hell, aber nicht gerendert
                new(0, 420f, 595f, false, "", 5000, false),          // unmögliche Auflösung
            })
            {
                Assert.Throws<InvalidDataException>(() => PdfToolProtocol.ReadPrepareAnswer(PdfToolProtocol.PrepareAnswer([bad]), 1));
            }

            PdfToolProtocol.RenderedPage[] rendered = [new(300, false), new(150, true)];
            byte[] render = PdfToolProtocol.RenderAnswer(rendered);
            Assert.Equal(rendered, PdfToolProtocol.ReadRenderAnswer(render, 2));
            Assert.Throws<InvalidDataException>(() => PdfToolProtocol.ReadRenderAnswer(render, 1));
            for (int cut = 0; cut < render.Length; cut++)
                Assert.Throws<InvalidDataException>(() => PdfToolProtocol.ReadRenderAnswer(render[..cut], 2));

            byte[] graft = PdfToolProtocol.GraftAnswer(3);
            Assert.Equal(3, PdfToolProtocol.ReadGraftAnswer(graft));
            for (int cut = 0; cut < graft.Length; cut++)
                Assert.Throws<InvalidDataException>(() => PdfToolProtocol.ReadGraftAnswer(graft[..cut]));

            byte[][] pngs = [[1, 2, 3], [4, 5]];
            byte[] images = PdfToolProtocol.ImagesAnswer(pngs);
            Assert.Equal(pngs, PdfToolProtocol.ReadImagesAnswer(images, 2));
            Assert.Throws<InvalidDataException>(() => PdfToolProtocol.ReadImagesAnswer(images, 1));   // mehr Bilder als verlangt
            for (int cut = 0; cut < images.Length; cut++)
                Assert.Throws<InvalidDataException>(() => PdfToolProtocol.ReadImagesAnswer(images[..cut], 2));

            // gescheitert bzw. nicht möglich: eigene Ausnahmen, die Antwort eines anderen Befehls: ungültig
            Assert.Equal("InvalidDataException", Assert.Throws<PdfToolFailedException>(
                () => PdfToolProtocol.ReadGraftAnswer(PdfToolProtocol.FailedAnswer(PdfToolProtocol.Graft, "InvalidDataException"))).Message);
            Assert.Throws<PdfToolUnavailableException>(() => PdfToolProtocol.ReadPrepareAnswer(PdfToolProtocol.UnavailableAnswer(PdfToolProtocol.Prepare, "pdfium"), 1));
            Assert.Throws<InvalidDataException>(() => PdfToolProtocol.ReadGraftAnswer(PdfToolProtocol.RenderAnswer(rendered)));
        }
    }
}
