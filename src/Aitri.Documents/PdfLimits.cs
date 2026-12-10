using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Outline.Destinations;
using UglyToad.PdfPig.Tokens;

namespace Aitri
{
    /// <summary>Eine präparierte Datei würde beim Lesen mehr Speicher oder Zeit brauchen als erlaubt.</summary>
    sealed class DocumentLimitException() : Exception(@"document limit exceeded");

    /// <summary>
    /// Obergrenzen beim Dekodieren der Datenströme einer PDF (PdfPig): Inhalt einer Seite (Seiteninhalt, Formulare, Schriftzeichen-Prozeduren,
    /// ToUnicode) höchstens <see cref="ContentBytesPerPage"/> Byte und <see cref="LettersPerPage"/> Zeichen in Zeichenketten; alles andere
    /// (Schriften, Objektströme, Bilder, Farbprofile) zusammen höchstens <see cref="OtherBytes"/>. Flate, LZW und RunLength werden vor dem
    /// eigentlichen Dekodieren gezählt, ohne die Daten zu behalten – eine „Bombe“ belegt also nie mehr Speicher als die Grenze.
    /// </summary>
    sealed class PdfBudget
    {
        public const long ContentBytesPerPage = 2L << 20;
        public const long LettersPerPage = 200_000;
        public const long OtherBytes = 64L << 20;

        long _content = ContentBytesPerPage, _letters = LettersPerPage, _other = OtherBytes;

        /// <summary>Wurde eine Grenze überschritten? (Auch wenn PdfPig die Ausnahme selbst abfängt.)</summary>
        public bool Exceeded { get; private set; }

        /// <summary>Vor jeder Seite: neues Budget für ihren Inhalt.</summary>
        public void StartPage()
        {
            _content = ContentBytesPerPage;
            _letters = LettersPerPage;
        }

        public long Remaining(bool content) => content ? _content : _other;

        public void Take(bool content, long bytes)
        {
            if (content) _content -= bytes; else _other -= bytes;
            if (_content < 0 || _other < 0) Fail();
        }

        public void TakeLetters(long letters)
        {
            _letters -= letters;
            if (_letters < 0) Fail();
        }

        public void Fail()
        {
            Exceeded = true;
            throw new DocumentLimitException();
        }
    }

    /// <summary>Ergebnis von <see cref="PageCheckFactory"/>: nur die Prüfung zählt.</summary>
    sealed class PageCheck;

    /// <summary>
    /// Prüft eine Seite, bevor PdfPig ihren Inhalt verarbeitet: Inhaltsströme und Formulare ohne Filter (PdfPig ruft für sie keinen Filter
    /// auf, sie gehen also an <see cref="LimitedFilter"/> vorbei) werden mit ihrer Größe und ihren Zeichenketten auf das Budget der Seite
    /// angerechnet. Formulare werden in den Ressourcen der Seite, der übergeordneten Knoten und der Formulare selbst gesucht.
    /// </summary>
    sealed class PageCheckFactory(Structure structure, PdfBudget budget) : IPageFactory<PageCheck>
    {
        const int MaxDepth = 16;

        public PageCheck Create(int number, DictionaryToken dictionary, PageTreeMembers pageTreeMembers, NamedDestinations namedDestinations)
        {
            var seen = new HashSet<IndirectReference>();
            if (dictionary.TryGet(NameToken.Contents, out IToken? contents)) Visit(contents, seen, 0);
            if (dictionary.TryGet(NameToken.Resources, out IToken? resources)) VisitResources(resources, seen, 0);
            foreach (DictionaryToken parent in pageTreeMembers.ParentResources) VisitResources(parent, seen, 0);
            return new PageCheck();
        }

        IToken? Resolve(IToken? token, HashSet<IndirectReference> seen)
        {
            for (int i = 0; i < MaxDepth && token is IndirectReferenceToken r; i++)
            {
                if (!seen.Add(r.Data)) return null;
                try { token = structure.GetObject(r.Data)?.Data; }
                catch (Exception e) when (e is not DocumentLimitException) { return null; }   // fehlendes Objekt: PdfPig entscheidet beim Lesen
            }
            return token is IndirectReferenceToken ? null : token;
        }

        void Visit(IToken token, HashSet<IndirectReference> seen, int depth)
        {
            if (depth > MaxDepth) return;
            switch (Resolve(token, seen))
            {
                case ArrayToken a:
                    foreach (IToken t in a.Data) Visit(t, seen, depth + 1);
                    break;
                case StreamToken s:
                    DictionaryToken d = s.StreamDictionary;
                    if (!d.ContainsKey(NameToken.Filter) && !d.ContainsKey(NameToken.F))
                    {
                        budget.Take(true, s.Data.Length);
                        budget.TakeLetters(LimitedFilter.CountStringBytes(s.Data.Span));
                    }
                    if (d.TryGet(NameToken.Resources, out IToken? resources)) VisitResources(resources, seen, depth + 1);
                    break;
            }
        }

