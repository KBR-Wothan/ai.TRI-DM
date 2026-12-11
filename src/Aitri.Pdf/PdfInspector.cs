using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Xml;
using PDFtoImage;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using PdfSharp.Pdf.Security;
using SkiaSharp;
using PigDocument = UglyToad.PdfPig.PdfDocument;
using PigOptions = UglyToad.PdfPig.ParsingOptions;

namespace Aitri
{
    /// <summary>Im Hilfsprozess fehlt eine Bibliothek (z. B. die native PDFium-Datei): die Prüfung ist dort gar nicht möglich.</summary>
    internal sealed class PdfToolUnavailableException(string what) : Exception(what);

    /// <summary>
    /// Eingangsprüfung einer PDF (Konzept Belegeingang 5.2, Nr. 2–6). <b>Läuft nur im Hilfsprozess aitri-pdftool</b> (und in Tests), nie im
    /// Prozess von ai.TRI: fremde PDFs öffnen dort PDFsharp, PDFium und PdfPig. Bekommt die Bytes der Datei, öffnet selbst keine Datei.
    /// Reihenfolge: Signatur → Öffnen (Kennwort, Fehler) → Seitenzahl (keine, zu viele) → jede Seite darstellbar → aktive Inhalte
    /// (mit der Ausnahme E-Rechnung) → angenommen, mit Textebene je Seite. Liefert ein Ergebnis ohne Texte (<see cref="PdfInspection"/>);
    /// Fehler der Bibliotheken werden zum Ergebnis, nur eine fehlende Bibliothek wirft (<see cref="PdfToolUnavailableException"/>).
    /// </summary>
    internal static class PdfInspector
    {
        /// <summary>In so vielen Bytes am Anfang muss <c>%PDF-</c> stehen.</summary>
        public const int SignatureWindow = 1024;

        /// <summary>So viele Buchstaben oder Ziffern braucht eine Seite, damit sie als Seite mit Text gilt.</summary>
        public const int MinTextChars = 20;

        /// <summary>Auflösung der Probe, ob sich jede Seite darstellen lässt.</summary>
        public const int RenderDpi = 36;

        /// <summary>Längste Seite eines Probebilds in Bildpunkten (auch bei absurden Seitenmaßen).</summary>
        public const int MaxRenderSide = 2000;

        /// <summary>So groß darf eine eingebettete Rechnungs-XML entpackt höchstens sein (10 MB); das Entpacken bricht darüber ab.</summary>
        public const long MaxInvoiceXmlBytes = 10L << 20;

        /// <summary>So viele Aktionen einer Kette (<c>/Next</c>) werden für <c>/OpenAction</c> und <c>/AA</c> höchstens verfolgt.</summary>
        const int MaxActionChain = 64;

        static readonly string[] InvoiceNames = [@"factur-x.xml", @"zugferd-invoice.xml", @"xrechnung.xml"];
        const string CiiRoot = @"CrossIndustryInvoice";
        const string CiiNamespace = @"urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100";
        const string Zugferd1Root = @"CrossIndustryDocument";
        const string Zugferd1Namespace = @"urn:ferd:CrossIndustryDocument:invoice:1p0";

        static readonly byte[] Signature = @"%PDF-"u8.ToArray();

