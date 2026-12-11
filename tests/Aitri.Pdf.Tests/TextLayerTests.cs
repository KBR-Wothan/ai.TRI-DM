using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Platform.Windows;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using Xunit;
using PigDocument = UglyToad.PdfPig.PdfDocument;
using PigPage = UglyToad.PdfPig.Content.Page;

namespace Aitri.Pdf.Tests
{
    /// <summary>
    /// Die unsichtbare Textebene (<see cref="TextLayerWriter"/>): liegt passgenau über der Stelle, an der das Wort im Scan steht (auch bei
    /// gedrehten Seiten), die Seiten selbst bleiben Byte für Byte, auch bei gemeinsamen Ressourcen mehrerer Seiten. Ende zu Ende mit dem
    /// echten Hilfsprozess und dem echten Tesseract; die Lage der Form zusätzlich als Rechnung ohne Prozess.
    /// </summary>
    [Collection("ToolPathsEnvironment")]
    [SupportedOSPlatform("windows")]
    public sealed class TextLayerTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "aitri-textlayer-" + Guid.NewGuid().ToString("N"));

        public TextLayerTests() => Directory.CreateDirectory(Path.Combine(_dir, "temp"));

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        static CancellationToken Ct => TestContext.Current.CancellationToken;

        async Task<(OcrResult Result, byte[] Target)> OcrAsync(byte[] pdf)
        {
            string source = Path.Combine(_dir, "quelle.pdf"), target = Path.Combine(_dir, "ziel-" + Guid.NewGuid().ToString("N") + ".pdf");
            File.WriteAllBytes(source, pdf);
            var tools = new IsolatedPdfTools(new WinProcessLauncher(Path.Combine(_dir, "temp")), new WinFileSystem(),
                IsolatedPdfTools.ProgramIn(AppContext.BaseDirectory), ToolPaths.TesseractDir(AppContext.BaseDirectory));
            OcrResult r = await tools.MakeSearchableAsync(source, target, new OcrOptions(@"deu+eng", TestPdfs.OcrDpi, true, true, OcrOptions.DefaultPageTimeout), Ct);
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(_dir, "temp")));
            return (r, File.ReadAllBytes(target));
        }

        /// <summary>Je Seite der letzte Inhaltsstrom (ungefiltert, als ASCII) – der Abschluss, den die Textebene anhängt.</summary>
        static List<string> LastContentStreams(byte[] pdf)
        {
            using PdfDocument doc = PdfSharp.Pdf.IO.PdfReader.Open(new MemoryStream(pdf, false), PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
            var list = new List<string>();
            foreach (PdfPage page in doc.Pages)
            {
                PdfItem? contents = page.Elements["/Contents"];
                PdfItem last = ((contents is PdfSharp.Pdf.Advanced.PdfReference r ? r.Value : contents) as PdfArray)?.Elements.Last() ?? contents!;
                var d = (PdfDictionary)(last is PdfSharp.Pdf.Advanced.PdfReference lr ? lr.Value : last);
                list.Add(System.Text.Encoding.ASCII.GetString(d.Stream.UnfilteredValue));
            }
            return list;
        }

        /// <summary>
        /// Minor 2: Der Abschluss-Strom der Textebene („Q“ des eingeschlossenen Seiteninhalts, dann die Form) beginnt mit einem Zeilenumbruch –
        /// endet der Inhaltsstrom der Seite ohne Leerraum (z. B. „… ET“), entstünde beim Aneinanderhängen sonst „ETQ“, das ein strenger Leser
        /// nicht versteht. Die Ausgabe bleibt dauerhaft im Archiv.
        /// </summary>
        [Fact]
        public async Task ClosingStream_StartsWithNewline()
        {
            (OcrResult r, byte[] target) = await OcrAsync(TestPdfs.OcrScan(new TestPdfs.ScanSpec(), new TestPdfs.ScanSpec(PageRotate: 90)));

            Assert.True(r.OcrDone);
            List<string> closing = LastContentStreams(target);
            Assert.Equal(2, closing.Count);
            Assert.All(closing, c =>
            {
                Assert.StartsWith("\nQ\n", c);
                Assert.Contains(" Do\n", c);
            });
        }

        [Fact]
        public async Task ImageStreams_ByteEqual_BeforeAfter()
        {
            byte[] pdf = TestPdfs.OcrScan(new TestPdfs.ScanSpec(), new TestPdfs.ScanSpec(ContentRotation: 180), new TestPdfs.ScanSpec(Skew: 2, PageRotate: 90));

            (OcrResult r, byte[] target) = await OcrAsync(pdf);

            Assert.True(r.OcrDone);
            List<string> before = OcrFacts.ImageStreams(pdf), after = OcrFacts.ImageStreams(target);
            Assert.Equal(3, before.Count);
            Assert.Equal(before, after);
            // die Inhaltsströme der Seiten auch (die Textebene kommt als eigener Strom dazu)
            HashSet<string> streams = OcrFacts.AllStreams(target);
            Assert.All(OcrFacts.ContentStreams(pdf), c => Assert.Contains(c, streams));
            Assert.Equal(3, OcrFacts.Layout(target).Count);
            Assert.All(OcrFacts.PigTexts(target), text => Assert.Contains("Rechnungsnummer", text));
        }

        /// <summary>
        /// Wortrahmen von „Rechnungsnummer“ laut PdfPig höchstens 2 % der Seitenmaße neben der gezeichneten Stelle – gerade und mit 90°
        /// gedrehtem Inhalt (die Seite wird dann gedreht; PdfPig gibt Lagen in der angezeigten Ausrichtung an).
        /// </summary>
        [Theory]
        [InlineData(0)]
        [InlineData(90)]
        public async Task WordBoxes_MatchDrawnPosition(int contentRotation)
        {
            (byte[] pdf, IReadOnlyList<TestPdfs.Box> words) = TestPdfs.OcrScanWithWords(new TestPdfs.ScanSpec(ContentRotation: contentRotation));

            (_, byte[] target) = await OcrAsync(pdf);

            using PigDocument doc = PigDocument.Open(target);
            PigPage page = doc.GetPage(1);
            Assert.Equal(contentRotation == 0 ? 0 : 270, page.Rotation.Value);
            TestPdfs.Box expected = OcrFacts.Displayed(words[0], page.Rotation.Value, TestPdfs.A5Width, TestPdfs.A5Height);
            AssertNear(expected, OcrFacts.PigWordBox(page, TestPdfs.OcrWord), page.Width, page.Height);
        }

        static void AssertNear(TestPdfs.Box expected, TestPdfs.Box found, double width, double height)
        {
            double dx = 0.02 * width, dy = 0.02 * height;
            string Show(TestPdfs.Box b) => $"{b.Left:F1}/{b.Bottom:F1}–{b.Right:F1}/{b.Top:F1}";
            bool near = Math.Abs(expected.Left - found.Left) <= dx && Math.Abs(expected.Right - found.Right) <= dx
                && Math.Abs(expected.Bottom - found.Bottom) <= dy && Math.Abs(expected.Top - found.Top) <= dy;
            Assert.True(near, $"gezeichnet {Show(expected)}, Textebene {Show(found)} (erlaubt {dx:F1} / {dy:F1})");
        }

        [Fact]
        public async Task SharedResourcesAndCropBox_EachPageOwnTextLayer()
        {
            // zwei Seiten, ein gemeinsames Ressourcen-Wörterbuch: jede Seite bekommt ihre eigene Textebene (keine Namen, die sich überschreiben)
            (byte[] pdf, TestPdfs.Box word, TestPdfs.Box crop) = TestPdfs.OcrScanSharedResources();

            (OcrResult r, byte[] target) = await OcrAsync(pdf);

            string[] pages = r.Text.Split('\f');
            Assert.Equal(2, pages.Length);
            Assert.Contains("Rechnungsnummer", pages[0]);
            Assert.Contains("Gutschrift", pages[1]);
            List<string> texts = OcrFacts.PigTexts(target);
            Assert.Contains("Rechnungsnummer", texts[0]);
            Assert.DoesNotContain("Gutschrift", texts[0]);
            Assert.Contains("Gutschrift", texts[1]);
            Assert.DoesNotContain("Rechnungsnummer", texts[1]);
            Assert.Equal(OcrFacts.ImageStreams(pdf), OcrFacts.ImageStreams(target));
            HashSet<string> streams = OcrFacts.AllStreams(target);
            Assert.All(OcrFacts.ContentStreams(pdf), c => Assert.Contains(c, streams));
            Assert.Equal(OcrFacts.Layout(pdf), OcrFacts.Layout(target));
            // die Textebene liegt über dem sichtbaren Bereich (CropBox, deutlich kleiner als die Seite) an der gezeichneten Stelle; PdfPig
            // gibt die Lage ab der Ecke unten links der CropBox an
            using PigDocument doc = PigDocument.Open(target);
            var expected = new TestPdfs.Box(word.Left - crop.Left, word.Bottom - crop.Bottom, word.Right - crop.Left, word.Top - crop.Bottom);
            AssertNear(expected, OcrFacts.PigWordBox(doc.GetPage(1), TestPdfs.OcrWord), crop.Right - crop.Left, crop.Top - crop.Bottom);
        }

        /// <summary>
        /// Die Form der Textebene (Seite der Tesseract-PDF, angezeigte Ausrichtung) deckt den sichtbaren Bereich der Seite genau ab: ihre Ecke
        /// oben links landet auf der Ecke der Seite, die bei der Drehung oben links angezeigt wird, die Ecke unten rechts gegenüber.
        /// </summary>
        [Theory]
        [InlineData(0, 10, 615, 430, 20)]
        [InlineData(90, 10, 20, 430, 615)]
        [InlineData(180, 430, 20, 10, 615)]
        [InlineData(270, 430, 615, 10, 20)]
        public void Placement_FormCoversVisibleArea(int rotate, double topLeftX, double topLeftY, double bottomRightX, double bottomRightY)
        {
            var visible = new PdfRectangle(new XPoint(10, 20), new XPoint(430, 615));   // 420 × 595, nicht im Ursprung
            bool turned = rotate is 90 or 270;
            double w = turned ? 595 : 420, h = turned ? 420 : 595;
            // Tesseract rechnet die Seitengröße aus Bildpunkten zurück: etwas kleiner, nicht im Ursprung zählt nicht
            var form = new PdfRectangle(new XPoint(5, 7), new XPoint(5 + w * 0.999, 7 + h * 0.998));

            double[] m = TextLayerWriter.Placement(visible, rotate, form);

            (double X, double Y) Map(double u, double v) => (m[0] * u + m[2] * v + m[4], m[1] * u + m[3] * v + m[5]);
            AssertPoint((topLeftX, topLeftY), Map(form.X1, form.Y2));
            AssertPoint((bottomRightX, bottomRightY), Map(form.X2, form.Y1));
        }

        static void AssertPoint((double X, double Y) expected, (double X, double Y) actual)
        {
            Assert.True(Math.Abs(expected.X - actual.X) < 1e-6 && Math.Abs(expected.Y - actual.Y) < 1e-6,
                $"erwartet {expected.X}/{expected.Y}, ist {actual.X}/{actual.Y}");
        }
    }
}