        void VisitResources(IToken resources, HashSet<IndirectReference> seen, int depth)
        {
            if (depth > MaxDepth || Resolve(resources, seen) is not DictionaryToken r) return;
            if (!r.TryGet(NameToken.Xobject, out IToken? x) || Resolve(x, seen) is not DictionaryToken xobjects) return;
            foreach (IToken t in xobjects.Data.Values)
            {
                // jedes Formular einmal je Seite (Resolve merkt sich die Verweise)
                if (Resolve(t, seen) is StreamToken s && s.StreamDictionary.TryGet(NameToken.Subtype, out NameToken subtype) && subtype.Data == @"Form")
                    Visit(s, seen, depth + 1);
            }
        }
    }

    /// <summary>Die Filter von PdfPig, jeder hinter <see cref="LimitedFilter"/>.</summary>
    sealed class LimitedFilterProvider(PdfBudget budget) : IFilterProvider
    {
        readonly IFilterProvider _inner = DefaultFilterProvider.Instance;

        public IReadOnlyList<IFilter> GetFilters(DictionaryToken dictionary) => Wrap(_inner.GetFilters(dictionary));
        public IReadOnlyList<IFilter> GetNamedFilters(IReadOnlyList<NameToken> names) => Wrap(_inner.GetNamedFilters(names));
        public IReadOnlyList<IFilter> GetAllFilters() => Wrap(_inner.GetAllFilters());

        IReadOnlyList<IFilter> Wrap(IReadOnlyList<IFilter> filters)
        {
            var list = new IFilter[filters.Count];
            for (int i = 0; i < list.Length; i++) list[i] = filters[i] is LimitedFilter ? filters[i] : new LimitedFilter(filters[i], budget);
            return list;
        }
    }

    sealed class LimitedFilter(IFilter inner, PdfBudget budget) : IFilter
    {
        public bool IsSupported => inner.IsSupported;

        public Memory<byte> Decode(Memory<byte> input, DictionaryToken streamDictionary, IFilterProvider filterProvider, int filterIndex)
        {
            bool content = IsContent(streamDictionary);
            long allowed = budget.Remaining(content);
            // erst zählen (ohne die Daten zu behalten), dann dekodieren
            long counted = inner switch
            {
                FlateFilter => CountFlate(input.Span, allowed),
                LzwFilter => CountLzw(input.Span, EarlyChange(streamDictionary, filterIndex), allowed),
                RunLengthFilter => CountRunLength(input.Span, allowed),
                _ => 0,
            };
            if (counted > allowed) budget.Fail();
            Memory<byte> output = inner.Decode(input, streamDictionary, filterProvider, filterIndex);
            budget.Take(content, output.Length);
            // Zeichen in Zeichenketten: obere Schranke für die Zeichen, die PdfPig für diesen Strom anlegt
            if (content && filterIndex == LastFilter(streamDictionary)) budget.TakeLetters(CountStringBytes(output.Span));
            return output;
        }

        /// <summary>
        /// Inhalt einer Seite: Datenströme ohne /Type und /Subtype (Seiteninhalt, Schriftzeichen-Prozeduren, ToUnicode) und Formulare –
        /// nicht Schriften (/Length1–3), Farbprofile (/N), Funktionen und Bilder.
        /// </summary>
        static bool IsContent(DictionaryToken d)
        {
            if (d.TryGet(NameToken.Subtype, out NameToken subtype)) return subtype.Data == @"Form";
            return !d.ContainsKey(NameToken.Type) && !d.ContainsKey(NameToken.Length1) && !d.ContainsKey(NameToken.Length2)
                && !d.Data.ContainsKey(@"Length3") && !d.ContainsKey(NameToken.N) && !d.ContainsKey(NameToken.FunctionType);
        }

        static int LastFilter(DictionaryToken d)
        {
            if (!d.TryGet(NameToken.Filter, out IToken? f) && !d.TryGet(NameToken.F, out f)) return 0;
            return f is ArrayToken a ? a.Length - 1 : 0;
        }

        static int EarlyChange(DictionaryToken d, int filterIndex)
        {
            if (!d.TryGet(NameToken.DecodeParms, out IToken? p) && !d.TryGet(NameToken.Dp, out p)) return 1;
            if (p is ArrayToken a) p = filterIndex < a.Length ? a[filterIndex] : null;
            return p is DictionaryToken pd && pd.TryGet(NameToken.EarlyChange, out NumericToken n) ? n.Int : 1;
        }