        public static PdfInspection Inspect(byte[] data, int maxPages, CancellationToken ct = default)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxPages, 1);
            try
            {
                return InspectCore(data, maxPages, ct);
            }
            catch (Exception e) when (e is not (OperationCanceledException or PdfToolUnavailableException))
            {
                // unerwartet (auch zu wenig Speicher): nur die Art, keine Meldung aus der Datei
                return PdfInspection.Of(PdfReason.CheckFailed, message: e.GetType().Name);
            }
        }

        /// <summary>Stelle von <c>%PDF-</c> in den ersten <see cref="SignatureWindow"/> Bytes, -1 wenn es dort nicht steht.</summary>
        internal static int SignatureAt(ReadOnlySpan<byte> data) => data[..Math.Min(data.Length, SignatureWindow)].IndexOf(Signature);

        static PdfInspection InspectCore(byte[] data, int maxPages, CancellationToken ct)
        {
            int start = SignatureAt(data);
            if (start < 0) return PdfInspection.Of(PdfReason.NoSignature);
            // Kopf nicht am Anfang: die Bibliotheken bekommen die Datei ab dem Kopf (Lage der Objekte wie bei PDFium vom Kopf an gezählt)
            byte[] pdf = start == 0 ? data : data[start..];

            bool passwordAsked = false;
            PdfDocument? opened;
            try
            {
                opened = PdfReader.Open(new MemoryStream(pdf, false), PdfDocumentOpenMode.Import, args =>
                {
                    passwordAsked = true;
                    args.Abort = true;
                });
            }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
            {
                if (passwordAsked) return PdfInspection.Of(PdfReason.PasswordRequired);
                return PdfInspection.Of(PdfReason.OpenFailed, message: e.Message);
            }
            // ohne Kennwort nicht zu öffnen: PDFsharp fragt nach einem und liefert nach dem Abbruch kein Dokument
            if (passwordAsked || opened == null) return PdfInspection.Of(PdfReason.PasswordRequired);

            using PdfDocument doc = opened;
            int pages;
            try { pages = doc.PageCount; }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
            {
                return PdfInspection.Of(PdfReason.OpenFailed, message: e.Message);
            }
            Findings f = Scan(doc, ct);
            PdfInspection Result(PdfReason reason, int page = 0)
                => new(reason, pages, f.Encrypted, f.Signed, false, null, page, "", [], 0);

            if (pages == 0) return Result(PdfReason.NoPages);
            if (pages > maxPages) return Result(PdfReason.TooManyPages);
            int unrenderable = FirstUnrenderablePage(pdf, pages, ct);
            if (unrenderable > 0) return Result(PdfReason.PageNotRenderable, unrenderable);

            (List<PdfActiveItem> active, int files, string? invoice) = Active(f);
            if (active.Count > 0) return Result(PdfReason.ActiveContent) with { Active = active, EmbeddedFiles = files };
            return Result(PdfReason.None) with { TextOnEveryPage = HasTextOnEveryPage(pdf, pages, ct), EInvoiceXml = invoice, EmbeddedFiles = files };
        }

        // ---------- Objekte ----------

        /// <summary>Eine eingebettete Datei (ein Dateistrom) und die Namen der Dateiangaben, die auf ihn verweisen.</summary>
        sealed class EmbeddedFile(PdfDictionary stream)
        {
            public PdfDictionary Stream { get; } = stream;
            public List<string> Names { get; } = [];
        }

        /// <summary>Was die Durchsicht aller Objekte gefunden hat.</summary>
        sealed class Findings
        {
            public bool JavaScript, Launch, AutoAction, Signed, Encrypted;

            /// <summary>Verschiedene Dateiströme, gleich woher verwiesen (<c>/EmbeddedFiles</c>, <c>/AF</c>, Anhang-Anmerkung), nach Objektnummer.</summary>
            public readonly SortedDictionary<PdfObjectID, EmbeddedFile> Files = new();

            public EmbeddedFile File(PdfObjectID id, PdfDictionary stream)
            {
                if (!Files.TryGetValue(id, out EmbeddedFile? file)) Files[id] = file = new EmbeddedFile(stream);
                return file;
            }
        }

        /// <summary>
        /// Geht durch alle Objekte der Datei (auch solche, auf die nichts verweist) und durch jedes darin enthaltene Wörterbuch und jede
        /// Liste – ohne Rekursion (tief verschachtelte Dateien) und ohne Verweisen zu folgen (jedes Objekt kommt ohnehin an die Reihe).
        /// </summary>
        static Findings Scan(PdfDocument doc, CancellationToken ct)
        {
            var f = new Findings();
            var seen = new HashSet<PdfItem>(ReferenceEqualityComparer.Instance);
            var pending = new Stack<PdfItem>();
            foreach (PdfObject root in doc.Internals.GetAllObjects())
            {
                ct.ThrowIfCancellationRequested();
                // das Verschlüsselungswörterbuch (/Encrypt): geöffnet ist die Datei schon, also nur Rechteschutz
                if (root is PdfStandardSecurityHandler) f.Encrypted = true;
                pending.Push(root);
                while (pending.TryPop(out PdfItem? item))
                {
                    if (!seen.Add(item)) continue;
                    if (item is PdfDictionary d)
                    {
                        Visit(d, f);
                        foreach (PdfItem? v in d.Elements.Values) if (v is PdfDictionary or PdfArray) pending.Push(v);
                    }
                    else if (item is PdfArray a)
                    {
                        foreach (PdfItem v in a.Elements) if (v is PdfDictionary or PdfArray) pending.Push(v);
                    }
                }
            }
            return f;
        }

        static void Visit(PdfDictionary d, Findings f)
        {
            PdfDictionary.DictionaryElements e = d.Elements;
            // Skript: Eintrag /JS (Aktion) oder /JavaScript (Namensbaum der Dokument-Skripte), Aktion /S /JavaScript
            if (e.ContainsKey(@"/JS") || e.ContainsKey(@"/JavaScript")) f.JavaScript = true;
            string? action = NameOf(e[@"/S"]);
            if (action == @"/JavaScript") f.JavaScript = true;
            if (action == @"/Launch") f.Launch = true;
            if (e.ContainsKey(@"/ByteRange") && e.ContainsKey(@"/Contents")) f.Signed = true;

            // Dateistrom, auch ohne Dateiangabe
            if (NameOf(e[@"/Type"]) == @"/EmbeddedFile" && d.Reference is { } self && HasStream(d)) f.File(self.ObjectID, d);
            // Dateiangabe mit eingebetteter Datei: jeder Strom unter /EF (/F, /UF, /DOS, /Mac, /Unix) mit dem Namen der Angabe
            if (Resolve(e[@"/EF"]) is PdfDictionary ef)
            {
                string? name = FileSpecName(e);
                foreach (PdfItem? v in ef.Elements.Values)
                {
                    if (v is PdfReference { Value: PdfDictionary stream } r && HasStream(stream))
                    {
                        EmbeddedFile file = f.File(r.ObjectID, stream);
                        if (name != null && !file.Names.Contains(name, StringComparer.Ordinal)) file.Names.Add(name);
                    }
                }
            }
            // automatische Aktionen: beim Öffnen (/OpenAction) und bei Ereignissen (/AA, je Auslöser eine Aktion)
            if (e.ContainsKey(@"/OpenAction") && IsScriptOrLaunch(e[@"/OpenAction"])) f.AutoAction = true;
            if (Resolve(e[@"/AA"]) is PdfDictionary aa && aa.Elements.Values.Any(IsScriptOrLaunch)) f.AutoAction = true;
        }

        static bool HasStream(PdfDictionary d)
        {
            PdfDictionary.PdfStream? s = d.Stream;
            return s != null;
        }

        /// <summary>Folgt einer Aktion und ihrer Kette (<c>/Next</c>, auch als Liste): Skript- oder Start-Aktion dabei?</summary>
        static bool IsScriptOrLaunch(PdfItem? first)
        {
            var seen = new HashSet<PdfItem>(ReferenceEqualityComparer.Instance);
            var pending = new Stack<PdfItem?>();
            pending.Push(first);
            int steps = 0;
            while (pending.TryPop(out PdfItem? next) && steps++ < MaxActionChain)
            {
                PdfItem? value = Resolve(next);
                if (value == null || !seen.Add(value)) continue;
                if (value is PdfArray list)
                {
                    foreach (PdfItem x in list.Elements) pending.Push(x);
                    continue;
                }
                if (value is not PdfDictionary d) continue;
                if (NameOf(d.Elements[@"/S"]) is @"/JavaScript" or @"/Launch" || d.Elements.ContainsKey(@"/JS")) return true;
                pending.Push(d.Elements[@"/Next"]);
            }
            return false;
        }

        static PdfItem? Resolve(PdfItem? item) => item is PdfReference r ? r.Value : item;

        static string? NameOf(PdfItem? item) => Resolve(item) is PdfName n ? n.Value : null;

        static string? StringOf(PdfItem? item) => Resolve(item) switch
        {
            PdfString s => s.Value,
            PdfName n => n.Value.TrimStart('/'),
            _ => null,
        };

        /// <summary>Name einer Dateiangabe: <c>/UF</c>, sonst <c>/F</c>; null ohne Namen.</summary>
        static string? FileSpecName(PdfDictionary.DictionaryElements e)
        {
            string? name = StringOf(e[@"/UF"]);
            if (string.IsNullOrEmpty(name)) name = StringOf(e[@"/F"]);
            return string.IsNullOrEmpty(name) ? null : name;
        }

        // ---------- aktive Inhalte, Ausnahme E-Rechnung ----------

        /// <summary>
        /// Die aktiven Inhalte (je Art einmal, eingebettete Dateien mit Namen, höchstens <see cref="PdfInspection.MaxShownFiles"/>), die Zahl
        /// der eingebetteten Dateien und der Name der angenommenen Rechnungs-XML. Genau eine eingebettete Datei mit dem Namen einer
        /// Rechnungs-XML, die sich vollständig als Rechnung lesen lässt, zählt nicht als aktiver Inhalt.
        /// </summary>
        static (List<PdfActiveItem> Active, int Files, string? Invoice) Active(Findings f)
        {
            var active = new List<PdfActiveItem>();
            if (f.JavaScript) active.Add(new(PdfActiveKind.JavaScript));
            if (f.Launch) active.Add(new(PdfActiveKind.Launch));
            if (f.AutoAction) active.Add(new(PdfActiveKind.AutoAction));
            List<EmbeddedFile> files = f.Files.Values.ToList();
            string? invoice = null;
            if (files.Count == 1 && InvoiceName(files[0]) is { } name)
            {
                PdfInvoiceRejection why = CheckInvoiceXml(files[0].Stream);
                if (why != PdfInvoiceRejection.None) active.Add(new(PdfActiveKind.EmbeddedFile, name, why));
                else if (active.Count == 0) invoice = name;
            }
            else
            {
                foreach (EmbeddedFile file in files.Take(PdfInspection.MaxShownFiles))
                    active.Add(new(PdfActiveKind.EmbeddedFile, file.Names.Count == 0 ? null : string.Join(@" / ", file.Names)));
            }
            return (active, files.Count, invoice);
        }

        /// <summary>Der Name, wenn jede Dateiangabe des Stroms ihn als Rechnungs-XML ausweist (ohne Groß-/Kleinschreibung); sonst null.</summary>
        static string? InvoiceName(EmbeddedFile file)
            => file.Names.Count > 0 && file.Names.All(n => InvoiceNames.Contains(n, StringComparer.OrdinalIgnoreCase)) ? file.Names[0] : null;

        /// <summary>
        /// Liest den Dateistrom vollständig als XML: entpackt höchstens <see cref="MaxInvoiceXmlBytes"/> (darüber bricht das Entpacken ab),
        /// DTDs verboten (eine XML mit DTD gilt als nicht lesbar, nichts wird aufgelöst), keine externen Verweise; das Wurzelelement muss
        /// das einer Rechnung sein (CII bzw. ZUGFeRD 1.0).
        /// </summary>
        internal static PdfInvoiceRejection CheckInvoiceXml(PdfDictionary stream)
        {
            Stream? decoded = Decoded(stream);
            if (decoded == null) return PdfInvoiceRejection.NotReadable;
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                CloseInput = true,
            };
            try
            {
                using var capped = new CappedStream(decoded, MaxInvoiceXmlBytes);
                using XmlReader r = XmlReader.Create(capped, settings);
                if (r.MoveToContent() != XmlNodeType.Element) return PdfInvoiceRejection.NotReadable;
                bool invoice = (r.LocalName == CiiRoot && r.NamespaceURI == CiiNamespace)
                    || (r.LocalName == Zugferd1Root && r.NamespaceURI == Zugferd1Namespace);
                while (r.Read()) { }   // bis zum Ende: nur eine vollständig lesbare XML gilt
                return invoice ? PdfInvoiceRejection.None : PdfInvoiceRejection.NotReadable;
            }
            catch (Exception e) when (e is CappedStream.LimitException || e.InnerException is CappedStream.LimitException)
            {
                return PdfInvoiceRejection.TooLarge;
            }
            catch (Exception e) when (e is XmlException or InvalidDataException or IOException or InvalidOperationException
                or System.Text.DecoderFallbackException)
            {
                return PdfInvoiceRejection.NotReadable;
            }
        }

        /// <summary>
        /// Der entpackte Inhalt eines Dateistroms als Strom (ohne Filter oder <c>/FlateDecode</c> ohne Prädiktor); null bei anderen Filtern.
        /// </summary>
        static Stream? Decoded(PdfDictionary stream)
        {
            byte[] raw = stream.Stream?.Value ?? [];
            PdfItem? filter = Resolve(stream.Elements[@"/Filter"]);
            if (filter is PdfArray { Elements.Count: 1 } one) filter = Resolve(one.Elements[0]);
            if (filter is PdfArray { Elements.Count: 0 }) filter = null;
            if (filter == null) return new MemoryStream(raw, false);
            if (NameOf(filter) is not (@"/FlateDecode" or @"/Fl")) return null;
            PdfItem? parms = Resolve(stream.Elements[@"/DecodeParms"]);
            if (parms is PdfArray { Elements.Count: 1 } p) parms = Resolve(p.Elements[0]);
            if (parms is PdfDictionary d && Resolve(d.Elements[@"/Predictor"]) is PdfInteger { Value: > 1 }) return null;
            return new ZLibStream(new MemoryStream(raw, false), CompressionMode.Decompress);
        }

        /// <summary>Liest einen Strom und wirft <see cref="LimitException"/>, sobald mehr als die Grenze käme (nichts wird vorab ganz entpackt).</summary>
        sealed class CappedStream(Stream inner, long limit) : Stream
        {
            internal sealed class LimitException() : IOException(@"limit");

            long _read;

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => _read; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

            public override int Read(Span<byte> buffer)
            {
                // ein Byte mehr als erlaubt anfordern, damit eine zu große Datei sicher auffällt
                int n = inner.Read(buffer[..(int)Math.Min(buffer.Length, limit - _read + 1)]);
                _read += n;
                if (_read > limit) throw new LimitException();
                return n;
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) inner.Dispose();
                base.Dispose(disposing);
            }
        }

        // ---------- Darstellung (PDFium) ----------

        [SupportedOSPlatformGuard(@"windows"), SupportedOSPlatformGuard(@"macos"), SupportedOSPlatformGuard(@"linux")]
        static bool HasPdfium => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux();

        /// <summary>
        /// Stellt jede Seite mit PDFium bei <see cref="RenderDpi"/> dar (längste Seite höchstens <see cref="MaxRenderSide"/>) und liefert die
        /// Nummer der ersten Seite, die sich nicht darstellen lässt (ab 1), sonst 0. Kennt PDFium weniger Seiten als PDFsharp, lässt sich die
        /// erste fehlende nicht darstellen.
        /// </summary>
        static int FirstUnrenderablePage(byte[] pdf, int pages, CancellationToken ct)
        {
            if (!HasPdfium) throw new PdfToolUnavailableException(@"pdfium");
            IList<System.Drawing.SizeF> sizes;
            try { sizes = Conversion.GetPageSizes(pdf); }
            catch (Exception e) when (IsMissing(e)) { throw new PdfToolUnavailableException(@"pdfium"); }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { return 1; }
            for (int i = 0; i < pages; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (i >= sizes.Count) return i + 1;
                try
                {
                    (int w, int h) = RenderSize(sizes[i].Width, sizes[i].Height);
                    using SKBitmap page = Conversion.ToImage(pdf, i, options: new RenderOptions(Width: w, Height: h, WithAnnotations: true));
                }
                catch (Exception e) when (IsMissing(e)) { throw new PdfToolUnavailableException(@"pdfium"); }
                catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { return i + 1; }
            }
            return 0;
        }

        /// <summary>Bildgröße der Probe einer Seite (Punkte): <see cref="RenderDpi"/>, höchstens <see cref="MaxRenderSide"/>; ungültige Maße → Ausnahme.</summary>
        internal static (int Width, int Height) RenderSize(double widthPt, double heightPt)
        {
            if (!double.IsFinite(widthPt) || !double.IsFinite(heightPt) || widthPt <= 0 || heightPt <= 0) throw new InvalidDataException();
            double f = Math.Min(RenderDpi / 72.0, MaxRenderSide / Math.Max(widthPt, heightPt));
            return ((int)Math.Clamp(Math.Round(widthPt * f), 1, MaxRenderSide), (int)Math.Clamp(Math.Round(heightPt * f), 1, MaxRenderSide));
        }

        static bool IsMissing(Exception e) => e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException
            || (e is TypeInitializationException t && t.InnerException is { } inner && IsMissing(inner));

        // ---------- Textebene (PdfPig) ----------

        /// <summary>Hat laut PdfPig jede Seite mindestens <see cref="MinTextChars"/> Buchstaben oder Ziffern? Fehler von PdfPig → false.</summary>
        static bool HasTextOnEveryPage(byte[] pdf, int pages, CancellationToken ct)
        {
            try
            {
                using PigDocument doc = PigDocument.Open(pdf, new PigOptions { UseLenientParsing = true, SkipMissingFonts = true });
                if (doc.NumberOfPages != pages) return false;
                for (int i = 1; i <= pages; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!HasText(doc.GetPage(i))) return false;
                }
                return true;
            }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
            {
                return false;
            }
        }

        static bool HasText(UglyToad.PdfPig.Content.Page page)
        {
            int n = 0;
            foreach (UglyToad.PdfPig.Content.Letter letter in page.Letters)
            {
                foreach (char c in letter.Value)
                {
                    if (char.IsLetterOrDigit(c) && ++n >= MinTextChars) return true;
                }
            }
            return false;
        }
    }
}
