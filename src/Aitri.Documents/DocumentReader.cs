using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using PDFtoImage;
using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Exceptions;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;
using S = DocumentFormat.OpenXml.Spreadsheet;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace Aitri
{
    /// <summary>
    /// Liest Text und Seitenbilder für die KI (<see cref="IDocumentReader"/>): PDF mit PdfPig (Text) und PDFium über PDFtoImage (Seitenbilder),
    /// docx/xlsx/pptx mit dem Open XML SDK, txt/md/csv mit <see cref="EncodingDetector"/>, png/jpg mit Skia. Die Datei wird nur über
    /// <see cref="IFileSystem.OpenRead"/> geöffnet, ganz (höchstens <see cref="MaxFileBytes"/>; Textdateien nur so weit wie nötig) in den
    /// Speicher gelesen und gleich wieder geschlossen – die Bibliotheken arbeiten danach nur noch auf der Kopie. Plattformneutral.
    /// </summary>
    public sealed class DocumentReader(IFileSystem fs) : IDocumentReader
    {
        /// <summary>So viele Seiten einer PDF ohne Textebene werden höchstens als Bild geliefert.</summary>
        public const int MaxPageImages = 2;

        /// <summary>Auflösung der Seitenbilder, sofern die längste Seite dabei nicht über <see cref="MaxImageSide"/> kommt.</summary>
        public const int PageDpi = 150;

        /// <summary>Längste Seite eines gelieferten Bildes in Bildpunkten.</summary>
        public const int MaxImageSide = 1600;

        /// <summary>Weniger Zeichen (ohne Leerraum) auf den gelesenen Seiten: der PDF fehlt die Textebene.</summary>
        public const int MinTextChars = 50;

        /// <summary>Größere Dateien werden nicht gelesen (die ganze Datei kommt in den Speicher).</summary>
        public const long MaxFileBytes = 256L << 20;

        /// <summary>Größere Bilder werden nicht dekodiert (Speicher).</summary>
        public const long MaxImagePixels = 150_000_000;

        enum Kind { Pdf, Word, Excel, PowerPoint, Text, Image }

        public async Task<DocumentContent> ReadAsync(string path, int maxPages, int maxChars, bool imagesIfNoText, CancellationToken ct)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxPages, 1);
            ArgumentOutOfRangeException.ThrowIfNegative(maxChars);
            Kind kind = KindOf(path);
            ct.ThrowIfCancellationRequested();
            // Ein Abbruch wirkt sofort, auch wenn eine Bibliothek gerade rechnet; das Lesen im Hintergrund endet an der nächsten Prüfstelle.
            return await Task.Run(() => Read(path, kind, maxPages, maxChars, imagesIfNoText, ct), ct).WaitAsync(ct).ConfigureAwait(false);
        }

        static Kind KindOf(string path)
        {
            string name = FsPath.Name(path);
            int dot = name.LastIndexOf('.');
            string ext = dot > 0 ? name[dot..].ToLowerInvariant() : "";
            return ext switch
            {
                @".pdf" => Kind.Pdf,
                @".docx" => Kind.Word,
                @".xlsx" => Kind.Excel,
                @".pptx" => Kind.PowerPoint,
                @".txt" or @".md" or @".csv" => Kind.Text,
                @".png" or @".jpg" or @".jpeg" => Kind.Image,
                _ => throw new FsException(FsError.Other, path,
                    L.F("Dateityp „{0}“ wird zum Lesen des Inhalts nicht unterstützt.", ext.Length > 0 ? ext : name)),
            };
        }

        DocumentContent Read(string path, Kind kind, int maxPages, int maxChars, bool images, CancellationToken ct)
        {
            if (kind == Kind.Text)
            {
                byte[] head = Load(path, Math.Min(MaxFileBytes, maxChars * 4L + 4), true, ct);
                return new DocumentContent(Truncate(Decode(head), maxChars), [], 1, false);
            }
            // ein Bild ohne Wunsch nach Bildern: nichts zu liefern, nichts zu lesen
            if (kind == Kind.Image && !images) return new DocumentContent("", [], 1, true);
            byte[] data = Load(path, MaxFileBytes, false, ct);
            try
            {
                switch (kind)
                {
                    case Kind.Pdf: return ReadPdf(data, maxPages, maxChars, images, ct);
                    case Kind.Image: return new DocumentContent("", [ImageToPng(data, path, ct)], 1, true);
                    case Kind.Word:
                        return new DocumentContent(Truncate(WordText(data, maxChars, ct), maxChars), [], 1, false);
                    case Kind.Excel:
                    {
                        string text = ExcelText(data, maxPages, maxChars, ct, out int sheets);
                        return new DocumentContent(Truncate(text, maxChars), [], sheets, false);
                    }
                    default:
                    {
                        string text = PowerPointText(data, maxPages, maxChars, ct, out int slides);
                        return new DocumentContent(Truncate(text, maxChars), [], slides, false);
                    }
                }
            }
            catch (PdfDocumentEncryptedException)
            {
                throw new FsException(FsError.Other, path, L.T("Die PDF ist kennwortgeschützt."));
            }
            catch (Exception e) when (e is not (FsException or OperationCanceledException or OutOfMemoryException))
            {
                // Die Bibliotheken werfen bei kaputtem oder fremdem Inhalt sehr verschiedene Ausnahmen – für den Nutzer ist es eine Meldung
                throw new FsException(FsError.Other, path, L.T("Die Datei ist beschädigt oder hat nicht das Format, das ihre Endung erwarten lässt."));
            }
        }

        /// <summary>
        /// Liest die Datei über das Dateisystem in den Speicher: höchstens <paramref name="limit"/> Byte – mit <paramref name="cut"/> wird
        /// dort abgeschnitten, sonst ist eine größere Datei ein Fehler. Lesefehler kommen als <see cref="FsException"/>.
        /// </summary>
        byte[] Load(string path, long limit, bool cut, CancellationToken ct)
        {
            using Stream s = fs.OpenRead(path);
            try
            {
                if (!cut && s.CanSeek && s.Length > limit) throw TooLarge(path);
                var ms = new MemoryStream(s.CanSeek ? (int)Math.Min(s.Length, limit) : 0);
                var buffer = new byte[81920];
                while (ms.Length < limit)
                {
                    ct.ThrowIfCancellationRequested();
                    int n = s.Read(buffer, 0, (int)Math.Min(buffer.Length, limit - ms.Length));
                    if (n == 0) return Bytes(ms);
                    ms.Write(buffer, 0, n);
                }
                if (!cut && s.Read(buffer, 0, 1) > 0) throw TooLarge(path);
                return Bytes(ms);
            }
            catch (Exception e) when (e is (IOException or UnauthorizedAccessException) and not FsException)
            {
                throw new FsException(FsError.Other, path, L.F("Die Datei konnte nicht gelesen werden: {0}", e.Message));
            }
        }

        // der Puffer hat meist schon genau die Dateigröße (vorher gesetzt): dann ohne zweite Kopie
        static byte[] Bytes(MemoryStream ms) => ms.Length == ms.Capacity ? ms.GetBuffer() : ms.ToArray();

        static FsException TooLarge(string path)
            => new(FsError.Other, path, L.F("Datei zu groß zum Lesen (über {0})", Format.Size(MaxFileBytes, CultureInfo.CurrentCulture)));

        /// <summary>Kürzt auf höchstens <paramref name="max"/> Zeichen, ohne ein Ersatzpaar (z. B. Emoji) zu trennen.</summary>
        static string Truncate(string text, int max)
        {
            if (text.Length <= max) return text;
            int n = max;
            if (n > 0 && char.IsHighSurrogate(text[n - 1])) n--;
            return text[..n];
        }

        // ---------- Text ----------

        static string Decode(byte[] head)
        {
            Encoding enc = EncodingDetector.Detect(head);
            ReadOnlySpan<byte> bom = enc.Preamble;
            int skip = head.AsSpan().StartsWith(bom) ? bom.Length : 0;
            return enc.GetString(head, skip, head.Length - skip);
        }

        // ---------- PDF ----------

        static DocumentContent ReadPdf(byte[] data, int maxPages, int maxChars, bool images, CancellationToken ct)
        {
            // fehlende Schriften überspringen statt abzubrechen: der übrige Text reicht der KI meist
            using PdfDocument doc = PdfDocument.Open(data, new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true });
            int total = doc.NumberOfPages;
            int pages = Math.Min(maxPages, total);
            var sb = new StringBuilder();
            int letters = 0;
            for (int i = 1; i <= pages; i++)
            {
                // genug Text: die übrigen Seiten werden nicht mehr gebraucht
                if (sb.Length >= maxChars && letters >= MinTextChars) break;
                ct.ThrowIfCancellationRequested();
                string text = ContentOrderTextExtractor.GetText(doc.GetPage(i)).Trim();
                if (text.Length == 0) continue;
                if (sb.Length > 0) sb.Append("\n\n");
                sb.Append(text);
                foreach (char c in text) if (!char.IsWhiteSpace(c)) letters++;
            }
            bool missing = letters < MinTextChars;
            var pageImages = new List<byte[]>();
            // PDFium gibt es für Windows, macOS und Linux (native Dateien aus den Paketen bblanchon.PDFium.*)
            if (missing && images && (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()))
            {
                for (int i = 0; i < Math.Min(MaxPageImages, pages); i++)
                {
                    ct.ThrowIfCancellationRequested();
                    pageImages.Add(RenderPage(data, i));
                }
            }
            return new DocumentContent(Truncate(sb.ToString(), maxChars), pageImages, total, missing);
        }

        /// <summary>Seite <paramref name="index"/> (ab 0) mit <see cref="PageDpi"/>, bei großen Seiten weniger (längste Seite ≤ <see cref="MaxImageSide"/>).</summary>
        [SupportedOSPlatform(@"windows"), SupportedOSPlatform(@"macos"), SupportedOSPlatform(@"linux")]
        static byte[] RenderPage(byte[] pdf, int index)
        {
            System.Drawing.SizeF size = Conversion.GetPageSize(pdf, index);   // Punkte (1/72 Zoll)
            double longest = Math.Max(size.Width, size.Height);
            int dpi = longest > 0 ? (int)Math.Clamp(Math.Floor(MaxImageSide * 72.0 / longest), 1, PageDpi) : PageDpi;
            using SKBitmap page = Conversion.ToImage(pdf, index, options: new RenderOptions(Dpi: dpi, WithAnnotations: true, WithFormFill: true));
            return ToPng(page, SKEncodedOrigin.TopLeft);
        }

        // ---------- Bilder ----------

        static byte[] ImageToPng(byte[] data, string path, CancellationToken ct)
        {
            using SKData encoded = SKData.CreateCopy(data);
            using SKCodec codec = SKCodec.Create(encoded) ?? throw new InvalidDataException();
            SKImageInfo info = codec.Info;
            if ((long)info.Width * info.Height > MaxImagePixels)
                throw new FsException(FsError.Other, path, L.F("Bild zu groß zum Lesen ({0} × {1} Bildpunkte)", info.Width, info.Height));
            // JPEG lässt sich gleich verkleinert dekodieren (k/8): die kleinste Stufe, die noch mindestens MaxImageSide lang ist
            SKSizeI size = info.Size;
            for (int k = 1; k < 8; k++)
            {
                SKSizeI s = codec.GetScaledDimensions(k / 8f);
                if (Math.Max(s.Width, s.Height) >= MaxImageSide) { size = s; break; }
            }
            ct.ThrowIfCancellationRequested();
            using var bitmap = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
            SKCodecResult r = codec.GetPixels(bitmap.Info, bitmap.GetPixels());
            if (r is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) throw new InvalidDataException(r.ToString());
            return ToPng(bitmap, codec.EncodedOrigin);
        }

        /// <summary>
        /// Zeichnet das Bild auf Weiß (Transparenz), dreht es nach der EXIF-Ausrichtung aufrecht, verkleinert es auf höchstens
        /// <see cref="MaxImageSide"/> und liefert es als PNG.
        /// </summary>
        static byte[] ToPng(SKBitmap source, SKEncodedOrigin origin)
        {
            int w = source.Width, h = source.Height;
            bool turned = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
            int ow = turned ? h : w, oh = turned ? w : h;
            float f = Math.Min(1f, (float)MaxImageSide / Math.Max(ow, oh));
            int tw = Math.Max(1, (int)Math.Round(ow * f)), th = Math.Max(1, (int)Math.Round(oh * f));
            // Bildpunkt (x, y) der Quelle → Lage im aufrechten Bild
            SKMatrix orient = origin switch
            {
                SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
                SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
                SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
                SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
                SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
                SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
                SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
                _ => SKMatrix.Identity,
            };
            using var target = new SKBitmap(new SKImageInfo(tw, th, SKColorType.Rgba8888, SKAlphaType.Opaque));
            using (var canvas = new SKCanvas(target))
            using (SKImage image = SKImage.FromBitmap(source))
            {
                canvas.Clear(SKColors.White);
                canvas.SetMatrix(SKMatrix.CreateScale((float)tw / ow, (float)th / oh).PreConcat(orient));
                canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            }
            using SKData png = target.Encode(SKEncodedImageFormat.Png, 100);
            return png.ToArray();
        }

        // ---------- Office ----------

        /// <summary>Kopfzeilen, Haupttext, Fußzeilen – je Absatz eine Zeile; nur sichtbarer Text (keine gelöschten Stellen, keine Feldbefehle).</summary>
        static string WordText(byte[] data, int maxChars, CancellationToken ct)
        {
            using WordprocessingDocument doc = WordprocessingDocument.Open(new MemoryStream(data, false), false);
            MainDocumentPart main = doc.MainDocumentPart ?? throw new InvalidDataException();
            var sb = new StringBuilder();
            foreach (HeaderPart part in main.HeaderParts) WordPart(part, sb, maxChars, ct);
            WordPart(main, sb, maxChars, ct);
            foreach (FooterPart part in main.FooterParts) WordPart(part, sb, maxChars, ct);
            return sb.ToString();
        }

        static void WordPart(OpenXmlPart part, StringBuilder sb, int maxChars, CancellationToken ct)
        {
            using OpenXmlReader r = OpenXmlReader.Create(part);
            var line = new StringBuilder();
            while (sb.Length < maxChars && r.Read())
            {
                ct.ThrowIfCancellationRequested();
                if (!r.IsStartElement)
                {
                    if (r.ElementType == typeof(W.Paragraph)) AppendLine(sb, line);
                }
                else if (r.ElementType == typeof(W.Text)) line.Append(r.GetText());
                else if (r.ElementType == typeof(W.TabChar)) line.Append('\t');
                else if (r.ElementType == typeof(W.Break) || r.ElementType == typeof(W.CarriageReturn)) line.Append('\n');
            }
        }

        /// <summary>Die ersten <paramref name="maxPages"/> Tabellenblätter: Name, dann je Zeile die Zellen mit Tabulator getrennt.</summary>
        static string ExcelText(byte[] data, int maxPages, int maxChars, CancellationToken ct, out int sheets)
        {
            using SpreadsheetDocument doc = SpreadsheetDocument.Open(new MemoryStream(data, false), false);
            WorkbookPart wb = doc.WorkbookPart ?? throw new InvalidDataException();
            List<string> shared = SharedStrings(wb.SharedStringTablePart, ct);
            var list = new List<S.Sheet>(wb.Workbook?.Sheets?.Elements<S.Sheet>() ?? []);
            sheets = list.Count;
            var sb = new StringBuilder();
            for (int i = 0; i < Math.Min(maxPages, list.Count) && sb.Length < maxChars; i++)
            {
                if (list[i].Id?.Value is not { } id || wb.GetPartById(id) is not WorksheetPart ws) continue;
                AppendLine(sb, new StringBuilder(list[i].Name?.Value ?? ""));
                using OpenXmlReader r = OpenXmlReader.Create(ws);
                var row = new StringBuilder();
                string? type = null, value = null;
                var inline = new StringBuilder();
                bool cells = false;
                while (sb.Length < maxChars && r.Read())
                {
                    ct.ThrowIfCancellationRequested();
                    Type t = r.ElementType;
                    if (r.IsStartElement)
                    {
                        if (t == typeof(S.Cell))
                        {
                            type = null; value = null; inline.Clear();
                            foreach (OpenXmlAttribute a in r.Attributes) if (a.LocalName == @"t") type = a.Value;
                        }
                        else if (t == typeof(S.CellValue)) value = r.GetText();
                        else if (t == typeof(S.Text)) inline.Append(r.GetText());
                    }
                    else if (t == typeof(S.Cell))
                    {
                        string cell = type switch
                        {
                            @"s" => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n < shared.Count ? shared[n] : "",
                            @"inlineStr" => inline.ToString(),
                            _ => value ?? "",
                        };
                        if (cell.Length == 0) continue;
                        if (cells) row.Append('\t');
                        row.Append(cell);
                        cells = true;
                    }
                    else if (t == typeof(S.Row))
                    {
                        AppendLine(sb, row);
                        cells = false;
                    }
                }
            }
            return sb.ToString();
        }

        static List<string> SharedStrings(SharedStringTablePart? part, CancellationToken ct)
        {
            var list = new List<string>();
            if (part == null) return list;
            using OpenXmlReader r = OpenXmlReader.Create(part);
            var item = new StringBuilder();
            bool phonetic = false;
            while (r.Read())
            {
                ct.ThrowIfCancellationRequested();
                Type t = r.ElementType;
                if (t == typeof(S.PhoneticRun)) phonetic = r.IsStartElement;   // Lesehilfe (Furigana), kein Text der Zelle
                else if (t == typeof(S.Text) && r.IsStartElement && !phonetic) item.Append(r.GetText());
                else if (t == typeof(S.SharedStringItem) && r.IsEndElement)
                {
                    list.Add(item.ToString());
                    item.Clear();
                }
            }
            return list;
        }

        /// <summary>Die ersten <paramref name="maxPages"/> Folien in ihrer Reihenfolge, je Absatz eine Zeile.</summary>
        static string PowerPointText(byte[] data, int maxPages, int maxChars, CancellationToken ct, out int slides)
        {
            using PresentationDocument doc = PresentationDocument.Open(new MemoryStream(data, false), false);
            PresentationPart pp = doc.PresentationPart ?? throw new InvalidDataException();
            var ids = new List<P.SlideId>(pp.Presentation?.SlideIdList?.Elements<P.SlideId>() ?? []);
            slides = ids.Count;
            var sb = new StringBuilder();
            for (int i = 0; i < Math.Min(maxPages, ids.Count) && sb.Length < maxChars; i++)
            {
                if (ids[i].RelationshipId?.Value is not { } id || pp.GetPartById(id) is not SlidePart slide) continue;
                using OpenXmlReader r = OpenXmlReader.Create(slide);
                var line = new StringBuilder();
                while (sb.Length < maxChars && r.Read())
                {
                    ct.ThrowIfCancellationRequested();
                    if (r.ElementType == typeof(A.Paragraph) && r.IsEndElement) AppendLine(sb, line);
                    else if (r.ElementType == typeof(A.Text) && r.IsStartElement) line.Append(r.GetText());
                }
            }
            return sb.ToString();
        }

        /// <summary>Hängt die Zeile an (leere nicht) und leert sie.</summary>
        static void AppendLine(StringBuilder sb, StringBuilder line)
        {
            if (line.Length == 0) return;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(line);
            line.Clear();
        }
    }
}
