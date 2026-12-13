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
    /// <summary>Seitenbilder wären nötig, aber die native PDFium-Bibliothek fehlt.</summary>
    sealed class PdfiumMissingException() : Exception(@"pdfium missing");

    public sealed partial class DocumentReader
    {
        /// <summary>PDFs mit mehr Seiten werden abgelehnt (PdfPig legt beim Öffnen den ganzen Seitenbaum an).</summary>
        public const int MaxPdfPages = 50_000;

        /// <summary>Testhaken: PDFium verhält sich, als fehle die native Bibliothek (wie in einem Bau ohne sie).</summary>
        internal bool SimulateMissingPdfium { get; init; }

        /// <summary>PDFium (Seitenbilder, Seitenzahl vorab) gibt es für Windows, macOS und Linux (native Dateien aus bblanchon.PDFium.*).</summary>
        [SupportedOSPlatformGuard(@"windows"), SupportedOSPlatformGuard(@"macos"), SupportedOSPlatformGuard(@"linux")]
        static bool HasPdfium => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux();

        enum PageState { Read, Failed, Unchecked, OverBudget }

        /// <summary>
        /// Text der ersten <paramref name="maxPages"/> Seiten mit PdfPig, begrenzt durch <see cref="PdfBudget"/>. Eine Seite über dem Budget
        /// oder mit einem Fehler von PdfPig fällt weg, der Text der übrigen bleibt. Seitenbilder (auf Wunsch, wenn Text fehlt) nur von Seiten,
        /// deren Inhalt die Prüfung bestanden hat. Kann PdfPig die ganze Datei nicht lesen, PDFium aber schon, kommen nur Seitenbilder.
        /// </summary>
        DocumentContent ReadPdf(byte[] data, int maxPages, int maxChars, bool images, CancellationToken ct)
        {
            var pdfium = new PdfiumAccess(!SimulateMissingPdfium && HasPdfium);
            PdfBudget budget = PdfPages.Prepare(data, pdfium, out int? counted);
            var sb = new StringBuilder();
            var states = new List<PageState>();
            int letters = 0, total;
            try
            {
                using PdfPages pdf = PdfPages.Open(data, budget);
                total = pdf.Total;
                for (int i = 1; i <= Math.Min(maxPages, total); i++)
                {
                    // genug Text: die übrigen Seiten werden nicht mehr gebraucht
                    if (sb.Length >= maxChars && letters >= MinTextChars) break;
                    ct.ThrowIfCancellationRequested();
                    (PageState state, string text) = pdf.Read(i);
                    states.Add(state);
                    if (text.Length == 0) continue;
                    if (sb.Length > 0) sb.Append("\n\n");
                    sb.Append(text);
                    letters += Letters(text);
                }
            }
            catch (Exception e) when (Skippable(e, budget) && images && pdfium.Available && counted > 0)
            {
                // PdfPig kann die Datei nicht lesen, PDFium schon: nur Seitenbilder (ohne Prüfung des Inhalts – PdfPig fehlt dafür)
                var first = new List<int>();
                for (int i = 0; i < Math.Min(MaxPageImages, Math.Min(maxPages, counted.Value)); i++) first.Add(i);
                List<byte[]> only = pdfium.Render(data, first, ct);
                if (only.Count == 0) throw new InvalidDataException();
                return new DocumentContent("", only, counted.Value, true);
            }
            if (budget.Exceeded) budget.FailDocument();
            bool missing = letters < MinTextChars;
            var renderable = new List<int>();
            for (int i = 0; i < states.Count && renderable.Count < MaxPageImages; i++)
            {
                // nur geprüfte Seiten; PDFium kennt nur so viele Seiten, wie /Count angibt
                if (states[i] is PageState.Read or PageState.Failed && i < (counted ?? int.MaxValue)) renderable.Add(i);
            }
            IReadOnlyList<byte[]> pageImages = missing && images && renderable.Count > 0 ? pdfium.Render(data, renderable, ct) : [];
            // nichts Brauchbares und mindestens eine Seite zu groß: das sagen, statt ein leeres Ergebnis zu liefern
            if (letters == 0 && pageImages.Count == 0 && states.Contains(PageState.OverBudget)) throw new DocumentLimitException();
            return new DocumentContent(Truncate(sb.ToString(), maxChars), pageImages, total, missing);
        }

        /// <summary>
        /// Text für den Index je Seite (Seite n in Pages[n − 1]; eine Seite über dem Budget oder mit einem Fehler von PdfPig bleibt leer,
        /// die Nummern stimmen weiter): die ersten <paramref name="maxPages"/> Seiten, zusammen höchstens <paramref name="maxChars"/> Zeichen
        /// – die Seite, die darüber käme, wird gekürzt, danach endet es (gekürzt). Ist das Budget der ganzen Datei (<see cref="PdfBudget"/>)
        /// nach Seiten mit zusammen mindestens <see cref="MinTextChars"/> Zeichen aufgebraucht, bleiben die gelesenen Seiten, ebenfalls gekürzt
        /// (anders als <see cref="ReadPdf"/>, das für die KI nur die ersten Seiten liest). Weniger als <see cref="MinTextChars"/> Zeichen (ohne
        /// Leerraum) auf allen gelesenen Seiten: <see cref="TextState.NoTextLayer"/>. Nichts lesbar und eine Seite zu groß, oder das Budget der
        /// Datei aufgebraucht, bevor genug Text da war: <see cref="DocumentLimitException"/> (zu groß).
        /// </summary>
        IndexText PdfIndexText(byte[] data, int maxPages, int maxChars, CancellationToken ct)
        {
            var pdfium = new PdfiumAccess(!SimulateMissingPdfium && HasPdfium);
            PdfBudget budget = PdfPages.Prepare(data, pdfium, out _);
            using PdfPages pdf = PdfPages.Open(data, budget);
            var pages = new List<string>();
            long chars = 0;
            int letters = 0;
            bool truncated = pdf.Total > maxPages, overBudget = false;
            for (int i = 1; i <= Math.Min(maxPages, pdf.Total); i++)
            {
                ct.ThrowIfCancellationRequested();
                PageState state;
                string raw;
                try
                {
                    (state, raw) = pdf.Read(i);
                }
                catch (Exception e) when (budget.Exceeded && e is not OperationCanceledException)
                {
                    // das Budget der ganzen Datei (Schriften, Objektströme …) ist aufgebraucht: die gelesenen Seiten bleiben, der Rest fehlt –
                    // „mehr wird abgeschnitten und als gekürzt vermerkt“ (Konzept 5.2); ohne genug Text bis hierher ist die Datei zu groß
                    if (letters < MinTextChars) throw new DocumentLimitException();
                    truncated = true;
                    break;
                }
                overBudget |= state == PageState.OverBudget;
                string text = IndexClean(raw);
                bool over = chars + text.Length > maxChars;
                if (over) text = Truncate(text, (int)(maxChars - chars));
                if (!over || text.Length > 0) pages.Add(text);
                chars += text.Length;
                letters += Letters(text);
                if (over)
                {
                    truncated = true;
                    break;
                }
            }
            if (letters == 0 && overBudget) throw new DocumentLimitException();
            return new IndexText(pages, true, truncated, letters < MinTextChars ? TextState.NoTextLayer : TextState.Indexed, null);
        }

        /// <summary>Zeichen ohne Leerraum.</summary>
        static int Letters(string text)
        {
            int n = 0;
            foreach (char c in text) if (!char.IsWhiteSpace(c)) n++;
            return n;
        }

        /// <summary>
        /// Die mit PdfPig geöffnete PDF und ihre Seiten, jede einzeln gelesen (erst die Prüfung des Inhalts gegen das <see cref="PdfBudget"/>,
        /// dann der Text) – der gemeinsame Weg für den Text für die KI (<see cref="ReadPdf"/>) und den Text je Seite für den Index.
        /// </summary>
        sealed class PdfPages : IDisposable
        {
            readonly PdfDocument _doc;
            readonly PdfBudget _budget;

            PdfPages(PdfDocument doc, PdfBudget budget, int total)
            {
                _doc = doc;
                _budget = budget;
                Total = total;
            }

            /// <summary>Zahl der Seiten nach PdfPig.</summary>
            public int Total { get; }

            /// <summary>
            /// Vor dem Öffnen: Seitenzahl mit PDFium (nach /Count; <paramref name="counted"/>, null ohne PDFium) und der Seitenbaum nach der
            /// Zahl seiner Verweise, bevor PdfPig ihn anlegt. Mehr als <see cref="MaxPdfPages"/> Seiten → <see cref="DocumentLimitException"/>;
            /// Kennwort (PDFium) → <see cref="PdfPasswordProtectedException"/>.
            /// </summary>
            public static PdfBudget Prepare(byte[] data, PdfiumAccess pdfium, out int? counted)
            {
                counted = pdfium.PageCount(data);
                if (counted > MaxPdfPages) throw new DocumentLimitException();
                var budget = new PdfBudget();
                budget.PageTree.ScanFile(data);
                return budget;
            }

            /// <summary>Öffnet die PDF mit PdfPig (fehlende Schriften überspringen statt abzubrechen: der übrige Text reicht meist).</summary>
            public static PdfPages Open(byte[] data, PdfBudget budget)
            {
                var options = new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true, FilterProvider = new LimitedFilterProvider(budget) };
                PdfDocument doc = PdfDocument.Open(data, options);
                try
                {
                    doc.AddPageFactory<PageCheck>(new PageCheckFactory(doc.Structure, budget));
                    int total = doc.NumberOfPages;
                    if (total > MaxPdfPages) throw new DocumentLimitException();
                    return new PdfPages(doc, budget, total);
                }
                catch
                {
                    doc.Dispose();
                    throw;
                }
            }

            /// <summary>Seite <paramref name="number"/> (ab 1): Zustand und Text; ist das Budget der ganzen Datei erschöpft → Ausnahme.</summary>
            public (PageState State, string Text) Read(int number)
            {
                (PageState, string) page = ReadPage(_doc, number, _budget);
                if (_budget.Exceeded) _budget.FailDocument();
                return page;
            }

            public void Dispose() => _doc.Dispose();
        }

        /// <summary>Eine Seite: erst die Prüfung des Inhalts (Budget), dann der Text. Fehler und Grenzen betreffen nur diese Seite.</summary>
        static (PageState, string) ReadPage(PdfDocument doc, int number, PdfBudget budget)
        {
            budget.StartPage();
            try { return ReadCheckedPage(doc, number, budget); }
            finally { budget.EndPage(); }
        }

        static (PageState, string) ReadCheckedPage(PdfDocument doc, int number, PdfBudget budget)
        {
            try { doc.GetPage<PageCheck>(number); }
            catch (Exception e) when (e is PageLimitException || (budget.PageExceeded && Skippable(e, budget))) { return (PageState.OverBudget, ""); }
            catch (Exception e) when (Skippable(e, budget)) { return (PageState.Unchecked, ""); }   // ungeprüft: weder Text noch Bild
            if (budget.PageExceeded) return (PageState.OverBudget, "");
            try
            {
                string text = ContentOrderTextExtractor.GetText(doc.GetPage(number)).Trim();
                return budget.PageExceeded ? (PageState.OverBudget, "") : (PageState.Read, text);
            }
            catch (Exception e) when (e is PageLimitException || (budget.PageExceeded && Skippable(e, budget))) { return (PageState.OverBudget, ""); }
            catch (Exception e) when (Skippable(e, budget)) { return (PageState.Failed, ""); }   // geprüft, nur PdfPig scheitert: Bild möglich
        }

        /// <summary>Ein Fehler von PdfPig, nach dem der Weg über PDFium (oder die nächste Seite) offen bleibt – nicht bei Grenzen der Datei und Kennwort.</summary>
        static bool Skippable(Exception e, PdfBudget budget)
            => !budget.Exceeded && e is not (OperationCanceledException or DocumentLimitException or OutOfMemoryException
                or PdfDocumentEncryptedException or PdfiumMissingException);

        /// <summary>
        /// Zugriff auf PDFium. Fehlt die native Bibliothek (anderer Bau, anderes System), gilt PDFium als nicht vorhanden: die Seitenzahl kommt
        /// dann nur von PdfPig, Seitenbilder enden mit <see cref="PdfiumMissingException"/>.
        /// </summary>
        sealed class PdfiumAccess(bool available)
        {
            [SupportedOSPlatformGuard(@"windows"), SupportedOSPlatformGuard(@"macos"), SupportedOSPlatformGuard(@"linux")]
            public bool Available { get; private set; } = available && HasPdfium;

            /// <summary>Seitenzahl nach PDFium; null ohne PDFium oder wenn PDFium die Datei nicht öffnen kann. Kennwort → Ausnahme.</summary>
            public int? PageCount(byte[] pdf)
            {
                if (!Available) return null;
                try { return Conversion.GetPageCount(pdf); }
                catch (PdfPasswordProtectedException) { throw; }
                catch (PdfException) { return null; }
                catch (Exception e) when (IsMissing(e)) { Available = false; return null; }
            }

            /// <summary>Die Seiten <paramref name="indexes"/> (ab 0) als PNG.</summary>
            public List<byte[]> Render(byte[] pdf, List<int> indexes, CancellationToken ct)
            {
                if (!Available) throw new PdfiumMissingException();
                var list = new List<byte[]>();
                try
                {
                    foreach (int i in indexes)
                    {
                        ct.ThrowIfCancellationRequested();
                        try { list.Add(RenderPage(pdf, i)); }
                        catch (PdfException) { }   // diese Seite kann PDFium nicht darstellen: ohne ihr Bild
                    }
                }
                catch (Exception e) when (IsMissing(e)) { Available = false; throw new PdfiumMissingException(); }
                return list;
            }

            static bool IsMissing(Exception e) => e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException
                || (e is TypeInitializationException t && t.InnerException is { } inner && IsMissing(inner));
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
