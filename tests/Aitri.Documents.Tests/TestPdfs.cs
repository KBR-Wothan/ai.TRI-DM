using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Aitri.Documents.Tests
{
    /// <summary>Von Hand gebaute kleinste PDFs für Fälle, die der PdfPig-Builder nicht schreibt.</summary>
    static class TestPdfs
    {
        static readonly byte[] Padding =
        {
            0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
            0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A,
        };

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
        {
            string content = $"BT /F1 12 Tf 40 780 Td ({text}) Tj ET\nBT /F2 12 Tf 40 760 Td (Schrift fehlt) Tj ET\n";
            return Build(new[]
            {
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R /F2 9 0 R >> >> /Contents 4 0 R >>",
                $"<< /Length {content.Length} >>\nstream\n{content}endstream",
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            }, "");
        }

        static byte[] Build(IReadOnlyList<string> objects, string trailer)
        {
            var sb = new StringBuilder("%PDF-1.4\n");
            var offsets = new List<int>();
            for (int i = 0; i < objects.Count; i++)
            {
                offsets.Add(sb.Length);
                sb.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
            }
            int xref = sb.Length;
            sb.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
            foreach (int off in offsets) sb.Append($"{off:D10} 00000 n \n");
            sb.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R {trailer} >>\nstartxref\n{xref}\n%%EOF\n");
            return Encoding.ASCII.GetBytes(sb.ToString());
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
