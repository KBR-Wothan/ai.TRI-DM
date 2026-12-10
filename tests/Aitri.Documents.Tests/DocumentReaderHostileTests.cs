using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using SkiaSharp;
using Xunit;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace Aitri.Documents.Tests
{
    /// <summary>
    /// Präparierte Dateien: Zip- und Kompressionsbomben, riesige Seiten und Seitenbäume. Gemessen wird der neu belegte verwaltete Speicher
    /// aller Threads (dieselbe Testklasse, also nie parallel zu anderen Lesetests) und die Dauer.
    /// </summary>
    public sealed partial class DocumentReaderTests
    {
        const long MaxHostileBytes = 64L << 20;
        static readonly TimeSpan MaxHostileTime = TimeSpan.FromSeconds(10);

        const string TooMuchData = "Die Datei enthält zu große Datenmengen, um sie zu lesen.";

        sealed record Measured(DocumentContent? Content, FsException? Error, long Bytes, TimeSpan Time);

        async Task<Measured> Measure(string path, int maxChars = 100, bool images = true)
        {
            GC.Collect();
            long before = GC.GetTotalAllocatedBytes(true);
            var sw = Stopwatch.StartNew();
            DocumentContent? c = null;
            FsException? e = null;
            try { c = await Read(path, maxChars: maxChars, images: images); }
            catch (FsException x) { e = x; }
            sw.Stop();
            var m = new Measured(c, e, GC.GetTotalAllocatedBytes(true) - before, sw.Elapsed);
            TestContext.Current.TestOutputHelper?.WriteLine($"{Path.GetFileName(path)}: {m.Bytes / 1e6:F1} MB, {m.Time.TotalMilliseconds:F0} ms, {e?.Message ?? "gelesen"}");
            return m;
        }

        static void AssertBounded(Measured m)
        {
            Assert.True(m.Bytes < MaxHostileBytes, $"{m.Bytes / 1e6:F0} MB belegt");
            Assert.True(m.Time < MaxHostileTime, $"{m.Time.TotalSeconds:F1} s");
        }

        // ---------- Office ----------

        [Fact]
        public async Task Docx_OneHugeParagraph_StopsAtMaxChars()
        {
            // ein Absatz mit 2 Mio. Läufen (Datei klein, entpackt rund 46 MB XML)
            string path = P("absatz.docx");
            using (var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document))
            {
                MainDocumentPart main = doc.AddMainDocumentPart();
                using var w = new StreamWriter(main.GetStream(FileMode.Create), new UTF8Encoding(false));
                w.Write("<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p>");
                for (int i = 0; i < 2_000_000; i++) w.Write("<w:r><w:t>a</w:t></w:r>");
                w.Write("</w:p></w:body></w:document>");
            }

            Measured m = await Measure(path);

            Assert.Null(m.Error);
            Assert.Equal(new string('a', 100), m.Content!.Text);
            AssertBounded(m);
        }

        [Fact]
        public async Task Docx_TextLargerThanPartLimit_ClearError()
        {
            // ein einziger Textknoten mit mehr Zeichen, als ein Teil haben darf
            string path = P("riesig.docx");
            using (var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document))
            {
                MainDocumentPart main = doc.AddMainDocumentPart();
                using var w = new StreamWriter(main.GetStream(FileMode.Create), new UTF8Encoding(false));
                w.Write("<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>");
                string chunk = new('b', 1_000_000);
                for (long n = 0; n <= DocumentReader.MaxPartChars; n += chunk.Length) w.Write(chunk);
                w.Write("</w:t></w:r></w:p></w:body></w:document>");
            }

            var e = await Assert.ThrowsAsync<FsException>(() => Read(path, maxChars: 100));
            Assert.Equal(FsError.Other, e.Error);
            Assert.Equal(TooMuchData, e.Message);
        }

        [Fact]
        public async Task Docx_Emoji_FallbackReadWhenChoiceHasNoText()
        {
            // wie Word 2016+: Emoji als Symbol (mc:Choice ohne Text) und als Zeichen in der Ersatzfassung
            string path = P("emoji.docx");
            using (var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document))
            {
                MainDocumentPart main = doc.AddMainDocumentPart();
                using var w = new StreamWriter(main.GetStream(FileMode.Create), new UTF8Encoding(false));
                w.Write("""
                    <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"
                      xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                      xmlns:w16se="http://schemas.microsoft.com/office/word/2015/wordml/symex" mc:Ignorable="w16se">
                    <w:body><w:p><w:r><w:t xml:space="preserve">Danke </w:t></w:r><w:r><mc:AlternateContent><mc:Choice Requires="w16se"><w16se:symEx w16se:font="Segoe UI Emoji" w16se:char="1F600"/></mc:Choice><mc:Fallback><w:t>😀</w:t></mc:Fallback></mc:AlternateContent></w:r><w:r><w:t xml:space="preserve"> und Gruss</w:t></w:r></w:p></w:body></w:document>
                    """);
            }

            Assert.Equal("Danke 😀 und Gruss", (await Read(path)).Text);
        }

        [Fact]
        public async Task Xlsx_ManySharedStrings_Bounded()
        {
            // 3 Mio. gemeinsame Zeichenfolgen, die Tabelle braucht nur die erste
            string path = P("zeichenfolgen.xlsx");
            using (var doc = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook))
            {
                WorkbookPart wb = doc.AddWorkbookPart();
                wb.Workbook = new S.Workbook();
                var strings = wb.AddNewPart<SharedStringTablePart>();
                using (var w = new StreamWriter(strings.GetStream(FileMode.Create), new UTF8Encoding(false)))
                {
                    w.Write("<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><si><t>Erste Zeichenfolge</t></si>");
                    for (int i = 0; i < 3_000_000; i++) w.Write("<si><t>x</t></si>");
                    w.Write("</sst>");
                }
                WorksheetPart ws = wb.AddNewPart<WorksheetPart>();
                ws.Worksheet = new S.Worksheet(new S.SheetData(new S.Row(
                    new S.Cell { CellReference = "A1", DataType = S.CellValues.SharedString, CellValue = new S.CellValue("0") },
                    new S.Cell { CellReference = "B1", DataType = S.CellValues.SharedString, CellValue = new S.CellValue("2999999") })));
                wb.Workbook.AppendChild(new S.Sheets(new S.Sheet { Id = wb.GetIdOfPart(ws), SheetId = 1, Name = "Blatt" }));
            }

            Measured m = await Measure(path);

            Assert.Null(m.Error);
            Assert.Contains("Erste Zeichenfolge", m.Content!.Text);
            AssertBounded(m);
        }

        [Fact]
        public async Task Docx_TextBox_ReadOnce()
        {
            // Textfeld wie von Word: bevorzugte Fassung (wps) und Ersatzfassung (VML) mit demselben Text
            string path = P("textfeld.docx");
            using (var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document))
            {
                MainDocumentPart main = doc.AddMainDocumentPart();
                using var w = new StreamWriter(main.GetStream(FileMode.Create), new UTF8Encoding(false));
                w.Write("""
                    <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"
                      xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                      xmlns:wp="http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing"
                      xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"
                      xmlns:wps="http://schemas.microsoft.com/office/word/2010/wordprocessingShape"
                      xmlns:v="urn:schemas-microsoft-com:vml" mc:Ignorable="wps">
                    <w:body><w:p><w:r><w:t>Vor dem Feld</w:t></w:r><w:r><mc:AlternateContent>
                      <mc:Choice Requires="wps"><w:drawing><wp:anchor><a:graphic><a:graphicData uri="http://schemas.microsoft.com/office/word/2010/wordprocessingShape">
                        <wps:wsp><wps:txbx><w:txbxContent><w:p><w:r><w:t>Absender im Textfeld</w:t></w:r></w:p></w:txbxContent></wps:txbx></wps:wsp>
                      </a:graphicData></a:graphic></wp:anchor></w:drawing></mc:Choice>
                      <mc:Fallback><w:pict><v:shape><v:textbox><w:txbxContent><w:p><w:r><w:t>Absender im Textfeld</w:t></w:r></w:p></w:txbxContent></v:textbox></v:shape></w:pict></mc:Fallback>
                    </mc:AlternateContent></w:r><w:r><w:t>Nach dem Feld</w:t></w:r></w:p></w:body></w:document>
                    """);
            }

            string text = (await Read(path)).Text;

            Assert.Equal(1, Occurrences(text, "Absender im Textfeld"));
            Assert.Contains("Vor dem Feld", text);
            Assert.Contains("Nach dem Feld", text);
        }

        static int Occurrences(string text, string part)
        {
            int n = 0;
            for (int i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + part.Length, StringComparison.Ordinal)) n++;
            return n;
        }

        // ---------- PDF ----------

        [Theory]
        [InlineData("FlateDecode")]
        [InlineData("LZWDecode")]
        [InlineData("RunLengthDecode")]
        public async Task Pdf_CompressionBomb_ClearError(string filter)
        {
            byte[] encoded = filter switch
            {
                "FlateDecode" => TestPdfs.Flate(Enumerable.Repeat((byte)' ', 1 << 20).ToArray(), 100),   // 100 MB Leerzeichen
                "LZWDecode" => TestPdfs.LzwBomb(100_000),                                                  // rund 370 MB
                _ => TestPdfs.RunLengthBomb(1_000_000),                                                    // 128 MB
            };
            string path = Write("bombe.pdf", TestPdfs.EncodedContent(filter, encoded));

            Measured m = await Measure(path);

            Assert.Equal(TooMuchData, m.Error?.Message);
            AssertBounded(m);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Pdf_PageWithMillionsOfLetters_ClearError(bool compressed)
        {
            // eine Seite mit 2 Mio. Zeichen (komprimiert 2,5 KB) bzw. 1 Mio. Zeichen ohne Filter
            string letters = new('a', compressed ? 2_000_000 : 1_000_000);
            string content = $"BT /F1 12 Tf 40 780 Td ({letters}) Tj ET";
            byte[] pdf = compressed
                ? TestPdfs.EncodedContent("FlateDecode", TestPdfs.Flate(Encoding.Latin1.GetBytes(content), 1))
                : TestPdfs.OnePage(content, "/Font << /F1 5 0 R >>");
            string path = Write("zeichen.pdf", pdf);

            Measured m = await Measure(path);

            Assert.Equal(TooMuchData, m.Error?.Message);
            AssertBounded(m);
        }

        [Fact]
        public async Task Pdf_HugePageTree_ClearError()
        {
            // 6 MB, 1 Mio. Verweise auf dieselbe Seite
            string path = Write("seiten.pdf", TestPdfs.ManyPages(1_000_000));

            Measured m = await Measure(path);

            Assert.Equal(TooMuchData, m.Error?.Message);
            AssertBounded(m);
        }

        [Fact]
        public void RenderSize_AtMost1600_EvenForAbsurdPages()
        {
            Assert.Equal((621, 875), DocumentReader.RenderSize(298, 420));        // A6: 150 dpi
            Assert.Equal((1131, 1600), DocumentReader.RenderSize(595, 842));      // A4: verkleinert
            Assert.Equal((1600, 1600), DocumentReader.RenderSize(400_000, 400_000));
            Assert.Equal((1600, 1), DocumentReader.RenderSize(3_000_000, 10));
            Assert.Throws<InvalidDataException>(() => DocumentReader.RenderSize(0, 842));
            Assert.Throws<InvalidDataException>(() => DocumentReader.RenderSize(double.NaN, 842));
        }

        [Fact]
        public async Task Pdf_HugePage_RenderedAtMost1600()
        {
            // 556 Byte, Seite 400.000 × 400.000 pt, schwarzer Balken oben
            string path = Write("riesenseite.pdf", TestPdfs.OnePage("0 0 0 rg 0 300000 400000 100000 re f", "", "0 0 400000 400000"));

            Measured m = await Measure(path);

            Assert.Null(m.Error);
            using SKBitmap bmp = SKBitmap.Decode(Assert.Single(m.Content!.PageImages));
            Assert.Equal(1600, bmp.Width);
            Assert.Equal(1600, bmp.Height);
            Assert.True(bmp.GetPixel(800, 100).Red < 64);
            Assert.True(bmp.GetPixel(800, 1200).Red > 192);
            AssertBounded(m);
        }

        [Fact]
        public async Task Pdf_UnreadableForPdfPig_RenderedByPdfium()
        {
            // Schrift ohne /FirstChar: PdfPig scheitert an der Seite, PDFium zeichnet sie (schwarzer Balken oben)
            const string broken = "/Font << /F1 << /Type /Font /Subtype /TrueType /BaseFont /X /FontDescriptor << /FontFile2 3 0 R >> >> >>";
            string path = Write("pdfpig.pdf", TestPdfs.Pages(("BT /F1 12 Tf 40 780 Td (Hallo) Tj ET 0 0 0 rg 0 700 595 142 re f", broken)));

            DocumentContent c = await Read(path);

            Assert.True(c.TextLayerMissing);
            using (SKBitmap bmp = SKBitmap.Decode(Assert.Single(c.PageImages)))
            {
                Assert.True(bmp.GetPixel(bmp.Width / 2, 20).Red < 64);
                Assert.True(bmp.GetPixel(bmp.Width / 2, bmp.Height / 2).Red > 192);
            }
            // ohne Wunsch nach Bildern: kein Text, keine Bilder, aber auch kein Fehler
            DocumentContent none = await Read(path, images: false);
            Assert.True(none.TextLayerMissing);
            Assert.Empty(none.PageImages);

            // eine kaputte Seite verwirft nicht die übrigen
            string mixed = Write("gemischt.pdf", TestPdfs.Pages(
                ("BT /F1 12 Tf 40 780 Td (Hallo) Tj ET", broken),
                ("BT /F1 12 Tf 40 780 Td (Rechnung der Muster GmbH vom 3. Mai 2026 ueber 120 Euro, zahlbar bis Ende Mai) Tj ET", "/Font << /F1 3 0 R >>")));
            DocumentContent m = await Read(mixed);
            Assert.Contains("Rechnung der Muster GmbH", m.Text);
            Assert.False(m.TextLayerMissing);
            Assert.Equal(2, m.PagesTotal);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Pdf_FakeCount_HugePageTree_ClearError(bool indirect)
        {
            // 1 Mio. Verweise, /Count behauptet 1 (PDFium glaubt /Count); das Kids-Feld direkt oder als eigenes Objekt
            string path = Write("count.pdf", TestPdfs.ManyPages(1_000_000, count: 1, indirect: indirect));

            Measured m = await Measure(path);

            Assert.Equal(TooMuchData, m.Error?.Message);
            AssertBounded(m);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Pdf_PageTreeInObjectStream_ClearError(bool compressed)
        {
            // ein ordentlicher Seitenbaum im Objektstrom wird gelesen …
            DocumentContent small = await Read(Write("objstm-klein.pdf", TestPdfs.PageTreeInObjectStream(3, compressed)));
            Assert.Equal(3, small.PagesTotal);

            // … einer mit 1 Mio. Verweisen nicht
            Measured m = await Measure(Write("objstm.pdf", TestPdfs.PageTreeInObjectStream(1_000_000, compressed)));

            Assert.Equal(TooMuchData, m.Error?.Message);
            AssertBounded(m);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        public async Task Pdf_FormCalledManyTimes_ClearError(int levels)
        {
            // ein Formular mit 1.000 Zeichen 2.000-mal aufgerufen; verschachtelt: 100 × 100 Aufrufe eines Formulars mit 200 Zeichen
            byte[] pdf = levels == 1
                ? TestPdfs.Forms(Repeat("q /Fm1 Do Q\n", 2_000), Text(1_000))
                : TestPdfs.Forms(Repeat("q /Fm1 Do Q\n", 100), Repeat("q /Fm2 Do Q\n", 100), Text(200));
            Measured m = await Measure(Write("formular.pdf", pdf));

            Assert.Equal(TooMuchData, m.Error?.Message);
            AssertBounded(m);

            // ein Formular, das ein paar Mal aufgerufen wird, liefert seinen Text
            DocumentContent ok = await Read(Write("formular-ok.pdf", TestPdfs.Forms(Repeat("q /Fm1 Do Q\n", 3), Text(60))));
            Assert.Contains(new string('a', 60), ok.Text);
        }

        static string Repeat(string s, int n) => string.Concat(Enumerable.Repeat(s, n));

        static string Text(int letters) => $"BT /F1 1 Tf 0 0 Td ({new string('a', letters)}) Tj ET";

        [Fact]
        public async Task Pdf_LzwFontProgram_BoundedMemory()
        {
            // Schriftprogramm aus 4 Mio. LZW-Einzelzeichen (6 MB): PdfPigs eigene Tabelle legte je Code einen Eintrag an
            Measured m = await Measure(Write("lzw-schrift.pdf", TestPdfs.LzwFont(4_000_000)));

            AssertBounded(m);
        }

        [Fact]
        public void Lzw_SameOutputAsPdfPig()
        {
            var empty = new UglyToad.PdfPig.Tokens.DictionaryToken(
                new System.Collections.Generic.Dictionary<UglyToad.PdfPig.Tokens.NameToken, UglyToad.PdfPig.Tokens.IToken>());
            foreach (byte[] input in new[] { TestPdfs.LzwBomb(1_000), TestPdfs.LzwLiterals(10_000), TestPdfs.LzwBomb(10) })
            {
                byte[] expected = new UglyToad.PdfPig.Filters.LzwFilter().Decode(input.ToArray(), empty, UglyToad.PdfPig.Filters.DefaultFilterProvider.Instance, 0).ToArray();
                Assert.Equal(expected, Lzw.Decode(input, null, long.MaxValue));
            }
            Assert.Null(Lzw.Decode(TestPdfs.LzwBomb(1_000), null, 1_000));   // Grenze
        }

        [Fact]
        public async Task Pdf_OnePageOverBudget_OtherPagesRead()
        {
            // Seite 1 eine Rechnung, Seite 2 mit 2,2 MB Pfaden (über dem Budget einer Seite)
            string paths = Repeat("10 10 m 20 20 l S\n", 2_200_000 / 18);
            string path = Write("zwei.pdf", TestPdfs.Pages(
                ("BT /F1 12 Tf 40 780 Td (Rechnung der Muster GmbH vom 3. Mai 2026 ueber 120 Euro, zahlbar bis Ende Mai) Tj ET", "/Font << /F1 3 0 R >>"),
                (paths, "")));

            Measured m = await Measure(path, maxChars: IDocumentReader.DefaultMaxChars);

            Assert.Null(m.Error);
            Assert.Contains("Rechnung der Muster GmbH", m.Content!.Text);
            Assert.False(m.Content.TextLayerMissing);
            Assert.Equal(2, m.Content.PagesTotal);
            AssertBounded(m);
        }

        [Fact]
        public async Task Pdf_PdfiumMissing_TextRead_ImagesClearError()
        {
            var reader = new DocumentReader(_fs) { SimulateMissingPdfium = true };
            Task<DocumentContent> ReadWithout(string path) => reader.ReadAsync(path, 5, IDocumentReader.DefaultMaxChars, true, TestContext.Current.CancellationToken);

            // Text kommt weiter über PdfPig
            string text = Write("ohne-pdfium.pdf", TestPdfs.Pages(
                ("BT /F1 12 Tf 40 780 Td (Rechnung der Muster GmbH vom 3. Mai 2026 ueber 120 Euro, zahlbar bis Ende Mai) Tj ET", "/Font << /F1 3 0 R >>")));
            DocumentContent c = await ReadWithout(text);
            Assert.Contains("Rechnung der Muster GmbH", c.Text);
            Assert.Equal(1, c.PagesTotal);

            // Seitenbilder wären nötig: klare Meldung statt „beschädigt“
            string scan = Write("ohne-pdfium-scan.pdf", TestPdfs.OnePage("0 0 0 rg 0 700 595 142 re f", ""));
            var e = await Assert.ThrowsAsync<FsException>(() => ReadWithout(scan));
            Assert.Equal("Seitenbilder sind nicht möglich: die PDF-Bibliothek PDFium fehlt.", e.Message);

            // die Seitenzahl begrenzt auch ohne PDFium-Vorprüfung
            string tree = Write("ohne-pdfium-baum.pdf", TestPdfs.ManyPages(1_000_000, count: 1));
            Assert.Equal(TooMuchData, (await Assert.ThrowsAsync<FsException>(() => ReadWithout(tree))).Message);
        }

        // ---------- Bilder ----------

        [Fact]
        public async Task Image_LargeJpeg_DecodedScaledDown()
        {
            // Kopf eines Kamerafotos mit 8000 × 7000 (56 Mio. Bildpunkte): verkleinert dekodiert (1/4) liegt es unter der Grenze
            byte[] jpeg = Jpeg(Bitmap(64, 56, (c, w, h) => c.DrawRect(0, 0, w, h / 2f, Black)));
            string path = Write("kamera.jpg", WithJpegSize(jpeg, 8000, 7000));

            using SKBitmap bmp = DecodePng(Assert.Single((await Read(path)).PageImages));

            Assert.Equal(1600, bmp.Width);
            Assert.Equal(1400, bmp.Height);
        }

        [Fact]
        public async Task Image_ProgressiveJpeg_CheckedAgainstOriginalSize()
        {
            // 600 Byte, progressiv mit 20000 × 20000: libjpeg legt vor der Verkleinerung den vollen Koeffizientenpuffer an (1,2 GB)
            byte[] jpeg = Jpeg(Bitmap(64, 56, (c, w, h) => c.DrawRect(0, 0, w, h / 2f, Black)));
            string path = Write("progressiv.jpg", WithJpegSize(jpeg, 20000, 20000, progressive: true));

            var e = await Assert.ThrowsAsync<FsException>(() => Read(path));

            Assert.Equal("Bild zu groß zum Lesen (20000 × 20000 Bildpunkte)", e.Message);
            // ein großes Foto ohne „progressiv“ wird weiter verkleinert dekodiert (Image_LargeJpeg_DecodedScaledDown)
        }

        /// <summary>
        /// Setzt Breite und Höhe im SOF-Kopf (Daten bleiben die eines kleinen Bildes: das Dekodieren endet „unvollständig“); mit
        /// <paramref name="progressive"/> wird aus dem SOF0 ein SOF2 (progressiv).
        /// </summary>
        static byte[] WithJpegSize(byte[] jpeg, int width, int height, bool progressive = false)
        {
            byte[] b = (byte[])jpeg.Clone();
            for (int i = 2; i + 9 < b.Length;)
            {
                if (b[i] != 0xFF) break;
                int marker = b[i + 1], length = b[i + 2] << 8 | b[i + 3];
                if (marker is 0xC0 or 0xC1 or 0xC2)
                {
                    if (progressive) b[i + 1] = 0xC2;
                    b[i + 5] = (byte)(height >> 8); b[i + 6] = (byte)height;
                    b[i + 7] = (byte)(width >> 8); b[i + 8] = (byte)width;
                    return b;
                }
                i += 2 + length;
            }
            throw new InvalidOperationException("kein SOF");
        }

        [Fact]
        public async Task Image_TooManyPixels_ClearError()
        {
            // gültiger PNG-Kopf mit 8000 × 7000 Bildpunkten (56 Mio.) – abgelehnt, bevor dekodiert wird
            byte[] png = Png(10, 10, (c, w, h) => { });
            byte[] big = WithPngSize(png, 8000, 7000);
            string path = Write("gross.png", big);

            var e = await Assert.ThrowsAsync<FsException>(() => Read(path));

            Assert.Equal("Bild zu groß zum Lesen (8000 × 7000 Bildpunkte)", e.Message);
        }

        /// <summary>Setzt Breite und Höhe im IHDR-Block und rechnet dessen Prüfsumme neu.</summary>
        static byte[] WithPngSize(byte[] png, int width, int height)
        {
            byte[] b = (byte[])png.Clone();
            // Signatur (8), Länge (4), "IHDR" (4), Breite (4), Höhe (4), …, CRC über Typ und Daten (17 Byte) ab Position 12
            void Put(int at, uint v) { b[at] = (byte)(v >> 24); b[at + 1] = (byte)(v >> 16); b[at + 2] = (byte)(v >> 8); b[at + 3] = (byte)v; }
            Put(16, (uint)width);
            Put(20, (uint)height);
            Put(29, Crc32(b.AsSpan(12, 17)));
            return b;
        }

        static uint Crc32(ReadOnlySpan<byte> data)
        {
            uint crc = 0xFFFFFFFF;
            foreach (byte x in data)
            {
                crc ^= x;
                for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
            return ~crc;
        }

        // ---------- Runde 3: Grenzen im Prozess (linear, Summen, Puffer) ----------

        [Fact]
        public async Task Pdf_KidsWithoutEnd_LinearScan()
        {
            // 350 KB: 50.000-mal „/Kids [“ ohne schließende Klammer – die Prüfung des Seitenbaums zählte jedes Mal bis zum Dateiende
            string path = Write("kids-ohne-ende.pdf", TestPdfs.RepeatedInStream("/Kids [", 50_000));

            Measured m = await Measure(path);

            Assert.Equal(TooMuchData, m.Error?.Message);
            AssertFast(m);
        }

        [Fact]
        public async Task Pdf_StreamKeywordRepeated_LinearScan()
        {
            // 2,8 MB: ein Datenstrom aus 400.000-mal „ stream“ – jede Fundstelle las das Wörterbuch ab „obj“ neu
            string path = Write("stream-stream.pdf", TestPdfs.RepeatedInStream(" stream", 400_000));

            Measured m = await Measure(path, maxChars: IDocumentReader.DefaultMaxChars);

            Assert.Null(m.Error);
            Assert.Contains("Rechnung der Muster GmbH", m.Content!.Text);
            AssertFast(m);
        }

        [Fact]
        public async Task Pdf_SharedToUnicodeManyFonts_SummedPerPage()
        {
            // 300 Schriften mit derselben 1,2-MB-CMap: PdfPig dekodiert und liest sie für jede Schrift neu (3.000 Schriften: 8,8 GB)
            string path = Write("cmaps.pdf", TestPdfs.SharedToUnicode(300));

            Measured m = await Measure(path);

            Assert.Equal(TooMuchData, m.Error?.Message);   // die einzige Seite ist zu groß, sonst gibt es nichts
            AssertBounded(m);
        }

        [Theory]
        [InlineData("LZWDecode")]
        [InlineData("FlateDecode")]
        public async Task Pdf_PredictorRowLongerThanData_BoundedMemory(string filter)
        {
            // 1 KB: /Columns 60.000.000 bei 4 Farben – eine Zeile von 240 MB für 40 Byte Daten
            string path = Write("praediktor.pdf", TestPdfs.PredictorColumns(filter, 60_000_000));

            Measured m = await Measure(path);

            if (filter == "LZWDecode")
            {
                // eigener Decoder: die eine (unvollständige) Zeile wird wie bisher gelesen, nur ohne den riesigen Puffer
                Assert.Null(m.Error);
                Assert.Contains("Hallo Welt", m.Content!.Text);
            }
            else Assert.Equal(TooMuchData, m.Error?.Message);   // PdfPigs Prädiktor legte die Zeile an: der Strom gilt als zu groß
            AssertBounded(m);
        }

        /// <summary>Wie <see cref="AssertBounded"/>, aber höchstens 3 s (eine Prüfung, die linear in der Dateigröße ist).</summary>
        static void AssertFast(Measured m)
        {
            AssertBounded(m);
            Assert.True(m.Time < TimeSpan.FromSeconds(3), $"{m.Time.TotalSeconds:F1} s");
        }
    }
}
