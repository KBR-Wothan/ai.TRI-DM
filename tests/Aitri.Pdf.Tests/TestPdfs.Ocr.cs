using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using SkiaSharp;
using PigDocument = UglyToad.PdfPig.PdfDocument;
using PigPage = UglyToad.PdfPig.Content.Page;
using Xunit;

namespace Aitri.Pdf.Tests
{
    /// <summary>
    /// Scanseiten für die Texterkennung, zur Laufzeit gezeichnet: klein (A5) und mit <see cref="OcrDpi"/>, damit Tesseract schnell ist,
    /// sechs Zeilen Arial in 12 Punkt (genug Schrift für die Lageerkennung), auf Wunsch gedreht, schräg, leer oder als Rauschen. Nur neutrale
    /// Wörter und erfundene Angaben.
    /// </summary>
    static partial class TestPdfs
    {
        /// <summary>Auflösung der gezeichneten Scans und der Texterkennung in den Tests.</summary>
        public const int OcrDpi = 200;

        /// <summary>A5 in Punkten.</summary>
        public const double A5Width = 420, A5Height = 595;

        /// <summary>Das Wort, dessen gezeichnete Lage die Tests mit der Textebene vergleichen.</summary>
        public const string OcrWord = "Rechnungsnummer";

        public static readonly string[] OcrLines =
        [
            "Musterfirma GmbH, Musterstraße 1, 12345 Musterstadt",
            "Rechnungsnummer 4711 vom 3. Mai 2026",
            "Betrag 119,00 EUR, zahlbar innerhalb von 14 Tagen",
            "Lieferschein und Rechnung für Bürobedarf",
            "Vielen Dank für Ihren Auftrag und freundliche Grüße",
            "Bitte überweisen Sie den Betrag auf unser Konto",
        ];

        public static readonly string[] OtherLines =
        [
            "Gutschrift für die Rücksendung vom 7. Juni 2026",
            "Kundennummer 0815, Lager Nord, Tor 3",
            "Erstattet werden 42,50 EUR auf Ihr Konto",
            "Die Ware ist vollständig und unbeschädigt angekommen",
            "Bei Fragen erreichen Sie uns werktags von 8 bis 16 Uhr",
            "Mit freundlichen Grüßen aus der Buchhaltung",
        ];

        /// <summary>Rechteck auf der Seite in Punkten (Benutzerraum, y nach oben).</summary>
        public readonly record struct Box(double Left, double Bottom, double Right, double Top);

        /// <summary>
        /// Eine Scanseite: Inhalt im Uhrzeigersinn um <paramref name="ContentRotation"/> gedreht (Blatt quer eingelegt), zusätzlich
        /// <paramref name="Skew"/> Grad schräg; <paramref name="Blank"/>: weiß; <paramref name="Noise"/>: zufällige Bildpunkte (verlustfrei);
        /// <paramref name="PageRotate"/>: /Rotate der Seite.
        /// </summary>
        public sealed record ScanSpec(int ContentRotation = 0, double Skew = 0, bool Blank = false, bool Noise = false, int PageRotate = 0,
            double WidthPt = A5Width, double HeightPt = A5Height, IReadOnlyList<string>? Lines = null);

