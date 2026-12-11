using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Xml;
using PDFtoImage;
using PDFtoImage.Exceptions;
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
    /// Die Datei kommt unbeaufsichtigt aus E-Mails: jede Unklarheit führt zur Ablehnung (fail closed).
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

        /// <summary>
        /// So viele Aktionen einer Kette (<c>/Next</c>) werden für <c>/OpenAction</c> und <c>/AA</c> höchstens verfolgt; eine längere Kette gilt
        /// als aktiv.
        /// </summary>
        const int MaxActionChain = 64;

        static readonly string[] InvoiceNames = [@"factur-x.xml", @"zugferd-invoice.xml", @"xrechnung.xml"];
        const string CiiRoot = @"CrossIndustryInvoice";
        const string CiiNamespace = @"urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100";
        const string Zugferd1Root = @"CrossIndustryDocument";
        const string Zugferd1Namespace = @"urn:ferd:CrossIndustryDocument:invoice:1p0";

        /// <summary>Anmerkungen mit Multimedia- oder 3D-Inhalt (Festlegung R15).</summary>
        static readonly HashSet<string> MediaSubtypes = new(StringComparer.Ordinal) { @"/3D", @"/RichMedia", @"/Movie", @"/Sound", @"/Screen" };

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
            ct.ThrowIfCancellationRequested();
            PdfRawScan raw = PdfRawScan.Run(pdf, num => DecodedObjectStream(f, num));
            // Rechteschutz: Verschlüsselung, die PDFsharp kennt, oder /Encrypt im Trailer (auch als direktes Wörterbuch, das PDFsharp übergeht)
            bool rights = f.Encrypted || raw.Encrypted;

            // PDFium: Seitenzahl und -größen; verlangt PDFium ein Kennwort, das PDFsharp nicht verlangt hat, gilt das Kennwort
            if (!HasPdfium) throw new PdfToolUnavailableException(@"pdfium");
            (IList<System.Drawing.SizeF>? sizes, bool password) = PageSizes(pdf);
            if (password) return PdfInspection.Of(PdfReason.PasswordRequired);
            int total = Math.Max(pages, sizes?.Count ?? 0);
            PdfInspection Result(PdfReason reason, int page = 0) => new(reason, total, rights, f.Signed, false, null, page, "", [], 0);

            if (total == 0) return Result(PdfReason.NoPages);
            if (total > maxPages) return Result(PdfReason.TooManyPages);
            int unrenderable = FirstUnrenderablePage(pdf, sizes, total, ct);
            if (unrenderable > 0) return Result(PdfReason.PageNotRenderable, unrenderable);

            (List<PdfActiveItem> active, int files, string? invoice) = Active(f, raw);
            if (active.Count > 0) return Result(PdfReason.ActiveContent) with { Active = active, EmbeddedFiles = files };
            return Result(PdfReason.None) with { TextOnEveryPage = HasTextOnEveryPage(pdf, total, ct), EInvoiceXml = invoice, EmbeddedFiles = files };
        }

        // ---------- Objekte ----------

        /// <summary>Eine eingebettete Datei (ein Dateistrom; null, wenn der Verweis auf ihn nicht aufzulösen ist) und ihre Namen.</summary>
        sealed class EmbeddedFile(PdfDictionary? stream)
        {
            public PdfDictionary? Stream { get; } = stream;
            public List<string> Names { get; } = [];

            public void Name(string? name)
            {
                if (name != null && !Names.Contains(name, StringComparer.Ordinal)) Names.Add(name);
            }
        }

        /// <summary>Was die Durchsicht aller Objekte gefunden hat.</summary>
        sealed class Findings
        {
            public bool JavaScript, Launch, AutoAction, Signed, Encrypted;

            /// <summary>Unterarten von Multimedia- und 3D-Anmerkungen.</summary>
            public readonly SortedSet<string> Media = new(StringComparer.Ordinal);

            /// <summary>Verschiedene Dateiströme, gleich woher verwiesen (<c>/EmbeddedFiles</c>, <c>/AF</c>, Anhang-Anmerkung, <c>/RF</c>).</summary>
            public readonly SortedDictionary<PdfObjectID, EmbeddedFile> Files = new();

            /// <summary>Dateiangaben, deren Datei sich nicht auflösen lässt: sie zählen trotzdem als eingebettete Datei.</summary>
            public readonly List<EmbeddedFile> Unresolved = [];

            /// <summary>Sensible Namen (<see cref="PdfRawScan.Sensitive"/>) je Objektnummer, so wie PDFsharp das Objekt sieht.</summary>
            public readonly Dictionary<int, HashSet<string>> Names = [];

            /// <summary>Objekte nach Nummer (für entschlüsselte Objektströme).</summary>
            public readonly Dictionary<int, PdfObject> ByNumber = [];

            public EmbeddedFile File(PdfObjectID id, PdfDictionary stream)
            {
                if (!Files.TryGetValue(id, out EmbeddedFile? file)) Files[id] = file = new EmbeddedFile(stream);
                return file;
            }

            public int FileCount => Files.Count + Unresolved.Count;
        }

        /// <summary>
        /// Geht durch alle Objekte, die PDFsharp über die Querverweise liest, und durch jedes darin enthaltene Wörterbuch und jede Liste –
        /// ohne Rekursion (tief verschachtelte Dateien) und ohne Verweisen zu folgen (jedes dieser Objekte kommt ohnehin an die Reihe).
        /// Objekte, die nur ein Querverweisstrom eines hybriden Trailers (<c>/XRefStm</c>) nennt oder die ganz ohne Eintrag in der Datei stehen,
        /// liest PDFsharp nicht; die sieht <see cref="PdfRawScan"/>.
        /// </summary>
        static Findings Scan(PdfDocument doc, CancellationToken ct)
        {
            var f = new Findings();
            var seen = new HashSet<PdfItem>(ReferenceEqualityComparer.Instance);
            var pending = new Stack<PdfItem>();
            foreach (PdfObject root in doc.Internals.GetAllObjects())
            {
                ct.ThrowIfCancellationRequested();
                int num = root.Reference?.ObjectNumber ?? -2;   // -1 steht bei PdfRawScan für „ohne Nummer“ und soll nie passen
                if (num >= 0) f.ByNumber[num] = root;
                // das Verschlüsselungswörterbuch (/Encrypt): geöffnet ist die Datei schon, also nur Rechteschutz
                if (root is PdfStandardSecurityHandler) f.Encrypted = true;
                pending.Push(root);
                while (pending.TryPop(out PdfItem? item))
                {
                    if (!seen.Add(item)) continue;
                    if (item is PdfDictionary d)
                    {
                        Visit(d, f);
                        foreach (string key in d.Elements.Keys) Note(f, num, key);
                        foreach (PdfItem? v in d.Elements.Values) Push(f, num, pending, v);
                    }
                    else if (item is PdfArray a)
                    {
                        foreach (PdfItem v in a.Elements) Push(f, num, pending, v);
                    }
                }
            }
            return f;
        }

        static void Push(Findings f, int num, Stack<PdfItem> pending, PdfItem? v)
        {
            if (v is PdfDictionary or PdfArray) pending.Push(v);
            else if (v is PdfName n) Note(f, num, n.Value);
        }

        /// <summary>Merkt sich einen sensiblen Namen für den Vergleich mit <see cref="PdfRawScan"/>.</summary>
        static void Note(Findings f, int num, string name)
        {
            if (!PdfRawScan.Sensitive.Contains(name)) return;
            if (!f.Names.TryGetValue(num, out HashSet<string>? set)) f.Names[num] = set = new HashSet<string>(StringComparer.Ordinal);
            set.Add(name);
        }

        static void Visit(PdfDictionary d, Findings f)
        {
            PdfDictionary.DictionaryElements e = d.Elements;
            // Skript: Eintrag /JS (Aktion), /JavaScript (Namensbaum der Dokument-Skripte), /XFA (Formular, dessen Skripte Acrobat beim
            // Öffnen ausführt; PDF/A verbietet es, E-Rechnungen tragen es nie), Aktion /S /JavaScript
            if (e.ContainsKey(@"/JS") || e.ContainsKey(@"/JavaScript") || e.ContainsKey(@"/XFA")) f.JavaScript = true;
            string? action = NameOf(e[@"/S"]);
            if (action == @"/JavaScript") f.JavaScript = true;
            if (action == @"/Launch") f.Launch = true;
            if (e.ContainsKey(@"/ByteRange") && e.ContainsKey(@"/Contents")) f.Signed = true;
            if (NameOf(e[@"/Subtype"]) is { } subtype && MediaSubtypes.Contains(subtype)) f.Media.Add(subtype);

            // Dateistrom, auch ohne Dateiangabe
            if (NameOf(e[@"/Type"]) == @"/EmbeddedFile" && d.Reference is { } self && HasStream(d)) f.File(self.ObjectID, d);
            string? name = FileSpecName(e);
            // Dateiangabe mit eingebetteter Datei: jeder Strom unter /EF (/F, /UF, /DOS, /Mac, /Unix) mit dem Namen der Angabe
            if (e.ContainsKey(@"/EF"))
            {
                if (Resolve(e[@"/EF"]) is PdfDictionary ef)
                {
                    foreach (PdfItem? v in ef.Elements.Values) AddFile(f, v, name);
                }
                else f.Unresolved.Add(Unresolved(name));
            }
            // verwandte Dateien (/RF): je Eintrag eine Liste aus Name und Strom
            if (e.ContainsKey(@"/RF"))
            {
                if (Resolve(e[@"/RF"]) is PdfDictionary rf)
                {
                    foreach (PdfItem? v in rf.Elements.Values)
                    {
                        if (Resolve(v) is not PdfArray list) { f.Unresolved.Add(Unresolved(name)); continue; }
                        string? part = null;
                        foreach (PdfItem x in list.Elements)
                        {
                            if (Resolve(x) is PdfString s) part = s.Value;
                            else AddFile(f, x, string.IsNullOrEmpty(part) ? name : part);
                        }
                    }
                }
                else f.Unresolved.Add(Unresolved(name));
            }
            // automatische Aktionen (Festlegung R15): beim Öffnen (/OpenAction) und bei Ereignissen (/AA, je Auslöser eine Aktion)
            if (e.ContainsKey(@"/OpenAction") && IsAutomaticActive(e[@"/OpenAction"], openAction: true)) f.AutoAction = true;
            if (e.ContainsKey(@"/AA"))
            {
                if (Resolve(e[@"/AA"]) is not PdfDictionary aa || aa.Elements.Values.Any(v => IsAutomaticActive(v, openAction: false)))
                    f.AutoAction = true;
            }
        }

        static EmbeddedFile Unresolved(string? name)
        {
            var file = new EmbeddedFile(null);
            file.Name(name);
            return file;
        }

        /// <summary>Ein Verweis auf einen Dateistrom; lässt er sich nicht auflösen, zählt er trotzdem als eingebettete Datei.</summary>
        static void AddFile(Findings f, PdfItem? v, string? name)
        {
            if (v is PdfReference { Value: PdfDictionary stream } r && HasStream(stream)) f.File(r.ObjectID, stream).Name(name);
            else f.Unresolved.Add(Unresolved(name));
        }

        static bool HasStream(PdfDictionary d)
        {
            PdfDictionary.PdfStream? s = d.Stream;
            return s != null;
        }

        /// <summary>
        /// Ist eine automatische Aktion (und ihre Kette über <c>/Next</c>, auch als Liste) aktiv? Nur <c>/GoTo</c> und <c>/Named</c> sind es
        /// nicht (Festlegung R15: jede andere Art, z. B. <c>/GoToR</c> oder <c>/ImportData</c> auf einen Netzpfad, verrät beim Öffnen
        /// Anmeldedaten). Ein nicht auflösbarer Verweis, ein unbekannter Wert und eine zu lange Kette gelten als aktiv. <c>/OpenAction</c>
        /// darf statt einer Aktion ein Sprungziel (Liste) sein.
        /// </summary>
        static bool IsAutomaticActive(PdfItem? first, bool openAction)
        {
            if (openAction && Resolve(first) is PdfArray) return false;   // Sprungziel
            var seen = new HashSet<PdfItem>(ReferenceEqualityComparer.Instance);
            var pending = new Stack<PdfItem?>();
            pending.Push(first);
            int steps = 0;
            while (pending.TryPop(out PdfItem? next))
            {
                if (++steps > MaxActionChain) return true;
                PdfItem? value = Resolve(next);
                if (value is null or PdfNull) return true;   // Verweis ins Leere (z. B. auf ein Objekt, das PDFsharp nicht liest)
                if (!seen.Add(value)) continue;
                if (value is PdfArray list)
                {
                    foreach (PdfItem x in list.Elements) pending.Push(x);
                    continue;
                }
                if (value is not PdfDictionary d) return true;
                if (NameOf(d.Elements[@"/S"]) is not (@"/GoTo" or @"/Named") || d.Elements.ContainsKey(@"/JS")) return true;
                if (d.Elements.ContainsKey(@"/Next")) pending.Push(d.Elements[@"/Next"]);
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

        /// <summary>
        /// Inhalt des Objektstroms <paramref name="num"/>, wie PDFsharp ihn entschlüsselt hat, entpackt (für <see cref="PdfRawScan"/> bei
        /// verschlüsselten Dateien); null, wenn PDFsharp ihn nicht kennt oder er sich nicht entpacken lässt.
        /// </summary>
        static byte[]? DecodedObjectStream(Findings f, int num)
        {
            if (!f.ByNumber.TryGetValue(num, out PdfObject? obj) || obj is not PdfDictionary d || !HasStream(d)) return null;
            if (obj is PdfObjectStream)
                return d.Elements.ContainsKey(@"/Filter") ? null : d.Stream.Value;   // von PDFsharp schon entpackt
            Stream? decoded = Decoded(d);
            if (decoded == null) return null;
            try
            {
                using var capped = new CappedStream(decoded, PdfRawScan.MaxObjectStreamBytes);
                var ms = new MemoryStream();
                capped.CopyTo(ms);
                return ms.ToArray();
            }
            catch (IOException) { return null; }
        }

        // ---------- aktive Inhalte, Ausnahme E-Rechnung ----------

        /// <summary>
        /// Die aktiven Inhalte (je Art einmal, eingebettete Dateien mit Namen, höchstens <see cref="PdfInspection.MaxShownFiles"/>), die Zahl
        /// der eingebetteten Dateien und der Name der angenommenen Rechnungs-XML. Genau eine eingebettete Datei mit dem Namen einer
        /// Rechnungs-XML, die sich vollständig als Rechnung lesen lässt, zählt nicht als aktiver Inhalt – ist trotzdem etwas Aktives da, wird
        /// auch sie genannt. Sensible Namen, die <see cref="PdfRawScan"/> in einem Objekt fand, PDFsharp dort aber nicht sieht, und
        /// Objektströme, die sich nicht lesen lassen, gelten als nicht prüfbar.
        /// </summary>
        static (List<PdfActiveItem> Active, int Files, string? Invoice) Active(Findings f, PdfRawScan raw)
        {
            var active = new List<PdfActiveItem>();
            if (f.JavaScript) active.Add(new(PdfActiveKind.JavaScript));
            if (f.Launch) active.Add(new(PdfActiveKind.Launch));
            if (f.AutoAction) active.Add(new(PdfActiveKind.AutoAction));
            if (f.Media.Count > 0) active.Add(new(PdfActiveKind.Media, string.Join(@", ", f.Media.Select(m => m.TrimStart('/')))));
            var uncheckable = new SortedSet<string>(StringComparer.Ordinal);
            foreach ((int num, HashSet<string> names) in raw.Objects)
            {
                f.Names.TryGetValue(num, out HashSet<string>? seen);
                foreach (string n in names) if (seen == null || !seen.Contains(n)) uncheckable.Add(n);
            }
            foreach (int num in raw.UnreadableObjectStreams) uncheckable.Add($@"/ObjStm {num}");
            uncheckable.UnionWith(raw.Exceeded);   // Grenzen der Durchsicht überschritten ("trailer", "obj")
            if (uncheckable.Count > 0) active.Add(new(PdfActiveKind.Unchecked, string.Join(@", ", uncheckable)));

            List<EmbeddedFile> files = [.. f.Files.Values, .. f.Unresolved];
            string? invoice = null;
            if (files.Count == 1 && files[0].Stream is { } stream && InvoiceName(files[0]) is { } name)
            {
                PdfInvoiceRejection why = CheckInvoiceXml(stream);
                if (why == PdfInvoiceRejection.None && active.Count == 0) invoice = name;
                else active.Add(new(PdfActiveKind.EmbeddedFile, name, why));
            }
            else
            {
                foreach (EmbeddedFile file in files.Take(PdfInspection.MaxShownFiles))
                    active.Add(new(PdfActiveKind.EmbeddedFile, file.Names.Count == 0 ? null : string.Join(@" / ", file.Names)));
            }
            return (active, f.FileCount, invoice);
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
        /// Der entpackte Inhalt eines Stroms als Strom (ohne Filter oder <c>/FlateDecode</c> ohne Prädiktor); null bei anderen Filtern.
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
        internal static bool HasPdfium => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux();

        /// <summary>Seitengrößen nach PDFium (Punkte); null, wenn PDFium die Datei nicht öffnen kann; verlangt sie ein Kennwort: Password.</summary>
        [SupportedOSPlatform(@"windows"), SupportedOSPlatform(@"macos"), SupportedOSPlatform(@"linux")]
        static (IList<System.Drawing.SizeF>? Sizes, bool Password) PageSizes(byte[] pdf)
        {
            try { return (Conversion.GetPageSizes(pdf), false); }
            catch (PdfPasswordProtectedException) { return (null, true); }
            catch (Exception e) when (IsMissing(e)) { throw new PdfToolUnavailableException(@"pdfium"); }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { return (null, false); }
        }

        /// <summary>
        /// Stellt jede Seite mit PDFium bei <see cref="RenderDpi"/> dar und liefert die Nummer der ersten, die sich nicht darstellen lässt
        /// (ab 1), sonst 0. PDFium lädt die Datei dafür einmal und stellt alle gewöhnlichen Seiten nacheinander dar; nur Seiten, die bei
        /// <see cref="RenderDpi"/> größer als <see cref="MaxRenderSide"/> würden, einzeln und verkleinert. Kennt PDFium weniger Seiten
        /// (<paramref name="sizes"/>) als <paramref name="total"/> oder meldet für eine Seite keine gültige Größe, lässt sie sich nicht darstellen.
        /// </summary>
        [SupportedOSPlatform(@"windows"), SupportedOSPlatform(@"macos"), SupportedOSPlatform(@"linux")]
        static int FirstUnrenderablePage(byte[] pdf, IList<System.Drawing.SizeF>? sizes, int total, CancellationToken ct)
        {
            if (sizes == null) return 1;
            int first = 0;
            var normal = new List<int>();
            var large = new List<(int Index, int Width, int Height)>();
            for (int i = 0; i < total; i++)
            {
                if (i >= sizes.Count || !double.IsFinite(sizes[i].Width) || !double.IsFinite(sizes[i].Height)
                    || sizes[i].Width <= 0 || sizes[i].Height <= 0)
                {
                    first = i + 1;
                    break;
                }
                if (Math.Max(sizes[i].Width, sizes[i].Height) * RenderDpi / 72.0 <= MaxRenderSide) normal.Add(i);
                else
                {
                    (int w, int h) = RenderSize(sizes[i].Width, sizes[i].Height);
                    large.Add((i, w, h));
                }
            }
            int rendered = 0;
            if (normal.Count > 0)
            try
            {
                foreach (SKBitmap page in Conversion.ToImages(pdf, normal, options: new RenderOptions(Dpi: RenderDpi, WithAnnotations: true)))
                {
                    page.Dispose();
                    rendered++;
                    ct.ThrowIfCancellationRequested();
                }
            }
            catch (Exception e) when (IsMissing(e)) { throw new PdfToolUnavailableException(@"pdfium"); }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
            {
                first = Earliest(first, normal[Math.Min(rendered, normal.Count - 1)] + 1);
            }
            foreach ((int index, int w, int h) in large)
            {
                ct.ThrowIfCancellationRequested();
                if (first > 0 && index + 1 >= first) break;
                try
                {
                    using SKBitmap page = Conversion.ToImage(pdf, index, options: new RenderOptions(Width: w, Height: h, WithAnnotations: true));
                }
                catch (Exception e) when (IsMissing(e)) { throw new PdfToolUnavailableException(@"pdfium"); }
                catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { first = Earliest(first, index + 1); }
            }
            return first;
        }

        static int Earliest(int a, int b) => a == 0 ? b : Math.Min(a, b);

        /// <summary>Bildgröße der Probe einer Seite (Punkte): <see cref="RenderDpi"/>, höchstens <see cref="MaxRenderSide"/>; ungültige Maße → Ausnahme.</summary>
        internal static (int Width, int Height) RenderSize(double widthPt, double heightPt)
        {
            if (!double.IsFinite(widthPt) || !double.IsFinite(heightPt) || widthPt <= 0 || heightPt <= 0) throw new InvalidDataException();
            double f = Math.Min(RenderDpi / 72.0, MaxRenderSide / Math.Max(widthPt, heightPt));
            return ((int)Math.Clamp(Math.Round(widthPt * f), 1, MaxRenderSide), (int)Math.Clamp(Math.Round(heightPt * f), 1, MaxRenderSide));
        }

        internal static bool IsMissing(Exception e) => e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException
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

        internal static bool HasText(UglyToad.PdfPig.Content.Page page)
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
