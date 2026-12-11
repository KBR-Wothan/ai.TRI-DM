using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using PDFtoImage;
using PDFtoImage.Exceptions;
using SkiaSharp;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using PigDocument = UglyToad.PdfPig.PdfDocument;
using PigOptions = UglyToad.PdfPig.ParsingOptions;

namespace Aitri
{
    /// <summary>
    /// Seitenbilder und vorhandene Textebene. <b>Läuft nur im Hilfsprozess aitri-pdftool</b> (und in Tests): fremde PDFs öffnen hier PDFium
    /// (Bilder) und PdfPig (Text). Die Texterkennung arbeitet im Arbeitsordner von ai.TRI (<see cref="PdfToolProtocol.SourceName"/> lesen,
    /// Graustufen-PNG je Seite schreiben); die Seitenbilder für die KI kommen als Bytes zurück.
    /// </summary>
    internal static class PageRenderer
    {
        /// <summary>
        /// Größe eines Seitenbilds für die Texterkennung höchstens: längste Seite in Bildpunkten und Bildpunkte insgesamt (bei absurd großen
        /// Seiten sinkt die Auflösung, damit Tesseract mit 1 GB auskommt).
        /// </summary>
        public const int MaxOcrSide = 10_000;
        public const long MaxOcrPixels = 50_000_000;

        /// <summary>„Hell“: mindestens dieser Anteil der Bildpunkte ist heller als <see cref="BrightLevel"/>.</summary>
        public const double BrightShare = 0.995;
        public const byte BrightLevel = 230;

        /// <summary>Kleiner wird ein Bild für die KI beim Verkleinern auf die Größengrenze nicht (so groß ist ein PNG höchstens rund 160 KB).</summary>
        const int MinShrinkSide = 200;

        // ---------- Texterkennung ----------

        /// <summary>
        /// Je Seite: /Rotate und vorhandener Text (PdfPig), angezeigte Größe (PDFium); Seiten nach <paramref name="images"/> als Graustufen-PNG
        /// mit <paramref name="dpi"/> (bei sehr großen Seiten weniger, siehe <see cref="EffectiveDpi"/>) in den Arbeitsordner, je Bild „hell“.
        /// </summary>
        public static IReadOnlyList<PdfToolProtocol.PreparedPage> Prepare(string workDir, int dpi, PdfToolProtocol.PageImages images)
        {
            if (!PdfInspector.HasPdfium) throw new PdfToolUnavailableException(@"pdfium");
            byte[] pdf = ReadSource(workDir);
            IList<System.Drawing.SizeF> sizes = PageSizes(pdf);
            if (sizes.Count < 1 || sizes.Count > PdfToolProtocol.MaxOcrPages) throw new InvalidDataException();
            (string? Text, int Rotate)[] layer = TextLayer(pdf, sizes.Count);
            var pages = new PdfToolProtocol.PreparedPage[sizes.Count];
            var render = new List<(int Index, int Dpi)>();
            int total = 0;
            for (int i = 0; i < sizes.Count; i++)
            {
                bool hasText = layer[i].Text != null;
                string text = hasText ? Cap(layer[i].Text!, ref total) : "";
                pages[i] = new PdfToolProtocol.PreparedPage(layer[i].Rotate, sizes[i].Width, sizes[i].Height, hasText, text, 0, false);
                if (images == PdfToolProtocol.PageImages.All || (images == PdfToolProtocol.PageImages.WithoutText && !hasText))
                    render.Add((i, EffectiveDpi(sizes[i].Width, sizes[i].Height, dpi)));
            }
            // PDFium lädt die Datei je Auflösung einmal und rendert die Seiten nacheinander (meist haben alle dieselbe)
            foreach (IGrouping<int, (int Index, int Dpi)> group in render.GroupBy(r => r.Dpi))
            {
                int[] indexes = group.Select(r => r.Index).ToArray();
                int k = 0;
                try
                {
                    foreach (SKBitmap page in Conversion.ToImages(pdf, indexes, options: OcrRenderOptions(group.Key, 0)))
                    {
                        using (page)
                        {
                            if (k >= indexes.Length) throw new InvalidDataException();
                            int index = indexes[k++];
                            bool bright = WriteGray(page, Path.Combine(workDir, PdfToolProtocol.PageImageName(index)));
                            pages[index] = pages[index] with { Dpi = group.Key, Bright = bright };
                        }
                    }
                }
                catch (Exception e) when (PdfInspector.IsMissing(e)) { throw new PdfToolUnavailableException(@"pdfium"); }
                if (k != indexes.Length) throw new InvalidDataException();
            }
            return pages;
        }

