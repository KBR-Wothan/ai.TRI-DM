using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Der Suchlauf (Konzept 5.3) mit einem Index im Speicher und ohne Index (Ordnerdurchlauf, Dokumenttext über den <see cref="ReaderPool"/>):
    /// gleiches Ergebnis auf beiden Wegen, Vorfilter wie der Filter, ehrliche Lücken, nicht erreichbare Orte, Everything, Treffer stückweise,
    /// Abbruch bei hängendem Ordner, Index fällt mitten im Lauf weg; dazu die Listenquelle (Titel, Ausgangsordner, Spalte „Ordner“). In der
    /// Sprach-Sammlung wegen Textvergleichen.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public sealed class SearchEngineTests : IAsyncDisposable
    {
        static readonly string Base = Path.Combine(Path.GetTempPath(), "aitri-fake-search");
        static readonly string R = FsPath.Combine(Base, "Archiv");
        static readonly string Lokal = FsPath.Combine(Base, "Lokal");
        static readonly DateTime March = new(2026, 3, 1, 8, 0, 0, DateTimeKind.Utc);
        static readonly DateTime May = new(2026, 5, 20, 8, 0, 0, DateTimeKind.Utc);
        static CancellationToken Ct => TestContext.Current.CancellationToken;
        static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

        static string P(params string[] parts) => parts.Aggregate(R, FsPath.Combine);

        readonly FakeFileSystem _fs = new();
        readonly TextReaderFake _reader = new();
        readonly SearchSettings _settings = new();
        readonly ReaderPool _pool;
        readonly Dictionary<string, (FileEntry Entry, IndexText? Text, TextState State)> _files = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Merkmale von Ordnern (versteckt, Link), gesetzt beim Anlegen durch <see cref="SyncFs"/>.</summary>
        readonly Dictionary<string, Action<FileEntry>> _dirFlags = new(StringComparer.OrdinalIgnoreCase);

        public SearchEngineTests()
        {
            L.Init("de");
            _pool = new ReaderPool(_ => _reader);
            _settings.Locations.Add(new SearchLocation { Path = R });
            BuildArchive();
        }

        public async ValueTask DisposeAsync()
        {
            await _pool.DisposeAsync();
            L.Init("de");
        }

        // ---- Testdaten ----

        static FileEntry F(string name, long size = 100, DateTime? modified = null, FileAttributes attrs = FileAttributes.Archive)
            => new() { Name = name, Kind = EntryKind.File, Size = size, ModifiedUtc = modified ?? March, Attributes = attrs };

        static FileEntry D(string name) => FakeFileSystem.Dir(name);

        static IndexText Text(bool paged, params string[] pages) => new(pages, paged, false, TextState.Indexed, null);

        static IndexText NoText(TextState s) => new([], true, false, s, "Grund " + s);

        /// <summary>Eine Datei im Dateisystem und – mit Text bzw. Zustand – im Index.</summary>
        void File(string dir, FileEntry e, IndexText? text = null, TextState? state = null)
        {
            string path = FsPath.Combine(dir, e.Name);
            _files[path] = (e, text, state ?? text?.State ?? TextState.None);
            if (text != null) _reader.Texts[path] = text;
        }

        /// <summary>
        /// Archiv\Rechnungen\R-1043.pdf (2 Seiten), R-2000.pdf; Briefe\Brief.docx, Scan.pdf (ohne Textebene), Geheim.pdf (verschlüsselt);
        /// Gross.pdf (zu groß), Alt.doc (nicht unterstützt), Kaputt.pdf (nicht lesbar), Bild.jpg (kein Dokument).
        /// </summary>
        void BuildArchive()
        {
            File(P("Rechnungen"), F("R-1043.pdf", 2000, May, FileAttributes.Archive | FileAttributes.ReadOnly),
                Text(true, "Rechnung Nr. R-1043\nMusterstadt", "Seite zwei: Kündigungsfrist ab\n2024 laut Vertrag"));
            File(P("Rechnungen"), F("R-2000.pdf", 500), Text(true, "Rechnung Musterstadt, Abrechnung"));
            File(P("Briefe"), F("Brief.docx", 300), Text(false, "Vertrag über die Änderung der Miete in Musterstadt"));
            File(P("Briefe"), F("Scan.pdf"), NoText(TextState.NoTextLayer));
            File(P("Briefe"), F("Geheim.pdf"), NoText(TextState.Protected));
            File(R, F("Gross.pdf"), NoText(TextState.TooLarge));
            File(R, F("Alt.doc"), state: TextState.Unsupported);
            File(R, F("Kaputt.pdf"), NoText(TextState.Unreadable));
            File(R, F("Bild.jpg", 5000));
            SyncFs();
        }

        /// <summary>Das Dateisystem aus den Dateien (Ordner samt Unterordnern).</summary>
        void SyncFs()
        {
            var dirs = new Dictionary<string, List<FileEntry>>(StringComparer.OrdinalIgnoreCase);
            void Ensure(string dir)
            {
                if (dirs.ContainsKey(dir)) return;
                dirs[dir] = [];
                string? parent = FsPath.Parent(dir);
                if (parent != null && FsPath.IsSameOrInside(Base, parent, StringComparer.OrdinalIgnoreCase) && !parent.Equals(Base, StringComparison.OrdinalIgnoreCase))
                {
                    Ensure(parent);
                    FileEntry d = D(FsPath.Name(dir));
                    if (_dirFlags.TryGetValue(dir, out Action<FileEntry>? flag)) flag(d);
                    dirs[parent].Add(d);
                }
            }
            foreach ((string path, (FileEntry e, _, _)) in _files)
            {
                string dir = FsPath.Parent(path)!;
                Ensure(dir);
                dirs[dir].Add(e);
            }
            foreach ((string dir, List<FileEntry> entries) in dirs) _fs.AddDir(dir, [.. entries]);
        }

        /// <summary>Der Index aus den Dateien unter <paramref name="root"/> (ein Suchort).</summary>
        MemIndex Index(string? root = null, bool reachable = true, bool complete = true, params string[] excluded)
        {
            root ??= R;
            var ix = new MemIndex();
            ix.Roots.Add(new IndexRoot(root, excluded, complete, reachable, 0, 0, 0));
            long id = 1;
            foreach ((string path, (FileEntry e, IndexText? t, TextState s)) in _files.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (!FsPath.IsSameOrInside(root, path, StringComparer.OrdinalIgnoreCase)) continue;
                if (excluded.Any(x => FsPath.IsSameOrInside(x, path, StringComparer.OrdinalIgnoreCase))) continue;
                ix.Add(new IndexedFile(id++, path, e, s, s is TextState.Indexed or TextState.None or TextState.Pending ? null : "Grund", false, false, null),
                    s == TextState.Indexed ? t!.Pages : null);
            }
            return ix;
        }

        SearchEngine Engine(ISearchIndex? index, IEverything? everything = null, ReaderPool? pool = null, bool noReaders = false)
            => new(_fs, () => index, noReaders ? null : pool ?? _pool, everything, () => _settings);

        static SearchQuery Q(string text, string name = "", SearchWhere where = SearchWhere.CurrentFolder, string[]? folders = null,
            bool useIndex = true, FilterCriteria? criteria = null, FileAttributes attrs = 0, NameMode mode = NameMode.Pattern)
            => new(text, name, mode, criteria, attrs, where, folders ?? [R], useIndex);

        sealed class Hits
        {
            readonly object _lock = new();
            readonly List<IReadOnlyList<SearchHit>> _chunks = [];
            public void Add(IReadOnlyList<SearchHit> chunk) { lock (_lock) _chunks.Add(chunk.ToList()); }
            public List<SearchHit> All { get { lock (_lock) return _chunks.SelectMany(c => c).ToList(); } }
            public int Chunks { get { lock (_lock) return _chunks.Count; } }
            public string[] Paths => All.Select(h => h.Path).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        static async Task<(Hits Hits, SearchGaps Gaps)> Run(SearchEngine engine, SearchQuery q)
        {
            var hits = new Hits();
            var gaps = new SearchGaps();
            await engine.RunAsync(q, hits.Add, gaps, Ct).WaitAsync(Wait, Ct);
            return (hits, gaps);
        }

        /// <summary>Treffer als vergleichbare Zeilen: Pfad, Seite, Ausschnitt, hervorgehobene Stellen.</summary>
        static string[] Rows(Hits h) => h.All.OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Path + " | " + x.Hit?.Page + " | " + x.Hit?.Text + " | " + string.Join(",", x.Hit?.Marks.Select(m => m.Start + "+" + m.Length) ?? []))
            .ToArray();

        static string Gaps(SearchGaps g) => string.Join("; ", g.ByReason.OrderBy(p => p.Key)
            .Select(p => p.Key + ": " + string.Join(",", p.Value.Select(FsPath.Name).Order(StringComparer.Ordinal))));

        static async Task Until(Func<bool> cond, string what)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!cond())
            {
                if (sw.Elapsed > Wait) throw new TimeoutException("Nicht erreicht: " + what);
                await Task.Delay(5, Ct);
            }
        }

        // ---- Fakes ----

        /// <summary>Suchindex im Speicher: FTS wie der echte (wörtlich, ohne Groß/Klein, ab 3 Zeichen); kann mitten im Lauf „entsorgt“ werden.</summary>
        sealed class MemIndex : ISearchIndex
        {
            readonly List<(IndexedFile File, IReadOnlyList<string>? Pages)> _files = [];
            int _calls;
            public List<IndexRoot> Roots { get; } = [];
            public ConcurrentQueue<string> Literals { get; } = new();
            /// <summary>Reihenfolge der Abfragen: „gaps“ (Lückenabfrage), „fts“ (Kandidaten über ein Wort), „alltext“ (alle Dateien mit Text).</summary>
            public ConcurrentQueue<string> Calls { get; } = new();
            public int AllTextCalls;
            /// <summary>Nach so vielen Aufrufen von <see cref="PageTexts"/> wirft jeder Aufruf <see cref="ObjectDisposedException"/>.</summary>
            public int? DisposeAfterPageTexts { get; set; }
            bool _disposed;

            public void Add(IndexedFile f, IReadOnlyList<string>? pages) => _files.Add((f, pages));

            void Check() => ObjectDisposedException.ThrowIf(_disposed, this);

            public IndexPlace Place { get; } = new(Path.Combine(Path.GetTempPath(), "aitri-fake-search-index"), false);
            public bool IsWriter => false;
            IReadOnlyList<IndexRoot> ISearchIndex.Roots() { Check(); return Roots; }

            public IndexRoot? RootOf(string path)
            {
                Check();
                IndexRoot? best = null;
                foreach (IndexRoot r in Roots)
                    if (FsPath.IsSameOrInside(r.Path, path, StringComparer.OrdinalIgnoreCase)
                        && !r.Excluded.Any(x => FsPath.IsSameOrInside(x, path, StringComparer.OrdinalIgnoreCase))
                        && (best == null || r.Path.Length > best.Path.Length))
                        best = r;
                return best;
            }

            /// <summary>Nach so vielen Dateien hält <see cref="FilesUnder"/> an, bis <see cref="Hold"/> gesetzt ist (wie eine lange Aufzählung).</summary>
            public int HoldAt { get; set; } = int.MaxValue;
            public ManualResetEventSlim Hold { get; } = new(false);
            public int BatchCalls, SingleCalls;

            /// <summary>Wie oft die ganze Aufzählung <see cref="FilesUnder"/> benutzt wurde (eine Inhaltssuche braucht sie nie, eine Namenssuche immer).</summary>
            public int FilesUnderCalls, ByIdsCalls;

            public IEnumerable<IndexedFile> FilesUnder(string dir, CancellationToken ct)
            {
                Check();
                Interlocked.Increment(ref FilesUnderCalls);
                List<IndexedFile> list = _files.Where(f => FsPath.IsSameOrInside(dir, f.File.Path, StringComparer.OrdinalIgnoreCase)).Select(f => f.File)
                    .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
                return Lazy(list, ct);
            }

            IEnumerable<IndexedFile> Lazy(List<IndexedFile> list, CancellationToken ct)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (i == HoldAt) Hold.Wait(ct);
                    yield return list[i];
                }
            }

            public IReadOnlyDictionary<long, IReadOnlyList<string>> PageTexts(IReadOnlyList<long> ids, CancellationToken ct)
            {
                Check();
                Interlocked.Increment(ref BatchCalls);
                var result = new Dictionary<long, IReadOnlyList<string>>();
                foreach (long id in ids)
                {
                    IndexedFile? f = _files.FirstOrDefault(x => x.File.Id == id).File;
                    if (f != null && Text(f.Path) is { } pages) result[id] = pages;
                }
                return result;
            }

            bool InScopes(string path, IReadOnlyList<string> scopes)
                => scopes.Count == 0 || scopes.Any(s => FsPath.IsSameOrInside(s, path, StringComparer.OrdinalIgnoreCase));

            public IReadOnlySet<long> FilesContaining(string literal, IReadOnlyList<string> scopes, CancellationToken ct)
            {
                Check();
                if (literal.EnumerateRunes().Count() < 3) throw new ArgumentException("mindestens 3 Zeichen");
                Literals.Enqueue(literal);
                Calls.Enqueue("fts");
                return _files.Where(f => f.File.State == TextState.Indexed && InScopes(f.File.Path, scopes)
                    && f.Pages!.Any(p => p.Contains(literal, StringComparison.OrdinalIgnoreCase))).Select(f => f.File.Id).ToHashSet();
            }

            public IReadOnlySet<long> AllTextFiles(IReadOnlyList<string> scopes, CancellationToken ct)
            {
                Check();
                Interlocked.Increment(ref AllTextCalls);
                Calls.Enqueue("alltext");
                return _files.Where(f => f.File.State == TextState.Indexed && InScopes(f.File.Path, scopes)).Select(f => f.File.Id).ToHashSet();
            }

            public IndexedFile? Get(long id) { Check(); return _files.FirstOrDefault(f => f.File.Id == id).File; }

            public IReadOnlyList<IndexedFile> FilesByIds(IReadOnlyList<long> ids, CancellationToken ct)
            {
                Check();
                if (Interlocked.Increment(ref ByIdsCalls) == HoldAt) Hold.Wait(ct);   // wie eine lange Aufzählung: ab dem n-ten Block warten
                return _files.Where(f => ids.Contains(f.File.Id)).Select(f => f.File).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
            }

            public IEnumerable<IndexedFile> FilesWithoutText(string dir, CancellationToken ct)
            {
                Check();
                Calls.Enqueue("gaps");
                return _files.Select(f => f.File).Where(f => FsPath.IsSameOrInside(dir, f.Path, StringComparer.OrdinalIgnoreCase)
                        && (f.State is not (TextState.Indexed or TextState.None) || (f.State == TextState.None && ContentTypes.IsUnsupportedDocument(f.Entry.Name))))
                    .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
            }

            public IReadOnlyList<string>? PageTexts(string path)
            {
                Interlocked.Increment(ref SingleCalls);
                return Text(path);
            }

            IReadOnlyList<string>? Text(string path)
            {
                Check();
                if (DisposeAfterPageTexts is { } max && Interlocked.Increment(ref _calls) > max)
                {
                    _disposed = true;
                    Check();
                }
                return _files.FirstOrDefault(f => string.Equals(f.File.Path, path, StringComparison.OrdinalIgnoreCase)).Pages;
            }

            public long SizeBytes() => 0;
            public void Dispose() => _disposed = true;
        }

        /// <summary>Leser im Speicher: Text je Pfad; einzelne Pfade warten auf ein Tor; kann scheitern wie ein nicht startbarer Leseprozess.</summary>
        sealed class TextReaderFake : IIndexTextReader
        {
            public ConcurrentDictionary<string, IndexText> Texts { get; } = new(StringComparer.OrdinalIgnoreCase);
            public ConcurrentDictionary<string, TaskCompletionSource> Gates { get; } = new(StringComparer.OrdinalIgnoreCase);
            public ConcurrentQueue<string> Calls { get; } = new();

            public async Task<IndexText> ReadAsync(string path, CancellationToken ct)
            {
                Calls.Enqueue(path);
                if (Gates.TryGetValue(path, out TaskCompletionSource? g)) await g.Task.WaitAsync(ct);
                return Texts.TryGetValue(path, out IndexText? t) ? t : NoText(TextState.Unreadable);
            }
        }

        sealed class FakeEverything(bool running, params string[] paths) : IEverything
        {
            public ConcurrentQueue<string> Patterns { get; } = new();
            /// <summary>Welche Ordner Everything kennt (Vorgabe: alle).</summary>
            public Func<string, bool> Covered { get; init; } = _ => true;
            public bool IsRunning() => running;
            public bool Covers(string dir) => Covered(dir);

            public async IAsyncEnumerable<string> FindNamesAsync(string pattern, IReadOnlyList<string> scopes, [EnumeratorCancellation] CancellationToken ct)
            {
                Patterns.Enqueue(pattern);
                await Task.Yield();
                foreach (string p in paths)
                    if (scopes.Any(s => FsPath.IsSameOrInside(s, p, StringComparer.OrdinalIgnoreCase)) && WildcardPattern.IsMatch(FsPath.Name(p), pattern))
                        yield return p;
            }
        }

        /// <summary>Sammelt, was die Quelle liefert (aus beliebigem Thread).</summary>
        sealed class Collect : IListSink
        {
            readonly object _lock = new();
            readonly List<ListEntry> _all = [];
            string? _incomplete;
            public void Add(IReadOnlyList<ListEntry> chunk) { lock (_lock) _all.AddRange(chunk); }
            public void Replace(IReadOnlyList<ListEntry> all) { lock (_lock) { _all.Clear(); _all.AddRange(all); } }
            public void Incomplete(string reason) { lock (_lock) _incomplete = reason; }
            public List<ListEntry> All { get { lock (_lock) return _all.ToList(); } }
            public string? IncompleteReason { get { lock (_lock) return _incomplete; } }
        }

        // ---- mit Index ----

        /// <summary>Treffer aus dem Index: voller Pfad, Eintrag, Fundstelle mit Seite; ohne Leseprozess.</summary>
        [Fact]
        public async Task Engine_Index_Hits_WithFolderNameSnippet()
        {
            MemIndex ix = Index();
            (Hits hits, SearchGaps gaps) = await Run(Engine(ix), Q("Musterstadt"));

            Assert.Equal(new[] { P("Briefe", "Brief.docx"), P("Rechnungen", "R-1043.pdf"), P("Rechnungen", "R-2000.pdf") }, hits.Paths);
            SearchHit r = hits.All.Single(h => h.Path == P("Rechnungen", "R-1043.pdf"));
            Assert.Equal("R-1043.pdf", r.Entry.Name);
            Assert.Equal(2000, r.Entry.Size);
            Assert.Equal(1, r.Hit!.Page);
            Assert.Equal("Rechnung Nr. R-1043 Musterstadt", r.Hit.Text);
            Assert.Equal((20, 11), r.Hit.Marks.Single());
            Assert.False(r.Unreachable);
            Assert.Null(hits.All.Single(h => h.Path.EndsWith("Brief.docx")).Hit!.Page);
            Assert.True(gaps.UsedIndex);
            Assert.Empty(_reader.Calls);                                              // kein Dokument gelesen
            Assert.Equal(new[] { "Musterstadt" }, ix.Literals);
        }

        /// <summary>Gleiche Treffer (samt Fundstelle) und gleiche Lücken mit und ohne Index – über dieselben Dateien.</summary>
        [Fact]
        public async Task Engine_NoIndex_SameHitsAsIndex()
        {
            string[] queries = ["Musterstadt", "rechnung -abrechnung", "\"Nr. R-1043\"", "ab", "kündig oder änderung", "R-1043", "\"ab 2024\"",
                "vertrag musterstadt", "-Musterstadt", "Miete oder Seite Rechnung", "\"a\"b", "Mahnung"];
            foreach (string text in queries)
            {
                (Hits withIndex, SearchGaps g1) = await Run(Engine(Index()), Q(text));
                (Hits without, SearchGaps g2) = await Run(Engine(Index()), Q(text, useIndex: false));
                Assert.Equal(Rows(withIndex), Rows(without));
                Assert.Equal(Gaps(g1), Gaps(g2));
                Assert.True(g1.UsedIndex, text);
                Assert.False(g2.UsedIndex, text);
            }
            (Hits h, _) = await Run(Engine(Index()), Q("rechnung -abrechnung"));
            Assert.Equal(new[] { P("Rechnungen", "R-1043.pdf") }, h.Paths);
            (h, _) = await Run(Engine(null), Q("ab"));
            Assert.Equal(new[] { P("Rechnungen", "R-1043.pdf") }, h.Paths);
        }

        /// <summary>Name (Muster, Teil, regulärer Ausdruck), Größe, Datum, Typ und Attribute – wie der Filter, mit und ohne Index gleich.</summary>
        [Fact]
        public async Task Engine_NameSizeDateTypeAttributes_FilterCriteria()
        {
            async Task<string[]> Both(SearchQuery q)
            {
                (Hits a, _) = await Run(Engine(Index()), q);
                (Hits b, _) = await Run(Engine(Index()), q with { UseIndex = false });
                Assert.Equal(a.Paths, b.Paths);
                return a.Paths.Select(FsPath.Name).Order(StringComparer.Ordinal).ToArray();
            }

            Assert.Equal(new[] { "R-1043.pdf", "R-2000.pdf" }, await Both(Q("", "R-*.pdf")));
            Assert.Equal(new[] { "Alt.doc", "Brief.docx" }, await Both(Q("", "*.doc;*.docx")));
            Assert.Equal(new[] { "R-1043.pdf", "R-2000.pdf" }, await Both(Q("", "r-", mode: NameMode.Contains)));
            Assert.Equal(new[] { "R-1043.pdf" }, await Both(Q("", @"^r-1\d+\.PDF$", mode: NameMode.Regex)));
            Assert.Equal(new[] { "Bild.jpg", "R-1043.pdf" }, await Both(Q("", criteria: new FilterCriteria(null, 1000, null, null, null, null, null))));
            Assert.Equal(new[] { "R-1043.pdf" }, await Both(Q("", criteria: new FilterCriteria(null, null, null, new DateTime(2026, 5, 1), null, null, null))));
            Assert.Equal(new[] { "Geheim.pdf", "Gross.pdf", "Kaputt.pdf", "R-2000.pdf", "Scan.pdf" },
                await Both(Q("", criteria: new FilterCriteria(["pdf"], null, 600, null, null, null, false))));
            Assert.Equal(new[] { "R-2000.pdf" }, await Both(Q("", criteria: new FilterCriteria(["pdf"], 200, 600, null, null, "R-", null))));
            Assert.Equal(new[] { "R-1043.pdf" }, await Both(Q("", attrs: FileAttributes.ReadOnly)));
            Assert.Equal(new[] { "R-1043.pdf" }, await Both(Q("Rechnung", attrs: FileAttributes.ReadOnly)));   // Inhalt und Merkmale zusammen
        }

        /// <summary>Lücken je Grund: Scan, verschlüsselt, zu groß, nicht unterstützt (.doc), nicht lesbar, Index unvollständig (noch nicht gelesen).</summary>
        [Fact]
        public async Task Engine_Gaps_ByReason()
        {
            File(R, F("Neu.pdf"), Text(true, "Rechnung neu"), state: TextState.Pending);   // im Index noch nicht gelesen
            SyncFs();
            (Hits hits, SearchGaps gaps) = await Run(Engine(Index()), Q("Rechnung"));
            Assert.Equal("NoTextLayer: Scan.pdf; Protected: Geheim.pdf; TooLarge: Gross.pdf; Unsupported: Alt.doc; Unreadable: Kaputt.pdf; IndexIncomplete: Neu.pdf",
                Gaps(gaps));
            Assert.Equal(6, gaps.Count);
            Assert.DoesNotContain(P("Neu.pdf"), hits.Paths);

            // ohne Index wird Neu.pdf gelesen (und gefunden); die übrigen Gründe gleich
            (hits, gaps) = await Run(Engine(Index()), Q("Rechnung", useIndex: false));
            Assert.Equal("NoTextLayer: Scan.pdf; Protected: Geheim.pdf; TooLarge: Gross.pdf; Unsupported: Alt.doc; Unreadable: Kaputt.pdf", Gaps(gaps));
            Assert.Contains(P("Neu.pdf"), hits.Paths);

            // die Vorfilter gelten auch für Lücken: nur .pdf
            (_, gaps) = await Run(Engine(Index()), Q("Rechnung", "*.pdf"));
            Assert.Equal("NoTextLayer: Scan.pdf; Protected: Geheim.pdf; TooLarge: Gross.pdf; Unreadable: Kaputt.pdf; IndexIncomplete: Neu.pdf", Gaps(gaps));
        }

        /// <summary>Reine Namenssuche: keine Lücken des Inhalts, kein Dokument gelesen.</summary>
        [Fact]
        public async Task Engine_NameOnly_NoContentGaps()
        {
            (Hits hits, SearchGaps gaps) = await Run(Engine(Index()), Q("", "*.pdf"));
            Assert.Equal(6, hits.All.Count);
            Assert.Equal(0, gaps.Count);
            Assert.All(hits.All, h => Assert.Null(h.Hit));
            (hits, gaps) = await Run(Engine(null), Q("", "*.pdf"));
            Assert.Equal(6, hits.All.Count);
            Assert.Equal(0, gaps.Count);
            Assert.Empty(_reader.Calls);
        }

        /// <summary>
        /// Nicht erreichbarer Suchort: mit Index werden seine Treffer gezeigt und gekennzeichnet (Hinweis „Ort nicht erreichbar“); ohne Index
        /// fehlt er als Lücke „Ort nicht erreichbar“.
        /// </summary>
        [Fact]
        public async Task Engine_UnreachableRoot_HitsMarked()
        {
            MemIndex ix = Index(reachable: false);
            _fs.RemoveDir(R);
            (Hits hits, SearchGaps gaps) = await Run(Engine(ix), Q("Musterstadt"));
            Assert.Equal(3, hits.All.Count);
            Assert.All(hits.All, h => Assert.True(h.Unreachable));
            Assert.DoesNotContain(GapReason.Unreachable, gaps.ByReason.Keys);   // sein Index wurde durchsucht – nicht „nicht durchsucht“
            Assert.Contains(gaps.Problems, p => p.Contains(R) && p.Contains("nicht erreichbar"));   // Final-Review I1: aber unvollständig

            // auch ohne Treffer: kein still vollständiges „0 Treffer“
            (hits, gaps) = await Run(Engine(ix), Q("GibtEsNicht"));
            Assert.Empty(hits.All);
            Assert.Contains(gaps.Problems, p => p.Contains(R) && p.Contains("nicht erreichbar"));
            (hits, gaps) = await Run(Engine(ix), Q("", "*.gibtesnicht"));             // Namenssuche ebenso
            Assert.Empty(hits.All);
            Assert.Contains(gaps.Problems, p => p.Contains(R));

            var sink = new Collect();
            await new SearchSource(Engine(ix), Q("Musterstadt"), "Musterstadt").RunAsync(sink, Ct);
            Assert.All(sink.All, e => Assert.Equal("Ort nicht erreichbar", e.Note));

            (hits, gaps) = await Run(Engine(ix), Q("Musterstadt", useIndex: false));
            Assert.Empty(hits.All);
            Assert.Equal(new[] { R }, gaps.ByReason[GapReason.Unreachable]);
            (_, gaps) = await Run(Engine(null), Q("", "*.pdf"));                     // auch eine Namenssuche verschweigt den Ort nicht
            Assert.Equal(new[] { R }, gaps.ByReason[GapReason.Unreachable]);
        }

        /// <summary>Ein Ordner, der in keinem Suchort liegt, wird ohne Index durchsucht – auch wenn „Index verwenden“ an ist.</summary>
        [Fact]
        public async Task Engine_FolderWithoutIndex_SearchesWithoutIndex()
        {
            File(Lokal, F("Angebot.pdf"), Text(true, "Angebot für Musterstadt"));
            File(Lokal, F("Notiz.txt"), Text(false, "nichts"));
            SyncFs();
            (Hits hits, SearchGaps gaps) = await Run(Engine(Index()), Q("Musterstadt", folders: [Lokal]));
            Assert.Equal(new[] { FsPath.Combine(Lokal, "Angebot.pdf") }, hits.Paths);
            Assert.False(gaps.UsedIndex);
            Assert.Equal(new[] { FsPath.Combine(Lokal, "Angebot.pdf"), FsPath.Combine(Lokal, "Notiz.txt") }, _reader.Calls.Order());
        }

        /// <summary>
        /// Everything beantwortet die Namenssuche an einem Ort ohne Index (kein Ordnerdurchlauf; nur die oberste Ebene liest die Probe einmal);
        /// mit Text prüft die Inhaltssuche nur diese Treffer. Läuft Everything nicht, wird der Ordner durchlaufen.
        /// </summary>
        [Fact]
        public async Task Engine_Everything_AnswersNames_ContentFiltersThose()
        {
            string a = FsPath.Combine(Lokal, "a.pdf"), b = FsPath.Combine(Lokal, "b.pdf"), c = FsPath.Combine(FsPath.Combine(Lokal, "Neu"), "c.pdf");
            File(Lokal, F("a.pdf"), Text(true, "Vertrag Musterstadt"));
            File(Lokal, F("b.pdf"), Text(true, "Rechnung"));
            File(FsPath.Combine(Lokal, "Neu"), F("c.pdf"), Text(true, "Vertrag"));   // Everything kennt Neu\c.pdf (noch) nicht
            SyncFs();
            int walked = 0;
            _fs.Reading = dir =>
            {
                if (FsPath.IsSameOrInside(Lokal, dir, StringComparer.OrdinalIgnoreCase) && !dir.Equals(Lokal, StringComparison.OrdinalIgnoreCase))
                    Interlocked.Increment(ref walked);   // die oberste Ebene liest die Probe
            };
            var everything = new FakeEverything(true, a, b);

            (Hits hits, _) = await Run(Engine(Index(), everything), Q("", "*.pdf", folders: [Lokal]));
            Assert.Equal(new[] { a, b }, hits.Paths);
            Assert.Equal(new[] { "*.pdf" }, everything.Patterns);
            Assert.Equal(0, walked);

            (hits, _) = await Run(Engine(Index(), everything), Q("Vertrag", "*.pdf", folders: [Lokal]));
            Assert.Equal(new[] { a }, hits.Paths);
            Assert.Equal(new[] { a, b }, _reader.Calls.Order());
            Assert.Equal(0, walked);

            (hits, SearchGaps notRunning) = await Run(Engine(Index(), new FakeEverything(false, a, b)), Q("", "*.pdf", folders: [Lokal]));
            Assert.False(notRunning.UsedEverything);   // Everything läuft nicht: kein Hinweis
            Assert.Equal(new[] { a, b, c }, hits.Paths);
            Assert.True(walked > 0);

            // im Suchort mit Index antwortet der Index, nicht Everything
            var asked = new FakeEverything(true);
            (hits, _) = await Run(Engine(Index(), asked), Q("", "R-*.pdf"));
            Assert.Equal(2, hits.All.Count);
            Assert.Empty(asked.Patterns);
        }

        /// <summary>Treffer kommen stückweise: der erste Block ist da, während der Lauf noch an einem stockenden Ordner hängt.</summary>
        [Fact]
        public async Task Engine_HitsStreamed_FirstChunkBeforeEnd()
        {
            ManualResetEventSlim gate = _fs.Block(P("Rechnungen"));
            try
            {
                var hits = new Hits();
                var gaps = new SearchGaps();
                Task run = Engine(null).RunAsync(Q("", "*.*"), hits.Add, gaps, Ct);
                await Until(() => hits.All.Count > 0, "erster Block");
                Assert.False(run.IsCompleted);
                gate.Set();
                await run.WaitAsync(Wait, Ct);
                Assert.Contains(P("Rechnungen", "R-1043.pdf"), hits.Paths);
                Assert.True(hits.Chunks >= 2);
            }
            finally
            {
                gate.Set();
            }
        }

        /// <summary>
        /// Review Focus 2: hängt ein Ordner (das Lesen kehrt nicht zurück und lässt sich nicht abbrechen, wie ein getrenntes Netzlaufwerk), wirkt
        /// Abbrechen sofort, und das schon Gefundene bleibt in der Liste.
        /// </summary>
        [Fact]
        public async Task Search_HangingFolder_CancelKeepsHits()
        {
            var hang = new ManualResetEventSlim(false);
            var entered = new ManualResetEventSlim(false);
            // Reihenfolge des Durchlaufs: Archiv, Rechnungen, Briefe – Briefe hängt
            _fs.Reading = dir =>
            {
                if (!string.Equals(dir, P("Briefe"), StringComparison.OrdinalIgnoreCase)) return;
                entered.Set();
                hang.Wait();                                                         // nicht abbrechbar
            };
            try
            {
                var source = new SearchSource(Engine(null), Q("Musterstadt", useIndex: false), "Musterstadt");
                var sink = new Collect();
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
                Task run = source.RunAsync(sink, cts.Token);
                await Until(() => entered.IsSet && sink.All.Count == 2, "Treffer da, Ordner hängt");
                var sw = System.Diagnostics.Stopwatch.StartNew();
                cts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Wait, Ct));
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), "Abbruch dauerte " + sw.Elapsed);
                Assert.Equal(new[] { P("Rechnungen", "R-1043.pdf"), P("Rechnungen", "R-2000.pdf") },
                    sink.All.Select(e => FsPath.Combine(e.Dir, e.Entry.Name)).Order(StringComparer.OrdinalIgnoreCase));
                Assert.Equal(2, source.HitCount);
            }
            finally
            {
                hang.Set();
            }
        }

        /// <summary>
        /// Task 9 I1: ein erneuter Lauf (Strg+R), der abgebrochen wird, lässt die Liste des letzten fertigen Laufs stehen – Zahlen und Lücken
        /// bleiben die dieses Laufs (nie die halben des abgebrochenen neben der alten Liste). Ein abgebrochener erster Lauf zählt seine Teilliste
        /// und gilt als abgebrochen.
        /// </summary>
        [Fact]
        public async Task SearchSource_CancelledRerun_KeepsFiguresOfShownList()
        {
            var hang = new ManualResetEventSlim(false);
            var entered = new ManualResetEventSlim(false);
            bool hangNow = false;
            _fs.Reading = dir =>
            {
                if (!Volatile.Read(ref hangNow) || !string.Equals(dir, P("Briefe"), StringComparison.OrdinalIgnoreCase)) return;
                entered.Set();
                hang.Wait();
            };
            try
            {
                var source = new SearchSource(Engine(null), Q("Musterstadt", useIndex: false), "Musterstadt");
                await source.RunAsync(new Collect(), Ct).WaitAsync(Wait, Ct);
                int hits = source.HitCount;
                Assert.True(hits > 0);
                SearchGaps finished = source.Gaps;
                TimeSpan elapsed = source.Elapsed;
                Assert.False(source.LastRunCancelled);

                Volatile.Write(ref hangNow, true);
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
                Task rerun = source.RunAsync(new Collect(), cts.Token);
                await Until(() => entered.IsSet, "Ordner hängt");
                Assert.True(source.Running);
                Assert.Equal(hits, source.HitCount);          // während des Laufs: die gezeigte (alte) Liste
                Assert.Same(finished, source.Gaps);
                cts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rerun.WaitAsync(Wait, Ct));
                Assert.False(source.Running);
                Assert.Equal(hits, source.HitCount);
                Assert.Same(finished, source.Gaps);
                Assert.Equal(elapsed, source.Elapsed);
                Assert.False(source.LastRunCancelled);

                // ein abgebrochener erster Lauf: seine Teilliste zählt, als abgebrochen
                var first = new SearchSource(Engine(null), Q("Musterstadt", useIndex: false), "Musterstadt");
                using var cts2 = CancellationTokenSource.CreateLinkedTokenSource(Ct);
                entered.Reset();
                var sink = new Collect();
                Task run = first.RunAsync(sink, cts2.Token);
                await Until(() => entered.IsSet, "Ordner hängt");
                cts2.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Wait, Ct));
                Assert.True(first.LastRunCancelled);
                Assert.Equal(sink.All.Count, first.HitCount);
            }
            finally
            {
                hang.Set();
            }
        }

        /// <summary>
        /// Review Focus 2: kommt ein Ordner <see cref="SearchEngine.ScopeTimeout"/> lang nicht weiter, gilt der Ort als nicht erreichbar – der Lauf
        /// geht mit dem nächsten Ort weiter, nichts Gefundenes geht verloren. Die Uhr treibt der Test.
        /// </summary>
        [Fact]
        public async Task Search_HangingFolder_UnreachableAfterTimeout_NextLocationSearched()
        {
            File(Lokal, F("Angebot.pdf"), Text(true, "Musterstadt"));
            SyncFs();
            var clock = new FakeClock(March) { HoldDelays = true };
            var hang = new ManualResetEventSlim(false);
            var entered = new ManualResetEventSlim(false);
            _fs.Reading = dir =>
            {
                if (!string.Equals(dir, P("Briefe"), StringComparison.OrdinalIgnoreCase)) return;
                entered.Set();
                hang.Wait();
            };
            try
            {
                var engine = new SearchEngine(_fs, () => null, _pool, null, () => _settings, clock);
                var hits = new Hits();
                var gaps = new SearchGaps();
                Task run = engine.RunAsync(Q("Musterstadt", where: SearchWhere.MarkedFolders, folders: [R, Lokal]), hits.Add, gaps, Ct);
                await Until(() => entered.IsSet && hits.All.Count == 2, "Treffer da, Ordner hängt");
                // die Uhr vorstellen, solange der Lauf wartet: einmal ging es noch voran, beim zweiten Mal nicht mehr
                for (int i = 0; i < 5 && !run.IsCompleted; i++)
                {
                    await Until(() => run.IsCompleted || clock.Waiting(SearchEngine.ScopeTimeout) == 1, "Wartezeit");
                    if (!run.IsCompleted) clock.Advance(SearchEngine.ScopeTimeout);
                }
                await run.WaitAsync(Wait, Ct);
                Assert.Equal(new[] { P("Rechnungen", "R-1043.pdf"), P("Rechnungen", "R-2000.pdf"), FsPath.Combine(Lokal, "Angebot.pdf") }, hits.Paths);
                Assert.Equal(new[] { R }, gaps.ByReason[GapReason.Unreachable]);
            }
            finally
            {
                hang.Set();
            }
        }

        /// <summary>
        /// Task-6-Prüfung: wird der Index mitten im Lauf entsorgt (ein anderes Fenster übernimmt das Schreiben), geht es ohne Index weiter – mit
        /// demselben Ergebnis, aber nie als vollständig gemeldet.
        /// </summary>
        [Fact]
        public async Task Search_IndexDisposedMidRun_FallsBackToWalk()
        {
            (Hits expected, _) = await Run(Engine(null), Q("Musterstadt"));
            MemIndex ix = Index();
            ix.DisposeAfterPageTexts = 1;
            (Hits hits, SearchGaps gaps) = await Run(Engine(ix), Q("Musterstadt"));
            Assert.Equal(Rows(expected), Rows(hits));
            Assert.NotEmpty(gaps.Problems);
            Assert.NotEmpty(_reader.Calls);

            MemIndex ix2 = Index();
            ix2.DisposeAfterPageTexts = 0;
            var sink = new Collect();
            var source = new SearchSource(Engine(ix2), Q("Musterstadt"), "Musterstadt");
            await source.RunAsync(sink, Ct);
            Assert.Equal(3, sink.All.Count);
            Assert.NotNull(sink.IncompleteReason);
        }

        /// <summary>F5: Typ „Ordner“ findet Ordner – der Index kennt nur Dateien, also wird durchlaufen.</summary>
        [Fact]
        public async Task Engine_TypeFolder_WithIndex_FindsFolders()
        {
            var folders = new FilterCriteria(null, null, null, null, null, null, true);
            (Hits hits, _) = await Run(Engine(Index()), Q("", "Rech*", criteria: folders));
            Assert.Equal(new[] { P("Rechnungen") }, hits.Paths);
            Assert.True(hits.All[0].Entry.IsDir);
            (hits, _) = await Run(Engine(Index()), Q("", "*", criteria: folders));
            Assert.Equal(new[] { P("Briefe"), P("Rechnungen") }, hits.Paths);
        }

        /// <summary>S4-R3: lässt sich der Leseprozess nicht starten, meldet die Suche das einmal (unvollständig) – nicht jede Datei als „nicht lesbar“.</summary>
        [Fact]
        public async Task Engine_ReaderUnavailable_ReportedOnce_NotPerFile()
        {
            await using var broken = new ReaderPool(_ => throw new FsException(FsError.NotFound, "aitri-docreader", "Leseprogramm fehlt"));
            (Hits hits, SearchGaps gaps) = await Run(Engine(null, pool: broken), Q("Musterstadt"));
            Assert.Empty(hits.All);
            Assert.DoesNotContain(GapReason.Unreadable, gaps.ByReason.Keys);
            Assert.Single(gaps.Problems);
            Assert.Contains("Leseprogramm fehlt", gaps.Problems[0]);

            var sink = new Collect();
            await new SearchSource(Engine(null, noReaders: true), Q("Musterstadt"), "x").RunAsync(sink, Ct);
            Assert.NotNull(sink.IncompleteReason);

            // Namenssuche braucht keinen Leser
            (hits, gaps) = await Run(Engine(null, pool: broken), Q("", "*.pdf"));
            Assert.Equal(6, hits.All.Count);
            Assert.Empty(gaps.Problems);
        }

        /// <summary>F39: ein ungültiger regulärer Ausdruck wird als Grund gemeldet (nicht als Absturz); ein gültiger rechnet mit Zeitgrenze.</summary>
        [Fact]
        public async Task Engine_RegexName_InvalidReported()
        {
            SearchQuery bad = Q("", "([", mode: NameMode.Regex);
            Assert.StartsWith("Ungültiger regulärer Ausdruck", bad.Validate());
            Assert.Null(Q("", "([", mode: NameMode.Pattern).Validate());
            await Assert.ThrowsAsync<SearchAbortedException>(() => Engine(Index()).RunAsync(bad, _ => { }, new SearchGaps(), Ct));
            var sink = new Collect();
            await new SearchSource(Engine(Index()), bad, "([").RunAsync(sink, Ct);
            Assert.StartsWith("Ungültiger regulärer Ausdruck", sink.IncompleteReason);
            Assert.Empty(sink.All);
            Assert.Equal(PatternFromText.RegexTimeout, SearchQuery.RegexTimeout);
        }

        /// <summary>
        /// Im aktuellen Ordner wird auch ein vom Suchort ausgeschlossener Unterordner durchsucht (ohne Index); bei „alle Suchorte“ gelten die
        /// Ausschlüsse.
        /// </summary>
        [Fact]
        public async Task Engine_CurrentFolder_ExcludedSubfolderWalked()
        {
            File(P("Temp"), F("Entwurf.pdf"), Text(true, "Musterstadt Entwurf"));
            SyncFs();
            _settings.Locations[0].Excluded.Add(P("Temp"));
            MemIndex ix = Index(R, true, true, P("Temp"));
            (Hits hits, SearchGaps gaps) = await Run(Engine(ix), Q("Musterstadt"));
            Assert.Contains(P("Temp", "Entwurf.pdf"), hits.Paths);
            Assert.Equal(4, hits.All.Count);
            Assert.Equal(new[] { P("Temp", "Entwurf.pdf") }, _reader.Calls);
            Assert.True(gaps.UsedIndex);

            (hits, _) = await Run(Engine(ix), Q("Musterstadt", where: SearchWhere.AllLocations));
            Assert.DoesNotContain(P("Temp", "Entwurf.pdf"), hits.Paths);
            (hits, _) = await Run(Engine(ix), Q("Musterstadt", where: SearchWhere.AllLocations, useIndex: false));
            Assert.DoesNotContain(P("Temp", "Entwurf.pdf"), hits.Paths);
            Assert.Equal(3, hits.All.Count);
        }

        /// <summary>Ein Suchort im Aufbau: was der Index hat, wird gefunden, aber das Ergebnis gilt als unvollständig.</summary>
        [Fact]
        public async Task Engine_IndexIncompleteRoot_Noted()
        {
            (Hits hits, SearchGaps gaps) = await Run(Engine(Index(complete: false)), Q("Musterstadt"));
            Assert.Equal(3, hits.All.Count);
            Assert.NotEmpty(gaps.Problems);
        }

        // ---- Fix-Runde 1 ----

        /// <summary>
        /// I1: ein aktueller bzw. markierter Ordner, den der Index nie betritt (versteckt, Link – oder darunter), wird durchlaufen: der Index
        /// hätte dort nichts und das leere Ergebnis wäre still falsch.
        /// </summary>
        [Fact]
        public async Task Engine_CurrentFolderHiddenOrLink_InsideLocation_Walked()
        {
            MemIndex ix = Index();                                                   // der Indexer betritt beide Ordner nicht
            _dirFlags[P("Versteckt")] = d => d.IsHidden = true;
            _dirFlags[P("Verknuepft")] = d => d.IsLink = true;
            File(P("Versteckt"), F("w.pdf"), Text(true, "Musterstadt"));
            File(P("Versteckt", "Unter"), F("v.pdf"), Text(true, "Musterstadt"));
            File(P("Verknuepft"), F("l.pdf"), Text(true, "Musterstadt"));
            SyncFs();

            (Hits hits, SearchGaps gaps) = await Run(Engine(ix), Q("Musterstadt", folders: [P("Versteckt")]));
            Assert.Equal(new[] { P("Versteckt", "Unter", "v.pdf"), P("Versteckt", "w.pdf") }, hits.Paths);
            Assert.False(gaps.UsedIndex);
            (hits, _) = await Run(Engine(ix), Q("Musterstadt", folders: [P("Versteckt", "Unter")]));
            Assert.Equal(new[] { P("Versteckt", "Unter", "v.pdf") }, hits.Paths);
            (hits, _) = await Run(Engine(ix), Q("", "*.pdf", folders: [P("Verknuepft")]));
            Assert.Equal(new[] { P("Verknuepft", "l.pdf") }, hits.Paths);
            (hits, gaps) = await Run(Engine(ix), Q("Musterstadt", where: SearchWhere.MarkedFolders, folders: [P("Versteckt"), P("Rechnungen")]));
            Assert.Equal(new[] { P("Rechnungen", "R-1043.pdf"), P("Rechnungen", "R-2000.pdf"), P("Versteckt", "Unter", "v.pdf"), P("Versteckt", "w.pdf") },
                hits.Paths);
            Assert.True(gaps.UsedIndex);                                             // Rechnungen weiter aus dem Index
        }

        /// <summary>
        /// Review Focus 2 für I1 (M6): hängt die Prüfung eines Ordners zwischen Suchort und aktuellem Ordner (Stat auf einem hängenden
        /// Netzlaufwerk), gilt der Ordner nach <see cref="SearchEngine.ScopeTimeout"/> als nicht erreichbar – einmal 10 s, nicht 20 s: kein
        /// zweiter Versuch per Durchlauf (der hinge ebenso), nie aus dem Index.
        /// </summary>
        [Fact]
        public async Task Engine_IndexCheck_HangingStat_UnreachableAfterOneTimeout()
        {
            MemIndex ix = Index();
            var clock = new FakeClock(March) { HoldDelays = true };
            using FakeFileSystem.StatBlock hang = _fs.BlockStat(P("Rechnungen"));
            var walkHang = new ManualResetEventSlim(false);
            _fs.Reading = dir =>
            {
                if (string.Equals(dir, P("Rechnungen"), StringComparison.OrdinalIgnoreCase)) walkHang.Wait();
            };
            try
            {
                var engine = new SearchEngine(_fs, () => ix, _pool, null, () => _settings, clock);
                var hits = new Hits();
                var gaps = new SearchGaps();
                Task run = engine.RunAsync(Q("Musterstadt", folders: [P("Rechnungen")]), hits.Add, gaps, Ct);
                await Until(() => hang.Entered.IsSet && clock.Waiting(SearchEngine.ScopeTimeout) == 1, "Prüfung hängt, Wächter wartet");
                clock.Advance(SearchEngine.ScopeTimeout);
                await run.WaitAsync(Wait, Ct);
                Assert.Empty(hits.All);
                Assert.False(gaps.UsedIndex);
                Assert.Equal(new[] { P("Rechnungen") }, gaps.ByReason[GapReason.Unreachable]);
            }
            finally
            {
                walkHang.Set();
            }
        }

        /// <summary>I2: ein innerer Suchort im Erstaufbau macht das Ergebnis unvollständig – auch wenn der äußere fertig ist.</summary>
        [Fact]
        public async Task Engine_NestedRootIncomplete_Noted()
        {
            MemIndex ix = Index();
            ix.Roots.Add(new IndexRoot(P("Rechnungen"), [], false, true, 0, 0, 0));
            (Hits hits, SearchGaps gaps) = await Run(Engine(ix), Q("Musterstadt"));
            Assert.Equal(3, hits.All.Count);
            Assert.Contains(gaps.Problems, p => p.Contains(P("Rechnungen")));

            _settings.Locations.Add(new SearchLocation { Path = P("Rechnungen") });
            (_, gaps) = await Run(Engine(ix), Q("Musterstadt", where: SearchWhere.AllLocations));
            Assert.Contains(gaps.Problems, p => p.Contains(P("Rechnungen")));

            (_, gaps) = await Run(Engine(ix), Q("Musterstadt", folders: [P("Briefe")]));   // berührt den inneren Suchort nicht
            Assert.Empty(gaps.Problems);
        }

        /// <summary>Final-Review I1: ein nicht erreichbarer innerer Suchort macht das Ergebnis aus dem Index unvollständig.</summary>
        [Fact]
        public async Task Engine_NestedRootUnreachable_Noted()
        {
            MemIndex ix = Index();
            ix.Roots.Add(new IndexRoot(P("Rechnungen"), [], true, false, 0, 0, 0));
            (Hits hits, SearchGaps gaps) = await Run(Engine(ix), Q("Musterstadt"));
            Assert.Equal(3, hits.All.Count);
            Assert.Contains(gaps.Problems, p => p.Contains(P("Rechnungen")) && p.Contains("nicht erreichbar"));

            (_, gaps) = await Run(Engine(ix), Q("Musterstadt", folders: [P("Briefe")]));   // berührt den inneren Suchort nicht
            Assert.Empty(gaps.Problems);
        }

        /// <summary>S4-R28 (2): „Everything für die Namenssuche verwenden“ aus – Everything wird nie gefragt, der Ort wird selbst durchlaufen.</summary>
        [Fact]
        public async Task Engine_Everything_SettingOff_NeverAsked()
        {
            string a = FsPath.Combine(Lokal, "a.pdf"), b = FsPath.Combine(Lokal, "b.pdf");
            File(Lokal, F("a.pdf"));
            File(Lokal, F("b.pdf"));
            SyncFs();
            _settings.UseEverything = false;
            var everything = new FakeEverything(true, a);                               // kennte b nicht
            (Hits hits, SearchGaps gaps) = await Run(Engine(Index(), everything), Q("", "*.pdf", folders: [Lokal]));
            Assert.Equal(new[] { a, b }, hits.Paths);
            Assert.Empty(everything.Patterns);
            Assert.False(gaps.UsedEverything);
            Assert.Empty(gaps.EverythingMismatch);
        }

        /// <summary>I3: kennt Everything den Ordner nicht (z. B. Netzlaufwerk), wird durchlaufen – eine leere Antwort wäre still falsch.</summary>
        [Fact]
        public async Task Engine_Everything_FolderNotCovered_Walked()
        {
            string a = FsPath.Combine(Lokal, "a.pdf"), b = FsPath.Combine(Lokal, "b.pdf");
            File(Lokal, F("a.pdf"), Text(true, "x"));
            File(Lokal, F("b.pdf"), Text(true, "y"));
            SyncFs();
            var everything = new FakeEverything(true) { Covered = dir => !dir.StartsWith(Lokal, StringComparison.OrdinalIgnoreCase) };
            (Hits hits, SearchGaps gaps) = await Run(Engine(Index(), everything), Q("", "*.pdf", folders: [Lokal]));
            Assert.Equal(new[] { a, b }, hits.Paths);
            Assert.Empty(everything.Patterns);
            Assert.Equal(0, gaps.Count);
        }

        /// <summary>I3: ein nicht erreichbarer Ordner wird auch mit Everything als Lücke gemeldet.</summary>
        [Fact]
        public async Task Engine_Everything_ScopeUnreachable_Gap()
        {
            var everything = new FakeEverything(true);
            (Hits hits, SearchGaps gaps) = await Run(Engine(Index(), everything), Q("", "*.pdf", folders: [Lokal]));
            Assert.Empty(hits.All);
            Assert.Equal(new[] { Lokal }, gaps.ByReason[GapReason.Unreachable]);
        }

        /// <summary>I3: mehrere Muster („*.pdf;*.docx“) gehen einzeln an Everything; „*.*“ heißt alles.</summary>
        [Fact]
        public async Task Engine_Everything_SemicolonPatterns_OneQueryEach()
        {
            string a = FsPath.Combine(Lokal, "a.pdf"), b = FsPath.Combine(Lokal, "b.docx"), c = FsPath.Combine(Lokal, "c.txt"), d = FsPath.Combine(Lokal, "Liesmich");
            File(Lokal, F("a.pdf"));
            File(Lokal, F("b.docx"));
            File(Lokal, F("c.txt"));
            File(Lokal, F("Liesmich"));
            SyncFs();
            var everything = new FakeEverything(true, a, b, c, d);
            (Hits hits, _) = await Run(Engine(Index(), everything), Q("", " *.pdf ; *.docx;", folders: [Lokal]));
            Assert.Equal(new[] { a, b }, hits.Paths);
            Assert.Equal(new[] { "*.pdf", "*.docx" }, everything.Patterns);

            var all = new FakeEverything(true, a, b, c, d);
            (hits, _) = await Run(Engine(Index(), all), Q("", "*.*", folders: [Lokal]));
            Assert.Equal(new[] { a, b, c, d }, hits.Paths);
            Assert.Equal(new[] { "*" }, all.Patterns);
        }

        /// <summary>M3: Everything-Treffer in versteckten Ordnern zählen nicht (wie Durchlauf und Index).</summary>
        [Fact]
        public async Task Engine_Everything_SkipsHiddenFolders()
        {
            string a = FsPath.Combine(Lokal, "a.pdf"), x = FsPath.Combine(FsPath.Combine(FsPath.Combine(Lokal, "Versteckt"), "Tief"), "x.pdf");
            _dirFlags[FsPath.Combine(Lokal, "Versteckt")] = e => e.IsHidden = true;
            File(Lokal, F("a.pdf"));
            File(FsPath.Combine(FsPath.Combine(Lokal, "Versteckt"), "Tief"), F("x.pdf"));
            SyncFs();
            (Hits hits, _) = await Run(Engine(Index(), new FakeEverything(true, a, x)), Q("", "*.pdf", folders: [Lokal]));
            Assert.Equal(new[] { a }, hits.Paths);
            (hits, _) = await Run(Engine(Index(), new FakeEverything(false)), Q("", "*.pdf", folders: [Lokal]));
            Assert.Equal(new[] { a }, hits.Paths);                                    // gleich wie der Durchlauf
        }

        /// <summary>M3: hängt das Abfragen eines Everything-Treffers, gilt der Ort nach der Wartezeit als nicht erreichbar; Gefundenes bleibt.</summary>
        [Fact]
        public async Task Engine_Everything_HangingStat_UnreachableAfterTimeout()
        {
            string a = FsPath.Combine(Lokal, "a.pdf"), b = FsPath.Combine(Lokal, "b.pdf");
            File(Lokal, F("a.pdf"));
            File(Lokal, F("b.pdf"));
            SyncFs();
            var clock = new FakeClock(March) { HoldDelays = true };
            using FakeFileSystem.StatBlock hang = _fs.BlockStat(b);
            var engine = new SearchEngine(_fs, () => null, _pool, new FakeEverything(true, a, b), () => _settings, clock);
            var hits = new Hits();
            var gaps = new SearchGaps();
            Task run = engine.RunAsync(Q("", "*.pdf", folders: [Lokal]), hits.Add, gaps, Ct);
            await Until(() => hang.Entered.IsSet && hits.All.Count == 1, "a gefunden, b hängt");
            for (int i = 0; i < 5 && !run.IsCompleted; i++)
            {
                await Until(() => run.IsCompleted || clock.Waiting(SearchEngine.ScopeTimeout) == 1, "Wartezeit");
                if (!run.IsCompleted) clock.Advance(SearchEngine.ScopeTimeout);
            }
            await run.WaitAsync(Wait, Ct);
            Assert.Equal(new[] { a }, hits.Paths);
            Assert.Equal(new[] { Lokal }, gaps.ByReason[GapReason.Unreachable]);
        }

        /// <summary>
        /// Probe (S4-R28 (3)): fehlt Everything auf der obersten Ebene des Ortes etwas (z. B. eine versteckte Datei, die Everything nicht erfasst),
        /// wird der Ort durchlaufen – vollständig, ohne Doppelte; vermerkt, aber kein „unvollständig“.
        /// </summary>
        [Fact]
        public async Task Engine_Everything_TopLevelDiffers_WalkedAndNoted()
        {
            string a = FsPath.Combine(Lokal, "a.pdf"), b = FsPath.Combine(Lokal, "b.pdf");
            File(Lokal, F("a.pdf"));
            File(Lokal, F("b.pdf", attrs: FileAttributes.Archive | FileAttributes.Hidden));
            SyncFs();
            var everything = new FakeEverything(true, a);
            (Hits hits, SearchGaps gaps) = await Run(Engine(Index(), everything), Q("", "*.pdf", folders: [Lokal]));
            Assert.Equal(new[] { a, b }, hits.Paths);
            Assert.Equal(new[] { Lokal }, gaps.EverythingMismatch);
            Assert.False(gaps.UsedEverything);   // S4-R28: der Ort wurde durchlaufen, Everything gab hier keine Namen
            Assert.Equal(0, gaps.Count);
            Assert.Empty(gaps.Problems);
            Assert.NotEmpty(everything.Patterns);
        }

        /// <summary>Probe: stimmt die oberste Ebene, beantwortet Everything den Ort (tiefer wird nicht verglichen) – nichts vermerkt.</summary>
        [Fact]
        public async Task Engine_Everything_TopLevelSame_EverythingAnswers()
        {
            string a = FsPath.Combine(Lokal, "a.pdf"), gone = FsPath.Combine(Lokal, "geloescht.pdf");
            File(Lokal, F("a.pdf"));
            File(Lokal, F("c.txt"));
            File(FsPath.Combine(Lokal, "Unter"), F("t.pdf"));
            SyncFs();
            var everything = new FakeEverything(true, a, gone);                         // Unter\t.pdf fehlt; geloescht.pdf gibt es nicht mehr
            (Hits hits, SearchGaps gaps) = await Run(Engine(Index(), everything), Q("", "*.pdf", folders: [Lokal]));
            Assert.Equal(new[] { a }, hits.Paths);
            Assert.Empty(gaps.EverythingMismatch);
            Assert.True(gaps.UsedEverything);    // S4-R28: die Kopfzeile sagt „Namen über Everything“
        }

        /// <summary>
        /// Leistung (Konzept 5.8, Task 15): eine Inhaltssuche zählt nicht die Dateien der Suchorte (Roots/RootOf mit Zählern) und zählt nicht
        /// alle Dateien des Ortes auf (FilesUnder) – sie geht von den Kandidaten aus (FTS5) und holt nur diese blockweise. Das gilt auch
        /// für ein kurzes Wort (alle Dateien mit Text als Kandidaten). Nur eine Namenssuche braucht die Aufzählung.
        /// </summary>
        [Fact]
        public async Task Engine_Index_ContentSearch_UsesCandidatesNotFullListing()
        {
            for (int i = 0; i < 40; i++) File(P("Viele"), F("Dok" + i.ToString("D3") + ".pdf"), Text(true, "Musterstadt Nummer " + i + " zu"));
            File(P("Viele"), F("Fremd.pdf"), Text(true, "Anderes"));
            SyncFs();
            MemIndex ix = Index();

            (Hits hits, _) = await Run(Engine(ix), Q("Musterstadt"));
            Assert.Equal(40, hits.All.Count(h => h.Path.Contains("Dok", StringComparison.Ordinal)));
            Assert.Equal(0, ix.FilesUnderCalls);
            Assert.True(ix.ByIdsCalls > 0);

            (hits, _) = await Run(Engine(ix), Q("zu"));                       // nur ein kurzes Wort: alle Dateien mit Text, trotzdem blockweise
            Assert.Equal(1, ix.AllTextCalls);
            Assert.Equal(0, ix.FilesUnderCalls);
            Assert.Equal(40, hits.All.Count(h => h.Path.Contains("Dok", StringComparison.Ordinal)));

            (hits, _) = await Run(Engine(ix), Q("", "Dok00*"));              // nur der Name: die Aufzählung ist nötig
            Assert.True(ix.FilesUnderCalls > 0);
        }

        /// <summary>
        /// Prüfung Task 15 (Minor 5): die Lückenabfrage beginnt vor der Kandidatenabfrage – eine Datei, die dazwischen fertig gelesen wird, ist so
        /// höchstens Lücke und Treffer, nie keins von beiden; die Lücke wird trotzdem gemeldet.
        /// </summary>
        [Fact]
        public async Task Engine_Index_ContentSearch_GapScanStartsBeforeCandidates()
        {
            File(P("A"), F("Quittung.pdf"), Text(true, "die Quittung"));
            File(P("A"), F("Scan_A.pdf"), NoText(TextState.NoTextLayer));
            SyncFs();
            MemIndex ix = Index();

            (Hits hits, SearchGaps gaps) = await Run(Engine(ix), Q("Quittung"));
            Assert.Single(hits.All);
            Assert.True(gaps.Any(GapReason.NoTextLayer, p => p.EndsWith("Scan_A.pdf", StringComparison.Ordinal)));
            Assert.Equal(new[] { "gaps", "fts" }, ix.Calls.Where(c => c is "gaps" or "fts").ToArray());
        }

        /// <summary>
        /// Prüfung Task 15 (Minor 3): filtern die Merkmale die ersten Blöcke ganz heraus, wachsen die Blöcke trotzdem – nach dem ersten kleinen Block
        /// kommen große, nicht hunderte kleine Abfragen.
        /// </summary>
        [Fact]
        public async Task Engine_Index_ContentSearch_BlocksGrowEvenWhenFilteredEmpty()
        {
            for (int i = 0; i < 600; i++) File(P("Viele"), F("Dok" + i.ToString("D3") + ".pdf"), Text(true, "Musterstadt Nummer " + i));
            SyncFs();
            MemIndex ix = Index();

            (Hits hits, _) = await Run(Engine(ix), Q("Musterstadt", "Dok59*"));
            Assert.Equal(10, hits.All.Count);
            Assert.InRange(ix.ByIdsCalls, 1, 5);    // 16 + 200 + 200 + 184, nicht 600 / 16
        }

        /// <summary>
        /// M1: die ersten Treffer aus dem Index kommen, bevor die Aufzählung des Ortes fertig ist; der Text der Kandidaten wird blockweise gelesen,
        /// nicht Datei für Datei.
        /// </summary>
        [Fact]
        public async Task Engine_Index_FirstHitsBeforeListingEnds_TextsInBatches()
        {
            for (int i = 0; i < 600; i++) File(P("Viele"), F("Dok" + i.ToString("D3") + ".pdf"), Text(true, "Musterstadt Nummer " + i));
            SyncFs();
            MemIndex ix = Index();
            ix.HoldAt = 3;    // der dritte Block der Kandidaten wartet
            try
            {
                var hits = new Hits();
                Task run = Engine(ix).RunAsync(Q("Musterstadt"), hits.Add, new SearchGaps(), Ct);
                await Until(() => hits.All.Count > 0, "erste Treffer vor dem Ende der Aufzählung");
                Assert.False(run.IsCompleted);
                ix.Hold.Set();
                await run.WaitAsync(Wait, Ct);
                Assert.Equal(603, hits.All.Count);
                Assert.Equal(0, ix.SingleCalls);
                Assert.InRange(ix.BatchCalls, 2, 20);
            }
            finally
            {
                ix.Hold.Set();
            }
        }

        /// <summary>M2: „alle Suchorte“ ohne Index beachtet auch die Ausschlüsse eines inneren Suchorts – gleiches Ergebnis wie mit Index.</summary>
        [Fact]
        public async Task Engine_AllLocations_NestedExclusions_SameWithoutIndex()
        {
            string alt = P("Rechnungen", "Alt");
            File(alt, F("Alt-1.pdf"), Text(true, "Musterstadt alt"));
            SyncFs();
            _settings.Locations.Add(new SearchLocation { Path = P("Rechnungen"), Excluded = [alt] });
            MemIndex ix = Index(R, true, true, alt);
            ix.Roots[0] = new IndexRoot(R, [], true, true, 0, 0, 0);
            ix.Roots.Add(new IndexRoot(P("Rechnungen"), [alt], true, true, 0, 0, 0));

            (Hits a, _) = await Run(Engine(ix), Q("Musterstadt", where: SearchWhere.AllLocations));
            (Hits b, _) = await Run(Engine(ix), Q("Musterstadt", where: SearchWhere.AllLocations, useIndex: false));
            Assert.Equal(Rows(a), Rows(b));
            Assert.DoesNotContain(FsPath.Combine(alt, "Alt-1.pdf"), b.Paths);
            Assert.Equal(3, b.All.Count);
        }

        /// <summary>M4: Lücken zählen jeden Pfad einmal – verglichen wie im Dateisystem (Groß/Klein, Trennzeichen am Ende).</summary>
        [Fact]
        public void Gaps_SamePathDifferentSpelling_CountedOnce()
        {
            var g = new SearchGaps(StringComparer.OrdinalIgnoreCase);
            g.Add(GapReason.Unreadable, P("Kaputt.pdf"));
            g.Add(GapReason.Unreadable, P("KAPUTT.PDF"));
            g.Add(GapReason.Unreachable, R + Path.DirectorySeparatorChar);
            g.Add(GapReason.Unreachable, R);
            Assert.Equal(2, g.Count);

            var source = new SearchSource(Engine(null), Q("x"), "x");
            source.Gaps.Add(GapReason.Unreadable, P("Kaputt.pdf"));
            source.Gaps.Add(GapReason.Unreadable, P("kaputt.pdf"));
            Assert.Equal(1, source.Gaps.Count);
        }

        /// <summary>M5: ein ausgeschlossener Unterordner, der sich nicht lesen lässt, ist „nicht lesbar“ – nicht „Ort nicht erreichbar“.</summary>
        [Fact]
        public async Task Engine_ExcludedSubfolderUnreadable_ReportedUnreadable()
        {
            File(P("Temp"), F("Entwurf.pdf"), Text(true, "Musterstadt"));
            SyncFs();
            _settings.Locations[0].Excluded.Add(P("Temp"));
            _fs.Fail(P("Temp"));
            (_, SearchGaps gaps) = await Run(Engine(Index(R, true, true, P("Temp"))), Q("Musterstadt"));
            Assert.Equal(new[] { P("Kaputt.pdf"), P("Temp") }, gaps.ByReason[GapReason.Unreadable].Order(StringComparer.OrdinalIgnoreCase));
            Assert.DoesNotContain(GapReason.Unreachable, gaps.ByReason.Keys);
        }

        // ---- Listenquelle ----

        /// <summary>
        /// Titel „Suche: …“, Ausgangsordner beim aktuellen Ordner (Spalte „Ordner“ relativ dazu), bei mehreren Orten keiner – dann beginnt die
        /// Spalte „Ordner“ mit dem Namen des Suchorts (für „Ordnerstruktur beibehalten“). Kopfzeilen-Angaben und Suchtext für F3.
        /// </summary>
        [Fact]
        public async Task Source_TitleBaseDirRelDir_MultiRoot()
        {
            File(Lokal, F("Angebot.pdf"), Text(true, "Rechnung für Musterstadt"));
            SyncFs();
            _settings.Locations.Add(new SearchLocation { Path = Lokal });

            var current = new SearchSource(Engine(Index()), Q("\"Nr. R-1043\" Musterstadt"), "\"Nr. R-1043\" Musterstadt");
            Assert.Equal("Suche: \"Nr. R-1043\" Musterstadt", current.Title);
            Assert.Equal(R, current.BaseDir);
            Assert.Equal(ListKind.Search, current.Kind);
            Assert.True(current.HasHits);
            Assert.Equal("Nr. R-1043", current.FindText);
            Assert.Equal("\"Nr. R-1043\" Musterstadt", current.Query.Text);
            var sink = new Collect();
            await current.RunAsync(sink, Ct);
            ListEntry one = sink.All.Single();
            Assert.Equal(P("Rechnungen"), one.Dir);
            Assert.Equal("Rechnungen", one.RelDir);
            Assert.NotNull(one.Hit);
            Assert.Null(one.Note);
            Assert.Null(sink.IncompleteReason);
            Assert.Equal(1, current.HitCount);
            Assert.True(current.UsedIndex);
            Assert.True(current.Elapsed > TimeSpan.Zero);

            var all = new SearchSource(Engine(Index()), Q("Musterstadt", where: SearchWhere.AllLocations), "Musterstadt");
            Assert.Null(all.BaseDir);
            sink = new Collect();
            await all.RunAsync(sink, Ct);
            Assert.Equal(new[] { FsPath.Combine("Archiv", "Briefe"), FsPath.Combine("Archiv", "Rechnungen"), FsPath.Combine("Archiv", "Rechnungen"), "Lokal" },
                sink.All.Select(e => e.RelDir!).Order(StringComparer.Ordinal).ToArray());
            Assert.Equal(4, all.HitCount);
            Assert.True(all.UsedIndex);                                              // Archiv mit, Lokal ohne Index

            var names = new SearchSource(Engine(Index()), Q("", "*.pdf", where: SearchWhere.MarkedFolders, folders: [P("Rechnungen"), Lokal]), "*.pdf");
            Assert.False(names.HasHits);
            Assert.Null(names.BaseDir);
            Assert.Null(names.FindText);
            Assert.Equal("Suche: *.pdf", names.Title);
            sink = new Collect();
            await names.RunAsync(sink, Ct);
            Assert.Equal(new[] { "Lokal", "Rechnungen", "Rechnungen" }, sink.All.Select(e => e.RelDir!).Order(StringComparer.Ordinal));

            // ein zweiter Lauf (Strg+R) fängt von vorn an
            await names.RunAsync(new Collect(), Ct);
            Assert.Equal(3, names.HitCount);
        }
    }
}
