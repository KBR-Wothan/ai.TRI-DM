using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Outline.Destinations;
using UglyToad.PdfPig.Tokens;

namespace Aitri
{
    /// <summary>Eine präparierte Datei würde beim Lesen mehr Speicher oder Zeit brauchen als erlaubt – die ganze Datei wird abgelehnt.</summary>
    sealed class DocumentLimitException() : Exception(@"document limit exceeded");

    /// <summary>Eine Seite würde zu viel Speicher oder Zeit brauchen – nur diese Seite wird übersprungen.</summary>
    sealed class PageLimitException() : Exception(@"page limit exceeded");

    /// <summary>
    /// Grenzen beim Lesen einer PDF mit PdfPig. Je Seite (<see cref="PageLimitException"/>, nur die Seite fällt weg): Inhalt höchstens
    /// <see cref="ContentBytesPerPage"/> Byte und <see cref="LettersPerPage"/> Byte in Zeichenketten – gezählt mit jedem Aufruf eines
    /// Formulars (<c>Do</c>), auch verschachtelt; jeder Inhaltsstrom dekodiert höchstens <see cref="ContentBytesPerPage"/>, alle
    /// Inhaltsströme, die PdfPig für die Seite dekodiert (auch ToUnicode-Tabellen und Schriftprogramme ohne Längenangaben, so oft PdfPig
    /// sie liest), zusammen höchstens <see cref="AllContentBytesPerPage"/>; die ToUnicode-Tabellen der Schriften der Seite, je Schrift
    /// gezählt, höchstens <see cref="FontMapBytesPerPage"/> (Prüfung vorab, <see cref="PageCheckFactory"/>). Je Datei
    /// (<see cref="DocumentLimitException"/>): alle übrigen Ströme (Schriften, Objektströme, Farbprofile …) zusammen höchstens
    /// <see cref="OtherBytes"/>, der Seitenbaum höchstens <see cref="MaxPageTreeRefs"/> Verweise.
    /// </summary>
    sealed class PdfBudget
    {
        public const long ContentBytesPerPage = 2L << 20;
        public const long AllContentBytesPerPage = 8L << 20;
        public const long FontMapBytesPerPage = 4L << 20;
        public const long LettersPerPage = 200_000;
        public const long OtherBytes = 64L << 20;
        public const int MaxPageTreeRefs = 2 * DocumentReader.MaxPdfPages;

        long _other = OtherBytes;
        long _content = AllContentBytesPerPage;
        bool _inPage;

        public PageTreeGuard PageTree { get; } = new();

        /// <summary>Wurde eine Grenze der ganzen Datei überschritten? (Auch wenn PdfPig die Ausnahme selbst abfängt.)</summary>
        public bool Exceeded { get; private set; }

        /// <summary>Wurde eine Grenze der aktuellen Seite überschritten? (Auch wenn PdfPig die Ausnahme selbst abfängt.)</summary>
        public bool PageExceeded { get; private set; }

        public void StartPage()
        {
            PageExceeded = false;
            _content = AllContentBytesPerPage;
            _inPage = true;
        }

        /// <summary>Nach einer Seite: Inhalt, der außerhalb einer Seite dekodiert wird, hat ein eigenes Budget derselben Größe (Grenze der Datei).</summary>
        public void EndPage()
        {
            _content = AllContentBytesPerPage;
            _inPage = false;
        }

        public long OtherRemaining => _other;

        /// <summary>So viel Inhalt darf für die aktuelle Seite noch dekodiert werden.</summary>
        public long ContentRemaining => Math.Max(0, _content);

        public void TakeOther(long bytes)
        {
            _other -= bytes;
            if (_other < 0) FailDocument();
        }

        public void TakeContent(long bytes)
        {
            _content -= bytes;
            if (_content < 0) FailContent();
        }

        /// <summary>
        /// Zu viel Inhalt: in einer Seite fällt sie weg, außerhalb (beim Öffnen) die ganze Datei. Das Budget ist danach aufgebraucht – fängt
        /// PdfPig die Ausnahme ab und liest weiter (z. B. die nächste Schrift), endet jeder weitere Inhaltsstrom sofort.
        /// </summary>
        public void FailContent()
        {
            _content = -1;
            if (_inPage) FailPage();
            FailDocument();
        }

        public void FailDocument()
        {
            Exceeded = true;
            throw new DocumentLimitException();
        }

        public void FailPage()
        {
            PageExceeded = true;
            throw new PageLimitException();
        }
    }

    /// <summary>
    /// Zählt die Verweise im Seitenbaum, bevor PdfPig ihn anlegt (PdfPig baut ihn beim Öffnen ganz auf, je Verweis einige hundert Byte –
    /// gleich, was /Count behauptet): Verweise in <c>/Kids [ … ]</c> und in Feldern, auf die <c>/Kids n g R</c> zeigt; in der Datei selbst
    /// vorab, in Objektströmen beim Dekodieren (bevor PdfPig ihre Objekte liest). Die Arbeit ist linear in der Größe der Daten: jedes Feld
    /// wird höchstens einmal gezählt, alle Felder zusammen höchstens <see cref="WorkFactor"/>-mal die Daten (mehr nur bei ineinander
    /// verschachtelten oder nicht geschlossenen Feldern, wie sie nur präparierte Dateien haben – dann wird die Datei abgelehnt).
    /// </summary>
    sealed class PageTreeGuard
    {
        /// <summary>So oft dürfen die Felder einer Prüfung die Daten zusammen durchlaufen (dazu 1 MB).</summary>
        const int WorkFactor = 4;

