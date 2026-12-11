using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using PdfSharp;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using SkiaSharp;

namespace Aitri.Pdf.Tests
{
    /// <summary>
    /// Erzeugt alle Test-PDFs zur Laufzeit (keine liegt im Repository): mit PDFsharp (Schriften von Windows), Scanseiten als mit SkiaSharp
    /// gezeichnete Bilder (A4, 300 dpi). Was PDFsharp nicht schreibt (keine Seite, falsche Seitenzahl, präparierte Dateien), entsteht von Hand.
    /// Nur neutrale Wörter und erfundene Angaben (Musterfirma, Musterstadt).
    /// </summary>
    static partial class TestPdfs
    {
        static TestPdfs() => GlobalFontSettings.UseWindowsFontsUnderWindows = true;

        public const string Letter = "Musterfirma GmbH, Musterstraße 1, 12345 Musterstadt\n"
            + "Rechnungsnummer 4711 vom 3. Mai 2026\n"
            + "Betrag 119,00 EUR, zahlbar innerhalb von 14 Tagen";

        public const string CiiNamespace = "urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100";
        public const string Zugferd1Namespace = "urn:ferd:CrossIndustryDocument:invoice:1p0";

        // ---------- Seiten ----------

        static readonly Lazy<byte[]> ScanJpeg = new(DrawScan);

