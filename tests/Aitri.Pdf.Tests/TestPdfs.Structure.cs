using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Aitri.Pdf.Tests
{
    /// <summary>
    /// Test-PDFs zum Aufbau der Datei (Querverweisströme, hybride Dateien, nachträgliche Änderungen, direkte Verschlüsselung) und zu
    /// Aktionen, Formularen und Anmerkungen (Festlegung R15). Alles zur Laufzeit erzeugt.
    /// </summary>
    static partial class TestPdfs
    {
        const string Catalog = "<< /Type /Catalog /Pages 2 0 R >>";
        const string CatalogOpenAction = "<< /Type /Catalog /Pages 2 0 R /OpenAction 5 0 R >>";
        const string OnePageTree = "<< /Type /Pages /Kids [3 0 R] /Count 1 >>";
        const string APage = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>";
        const string JsAction = "<< /S /JavaScript /JS (app.alert\\(1\\);) >>";

        // ---------- Aufbau der Datei ----------

        /// <summary>
        /// Datei mit Querverweisstrom (<c>/Type /XRef</c>); Objekte mit <c>Compressed</c> liegen in einem Objektstrom (<c>/ObjStm</c>).
        /// Mit <paramref name="hybrid"/> zusätzlich eine klassische Tabelle, die nur die unkomprimierten Objekte nennt, und im Trailer
        /// <c>/XRefStm</c> auf den Querverweisstrom („hybrid“): nur Leser, die ihn auswerten, sehen die komprimierten Objekte.
        /// </summary>
        public static byte[] XrefStream(IReadOnlyList<(int Num, string Body, bool Compressed)> objects, bool hybrid, string objStmPadding = "")
        {
            var ms = new MemoryStream();
            void Put(string s) => ms.Write(A(s));
            Put("%PDF-1.7\n%âãÏÓ\n");
            int max = objects.Max(o => o.Num);
            int objStm = max + 1, xrefNum = max + 2, size = max + 3;
            var offsets = new Dictionary<int, long>();
            var index = new Dictionary<int, int>();
            foreach (var o in objects.Where(o => !o.Compressed))
            {
                offsets[o.Num] = ms.Length;
                Put($"{o.Num} 0 obj\n{o.Body}\nendobj\n");
            }
            var compressed = objects.Where(o => o.Compressed).ToList();
            if (compressed.Count > 0)
            {
                var head = new StringBuilder();
                var body = new StringBuilder();
                for (int i = 0; i < compressed.Count; i++)
                {
                    index[compressed[i].Num] = i;
                    head.Append($"{compressed[i].Num} {body.Length} ");
                    body.Append(compressed[i].Body).Append('\n');
                }
                byte[] data = Zlib(A(head.ToString() + body));
                offsets[objStm] = ms.Length;
                Put($"{objStm} 0 obj\n<< {objStmPadding}/Type /ObjStm /N {compressed.Count} /First {head.Length} /Filter /FlateDecode /Length {data.Length} >>\nstream\n");
                ms.Write(data);
                Put("\nendstream\nendobj\n");
            }
            long xrefOffset = ms.Length;
            var rows = new MemoryStream();
            void Row(int type, long f2, int f3)
            {
                rows.WriteByte((byte)type);
                for (int k = 3; k >= 0; k--) rows.WriteByte((byte)(f2 >> (8 * k)));
                rows.WriteByte((byte)(f3 >> 8));
                rows.WriteByte((byte)f3);
            }
            for (int n = 0; n < size; n++)
            {
                if (n == xrefNum) Row(1, xrefOffset, 0);
                else if (index.TryGetValue(n, out int i)) Row(2, objStm, i);
                else if (offsets.TryGetValue(n, out long off) && (!hybrid || n == objStm)) Row(1, off, 0);
                else Row(0, 0, n == 0 ? 65535 : 0);
            }
            byte[] x = rows.ToArray();
            int root = objects.First(o => o.Body.Contains("/Catalog")).Num;
            Put($"{xrefNum} 0 obj\n<< /Type /XRef /Size {size} /W [1 4 2] {(hybrid ? "" : $"/Root {root} 0 R ")}/Length {x.Length} >>\nstream\n");
            ms.Write(x);
            Put("\nendstream\nendobj\n");
            if (!hybrid)
            {
                Put($"startxref\n{xrefOffset}\n%%EOF\n");
                return ms.ToArray();
            }
            long table = ms.Length;
            Put($"xref\n0 {size}\n");
            for (int n = 0; n < size; n++)
                Put(n != objStm && offsets.TryGetValue(n, out long off) ? $"{off:D10} 00000 n \n" : $"0000000000 {(n == 0 ? 65535 : 0):D5} f \n");
            Put($"trailer\n<< /Size {size} /Root {root} 0 R /XRefStm {xrefOffset} >>\nstartxref\n{table}\n%%EOF\n");
            return ms.ToArray();
        }

        /// <summary>
        /// Rechteschutz (RC4 40 Bit, ohne Benutzerkennwort, /Encrypt als Objekt 4) mit Querverweisstrom: Objekt 5 liegt
        /// verschlüsselt in einem Objektstrom; es ist JavaScript (der Katalog verweist mit /OpenAction darauf) oder ein harmloses
        /// Infowörterbuch. Mit <paramref name="hybrid"/> nennt nur der Querverweisstrom den Objektstrom (siehe <see cref="XrefStream"/>).
        /// </summary>
        public static byte[] EncryptedObjectStream(bool javaScript, bool hybrid = false)
        {
            const int permissions = -44;
            byte[] id = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
            byte[] user = Pad("");
            byte[] o = Rc4(MD5.HashData(Pad("eigentuemer"))[..5], user);
            byte[] fileKey = MD5.HashData(user.Concat(o).Concat(BitConverter.GetBytes(permissions)).Concat(id).ToArray())[..5];
            byte[] u = Rc4(fileKey, PasswordPadding);
            byte[] ObjectKey(int num) => MD5.HashData([.. fileKey, (byte)num, (byte)(num >> 8), (byte)(num >> 16), 0, 0])[..10];

            var ms = new MemoryStream();
            void Put(string s) => ms.Write(A(s));
            Put("%PDF-1.7\n%âãÏÓ\n");
            const int objStm = 6, xrefNum = 7, size = 8;
            var offsets = new Dictionary<int, long>();
            void Obj(int num, string body)
            {
                offsets[num] = ms.Length;
                Put($"{num} 0 obj\n{body}\nendobj\n");
            }
            Obj(1, javaScript ? CatalogOpenAction : Catalog);
            Obj(2, OnePageTree);
            Obj(3, APage);
            Obj(4, $"<< /Filter /Standard /V 1 /R 2 /O <{Convert.ToHexString(o)}> /U <{Convert.ToHexString(u)}> /P {permissions} >>");
            string five = javaScript ? JsAction : "<< /Title (Rechnung 4711) >>";
            string head = "5 0 ";
            byte[] data = Rc4(ObjectKey(objStm), Zlib(A(head + five + "\n")));
            offsets[objStm] = ms.Length;
            Put($"{objStm} 0 obj\n<< /Type /ObjStm /N 1 /First {head.Length} /Filter /FlateDecode /Length {data.Length} >>\nstream\n");
            ms.Write(data);
            Put("\nendstream\nendobj\n");
            long xrefOffset = ms.Length;
            var rows = new MemoryStream();
            void Row(int type, long f2, int f3)
            {
                rows.WriteByte((byte)type);
                for (int k = 3; k >= 0; k--) rows.WriteByte((byte)(f2 >> (8 * k)));
                rows.WriteByte((byte)(f3 >> 8));
                rows.WriteByte((byte)f3);
            }
            for (int n = 0; n < size; n++)
            {
                if (n == xrefNum) Row(1, xrefOffset, 0);
                else if (n == 5) Row(2, objStm, 0);
                else if (offsets.TryGetValue(n, out long off) && (!hybrid || n == objStm)) Row(1, off, 0);
                else Row(0, 0, n == 0 ? 65535 : 0);
            }
            byte[] x = rows.ToArray();
            string trailer = $"/Root 1 0 R /Encrypt 4 0 R /ID [<{Convert.ToHexString(id)}> <{Convert.ToHexString(id)}>]";
            Put($"{xrefNum} 0 obj\n<< /Type /XRef /Size {size} /W [1 4 2] {(hybrid ? "" : trailer)} /Length {x.Length} >>\nstream\n");
            ms.Write(x);
            Put("\nendstream\nendobj\n");
            if (!hybrid)
            {
                Put($"startxref\n{xrefOffset}\n%%EOF\n");
                return ms.ToArray();
            }
            long table = ms.Length;
            Put($"xref\n0 {size}\n");
            for (int n = 0; n < size; n++)
                Put(n != objStm && offsets.TryGetValue(n, out long off) ? $"{off:D10} 00000 n \n" : $"0000000000 {(n == 0 ? 65535 : 0):D5} f \n");
            Put($"trailer\n<< /Size {size} {trailer} /XRefStm {xrefOffset} >>\nstartxref\n{table}\n%%EOF\n");
            return ms.ToArray();
        }

        /// <summary>Nur mit Querverweisstrom; der Katalog verweist mit /OpenAction auf JavaScript in einem Objektstrom.</summary>
        public static byte[] XrefStreamJavaScript()
            => XrefStream([(1, CatalogOpenAction, true), (2, OnePageTree, true), (3, APage, false), (5, JsAction, true)], hybrid: false);

        /// <summary>Hybrid: /OpenAction im Katalog (klassische Tabelle) auf JavaScript, das nur der Querverweisstrom nennt.</summary>
        public static byte[] HybridJavaScript()
            => XrefStream([(1, CatalogOpenAction, false), (2, OnePageTree, false), (3, APage, false), (5, JsAction, true)], hybrid: true);

        /// <summary>Hybrid ohne Aktives: im Objektstrom nur ein Infowörterbuch (wie bei Dateien aus Office-Programmen).</summary>
        public static byte[] HybridBenign()
            => XrefStream([(1, Catalog, false), (2, OnePageTree, false), (3, APage, false), (5, "<< /Title (Rechnung 4711) /Producer (Musterprogramm) >>", true)], hybrid: true);

        /// <summary>Hybrid: JavaScript in einem Objektstrom, auf das nichts verweist (nur der Querverweisstrom nennt es).</summary>
        public static byte[] HybridHiddenJavaScript()
            => XrefStream([(1, Catalog, false), (2, OnePageTree, false), (3, APage, false), (5, JsAction, true)], hybrid: true);

        /// <summary>Wie <see cref="HybridHiddenJavaScript"/>, das Wörterbuch des Objektstroms aber mit 600 Füllwerten vor /Type /ObjStm.</summary>
        public static byte[] HybridPaddedObjectStream()
            => XrefStream([(1, Catalog, false), (2, OnePageTree, false), (3, APage, false), (5, JsAction, true)], hybrid: true,
                objStmPadding: string.Concat(Enumerable.Range(0, 600).Select(i => $"/Fuell{i} {i} ")));

        /// <summary><paramref name="unit"/> so oft wiederholt, bis <paramref name="bytes"/> Bytes erreicht sind.</summary>
        public static byte[] Repeated(string unit, int bytes)
        {
            byte[] one = A(unit);
            var data = new byte[bytes];
            for (int i = 0; i < bytes; i += one.Length) one.AsSpan(0, Math.Min(one.Length, bytes - i)).CopyTo(data.AsSpan(i));
            return data;
        }

        /// <summary>
        /// Lesbare Datei (eine Seite), zwischen den Objekten und der Querverweistabelle <paramref name="bytes"/> Bytes aus wiederholtem
        /// <paramref name="unit"/> (etwa „trailer\n“): PDFsharp und PDFium springen darüber, die Durchsicht der Bytes liest sie.
        /// </summary>
        public static byte[] TrailerFloodInside(string unit, int bytes)
        {
            var ms = new MemoryStream();
            void Put(string s) => ms.Write(A(s));
            Put("%PDF-1.7\n");
            string[] objects = [Catalog, OnePageTree, APage];
            var offsets = new List<long>();
            for (int i = 0; i < objects.Length; i++)
            {
                offsets.Add(ms.Length);
                Put($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
            }
            ms.Write(Repeated(unit, bytes));
            long xref = ms.Length;
            Put($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
            foreach (long off in offsets) Put($"{off:D10} 00000 n \n");
            Put($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
            return ms.ToArray();
        }

        /// <summary>Klassische Datei mit Tabelle; <paramref name="xref"/> ist die Lage der Tabelle (für eine Änderung danach).</summary>
        static byte[] Classic(IReadOnlyList<(int Num, string Body)> objects, out long xref)
        {
            var ms = new MemoryStream();
            void Put(string s) => ms.Write(A(s));
            Put("%PDF-1.7\n%âãÏÓ\n");
            var offsets = new SortedDictionary<int, long>();
            foreach (var o in objects)
            {
                offsets[o.Num] = ms.Length;
                Put($"{o.Num} 0 obj\n{o.Body}\nendobj\n");
            }
            xref = ms.Length;
            int size = offsets.Keys.Max() + 1;
            Put($"xref\n0 {size}\n");
            for (int n = 0; n < size; n++)
                Put(offsets.TryGetValue(n, out long off) ? $"{off:D10} 00000 n \n" : $"0000000000 {(n == 0 ? 65535 : 0):D5} f \n");
            Put($"trailer\n<< /Size {size} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
            return ms.ToArray();
        }

        /// <summary>Nachträgliche Änderung: neue Fassungen von Objekten und ein weiterer Querverweisabschnitt mit /Prev.</summary>
        static byte[] Incremental(byte[] file, long previousXref, IReadOnlyList<(int Num, string Body)> objects, int size)
        {
            var ms = new MemoryStream();
            ms.Write(file);
            void Put(string s) => ms.Write(A(s));
            var offsets = new SortedDictionary<int, long>();
            foreach (var o in objects)
            {
                offsets[o.Num] = ms.Length;
                Put($"{o.Num} 0 obj\n{o.Body}\nendobj\n");
            }
            long xref = ms.Length;
            Put("xref\n");
            foreach (var (n, off) in offsets) Put($"{n} 1\n{off:D10} 00000 n \n");
            Put($"trailer\n<< /Size {size} /Root 1 0 R /Prev {previousXref} >>\nstartxref\n{xref}\n%%EOF\n");
            return ms.ToArray();
        }

        /// <summary>Unbedenkliche Datei, nachträglich um /OpenAction mit JavaScript ergänzt (wie es Acrobat aus dem letzten Abschnitt liest).</summary>
        public static byte[] IncrementalOpenAction()
        {
            byte[] file = Classic([(1, Catalog), (2, OnePageTree), (3, APage)], out long xref);
            return Incremental(file, xref, [(1, CatalogOpenAction), (5, JsAction)], 6);
        }

        /// <summary>Nachträgliche Änderung ohne Aktives (neuer Katalog mit gleichem Inhalt und Infowörterbuch).</summary>
        public static byte[] IncrementalBenign()
        {
            byte[] file = Classic([(1, Catalog), (2, OnePageTree), (3, APage)], out long xref);
            return Incremental(file, xref, [(1, Catalog), (5, "<< /Title (Rechnung 4711) >>")], 6);
        }

        /// <summary>JavaScript mit <c>#xx</c> im Namen: <c>/S /J#61vaScript</c> und <c>/#4AS</c> (gleichbedeutend mit /JavaScript und /JS).</summary>
        public static byte[] EscapedJavaScriptName()
            => Raw([A("<< /Type /Catalog /Pages 2 0 R /OpenAction 4 0 R >>"), A(OnePageTree), A(APage), A("<< /S /J#61vaScript /#4AS (app.alert\\(1\\);) >>")]);

        /// <summary>/OpenAction verweist auf ein Objekt, das es nicht gibt.</summary>
        public static byte[] OpenActionUnresolvable()
            => Raw([A("<< /Type /Catalog /Pages 2 0 R /OpenAction 9 0 R >>"), A(OnePageTree), A(APage)]);

        /// <summary>
        /// Verschlüsselung (RC4 40 Bit, Revision 2) mit dem Wörterbuch direkt im Trailer statt als Verweis – PDFsharp übergeht es, PDFium nicht.
        /// Ohne <paramref name="userPassword"/> nur Rechteschutz, sonst ein Kennwort zum Öffnen. Die Seite hat keinen Inhalt.
        /// </summary>
        public static byte[] DirectEncrypt(string userPassword = "")
        {
            const int permissions = -44;   // Drucken und Kopieren gesperrt
            byte[] id = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
            byte[] user = Pad(userPassword);
            byte[] o = Rc4(MD5.HashData(Pad("eigentuemer"))[..5], user);
            byte[] key = MD5.HashData(user.Concat(o).Concat(BitConverter.GetBytes(permissions)).Concat(id).ToArray())[..5];
            byte[] u = Rc4(key, PasswordPadding);
            var ms = new MemoryStream();
            void Put(string s) => ms.Write(A(s));
            Put("%PDF-1.4\n");
            string[] objects = [Catalog, OnePageTree, APage];
            var offsets = new List<long>();
            for (int i = 0; i < objects.Length; i++)
            {
                offsets.Add(ms.Length);
                Put($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
            }
            long xref = ms.Length;
            Put($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
            foreach (long off in offsets) Put($"{off:D10} 00000 n \n");
            Put($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R /ID [<{Convert.ToHexString(id)}> <{Convert.ToHexString(id)}>] "
                + $"/Encrypt << /Filter /Standard /V 1 /R 2 /O <{Convert.ToHexString(o)}> /U <{Convert.ToHexString(u)}> /P {permissions} >> >>\n"
                + $"startxref\n{xref}\n%%EOF\n");
            return ms.ToArray();
        }

        static readonly byte[] PasswordPadding =
        [
            0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
            0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A,
        ];

        static byte[] Pad(string password) => Encoding.ASCII.GetBytes(password).Concat(PasswordPadding).Take(32).ToArray();

        static byte[] Rc4(byte[] key, byte[] data)
        {
            byte[] s = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
            for (int i = 0, j = 0; i < 256; i++)
            {
                j = (j + s[i] + key[i % key.Length]) & 255;
                (s[i], s[j]) = (s[j], s[i]);
            }
            var r = new byte[data.Length];
            for (int k = 0, i = 0, j = 0; k < data.Length; k++)
            {
                i = (i + 1) & 255;
                j = (j + s[i]) & 255;
                (s[i], s[j]) = (s[j], s[i]);
                r[k] = (byte)(data[k] ^ s[(s[i] + s[j]) & 255]);
            }
            return r;
        }

        // ---------- Formulare, Aktionen, Anmerkungen ----------

        /// <summary>Formular mit XFA (Skript im XML, kein /JS): als Liste aus Teilen oder als ein Strom.</summary>
        public static byte[] Xfa(bool asArray)
        {
            var doc = new PdfDocument();
            AddTextPage(doc);
            var xml = new PdfDictionary(doc);
            xml.CreateStream(Utf8("<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\"><template xmlns=\"http://www.xfa.org/schema/xfa-template/3.3/\">"
                + "<subform><event activity=\"initialize\"><script contentType=\"application/x-javascript\">app.alert(1);</script></event>"
                + "</subform></template></xdp:xdp>"));
            doc.Internals.AddObject(xml);
            var form = new PdfDictionary(doc);
            form.Elements["/Fields"] = new PdfArray(doc);
            form.Elements["/XFA"] = asArray ? new PdfArray(doc, new PdfString("template"), xml.Reference!) : xml.Reference!;
            doc.Internals.Catalog.Elements["/AcroForm"] = form;
            return Save(doc);
        }

        /// <summary>
        /// Eine Aktion der Art <paramref name="type"/> (z. B. URI, GoToR, ImportData, SubmitForm, Launch, GoTo, Named), ausgelöst
        /// <paramref name="where"/>: „öffnen“ (/OpenAction im Katalog), „seite“ (/AA /O der Seite), „verweis“ (/AA /E einer Verweis-Anmerkung),
        /// „feld“ (/AA /K eines Formularfelds), „kette“ (/OpenAction /GoTo mit /Next auf die Aktion), „ziel“ (/OpenAction als Sprungziel).
        /// </summary>
        public static byte[] AutomaticAction(string where, string type)
        {
            var doc = new PdfDocument();
            PdfPage page = AddTextPage(doc);
            PdfDictionary Action(string t)
            {
                var a = new PdfDictionary(doc);
                a.Elements.SetName("/S", "/" + t);
                switch (t)
                {
                    case "URI": a.Elements.SetString("/URI", "https://example.org/rechnung"); break;
                    case "GoToR" or "ImportData" or "SubmitForm" or "Launch": a.Elements.SetString("/F", "\\\\server\\freigabe\\daten.pdf"); break;
                    case "GoTo": a.Elements["/D"] = new PdfArray(doc, page.Reference!, new PdfName("/Fit")); break;
                    case "Named": a.Elements.SetName("/N", "/NextPage"); break;
                }
                return a;
            }
            PdfDictionary Trigger(string key)
            {
                var aa = new PdfDictionary(doc);
                aa.Elements[key] = Action(type);
                return aa;
            }
            PdfDictionary catalog = doc.Internals.Catalog;
            switch (where)
            {
                case "öffnen":
                    catalog.Elements["/OpenAction"] = Action(type);
                    break;
                case "seite":
                    page.Elements["/AA"] = Trigger("/O");
                    break;
                case "verweis" or "feld":
                    var annot = new PdfDictionary(doc);
                    annot.Elements.SetName("/Type", "/Annot");
                    annot.Elements.SetName("/Subtype", where == "verweis" ? "/Link" : "/Widget");
                    annot.Elements["/Rect"] = Rect(doc);
                    if (where == "feld")
                    {
                        annot.Elements.SetName("/FT", "/Tx");
                        annot.Elements.SetString("/T", "Betrag");
                    }
                    annot.Elements["/AA"] = Trigger(where == "verweis" ? "/E" : "/K");
                    doc.Internals.AddObject(annot);
                    page.Elements["/Annots"] = new PdfArray(doc, annot.Reference!);
                    if (where == "feld")
                    {
                        var form = new PdfDictionary(doc);
                        form.Elements["/Fields"] = new PdfArray(doc, annot.Reference!);
                        catalog.Elements["/AcroForm"] = form;
                    }
                    break;
                case "kette":
                    PdfDictionary go = Action("GoTo");
                    go.Elements["/Next"] = Action(type);
                    catalog.Elements["/OpenAction"] = go;
                    break;
                case "ziel":
                    catalog.Elements["/OpenAction"] = new PdfArray(doc, page.Reference!, new PdfName("/Fit"));
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(where));
            }
            return Save(doc);
        }

        /// <summary>Eine Anmerkung der Unterart <paramref name="subtype"/> (3D, RichMedia, Movie, Sound, Screen) auf Seite 1.</summary>
        public static byte[] MediaAnnotation(string subtype)
        {
            var doc = new PdfDocument();
            PdfPage page = AddTextPage(doc);
            var annot = new PdfDictionary(doc);
            annot.Elements.SetName("/Type", "/Annot");
            annot.Elements.SetName("/Subtype", "/" + subtype);
            annot.Elements["/Rect"] = Rect(doc);
            doc.Internals.AddObject(annot);
            page.Elements["/Annots"] = new PdfArray(doc, annot.Reference!);
            return Save(doc);
        }

        /// <summary>factur-x.xml, deren Dateiangabe zusätzlich eine verwandte Datei (/RF) mit eigenem Strom nennt.</summary>
        public static byte[] InvoiceWithRelatedFile()
        {
            var doc = new PdfDocument();
            AddTextPage(doc);
            PdfDictionary spec = FileSpec(doc, "factur-x.xml", FacturXXml());
            var part = new PdfDictionary(doc);
            part.Elements.SetName("/Type", "/EmbeddedFile");
            part.CreateStream(Utf8("Teil 2"));
            doc.Internals.AddObject(part);
            var rf = new PdfDictionary(doc);
            rf.Elements["/F"] = new PdfArray(doc, new PdfString("teil2.bin"), part.Reference!);
            spec.Elements["/RF"] = rf;
            var tree = new PdfDictionary(doc);
            tree.Elements["/Names"] = new PdfArray(doc, new PdfString("factur-x.xml"), spec.Reference!);
            var names = new PdfDictionary(doc);
            names.Elements["/EmbeddedFiles"] = tree;
            doc.Internals.Catalog.Elements["/Names"] = names;
            return Save(doc);
        }

        /// <summary>
        /// Scan mit <paramref name="pages"/> Seiten, die alle dasselbe Bild (A4, 300 dpi) zeigen: klein als Datei, aber jede Seite muss
        /// dargestellt werden.
        /// </summary>
        public static byte[] ScanSharedImage(int pages)
        {
            var doc = new PdfDocument();
            XImage image = XImage.FromStream(new MemoryStream(ScanJpeg.Value));
            for (int i = 0; i < pages; i++)
            {
                PdfPage page = AddPage(doc);
                using XGraphics g = XGraphics.FromPdfPage(page);
                g.DrawImage(image, 0, 0, page.Width.Point, page.Height.Point);
            }
            return Save(doc);
        }
    }
}