        long _direct;
        readonly HashSet<long> _targets = new();
        readonly Dictionary<long, int> _arrays = new();
        long _work;

        /// <summary>
        /// Die Datei, wie sie ist: unkomprimierte Objekte, dazu Objektströme ohne Filter (PdfPig liest sie, ohne einen Filter aufzurufen;
        /// komprimierte prüft <see cref="LimitedFilter"/> beim Dekodieren).
        /// </summary>
        public void ScanFile(ReadOnlySpan<byte> pdf)
        {
            StartWork(pdf.Length);
            int lastObj = -1;   // Ende des letzten „n g obj“, dessen Datenstrom noch nicht gesucht wurde
            int endstream = -1;   // gemerkte Fundstelle von „endstream“ (int.MaxValue: keine mehr)
            for (int i = 0; i < pdf.Length; i++)
            {
                if (pdf[i] == '/' && Matches(pdf, i + 1, @"Kids")) ScanKids(pdf, i + 5);
                else if (pdf[i] == 'o' && Matches(pdf, i, @"obj") && ObjectNumber(pdf, i) is long n)
                {
                    lastObj = i + 3;
                    int j = SkipSpace(pdf, i + 3);
                    if (j < pdf.Length && pdf[j] == '[') Array(n, Count(pdf, j));
                }
                else if (pdf[i] == 's' && lastObj >= 0 && i > lastObj && Matches(pdf, i, @"stream") && Pdf.IsDelimiterOrSpace(pdf[i - 1]))
                {
                    // nur der erste Datenstrom nach einem Objektanfang: weitere „stream“ darin lasen sonst das Wörterbuch jedes Mal neu
                    ScanRawObjectStream(pdf, lastObj, i, ref endstream);
                    lastObj = -1;
                }
            }
            Check();
        }

        /// <summary>
        /// Datenstrom ab „stream“ bei <paramref name="keyword"/>, Wörterbuch dazwischen: ein Objektstrom ohne Filter wird gelesen. Das Ende
        /// (<paramref name="endstream"/>) wird gemerkt, damit die Suche danach die Datei nicht für jeden Datenstrom neu durchläuft.
        /// </summary>
        void ScanRawObjectStream(ReadOnlySpan<byte> pdf, int dictStart, int keyword, ref int endstream)
        {
            ReadOnlySpan<byte> dict = pdf[dictStart..keyword];
            if (dict.IndexOf(@"/ObjStm"u8) < 0 || dict.IndexOf(@"/Filter"u8) >= 0 || IntAfter(dict, @"/N"u8) is not long n
                || IntAfter(dict, @"/First"u8) is not long first) return;
            int start = keyword + 6;
            if (start < pdf.Length && pdf[start] == '\r') start++;
            if (start < pdf.Length && pdf[start] == '\n') start++;
            if (endstream < start)
            {
                int found = pdf[start..].IndexOf(@"endstream"u8);
                endstream = found < 0 ? int.MaxValue : start + found;
            }
            if (endstream == int.MaxValue) return;
            ScanObjectStream(pdf[start..endstream], n, first, kids: false);   // /Kids zählt schon die Hauptschleife
        }

        static long? IntAfter(ReadOnlySpan<byte> dict, ReadOnlySpan<byte> key)
        {
            for (int at = dict.IndexOf(key); at >= 0;)
            {
                int pos = at + key.Length;
                if (pos < dict.Length && Pdf.IsSpace(dict[pos]) && Pdf.ReadInt(dict, ref pos, out long v)) return v;
                int next = dict[(at + 1)..].IndexOf(key);
                at = next < 0 ? -1 : at + 1 + next;
            }
            return null;
        }

        /// <summary>Ein dekodierter Objektstrom (Wörterbuch mit /N und /First).</summary>
        public void ScanObjectStream(ReadOnlySpan<byte> data, DictionaryToken dict)
        {
            long n = dict.TryGet(NameToken.N, out NumericToken count) ? count.Int : 0;
            long first = dict.TryGet(NameToken.First, out NumericToken f) ? f.Int : 0;
            StartWork(data.Length);
            ScanObjectStream(data, n, first, kids: true);
        }

        /// <summary>
        /// Objektstrom: Kopf aus <paramref name="n"/> Paaren „Nummer Abstand“, Objekte ab <paramref name="first"/>. Mehrere Objekte an
        /// derselben Stelle werden einmal gezählt.
        /// </summary>
        void ScanObjectStream(ReadOnlySpan<byte> data, long n, long first, bool kids)
        {
            for (int i = 0; kids && i < data.Length; i++)
                if (data[i] == '/' && Matches(data, i + 1, @"Kids")) ScanKids(data, i + 5);
            var counted = new Dictionary<int, int>();
            int pos = 0;
            for (long k = 0; k < n && k < 1_000_000; k++)
            {
                if (!Pdf.ReadInt(data, ref pos, out long number) || !Pdf.ReadInt(data, ref pos, out long offset)) break;
                long at = first + offset;
                if (at < 0 || at >= data.Length) continue;
                int j = SkipSpace(data, (int)at);
                if (j >= data.Length || data[j] != '[') continue;
                if (!counted.TryGetValue(j, out int refs)) counted[j] = refs = Count(data, j);
                Array(number, refs);
            }
            Check();
        }

