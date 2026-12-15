using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Aitri
{
    /// <summary>Welche Prüfsumme: SHA-256 (Vorgabe), MD5 oder SHA-1.</summary>
    public enum HashKind { Sha256, Md5, Sha1 }

    /// <summary>Was Enter auf einer Prüfsummendatei tut (Rückfrage): prüfen (Vorgabe) oder mit dem Standardprogramm öffnen.</summary>
    public enum ChecksumOpen { Verify, Open }

    /// <summary>Eine Zeile einer Prüfsummendatei: Hex klein geschrieben, Pfad mit "/", <paramref name="Binary"/> = Binärmodus (<c>*</c> vor dem Namen).</summary>
    public sealed record ChecksumLine(string Hex, string Path, bool Binary);

    /// <summary>
    /// Das Format der Prüfsummendateien (Konzept 5.3), kompatibel zu <c>sha256sum</c>/<c>md5sum</c>/<c>sha1sum</c>: je Zeile <c>hex␣␣Pfad</c> (Textmodus)
    /// bzw. <c>hex␣*Pfad</c> (Binärmodus), Pfade mit "/". Geschrieben wird UTF-8 ohne BOM mit LF, gelesen wird, was andere Werkzeuge erzeugen
    /// (UTF-8 mit und ohne BOM, UTF-16 mit BOM, CRLF, Leerzeilen, #-Kommentare, "\" als Trenner, Großbuchstaben-Hex). Reine Zeichenketten und
    /// Ströme – kein Dateisystem.
    /// </summary>
    public static class ChecksumFormat
    {
        const int BufferSize = 1024 * 1024;

        static readonly (HashKind Kind, string Ext, int HexLength)[] Kinds =
        [
            (HashKind.Sha256, @".sha256", 64),
            (HashKind.Md5, @".md5", 32),
            (HashKind.Sha1, @".sha1", 40),
        ];

        /// <summary>Die Endung der Prüfsummendatei: ".sha256", ".md5", ".sha1".</summary>
        public static string Extension(HashKind k) => Kinds[(int)k].Ext;

        /// <summary>Die Länge des Hex-Texts der Art (64, 32, 40 Zeichen).</summary>
        public static int HexLength(HashKind k) => Kinds[(int)k].HexLength;

        /// <summary>Hat die Datei die Endung einer Prüfsummendatei (.sha256, .md5, .sha1; Groß-/Kleinschreibung egal)?</summary>
        public static bool IsChecksumFile(string name)
        {
            foreach (var k in Kinds)
                if (name.Length > k.Ext.Length && name.EndsWith(k.Ext, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>Die Art einer Prüfsummendatei: ihre Endung, sonst die Länge des ersten Hex-Texts (64/32/40); null, wenn beides nichts sagt.</summary>
        public static HashKind? KindOf(string fileName, string? firstHex)
        {
            foreach (var k in Kinds)
                if (fileName.Length > k.Ext.Length && fileName.EndsWith(k.Ext, StringComparison.OrdinalIgnoreCase)) return k.Kind;
            if (firstHex != null)
                foreach (var k in Kinds)
                    if (firstHex.Length == k.HexLength) return k.Kind;
            return null;
        }

        /// <summary>
        /// Name der gemeinsamen Datei im Ordner <paramref name="baseDir"/>: sein Name + Endung der Art; bei einer Laufwerkswurzel der Buchstabe
        /// ("D:\" → "D.sha256"), bei einer Freigabe ihr Name.
        /// </summary>
        public static string CommonFileName(string baseDir, HashKind k)
        {
            string name = FsPath.Name(baseDir);
            if (FsPath.Parent(baseDir) == null)
            {
                string root = name.TrimEnd(FsPath.Separator, '/');
                int share = root.LastIndexOfAny([FsPath.Separator, '/']);
                name = share >= 0 ? root.Substring(share + 1) : root.Replace(":", "");
            }
            return (name.Length > 0 ? name : L.T("Prüfsummen")) + Extension(k);
        }

        /// <summary>Eine Zeile (ohne Zeilenende): Hex klein, zwei Leerzeichen, Pfad mit "/" als Trenner.</summary>
        public static string Line(string hex, string relPath) => hex.ToLowerInvariant() + "  " + relPath.Replace('\\', '/');

        /// <summary>
        /// Liest den Text einer Prüfsummendatei. Leere Zeilen und Zeilen mit "#" am Anfang (nach Leerraum) werden übergangen; alles andere
        /// muss <c>hex␣␣Pfad</c> bzw. <c>hex␣*Pfad</c> sein (Hex mit 32, 40 oder 64 Zeichen, auch einfaches Leerzeichen davor ist erlaubt). Was
        /// sich nicht lesen lässt, nennt <paramref name="badLines"/> (Zeilennummern ab 1). Pfade: "\" wird zu "/", ein führendes "./" fällt weg;
        /// sonst bleibt der Pfad, wie er dasteht (die Prüfung, wohin er führt, ist Sache des Prüfens).
        /// </summary>
        public static IReadOnlyList<ChecksumLine> Parse(string text, out IReadOnlyList<int> badLines) => Parse(text, out badLines, out _);

        /// <summary>Höchstlänge einer Zeile; längere zählen als unlesbar, ohne kopiert zu werden.</summary>
        public const int MaxLineLength = 32 * 1024;

        /// <summary>So viele unlesbare Zeilen nennt <paramref name="badLines"/> einzeln; <paramref name="badTotal"/> zählt alle.</summary>
        public const int MaxReportedBadLines = 100;

        /// <summary>Wie <see cref="Parse(string, out IReadOnlyList{int})"/>; <paramref name="badLines"/> hat höchstens <see cref="MaxReportedBadLines"/> Nummern, <paramref name="badTotal"/> ist die genaue Zahl.</summary>
        public static IReadOnlyList<ChecksumLine> Parse(string text, out IReadOnlyList<int> badLines, out int badTotal)
        {
            badTotal = 0;
            var lines = new List<ChecksumLine>();
            var bad = new List<int>();
            if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
            int number = 0, pos = 0;
            while (pos < text.Length)
            {
                int end = pos;
                while (end < text.Length && text[end] != '\n' && text[end] != '\r') end++;
                int start = pos, length = end - pos;
                pos = end;
                if (pos < text.Length)
                {
                    if (text[pos] == '\r' && pos + 1 < text.Length && text[pos + 1] == '\n') pos++;
                    pos++;
                }
                number++;
                if (length > MaxLineLength)
                {
                    NoteBad(bad, ref badTotal, number);
                    continue;
                }
                string t = text.Substring(start, length).TrimStart();
                if (t.Length == 0 || t[0] == '#') continue;
                if (TryParseLine(t, out ChecksumLine? parsed)) lines.Add(parsed);
                else NoteBad(bad, ref badTotal, number);
            }
            badLines = bad;
            return lines;
        }

        static void NoteBad(List<int> bad, ref int total, int number)
        {
            total++;
            if (bad.Count < MaxReportedBadLines) bad.Add(number);
        }

        static bool TryParseLine(string line, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ChecksumLine? parsed)
        {
            parsed = null;
            int hexEnd = 0;
            while (hexEnd < line.Length && Uri.IsHexDigit(line[hexEnd])) hexEnd++;
            if (hexEnd != 32 && hexEnd != 40 && hexEnd != 64) return false;
            if (hexEnd + 1 >= line.Length || line[hexEnd] != ' ') return false;
            int start = hexEnd + 1;
            bool binary = false;
            if (line[start] == '*')
            {
                binary = true;
                start++;
            }
            else if (line[start] == ' ') start++;
            string path = line.Substring(start).Replace('\\', '/');
            while (path.StartsWith("./", StringComparison.Ordinal)) path = path.Substring(2);
            if (path.Length == 0) return false;
            parsed = new ChecksumLine(line.Substring(0, hexEnd).ToLowerInvariant(), path, binary);
            return true;
        }

        /// <summary>
        /// Der Text einer Prüfsummendatei aus ihren Bytes: Kodierung über <see cref="EncodingDetector"/> (BOM, gültiges UTF-8, UTF-16 ohne BOM,
        /// sonst Windows-1252); das BOM gehört nicht zum Text. Erkannt wird über die ganze Datei (sie ist ohnehin im Speicher und klein): eine
        /// lange Liste, die vorn reines ASCII ist und erst weiter hinten Umlaute in Windows-1252 hat, ist kein UTF-8.
        /// </summary>
        public static string Decode(byte[] bytes)
        {
            ArgumentNullException.ThrowIfNull(bytes);
            Encoding enc = EncodingDetector.Detect(bytes);
            byte[] preamble = enc.GetPreamble();
            int skip = preamble.Length > 0 && bytes.AsSpan().StartsWith(preamble) ? preamble.Length : 0;
            return enc.GetString(bytes, skip, bytes.Length - skip);
        }

        /// <summary>
        /// Die Prüfsumme des Stroms als Hex-Text in Kleinbuchstaben, gelesen in Stücken von 1 MB (nie ganz im Speicher). <paramref name="bytesDone"/>
        /// bekommt nach jedem Stück dessen Länge (nicht die Summe). Abbruch über <paramref name="ct"/> zwischen den Stücken
        /// (<see cref="OperationCanceledException"/>).
        /// </summary>
        public static string Hash(Stream s, HashKind k, Action<long>? bytesDone, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(s);
            HashAlgorithmName name = k switch
            {
                HashKind.Md5 => HashAlgorithmName.MD5,
                HashKind.Sha1 => HashAlgorithmName.SHA1,
                _ => HashAlgorithmName.SHA256,
            };
            using IncrementalHash h = IncrementalHash.CreateHash(name);
            byte[] buffer = new byte[BufferSize];
            int n;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if ((n = s.Read(buffer, 0, buffer.Length)) <= 0) break;
                h.AppendData(buffer, 0, n);
                bytesDone?.Invoke(n);
            }
            return Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant();
        }
    }
}
