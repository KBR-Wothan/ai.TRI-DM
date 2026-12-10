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

        /// <summary>Seitenbaum mit <paramref name="kids"/> Verweisen auf dieselbe Seite.</summary>
        public static byte[] ManyPages(int kids)
        {
            var sb = new StringBuilder("<< /Type /Pages /Kids [", kids * 6 + 64);
            for (int i = 0; i < kids; i++) sb.Append("3 0 R ");
            sb.Append($"] /Count {kids} >>");
            return Build(new[]
            {
                Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
                Ascii(sb.ToString()),
                Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>"),
            }, "");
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