        void StartWork(long length) => _work = WorkFactor * length + (1L << 20);

        /// <summary>Verweise im Feld ab <paramref name="open"/>; die durchlaufenen Byte gehen von der Arbeit ab (zu viel: Datei abgelehnt).</summary>
        int Count(ReadOnlySpan<byte> s, int open)
        {
            int refs = Pdf.CountReferences(s, open, out int end);
            _work -= end - open + 1;
            if (_work < 0) throw new DocumentLimitException();
            return refs;
        }

        void ScanKids(ReadOnlySpan<byte> s, int at)
        {
            int j = SkipSpace(s, at);
            if (j >= s.Length) return;
            if (s[j] == '[') { _direct += Count(s, j); return; }
            // /Kids n g R: das Feld steht in einem eigenen Objekt
            if (Pdf.ReadInt(s, ref j, out long n) && Pdf.ReadInt(s, ref j, out _))
            {
                int r = SkipSpace(s, j);
                if (r < s.Length && s[r] == 'R') _targets.Add(n);
            }
        }

        void Array(long number, int refs)
        {
            if (refs > 0) _arrays[number] = refs;
        }

        void Check()
        {
            long total = _direct;
            foreach (long t in _targets) total += _arrays.GetValueOrDefault(t);
            if (total > PdfBudget.MaxPageTreeRefs) throw new DocumentLimitException();
        }

        static bool Matches(ReadOnlySpan<byte> s, int at, string word)
        {
            if (at + word.Length > s.Length) return false;
            for (int k = 0; k < word.Length; k++) if (s[at + k] != word[k]) return false;
            return at + word.Length == s.Length || Pdf.IsDelimiterOrSpace(s[at + word.Length]);
        }

        /// <summary>Nummer vor „n g obj“, sonst null.</summary>
        static long? ObjectNumber(ReadOnlySpan<byte> s, int objAt)
        {
            int i = objAt - 1;
            if (i < 0 || !Pdf.IsSpace(s[i])) return null;
            while (i >= 0 && Pdf.IsSpace(s[i])) i--;
            int genEnd = i;
            while (i >= 0 && s[i] >= '0' && s[i] <= '9') i--;
            if (i == genEnd || i < 0 || !Pdf.IsSpace(s[i])) return null;
            while (i >= 0 && Pdf.IsSpace(s[i])) i--;
            int numEnd = i;
            while (i >= 0 && s[i] >= '0' && s[i] <= '9') i--;
            if (i == numEnd || numEnd - i > 10) return null;
            long n = 0;
            for (int k = i + 1; k <= numEnd; k++) n = n * 10 + (s[k] - '0');
            return n;
        }

        static int SkipSpace(ReadOnlySpan<byte> s, int i)
        {
            while (i < s.Length && Pdf.IsSpace(s[i])) i++;
            return i;
        }
    }

    /// <summary>Ergebnis von <see cref="PageCheckFactory"/>: nur die Prüfung zählt.</summary>
    sealed class PageCheck;

    /// <summary>
    /// Prüft eine Seite, bevor PdfPig ihren Inhalt verarbeitet: dekodiert (begrenzt) ihre Inhaltsströme und zählt Byte und Zeichenketten,
    /// dazu für jedes <c>/Name Do</c> die des aufgerufenen Formulars – so oft, wie es aufgerufen wird, auch verschachtelt (PdfPig
    /// verarbeitet ein Formular bei jedem Aufruf neu). Dazu die Schriften der Seite und ihrer Formulare (<see cref="CheckFonts"/>). Über dem
    /// Budget der Seite: <see cref="PageLimitException"/>.
    /// </summary>
    sealed class PageCheckFactory(Structure structure, PdfBudget budget) : IPageFactory<PageCheck>
    {
        const int MaxDepth = 16;

        readonly IFilterProvider _filters = DefaultFilterProvider.Instance;

        /// <summary>Schriften einer Seite: schon gezählte Schriftobjekte, entpackte Größe je Strom, Summen.</summary>
        sealed class FontSums
        {
            public readonly HashSet<IndirectReference> Seen = new();
            public readonly Dictionary<IndirectReference, long> Sizes = new();
            public long Maps, Programs;
        }

        public PageCheck Create(int number, DictionaryToken dictionary, PageTreeMembers pageTreeMembers, NamedDestinations namedDestinations)
        {
            var resources = new List<DictionaryToken>();
            if (dictionary.TryGet(NameToken.Resources, out IToken? own) && Resolve(own) is DictionaryToken r) resources.Add(r);
            foreach (DictionaryToken parent in pageTreeMembers.ParentResources) resources.Add(parent);
            var fonts = new FontSums();
            foreach (DictionaryToken res in resources) CheckFonts(res, fonts);
            var content = new MemoryStream();
            if (dictionary.TryGet(NameToken.Contents, out IToken? contents))
            {
                IToken? c = Resolve(contents);
                IEnumerable<IToken> parts = c is ArrayToken a ? a.Data : c is null ? Enumerable.Empty<IToken>() : new[] { c };
                foreach (IToken part in parts)
                {
                    if (Resolve(part) is not StreamToken s) continue;
                    content.Write(Decode(s, PdfBudget.ContentBytesPerPage - content.Length));
                    content.WriteByte((byte)'\n');   // Teile werden wie mit Leerraum dazwischen gelesen
                }
            }
            var forms = new Dictionary<IndirectReference, (long Bytes, long Letters)>();
            Effective(content.GetBuffer().AsSpan(0, (int)content.Length), resources, 0, forms, new HashSet<IndirectReference>(), fonts);
            return new PageCheck();
        }

