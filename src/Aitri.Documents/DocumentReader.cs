using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using PDFtoImage.Exceptions;
using SkiaSharp;
using UglyToad.PdfPig.Exceptions;

namespace Aitri
{
    /// <summary>
    /// Liest Text und Seitenbilder für die KI: PDF mit PdfPig (Text) und PDFium über PDFtoImage (Seitenbilder), docx/xlsx/pptx mit dem Open
    /// XML SDK, txt/md/csv mit <see cref="EncodingDetector"/>, png/jpg mit Skia. Er öffnet keine Datei: er liest den Inhalt aus einem Strom
    /// (die Bytes, die ai.TRI über sein Dateisystem gelesen hat, <see cref="IsolatedDocumentReader.Load"/>, Ruling R31), ganz (höchstens
    /// <see cref="MaxFileBytes"/>; Textdateien nur so weit wie nötig) in den Speicher – die Bibliotheken arbeiten nur auf dieser Kopie.
    /// Speicher und Arbeit sind auch bei präparierten Dateien begrenzt (Zip- und Kompressionsbomben, riesige Seiten, Seitenbäume und Bilder),
    /// damit der Normalfall klein und schnell bleibt. Benutzt wird er nur im abgeschotteten Leseprozess (<see cref="DocumentReaderHost"/>;
    /// ai.TRI liest über <see cref="IsolatedDocumentReader"/>, der auch Abstürze, Speicher- und Zeitgrenzen abfängt, die diese Grenzen nicht
    /// abdecken). Plattformneutral.
    /// </summary>
    public sealed partial class DocumentReader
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

        /// <summary>Größere Bilder werden nicht dekodiert (Speicher: 4 Byte je Bildpunkt).</summary>
        public const long MaxImagePixels = 50_000_000;

        enum Kind { Pdf, Word, Excel, PowerPoint, Text, Image }

        /// <summary>Die Datei ist größer als <see cref="MaxFileBytes"/> (für den Index: <see cref="TextState.TooLarge"/>).</summary>
        internal sealed class FileTooLargeException(string path, string message) : FsException(FsError.Other, path, message);

