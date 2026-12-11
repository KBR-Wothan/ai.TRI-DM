using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace Aitri
{
    /// <summary>
    /// Unabhängige Durchsicht der Bytes einer PDF (nur im Hilfsprozess), als Sicherung neben dem Objektmodell von PDFsharp: Ein Betrachter
    /// sieht womöglich Objekte, die PDFsharp nicht liest – etwa in Dateien mit klassischer Tabelle und zusätzlichem Querverweisstrom
    /// (<c>/XRefStm</c>, „hybrid“), den PDFsharp nicht auswertet. Gesucht wird jede Objektdefinition (<c>n g obj</c>, auch alte Fassungen
    /// und Objekte ohne Eintrag in der Tabelle) und jedes Objekt in einem Objektstrom (<c>/ObjStm</c>, selbst entpackt); je Objektnummer
    /// werden die <see cref="Sensitive"/> Namen gesammelt (Schlüssel und Werte, <c>#xx</c> aufgelöst; Zeichenketten, Kommentare und
    /// Strominhalte zählen nicht). <see cref="PdfInspector"/> vergleicht sie mit denen, die PDFsharp im selben Objekt sieht: was PDFsharp
    /// nicht sieht, lässt sich nicht prüfen und führt zur Ablehnung.
    /// </summary>
    internal sealed class PdfRawScan
    {
        /// <summary>
        /// Namen, deren Vorkommen das Ergebnis der Prüfung ändern kann: Skripte, Start-Aktionen, automatische Aktionen, eingebettete und
        /// verwandte Dateien, Multimedia- und 3D-Anmerkungen.
        /// </summary>
        public static readonly HashSet<string> Sensitive = new(StringComparer.Ordinal)
        {
            @"/JS", @"/JavaScript", @"/XFA", @"/Launch", @"/OpenAction", @"/AA", @"/EF", @"/EmbeddedFile", @"/RF",
            @"/3D", @"/RichMedia", @"/Movie", @"/Sound", @"/Screen",
        };

        /// <summary>So viele Bytes werden aus Objektströmen höchstens entpackt (alle zusammen); darüber gilt der Rest als nicht prüfbar.</summary>
        public const long MaxObjectStreamBytes = 128L << 20;

        /// <summary>Sensible Namen je Objektnummer, über alle Fassungen des Objekts zusammen (-1: Objekt ohne erkennbare Nummer).</summary>
        public Dictionary<int, HashSet<string>> Objects { get; } = [];

        /// <summary>Steht <c>/Encrypt</c> in einem Trailer oder Querverweisstrom (auch als direktes Wörterbuch)?</summary>
        public bool Encrypted { get; private set; }

        /// <summary>Objektströme, deren Inhalt sich nicht lesen ließ (Filter, Verschlüsselung, Größe): ihr Inhalt ist nicht geprüft.</summary>
        public List<int> UnreadableObjectStreams { get; } = [];

        /// <summary>So viele Stellen „trailer“ werden höchstens gelesen (jeder Nachtrag bringt einen Trailer); mehr: nicht geprüft.</summary>
        public const int MaxTrailers = 10_000;

        /// <summary>So viele Objektdefinitionen werden höchstens gelesen; mehr: nicht geprüft.</summary>
        public const int MaxObjects = 4_000_000;

        /// <summary>Überschrittene Grenzen der Durchsicht (@"trailer", @"obj"): der Rest ist nicht geprüft.</summary>
        public SortedSet<string> Exceeded { get; } = new(StringComparer.Ordinal);

        /// <summary>Nummer für Bereiche, deren Namen nicht gezählt werden (Trailer).</summary>
        const int NoObject = int.MinValue;

        long _inflated;

        /// <summary>
        /// Durchsucht <paramref name="pdf"/> (ab dem Kopf). <paramref name="decryptedObjectStream"/> liefert bei verschlüsselten Dateien den
        /// entschlüsselten, entpackten Inhalt eines Objektstroms mit dieser Nummer (aus PDFsharp), sonst null.
        /// </summary>
        public static PdfRawScan Run(byte[] pdf, Func<int, byte[]?> decryptedObjectStream)
        {
            var scan = new PdfRawScan();
            var streams = new List<(int Num, Tokens Head, int Start, int End)>();
            List<(int Num, int Start)> headers = ObjectHeaders(pdf);
            if (headers.Count > MaxObjects)
            {
                scan.Exceeded.Add(@"obj");
                headers.RemoveRange(MaxObjects, headers.Count - MaxObjects);
            }
            for (int k = 0; k < headers.Count; k++)
            {
                int end = k + 1 < headers.Count ? headers[k + 1].Start : pdf.Length;
                var head = new Tokens();
                (int dataStart, int dataEnd) = scan.ScanRegion(pdf, headers[k].Start, end, headers[k].Num, head);
                if (head.Has(@"/XRef") && head.Has(@"/Encrypt")) scan.Encrypted = true;
                if (dataStart >= 0 && head.Has(@"/ObjStm")) streams.Add((headers[k].Num, head, dataStart, dataEnd));
            }
            // Trailer (klassische Tabelle): nur /Encrypt, auch als direktes Wörterbuch. Ein Bereich reicht bis zum nächsten "trailer",
            // "startxref" oder Objekt (das Wort kann auch in einem Strom stehen) – die Bereiche überlappen nie, jedes Byte wird höchstens
            // einmal gelesen. Mehr als MaxTrailers Stellen: nicht geprüft (Ablehnung). Namen zählen hier nicht für den Vergleich.
            List<int> trailers = Find(pdf, @"trailer"u8).Take(MaxTrailers + 1).ToList();
            if (trailers.Count > MaxTrailers) scan.Exceeded.Add(@"trailer");
            else
            {
                int startxref = -1, header = 0;
                for (int k = 0; k < trailers.Count; k++)
                {
                    int t = trailers[k];
                    // nächstes "startxref" ab t: nur vorwärts gesucht, nie zweimal über dieselben Bytes
                    if (startxref != int.MaxValue && startxref < t)
                    {
                        startxref = IndexOf(pdf, @"startxref"u8, t, pdf.Length);
                        if (startxref < 0) startxref = int.MaxValue;
                    }
                    while (header < headers.Count && headers[header].Start <= t) header++;
                    int end = Math.Min(pdf.Length, Math.Min(startxref, k + 1 < trailers.Count ? trailers[k + 1] : int.MaxValue));
                    if (header < headers.Count) end = Math.Min(end, headers[header].Start);
                    var trailer = new Tokens();
                    if (t + 7 < end) scan.ScanRegion(pdf, t + 7, end, NoObject, trailer, stopAtEndobj: false);
                    if (trailer.Has(@"/Encrypt")) scan.Encrypted = true;
                }
            }
            foreach (var (num, head, start, end) in streams)
            {
                byte[]? content = scan.Encrypted ? decryptedObjectStream(num) : scan.Inflate(pdf.AsSpan(start, end - start), head);
                if (content == null) scan.UnreadableObjectStreams.Add(num);
                else scan.ScanObjectStream(content, head);
            }
            return scan;
        }

        // ---------- Objektdefinitionen ----------

        /// <summary>
        /// Alle Stellen <c>n g obj</c> (Objektnummer und Beginn des Inhalts), in Reihenfolge der Datei; höchstens eine mehr als
        /// <see cref="MaxObjects"/>. Jedes Byte wird höchstens einmal rückwärts gelesen (bis zum vorigen „obj“).
        /// </summary>
        static List<(int Num, int Start)> ObjectHeaders(byte[] pdf)
        {
            var list = new List<(int, int)>();
            foreach (int p in Find(pdf, @"obj"u8))
            {
                if (list.Count > MaxObjects) break;
                if (p + 3 < pdf.Length && !IsDelimiterOrSpace(pdf[p + 3])) continue;
                int i = p - 1;
                if (!SkipSpaceBack(pdf, ref i)) continue;
                if (!SkipDigitsBack(pdf, ref i, out _)) continue;   // Generation
                if (!SkipSpaceBack(pdf, ref i)) continue;
                if (!SkipDigitsBack(pdf, ref i, out int num)) continue;
                if (i >= 0 && !IsDelimiterOrSpace(pdf[i])) continue;
                list.Add((num, p + 3));
            }
            return list;
        }

        static bool SkipSpaceBack(byte[] b, ref int i)
        {
            int start = i;
            while (i >= 0 && IsSpace(b[i])) i--;
            return i < start;
        }

        static bool SkipDigitsBack(byte[] b, ref int i, out int value)
        {
            int end = i;
            while (i >= 0 && b[i] is >= (byte)'0' and <= (byte)'9' && end - i < 10) i--;
            value = 0;
            if (i == end) return false;
            return int.TryParse(Encoding.ASCII.GetString(b, i + 1, end - i), NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }

        /// <summary>
        /// Liest Zeichen von <paramref name="start"/> bis <paramref name="end"/> (bzw. bis <c>endobj</c>): sensible Namen zählen für
        /// <paramref name="num"/>, die ersten Zeichen des Objekts landen in <paramref name="head"/>. Ein Strom wird übersprungen (bis zum
        /// ersten <c>endstream</c>); zurück kommt die Lage seines Inhalts (-1, wenn es keinen gibt).
        /// </summary>
        (int, int) ScanRegion(ReadOnlySpan<byte> b, int start, int end, int num, Tokens head, bool stopAtEndobj = true)
        {
            int i = start;
            (int, int) stream = (-1, -1);
            while (i < end)
            {
                byte c = b[i];
                if (IsSpace(c)) { i++; continue; }
                switch (c)
                {
                    case (byte)'%':
                        while (i < end && b[i] != '\r' && b[i] != '\n') i++;
                        continue;
                    case (byte)'(':
                        i = SkipLiteral(b, i, end);
                        continue;
                    case (byte)'<':
                        if (i + 1 < end && b[i + 1] == '<') { head.Add(@"<<"); i += 2; }
                        else { i++; while (i < end && b[i] != '>') i++; i++; }
                        continue;
                    case (byte)'>':
                        if (i + 1 < end && b[i + 1] == '>') { head.Add(@">>"); i += 2; } else i++;
                        continue;
                    case (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)')':
                        head.Add(((char)c).ToString());
                        i++;
                        continue;
                    case (byte)'/':
                        {
                            int j = i + 1;
                            while (j < end && !IsDelimiterOrSpace(b[j])) j++;
                            string name = DecodeName(b[(i + 1)..j]);
                            head.Add(name);
                            if (num != NoObject && Sensitive.Contains(name)) Add(num, name);
                            i = j;
                            continue;
                        }
                }
                int k = i;
                while (k < end && !IsDelimiterOrSpace(b[k])) k++;
                ReadOnlySpan<byte> word = b[i..k];
                i = k;
                if (word.SequenceEqual(@"stream"u8))
                {
                    // Inhalt beginnt nach dem Zeilenende; er endet spätestens beim ersten "endstream"
                    if (i < end && b[i] == '\r') i++;
                    if (i < end && b[i] == '\n') i++;
                    int stop = IndexOf(b, @"endstream"u8, i, end);
                    int dataEnd = stop < 0 ? end : stop;
                    stream = (i, dataEnd);
                    i = stop < 0 ? end : stop + 9;
                    continue;
                }
                if (stopAtEndobj && word.SequenceEqual(@"endobj"u8)) break;
                head.Add(Encoding.ASCII.GetString(word));
            }
            return stream;
        }

        static int SkipLiteral(ReadOnlySpan<byte> b, int i, int end)
        {
            int depth = 0;
            for (; i < end; i++)
            {
                byte c = b[i];
                if (c == '\\') { i++; continue; }
                if (c == '(') depth++;
                else if (c == ')' && --depth == 0) return i + 1;
            }
            return end;
        }

        /// <summary>Name mit Schrägstrich, <c>#xx</c> aufgelöst (wie PDFsharp und die Betrachter).</summary>
        static string DecodeName(ReadOnlySpan<byte> raw)
        {
            var sb = new StringBuilder(raw.Length + 1).Append('/');
            for (int i = 0; i < raw.Length; i++)
            {
                if (raw[i] == '#' && i + 2 < raw.Length && IsHex(raw[i + 1]) && IsHex(raw[i + 2]))
                {
                    sb.Append((char)(Hex(raw[i + 1]) * 16 + Hex(raw[i + 2])));
                    i += 2;
                }
                else sb.Append((char)raw[i]);
            }
            return sb.ToString();
        }

        void Add(int num, string name)
        {
            if (!Objects.TryGetValue(num, out HashSet<string>? set)) Objects[num] = set = new HashSet<string>(StringComparer.Ordinal);
            set.Add(name);
        }

        // ---------- Objektströme ----------

        /// <summary>Entpackt einen Objektstrom ohne Verschlüsselung: ohne Filter oder /FlateDecode ohne Prädiktor, innerhalb der Grenze.</summary>
        byte[]? Inflate(ReadOnlySpan<byte> data, Tokens head)
        {
            List<string> filters = head.ValuesOf(@"/Filter");
            if (head.Truncated || head.Has(@"/Predictor") || filters.Count > 1) return null;   // Wörterbuch zu lang: nicht verlässlich
            if (filters.Count == 0) return Take(data.ToArray());
            if (filters[0] is not (@"/FlateDecode" or @"/Fl")) return null;
            try
            {
                using var z = new ZLibStream(new MemoryStream(data.ToArray(), false), CompressionMode.Decompress);
                var output = new MemoryStream();
                var buffer = new byte[81920];
                int n;
                while ((n = z.Read(buffer)) > 0)
                {
                    if (_inflated + output.Length + n > MaxObjectStreamBytes) return null;
                    output.Write(buffer, 0, n);
                }
                return Take(output.ToArray());
            }
            catch (InvalidDataException) { return null; }
        }

        byte[]? Take(byte[] content)
        {
            if (_inflated + content.Length > MaxObjectStreamBytes) return null;
            _inflated += content.Length;
            return content;
        }

        /// <summary>Die Objekte eines Objektstroms: Kopf aus Paaren „Nummer Lage“, Objekte ab <c>/First</c>.</summary>
        void ScanObjectStream(byte[] content, Tokens head)
        {
            if (!int.TryParse(head.ValueOf(@"/First"), NumberStyles.None, CultureInfo.InvariantCulture, out int first)
                || !int.TryParse(head.ValueOf(@"/N"), NumberStyles.None, CultureInfo.InvariantCulture, out int n)
                || first < 0 || first > content.Length || n < 0)
            {
                ScanRegion(content, 0, content.Length, -1, new Tokens(), stopAtEndobj: false);   // ohne Kopf: Nummern unbekannt
                return;
            }
            var numbers = new List<int>();
            var header = Encoding.ASCII.GetString(content, 0, first).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            for (int k = 0; k + 1 < header.Length && numbers.Count / 2 < n; k += 2)
            {
                if (!int.TryParse(header[k], NumberStyles.None, CultureInfo.InvariantCulture, out int num)
                    || !int.TryParse(header[k + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int off)) break;
                numbers.Add(num);
                numbers.Add(off);
            }
            if (numbers.Count == 0)
            {
                ScanRegion(content, first, content.Length, -1, new Tokens(), stopAtEndobj: false);
                return;
            }
            for (int k = 0; k < numbers.Count; k += 2)
            {
                int start = first + numbers[k + 1];
                int end = k + 2 < numbers.Count ? first + numbers[k + 3] : content.Length;
                if (start < first || start > content.Length || end < start || end > content.Length)
                {
                    // Lagen ungültig: den Rest ohne Zuordnung durchsehen
                    ScanRegion(content, first, content.Length, -1, new Tokens(), stopAtEndobj: false);
                    return;
                }
                ScanRegion(content, start, end, numbers[k], new Tokens(), stopAtEndobj: false);
            }
        }

        // ---------- Hilfen ----------

        /// <summary>Die ersten Zeichen eines Objekts (Namen, Zahlen, Klammern) – genug für das Wörterbuch eines Stroms.</summary>
        sealed class Tokens
        {
            const int Max = 512;
            readonly List<string> _items = [];
            readonly HashSet<string> _all = new(StringComparer.Ordinal);

            /// <summary>Mehr Zeichen, als die Liste fasst: Werte (/Filter, /First …) sind dann nicht verlässlich.</summary>
            public bool Truncated { get; private set; }

            public void Add(string token)
            {
                if (token.StartsWith('/')) _all.Add(token);
                if (_items.Count < Max) _items.Add(token);
                else Truncated = true;
            }

            /// <summary>Kommt der Name (bzw. das Zeichen unter den ersten) im Objekt vor? Namen zählen auch nach der Grenze der Liste.</summary>
            public bool Has(string token) => _all.Contains(token) || _items.Contains(token);

            /// <summary>Das Zeichen nach <paramref name="key"/>, sonst null.</summary>
            public string? ValueOf(string key)
            {
                int i = _items.IndexOf(key);
                return i >= 0 && i + 1 < _items.Count ? _items[i + 1] : null;
            }

            /// <summary>Die Namen nach <paramref name="key"/> (einer oder eine Liste in eckigen Klammern).</summary>
            public List<string> ValuesOf(string key)
            {
                var list = new List<string>();
                int i = _items.IndexOf(key);
                if (i < 0 || i + 1 >= _items.Count) return list;
                if (_items[i + 1] != @"[") { list.Add(_items[i + 1]); return list; }
                for (int k = i + 2; k < _items.Count && _items[k] != @"]"; k++) list.Add(_items[k]);
                return list;
            }
        }

        static IEnumerable<int> Find(byte[] b, ReadOnlySpan<byte> what) => FindAll(b, what.ToArray());

        static IEnumerable<int> FindAll(byte[] b, byte[] what)
        {
            int from = 0;
            while (from < b.Length)
            {
                int i = b.AsSpan(from).IndexOf(what);
                if (i < 0) yield break;
                yield return from + i;
                from += i + what.Length;
            }
        }

        static int IndexOf(ReadOnlySpan<byte> b, ReadOnlySpan<byte> what, int from, int end)
        {
            if (from >= end) return -1;
            int i = b[from..end].IndexOf(what);
            return i < 0 ? -1 : from + i;
        }

        static bool IsSpace(byte c) => c is 0 or 9 or 10 or 12 or 13 or 32;

        static bool IsDelimiterOrSpace(byte c) => IsSpace(c) || c is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'['
            or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';

        static bool IsHex(byte c) => c is >= (byte)'0' and <= (byte)'9' or >= (byte)'a' and <= (byte)'f' or >= (byte)'A' and <= (byte)'F';

        static int Hex(byte c) => c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10;
    }
}
