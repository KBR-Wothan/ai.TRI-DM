using System;
using System.Text;
using System.Text.Unicode;

namespace Aitri
{
    /// <summary>Erkennt die Kodierung einer Textdatei aus ihrem Anfang: BOM, gültiges UTF-8, UTF-16 ohne BOM, sonst Windows-1252.</summary>
    public static class EncodingDetector
    {
        static readonly Lazy<Encoding> Ansi = new(() =>
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);   // gehört zur .NET-Laufzeit
            return Encoding.GetEncoding(1252);
        });

        public static Encoding Windows1252 => Ansi.Value;

        public static Encoding Detect(ReadOnlySpan<byte> head)
        {
            if (head.Length >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF) return Encoding.UTF8;
            if (head.Length >= 2 && head[0] == 0xFF && head[1] == 0xFE) return Encoding.Unicode;
            if (head.Length >= 2 && head[0] == 0xFE && head[1] == 0xFF) return Encoding.BigEndianUnicode;
            var nulls = Utf16WithoutBom(head);
            if (nulls == 1) return Encoding.Unicode;
            if (nulls == 2) return Encoding.BigEndianUnicode;
            return IsValidUtf8(head) ? Encoding.UTF8 : Windows1252;
        }

        /// <summary>Gilt der Anfang als UTF-16 (mit BOM oder wegen vieler Nullbytes jedes zweiten Bytes)?</summary>
        internal static bool IsUtf16(ReadOnlySpan<byte> head)
        {
            if (head.Length >= 2 && ((head[0] == 0xFF && head[1] == 0xFE) || (head[0] == 0xFE && head[1] == 0xFF))) return true;
            return Utf16WithoutBom(head) != 0;
        }

        // 0 = nein, 1 = little endian, 2 = big endian
        static int Utf16WithoutBom(ReadOnlySpan<byte> head)
        {
            var pairs = head.Length / 2;
            if (pairs < 2) return 0;
            int even = 0, odd = 0;
            for (var i = 0; i < pairs; i++)
            {
                if (head[2 * i] == 0) even++;
                if (head[2 * i + 1] == 0) odd++;
            }
            if (odd * 10 >= pairs * 3 && even * 20 <= pairs) return 1;   // Latein in UTF-16 LE: jedes zweite Byte 00
            if (even * 10 >= pairs * 3 && odd * 20 <= pairs) return 2;
            return 0;
        }

        static bool IsValidUtf8(ReadOnlySpan<byte> head)
        {
            // der Anfang kann mitten in einem Mehrbytezeichen enden
            var end = head.Length;
            for (var back = 1; back <= Math.Min(3, end); back++)
            {
                var b = head[end - back];
                if ((b & 0xC0) == 0x80) continue;                 // Folgebyte: weiter zurück
                var need = b >= 0xF0 ? 4 : b >= 0xE0 ? 3 : b >= 0xC0 ? 2 : 1;
                if (need > back) end -= back;                      // unvollständige Folge am Ende abschneiden
                break;
            }
            return Utf8.IsValid(head[..end]);
        }
    }
}