        /// <summary>Wie PdfPig: zwei Byte Kopf überspringen, dann Deflate; zählt bis höchstens <paramref name="limit"/> + 1.</summary>
        internal static long CountFlate(ReadOnlySpan<byte> input, long limit)
        {
            if (input.Length <= 2) return 0;
            long total = 0;
            byte[] copy = input[2..].ToArray();
            try
            {
                using var deflate = new DeflateStream(new MemoryStream(copy, false), CompressionMode.Decompress);
                var buffer = new byte[81920];
                int n;
                while (total <= limit && (n = deflate.Read(buffer, 0, buffer.Length)) > 0) total += n;
            }
            catch (InvalidDataException) { }   // PdfPig nimmt dann die Rohdaten (nicht größer als die Datei)
            return total;
        }

        /// <summary>Zählt die Ausgabe von LZW wie PdfPig (Tabelle ohne Obergrenze, Code-Breite 9–12 Bit), aber nur mit den Längen der Einträge.</summary>
        internal static long CountLzw(ReadOnlySpan<byte> input, int earlyChange, long limit)
        {
            int offset = earlyChange == 1 ? 0 : 1;
            var lengths = new List<int>(4096);
            void Reset()
            {
                lengths.Clear();
                for (int i = 0; i < 256; i++) lengths.Add(1);
                lengths.Add(0);
                lengths.Add(0);
            }
            Reset();
            long total = 0, bit = 0, bits = (long)input.Length * 8;
            int codeBits = 9, previous = -1;
            while (total <= limit && bit + codeBits <= bits)
            {
                int next = 0;
                for (int i = 0; i < codeBits; i++, bit++) next = (next << 1) | ((input[(int)(bit >> 3)] >> (7 - (int)(bit & 7))) & 1);
                if (next == 257) break;
                if (next == 256) { Reset(); previous = -1; codeBits = 9; continue; }
                if (next < lengths.Count)
                {
                    if (next < 256 || lengths[next] > 0) total += lengths[next]; else break;
                    if (previous >= 0)
                    {
                        if (lengths[previous] == 0) break;
                        lengths.Add(lengths[previous] + 1);
                    }
                }
                else
                {
                    if (previous < 0 || lengths[previous] == 0) break;   // PdfPig scheitert hier
                    int length = lengths[previous] + 1;
                    total += length;
                    lengths.Add(length);
                }
                previous = next;
                int count = lengths.Count;
                codeBits = count >= 2047 + offset ? 12 : count >= 1023 + offset ? 11 : count >= 511 + offset ? 10 : 9;
            }
            return total;
        }

        internal static long CountRunLength(ReadOnlySpan<byte> input, long limit)
        {
            long total = 0;
            int i = 0;
            while (i < input.Length && total <= limit)
            {
                int b = input[i++];
                if (b == 128) break;
                if (b < 128) { total += b + 1; i += b + 1; }
                else { total += 257 - b; i++; }
            }
            return total;
        }

        /// <summary>
        /// Byte in Zeichenketten eines Inhaltsstroms – jedes Zeichen braucht mindestens eines (hexadezimal zwei Ziffern). Kommentare und die
        /// Daten eingebetteter Bilder (ID … EI) zählen nicht mit.
        /// </summary>
        internal static long CountStringBytes(ReadOnlySpan<byte> s)
        {
            long letters = 0;
            int i = 0;
            while (i < s.Length)
            {
                byte b = s[i];
                if (b == (byte)'%')
                {
                    while (i < s.Length && s[i] != '\n' && s[i] != '\r') i++;
                }
                else if (b == (byte)'(')
                {
                    int depth = 1;
                    i++;
                    while (i < s.Length && depth > 0)
                    {
                        if (s[i] == '\\') i++;
                        else if (s[i] == '(') depth++;
                        else if (s[i] == ')') depth--;
                        if (depth > 0) letters++;
                        i++;
                    }
                    continue;
                }
                else if (b == (byte)'<' && i + 1 < s.Length && s[i + 1] == '<') i++;
                else if (b == (byte)'<')
                {
                    int digits = 0;
                    i++;
                    while (i < s.Length && s[i] != '>') { if (Uri.IsHexDigit((char)s[i])) digits++; i++; }
                    letters += (digits + 1) / 2;
                }
                else if (b == (byte)'I' && i + 2 < s.Length && s[i + 1] == 'D' && IsSpace(s[i + 2]) && (i == 0 || IsSpace(s[i - 1])))
                {
                    // Bilddaten bis zum nächsten " EI"
                    i += 3;
                    while (i + 2 < s.Length && !(IsSpace(s[i]) && s[i + 1] == 'E' && s[i + 2] == 'I')) i++;
                    i += 3;
                    continue;
                }
                i++;
            }
            return letters;
        }

        static bool IsSpace(byte b) => b is (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t' or (byte)'\f' or 0;
    }
}