        /// <summary>Rendert die Seiten <paramref name="turns"/> gedreht neu (überschreibt ihre Bilder im Arbeitsordner).</summary>
        public static IReadOnlyList<PdfToolProtocol.RenderedPage> Render(string workDir, IReadOnlyList<PdfToolProtocol.PageTurn> turns)
        {
            if (!PdfInspector.HasPdfium) throw new PdfToolUnavailableException(@"pdfium");
            byte[] pdf = ReadSource(workDir);
            var list = new List<PdfToolProtocol.RenderedPage>(turns.Count);
            try
            {
                int count = Conversion.GetPageCount(pdf);
                foreach (PdfToolProtocol.PageTurn t in turns)
                {
                    if (t.Page >= count) throw new InvalidDataException();
                    using SKBitmap page = Conversion.ToImage(pdf, t.Page, options: OcrRenderOptions(t.Dpi, t.Rotation));
                    list.Add(new PdfToolProtocol.RenderedPage(t.Dpi, WriteGray(page, Path.Combine(workDir, PdfToolProtocol.PageImageName(t.Page)))));
                }
            }
            catch (Exception e) when (PdfInspector.IsMissing(e)) { throw new PdfToolUnavailableException(@"pdfium"); }
            return list;
        }

        /// <summary>Darstellung für die Texterkennung: Graustufen, mit Anmerkungen und Formularinhalten, zusätzlich gedreht (im Uhrzeigersinn).</summary>
        static RenderOptions OcrRenderOptions(int dpi, int rotation)
            => new(Dpi: dpi, WithAnnotations: true, WithFormFill: true, Rotation: (PdfRotation)(rotation / 90), Grayscale: true);

        /// <summary>
        /// Auflösung für eine Seite (Punkte): <paramref name="dpi"/>, bei sehr großen Seiten weniger (längste Seite höchstens
        /// <see cref="MaxOcrSide"/>, höchstens <see cref="MaxOcrPixels"/> Bildpunkte), mindestens 1. Ungültige Maße → Ausnahme.
        /// </summary>
        internal static int EffectiveDpi(double widthPt, double heightPt, int dpi)
        {
            if (!double.IsFinite(widthPt) || !double.IsFinite(heightPt) || widthPt <= 0 || heightPt <= 0) throw new InvalidDataException();
            double inchesW = widthPt / 72.0, inchesH = heightPt / 72.0;
            double d = Math.Min(dpi, MaxOcrSide / Math.Max(inchesW, inchesH));
            d = Math.Min(d, Math.Sqrt(MaxOcrPixels / (inchesW * inchesH)));
            return (int)Math.Clamp(Math.Floor(d), 1, dpi);
        }

        /// <summary>Schreibt das Bild als Graustufen-PNG und sagt, ob es „hell“ ist.</summary>
        static bool WriteGray(SKBitmap page, string path)
        {
            using var gray = new SKBitmap(new SKImageInfo(page.Width, page.Height, SKColorType.Gray8, SKAlphaType.Opaque));
            using (var canvas = new SKCanvas(gray))
            {
                canvas.Clear(SKColors.White);
                canvas.DrawBitmap(page, 0, 0);
            }
            bool bright = IsBright(gray);
            using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                if (!gray.Encode(file, SKEncodedImageFormat.Png, 100)) throw new InvalidDataException();
            }
            return bright;
        }

        /// <summary>Sind mindestens <see cref="BrightShare"/> der Bildpunkte heller als <see cref="BrightLevel"/>?</summary>
        internal static bool IsBright(SKBitmap gray)
        {
            ReadOnlySpan<byte> pixels = gray.GetPixelSpan();
            int width = gray.Width, rowBytes = gray.RowBytes;
            long bright = 0;
            for (int y = 0; y < gray.Height; y++)
            {
                foreach (byte v in pixels.Slice(y * rowBytes, width))
                    if (v > BrightLevel) bright++;
            }
            return bright >= BrightShare * ((long)width * gray.Height);
        }

        /// <summary>Text und /Rotate je Seite laut PdfPig; Text nur bei Seiten mit Text (sonst null). Kann PdfPig die Datei nicht lesen: nichts.</summary>
        static (string? Text, int Rotate)[] TextLayer(byte[] pdf, int pages)
        {
            var layer = new (string?, int)[pages];
            try
            {
                using PigDocument doc = PigDocument.Open(pdf, new PigOptions { UseLenientParsing = true, SkipMissingFonts = true });
                // andere Seitenzahl als PDFium: der Textebene nicht trauen (alle Seiten gelten als ohne Text)
                if (doc.NumberOfPages != pages) return layer;
                for (int i = 0; i < pages; i++)
                {
                    try
                    {
                        UglyToad.PdfPig.Content.Page page = doc.GetPage(i + 1);
                        int rotate = page.Rotation.Value;
                        layer[i] = (PdfInspector.HasText(page) ? ContentOrderTextExtractor.GetText(page) : null, PdfToolProtocol.IsQuarter(rotate) ? rotate : 0);
                    }
                    catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { layer[i] = (null, 0); }
                }
            }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { }
            return layer;
        }

