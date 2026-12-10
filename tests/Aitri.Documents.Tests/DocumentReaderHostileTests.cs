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

        // ---------- Bilder ----------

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
    }
}