        /// <summary>
        /// Schriften in <paramref name="resources"/>: PdfPig liest für jedes Schriftobjekt dessen ToUnicode-Tabelle und Schriftprogramm neu
        /// (auch wenn sich viele Schriften dieselben Ströme teilen – 3.000 Schriften mit einer 1,2-MB-Tabelle kosteten 8,8 GB). Gezählt wird
        /// deshalb je Schriftobjekt, jeder Strom wird dafür nur einmal gezählt bzw. dekodiert: ToUnicode zusammen höchstens
        /// <see cref="PdfBudget.FontMapBytesPerPage"/>, Schriftprogramme höchstens <see cref="PdfBudget.OtherBytes"/> – sonst ist die Seite zu
        /// groß, bevor PdfPig eine einzige Schrift lädt.
        /// </summary>
        void CheckFonts(DictionaryToken resources, FontSums sums)
        {
            if (!resources.TryGet(NameToken.Font, out IToken? t) || Resolve(t) is not DictionaryToken fonts) return;
            foreach (IToken entry in fonts.Data.Values)
            {
                if (entry is IndirectReferenceToken ir && !sums.Seen.Add(ir.Data)) continue;   // dasselbe Schriftobjekt lädt PdfPig einmal
                if (Resolve(entry) is not DictionaryToken font) continue;
                sums.Maps += StreamSize(font, NameToken.ToUnicode, sums, PdfBudget.FontMapBytesPerPage - sums.Maps);
                if (sums.Maps > PdfBudget.FontMapBytesPerPage) budget.FailPage();
                DictionaryToken? descriptor = Get(font, NameToken.FontDescriptor) as DictionaryToken;
                // zusammengesetzte Schrift (Type0): das Programm steht bei der Nachfahrin
                if (descriptor == null && Get(font, NameToken.DescendantFonts) is ArrayToken { Length: > 0 } descendants
                    && Resolve(descendants[0]) is DictionaryToken cid)
                    descriptor = Get(cid, NameToken.FontDescriptor) as DictionaryToken;
                if (descriptor == null) continue;
                foreach (NameToken key in new[] { NameToken.FontFile, NameToken.FontFile2, NameToken.FontFile3 })
                    sums.Programs += StreamSize(descriptor, key, sums, PdfBudget.OtherBytes - sums.Programs);
                if (sums.Programs > PdfBudget.OtherBytes) budget.FailPage();
            }
        }

        IToken? Get(DictionaryToken d, NameToken key) => d.TryGet(key, out IToken? t) ? Resolve(t) : null;

        /// <summary>
        /// Entpackte Größe des Stroms unter <paramref name="key"/> (0 ohne Strom), höchstens <paramref name="limit"/> + 1 – Flate wird nur
        /// gezählt. Je Strom einmal (gemerkt; das Restbudget wird nur kleiner, eine gekappte Größe bleibt also „zu groß“).
        /// </summary>
        long StreamSize(DictionaryToken dict, NameToken key, FontSums sums, long limit)
        {
            if (!dict.TryGet(key, out IToken? t)) return 0;
            IndirectReference? reference = t is IndirectReferenceToken ir ? ir.Data : null;
            if (reference is { } known && sums.Sizes.TryGetValue(known, out long size)) return size;
            if (Resolve(t) is not StreamToken s) return 0;
            limit = Math.Max(0, limit);
            size = Math.Min(DecodedSize(s, limit), limit + 1);
            if (reference is { } r) sums.Sizes[r] = size;
            return size;
        }

        /// <summary>Entpackte Größe eines Stroms, höchstens <paramref name="limit"/> + 1; Flate ohne Prädiktor wird nur gezählt.</summary>
        long DecodedSize(StreamToken s, long limit)
        {
            DictionaryToken d = s.StreamDictionary;
            IReadOnlyList<IFilter> filters = Filters(d);
            if (filters.Count == 0) return s.Data.Length;
            if (filters is [FlateFilter] && BoundedDecode.PredictorRow(BoundedDecode.Parameters(d, 0)) == 0) return BoundedDecode.CountFlate(s.Data, limit);
            Memory<byte> data = s.Data;
            for (int i = 0; i < filters.Count; i++)
            {
                if (!filters[i].IsSupported) return 0;   // liest PdfPig auch nicht
                data = BoundedDecode.Decode(filters[i], data, d, _filters, i, limit, out bool over);
                if (over) return limit + 1;
            }
            return data.Length;
        }

