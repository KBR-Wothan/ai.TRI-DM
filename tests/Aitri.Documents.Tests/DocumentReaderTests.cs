using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using SkiaSharp;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;
using S = DocumentFormat.OpenXml.Spreadsheet;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace Aitri.Documents.Tests
{
    [SupportedOSPlatform("windows")]
    public sealed partial class DocumentReaderTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "aitri-test-" + Guid.NewGuid().ToString("N"));
        readonly TrackingFs _fs = new();
        readonly DocumentReader _reader = new();

        public DocumentReaderTests() => Directory.CreateDirectory(_dir);

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        string P(string name) => Path.Combine(_dir, name);

        string Write(string name, byte[] content)
        {
            File.WriteAllBytes(P(name), content);
            return P(name);
        }

        /// <summary>
        /// Liest im Prozess wie der Leseprozess, nachdem ai.TRI die Datei geholt hat: ohne Lesen, was sich ohne Lesen sagen lässt; sonst die
        /// Datei über das Dateisystem (<see cref="IsolatedDocumentReader.Load"/>, Ruling R31) und den Inhalt mit <see cref="DocumentReader"/>.
        /// </summary>
        async Task<DocumentContent> Read(string path, int maxPages = 5, int maxChars = IDocumentReader.DefaultMaxChars, bool images = true,
            DocumentReader? reader = null, CancellationToken? ct = null)
        {
            CancellationToken token = ct ?? TestContext.Current.CancellationToken;
            if (DocumentReader.WithoutReading(path, images) is { } nothing) return nothing;
            byte[] content = IsolatedDocumentReader.Load(_fs, path, maxChars, token);
            return await (reader ?? _reader).ReadAsync(new MemoryStream(content), path, maxPages, maxChars, images, token);
        }

        /// <summary>Jede Datei wurde über das Dateisystem geöffnet und danach wieder geschlossen.</summary>
        void AssertReadAndClosed()
        {
            Assert.True(_fs.Opened > 0, "über IFileSystem.OpenRead gelesen");
            Assert.True(_fs.AllClosed, "Datei wieder geschlossen");
        }

        // ---------- PDF ----------

        [Fact]
        public async Task Pdf_WithText_FirstPages()
        {
            var b = new PdfDocumentBuilder();
            var font = b.AddStandard14Font(Standard14Font.Helvetica);
            for (int i = 1; i <= 4; i++)
            {
                var page = b.AddPage(PageSize.A4);
                page.AddText($"Seite {i}: Rechnung der Muster GmbH vom 3. Mai 2026", 12, new PdfPoint(40, 780), font);
                page.AddText($"Betrag {i}00 Euro, zahlbar innerhalb von 14 Tagen", 12, new PdfPoint(40, 760), font);
            }
            string path = Write("text.pdf", b.Build());

            DocumentContent c = await Read(path, maxPages: 2);

            Assert.Contains("Seite 1: Rechnung der Muster GmbH", c.Text);
            Assert.Contains("Betrag 200 Euro", c.Text);
            Assert.DoesNotContain("Seite 3", c.Text);
            Assert.Equal(4, c.PagesTotal);
            Assert.False(c.TextLayerMissing);
            Assert.Empty(c.PageImages);
            AssertReadAndClosed();
        }

        [Fact]
        public async Task Pdf_ScanWithoutText_ImagesRendered_Max2()
        {
            // drei Seiten nur mit Bild: A4, A6, A4 (keine Textebene)
            byte[] scan = Png(400, 560, (canvas, w, h) => canvas.DrawRect(0, 0, w, h / 4f, Black));
            var b = new PdfDocumentBuilder();
            foreach ((double w, double h) in new[] { (595.0, 842.0), (298.0, 420.0), (595.0, 842.0) })
            {
                var page = b.AddPage(w, h);
                page.AddPng(scan, new PdfRectangle(0, 0, w, h));
            }
            string path = Write("scan.pdf", b.Build());

            DocumentContent c = await Read(path);

            Assert.True(c.TextLayerMissing);
            Assert.Equal(3, c.PagesTotal);
            Assert.Equal(2, c.PageImages.Count);
            using SKBitmap a4 = DecodePng(c.PageImages[0]);
            using SKBitmap a6 = DecodePng(c.PageImages[1]);
            // A4 mit 150 dpi wäre 1240 × 1754: auf höchstens 1.600 Bildpunkte verkleinert
            Assert.InRange(a4.Height, 1500, DocumentReader.MaxImageSide);
            Assert.InRange(a4.Width, 1000, 1200);
            // A6 passt: 150 dpi (298 pt → 621 Bildpunkte)
            Assert.InRange(a6.Width, 618, 624);
            Assert.InRange(a6.Height, 872, 878);
            // wirklich gezeichnet: oben schwarz, unten weiß
            Assert.True(a4.GetPixel(a4.Width / 2, a4.Height / 10).Red < 64);
            Assert.True(a4.GetPixel(a4.Width / 2, a4.Height * 3 / 4).Red > 192);
            AssertReadAndClosed();

            // ohne Wunsch nach Bildern: keine Bilder, aber als Scan erkannt
            DocumentContent noImages = await Read(path, images: false);
            Assert.True(noImages.TextLayerMissing);
            Assert.Empty(noImages.PageImages);

            // höchstens maxPages Seiten auch als Bild
            DocumentContent onePage = await Read(path, maxPages: 1);
            Assert.Single(onePage.PageImages);
        }

        [Fact]
        public async Task Pdf_MissingFont_RestOfTextRead()
        {
            // eine Schrift fehlt (kaputte PDF aus einem Programm): der lesbare Text kommt trotzdem
            string path = Write("schrift.pdf", TestPdfs.MissingFont("Rechnung der Muster GmbH vom 3. Mai 2026 ueber 120 Euro, zahlbar bis Ende Mai"));

            DocumentContent c = await Read(path);

            Assert.Contains("Rechnung der Muster GmbH", c.Text);
            Assert.False(c.TextLayerMissing);
        }

        // ---------- Office ----------

        [Fact]
        public async Task Docx_Xlsx_Text()
        {
            string docx = P("brief.docx");
            using (var doc = WordprocessingDocument.Create(docx, WordprocessingDocumentType.Document))
            {
                MainDocumentPart main = doc.AddMainDocumentPart();
                HeaderPart header = main.AddNewPart<HeaderPart>();
                header.Header = new W.Header(new W.Paragraph(new W.Run(new W.Text("Absender AG, Hauptstraße 1"))));
                main.Document = new W.Document(new W.Body(
                    new W.Paragraph(new W.Run(new W.Text("Kündigung des Vertrags 4711"))),
                    new W.Table(new W.TableRow(new W.TableCell(new W.Paragraph(new W.Run(new W.Text("Zelle in Tabelle")))))),
                    new W.Paragraph(new W.Run(new W.Text("Mit freundlichen ")), new W.Run(new W.Text("Grüßen"))),
                    // ein Lauf nur mit Leerzeichen (wie Word ihn oft schreibt) trennt die Wörter
                    new W.Paragraph(new W.Run(new W.Text("Ende")), new W.Run(new W.Text(" ")), new W.Run(new W.Text("gut"))),
                    new W.SectionProperties(new W.HeaderReference { Type = W.HeaderFooterValues.Default, Id = main.GetIdOfPart(header) })));
            }

            DocumentContent d = await Read(docx);

            Assert.Contains("Absender AG, Hauptstraße 1", d.Text);
            Assert.Contains("Kündigung des Vertrags 4711", d.Text);
            Assert.Contains("Zelle in Tabelle", d.Text);
            Assert.Contains("Mit freundlichen Grüßen", d.Text);
            Assert.Contains("Ende gut", d.Text);
            Assert.True(d.Text.IndexOf("Kündigung", StringComparison.Ordinal) < d.Text.IndexOf("Mit freundlichen", StringComparison.Ordinal));
            Assert.Equal(1, d.PagesTotal);
            Assert.False(d.TextLayerMissing);
            Assert.Empty(d.PageImages);

            string xlsx = P("liste.xlsx");
            using (var doc = SpreadsheetDocument.Create(xlsx, SpreadsheetDocumentType.Workbook))
            {
                WorkbookPart wb = doc.AddWorkbookPart();
                wb.Workbook = new S.Workbook();
                var strings = wb.AddNewPart<SharedStringTablePart>();
                strings.SharedStringTable = new S.SharedStringTable(new S.SharedStringItem(new S.Text("Stromrechnung Stadtwerke")));
                var sheets = wb.Workbook.AppendChild(new S.Sheets());
                string[] names = { "Januar", "Februar", "März" };
                for (int i = 0; i < names.Length; i++)
                {
                    WorksheetPart ws = wb.AddNewPart<WorksheetPart>();
                    ws.Worksheet = new S.Worksheet(new S.SheetData(
                        new S.Row(
                            new S.Cell { CellReference = "A1", DataType = S.CellValues.SharedString, CellValue = new S.CellValue("0") },
                            new S.Cell { CellReference = "B1", DataType = S.CellValues.InlineString, InlineString = new S.InlineString(new S.Text("Blatt " + names[i])) }),
                        new S.Row(new S.Cell { CellReference = "A2", CellValue = new S.CellValue("1234.5") })));
                    sheets.Append(new S.Sheet { Id = wb.GetIdOfPart(ws), SheetId = (uint)(i + 1), Name = names[i] });
                }
            }

            DocumentContent x = await Read(xlsx, maxPages: 2);

            Assert.Contains("Stromrechnung Stadtwerke", x.Text);
            Assert.Contains("Blatt Januar", x.Text);
            Assert.Contains("Blatt Februar", x.Text);
            Assert.DoesNotContain("Blatt März", x.Text);
            Assert.Contains("1234.5", x.Text);
            Assert.Equal(3, x.PagesTotal);
            Assert.Empty(x.PageImages);
            AssertReadAndClosed();
        }

        [Fact]
        public async Task Pptx_SlidesText()
        {
            string pptx = P("vortrag.pptx");
            using (var doc = PresentationDocument.Create(pptx, PresentationDocumentType.Presentation))
            {
                PresentationPart pp = doc.AddPresentationPart();
                var ids = new P.SlideIdList();
                uint id = 256;
                foreach (string text in new[] { "Erste Folie Jahresbericht", "Zweite Folie Zahlen", "Dritte Folie Ausblick" })
                {
                    SlidePart sp = pp.AddNewPart<SlidePart>();
                    sp.Slide = new P.Slide(new P.CommonSlideData(new P.ShapeTree(new P.Shape(
                        new P.TextBody(new A.BodyProperties(), new A.Paragraph(new A.Run(new A.Text(text))))))));
                    ids.Append(new P.SlideId { Id = id++, RelationshipId = pp.GetIdOfPart(sp) });
                }
                pp.Presentation = new P.Presentation(ids);
            }

            DocumentContent c = await Read(pptx, maxPages: 2);

            Assert.Contains("Erste Folie Jahresbericht", c.Text);
            Assert.Contains("Zweite Folie Zahlen", c.Text);
            Assert.DoesNotContain("Dritte Folie", c.Text);
            Assert.Equal(3, c.PagesTotal);
            AssertReadAndClosed();
        }

        // ---------- Text ----------

        [Fact]
        public async Task Txt_EncodingDetected()
        {
            const string text = "Grüße aus Köln – Straße, Maß und Fuß";
            string utf8 = Write("utf8.txt", new UTF8Encoding(false).GetBytes(text));
            string utf8Bom = Write("utf8bom.md", Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray());
            string utf16 = Write("utf16.csv", Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray());
            string ansi = Write("ansi.txt", EncodingDetector.Windows1252.GetBytes("Grüße aus Köln, Straße"));

            Assert.Equal(text, (await Read(utf8)).Text);
            Assert.Equal(text, (await Read(utf8Bom)).Text);
            Assert.Equal(text, (await Read(utf16)).Text);
            DocumentContent a = await Read(ansi);
            Assert.Equal("Grüße aus Köln, Straße", a.Text);
            Assert.Equal(1, a.PagesTotal);
            Assert.False(a.TextLayerMissing);
            Assert.Empty(a.PageImages);
            AssertReadAndClosed();
        }

        [Fact]
        public async Task Truncated_ToMaxChars()
        {
            string txt = Write("lang.txt", Encoding.UTF8.GetBytes(new string('a', 30_000)));
            Assert.Equal(IDocumentReader.DefaultMaxChars, (await Read(txt)).Text.Length);
            Assert.Equal(100, (await Read(txt, maxChars: 100)).Text.Length);

            // kein halbes Zeichen am Ende: ein Ersatzpaar (Emoji) wird nicht getrennt
            string emoji = Write("emoji.txt", Encoding.UTF8.GetBytes("ab\U0001F600cd"));
            Assert.Equal("ab", (await Read(emoji, maxChars: 3)).Text);

            string docx = P("lang.docx");
            using (var doc = WordprocessingDocument.Create(docx, WordprocessingDocumentType.Document))
            {
                MainDocumentPart main = doc.AddMainDocumentPart();
                main.Document = new W.Document(new W.Body(Enumerable.Range(0, 2_000)
                    .Select(i => new W.Paragraph(new W.Run(new W.Text($"Absatz {i} mit etwas Text zum Füllen der Seite"))))));
            }
            DocumentContent d = await Read(docx, maxChars: 5_000);
            Assert.Equal(5_000, d.Text.Length);
            Assert.StartsWith("Absatz 0 mit", d.Text);
            AssertReadAndClosed();
        }

        // ---------- Bilder ----------

        [Fact]
        public async Task Image_ScaledPng()
        {
            string wide = Write("breit.png", Png(4000, 1000, (c, w, h) => c.DrawRect(0, 0, w / 2f, h, Black)));
            string tall = Write("hoch.jpg", Jpeg(Bitmap(1000, 3000, (c, w, h) => c.DrawRect(0, 0, w, h / 2f, Black))));
            string small = Write("klein.png", Png(100, 50, (c, w, h) => { }));

            DocumentContent a = await Read(wide);
            Assert.Equal(1, a.PagesTotal);
            Assert.True(a.TextLayerMissing);
            Assert.Equal("", a.Text);
            using (SKBitmap bmp = DecodePng(Assert.Single(a.PageImages)))
            {
                Assert.Equal(1600, bmp.Width);
                Assert.Equal(400, bmp.Height);
                Assert.True(bmp.GetPixel(100, 200).Red < 64);
                Assert.True(bmp.GetPixel(1500, 200).Red > 192);
            }
            using (SKBitmap bmp = DecodePng(Assert.Single((await Read(tall)).PageImages)))
            {
                Assert.Equal(533, bmp.Width);
                Assert.Equal(1600, bmp.Height);
            }
            using (SKBitmap bmp = DecodePng(Assert.Single((await Read(small)).PageImages)))
            {
                Assert.Equal(100, bmp.Width);
                Assert.Equal(50, bmp.Height);
            }
            // ohne Wunsch nach Bildern: nichts zu senden
            Assert.Empty((await Read(wide, images: false)).PageImages);
            AssertReadAndClosed();
        }

        /// <summary>
        /// Ein Bild, dessen PNG über der Grenze der KI-Anbieter läge (Rauschen lässt sich kaum packen), wird stufenweise verkleinert, bis es
        /// passt (Ruling R33).
        /// </summary>
        [Fact]
        public async Task Image_OverProviderLimit_ShrunkStepwise()
        {
            var random = new Random(16);
            using var noise = new SKBitmap(new SKImageInfo(1600, 1600, SKColorType.Rgba8888, SKAlphaType.Opaque));
            var pixels = new byte[1600 * 1600 * 4];
            random.NextBytes(pixels);
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            System.Runtime.InteropServices.Marshal.Copy(pixels, 0, noise.GetPixels(), pixels.Length);
            byte[] source;
            using (SKData data = noise.Encode(SKEncodedImageFormat.Png, 100)) source = data.ToArray();
            Assert.True(source.Length > IDocumentReader.MaxImageBytes, "Ausgangsbild über der Grenze");

            byte[] png = Assert.Single((await Read(Write("rauschen.png", source))).PageImages);

            Assert.InRange(png.Length, 1, IDocumentReader.MaxImageBytes);
            using SKBitmap bmp = DecodePng(png);
            Assert.InRange(bmp.Width, 400, 1599);
            Assert.Equal(bmp.Width, bmp.Height);
            Assert.True(IDocumentReader.MaxImageBytes <= 4 * 1024 * 1024);                            // höchstens 4 MB (R33)
            AssertReadAndClosed();
        }

        [Fact]
        public async Task Image_JpegExifOrientation_Applied()
        {
            // 200 × 100, links schwarz; EXIF-Ausrichtung 6 = zum Anzeigen 90° im Uhrzeigersinn drehen → 100 × 200, oben schwarz
            byte[] jpeg = WithExifOrientation(Jpeg(Bitmap(200, 100, (c, w, h) => c.DrawRect(0, 0, w / 2f, h, Black))), 6);
            string path = Write("foto.jpeg", jpeg);

            using SKBitmap bmp = DecodePng(Assert.Single((await Read(path)).PageImages));

            Assert.Equal(100, bmp.Width);
            Assert.Equal(200, bmp.Height);
            Assert.True(bmp.GetPixel(50, 40).Red < 64);
            Assert.True(bmp.GetPixel(50, 160).Red > 192);
        }

        // ---------- Fehler ----------

        [Fact]
        public async Task Corrupt_ClearError()
        {
            byte[] junk = new byte[5_000];
            new Random(7).NextBytes(junk);
            foreach (string name in new[] { "kaputt.pdf", "kaputt.docx", "kaputt.xlsx", "kaputt.pptx", "kaputt.png", "kaputt.jpg" })
            {
                string path = Write(name, junk);
                var e = await Assert.ThrowsAsync<FsException>(() => Read(path));
                Assert.Equal(FsError.Other, e.Error);
                Assert.Equal(path, e.Path);
                Assert.Equal("Die Datei ist beschädigt oder hat nicht das Format, das ihre Endung erwarten lässt.", e.Message);
            }

            // abgeschnittene PDF mit Bild (ohne Textebene) – auch das Darstellen scheitert sauber oder liefert Bilder, hängt aber nicht
            var b = new PdfDocumentBuilder();
            b.AddPage(PageSize.A4).AddPng(Png(50, 50, (c, w, h) => { }), new PdfRectangle(0, 0, 595, 842));
            byte[] pdf = b.Build();
            string cut = Write("abgeschnitten.pdf", pdf[..(pdf.Length / 2)]);
            try { await Read(cut); }
            catch (FsException e) { Assert.Equal(FsError.Other, e.Error); }

            // ein Word-Dokument mit falscher Endung
            string docx = P("echt.docx");
            using (var doc = WordprocessingDocument.Create(docx, WordprocessingDocumentType.Document))
                doc.AddMainDocumentPart().Document = new W.Document(new W.Body());
            string wrong = Write("falsch.xlsx", File.ReadAllBytes(docx));
            Assert.Equal(FsError.Other, (await Assert.ThrowsAsync<FsException>(() => Read(wrong))).Error);
            Assert.True(_fs.AllClosed);
        }

        [Fact]
        public async Task UnknownType_ClearError()
        {
            string path = Write("archiv.zip", new byte[] { 0x50, 0x4B, 0x03, 0x04 });
            var e = await Assert.ThrowsAsync<FsException>(() => Read(path));
            Assert.Equal(FsError.Other, e.Error);
            Assert.Equal("Dateityp „.zip“ wird zum Lesen des Inhalts nicht unterstützt.", e.Message);
            Assert.Equal(0, _fs.Opened);
        }

        [Fact]
        public async Task PasswordProtected_ClearError()
        {
            // verschlüsselte PDF (RC4, Benutzerkennwort): von Hand gebaut, PdfPig schreibt keine Verschlüsselung
            string path = Write("geheim.pdf", TestPdfs.Encrypted("geheim"));
            var e = await Assert.ThrowsAsync<FsException>(() => Read(path));
            Assert.Equal(FsError.Other, e.Error);
            Assert.Equal("Die PDF ist kennwortgeschützt.", e.Message);
        }

        [Fact]
        public async Task Locked_InUse()
        {
            string path = Write("gesperrt.txt", Encoding.UTF8.GetBytes("Inhalt"));
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var e = await Assert.ThrowsAsync<FsException>(() => Read(path));
                Assert.Equal(FsError.InUse, e.Error);
            }
        }

        [Fact]
        public async Task Missing_NotFound()
        {
            var e = await Assert.ThrowsAsync<FsException>(() => Read(P("fehlt.pdf")));
            Assert.Equal(FsError.NotFound, e.Error);
        }

        [Fact]
        public async Task Cancelled_Throws()
        {
            string path = Write("text.txt", Encoding.UTF8.GetBytes("Inhalt"));
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Read(path, 5, 100, true, ct: cts.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _reader.ReadAsync(new MemoryStream(new byte[10]), path, 5, 100, true, cts.Token));
        }

        // ---------- Hilfen ----------

        static readonly SKPaint Black = new() { Color = SKColors.Black };

        static SKBitmap Bitmap(int w, int h, Action<SKCanvas, int, int> draw)
        {
            var bmp = new SKBitmap(w, h);
            using var canvas = new SKCanvas(bmp);
            canvas.Clear(SKColors.White);
            draw(canvas, w, h);
            return bmp;
        }

        static byte[] Png(int w, int h, Action<SKCanvas, int, int> draw)
        {
            using SKBitmap bmp = Bitmap(w, h, draw);
            using SKData data = bmp.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        static byte[] Jpeg(SKBitmap bmp)
        {
            using (bmp)
            using (SKData data = bmp.Encode(SKEncodedImageFormat.Jpeg, 90))
                return data.ToArray();
        }

        static SKBitmap DecodePng(byte[] png)
        {
            Assert.True(png.AsSpan().StartsWith(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }), "PNG");
            return SKBitmap.Decode(png);
        }

        /// <summary>Setzt ein EXIF-Segment (APP1) mit der Ausrichtung hinter SOI bzw. JFIF.</summary>
        static byte[] WithExifOrientation(byte[] jpeg, ushort orientation)
        {
            int at = 2;
            if (jpeg[2] == 0xFF && jpeg[3] == 0xE0) at = 4 + (jpeg[4] << 8 | jpeg[5]);
            byte[] tiff =
            {
                (byte)'I', (byte)'I', 0x2A, 0, 8, 0, 0, 0,               // Kopf, erstes Verzeichnis bei 8
                1, 0,                                                      // ein Eintrag
                0x12, 0x01, 3, 0, 1, 0, 0, 0, (byte)orientation, 0, 0, 0,  // 0x0112 Orientation, SHORT, 1 Wert
                0, 0, 0, 0,                                                // kein weiteres Verzeichnis
            };
            byte[] exif = Encoding.ASCII.GetBytes("Exif\0\0").Concat(tiff).ToArray();
            int length = exif.Length + 2;
            byte[] app1 = new byte[] { 0xFF, 0xE1, (byte)(length >> 8), (byte)length }.Concat(exif).ToArray();
            return jpeg[..at].Concat(app1).Concat(jpeg[at..]).ToArray();
        }
    }
}
