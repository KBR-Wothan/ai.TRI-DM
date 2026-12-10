using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using PDFtoImage;
using PDFtoImage.Exceptions;
using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Exceptions;

namespace Aitri
{
    public sealed partial class DocumentReader
    {
        /// <summary>PDFs mit mehr Seiten werden abgelehnt (PdfPig legt beim Öffnen den ganzen Seitenbaum an).</summary>
        public const int MaxPdfPages = 50_000;

        /// <summary>PDFium (Seitenbilder, Seitenzahl vorab) gibt es für Windows, macOS und Linux (native Dateien aus bblanchon.PDFium.*).</summary>
        [SupportedOSPlatformGuard(@"windows"), SupportedOSPlatformGuard(@"macos"), SupportedOSPlatformGuard(@"linux")]
        static bool HasPdfium => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux();

        /// <summary>
        /// Text der ersten <paramref name="maxPages"/> Seiten mit PdfPig, Datenströme begrenzt (<see cref="PdfBudget"/>). Eine Seite, die PdfPig
        /// nicht lesen kann, fällt weg; kann PdfPig die ganze Datei nicht lesen, PDFium aber schon, kommen (auf Wunsch) nur Seitenbilder.
        /// </summary>
        static DocumentContent ReadPdf(byte[] data, int maxPages, int maxChars, bool images, CancellationToken ct)
        {
            // Seitenzahl vorab mit PDFium: ein riesiger Seitenbaum kostet dort kaum Speicher, in PdfPig sehr viel
            int? counted = HasPdfium ? PdfiumPageCount(data) : null;
            if (counted > MaxPdfPages) throw new DocumentLimitException();
            var budget = new PdfBudget();
            var sb = new StringBuilder();
            int letters = 0, total, pages;
            try
            {
                var options = new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true, FilterProvider = new LimitedFilterProvider(budget) };
                // fehlende Schriften überspringen statt abzubrechen: der übrige Text reicht der KI meist
                using PdfDocument doc = PdfDocument.Open(data, options);
                doc.AddPageFactory<PageCheck>(new PageCheckFactory(doc.Structure, budget));
                total = doc.NumberOfPages;
                if (total > MaxPdfPages) throw new DocumentLimitException();
                pages = Math.Min(maxPages, total);
                for (int i = 1; i <= pages; i++)
                {
                    // genug Text: die übrigen Seiten werden nicht mehr gebraucht
                    if (sb.Length >= maxChars && letters >= MinTextChars) break;
                    ct.ThrowIfCancellationRequested();
                    budget.StartPage();
                    string text;
                    try
                    {
                        doc.GetPage<PageCheck>(i);
                        text = ContentOrderTextExtractor.GetText(doc.GetPage(i)).Trim();
                    }
                    catch (Exception e) when (Skippable(e, budget)) { continue; }   // diese Seite nicht, die übrigen schon
                    if (budget.Exceeded) budget.Fail();
                    if (text.Length == 0) continue;
                    if (sb.Length > 0) sb.Append("\n\n");
                    sb.Append(text);
                    foreach (char c in text) if (!char.IsWhiteSpace(c)) letters++;
                }
            }
            catch (Exception e) when (Skippable(e, budget) && images && HasPdfium && counted > 0)
            {
                return new DocumentContent("", RenderPages(data, Math.Min(maxPages, counted.Value), ct), counted.Value, true);
            }
            if (budget.Exceeded) budget.Fail();
            bool missing = letters < MinTextChars;
            IReadOnlyList<byte[]> pageImages = missing && images && HasPdfium ? RenderPages(data, pages, ct) : [];
            return new DocumentContent(Truncate(sb.ToString(), maxChars), pageImages, total, missing);
        }

        /// <summary>Ein Fehler von PdfPig, nach dem der Weg über PDFium (oder die nächste Seite) offen bleibt – nicht bei Grenzen und Kennwort.</summary>
        static bool Skippable(Exception e, PdfBudget budget)
            => !budget.Exceeded && e is not (OperationCanceledException or DocumentLimitException or OutOfMemoryException or PdfDocumentEncryptedException);

        /// <summary>Seitenzahl nach PDFium; null, wenn PDFium die Datei nicht öffnen kann (dann entscheidet PdfPig). Kennwort → Ausnahme.</summary>
        [SupportedOSPlatform(@"windows"), SupportedOSPlatform(@"macos"), SupportedOSPlatform(@"linux")]
        static int? PdfiumPageCount(byte[] pdf)
        {
            try { return Conversion.GetPageCount(pdf); }
            catch (PdfPasswordProtectedException) { throw; }
            catch (PdfException) { return null; }
        }

        /// <summary>Die ersten Seiten (höchstens <see cref="MaxPageImages"/> und <paramref name="pages"/>) als PNG.</summary>
        [SupportedOSPlatform(@"windows"), SupportedOSPlatform(@"macos"), SupportedOSPlatform(@"linux")]
        static List<byte[]> RenderPages(byte[] pdf, int pages, CancellationToken ct)
        {
            var list = new List<byte[]>();
            for (int i = 0; i < Math.Min(MaxPageImages, pages); i++)
            {
                ct.ThrowIfCancellationRequested();
                list.Add(RenderPage(pdf, i));
            }
            return list;
        }

        /// <summary>
        /// Seite <paramref name="index"/> (ab 0) mit <see cref="PageDpi"/>, bei großen Seiten kleiner: die Bildgröße wird aus der Seitengröße
        /// berechnet und PDFium vorgegeben, die längste Seite ist höchstens <see cref="MaxImageSide"/> – auch bei absurden Seitenmaßen.
        /// </summary>
        [SupportedOSPlatform(@"windows"), SupportedOSPlatform(@"macos"), SupportedOSPlatform(@"linux")]
        static byte[] RenderPage(byte[] pdf, int index)
        {
            System.Drawing.SizeF size = Conversion.GetPageSize(pdf, index);   // Punkte (1/72 Zoll)
            (int w, int h) = RenderSize(size.Width, size.Height);
            using SKBitmap page = Conversion.ToImage(pdf, index, options: new RenderOptions(Width: w, Height: h, WithAnnotations: true, WithFormFill: true));
            return ToPng(page, SKEncodedOrigin.TopLeft);
        }

        /// <summary>Bildgröße einer Seite (Punkte): <see cref="PageDpi"/>, höchstens <see cref="MaxImageSide"/>; ungültige Maße → Ausnahme.</summary>
        internal static (int Width, int Height) RenderSize(double widthPt, double heightPt)
        {
            if (!double.IsFinite(widthPt) || !double.IsFinite(heightPt) || widthPt <= 0 || heightPt <= 0) throw new InvalidDataException();
            double f = Math.Min(PageDpi / 72.0, MaxImageSide / Math.Max(widthPt, heightPt));
            return ((int)Math.Clamp(Math.Round(widthPt * f), 1, MaxImageSide), (int)Math.Clamp(Math.Round(heightPt * f), 1, MaxImageSide));
        }
    }
}
