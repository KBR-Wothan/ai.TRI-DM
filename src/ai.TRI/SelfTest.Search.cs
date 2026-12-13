using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    // Selbsttest „search“ (Konzept 5.8): Suche mit Index, flache Ansicht und Ordnervergleich bei 100.000 Dateien je Seite. Siehe SelfTest.
    public static partial class SelfTest
    {
        /// <summary>Messungen des Suchtests in der Reihenfolge der Ausgabe, mit fester Grenze in ms (Konzept 5.8).</summary>
        static readonly (string Name, int LimitMs)[] SearchLimits =
        {
            (@"indexFirst", 300), (@"indexAll", 1000), (@"flatLoad", 3000), (@"flatSort", 200), (@"flatFilter", 200), (@"compare", 10000),
        };

        // Der Suchbegriff der Messung „indexAll“ (kommt in fast jedem Dokument vor) und ein ganzes Wort mit 2 Zeichen, das zwischen den Wörtern jeder Seite steht (kein FTS5-Kandidat, alle
        // Dokumente mit Text werden blockweise gelesen): beide müssen jedes Dokument treffen, die langsamere zählt.
        const string LongTerm = @"vertrag";
        const string ShortTerm = @"zu";

        // Marke, die nur wenige Dokumente trifft (nur zur Information: die Grenzen gelten für die häufigen Begriffe oben).
        const string RareTerm = @"Az";

        static readonly string[] NonDocExts = @".jpg .png .xlsx .zip .mp4".Split(' ');

        const int MaxFolders = 100;
        const int FilesPerFolder = 1000;
        const int PagesPerDoc = 3;

        /// <summary>Jede fünfte Datei ist ein Dokument mit Text für den Index (20.000 von 100.000).</summary>
        const int DocEvery = 5;

        static readonly DateTime SameTime = new(2025, 1, 15, 12, 0, 0, DateTimeKind.Utc);

        /// <summary>
        /// Suchtest (siehe Klassenbeschreibung) über <paramref name="platform"/>: legt links (<c>links</c>) und rechts (<c>rechts</c>) die Dateien
        /// an und den Index in <c>_index</c>, misst und räumt wieder auf – auch bei einem Fehler. Der Ordner muss leer sein oder darf noch nicht
        /// existieren; gelöscht wird nur, was der Test selbst angelegt hat.
        /// </summary>
        public static int RunSearch(SelfTestRequest request, IPlatform platform)
        {
            IFileSystem fs = platform.Fs;
            string dir;
            try { dir = FsPath.Normalize(Path.GetFullPath(request.Dir ?? "")); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return Fail(ex.Message); }
            var layout = new SearchLayout(dir, request.Count);
            List<string> lines;
            int leftover = 0;
            bool created = false;
            try
            {
                FileEntry? existing = fs.Stat(dir);
                created = existing == null;
                if (existing is { IsDir: false }) return Fail(L.F("Kein Ordner: {0}", dir));
                if (existing != null && fs.Enumerate(dir, CancellationToken.None).Any()) return Fail(L.F("Der Ordner ist nicht leer: {0}", dir));
                if (created) fs.CreateDirectory(dir);
                try
                {
                    CreateTree(fs, layout);
                    lines = MeasureSearch(platform, layout);
                }
                finally
                {
                    leftover = CleanUpTree(fs, layout);
                    if (created && leftover == 0) DeleteDirQuietly(fs, dir);
                }
            }
            catch (FsException ex) { return Fail(ex.Message); }
            catch (InvalidOperationException ex) { return Fail(ex.Message); }
            catch (Microsoft.Data.Sqlite.SqliteException ex) { return Fail(ex.Message); }
            catch (IOException ex) { return Fail(ex.Message); }

            if (!Write(request, lines)) return ErrorExit;
            if (leftover > 0) return Fail(L.F("{0} Testdateien ließen sich nicht löschen: {1}", leftover, dir));
            return lines.Count(l => !l.EndsWith(" ok", StringComparison.Ordinal));
        }

        /// <summary>Die Anordnung der Testdaten: Ordner (bis 100 à 1.000 Dateien), Namen und Pfade links, rechts und des Index.</summary>
        sealed class SearchLayout
        {
            public readonly string Dir, Left, Right, IndexDir;
            public readonly int Count, Folders;
            public readonly string[] FolderNames;

            public SearchLayout(string dir, int count)
            {
                Dir = dir;
                Left = FsPath.Combine(dir, @"links");
                Right = FsPath.Combine(dir, @"rechts");
                IndexDir = FsPath.Combine(dir, @"_index");
                Count = count;
                Folders = Math.Clamp(count / FilesPerFolder, 1, MaxFolders);
                FolderNames = Enumerable.Range(1, Folders).Select(i => @"Ordner " + i.ToString(@"000", CultureInfo.InvariantCulture)).ToArray();
            }

            /// <summary>Zahl der Dokumente (Dateien mit Text für den Index).</summary>
            public int Docs => (Count + DocEvery - 1) / DocEvery;

            public string FolderOf(int i) => FolderNames[i % Folders];

            public string NameOf(int i)
            {
                string ext = i % DocEvery == 0 ? (i / DocEvery % 2 == 0 ? @".pdf" : @".docx") : NonDocExts[i % NonDocExts.Length];
                return Words[i % Words.Length] + " " + (i + 1).ToString(CultureInfo.InvariantCulture) + ext;
            }

            public string PathOf(string root, int i) => FsPath.Combine(FsPath.Combine(root, FolderOf(i)), NameOf(i));

            /// <summary>Text je Seite eines Dokuments: je Seite sechs der acht Wörter in wechselnder Folge, mehrfach wiederholt.</summary>
            public static string[] PagesOf(int doc)
            {
                var pages = new string[PagesPerDoc];
                for (int p = 0; p < PagesPerDoc; p++)
                {
                    var words = new string[6];
                    for (int k = 0; k < words.Length; k++) words[k] = Words[(doc + p + k) % Words.Length];
                    pages[p] = string.Join(@" " + ShortTerm + @" ", Enumerable.Repeat(string.Join(' ', words), 10));
                    if (p == 0) pages[p] += @" " + RareTerm + doc.ToString(@"00000", CultureInfo.InvariantCulture);   // eine seltene Marke je Dokument
                }
                return pages;
            }
        }

        static void CreateTree(IFileSystem fs, SearchLayout t)
        {
            foreach (string root in new[] { t.Left, t.Right })
            {
                fs.CreateDirectory(root);
                foreach (string f in t.FolderNames) fs.CreateDirectory(FsPath.Combine(root, f));
            }
            try
            {
                Parallel.For(0, t.Count, i =>
                {
                    foreach (string root in new[] { t.Left, t.Right })
                    {
                        string path = t.PathOf(root, i);
                        fs.CreateFile(path);
                        fs.SetMetadata(path, SameTime, SameTime, null);   // links und rechts gleiche Zeit: der Vergleich findet alles gleich
                    }
                });
            }
            catch (AggregateException ex) when (ex.InnerExceptions.OfType<FsException>().FirstOrDefault() is { } first) { throw first; }
        }

        static List<string> MeasureSearch(IPlatform platform, SearchLayout t)
        {
            IFileSystem fs = platform.Fs;
            var times = new Dictionary<string, TimeSpan>(StringComparer.Ordinal);
            var sw = new Stopwatch();

            // ---- Index (nur in diesem Test: eigener Ordner, nie der des Nutzers) ----
            var place = new IndexPlace(t.IndexDir, false);
            using (IndexStore store = IndexStore.Open(place, fs, writer: true, out _)
                ?? throw new InvalidOperationException(L.T("Der Suchindex des Tests ließ sich nicht öffnen.")))
            {
                sw.Restart();
                BuildIndex(store, t);
                TimeSpan built = sw.Elapsed;

                var settings = new SearchSettings { Locations = [new SearchLocation { Path = t.Left }] };
                var engine = new SearchEngine(fs, () => store, null, null, () => settings);
                var queryTimes = new List<(TimeSpan First, TimeSpan Whole)>();
                foreach (string term in new[] { LongTerm, ShortTerm })
                {
                    (TimeSpan f, TimeSpan whole, int hits) = RunQuery(engine, term);
                    if (hits != t.Docs)
                        throw new InvalidOperationException(L.F("Die Suche nach {0} fand {1} statt {2} Treffer.", term, hits, t.Docs));
                    queryTimes.Add((f, whole));
                }
                times[@"indexFirst"] = queryTimes[0].First;
                times[@"indexAll"] = Max(queryTimes[0].Whole, queryTimes[1].Whole);
                // zur Information: eine seltene Marke (zehn Dokumente) und die reine FTS5-Abfrage des häufigen Begriffs
                (TimeSpan rf, TimeSpan rwhole, int rhits) = RunQuery(engine, RareTerm + "0000");
                var fts = Stopwatch.StartNew();
                int candidates = store.FilesContaining(LongTerm, Array.Empty<string>(), CancellationToken.None).Count;
                TimeSpan ftsTime = fts.Elapsed;
                Console.Error.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    @"info: rare {0}: {1} hits, first {2} ms, whole {3} ms; FilesContaining({4}) = {5} candidates in {6} ms",
                    RareTerm + "0000", rhits, (long)rf.TotalMilliseconds, (long)rwhole.TotalMilliseconds, LongTerm, candidates, (long)ftsTime.TotalMilliseconds));
                // zur Information: wohin die Zeit geht – die Zähler der Suchorte und das bloße Aufzählen aller Dateien des Index
                var part = Stopwatch.StartNew();
                _ = store.Roots();
                TimeSpan rootsTime = part.Elapsed;
                part.Restart();
                int enumerated = store.FilesUnder(t.Left, CancellationToken.None).Count();
                TimeSpan enumTime = part.Elapsed;
                Console.Error.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    @"info: Roots() {0} ms; FilesUnder = {1} files in {2} ms",
                    (long)rootsTime.TotalMilliseconds, enumerated, (long)enumTime.TotalMilliseconds));
                part.Restart();
                int gapRows = store.FilesWithoutText(t.Left, CancellationToken.None).Count();
                TimeSpan gapTime = part.Elapsed;
                part.Restart();
                _ = store.RootStateOf(t.Left);
                _ = store.RootStates();
                TimeSpan statesTime = part.Elapsed;
                part.Restart();
                int allText = store.AllTextFiles(Array.Empty<string>(), CancellationToken.None).Count;
                TimeSpan allTextTime = part.Elapsed;
                Console.Error.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    @"info: FilesWithoutText {0} rows in {1} ms; RootStateOf+RootStates {2} ms; AllTextFiles {3} in {4} ms",
                    gapRows, (long)gapTime.TotalMilliseconds, (long)statesTime.TotalMilliseconds, allText, (long)allTextTime.TotalMilliseconds));
                long wal = FileLength(fs, FsPath.Combine(t.IndexDir, @"index.db-wal"));
                Console.Error.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    @"info: index built {0} ms; {1} files, {2} docs; {3}: first {4} ms, whole {5} ms; {6}: first {7} ms, whole {8} ms; wal {9} KB",
                    (long)built.TotalMilliseconds, t.Count, t.Docs, LongTerm, (long)queryTimes[0].First.TotalMilliseconds,
                    (long)queryTimes[0].Whole.TotalMilliseconds, ShortTerm, (long)queryTimes[1].First.TotalMilliseconds,
                    (long)queryTimes[1].Whole.TotalMilliseconds, wal / 1024));
            }

            // ---- flache Ansicht ----
            using (var tab = new PanelTab(platform, t.Left))
            {
                var source = new FlatSource(fs, t.Left, new WalkRules(true, Array.Empty<string>()));
                sw.Restart();
                tab.ShowListAsync(source).GetAwaiter().GetResult();
                times[@"flatLoad"] = sw.Elapsed;
                if (tab.State != LoadState.Idle || tab.Cancelled)
                    throw new InvalidOperationException(tab.Error ?? L.F("Der Testordner wurde nicht gelesen: {0}", t.Left));
                DirectoryView view = tab.View;
                if (view.Visible.Count != t.Count)
                    throw new InvalidOperationException(L.F("Der Testordner wurde nicht vollständig gelesen: {0} von {1} Einträgen", view.Visible.Count, t.Count));

                TimeSpan sort = TimeSpan.Zero, filter = TimeSpan.Zero;
                var sortTimes = new List<string>();
                foreach (SortKey k in new[] { SortKey.Ext, SortKey.Size, SortKey.Modified, SortKey.Name, SortKey.Folder })
                {
                    TimeSpan one = Time(() => view.SetSort(k));
                    sortTimes.Add(k + @" " + (long)one.TotalMilliseconds + @" ms");
                    sort = Max(sort, one);
                }
                Console.Error.WriteLine(@"info: flatSort " + string.Join(@", ", sortTimes));
                filter = Max(Time(() => view.SetFilter(FilterText)), Time(() => view.SetFilter("")));
                times[@"flatSort"] = sort;
                times[@"flatFilter"] = filter;
                if (view.Visible.Count != t.Count)
                    throw new InvalidOperationException(L.F("Der Testordner wurde nicht vollständig gelesen: {0} von {1} Einträgen", view.Visible.Count, t.Count));
            }

            // ---- Vergleich ohne Inhalt (Lesen beider Seiten, Paaren, Sortieren der Zeilen wie im Hintergrund der Ansicht) ----
            var options = new CompareOptions(true, true, false, false, Array.Empty<string>());
            var left = new FsCompareSide(fs, t.Left);
            var right = new FsCompareSide(fs, t.Right);
            sw.Restart();
            IReadOnlyList<CompareRow> rows = FolderCompare.RunAsync(left, right, options, null, null, CancellationToken.None).GetAwaiter().GetResult();
            IReadOnlyList<CompareRow> sorted = CompareList.Sort(rows);
            var list = new CompareList(left.Root, right.Root, options);
            list.Finish(CompareRunState.Done, sorted, null, sorted: true);
            _ = list.Lines.Count;
            times[@"compare"] = sw.Elapsed;
            if (list.CountOf(CompareState.Equal) != t.Count || list.Differences != 0)
                throw new InvalidOperationException(L.F("Der Vergleich fand {0} gleiche Dateien statt {1} und {2} Unterschiede.",
                    list.CountOf(CompareState.Equal), t.Count, list.Differences));

            return SearchLimits.Select(p => Line(p.Name, times[p.Name], p.LimitMs)).ToList();
        }

        static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

        /// <summary>Baut den Index wie der Indexer (Suchort links, Metadaten und Text je Dokument), aber ohne Leseprozess, in Stapeln.</summary>
        static void BuildIndex(IndexStore store, SearchLayout t)
        {
            store.AddRoot(t.Left, Array.Empty<string>());
            const int Batch = 5000;
            for (int from = 0; from < t.Count; from += Batch)
            {
                int to = Math.Min(from + Batch, t.Count);
                store.Batch(() =>
                {
                    for (int i = from; i < to; i++)
                    {
                        string path = t.PathOf(t.Left, i);
                        var entry = new FileEntry
                        {
                            Name = t.NameOf(i), Kind = EntryKind.File, Size = 1000 + i, ModifiedUtc = SameTime, CreatedUtc = SameTime,
                            Attributes = FileAttributes.Normal,
                        };
                        if (store.UpsertMeta(path, entry))
                            store.SetText(path, new IndexText(SearchLayout.PagesOf(i / DocEvery), true, false, TextState.Indexed, null), null, false, entry);
                    }
                });
            }
            store.SetRootState(t.Left, complete: true, reachable: true);
        }

        /// <summary>Führt eine Suche über alle Suchorte aus und misst die Zeit bis zum ersten Block und bis zum Ende; liefert auch die Zahl der Treffer.</summary>
        static (TimeSpan First, TimeSpan Whole, int Hits) RunQuery(SearchEngine engine, string text)
        {
            var q = new SearchQuery(text, "", NameMode.Pattern, null, 0, SearchWhere.AllLocations, Array.Empty<string>(), true);
            var gaps = new SearchGaps();
            int hits = 0;
            var firstAt = TimeSpan.Zero;
            var sw = Stopwatch.StartNew();
            engine.RunAsync(q, chunk =>
            {
                if (firstAt == TimeSpan.Zero && chunk.Count > 0) firstAt = sw.Elapsed;
                hits += chunk.Count;
            }, gaps, CancellationToken.None).GetAwaiter().GetResult();
            return (firstAt, sw.Elapsed, hits);
        }

        static long FileLength(IFileSystem fs, string path)
        {
            try { return fs.Stat(path)?.Size ?? 0; }
            catch (FsException) { return 0; }
        }

        /// <summary>
        /// Löscht die Testdaten: die Dateien (nur diese Namen), dann die Ordner, den Index (eigener Ordner <c>_index</c> samt Inhalt) und die
        /// beiden Seiten. Eine kurz gesperrte Datei wird noch zweimal versucht. Liefert die Zahl der Dateien, die liegen blieben.
        /// </summary>
        static int CleanUpTree(IFileSystem fs, SearchLayout t)
        {
            int left = 0;
            foreach (string root in new[] { t.Left, t.Right })
            {
                if (fs.Stat(root) == null) continue;
                IEnumerable<int> pending = Enumerable.Range(0, t.Count);
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    var failed = new ConcurrentBag<int>();
                    Parallel.ForEach(pending, i =>
                    {
                        try { fs.DeleteFile(t.PathOf(root, i)); }
                        catch (FsException ex) when (ex.Error == FsError.NotFound) { }
                        catch (FsException) { failed.Add(i); }
                    });
                    left += attempt == 2 ? failed.Count : 0;
                    if (failed.IsEmpty) break;
                    pending = failed.ToArray();
                    Thread.Sleep(200);
                }
                foreach (string f in t.FolderNames) DeleteDirQuietly(fs, FsPath.Combine(root, f));
                DeleteDirQuietly(fs, root);
            }
            left += RemoveOwnTree(fs, t.IndexDir);
            return left;
        }

        /// <summary>Entfernt einen vom Test selbst angelegten Ordner mit allem darin (Index: Datenbank, -wal, -shm, Ocr); liefert die Zahl der Dateien, die liegen blieben.</summary>
        static int RemoveOwnTree(IFileSystem fs, string dir)
        {
            if (fs.Stat(dir) is not { IsDir: true }) return 0;
            int left = 0;
            foreach (FileEntry e in fs.Enumerate(dir, CancellationToken.None).ToList())
            {
                string path = FsPath.Combine(dir, e.Name);
                if (e.IsDir) left += RemoveOwnTree(fs, path);
                else
                {
                    for (int attempt = 0; ; attempt++)
                    {
                        try { fs.DeleteFile(path); break; }
                        catch (FsException) when (attempt < 2) { Thread.Sleep(200); }
                        catch (FsException) { left++; break; }
                    }
                }
            }
            if (left == 0) DeleteDirQuietly(fs, dir);
            return left;
        }

        static void DeleteDirQuietly(IFileSystem fs, string dir)
        {
            try { fs.DeleteEmptyDirectory(dir); }
            catch (FsException ex) { Console.Error.WriteLine(ex.Message); }
        }
    }
}