        /// <summary>Byte und Zeichenketten des Inhalts samt aller aufgerufenen Formulare; über dem Budget der Seite: Abbruch.</summary>
        (long Bytes, long Letters) Effective(ReadOnlySpan<byte> content, List<DictionaryToken> resources, int depth,
            Dictionary<IndirectReference, (long Bytes, long Letters)> forms, HashSet<IndirectReference> stack, FontSums fonts)
        {
            var calls = new Dictionary<string, long>(StringComparer.Ordinal);
            long bytes = content.Length, letters = Pdf.ScanContent(content, calls);
            Check(bytes, letters);
            foreach ((string name, long count) in calls)
            {
                if (FindForm(resources, name) is not (IndirectReference r, StreamToken form)) continue;
                if (!forms.TryGetValue(r, out (long Bytes, long Letters) f))
                {
                    // ein Formular, das sich selbst aufruft, oder zu tiefe Verschachtelung: PdfPig liefe bis an seine Stapelgrenze
                    if (depth >= MaxDepth || !stack.Add(r)) budget.FailPage();
                    var own = new List<DictionaryToken>();
                    if (form.StreamDictionary.TryGet(NameToken.Resources, out IToken? res) && Resolve(res) is DictionaryToken d)
                    {
                        own.Add(d);
                        CheckFonts(d, fonts);
                    }
                    own.AddRange(resources);   // ohne eigene Ressourcen gelten die der Seite
                    f = Effective(Decode(form, PdfBudget.ContentBytesPerPage), own, depth + 1, forms, stack, fonts);
                    stack.Remove(r);
                    forms[r] = f;
                }
                bytes = Saturate(bytes, count, f.Bytes);
                letters = Saturate(letters, count, f.Letters);
                Check(bytes, letters);
            }
            return (bytes, letters);
        }

        static long Saturate(long sum, long count, long each)
            => each == 0 ? sum : count > (long.MaxValue - sum) / each ? long.MaxValue : sum + count * each;

        void Check(long bytes, long letters)
        {
            if (bytes > PdfBudget.ContentBytesPerPage || letters > PdfBudget.LettersPerPage) budget.FailPage();
        }

        (IndirectReference, StreamToken)? FindForm(List<DictionaryToken> resources, string name)
        {
            foreach (DictionaryToken res in resources)
            {
                if (!res.TryGet(NameToken.Xobject, out IToken? x) || Resolve(x) is not DictionaryToken xobjects) continue;
                if (!xobjects.Data.TryGetValue(name, out IToken? entry)) continue;
                // Datenströme stehen immer in eigenen Objekten
                if (entry is IndirectReferenceToken ir && Resolve(entry) is StreamToken s
                    && s.StreamDictionary.TryGet(NameToken.Subtype, out NameToken subtype) && subtype.Data == @"Form")
                    return (ir.Data, s);
                return null;
            }
            return null;
        }

        IToken? Resolve(IToken? token)
        {
            for (int i = 0; i < MaxDepth && token is IndirectReferenceToken r; i++)
            {
                try { token = structure.GetObject(r.Data)?.Data; }
                catch (Exception e) when (e is not (DocumentLimitException or PageLimitException)) { return null; }   // PdfPig entscheidet beim Lesen
            }
            return token is IndirectReferenceToken ? null : token;
        }

        /// <summary>Filter eines Stroms (auch wenn /Filter auf ein eigenes Objekt verweist).</summary>
        IReadOnlyList<IFilter> Filters(DictionaryToken d)
        {
            if ((d.TryGet(NameToken.Filter, out IToken? f) || d.TryGet(NameToken.F, out f)) && f is IndirectReferenceToken)
            {
                return Resolve(f) switch
                {
                    NameToken n => _filters.GetNamedFilters([n]),
                    ArrayToken a => _filters.GetNamedFilters(a.Data.OfType<NameToken>().ToList()),
                    _ => [],
                };
            }
            return _filters.GetFilters(d);
        }

