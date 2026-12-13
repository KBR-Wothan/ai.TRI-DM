using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Aitri.Documents.Tests
{
    /// <summary>Von Hand gebaute kleinste PDFs für Fälle, die der PdfPig-Builder nicht schreibt (auch präparierte Dateien).</summary>
    static class TestPdfs
    {
        static readonly byte[] Padding =
        {
            0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
            0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A,
        };

        const string Helvetica = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>";

        /// <summary>
        /// PDF mit dem Standard-Sicherheitsverfahren (RC4 40 Bit, Revision 2, PDF 1.7 Abschnitt 7.6.3) und einem Benutzerkennwort: ohne
        /// Kennwort lässt sie sich nicht öffnen. Die Seite hat keinen Inhaltsstrom, daher ist nichts zu verschlüsseln.
        /// </summary>
        public static byte[] Encrypted(string userPassword)
        {
            const int permissions = -4;
            byte[] id = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
            byte[] user = Pad(userPassword);
            // Algorithmus 3: O aus dem Eigentümerkennwort
            byte[] ownerKey = MD5.HashData(Pad("eigentuemer"))[..5];
            byte[] o = Rc4(ownerKey, user);
            // Algorithmus 2: Schlüssel; Algorithmus 4: U
            byte[] key = MD5.HashData(user.Concat(o).Concat(BitConverter.GetBytes(permissions)).Concat(id).ToArray())[..5];
            byte[] u = Rc4(key, Padding);
            return Build(new[]
            {
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>",
                $"<< /Filter /Standard /V 1 /R 2 /O <{Hex(o)}> /U <{Hex(u)}> /P {permissions} >>",
            }, $"/Encrypt 4 0 R /ID [<{Hex(id)}> <{Hex(id)}>]");
        }

        /// <summary>Eine Seite mit lesbarem Text in Helvetica und einer zweiten Zeile in einer Schrift, deren Objekt fehlt.</summary>
        public static byte[] MissingFont(string text)
            => OnePage($"BT /F1 12 Tf 40 780 Td ({text}) Tj ET\nBT /F2 12 Tf 40 760 Td (Schrift fehlt) Tj ET\n", "/Font << /F1 5 0 R /F2 9 0 R >>");

        /// <summary>Eine Seite mit dem Inhaltsstrom <paramref name="content"/> (unkomprimiert) und den Ressourcen; Objekt 5 ist Helvetica.</summary>
        public static byte[] OnePage(string content, string resources, string mediaBox = "0 0 595 842")
            => Build(new[]
            {
                Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
                Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
                Ascii($"<< /Type /Page /Parent 2 0 R /MediaBox [{mediaBox}] /Resources << {resources} >> /Contents 4 0 R >>"),
                Stream("", Encoding.Latin1.GetBytes(content)),
                Ascii(Helvetica),
            }, "");

        /// <summary>Mehrere A4-Seiten (Inhalt unkomprimiert, Ressourcen je Seite); Objekt 3 ist Helvetica.</summary>
        public static byte[] Pages(params (string Content, string Resources)[] pages)
        {
            var objects = new List<byte[]>
            {
                Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
                Ascii($"<< /Type /Pages /Kids [{string.Join(" ", pages.Select((_, k) => $"{4 + 2 * k} 0 R"))}] /Count {pages.Length} >>"),
                Ascii(Helvetica),
            };
            for (int k = 0; k < pages.Length; k++)
            {
                objects.Add(Ascii($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << {pages[k].Resources} >> /Contents {5 + 2 * k} 0 R >>"));
                objects.Add(Stream("", Encoding.Latin1.GetBytes(pages[k].Content)));
            }
            return Build(objects, "");
        }

        /// <summary>Eine Seite, deren Inhaltsstrom mit dem Filter <paramref name="filter"/> kodiert ist; Schrift F1 ist Helvetica.</summary>
        public static byte[] EncodedContent(string filter, byte[] encoded)
            => Build(new[]
            {
                Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
                Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
                Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>"),
                Stream($"/Filter /{filter}", encoded),
                Ascii(Helvetica),
            }, "");

        /// <summary>
        /// Seitenbaum mit <paramref name="kids"/> Verweisen auf dieselbe Seite; /Count wie angegeben (sonst ehrlich). Mit
        /// <paramref name="indirect"/> steht das Kids-Feld in einem eigenen Objekt (/Kids 4 0 R).
        /// </summary>
        public static byte[] ManyPages(int kids, int? count = null, bool indirect = false)
        {
            var array = new StringBuilder("[", kids * 6 + 8);
            for (int i = 0; i < kids; i++) array.Append("3 0 R ");
            array.Append(']');
            var objects = new List<byte[]>
            {
                Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
                Ascii($"<< /Type /Pages /Kids {(indirect ? "4 0 R" : array.ToString())} /Count {count ?? kids} >>"),
                Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>"),
            };
            if (indirect) objects.Add(Ascii(array.ToString()));
            return Build(objects, "");
        }

        /// <summary>
        /// Seitenbaum in einem Objektstrom (mit Querverweis-Strom): Objekt 3 (Seiten, <paramref name="kids"/> Verweise, /Count 1) und 4
        /// (Seite) stehen im Objektstrom 2, komprimiert oder ohne Filter.
        /// </summary>
        public static byte[] PageTreeInObjectStream(int kids, bool compressed)
        {
            var pages = new StringBuilder("<< /Type /Pages /Kids [", kids * 6 + 64);
            for (int i = 0; i < kids; i++) pages.Append("4 0 R ");
            pages.Append("] /Count 1 >>");
            string page = "<< /Type /Page /Parent 3 0 R /MediaBox [0 0 595 842] >>";
            string header = $"3 0 4 {pages.Length + 1} ";
            byte[] data = Ascii(header + pages + "\n" + page);
            byte[] stored = compressed ? Flate(data, 1) : data;
            var ms = new MemoryStream();
            void Put(string s) => ms.Write(Ascii(s));
            Put("%PDF-1.5\n");
            long o1 = ms.Length;
            Put("1 0 obj\n<< /Type /Catalog /Pages 3 0 R >>\nendobj\n");
            long o2 = ms.Length;
            Put($"2 0 obj\n<< /Type /ObjStm /N 2 /First {header.Length} {(compressed ? "/Filter /FlateDecode " : "")}/Length {stored.Length} >>\nstream\n");
            ms.Write(stored);
            Put("\nendstream\nendobj\n");
            long o5 = ms.Length;
            // Querverweis-Strom: Typ (1 Byte), Feld 2 (4 Byte), Feld 3 (2 Byte)
            var rows = new MemoryStream();
            void Row(int type, long f2, int f3)
            {
                rows.WriteByte((byte)type);
                for (int k = 3; k >= 0; k--) rows.WriteByte((byte)(f2 >> (8 * k)));
                rows.WriteByte((byte)(f3 >> 8));
                rows.WriteByte((byte)f3);
            }
            Row(0, 0, 65535);
            Row(1, o1, 0);
            Row(1, o2, 0);
            Row(2, 2, 0);
            Row(2, 2, 1);
            Row(1, o5, 0);
            byte[] xref = rows.ToArray();
            Put($"5 0 obj\n<< /Type /XRef /Size 6 /W [1 4 2] /Root 1 0 R /Length {xref.Length} >>\nstream\n");
            ms.Write(xref);
            Put($"\nendstream\nendobj\nstartxref\n{o5}\n%%EOF\n");
            return ms.ToArray();
        }

        /// <summary>
        /// <paramref name="pages"/> Seiten mit Text (Helvetica); die Ressourcen jeder Seite stehen in einem eigenen Objektstrom, der entpackt
        /// rund <paramref name="padBytes"/> Byte groß ist (Leerzeichen, Flate) – jede gelesene Seite verbraucht so vom Budget der ganzen Datei
        /// (<see cref="PdfBudget.OtherBytes"/>), bis es aufgebraucht ist (wie bei zusammengefügten PDFs mit eigenen Schriften je Seite).
        /// </summary>
        public static byte[] OtherBudgetPerPage(int pages, int padBytes)
        {
            int resourcesFirst = 4 + 3 * pages, xrefObject = resourcesFirst + pages;
            var offsets = new long[resourcesFirst];
            var ms = new MemoryStream();
            void Put(string s) => ms.Write(Ascii(s));
            void Obj(int n, byte[] body)
            {
                offsets[n] = ms.Length;
                Put($"{n} 0 obj\n");
                ms.Write(body);
                Put("\nendobj\n");
            }
            Put("%PDF-1.5\n");
            Obj(1, Ascii("<< /Type /Catalog /Pages 2 0 R >>"));
            Obj(2, Ascii($"<< /Type /Pages /Kids [{string.Join(" ", Enumerable.Range(0, pages).Select(k => $"{4 + 3 * k} 0 R"))}] /Count {pages} >>"));
            Obj(3, Ascii(Helvetica));
            var spaces = new byte[1 << 20];
            Array.Fill(spaces, (byte)' ');
            for (int k = 0; k < pages; k++)
            {
                int page = 4 + 3 * k, resources = resourcesFirst + k;
                Obj(page, Ascii($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources {resources} 0 R /Contents {page + 1} 0 R >>"));
                Obj(page + 1, Stream("", Ascii($"BT /F1 12 Tf 40 780 Td (Seite {k + 1}: Rechnung der Muster GmbH vom 3. Mai 2026 ueber {k + 1}00 Euro) Tj ET")));
                string header = $"{resources} 0 ";
                using var packed = new MemoryStream();
                using (var z = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
                {
                    z.Write(Ascii(header + "<< /Font << /F1 3 0 R >> >>\n"));
                    for (long left = padBytes; left > 0; left -= spaces.Length) z.Write(spaces, 0, (int)Math.Min(left, spaces.Length));
                }
                Obj(page + 2, Stream($"/Type /ObjStm /N 1 /First {header.Length} /Filter /FlateDecode", packed.ToArray()));
            }
            long xrefAt = ms.Length;
            // Querverweis-Strom: Typ (1 Byte), Feld 2 (4 Byte), Feld 3 (2 Byte)
            var rows = new MemoryStream();
            void Row(int type, long f2, int f3)
            {
                rows.WriteByte((byte)type);
                for (int b = 3; b >= 0; b--) rows.WriteByte((byte)(f2 >> (8 * b)));
                rows.WriteByte((byte)(f3 >> 8));
                rows.WriteByte((byte)f3);
            }
            Row(0, 0, 65535);
            for (int n = 1; n < resourcesFirst; n++) Row(1, offsets[n], 0);
            for (int k = 0; k < pages; k++) Row(2, 4 + 3 * k + 2, 0);
            Row(1, xrefAt, 0);
            byte[] xref = rows.ToArray();
            Put($"{xrefObject} 0 obj\n<< /Type /XRef /Size {xrefObject + 1} /W [1 4 2] /Root 1 0 R /Length {xref.Length} >>\nstream\n");
            ms.Write(xref);
            Put($"\nendstream\nendobj\nstartxref\n{xrefAt}\n%%EOF\n");
            return ms.ToArray();
        }

        /// <summary>
        /// Eine Seite mit dem Inhalt <paramref name="pageContent"/> und Formularen (Fm1, Fm2, … als Objekte 6, 7, …), die sich gegenseitig
        /// aufrufen können; Schrift F1 (Objekt 5) ist Helvetica.
        /// </summary>
        public static byte[] Forms(string pageContent, params string[] forms)
        {
            string xobjects = string.Join(" ", forms.Select((_, k) => $"/Fm{k + 1} {6 + k} 0 R"));
            string resources = $"<< /Font << /F1 5 0 R >> /XObject << {xobjects} >> >>";
            var objects = new List<byte[]>
            {
                Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
                Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
                Ascii($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources {resources} /Contents 4 0 R >>"),
                Stream("", Encoding.Latin1.GetBytes(pageContent)),
                Ascii(Helvetica),
            };
            foreach (string form in forms)
                objects.Add(Stream($"/Type /XObject /Subtype /Form /BBox [0 0 595 842] /Resources {resources}", Encoding.Latin1.GetBytes(form)));
            return Build(objects, "");
        }

        /// <summary>Eine Seite mit Text in einer TrueType-Schrift, deren Programm (FontFile2) LZW-kodiert ist: <paramref name="codes"/> Einzelzeichen.</summary>
        public static byte[] LzwFont(int codes)
            => Build(new[]
            {
                Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
                Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
                Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>"),
                Stream("", Ascii("BT /F1 12 Tf 40 780 Td (Hallo Welt, das ist ein Test mit genug Zeichen fuer die Textebene) Tj ET")),
                Ascii("<< /Type /Font /Subtype /TrueType /BaseFont /Foo /FirstChar 32 /LastChar 32 /Widths [500] /FontDescriptor 6 0 R >>"),
                Ascii("<< /Type /FontDescriptor /FontName /Foo /Flags 32 /FontBBox [0 0 1000 1000] /ItalicAngle 0 /Ascent 800 /Descent -200 /CapHeight 700 /StemV 80 /FontFile2 7 0 R >>"),
                Stream($"/Length1 {codes} /Filter /LZWDecode", LzwLiterals(codes)),
            }, "");

        /// <summary>LZW (EarlyChange 1) aus <paramref name="n"/> Einzelzeichen-Codes: jeder gibt ein Byte aus und legt (ab dem zweiten) einen Eintrag an.</summary>
        public static byte[] LzwLiterals(int n)
        {
            var bits = new BitWriter();
            int count = 258, codeBits = 9;
            for (int i = 0; i < n; i++)
            {
                bits.Write('a' + i % 26, codeBits);
                if (i > 0) count++;
                codeBits = count >= 2047 ? 12 : count >= 1023 ? 11 : count >= 511 ? 10 : 9;
            }
            bits.Write(257, codeBits);
            return bits.ToArray();
        }

        /// <summary>Zlib-Daten (wie FlateDecode) von <paramref name="count"/> Wiederholungen von <paramref name="chunk"/>, ohne alles im Speicher zu halten.</summary>
        public static byte[] Flate(byte[] chunk, int count)
        {
            using var ms = new MemoryStream();
            using (var z = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                for (int i = 0; i < count; i++) z.Write(chunk);
            return ms.ToArray();
        }

        /// <summary>LZW-Daten (PDF, EarlyChange 1), die sich immer weiter aufblähen: jeder Code verweist auf den jüngsten, längsten Eintrag.</summary>
        public static byte[] LzwBomb(int codes)
        {
            var bits = new BitWriter();
            int tableCount = 258, codeBits = 9;
            void Put(int code)
            {
                bits.Write(code, codeBits);
                codeBits = tableCount >= 2047 ? 12 : tableCount >= 1023 ? 11 : tableCount >= 511 ? 10 : 9;
            }
            Put('a');
            for (int i = 0; i < codes; i++)
            {
                // solange die Tabelle wächst, ist der jüngste Eintrag der längste; danach immer wieder der letzte mit 12 Bit erreichbare
                int code = Math.Min(tableCount, 4095);
                tableCount++;
                Put(code);
            }
            bits.Write(257, codeBits);
            return bits.ToArray();
        }

        /// <summary>RunLength-Daten: je zwei Byte 128 gleiche Byte.</summary>
        public static byte[] RunLengthBomb(int pairs)
        {
            var b = new byte[pairs * 2 + 1];
            for (int i = 0; i < pairs; i++) { b[2 * i] = 129; b[2 * i + 1] = (byte)' '; }
            b[^1] = 128;
            return b;
        }

        // ---------- Leseprozess und Grenzen (Runde 3) ----------

        const string Catalog = "<< /Type /Catalog /Pages 2 0 R >>";
        const string Invoice = "BT /F1 12 Tf 40 780 Td (Rechnung der Muster GmbH vom 3. Mai 2026 ueber 120 Euro, zahlbar bis Ende Mai) Tj ET";

        /// <summary>Namensbaum der Sprungziele, der sich selbst als Kind enthält (400 Byte): PdfPig läuft beim Öffnen in einen Stapelüberlauf.</summary>
        public static byte[] DestsCycle()
            => Build(new[]
            {
                "<< /Type /Catalog /Pages 2 0 R /Names << /Dests 4 0 R >> >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>",
                "<< /Kids [4 0 R] >>",
            }, "");

        /// <summary>
        /// <paramref name="nodes"/> Seitenknoten im Kreis (2 → 4 → 5 → … → 2), jeder mit derselben Seite: ab rund 1.000 Knoten legt PdfPig
        /// den Baum ohne Ende an (Speicherbombe, über 3 GB in Sekunden).
        /// </summary>
        public static byte[] PageTreeCycle(int nodes)
        {
            var objects = new List<string>
            {
                Catalog,
                "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>",
            };
            for (int k = 0; k < nodes; k++) objects.Add($"<< /Type /Pages /Kids [3 0 R {(k == nodes - 1 ? 2 : 5 + k)} 0 R] /Count 1 >>");
            return Build(objects, "");
        }

        /// <summary>
        /// <paramref name="pages"/> Seiten mit je rund <paramref name="bytes"/> Byte Pfaden (Flate, unter dem Budget einer Seite): erlaubt, aber
        /// das Lesen braucht Sekunden je Seite.
        /// </summary>
        public static byte[] HeavyPages(int pages, int bytes)
        {
            byte[] content = Flate(Ascii("10 10 m 20 20 l S\n"), bytes / 18);
            var objects = new List<byte[]>
            {
                Ascii(Catalog),
                Ascii($"<< /Type /Pages /Kids [{string.Join(" ", Enumerable.Range(0, pages).Select(k => $"{3 + 2 * k} 0 R"))}] /Count {pages} >>"),
            };
            for (int k = 0; k < pages; k++)
            {
                objects.Add(Ascii($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents {4 + 2 * k} 0 R >>"));
                objects.Add(Stream("/Filter /FlateDecode", content));
            }
            return Build(objects, "");
        }

        /// <summary>Eine lesbare Seite und ein Bild-Datenstrom aus <paramref name="count"/>-mal <paramref name="text"/> (z. B. „/Kids [“ ohne Ende).</summary>
        public static byte[] RepeatedInStream(string text, int count)
            => Build(new[]
            {
                Ascii(Catalog),
                Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
                Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>"),
                Stream("", Ascii(Invoice)),
                Ascii(Helvetica),
                Stream("/Subtype /Image /Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray", Ascii(string.Concat(Enumerable.Repeat(text, count)))),
            }, "");

        /// <summary>
        /// Eine Seite mit <paramref name="fonts"/> TrueType-Schriften, alle mit derselben ToUnicode-CMap über alle 65.536 Zwei-Byte-Codes
        /// (Flate, entpackt rund 1,2 MB): PdfPig dekodiert und liest sie für jede Schrift neu.
        /// </summary>
        public static byte[] SharedToUnicode(int fonts)
        {
            var cmap = new StringBuilder("/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /X def /CMapType 2 def\n1 begincodespacerange <0000> <FFFF> endcodespacerange\n");
            for (int b = 0; b < 65536; b += 100)
            {
                int n = Math.Min(100, 65536 - b);
                cmap.Append(n).Append(" beginbfchar\n");
                for (int c = b; c < b + n; c++) cmap.Append($"<{c:X4}> <{c % 0xD000 + 0x20:X4}{c % 0xD000 + 0x21:X4}>\n");
                cmap.Append("endbfchar\n");
            }
            cmap.Append("endcmap CMapName currentdict /CMap defineresource pop end end\n");
            string names = string.Concat(Enumerable.Range(0, fonts).Select(k => $"/F{k + 1} {7 + k} 0 R "));
            var objects = new List<byte[]>
            {
                Ascii(Catalog),
                Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
                Ascii($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << {names}>> >> /Contents 4 0 R >>"),
                Stream("", Ascii("BT 12 TL 40 780 Td " + string.Concat(Enumerable.Range(0, fonts).Select(k => $"/F{k + 1} 12 Tf (Hallo Welt) Tj\n")) + "ET")),
                Stream("/Filter /FlateDecode", Flate(Ascii(cmap.ToString()), 1)),
                Ascii("<< /Type /FontDescriptor /FontName /Arial /Flags 32 /FontBBox [0 0 1000 1000] /ItalicAngle 0 /Ascent 800 /Descent -200 /CapHeight 700 /StemV 80 >>"),
            };
            for (int k = 0; k < fonts; k++)
                objects.Add(Ascii("<< /Type /Font /Subtype /TrueType /BaseFont /Arial /FirstChar 32 /LastChar 32 /Widths [500] /FontDescriptor 6 0 R /ToUnicode 5 0 R >>"));
            return Build(objects, "");
        }

        /// <summary>
        /// Eine Seite, deren Inhaltsstrom mit <paramref name="filter"/> (LZWDecode oder FlateDecode) und PNG-Prädiktor kodiert ist; /Columns
        /// macht eine Zeile viel länger als alle Daten (1 KB Datei).
        /// </summary>
        public static byte[] PredictorColumns(string filter, int columns)
        {
            byte[] raw = Ascii("BT /F1 12 Tf 40 780 Td (Hallo Welt) Tj ET");
            byte[] data = filter == "LZWDecode" ? LzwOf(raw) : Flate(raw, 1);
            return Build(new[]
            {
                Ascii(Catalog),
                Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
                Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>"),
                Stream($"/Filter /{filter} /DecodeParms << /Predictor 12 /Colors 4 /BitsPerComponent 8 /Columns {columns} >>", data),
                Ascii(Helvetica),
            }, "");
        }

        /// <summary>LZW (EarlyChange 1) aus Einzelzeichen-Codes für beliebige Byte.</summary>
        static byte[] LzwOf(byte[] data)
        {
            var bits = new BitWriter();
            int count = 258, codeBits = 9;
            for (int i = 0; i < data.Length; i++)
            {
                bits.Write(data[i], codeBits);
                if (i > 0) count++;
                codeBits = count >= 2047 ? 12 : count >= 1023 ? 11 : count >= 511 ? 10 : 9;
            }
            bits.Write(257, codeBits);
            return bits.ToArray();
        }

        sealed class BitWriter
        {
            readonly List<byte> _bytes = new();
            int _acc, _n;

            public void Write(int value, int bits)
            {
                for (int i = bits - 1; i >= 0; i--)
                {
                    _acc = (_acc << 1) | ((value >> i) & 1);
                    if (++_n == 8) { _bytes.Add((byte)_acc); _acc = 0; _n = 0; }
                }
            }

            public byte[] ToArray()
            {
                if (_n > 0) { _bytes.Add((byte)(_acc << (8 - _n))); _acc = 0; _n = 0; }
                return _bytes.ToArray();
            }
        }

        static byte[] Ascii(string s) => Encoding.Latin1.GetBytes(s);

        static byte[] Stream(string dict, byte[] data)
            => Ascii($"<< {dict} /Length {data.Length} >>\nstream\n").Concat(data).Concat(Ascii("\nendstream")).ToArray();

        static byte[] Build(IReadOnlyList<string> objects, string trailer) => Build(objects.Select(Ascii).ToArray(), trailer);

        static byte[] Build(IReadOnlyList<byte[]> objects, string trailer)
        {
            var ms = new MemoryStream();
            void Put(string s) => ms.Write(Ascii(s));
            Put("%PDF-1.4\n");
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
            foreach (long off in offsets) Put($"{off:D10} 00000 n \n");
            Put($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R {trailer} >>\nstartxref\n{xref}\n%%EOF\n");
            return ms.ToArray();
        }

        static byte[] Pad(string password)
        {
            byte[] p = Encoding.ASCII.GetBytes(password);
            return p.Concat(Padding).Take(32).ToArray();
        }

        static string Hex(byte[] b) => Convert.ToHexString(b);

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
    }
}