        /// <summary>
        /// Liest den Inhalt <paramref name="content"/> einer Datei namens <paramref name="name"/>: der Typ ergibt sich aus der Endung, in
        /// Fehlern (<see cref="FsException"/>) steht <paramref name="name"/> als Pfad. Bei Text genügt der Anfang (siehe
        /// <see cref="ReadLimit"/>), sonst muss es die ganze Datei sein (über <see cref="MaxFileBytes"/>: Fehler). Die Werte wie bei
        /// <see cref="IDocumentReader.ReadAsync"/>; Abbruch über <paramref name="ct"/> wirkt sofort.
        /// </summary>
        public async Task<DocumentContent> ReadAsync(Stream content, string name, int maxPages, int maxChars, bool imagesIfNoText, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(content);
            ArgumentOutOfRangeException.ThrowIfLessThan(maxPages, 1);
            ArgumentOutOfRangeException.ThrowIfNegative(maxChars);
            if (WithoutReading(name, imagesIfNoText) is { } nothing) return nothing;
            Kind kind = KindOf(name);
            ct.ThrowIfCancellationRequested();
            // Ein Abbruch wirkt sofort, auch wenn eine Bibliothek gerade rechnet; das Lesen im Hintergrund endet an der nächsten Prüfstelle.
            return await Task.Run(() => Read(content, name, kind, maxPages, maxChars, imagesIfNoText, ct), ct).WaitAsync(ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Text für den Index aus dem Inhalt <paramref name="content"/> einer Datei namens <paramref name="name"/> (Typ aus der Endung, nur
        /// <see cref="ContentTypes.IsIndexed"/>): PDF je Seite (<see cref="IndexText.Paged"/>), docx und Textdateien als eine „Seite“, höchstens
        /// <see cref="IndexLimits.MaxPages"/> Seiten und <see cref="IndexLimits.MaxChars"/> Zeichen (mehr: gekürzt), Text in Normalform C ohne
        /// weiche Trennstriche. Fehler kommen nie als Ausnahme, sondern als Zustand mit Grund (die Meldungen wie beim Lesen für die KI); nur ein
        /// Abbruch über <paramref name="ct"/> wirft.
        /// </summary>
        public Task<IndexText> ReadIndexTextAsync(Stream content, string name, CancellationToken ct)
            => ReadIndexTextAsync(content, name, IndexLimits.MaxPages, IndexLimits.MaxChars, ct);

        /// <summary>Wie <see cref="ReadIndexTextAsync(Stream, string, CancellationToken)"/> mit eigenen Grenzen (Leseprozess, Tests).</summary>
        internal async Task<IndexText> ReadIndexTextAsync(Stream content, string name, int maxPages, int maxChars, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(content);
            ArgumentOutOfRangeException.ThrowIfLessThan(maxPages, 1);
            ArgumentOutOfRangeException.ThrowIfNegative(maxChars);
            if (!ContentTypes.IsIndexed(name)) return NotIndexed(name);
            Kind kind = KindOf(name);
            ct.ThrowIfCancellationRequested();
            return await Task.Run(() => ReadIndexText(content, name, kind, maxPages, maxChars, ct), ct).WaitAsync(ct).ConfigureAwait(false);
        }

        IndexText ReadIndexText(Stream content, string path, Kind kind, int maxPages, int maxChars, CancellationToken ct)
        {
            try
            {
                long limit = ReadLimit(path, maxChars, out bool cut);
                byte[] data = Load(content, path, limit, cut, ct);
                switch (kind)
                {
                    case Kind.Pdf: return PdfIndexText(data, maxPages, maxChars, ct);
                    case Kind.Word:
                        if (IsEncryptedPackage(data)) return Failed(TextState.Protected, L.T("Das Dokument ist kennwortgeschützt."));
                        return OnePage(WordText(data, maxChars + 1, ct), maxChars);   // ein Zeichen mehr: so ist „gekürzt“ erkennbar
                    default: return OnePage(Decode(data), maxChars);
                }
            }
            catch (FileTooLargeException e)
            {
                return Failed(TextState.TooLarge, e.Message);
            }
            catch (Exception e) when (e is PdfDocumentEncryptedException or PdfPasswordProtectedException)
            {
                return Failed(TextState.Protected, L.T("Die PDF ist kennwortgeschützt."));
            }
            catch (Exception e) when (e is DocumentLimitException or OutOfMemoryException || IsPartTooLarge(e))
            {
                return Failed(TextState.TooLarge, L.T("Die Datei enthält zu große Datenmengen, um sie zu lesen."));
            }
            catch (FsException e)
            {
                return Failed(TextState.Unreadable, e.Message);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return Failed(TextState.Unreadable, L.T("Die Datei ist beschädigt oder hat nicht das Format, das ihre Endung erwarten lässt."));
            }
        }

        /// <summary>Weicher Trennstrich (U+00AD), als Zeichen geschrieben (ein Text-Literal hielte das Sprachwerkzeug für übersetzbar).</summary>
        static readonly string SoftHyphen = new('\u00AD', 1);

        /// <summary>Eine „Seite“ ohne Nummer (docx, Textdatei): bereinigt, höchstens <paramref name="maxChars"/> Zeichen.</summary>
        static IndexText OnePage(string raw, int maxChars)
        {
            string text = IndexClean(raw);
            bool truncated = raw.Length > maxChars || text.Length > maxChars;
            return new IndexText([Truncate(text, maxChars)], false, truncated, TextState.Indexed, null);
        }

        /// <summary>
        /// Text für den Index (F4): Unicode-Normalform C (ein zerlegter Umlaut wird zusammengesetzt) und ohne weiche Trennstriche (U+00AD) –
        /// Index und Suche ohne Index vergleichen ordinal ohne Groß/Klein und sehen so denselben Text. Einzelne Ersatzzeichen (ungültiges
        /// Unicode, lässt sich nicht normalisieren) werden zu U+FFFD.
        /// </summary>
        internal static string IndexClean(string text)
        {
            if (text.Contains(SoftHyphen[0])) text = text.Replace(SoftHyphen, "", StringComparison.Ordinal);
            try
            {
                return text.Normalize(NormalizationForm.FormC);
            }
            catch (ArgumentException)
            {
                var sb = new StringBuilder(text.Length);
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) sb.Append(c).Append(text[++i]);
                    else sb.Append(char.IsSurrogate(c) ? '\uFFFD' : c);
                }
                try { return sb.ToString().Normalize(NormalizationForm.FormC); }
                catch (ArgumentException) { return sb.ToString(); }
            }
        }

        /// <summary>
        /// So viel einer Datei braucht das Lesen höchstens: bei Text der Anfang (<paramref name="cut"/> = true, längere Dateien werden dort
        /// abgeschnitten), sonst die ganze Datei bis <see cref="MaxFileBytes"/> (größere sind ein Fehler). Unbekannter Typ:
        /// <see cref="FsException"/> (wie <see cref="WithoutReading"/>).
        /// </summary>
        internal static long ReadLimit(string path, int maxChars, out bool cut)
        {
            cut = KindOf(path) == Kind.Text;
            return cut ? Math.Min(MaxFileBytes, maxChars * 4L + 4) : MaxFileBytes;
        }

        /// <summary>
        /// Was sich ohne Lesen sagen lässt: unbekannter Dateityp → <see cref="FsException"/>; ein Bild ohne Wunsch nach Bildern → der leere
        /// Inhalt (nichts zu liefern, nichts zu lesen); sonst null (die Datei muss gelesen werden).
        /// </summary>
        internal static DocumentContent? WithoutReading(string path, bool images)
            => KindOf(path) == Kind.Image && !images ? new DocumentContent("", [], 1, true) : null;

        /// <summary>„Dateityp wird nicht unterstützt“ für eine Datei, deren Text nicht in den Index kommt (<see cref="ContentTypes.IsIndexed"/>).</summary>
        internal static IndexText NotIndexed(string path)
        {
            string name = FsPath.Name(path);
            int dot = name.LastIndexOf('.');
            string ext = dot > 0 ? name[dot..].ToLowerInvariant() : "";
            return Failed(TextState.Unsupported, L.F("Dateityp „{0}“ wird zum Lesen des Inhalts nicht unterstützt.", ext.Length > 0 ? ext : name));
        }

        /// <summary>Kein Text, nur der Zustand mit Grund.</summary>
        internal static IndexText Failed(TextState state, string reason) => new([], false, false, state, reason);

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

        DocumentContent Read(Stream content, string path, Kind kind, int maxPages, int maxChars, bool images, CancellationToken ct)
        {
            long limit = ReadLimit(path, maxChars, out bool cut);
            byte[] data = Load(content, path, limit, cut, ct);
            if (kind == Kind.Text) return new DocumentContent(Truncate(Decode(data), maxChars), [], 1, false);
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
            catch (Exception e) when (e is PdfDocumentEncryptedException or PdfPasswordProtectedException)
            {
                throw new FsException(FsError.Other, path, L.T("Die PDF ist kennwortgeschützt."));
            }
            catch (Exception e) when (e is DocumentLimitException or OutOfMemoryException || IsPartTooLarge(e))
            {
                throw new FsException(FsError.Other, path, L.T("Die Datei enthält zu große Datenmengen, um sie zu lesen."));
            }
            catch (PdfiumMissingException)
            {
                throw new FsException(FsError.Other, path, L.T("Seitenbilder sind nicht möglich: die PDF-Bibliothek PDFium fehlt."));
            }
            catch (Exception e) when (e is not (FsException or OperationCanceledException))
            {
                // Die Bibliotheken werfen bei kaputtem oder fremdem Inhalt sehr verschiedene Ausnahmen – für den Nutzer ist es eine Meldung
                throw new FsException(FsError.Other, path, L.T("Die Datei ist beschädigt oder hat nicht das Format, das ihre Endung erwarten lässt."));
            }
        }

        /// <summary>
        /// Ein Teil einer Office-Datei ist größer als <see cref="MaxPartChars"/>: das Open XML SDK meldet es als <see cref="XmlException"/> des
        /// XmlReader (MaxCharactersInDocument; die Meldung nennt die Einstellung beim Namen), auch eingepackt.
        /// </summary>
        static bool IsPartTooLarge(Exception? e)
        {
            for (; e != null; e = e.InnerException)
                if (e is XmlException && e.Message.Contains(@"MaxCharactersInDocument", StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>
        /// Liest den Strom <paramref name="s"/> (Datei <paramref name="path"/>) in den Speicher: höchstens <paramref name="limit"/> Byte – mit
        /// <paramref name="cut"/> wird dort abgeschnitten, sonst ist eine größere Datei ein Fehler. Lesefehler kommen als
        /// <see cref="FsException"/>. Ein sichtbarer <see cref="MemoryStream"/> vom Anfang an (der Leseprozess) wird ohne Kopie übernommen.
        /// </summary>
        internal static byte[] Load(Stream s, string path, long limit, bool cut, CancellationToken ct)
        {
            if (s is MemoryStream m && m.Position == 0 && m.TryGetBuffer(out ArraySegment<byte> whole) && whole.Offset == 0
                && whole.Count == whole.Array!.Length)
            {
                if (whole.Count <= limit) return whole.Array;
                if (!cut) throw TooLarge(path);
                return whole.Array[..(int)limit];
            }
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

        internal static FsException TooLarge(string path)
            => new FileTooLargeException(path, L.F("Datei zu groß zum Lesen (über {0})", Format.Size(MaxFileBytes, CultureInfo.CurrentCulture)));

        /// <summary>Kürzt auf höchstens <paramref name="max"/> Zeichen, ohne ein Ersatzpaar (z. B. Emoji) zu trennen.</summary>
        internal static string Truncate(string text, int max)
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

        // ---------- Bilder ----------

        static byte[] ImageToPng(byte[] data, string path, CancellationToken ct)
        {
            using SKData encoded = SKData.CreateCopy(data);
            using SKCodec codec = SKCodec.Create(encoded) ?? throw new InvalidDataException();
            SKImageInfo info = codec.Info;
            // JPEG lässt sich gleich verkleinert dekodieren (k/8): die kleinste Stufe, die noch mindestens MaxImageSide lang ist
            SKSizeI size = info.Size;
            for (int k = 1; k < 8; k++)
            {
                SKSizeI s = codec.GetScaledDimensions(k / 8f);
                if (Math.Max(s.Width, s.Height) >= MaxImageSide) { size = s; break; }
            }
            // Grenze für das, was wirklich dekodiert wird (große Kamerafotos passen verkleinert). Nur ein JPEG, das Zeile für Zeile
            // dekodiert wird (sequenziell), braucht verkleinert weniger Speicher; ein progressives legt libjpeg vorher ganz an (alle
            // Koeffizienten, 600 Byte mit 20000 × 20000 → 1,2 GB): dort zählt die Originalgröße
            SKSizeI counted = IsSequentialJpeg(data) ? size : info.Size;
            if ((long)counted.Width * counted.Height > MaxImagePixels)
                throw new FsException(FsError.Other, path, L.F("Bild zu groß zum Lesen ({0} × {1} Bildpunkte)", info.Width, info.Height));
            ct.ThrowIfCancellationRequested();
            using var bitmap = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
            SKCodecResult r = codec.GetPixels(bitmap.Info, bitmap.GetPixels());
            if (r is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) throw new InvalidDataException(r.ToString());
            return ToPng(bitmap, codec.EncodedOrigin);
        }

        /// <summary>
        /// Ein JPEG, dessen erster Bildkopf (SOF) sequenziell mit Huffman-Kodierung ist (SOF0 Baseline, SOF1 Extended) – nur dann dekodiert
        /// libjpeg verkleinert Zeile für Zeile. Alles andere (progressiv, verlustfrei, arithmetisch, kein JPEG, nicht lesbar): false.
        /// </summary>
        internal static bool IsSequentialJpeg(ReadOnlySpan<byte> d)
        {
            if (d.Length < 4 || d[0] != 0xFF || d[1] != 0xD8) return false;
            int i = 2;
            while (i + 3 < d.Length)
            {
                if (d[i] != 0xFF) return false;
                int marker = d[i + 1];
                if (marker == 0xFF) { i++; continue; }   // Füllbyte
                if (marker is 0x01 or >= 0xD0 and <= 0xD7) { i += 2; continue; }   // ohne Länge
                if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC)) return marker is 0xC0 or 0xC1;
                if (marker is 0xD9 or 0xDA) return false;   // Ende oder Bilddaten vor dem Bildkopf
                i += 2 + (d[i + 2] << 8 | d[i + 3]);
            }
            return false;
        }

        /// <summary>
        /// Zeichnet das Bild auf Weiß (Transparenz), dreht es nach der EXIF-Ausrichtung aufrecht, verkleinert es auf höchstens
        /// <see cref="MaxImageSide"/> und liefert es als PNG – wird das PNG größer als <see cref="IDocumentReader.MaxImageBytes"/>, so oft um ein
        /// Viertel kleiner gezeichnet, bis es passt. Die Quelle wird dabei unveränderlich (keine Kopie ihrer Bildpunkte).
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
            // unveränderlich: SKImage teilt sich dann die Bildpunkte, statt sie zu kopieren
            source.SetImmutable();
            using SKImage image = SKImage.FromBitmap(source);
            while (true)
            {
                using var target = new SKBitmap(new SKImageInfo(tw, th, SKColorType.Rgba8888, SKAlphaType.Opaque));
                using (var canvas = new SKCanvas(target))
                {
                    canvas.Clear(SKColors.White);
                    canvas.SetMatrix(SKMatrix.CreateScale((float)tw / ow, (float)th / oh).PreConcat(orient));
                    canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                }
                using SKData png = target.Encode(SKEncodedImageFormat.Png, 100);
                // zu groß für die Anbieter (Ruling R33): kleiner zeichnen; ein Bild von MinShrinkSide Bildpunkten passt immer
                if (png.Size <= IDocumentReader.MaxImageBytes || Math.Max(tw, th) <= MinShrinkSide) return png.ToArray();
                tw = Math.Max(1, tw * 3 / 4);
                th = Math.Max(1, th * 3 / 4);
            }
        }

        /// <summary>Kleiner wird ein Bild beim Verkleinern auf die Größengrenze nicht (so groß ist ein PNG höchstens rund 160 KB).</summary>
        const int MinShrinkSide = 200;
    }
}