        /// <summary>Text einer Seite in den Grenzen (<see cref="PdfToolProtocol.MaxPageText"/>, zusammen <see cref="PdfToolProtocol.MaxAllText"/>).</summary>
        static string Cap(string text, ref int total)
        {
            int n = Math.Min(Math.Min(text.Length, PdfToolProtocol.MaxPageText), PdfToolProtocol.MaxAllText - total);
            // kein halbes Zeichenpaar am Ende
            if (n > 0 && n < text.Length && char.IsHighSurrogate(text[n - 1])) n--;
            total += n;
            return text[..n];
        }

        // ---------- Seitenbilder für die KI ----------

        /// <summary>
        /// Die ersten <paramref name="maxPages"/> Seiten als PNG: <paramref name="dpi"/>, längste Seite höchstens <paramref name="maxSide"/>,
        /// jedes Bild höchstens <see cref="IDocumentReader.MaxImageBytes"/> (sonst um ein Viertel kleiner, bis es passt).
        /// </summary>
        public static IReadOnlyList<byte[]> Images(byte[] data, int maxPages, int dpi, int maxSide)
        {
            if (!PdfInspector.HasPdfium) throw new PdfToolUnavailableException(@"pdfium");
            int start = PdfInspector.SignatureAt(data);
            if (start < 0) throw new InvalidDataException();
            byte[] pdf = start == 0 ? data : data[start..];
            IList<System.Drawing.SizeF> sizes = PageSizes(pdf);
            var list = new List<byte[]>();
            try
            {
                for (int i = 0; i < Math.Min(maxPages, sizes.Count); i++)
                {
                    (int w, int h) = ImageSize(sizes[i].Width, sizes[i].Height, dpi, maxSide);
                    using SKBitmap page = Conversion.ToImage(pdf, i, options: new RenderOptions(Width: w, Height: h, WithAnnotations: true, WithFormFill: true));
                    list.Add(FitPng(page));
                }
            }
            catch (Exception e) when (PdfInspector.IsMissing(e)) { throw new PdfToolUnavailableException(@"pdfium"); }
            return list;
        }

        /// <summary>Bildgröße einer Seite (Punkte): <paramref name="dpi"/>, längste Seite höchstens <paramref name="maxSide"/>; ungültige Maße → Ausnahme.</summary>
        internal static (int Width, int Height) ImageSize(double widthPt, double heightPt, int dpi, int maxSide)
        {
            if (!double.IsFinite(widthPt) || !double.IsFinite(heightPt) || widthPt <= 0 || heightPt <= 0) throw new InvalidDataException();
            double f = Math.Min(dpi / 72.0, maxSide / Math.Max(widthPt, heightPt));
            return ((int)Math.Clamp(Math.Round(widthPt * f), 1, maxSide), (int)Math.Clamp(Math.Round(heightPt * f), 1, maxSide));
        }

        /// <summary>Das Bild als PNG; zu groß für die Anbieter (Ruling R33): um ein Viertel kleiner zeichnen, bis es passt.</summary>
        static byte[] FitPng(SKBitmap page)
        {
            int w = page.Width, h = page.Height;
            page.SetImmutable();
            using SKImage image = SKImage.FromBitmap(page);
            while (true)
            {
                using var target = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque));
                using (var canvas = new SKCanvas(target))
                {
                    canvas.Clear(SKColors.White);
                    canvas.DrawImage(image, new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                }
                using SKData png = target.Encode(SKEncodedImageFormat.Png, 100);
                if (png.Size <= IDocumentReader.MaxImageBytes || Math.Max(w, h) <= MinShrinkSide) return png.ToArray();
                w = Math.Max(1, w * 3 / 4);
                h = Math.Max(1, h * 3 / 4);
            }
        }

        // ---------- gemeinsam ----------

        /// <summary>Die Quelle im Arbeitsordner, ab ihrer PDF-Kennung (wie bei der Prüfung).</summary>
        internal static byte[] ReadSource(string workDir)
        {
            byte[] data = File.ReadAllBytes(Path.Combine(workDir, PdfToolProtocol.SourceName));
            int start = PdfInspector.SignatureAt(data);
            if (start < 0) throw new InvalidDataException();
            return start == 0 ? data : data[start..];
        }

        /// <summary>Angezeigte Seitengrößen (Punkte, mit /Rotate) nach PDFium. Fehlt PDFium: <see cref="PdfToolUnavailableException"/>.</summary>
        [SupportedOSPlatform(@"windows"), SupportedOSPlatform(@"macos"), SupportedOSPlatform(@"linux")]
        static IList<System.Drawing.SizeF> PageSizes(byte[] pdf)
        {
            try { return Conversion.GetPageSizes(pdf); }
            catch (Exception e) when (PdfInspector.IsMissing(e)) { throw new PdfToolUnavailableException(@"pdfium"); }
            catch (PdfPasswordProtectedException) { throw new InvalidDataException(); }
        }
    }
}