        /// <summary>Eine gescannte Seite: A4 mit 300 dpi (2480 × 3508), schwarze Schrift auf Weiß, als JPEG wie vom Scanner.</summary>
        static byte[] DrawScan()
        {
            using var bitmap = new SKBitmap(2480, 3508, SKColorType.Rgba8888, SKAlphaType.Opaque);
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.White);
                using SKTypeface typeface = SKTypeface.FromFamilyName("Arial");
                using var font = new SKFont(typeface, 64);
                using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
                float y = 420;
                foreach (string line in Letter.Split('\n').Append("Lieferschein und Rechnung"))
                {
                    canvas.DrawText(line, 240, y, SKTextAlign.Left, font, paint);
                    y += 130;
                }
            }
            using SKImage image = SKImage.FromBitmap(bitmap);
            using SKData data = image.Encode(SKEncodedImageFormat.Jpeg, 75);
            return data.ToArray();
        }

        static PdfPage AddPage(PdfDocument doc)
        {
            PdfPage page = doc.AddPage();
            page.Size = PageSize.A4;
            return page;
        }

        /// <summary>Seite nur mit dem Bild eines Scans (keine Textebene).</summary>
        static void AddScanPage(PdfDocument doc)
        {
            PdfPage page = AddPage(doc);
            using XGraphics g = XGraphics.FromPdfPage(page);
            XImage image = XImage.FromStream(new MemoryStream(ScanJpeg.Value));
            g.DrawImage(image, 0, 0, page.Width.Point, page.Height.Point);
        }

        /// <summary>Seite mit Text in Arial (Zeilen durch \n getrennt).</summary>
        static PdfPage AddTextPage(PdfDocument doc, string text = Letter)
        {
            PdfPage page = AddPage(doc);
            using XGraphics g = XGraphics.FromPdfPage(page);
            var font = new XFont("Arial", 12);
            double y = 80;
            foreach (string line in text.Split('\n'))
            {
                g.DrawString(line, font, XBrushes.Black, new XPoint(60, y));
                y += 18;
            }
            return page;
        }

        static byte[] Save(PdfDocument doc)
        {
            using (doc)
            {
                var ms = new MemoryStream();
                doc.Save(ms, false);
                return ms.ToArray();
            }
        }

        // ---------- gewöhnliche PDFs ----------

        /// <summary>Scan ohne Textebene mit <paramref name="pages"/> Seiten.</summary>
        public static byte[] Scan(int pages)
        {
            var doc = new PdfDocument();
            for (int i = 0; i < pages; i++) AddScanPage(doc);
            return Save(doc);
        }

        /// <summary>PDF mit Text auf jeder Seite (wie aus einer E-Mail).</summary>
        public static byte[] Text(int pages)
        {
            var doc = new PdfDocument();
            for (int i = 0; i < pages; i++) AddTextPage(doc, $"Seite {i + 1}\n{Letter}");
            return Save(doc);
        }

        /// <summary>Seite 1 mit Text, Seite 2 nur Scan.</summary>
        public static byte[] Mixed()
        {
            var doc = new PdfDocument();
            AddTextPage(doc);
            AddScanPage(doc);
            return Save(doc);
        }

        /// <summary>Text mit weniger als 20 Buchstaben oder Ziffern auf der einzigen Seite.</summary>
        public static byte[] LittleText()
        {
            var doc = new PdfDocument();
            AddTextPage(doc, "Seite 1 von 1 (Kopie)");   // 15 Buchstaben, 3 Ziffern
            return Save(doc);
        }

        /// <summary>Nur mit Kennwort zu öffnen.</summary>
        public static byte[] UserPassword()
        {
            var doc = new PdfDocument();
            AddTextPage(doc);
            doc.SecuritySettings.UserPassword = "geheim";
            doc.SecuritySettings.OwnerPassword = "eigentuemer";
            return Save(doc);
        }

        /// <summary>Rechteschutz: ohne Kennwort zu öffnen, Drucken, Kopieren und Ändern gesperrt (Eigentümerkennwort).</summary>
        public static byte[] OwnerOnly()
        {
            var doc = new PdfDocument();
            AddTextPage(doc);
            doc.SecuritySettings.OwnerPassword = "eigentuemer";
            doc.SecuritySettings.PermitPrint = false;
            doc.SecuritySettings.PermitExtractContent = false;
            doc.SecuritySettings.PermitModifyDocument = false;
            return Save(doc);
        }

        static PdfDictionary JavaScriptAction(PdfDocument doc)
        {
            var js = new PdfDictionary(doc);
            js.Elements.SetName("/S", "/JavaScript");
            js.Elements.SetString("/JS", "app.alert('Hallo');");
            return js;
        }

        /// <summary>JavaScript, das beim Öffnen läuft (/OpenAction im Katalog).</summary>
        public static byte[] JavaScriptOpenAction()
        {
            var doc = new PdfDocument();
            AddTextPage(doc);
            doc.Internals.Catalog.Elements["/OpenAction"] = JavaScriptAction(doc);
            return Save(doc);
        }

        /// <summary>Verweis auf der Seite, der ein Programm startet (/Launch).</summary>
        public static byte[] LaunchAction()
        {
            var doc = new PdfDocument();
            PdfPage page = AddTextPage(doc);
            var launch = new PdfDictionary(doc);
            launch.Elements.SetName("/S", "/Launch");
            launch.Elements.SetString("/F", "programm.exe");
            var link = new PdfDictionary(doc);
            link.Elements.SetName("/Type", "/Annot");
            link.Elements.SetName("/Subtype", "/Link");
            link.Elements["/Rect"] = Rect(doc);
            link.Elements["/A"] = launch;
            doc.Internals.AddObject(link);
            page.Elements["/Annots"] = new PdfArray(doc, link.Reference!);
            return Save(doc);
        }

        /// <summary>Mit Signaturfeld: Signaturwörterbuch mit /ByteRange und /Contents (die Signatur selbst ist nicht gültig).</summary>
        public static byte[] Signed()
        {
            var doc = new PdfDocument();
            AddSignature(doc, AddTextPage(doc));
            return Save(doc);
        }

        /// <summary>Signaturfeld auf <paramref name="page"/> mit Signaturwörterbuch (/ByteRange und /Contents, die Signatur ist nicht gültig).</summary>
        static void AddSignature(PdfDocument doc, PdfPage page)
        {
            var sig = new PdfDictionary(doc);
            sig.Elements.SetName("/Type", "/Sig");
            sig.Elements.SetName("/Filter", "/Adobe.PPKLite");
            sig.Elements.SetName("/SubFilter", "/adbe.pkcs7.detached");
            sig.Elements["/ByteRange"] = new PdfArray(doc, new PdfInteger(0), new PdfInteger(100), new PdfInteger(200), new PdfInteger(300));
            sig.Elements["/Contents"] = new PdfString("0000");
            doc.Internals.AddObject(sig);
            var field = new PdfDictionary(doc);
            field.Elements.SetName("/Type", "/Annot");
            field.Elements.SetName("/Subtype", "/Widget");
            field.Elements.SetName("/FT", "/Sig");
            field.Elements.SetString("/T", "Unterschrift");
            field.Elements["/Rect"] = new PdfArray(doc, new PdfInteger(0), new PdfInteger(0), new PdfInteger(0), new PdfInteger(0));
            field.Elements["/V"] = sig.Reference!;
            field.Elements["/P"] = page.Reference!;
            doc.Internals.AddObject(field);
            page.Elements["/Annots"] = new PdfArray(doc, field.Reference!);
            var form = new PdfDictionary(doc);
            form.Elements["/Fields"] = new PdfArray(doc, field.Reference!);
            form.Elements.SetInteger("/SigFlags", 3);
            doc.Internals.Catalog.Elements["/AcroForm"] = form;
        }

        static PdfArray Rect(PdfDocument doc) => new(doc, new PdfInteger(50), new PdfInteger(50), new PdfInteger(150), new PdfInteger(70));

        // ---------- eingebettete Dateien ----------

        /// <summary>
        /// Eine eingebettete Datei: im Namensbaum /EmbeddedFiles, zusätzlich in /AF des Katalogs und/oder als Anhang-Anmerkung auf Seite 1.
        /// Der Dateistrom ist komprimiert (/FlateDecode); die Dateiangabe hat /F und /UF.
        /// </summary>
        public sealed record Attachment(string Name, byte[] Content, bool InNameTree = true, bool InAf = false, bool OnPage = false);

        public static byte[] WithFiles(IReadOnlyList<Attachment> files, bool javaScript = false)
        {
            var doc = new PdfDocument();
            PdfPage page = AddTextPage(doc);
            var names = new PdfArray(doc);
            var af = new PdfArray(doc);
            var annots = new PdfArray(doc);
            foreach (Attachment a in files)
            {
                PdfDictionary spec = FileSpec(doc, a.Name, a.Content);
                if (a.InNameTree)
                {
                    names.Elements.Add(new PdfString(a.Name));
                    names.Elements.Add(spec.Reference!);
                }
                if (a.InAf) af.Elements.Add(spec.Reference!);
                if (a.OnPage)
                {
                    var annot = new PdfDictionary(doc);
                    annot.Elements.SetName("/Type", "/Annot");
                    annot.Elements.SetName("/Subtype", "/FileAttachment");
                    annot.Elements["/Rect"] = Rect(doc);
                    annot.Elements["/FS"] = spec.Reference!;
                    doc.Internals.AddObject(annot);
                    annots.Elements.Add(annot.Reference!);
                }
            }
            PdfDictionary catalog = doc.Internals.Catalog;
            if (names.Elements.Count > 0)
            {
                var tree = new PdfDictionary(doc);
                tree.Elements["/Names"] = names;
                var nameDict = new PdfDictionary(doc);
                nameDict.Elements["/EmbeddedFiles"] = tree;
                catalog.Elements["/Names"] = nameDict;
            }
            if (af.Elements.Count > 0) catalog.Elements["/AF"] = af;
            if (annots.Elements.Count > 0) page.Elements["/Annots"] = annots;
            if (javaScript) catalog.Elements["/OpenAction"] = JavaScriptAction(doc);
            return Save(doc);
        }

        static PdfDictionary FileSpec(PdfDocument doc, string name, byte[] content)
        {
            var file = new PdfDictionary(doc);
            file.Elements.SetName("/Type", "/EmbeddedFile");
            file.CreateStream(Zlib(content));
            file.Elements.SetName("/Filter", "/FlateDecode");
            doc.Internals.AddObject(file);
            var ef = new PdfDictionary(doc);
            ef.Elements["/F"] = file.Reference!;
            var spec = new PdfDictionary(doc);
            spec.Elements.SetName("/Type", "/Filespec");
            spec.Elements.SetString("/F", name);
            spec.Elements["/UF"] = new PdfString(name, PdfStringEncoding.Unicode);
            spec.Elements.SetName("/AFRelationship", "/Data");
            spec.Elements["/EF"] = ef;
            doc.Internals.AddObject(spec);
            return spec;
        }

        public static byte[] Zlib(byte[] data)
        {
            var ms = new MemoryStream();
            using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true)) z.Write(data);
            return ms.ToArray();
        }

        static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

        /// <summary>Rechnungs-XML nach Factur-X/ZUGFeRD 2 (CII); <paramref name="padding"/> steht vor dem Ende des Wurzelelements.</summary>
        public static byte[] FacturXXml(string padding = "")
            => Utf8("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                + $"<rsm:CrossIndustryInvoice xmlns:rsm=\"{CiiNamespace}\" "
                + "xmlns:ram=\"urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100\">\n"
                + "  <rsm:ExchangedDocument><ram:ID>RE-4711</ram:ID><ram:TypeCode>380</ram:TypeCode></rsm:ExchangedDocument>\n"
                + padding
                + "</rsm:CrossIndustryInvoice>\n");

        /// <summary>Rechnungs-XML nach ZUGFeRD 1.0.</summary>
        public static byte[] Zugferd1Xml()
            => Utf8("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                + $"<rsm:CrossIndustryDocument xmlns:rsm=\"{Zugferd1Namespace}\" "
                + "xmlns:ram=\"urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:12\">\n"
                + "  <rsm:HeaderExchangedDocument><ram:ID>RE-4711</ram:ID></rsm:HeaderExchangedDocument>\n"
                + "</rsm:CrossIndustryDocument>\n");

        /// <summary>Lesbare XML, aber mit anderem Wurzelelement (UBL statt CII).</summary>
        public static byte[] WrongRootXml()
            => Utf8("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                + "<Invoice xmlns=\"urn:oasis:names:specification:ubl:schema:xsd:Invoice-2\"><ID>RE-4711</ID></Invoice>\n");

        /// <summary>Rechnungs-XML mit DTD und externer Entität unter <paramref name="url"/> (dürfte nie geladen werden).</summary>
        public static byte[] DtdXml(string url)
            => Utf8("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                + $"<!DOCTYPE rsm:CrossIndustryInvoice SYSTEM \"{url}/rechnung.dtd\" [ <!ENTITY extern SYSTEM \"{url}/extern.txt\"> ]>\n"
                + $"<rsm:CrossIndustryInvoice xmlns:rsm=\"{CiiNamespace}\"><rsm:Note>&extern;</rsm:Note></rsm:CrossIndustryInvoice>\n");

        /// <summary>Gültige Rechnungs-XML, entpackt etwa 11 MB groß (ein langer Kommentar).</summary>
        public static byte[] LargeXml() => FacturXXml("<!--" + new string('x', 11 << 20) + "-->\n");

        // ---------- präparierte Dateien ----------

        /// <summary>Die erste Hälfte einer PDF (wie nach einem abgebrochenen Kopieren).</summary>
        public static byte[] Truncated(byte[] pdf) => pdf[..(pdf.Length / 2)];

        /// <summary>Eine Textdatei (wird unter dem Namen .pdf abgelegt).</summary>
        public static byte[] TextFile() => Utf8("Dies ist keine PDF-Datei, sondern eine Notiz.\nRechnungsnummer 4711\n");

        /// <summary><paramref name="junk"/> Bytes einer Kopfzeile vor der PDF (wie von manchen Mailprogrammen).</summary>
        public static byte[] WithJunk(byte[] pdf, int junk)
        {
            const string line = "Kopfzeile aus dem Mailprogramm\r\n";
            return Enumerable.Range(0, junk).Select(i => (byte)line[i % line.Length]).Concat(pdf).ToArray();
        }

        static byte[] A(string s) => Encoding.Latin1.GetBytes(s);

        static byte[] RawStream(string dict, byte[] data)
            => A($"<< {dict} /Length {data.Length} >>\nstream\n").Concat(data).Concat(A("\nendstream")).ToArray();

        /// <summary>Von Hand gebaute PDF: Objekte 1…n (1 ist der Katalog), Querverweistabelle, Trailer.</summary>
        static byte[] Raw(IReadOnlyList<byte[]> objects)
        {
            var ms = new MemoryStream();
            void Put(string s) => ms.Write(A(s));
            Put("%PDF-1.7\n%âãÏÓ\n");
            var offsets = new List<long>();
            for (int i = 0; i < objects.Count; i++)
            {
                offsets.Add(ms.Length);
                Put($"{i + 1} 0 obj\n");
                ms.Write(objects[i]);
                Put("\nendobj\n");
            }
            long xref = ms.Length;
            Put($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
            foreach (long o in offsets) Put($"{o:D10} 00000 n \n");
            Put($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
            return ms.ToArray();
        }

        /// <summary>Seitenbaum ohne Seite.</summary>
        public static byte[] NoPages()
            => Raw([A("<< /Type /Catalog /Pages 2 0 R >>"), A("<< /Type /Pages /Kids [] /Count 0 >>")]);

        /// <summary>
        /// Zwei Seiten laut Seitenbaum, die zweite verweist aber auf ein Objekt, das es nicht gibt: PDFsharp öffnet die Datei, PDFium kann
        /// Seite 2 nicht laden (Größe 0 × 0) – sie lässt sich nicht darstellen.
        /// </summary>
        public static byte[] MissingPage()
            => Raw([
                A("<< /Type /Catalog /Pages 2 0 R >>"),
                A("<< /Type /Pages /Kids [3 0 R 9 0 R] /Count 2 >>"),
                A("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>"),
            ]);

        /// <summary>
        /// <paramref name="depth"/> ineinander geschachtelte Listen in einem Objekt: das Einlesen (rekursiv in PDFsharp) läuft in einen
        /// Stapelüberlauf, der jeden Prozess beendet – nur im Hilfsprozess prüfen.
        /// </summary>
        public static byte[] DeepNesting(int depth)
            => Raw([
                A("<< /Type /Catalog /Pages 2 0 R >>"),
                A("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
                A("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>"),
                A(new string('[', depth) + new string(']', depth)),
            ]);

        /// <summary><paramref name="count"/> kleine Wörterbücher in einer Liste: PDFsharp legt für jedes Objekte an und braucht viel Speicher.</summary>
        public static byte[] ManyObjects(int count)
            => Raw([
                A("<< /Type /Catalog /Pages 2 0 R >>"),
                A("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
                A("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>"),
                A("[" + string.Concat(Enumerable.Repeat("<</A 1/B 2/C 3>>", count)) + "]"),
            ]);

        /// <summary>
        /// <paramref name="pages"/> Seiten mit demselben aufwendigen Inhalt (<paramref name="lines"/> Linien, komprimiert): die Datei ist klein,
        /// jede Seite braucht aber Zeit zum Darstellen.
        /// </summary>
        public static byte[] Heavy(int pages, int lines)
        {
            var content = new StringBuilder(lines * 40);
            for (int i = 0; i < lines; i++) content.Append(i % 2 == 0 ? "0 0 m 595 842 l 0 842 m 595 0 l S\n" : "10 10 m 585 832 l 10 832 m 585 10 l S\n");
            var objects = new List<byte[]>
            {
                A("<< /Type /Catalog /Pages 2 0 R >>"),
                A($"<< /Type /Pages /Kids [{string.Join(" ", Enumerable.Range(0, pages).Select(k => $"{4 + k} 0 R"))}] /Count {pages} >>"),
                RawStream("/Filter /FlateDecode", Zlib(A(content.ToString()))),
            };
            for (int k = 0; k < pages; k++) objects.Add(A("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 3 0 R >>"));
            return Raw(objects);
        }

        // ---------- Fälle für den Vergleich im eigenen Prozess und im Hilfsprozess ----------

        /// <summary>Alle Test-PDFs mit Namen und der Seitengrenze, mit der sie geprüft werden.</summary>
        public static readonly IReadOnlyDictionary<string, (Func<byte[]> Build, int MaxPages)> Cases =
            new Dictionary<string, (Func<byte[]>, int)>
            {
                ["scan"] = (() => Scan(2), 200),
                ["text"] = (() => Text(2), 200),
                ["gemischt"] = (Mixed, 200),
                ["notiz"] = (TextFile, 200),
                ["kopfzeile"] = (() => WithJunk(Text(1), 1000), 200),
                ["abgeschnitten"] = (() => Truncated(Text(2)), 200),
                ["kennwort"] = (UserPassword, 200),
                ["rechteschutz"] = (OwnerOnly, 200),
                ["javascript"] = (JavaScriptOpenAction, 200),
                ["launch"] = (LaunchAction, 200),
                ["facturx"] = (() => WithFiles([new("factur-x.xml", FacturXXml(), InAf: true)]), 200),
                ["zugferd1"] = (() => WithFiles([new("ZUGFeRD-invoice.xml", Zugferd1Xml())]), 200),
                ["rechnung-und-anhang"] = (() => WithFiles([new("factur-x.xml", FacturXXml()), new("anhang.txt", Utf8("Anhang"))]), 200),
                ["exe"] = (() => WithFiles([new("rechnung.exe", Utf8("MZ"))]), 200),
                ["falsche-wurzel"] = (() => WithFiles([new("factur-x.xml", WrongRootXml())]), 200),
                ["dtd"] = (() => WithFiles([new("factur-x.xml", DtdXml("http://127.0.0.1:9"))]), 200),
                ["xml-zu-gross"] = (() => WithFiles([new("factur-x.xml", LargeXml())]), 200),
                ["rechnung-und-javascript"] = (() => WithFiles([new("factur-x.xml", FacturXXml())], javaScript: true), 200),
                ["zu-viele-seiten"] = (() => Scan(4), 3),
                ["signiert"] = (Signed, 200),
                ["keine-seite"] = (NoPages, 200),
                ["seite-fehlt"] = (MissingPage, 200),
                ["querverweisstrom-javascript"] = (XrefStreamJavaScript, 200),
                ["hybrid-javascript"] = (HybridJavaScript, 200),
                ["hybrid-verstecktes-javascript"] = (HybridHiddenJavaScript, 200),
                ["hybrid-harmlos"] = (HybridBenign, 200),
                ["nachtrag-javascript"] = (IncrementalOpenAction, 200),
                ["nachtrag-harmlos"] = (IncrementalBenign, 200),
                ["name-mit-raute"] = (EscapedJavaScriptName, 200),
                ["ziel-fehlt"] = (OpenActionUnresolvable, 200),
                ["direkt-verschluesselt"] = (() => DirectEncrypt(), 200),
                ["direkt-verschluesselt-kennwort"] = (() => DirectEncrypt("geheim"), 200),
                ["xfa"] = (() => Xfa(asArray: true), 200),
                ["uri-beim-oeffnen"] = (() => AutomaticAction("öffnen", "URI"), 200),
                ["goto-beim-oeffnen"] = (() => AutomaticAction("öffnen", "GoTo"), 200),
                ["richmedia"] = (() => MediaAnnotation("RichMedia"), 200),
                ["verwandte-datei"] = (InvoiceWithRelatedFile, 200),
                ["verschluesselter-objektstrom"] = (() => EncryptedObjectStream(javaScript: true), 200),
                ["verschluesselt-hybrid"] = (() => EncryptedObjectStream(javaScript: false, hybrid: true), 200),
            };
    }
}