        /// <summary>Dekodiert einen Inhaltsstrom mit seinen Filtern, höchstens <paramref name="limit"/> Byte (sonst: Seite zu groß).</summary>
        byte[] Decode(StreamToken s, long limit)
        {
            DictionaryToken d = s.StreamDictionary;
            IReadOnlyList<IFilter> filters = Filters(d);
            Memory<byte> data = s.Data;
            if (filters.Count == 0 && data.Length > limit) budget.FailPage();
            for (int i = 0; i < filters.Count; i++)
            {
                if (!filters[i].IsSupported) return [];
                data = BoundedDecode.Decode(filters[i], data, d, _filters, i, limit, out bool over);
                if (over) budget.FailPage();
            }
            return data.ToArray();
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

    /// <summary>
    /// Dekodiert begrenzt, während PdfPig liest: ein Inhaltsstrom höchstens <see cref="PdfBudget.ContentBytesPerPage"/>, alle einer Seite
    /// zusammen höchstens <see cref="PdfBudget.AllContentBytesPerPage"/> (sonst ist die Seite zu groß), alle übrigen Ströme der Datei
    /// zusammen höchstens <see cref="PdfBudget.OtherBytes"/>. Objektströme gehen durch die Prüfung des Seitenbaums.
    /// </summary>
    sealed class LimitedFilter(IFilter inner, PdfBudget budget) : IFilter
    {
        public bool IsSupported => inner.IsSupported;

        public Memory<byte> Decode(Memory<byte> input, DictionaryToken streamDictionary, IFilterProvider filterProvider, int filterIndex)
        {
            bool content = IsContent(streamDictionary);
            // Datei oder Seite schon über der Grenze (PdfPig fängt die Ausnahme z. B. beim Laden einer Schrift ab und liest die nächste):
            // nicht erst dekodieren
            if (budget.Exceeded) budget.FailDocument();
            if (content && budget.ContentRemaining == 0) budget.FailContent();
            Memory<byte> output = BoundedDecode.Decode(inner, input, streamDictionary, filterProvider, filterIndex,
                content ? Math.Min(PdfBudget.ContentBytesPerPage, budget.ContentRemaining) : budget.OtherRemaining, out bool over);
            if (over)
            {
                if (content) budget.FailContent();
                budget.FailDocument();
            }
            if (content) budget.TakeContent(output.Length);
            else budget.TakeOther(output.Length);
            if (streamDictionary.TryGet(NameToken.Type, out NameToken type) && type.Data == @"ObjStm" && filterIndex == LastFilter(streamDictionary))
                budget.PageTree.ScanObjectStream(output.Span, streamDictionary);
            return output;
        }

        /// <summary>
        /// Inhalt einer Seite: Datenströme ohne /Type und /Subtype (Seiteninhalt, Schriftzeichen-Prozeduren, ToUnicode) und Formulare –
        /// nicht Schriften (/Length1–3), Farbprofile (/N), Funktionen, Bilder und Objektströme.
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
    }

    /// <summary>
    /// Dekodieren mit Obergrenze: Flate und RunLength werden vorher gezählt (ohne die Daten zu behalten), LZW dekodiert ein eigener Decoder
    /// mit fester Tabelle (<see cref="Lzw"/>; PdfPigs Tabelle wächst ohne Grenze). Übrige Filter: das Ergebnis wird geprüft.
    /// </summary>
    static class BoundedDecode
    {
        /// <summary>Zeilen eines Prädiktors bis zu dieser Länge sind immer erlaubt (längere nur, wenn es so viele Daten gibt).</summary>
        public const int SmallRow = 1 << 16;

        public static Memory<byte> Decode(IFilter filter, Memory<byte> input, DictionaryToken dict, IFilterProvider provider, int index, long limit,
            out bool over)
        {
            over = false;
            switch (filter)
            {
                // PdfPigs Prädiktor legt eine ganze Zeile an, wie lang /Columns sie auch macht – länger als alle Daten ist sie nur in
                // präparierten Dateien (240 MB für 40 Byte): der Strom gilt dann als zu groß
                case FlateFilter when CountFlate(input, limit) is var size && (size > limit || PredictorRow(Parameters(dict, index)) > Math.Max(size, SmallRow)):
                case RunLengthFilter when CountRunLength(input.Span, limit) > limit:
                    over = true;
                    return Memory<byte>.Empty;
                case LzwFilter:
                {
                    byte[]? decoded = Lzw.Decode(input.Span, Parameters(dict, index), limit);
                    over = decoded == null;
                    return decoded ?? Memory<byte>.Empty;
                }
            }
            Memory<byte> output = filter.Decode(input, dict, provider, index);
            over = output.Length > limit;
            return output;
        }

        internal static DictionaryToken? Parameters(DictionaryToken d, int index)
        {
            if (!d.TryGet(NameToken.DecodeParms, out IToken? p) && !d.TryGet(NameToken.Dp, out p)) return null;
            if (p is ArrayToken a) p = index < a.Length ? a[index] : null;
            return p as DictionaryToken;
        }

        /// <summary>Länge einer Zeile des Prädiktors in Byte (/Columns × /Colors × /BitsPerComponent / 8); 0 ohne Prädiktor.</summary>
        internal static double PredictorRow(DictionaryToken? parms)
        {
            if (Lzw.Int(parms, NameToken.Predictor, 1) <= 1) return 0;
            return (double)Lzw.Int(parms, NameToken.Columns, 1) * Lzw.Int(parms, NameToken.Colors, 1) * Lzw.Int(parms, NameToken.BitsPerComponent, 8) / 8;
        }

        /// <summary>Wie PdfPig: zwei Byte Kopf überspringen, dann Deflate; zählt bis höchstens <paramref name="limit"/> + 1.</summary>
        internal static long CountFlate(ReadOnlyMemory<byte> input, long limit)
        {
            if (input.Length <= 2) return 0;
            long total = 0;
            try
            {
                // ohne Kopie der Eingabe (auch Zählen nach einer Grenze kostet so nichts)
                Stream source = MemoryMarshal.TryGetArray(input[2..], out ArraySegment<byte> a)
                    ? new MemoryStream(a.Array!, a.Offset, a.Count, false) : new MemoryStream(input[2..].ToArray(), false);
                using var deflate = new DeflateStream(source, CompressionMode.Decompress);
                var buffer = new byte[81920];
                int n;
                while (total <= limit && (n = deflate.Read(buffer, 0, buffer.Length)) > 0) total += n;
            }
            catch (InvalidDataException) { }   // PdfPig nimmt dann die Rohdaten (nicht größer als die Datei)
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
    }

    /// <summary>
    /// LZW wie in PDF (9–12 Bit, Code 256 Neubeginn, 257 Ende, EarlyChange) mit fester Tabelle von 4096 Einträgen – für gültige Daten
    /// dieselbe Ausgabe wie PdfPig (dessen Tabelle wächst weiter, aber Einträge über 4095 sind mit 12 Bit nicht erreichbar), aber mit festem
    /// Speicher. Prädiktoren: PNG (10–15) und TIFF 2 bei 8 Bit.
    /// </summary>
    static class Lzw
    {
        /// <summary>Null, wenn die Ausgabe größer würde als <paramref name="limit"/>.</summary>
        public static byte[]? Decode(ReadOnlySpan<byte> input, DictionaryToken? parms, long limit)
        {
            int offset = Int(parms, NameToken.EarlyChange, 1) == 1 ? 0 : 1;
            var prefix = new short[4096];
            var suffix = new byte[4096];
            var length = new int[4096];
            var first = new byte[4096];
            for (int i = 0; i < 256; i++) { suffix[i] = (byte)i; first[i] = (byte)i; length[i] = 1; prefix[i] = -1; }
            var output = new MemoryStream();
            var stack = new byte[4096];
            int count = 258, codeBits = 9, previous = -1;
            long bit = 0, bits = (long)input.Length * 8;
            while (bit + codeBits <= bits)
            {
                int code = 0;
                for (int i = 0; i < codeBits; i++, bit++) code = (code << 1) | ((input[(int)(bit >> 3)] >> (7 - (int)(bit & 7))) & 1);
                if (code == 257) break;
                if (code == 256) { count = 258; codeBits = 9; previous = -1; continue; }
                bool known = code < count;
                if (!known && previous < 0) break;   // PdfPig scheitert hier
                int start = known ? code : previous;
                int n = length[start];
                if (output.Length + n + (known ? 0 : 1) > limit) return null;
                for (int k = n - 1, c = start; k >= 0; k--, c = prefix[c]) stack[k] = suffix[c];
                output.Write(stack, 0, n);
                if (!known) output.WriteByte(first[previous]);   // KwKwK: der Eintrag entsteht gerade
                if (previous >= 0 && count < 4096)
                {
                    prefix[count] = (short)previous;
                    suffix[count] = known ? first[code] : first[previous];
                    first[count] = first[previous];
                    length[count] = length[previous] + 1;
                    count++;
                }
                previous = known ? code : count - 1;
                codeBits = count >= 2047 + offset ? 12 : count >= 1023 + offset ? 11 : count >= 511 + offset ? 10 : 9;
            }
            return Predict(output.ToArray(), parms);
        }

        internal static int Int(DictionaryToken? d, NameToken key, int fallback)
            => d != null && d.TryGet(key, out NumericToken n) ? n.Int : fallback;

        /// <summary>
        /// Prädiktor nach dem Dekodieren. Eine Zeile wird höchstens so lang angelegt, wie es Daten gibt: ist sie laut /Columns länger, gibt es
        /// nur eine (unvollständige) Zeile, und das Ergebnis ist dasselbe (sonst legte ein riesiges /Columns riesige Puffer an).
        /// </summary>
        static byte[] Predict(byte[] data, DictionaryToken? parms)
        {
            int predictor = Int(parms, NameToken.Predictor, 1);
            if (predictor <= 1) return data;
            int colors = Math.Clamp(Int(parms, NameToken.Colors, 1), 1, 32), bpc = Math.Clamp(Int(parms, NameToken.BitsPerComponent, 8), 1, 32);
            long columns = Math.Max(1, Int(parms, NameToken.Columns, 1));
            int bpp = Math.Max(1, (colors * bpc + 7) / 8);
            int row = (int)Math.Min((columns * colors * bpc + 7) / 8, Math.Max(1, data.Length));
            if (predictor == 2)
            {
                if (bpc != 8) throw new NotSupportedException();
                for (int start = 0; start < data.Length; start += row)
                    for (int i = start + bpp; i < Math.Min(start + row, data.Length); i++) data[i] += data[i - bpp];
                return data;
            }
            if (predictor < 10) throw new NotSupportedException();
            var result = new MemoryStream();
            var prior = new byte[row];
            var current = new byte[row];
            for (int at = 0; at < data.Length; at += row + 1)
            {
                int type = data[at];
                int n = Math.Min(row, data.Length - at - 1);
                if (n <= 0) break;
                System.Array.Clear(current);
                System.Array.Copy(data, at + 1, current, 0, n);
                for (int i = 0; i < row; i++)
                {
                    int left = i >= bpp ? current[i - bpp] : 0, up = prior[i], upLeft = i >= bpp ? prior[i - bpp] : 0;
                    current[i] = type switch
                    {
                        1 => (byte)(current[i] + left),
                        2 => (byte)(current[i] + up),
                        3 => (byte)(current[i] + (left + up) / 2),
                        4 => (byte)(current[i] + Paeth(left, up, upLeft)),
                        _ => current[i],
                    };
                }
                result.Write(current, 0, n);
                (prior, current) = (current, prior);
            }
            return result.ToArray();
        }

        static int Paeth(int a, int b, int c)
        {
            int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }
    }

    /// <summary>Kleine Lesehilfen für PDF-Syntax.</summary>
    static class Pdf
    {
        public static bool IsSpace(byte b) => b is (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t' or (byte)'\f' or 0;

        public static bool IsDelimiterOrSpace(byte b) => IsSpace(b) || b is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'['
            or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';

        /// <summary>Liest eine nicht negative ganze Zahl nach Leerraum; <paramref name="pos"/> steht danach hinter der Zahl.</summary>
        public static bool ReadInt(ReadOnlySpan<byte> s, ref int pos, out long value)
        {
            value = 0;
            while (pos < s.Length && IsSpace(s[pos])) pos++;
            int start = pos;
            while (pos < s.Length && s[pos] >= '0' && s[pos] <= '9' && pos - start < 12) value = value * 10 + (s[pos++] - '0');
            return pos > start && (pos == s.Length || IsDelimiterOrSpace(s[pos]));
        }

        /// <summary>
        /// Verweise „n g R“ im Feld ab <paramref name="open"/> (auf '[') bis zur passenden ']' (verschachtelte Felder mitgezählt);
        /// <paramref name="end"/> steht danach auf der ']' bzw. am Ende der Daten.
        /// </summary>
        public static int CountReferences(ReadOnlySpan<byte> s, int open, out int end)
        {
            int refs = 0, depth = 0, ints = 0, i = open;
            end = s.Length;
            while (i < s.Length)
            {
                byte b = s[i];
                if (IsSpace(b)) { i++; continue; }
                if (b == '[') { depth++; ints = 0; i++; continue; }
                if (b == ']') { if (--depth == 0) { end = i; break; } ints = 0; i++; continue; }
                if (b == '(') { i = SkipString(s, i); ints = 0; continue; }
                if (b >= '0' && b <= '9')
                {
                    while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
                    ints++;
                    continue;
                }
                if (b == 'R' && ints >= 2 && (i + 1 == s.Length || IsDelimiterOrSpace(s[i + 1]))) refs++;
                ints = 0;
                i++;
                while (i < s.Length && !IsDelimiterOrSpace(s[i])) i++;
            }
            return refs;
        }

        static int SkipString(ReadOnlySpan<byte> s, int open)
        {
            int depth = 0, i = open;
            while (i < s.Length)
            {
                if (s[i] == '\\') { i += 2; continue; }
                if (s[i] == '(') depth++;
                else if (s[i] == ')' && --depth == 0) return i + 1;
                i++;
            }
            return i;
        }

        /// <summary>
        /// Geht einen Inhaltsstrom durch: liefert die Byte in Zeichenketten (jedes Zeichen braucht mindestens eines, hexadezimal zwei Ziffern)
        /// und zählt in <paramref name="calls"/> je Name, wie oft <c>/Name Do</c> vorkommt. Kommentare und Bilddaten (ID … EI) zählen nicht.
        /// </summary>
        public static long ScanContent(ReadOnlySpan<byte> s, Dictionary<string, long> calls)
        {
            long letters = 0;
            string? name = null;   // der Name direkt vor dem nächsten Operator
            int i = 0;
            while (i < s.Length)
            {
                byte b = s[i];
                if (IsSpace(b)) { i++; continue; }
                if (b == '%')
                {
                    while (i < s.Length && s[i] != '\n' && s[i] != '\r') i++;
                    continue;
                }
                if (b == '(')
                {
                    int end = SkipString(s, i);
                    letters += Math.Max(0, end - i - 2);
                    i = end;
                    name = null;
                    continue;
                }
                if (b == '<' && i + 1 < s.Length && s[i + 1] == '<') { i += 2; name = null; continue; }
                if (b == '>' && i + 1 < s.Length && s[i + 1] == '>') { i += 2; name = null; continue; }
                if (b == '<')
                {
                    int digits = 0;
                    i++;
                    while (i < s.Length && s[i] != '>') { if (Uri.IsHexDigit((char)s[i])) digits++; i++; }
                    i++;
                    letters += (digits + 1) / 2;
                    name = null;
                    continue;
                }
                if (b == '/')
                {
                    int start = ++i;
                    while (i < s.Length && !IsDelimiterOrSpace(s[i])) i++;
                    name = DecodeName(s[start..i]);
                    continue;
                }
                if (b is (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)')' or (byte)'>') { i++; name = null; continue; }
                int tokenStart = i;
                while (i < s.Length && !IsDelimiterOrSpace(s[i])) i++;
                ReadOnlySpan<byte> token = s[tokenStart..i];
                if (token.SequenceEqual(@"Do"u8) && name != null) calls[name] = calls.GetValueOrDefault(name) + 1;
                else if (token.SequenceEqual(@"ID"u8))
                {
                    // Bilddaten bis zum nächsten " EI"
                    while (i + 2 < s.Length && !(IsSpace(s[i]) && s[i + 1] == 'E' && s[i + 2] == 'I' && (i + 3 == s.Length || IsDelimiterOrSpace(s[i + 3])))) i++;
                    i += 3;
                }
                name = null;
            }
            return letters;
        }

        /// <summary>Name ohne „/“, Escapes #xx aufgelöst (so steht er als Schlüssel in den Ressourcen).</summary>
        static string DecodeName(ReadOnlySpan<byte> raw)
        {
            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                if (raw[i] == '#' && i + 2 < raw.Length && Uri.IsHexDigit((char)raw[i + 1]) && Uri.IsHexDigit((char)raw[i + 2]))
                {
                    sb.Append((char)Convert.ToByte(Encoding.ASCII.GetString(raw.Slice(i + 1, 2)), 16));
                    i += 2;
                }
                else sb.Append((char)raw[i]);
            }
            return sb.ToString();
        }
    }
}