        /// <summary>Bild der Scanseite (JPEG, bei Rauschen PNG) und die Lage von <see cref="OcrWord"/> auf der Seite (sonst leer).</summary>
        public static (byte[] Image, Box Word) DrawOcrScan(ScanSpec s)
        {
            int w = (int)Math.Round(s.WidthPt / 72 * OcrDpi), h = (int)Math.Round(s.HeightPt / 72 * OcrDpi);
            using var bitmap = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque);
            Box word = default;
            if (s.Noise)
            {
                var random = new Random(4711);
                Span<byte> pixels = bitmap.GetPixelSpan();
                random.NextBytes(pixels);
                for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
                using SKData png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                return (png.ToArray(), word);
            }
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.White);
                if (!s.Blank)
                {
                    bool turned = s.ContentRotation is 90 or 270;
                    float lw = turned ? h : w, lh = turned ? w : h;
                    canvas.Translate(w / 2f, h / 2f);
                    canvas.RotateDegrees(s.ContentRotation + (float)s.Skew);
                    canvas.Translate(-lw / 2f, -lh / 2f);
                    using SKTypeface typeface = SKTypeface.FromFamilyName("Arial");
                    float size = 12f / 72 * OcrDpi;
                    using var font = new SKFont(typeface, size);
                    using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
                    float x = lw * 0.08f, y = lh * 0.12f;
                    foreach (string line in s.Lines ?? OcrLines)
                    {
                        canvas.DrawText(line, x, y, SKTextAlign.Left, font, paint);
                        if (line.StartsWith(OcrWord, StringComparison.Ordinal))
                        {
                            font.MeasureText(OcrWord, out SKRect b);
                            SKPoint[] corners = canvas.TotalMatrix.MapPoints(
                                [new(x + b.Left, y + b.Top), new(x + b.Right, y + b.Top), new(x + b.Left, y + b.Bottom), new(x + b.Right, y + b.Bottom)]);
                            // Bildpunkte (y nach unten) → Punkte der Seite (y nach oben)
                            double Pt(float px) => px / (double)OcrDpi * 72;
                            word = new Box(Pt(corners.Min(p => p.X)), s.HeightPt - Pt(corners.Max(p => p.Y)),
                                Pt(corners.Max(p => p.X)), s.HeightPt - Pt(corners.Min(p => p.Y)));
                        }
                        y += size * 1.8f;
                    }
                }
            }
            using SKImage image = SKImage.FromBitmap(bitmap);
            using SKData jpeg = image.Encode(SKEncodedImageFormat.Jpeg, 80);
            return (jpeg.ToArray(), word);
        }

        /// <summary>Seite nur mit dem Bild des Scans über die ganze Seite.</summary>
        static PdfPage AddOcrScanPage(PdfDocument doc, ScanSpec s, out Box word)
        {
            PdfPage page = doc.AddPage();
            page.Width = XUnit.FromPoint(s.WidthPt);
            page.Height = XUnit.FromPoint(s.HeightPt);
            (byte[] image, word) = DrawOcrScan(s);
            using (XGraphics g = XGraphics.FromPdfPage(page))
                g.DrawImage(XImage.FromStream(new MemoryStream(image)), 0, 0, s.WidthPt, s.HeightPt);
            if (s.PageRotate != 0) page.Elements.SetInteger("/Rotate", s.PageRotate);
            return page;
        }

        /// <summary>Scan mit einer Seite je <paramref name="pages"/> und der Lage von <see cref="OcrWord"/> je Seite.</summary>
        public static (byte[] Pdf, IReadOnlyList<Box> Words) OcrScanWithWords(params ScanSpec[] pages)
        {
            var doc = new PdfDocument();
            var words = new List<Box>();
            foreach (ScanSpec s in pages)
            {
                AddOcrScanPage(doc, s, out Box word);
                words.Add(word);
            }
            return (Save(doc), words);
        }

        public static byte[] OcrScan(params ScanSpec[] pages) => OcrScanWithWords(pages).Pdf;

        /// <summary>Scan mit Rechteschutz (ohne Kennwort zu öffnen, Ändern und Kopieren gesperrt).</summary>
        public static byte[] OcrScanRightsProtected()
        {
            var doc = new PdfDocument();
            AddOcrScanPage(doc, new ScanSpec(), out _);
            Protect(doc);
            return Save(doc);
        }

        static void Protect(PdfDocument doc)
        {
            doc.SecuritySettings.OwnerPassword = "eigentuemer";
            doc.SecuritySettings.PermitModifyDocument = false;
            doc.SecuritySettings.PermitExtractContent = false;
            doc.SecuritySettings.PermitAnnotations = false;
        }

        /// <summary>Signierter Scan ohne Textebene.</summary>
        public static byte[] OcrSignedScan()
        {
            var doc = new PdfDocument();
            AddSignature(doc, AddOcrScanPage(doc, new ScanSpec(), out _));
            return Save(doc);
        }

        /// <summary>E-Rechnung (factur-x.xml im Namensbaum und in /AF) mit einer Text- oder einer Scanseite, auf Wunsch mit Rechteschutz.</summary>
        public static byte[] OcrEInvoice(bool withText, bool rightsProtected)
        {
            var doc = new PdfDocument();
            if (withText) AddTextPage(doc);
            else AddOcrScanPage(doc, new ScanSpec(), out _);
            PdfDictionary spec = FileSpec(doc, "factur-x.xml", FacturXXml());
            var tree = new PdfDictionary(doc);
            tree.Elements["/Names"] = new PdfArray(doc, new PdfString("factur-x.xml"), spec.Reference!);
            var names = new PdfDictionary(doc);
            names.Elements["/EmbeddedFiles"] = tree;
            doc.Internals.Catalog.Elements["/Names"] = names;
            doc.Internals.Catalog.Elements["/AF"] = new PdfArray(doc, spec.Reference!);
            if (rightsProtected) Protect(doc);
            return Save(doc);
        }

        /// <summary>
        /// Von Hand gebaut wie von manchen Scannern: zwei Seiten mit <b>einem</b> gemeinsamen Ressourcen-Wörterbuch (indirekt, beide Bilder
        /// darin), unkomprimierte Inhaltsströme, Seite 1 mit CropBox kleiner als die MediaBox. Seite 1 zeigt <see cref="OcrLines"/>, Seite 2
        /// <see cref="OtherLines"/>. Liefert die Lage von <see cref="OcrWord"/> auf Seite 1 und deren CropBox (sie schneidet die Seite deutlich
        /// an, das Wort liegt darin).
        /// </summary>
        public static (byte[] Pdf, Box Word, Box CropBox) OcrScanSharedResources()
        {
            (byte[] first, Box word) = DrawOcrScan(new ScanSpec());
            (byte[] second, _) = DrawOcrScan(new ScanSpec(Lines: OtherLines));
            int w = (int)Math.Round(A5Width / 72 * OcrDpi), h = (int)Math.Round(A5Height / 72 * OcrDpi);
            string image = $"/Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode";
            var crop = new Box(20, 100, 380, 560);
            return (Raw([
                A("<< /Type /Catalog /Pages 2 0 R >>"),
                A("<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>"),
                A("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 420 595] /CropBox [20 100 380 560] /Resources 5 0 R /Contents 6 0 R >>"),
                A("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 420 595] /Resources 5 0 R /Contents 7 0 R >>"),
                A("<< /XObject << /Im1 8 0 R /Im2 9 0 R >> >>"),
                RawStream("", A("q 420 0 0 595 0 0 cm /Im1 Do Q")),
                RawStream("", A("q 420 0 0 595 0 0 cm /Im2 Do Q")),
                RawStream(image, first),
                RawStream(image, second),
            ]), word, crop);
        }
    }

    /// <summary>Was die Tests an einer PDF vor und nach der Texterkennung vergleichen.</summary>
    static class OcrFacts
    {
        static PdfDocument Open(byte[] pdf) => PdfReader.Open(new MemoryStream(pdf, false), PdfDocumentOpenMode.Import);

        /// <summary>Die Bildströme (Bytes wie in der Datei, bei Rechteschutz entschlüsselt), sortiert.</summary>
        public static List<string> ImageStreams(byte[] pdf)
        {
            using PdfDocument doc = Open(pdf);
            return doc.Internals.GetAllObjects().OfType<PdfDictionary>()
                .Where(d => d.Stream != null && d.Elements.GetName("/Subtype") == "/Image")
                .Select(d => Convert.ToHexString(d.Stream.Value)).Order(StringComparer.Ordinal).ToList();
        }

        /// <summary>Die Inhaltsströme der Seiten (Bytes wie in der Datei).</summary>
        public static List<string> ContentStreams(byte[] pdf)
        {
            using PdfDocument doc = Open(pdf);
            var list = new List<string>();
            foreach (PdfPage page in doc.Pages)
            {
                PdfItem? contents = page.Elements["/Contents"];
                IEnumerable<PdfItem> items = (contents is PdfReference r ? r.Value : contents) is PdfArray a ? a.Elements : [contents!];
                foreach (PdfItem item in items)
                {
                    if ((item is PdfReference ir ? ir.Value : item) is PdfDictionary d && d.Stream != null) list.Add(Convert.ToHexString(d.Stream.Value));
                }
            }
            return list;
        }

        /// <summary>Alle Ströme der Datei (Bytes wie in der Datei).</summary>
        public static HashSet<string> AllStreams(byte[] pdf)
        {
            using PdfDocument doc = Open(pdf);
            return doc.Internals.GetAllObjects().OfType<PdfDictionary>().Where(d => d.Stream != null)
                .Select(d => Convert.ToHexString(d.Stream.Value)).ToHashSet(StringComparer.Ordinal);
        }

        /// <summary>Je Seite MediaBox, CropBox (leer ohne) und /Rotate.</summary>
        public static List<(string MediaBox, string CropBox, int Rotate)> Layout(byte[] pdf)
        {
            using PdfDocument doc = Open(pdf);
            return doc.Pages.Cast<PdfPage>()
                .Select(p => (p.Elements["/MediaBox"]?.ToString() ?? "", p.Elements["/CropBox"]?.ToString() ?? "", p.Elements.GetInteger("/Rotate")))
                .ToList();
        }

        /// <summary>Text je Seite laut PdfPig.</summary>
        public static List<string> PigTexts(byte[] pdf)
        {
            using PigDocument doc = PigDocument.Open(pdf);
            return doc.GetPages().Select(p => p.Text).ToList();
        }

        /// <summary>Rahmen des Worts laut PdfPig (aus den Buchstaben; Lage in der angezeigten Ausrichtung der Seite).</summary>
        public static TestPdfs.Box PigWordBox(PigPage page, string word)
        {
            var letters = page.Letters.ToList();
            string all = string.Concat(letters.Select(l => l.Value));
            int at = all.IndexOf(word, StringComparison.Ordinal);
            Assert.True(at >= 0, $"„{word}“ nicht in „{all}“");
            var corners = letters.Skip(at).Take(word.Length)
                .SelectMany(l => new[] { l.BoundingBox.BottomLeft, l.BoundingBox.TopRight, l.BoundingBox.TopLeft, l.BoundingBox.BottomRight })
                .ToList();
            return new TestPdfs.Box(corners.Min(p => p.X), corners.Min(p => p.Y), corners.Max(p => p.X), corners.Max(p => p.Y));
        }

        /// <summary>
        /// Rechteck im Benutzerraum einer Seite (Breite <paramref name="w"/>, Höhe <paramref name="h"/>, Ursprung 0/0) in der angezeigten
        /// Ausrichtung bei /Rotate <paramref name="rotate"/> (im Uhrzeigersinn) – so gibt PdfPig die Lage der Buchstaben an.
        /// </summary>
        public static TestPdfs.Box Displayed(TestPdfs.Box b, int rotate, double w, double h) => rotate switch
        {
            90 => new(b.Bottom, w - b.Right, b.Top, w - b.Left),
            180 => new(w - b.Right, h - b.Top, w - b.Left, h - b.Bottom),
            270 => new(h - b.Top, b.Left, h - b.Bottom, b.Right),
            _ => b,
        };
    }
}
