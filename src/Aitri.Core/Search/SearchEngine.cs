using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Der Suchlauf (Konzept 5.3), oberflächenfrei. Je Ort der Suche (<see cref="SearchWhere"/>; verschachtelte Orte nur einmal):
    /// <list type="bullet">
    /// <item><b>Mit Index</b> (Schalter an, der Ort liegt in einem Suchort und der Indexer betritt ihn – nicht versteckt, kein Link, auch kein Ordner
    /// darüber, I1 –, Typ nicht „Ordner“ – F5): Kandidaten über FTS5 (je Wort ab 3 Zeichen <see cref="ISearchIndex.FilesContaining"/>, eine
    /// Phrase in ihre Wörter geteilt und UND-verknüpft – F3; nur kurze Wörter: <see cref="ISearchIndex.AllTextFiles"/>), Merkmale über die
    /// gespeicherten Angaben vorgefiltert, dann der Text der Kandidaten blockweise gelesen (M1: erste Treffer schon während der Aufzählung) und mit
    /// <see cref="TextMatcher"/> geprüft. Im aktuellen bzw. markierten Ordner werden Unterordner, die der Suchort ausschließt, zusätzlich ohne Index
    /// durchsucht. Treffer aus nicht erreichbaren Suchorten werden gezeigt und gekennzeichnet; ist ein berührter Suchort (auch ein innerer, I2)
    /// noch im Aufbau, gilt das Ergebnis als unvollständig.</item>
    /// <item><b>Ohne Index</b>: <see cref="TreeWalker"/> (Regeln wie der Index, auch die Ausschlüsse innerer Suchorte – M2), Kandidaten nach
    /// Merkmalen vorgefiltert, Dokumente über den <see cref="ReaderPool"/> (<c>interactive</c>), dann <see cref="TextMatcher"/> – dasselbe Ergebnis
    /// wie mit Index. Läuft Everything, kennt es den Ort (I3) und gibt es ein Namensmuster, beantwortet Everything die Namenssuche (je Muster eine
    /// Anfrage; Treffer in übersprungenen Ordnern zählen nicht – M3). Kommt das Lesen eines Ortes (Durchlauf oder Everything)
    /// <see cref="ScopeTimeout"/> lang nicht weiter, gilt er als nicht erreichbar (Lücke), und die Suche geht weiter.</item>
    /// </list>
    /// Index und Einstellungen werden je Lauf einmal geholt (F1). Fällt der Index mitten im Lauf weg (entsorgt, nicht lesbar), geht es für den Rest
    /// ohne Index weiter – das Ergebnis gilt dann nie als vollständig (<see cref="SearchGaps.Problems"/>). Treffer kommen stückweise (spätestens
    /// alle <see cref="FlushInterval"/>), jeder Pfad einmal; ein Abbruch wirkt sofort – auch wenn ein Ordner hängt –, Gefundenes bleibt.
    /// </summary>
    public sealed class SearchEngine
    {
        /// <summary>Kommt das Lesen eines Ortes so lange nicht weiter, gilt er als nicht erreichbar (Review Focus 2).</summary>
        public static readonly TimeSpan ScopeTimeout = TimeSpan.FromSeconds(10);

        /// <summary>Ein neuer Treffer erscheint sofort, wenn der letzte Block so lange her ist …</summary>
        public static readonly TimeSpan FlushAfter = TimeSpan.FromMilliseconds(50);

        /// <summary>… sonst spätestens nach dieser Zeit (auch wenn das Lesen gerade stockt).</summary>
        public static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(100);

        /// <summary>Höchstens so viele Treffer je Block.</summary>
        public const int ChunkSize = 500;

        /// <summary>So viele Dokumente liest die Suche ohne Index gleichzeitig (der <see cref="ReaderPool"/> begrenzt die Leseprozesse).</summary>
        const int Parallel = 2;

        readonly IFileSystem _fs;
        readonly Func<ISearchIndex?> _index;
        readonly ReaderPool? _readers;
        readonly IEverything? _everything;
        readonly Func<SearchSettings> _settings;
        readonly IClock _clock;
        readonly Func<OcrStore?>? _ocr;

        /// <param name="ocr">Der Speicher der erkannten Texte (je Lauf geholt); null = keiner. Damit werden Scans, bei denen die Erkennung ohne Ergebnis blieb, als <see cref="GapReason.NoTextFound"/> genannt.</param>
        /// <param name="index">Der Index, je Lauf einmal geholt (F1: er kann wechseln); null = keiner.</param>
        /// <param name="readers">Die Leseprozesse für Dokumenttext; null = keine (Inhaltssuche ohne Index meldet das).</param>
        /// <param name="settings">Die Sucheinstellungen (Suchorte, versteckte Ordner), je Lauf einmal geholt.</param>
        /// <param name="clock">Die Uhr für <see cref="ScopeTimeout"/> (Tests treiben sie); Vorgabe die des Rechners.</param>
        public SearchEngine(IFileSystem fs, Func<ISearchIndex?> index, ReaderPool? readers, IEverything? everything, Func<SearchSettings> settings,
            IClock? clock = null, Func<OcrStore?>? ocr = null)
        {
            ArgumentNullException.ThrowIfNull(fs);
            ArgumentNullException.ThrowIfNull(index);
            ArgumentNullException.ThrowIfNull(settings);
            _fs = fs;
            _index = index;
            _readers = readers;
            _everything = everything;
            _settings = settings;
            _clock = clock ?? SystemClock.Instance;
            _ocr = ocr;
        }

        /// <summary>Vergleich von Pfaden (wie das Dateisystem).</summary>
        internal StringComparer NameComparer => _fs.NameComparer;

        /// <summary>
        /// Sucht im Hintergrund; Treffer gehen stückweise an <paramref name="onHits"/> (nie zwei Aufrufe zugleich), Lücken und Hinweise an
        /// <paramref name="gaps"/>. Abbruch über <paramref name="ct"/> wirft <see cref="OperationCanceledException"/>, sofort; was bis dahin
        /// gefunden war, ist geliefert. Kann die Suche so nicht laufen (ungültiger oder zu langsamer regulärer Ausdruck):
        /// <see cref="SearchAbortedException"/> mit dem Grund.
        /// </summary>
        public async Task RunAsync(SearchQuery q, Action<IReadOnlyList<SearchHit>> onHits, SearchGaps gaps, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(q);
            ArgumentNullException.ThrowIfNull(onHits);
            ArgumentNullException.ThrowIfNull(gaps);
            if (q.Validate() is { } problem) throw new SearchAbortedException(problem);
            ct.ThrowIfCancellationRequested();
            var run = new Run(this, q, onHits, gaps, ct);
            Task work = Task.Run(run.ExecuteAsync, CancellationToken.None);
            try
            {
                // ein hängender Ordner (nicht abbrechbar) hält den Abbruch nicht auf: der Lauf wird zurückgelassen und liefert nichts mehr
                await work.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Observe(work);
                throw;
            }
            finally
            {
                run.Close();
            }
        }

        static void Observe(Task t) => OwnThread.Observe(t);

        /// <summary>Eine Arbeit auf einem eigenen Thread (ein hängendes Dateisystem blockiert keinen Thread des Pools).</summary>
        static Task<T> OnThread<T>(Func<T> work, string name) => OwnThread.Run(work, name);

        static bool IsFsError(Exception x) => x is FsException or IOException or UnauthorizedAccessException;

        /// <summary>Ein Ort der Suche: Ordner, darunter ausgeschlossene Ordner (nur bei Suchorten), ist er ein Suchort der Einstellungen.</summary>
        sealed record Scope(string Path, IReadOnlyList<string> Excluded, bool Location);

        /// <summary>Ein Lauf: Zustand und Ablauf.</summary>
        sealed class Run
        {
            readonly SearchEngine _e;
            readonly SearchQuery _q;
            readonly Action<IReadOnlyList<SearchHit>> _onHits;
            readonly SearchGaps _gaps;
            readonly CancellationToken _ct;
            readonly StringComparer _cmp;
            readonly TextQuery _text;
            readonly bool _content, _folders;
            readonly Regex? _regex;

            readonly object _gate = new();
            readonly HashSet<string> _delivered;
            readonly Stopwatch _sinceFlush = Stopwatch.StartNew();
            readonly Timer _timer;
            List<SearchHit> _buffer = [];
            volatile bool _open = true;

            SearchSettings _settings = new();
            ISearchIndex? _index;
            OcrStore? _ocrStore;
            IReadOnlyList<IndexRoot> _roots = [];
            bool? _everythingRunning;
            int _readerBroken;

            public Run(SearchEngine e, SearchQuery q, Action<IReadOnlyList<SearchHit>> onHits, SearchGaps gaps, CancellationToken ct)
            {
                _e = e;
                _q = q;
                _onHits = onHits;
                _gaps = gaps;
                _ct = ct;
                _cmp = e._fs.NameComparer;
                _text = TextQuery.Parse(q.Text ?? "", L.Current);
                _content = !_text.IsEmpty;
                _folders = q.Criteria?.FoldersOnly == true;
                _regex = q.NameMode == NameMode.Regex && !string.IsNullOrEmpty(q.Name) ? q.NameRegex() : null;
                _delivered = new HashSet<string>(_cmp);
                _timer = new Timer(_ =>
                {
                    lock (_gate) Flush();
                }, null, FlushInterval, FlushInterval);
            }

            public async Task ExecuteAsync()
            {
                _settings = _e._settings() ?? new SearchSettings();   // F1: einmal je Lauf
                _index = _q.UseIndex ? _e._index() : null;
                _ocrStore = _e._ocr?.Invoke();
                foreach (Scope s in Scopes())
                {
                    _ct.ThrowIfCancellationRequested();
                    await SearchAsync(s).ConfigureAwait(false);
                }
                lock (_gate) Flush();
            }

            /// <summary>Am Ende (auch nach Abbruch): der Rest erscheint noch, danach liefert der Lauf nichts mehr.</summary>
            public void Close()
            {
                _timer.Dispose();
                lock (_gate)
                {
                    Flush();
                    _open = false;
                }
            }

            // ------------------------------------------------------------ Ergebnis

            void Hit(string path, FileEntry e, Snippet? snippet, bool unreachable, string scope)
            {
                lock (_gate)
                {
                    if (!_open || !_delivered.Add(path)) return;
                    _buffer.Add(new SearchHit(path, e, snippet, unreachable, scope));
                    if (_buffer.Count >= ChunkSize || _sinceFlush.Elapsed >= FlushAfter) Flush();
                }
            }

            /// <summary>Unter _gate.</summary>
            void Flush()
            {
                if (!_open || _buffer.Count == 0) return;
                List<SearchHit> chunk = _buffer;
                _buffer = [];
                _sinceFlush.Restart();
                _onHits(chunk);
            }

            void Gap(GapReason r, string path)
            {
                if (_open) _gaps.Add(r, path);
            }

            void Problem(string reason)
            {
                if (_open) _gaps.Problem(reason);
            }

            // ------------------------------------------------------------ Orte

            List<Scope> Scopes()
            {
                var raw = new List<Scope>();
                if (_q.Where == SearchWhere.AllLocations)
                {
                    foreach (SearchLocation l in _settings.Locations ?? [])
                        if (!string.IsNullOrWhiteSpace(l?.Path))
                            raw.Add(new Scope(FsPath.Normalize(l.Path), (l.Excluded ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(FsPath.Normalize).ToArray(),
                                true));
                    if (raw.Count == 0) Problem(L.T("Keine Suchorte eingerichtet – zuerst einen Suchort anlegen"));
                }
                else
                    foreach (string f in _q.Folders ?? [])
                        if (!string.IsNullOrWhiteSpace(f)) raw.Add(new Scope(FsPath.Normalize(f), [], false));

                // ein Ort, der in einem anderen liegt (und dort nicht ausgeschlossen ist), wird mit diesem durchsucht
                var cover = new int[raw.Count];
                for (int i = 0; i < raw.Count; i++)
                {
                    cover[i] = -1;
                    for (int j = 0; j < raw.Count && cover[i] < 0; j++)
                    {
                        Scope r = raw[j];
                        if (i == j || !FsPath.IsSameOrInside(r.Path, raw[i].Path, _cmp)) continue;
                        if (_cmp.Equals(r.Path, raw[i].Path) && j > i) continue;   // derselbe Ort: der erste bleibt
                        if (!r.Excluded.Any(x => FsPath.IsSameOrInside(x, raw[i].Path, _cmp))) cover[i] = j;
                    }
                }
                // M2: die Ausschlüsse eines umfassten Suchorts gelten im umfassenden weiter (wie im Index: dort ist dieser Teil nie gelesen)
                var excluded = new List<string>[raw.Count];
                for (int i = 0; i < raw.Count; i++) excluded[i] = [.. raw[i].Excluded];
                for (int i = 0; i < raw.Count; i++)
                {
                    if (cover[i] < 0) continue;
                    int keeper = cover[i];
                    for (int guard = 0; cover[keeper] >= 0 && guard < raw.Count; guard++) keeper = cover[keeper];
                    excluded[keeper].AddRange(raw[i].Excluded);
                }
                var result = new List<Scope>();
                for (int i = 0; i < raw.Count; i++)
                    if (cover[i] < 0) result.Add(raw[i] with { Excluded = excluded[i] });
                return result;
            }

            async Task SearchAsync(Scope s)
            {
                if (_index != null && !_folders)   // F5: der Index kennt nur Dateien – Ordner findet der Durchlauf
                {
                    IndexRoot? root = null;
                    try
                    {
                        root = _index.RootStateOf(s.Path);
                    }
                    catch (Exception x) when (IsIndexGone(x))
                    {
                        IndexGone(x);
                    }
                    if (root != null)
                    {
                        bool? enters = await IndexEntersAsync(s, root).ConfigureAwait(false);
                        if (enters == null)
                        {
                            Gap(GapReason.Unreachable, s.Path);   // M6: nach einmal ScopeTimeout, kein zweiter Versuch per Durchlauf
                            return;
                        }
                        if (enters.Value && FromIndex(s, root))
                        {
                            // im aktuellen bzw. markierten Ordner auch, was der Suchort ausschließt (bei „alle Suchorte“ gelten die Ausschlüsse)
                            if (!s.Location)
                                foreach (string x in root.Excluded)
                                    if (FsPath.IsSameOrInside(s.Path, x, _cmp) && !_cmp.Equals(FsPath.Normalize(x), s.Path))
                                        await WalkAsync(FsPath.Normalize(x), [], s.Path).ConfigureAwait(false);
                            return;
                        }
                    }
                }
                await WalkAsync(s.Path, s.Excluded, s.Path).ConfigureAwait(false);
            }

            /// <summary>
            /// I1: betritt der Indexer den aktuellen bzw. markierten Ordner überhaupt? Nicht, wenn er selbst oder ein Ordner zwischen Suchort und ihm
            /// versteckt, ein Systemordner, ein Papierkorb oder ein Link ist – dort hätte der Index nichts, das leere Ergebnis wäre still falsch: dann
            /// wird durchlaufen. Je Ordner ein Stat auf einem eigenen Thread unter dem Wächter (Review Focus 2): kommt die Prüfung
            /// <see cref="ScopeTimeout"/> lang nicht weiter (hängendes Netzlaufwerk), wird sie aufgegeben: null, der Ort gilt als nicht erreichbar
            /// (M6: einmal die Wartezeit, kein zweiter Versuch per Durchlauf, nie aus dem Index). Lässt sich ein Ordner nicht fragen
            /// oder fehlt er, wird durchlaufen (der Durchlauf meldet das als Lücke) – außer der Suchort ist ohnehin als nicht erreichbar
            /// bekannt: dann zeigt der Index, was er hat (<see cref="FromIndex"/> meldet das Ergebnis dann als womöglich unvollständig).
            /// </summary>
            async Task<bool?> IndexEntersAsync(Scope s, IndexRoot root)
            {
                if (s.Location || !root.Reachable) return true;
                using var checkCts = CancellationTokenSource.CreateLinkedTokenSource(_ct);
                CancellationToken token = checkCts.Token;
                long progress = 0;
                Task<bool> check = OnThread(() => IndexEnters(s, root, () => Interlocked.Increment(ref progress), token), @"aitri-search-check");
                long seen = 0;
                while (true)
                {
                    Task first;
                    using (var timer = CancellationTokenSource.CreateLinkedTokenSource(_ct))
                    {
                        first = await Task.WhenAny(check, _e._clock.Delay(ScopeTimeout, timer.Token)).ConfigureAwait(false);
                        timer.Cancel();
                    }
                    if (first == check) return await check.ConfigureAwait(false);
                    if (_ct.IsCancellationRequested)
                    {
                        Observe(check);
                        _ct.ThrowIfCancellationRequested();
                    }
                    long now = Interlocked.Read(ref progress);
                    if (now == seen)
                    {
                        checkCts.Cancel();   // aufgeben; der hängende Stat liefert nichts mehr
                        Observe(check);
                        Trace.TraceInformation(@"SearchEngine: Ordnerprüfung vor dem Index hängt, Ort nicht erreichbar: " + s.Path);
                        return null;
                    }
                    seen = now;
                }
            }

            /// <summary>Die Prüfung zu <see cref="IndexEntersAsync"/> (auf eigenem Thread): <paramref name="tick"/> nach jedem Stat.</summary>
            bool IndexEnters(Scope s, IndexRoot root, Action tick, CancellationToken token)
            {
                var rules = new WalkRules(_settings.SkipHidden, []);
                string top = FsPath.Normalize(root.Path);
                for (string? p = s.Path; p != null && !_cmp.Equals(p, top) && FsPath.IsSameOrInside(top, p, _cmp); p = FsPath.Parent(p))
                {
                    token.ThrowIfCancellationRequested();
                    FileEntry? e;
                    try
                    {
                        e = _e._fs.Stat(p);
                    }
                    catch (Exception x) when (IsFsError(x))
                    {
                        return false;
                    }
                    tick();
                    if (e is not { IsDir: true } || e.IsLink || rules.Skips(e)) return false;
                }
                return true;
            }

            // ------------------------------------------------------------ mit Index

            static bool IsIndexGone(Exception x) => x is ObjectDisposedException or DbException;

            /// <summary>Task-6-Prüfung: der Index ist weg (übernommen, gelöscht, nicht lesbar) – für den Rest ohne Index, nie „vollständig“.</summary>
            void IndexGone(Exception x)
            {
                _index = null;
                Trace.TraceWarning(@"SearchEngine: Index nicht mehr nutzbar: " + x.GetType().Name + @": " + x.Message);
                Problem(L.T("Der Index war während der Suche nicht mehr verfügbar – ohne Index weitergesucht, Ergebnis womöglich unvollständig"));
            }

            /// <summary>Text der ersten Kandidaten früh (erste Treffer), danach in großen Blöcken (M1).</summary>
            const int FirstTextBatch = 16, TextBatch = 200;

            /// <summary>
            /// Beginnt die Lückenabfrage (<see cref="ISearchIndex.FilesWithoutText"/>) hier – der erste Schritt legt ihren Lesestand fest, bevor
            /// der Aufrufer die Kandidaten abfragt – und liest ihre übrigen Zeilen im Hintergrund (nacheinander, auf einer Verbindung).
            /// </summary>
            Task<List<IndexedFile>> StartGapScan(ISearchIndex index, string dir)
            {
                IEnumerator<IndexedFile> rows = index.FilesWithoutText(dir, _ct).GetEnumerator();
                bool any;
                try { any = rows.MoveNext(); }
                catch
                {
                    rows.Dispose();
                    throw;
                }
                CancellationToken ct = _ct;
                return Task.Run(() =>
                {
                    using (rows)
                    {
                        var list = new List<IndexedFile>();
                        for (bool more = any; more; more = rows.MoveNext())
                        {
                            ct.ThrowIfCancellationRequested();
                            list.Add(rows.Current);
                        }
                        return list;
                    }
                }, CancellationToken.None);
            }

            /// <summary>
            /// Sucht einen Ort über den Index; false, wenn der Index dabei wegfiel (dann wird der Ort durchlaufen). Treffer erscheinen schon während
            /// der Aufzählung: der Text der Kandidaten wird blockweise gelesen (M1).
            /// </summary>
            bool FromIndex(Scope s, IndexRoot root)
            {
                ISearchIndex index = _index!;
                var gaps = new List<(GapReason Reason, string Path)>();   // erst, wenn der Index den Ort ganz beantwortet hat
                Task<List<IndexedFile>>? gapScan = null;
                try
                {
                    _gaps.SetUsedIndex();
                    if (_roots.Count == 0) _roots = index.RootStates();
                    // I2: der Suchort, dem der Ort gehört, und jeder innere Suchort darin muss fertig aufgebaut sein – sonst fehlt womöglich etwas
                    foreach (IndexRoot r in _roots.Prepend(root))
                    {
                        bool owner = ReferenceEquals(r, root);
                        bool inner = !_cmp.Equals(FsPath.Normalize(r.Path), s.Path) && FsPath.IsSameOrInside(s.Path, r.Path, _cmp)
                            && !s.Excluded.Any(x => FsPath.IsSameOrInside(x, r.Path, _cmp));
                        if ((owner || inner) && !r.Complete) Problem(L.F("Der Index für {0} ist noch im Aufbau – Ergebnis womöglich unvollständig", r.Path));
                        // Final-Review I1: ein nicht erreichbarer Ort wird aus dem Index beantwortet (Treffer mit Hinweis) – was seit dem letzten
                        // Abgleich dazukam, fehlt: unvollständig, auch bei 0 Treffern. Keine Lücke „nicht durchsucht“ – sein Index wurde durchsucht.
                        if ((owner || inner) && !r.Reachable)
                            Problem(L.F("{0} ist nicht erreichbar – Treffer aus dem Index vom letzten Abgleich, Ergebnis womöglich unvollständig", r.Path));
                    }
                    var batch = new List<IndexedFile>();
                    int batchSize = FirstTextBatch;
                    void Verify()
                    {
                        if (batch.Count == 0) return;
                        IReadOnlyDictionary<long, IReadOnlyList<string>> texts = index.PageTexts(batch.ConvertAll(f => f.Id), _ct);
                        foreach (IndexedFile f in batch)
                        {
                            if (!texts.TryGetValue(f.Id, out IReadOnlyList<string>? pages))
                            {
                                gaps.Add((GapReason.IndexIncomplete, f.Path));   // eben geändert: noch nicht wieder gelesen
                                continue;
                            }
                            if (TextMatcher.Matches(_text, pages))
                                Hit(f.Path, f.Entry, TextMatcher.FirstSnippet(_text, pages, IsPaged(f.Path)), Unreachable(f.Path, root), s.Path);
                        }
                        batch.Clear();
                    }

                    bool Skipped(IndexedFile f) => (s.Excluded.Count > 0 && s.Excluded.Any(x => FsPath.IsSameOrInside(x, f.Path, _cmp))) || !Selects(f.Entry);

                    if (!_content)
                    {
                        foreach (IndexedFile f in index.FilesUnder(s.Path, _ct))
                        {
                            _ct.ThrowIfCancellationRequested();
                            if (!Skipped(f)) Hit(f.Path, f.Entry, null, Unreachable(f.Path, root), s.Path);
                        }
                    }
                    else
                    {
                        // Prüfung Task 15 (Minor 5): die Lückenabfrage beginnt vor der Kandidatenabfrage (ihr Lesestand ist der ältere) – eine
                        // Datei, die dazwischen von „noch nicht gelesen“ zu „gelesen“ wechselt, ist so höchstens Lücke und Treffer zugleich, nie
                        // keins von beiden. Sie läuft im Hintergrund weiter, damit die ersten Treffer nicht auf sie warten.
                        gapScan = StartGapScan(index, s.Path);

                        // von den Kandidaten aus (FTS5 bzw. alle Dateien mit Text), blockweise – nie alle Dateien des Suchorts aufzählen; die
                        // ersten Treffer erscheinen nach dem ersten (kleinen) Block, danach große Blöcke, auch wenn die Merkmale die ersten
                        // Blöcke ganz herausfiltern (Minor 3)
                        long[] ids = Candidates(index, s.Path).ToArray();
                        Array.Sort(ids);
                        int at = 0;
                        while (at < ids.Length)
                        {
                            _ct.ThrowIfCancellationRequested();
                            var chunk = new long[Math.Min(batchSize, ids.Length - at)];
                            Array.Copy(ids, at, chunk, 0, chunk.Length);
                            at += chunk.Length;
                            batchSize = TextBatch;
                            foreach (IndexedFile f in index.FilesByIds(chunk, _ct))
                                if (f.State == TextState.Indexed && !Skipped(f)) batch.Add(f);
                            Verify();
                        }

                        Task<List<IndexedFile>> scan = gapScan;
                        gapScan = null;
                        foreach (IndexedFile f in scan.GetAwaiter().GetResult())
                        {
                            if (Skipped(f)) continue;
                            switch (f.State)
                            {
                                case TextState.Indexed:
                                    break;                              // über die Kandidaten geprüft
                                case TextState.Pending:
                                    gaps.Add((GapReason.IndexIncomplete, f.Path));
                                    break;
                                case TextState.None:
                                    if (ContentTypes.IsUnsupportedDocument(f.Entry.Name)) gaps.Add((GapReason.Unsupported, f.Path));
                                    break;
                                default:
                                    gaps.Add((f.State == TextState.NoTextLayer && f.Sha is { } sha && _ocrStore?.IsBlank(sha) == true
                                        ? GapReason.NoTextFound : ReasonOf(f.State), f.Path));
                                    break;
                            }
                        }
                    }
                }
                catch (Exception x) when (IsIndexGone(x))
                {
                    IndexGone(x);
                    return false;
                }
                finally
                {
                    // abgebrochen oder gescheitert, bevor die Lücken abgeholt waren: die Abfrage endet mit dem Abbruch bzw. am Ende ihrer Zeilen
                    if (gapScan != null)
                        try { gapScan.Wait(); }
                        catch (AggregateException) { }
                }
                foreach ((GapReason r, string p) in gaps) Gap(r, p);
                return true;
            }

            /// <summary>
            /// Kandidaten über FTS5: je Gruppe die Vereinigung ihrer Begriffe, über die Gruppen die Schnittmenge; ein Begriff = Schnittmenge seiner
            /// Wörter ab 3 Zeichen (F3: eine Phrase über Zeilenwechsel findet der Index so auch). Ein Begriff nur aus kurzen Wörtern – oder nur
            /// verneinte Begriffe – lässt alle Dateien mit Text zu; die Prüfung macht <see cref="TextMatcher"/>. Der Text geht wörtlich an den Index
            /// (der setzt ihn in Anführungszeichen) – nie als Suchsyntax.
            /// </summary>
            IReadOnlySet<long> Candidates(ISearchIndex index, string scope)
            {
                IReadOnlyList<string> scopes = [scope];
                var cache = new Dictionary<string, IReadOnlySet<long>>(StringComparer.OrdinalIgnoreCase);
                IReadOnlySet<long> Containing(string w)
                {
                    if (!cache.TryGetValue(w, out IReadOnlySet<long>? ids)) cache[w] = ids = index.FilesContaining(w, scopes, _ct);
                    return ids;
                }

                HashSet<long>? result = null;
                foreach (IReadOnlyList<TextTerm> group in _text.Groups)
                {
                    if (group.Count == 0 || group[0].Negated) continue;
                    HashSet<long>? any = [];
                    foreach (TextTerm t in group)
                    {
                        HashSet<long>? term = null;
                        foreach (string w in t.Words)
                        {
                            if (TextQuery.Runes(w) < 3) continue;
                            IReadOnlySet<long> ids = Containing(w);
                            if (term == null) term = new HashSet<long>(ids);
                            else term.IntersectWith(ids);
                        }
                        if (term == null)
                        {
                            any = null;   // nur kurze Wörter: jede Datei mit Text kommt in Frage
                            break;
                        }
                        any.UnionWith(term);
                    }
                    if (any == null) continue;
                    if (result == null) result = any;
                    else result.IntersectWith(any);
                }
                return result ?? index.AllTextFiles(scopes, _ct);
            }

            /// <summary>Liegt die Datei in einem Suchort, der gerade nicht erreichbar ist (der innerste, der sie enthält)?</summary>
            bool Unreachable(string path, IndexRoot root)
            {
                IndexRoot? best = null;
                foreach (IndexRoot r in _roots)
                    if (FsPath.IsSameOrInside(r.Path, path, _cmp) && (best == null || r.Path.Length > best.Path.Length)) best = r;
                return !(best ?? root).Reachable;
            }

            static bool IsPaged(string path) => ContentTypes.Extension(path) == @".pdf";

            static GapReason ReasonOf(TextState s) => s switch
            {
                TextState.NoTextLayer => GapReason.NoTextLayer,
                TextState.Protected => GapReason.Protected,
                TextState.TooLarge => GapReason.TooLarge,
                TextState.Unsupported => GapReason.Unsupported,
                TextState.Pending => GapReason.IndexIncomplete,
                _ => GapReason.Unreadable,
            };

            // ------------------------------------------------------------ Merkmale

            /// <summary>Name, Größe, Datum, Typ, Attribute (Typ „Ordner“: nur Ordner, sonst nur Dateien).</summary>
            bool Selects(FileEntry e)
            {
                if (e.IsDir != _folders) return false;
                if (_q.Criteria is { } c && !c.Selects(e)) return false;
                if ((e.Attributes & _q.AttributesSet) != _q.AttributesSet) return false;
                if (string.IsNullOrEmpty(_q.Name)) return true;
                switch (_q.NameMode)
                {
                    case NameMode.Contains:
                        return e.Name.Contains(_q.Name, StringComparison.OrdinalIgnoreCase);
                    case NameMode.Regex:
                        try
                        {
                            return _regex!.IsMatch(e.Name);
                        }
                        catch (RegexMatchTimeoutException)
                        {
                            throw new SearchAbortedException(L.T("Der reguläre Ausdruck für den Namen braucht zu lange – Suche abgebrochen"));
                        }
                    default:
                        return WildcardPattern.IsMatch(e.Name, _q.Name);
                }
            }

            // ------------------------------------------------------------ ohne Index

            /// <summary>Ein Eintrag aus Durchlauf oder Everything: Treffer (Namenssuche), Dokument zum Lesen oder Lücke „nicht unterstützt“.</summary>
            void Consider(string path, FileEntry e, string scope, ChannelWriter<(string Path, FileEntry Entry)> docs)
            {
                if (!Selects(e)) return;
                if (!_content)
                {
                    Hit(path, e, null, false, scope);   // auch ein Link-Ordner: gezeigt, nie betreten
                    return;
                }
                if (ContentTypes.IsIndexed(e.Name)) docs.TryWrite((path, e));
                else if (ContentTypes.IsUnsupportedDocument(e.Name)) Gap(GapReason.Unsupported, path);
            }

            async Task WalkAsync(string dir, IReadOnlyList<string> excluded, string scope)
            {
                // S4-R28 (2): nur, wenn der Nutzer Everything für die Namenssuche zulässt
                if (_settings.UseEverything && _e._everything is { } ev && EverythingPatterns() is { Count: > 0 } patterns && EverythingRunning(ev)
                    && await WatchedAsync(dir, scope, (docs, tick, token) => FromEverything(ev, patterns, dir, excluded, scope, docs, tick, token))
                        .ConfigureAwait(false))
                    return;

                await WatchedAsync(dir, scope, (docs, tick, token) =>
                {
                    var rules = new WalkRules(_settings.SkipHidden, excluded);
                    foreach (WalkItem item in TreeWalker.Walk(_e._fs, dir, rules, includeDirs: _folders, (d, x) =>
                    {
                        tick();
                        WalkError(scope, d, x);
                    }, token))
                    {
                        tick();
                        Consider(FsPath.Combine(item.Dir, item.Entry.Name), item.Entry, scope, docs);
                    }
                    return true;
                }).ConfigureAwait(false);
            }

            /// <summary>
            /// Lässt <paramref name="produce"/> (Durchlauf oder Everything) auf einem eigenen Thread laufen und liest die Dokumente, die es findet.
            /// Ein Wächter: kommt es <see cref="ScopeTimeout"/> lang nicht weiter (kein <c>tick</c>), gilt <paramref name="dir"/> als nicht erreichbar
            /// (Review Focus 2) – es wird aufgegeben, Gefundenes bleibt. Rückgabe: was <paramref name="produce"/> sagt (false = es konnte den Ort nicht
            /// beantworten, der Aufrufer durchläuft ihn); aufgegeben: true.
            /// </summary>
            async Task<bool> WatchedAsync(string dir, string scope,
                Func<ChannelWriter<(string Path, FileEntry Entry)>, Action, CancellationToken, bool> produce)
            {
                var docs = Channel.CreateUnbounded<(string Path, FileEntry Entry)>(new UnboundedChannelOptions { SingleWriter = true });
                using var walkCts = CancellationTokenSource.CreateLinkedTokenSource(_ct);
                CancellationToken token = walkCts.Token;
                long progress = 0;
                Task<bool> producer = OnThread(() =>
                {
                    try
                    {
                        return produce(docs.Writer, () => Interlocked.Increment(ref progress), token);
                    }
                    finally
                    {
                        docs.Writer.TryComplete();
                    }
                }, @"aitri-search-walk");
                Task reading = ReadDocsAsync(docs.Reader, scope);

                long seen = 0;
                while (true)
                {
                    Task first;
                    using (var timer = CancellationTokenSource.CreateLinkedTokenSource(_ct))
                    {
                        first = await Task.WhenAny(producer, _e._clock.Delay(ScopeTimeout, timer.Token)).ConfigureAwait(false);
                        timer.Cancel();
                    }
                    if (first == producer) break;
                    _ct.ThrowIfCancellationRequested();
                    long now = Interlocked.Read(ref progress);
                    if (now == seen)
                    {
                        walkCts.Cancel();   // aufgeben; was der Thread noch tut, liefert nichts mehr
                        Observe(producer);
                        docs.Writer.TryComplete();
                        Trace.TraceInformation(@"SearchEngine: Ort nicht erreichbar (keine Antwort): " + dir);
                        Gap(GapReason.Unreachable, dir);
                        break;
                    }
                    seen = now;
                }

                bool result = true;
                Exception? error = null;
                if (producer.IsCompleted)
                {
                    try
                    {
                        result = await producer.ConfigureAwait(false);
                    }
                    catch (Exception x)
                    {
                        error = x;
                    }
                }
                await reading.ConfigureAwait(false);
                if (error != null) ExceptionDispatchInfo.Throw(error);
                return result;
            }

            /// <summary>
            /// Ein Ordner ließ sich nicht lesen: der Ort der Suche selbst → nicht erreichbar; jeder andere (auch ein eigens durchlaufener,
            /// ausgeschlossener Unterordner, M5) → nicht lesbar. Nie still.
            /// </summary>
            void WalkError(string scope, string dir, FsException x)
            {
                Trace.TraceInformation(@"SearchEngine: nicht lesbar: " + dir + @": " + x.Message);
                if (_cmp.Equals(FsPath.Normalize(dir), FsPath.Normalize(scope))) Gap(GapReason.Unreachable, scope);
                else Gap(GapReason.Unreadable, dir);
            }

            bool EverythingRunning(IEverything ev)
            {
                if (_everythingRunning is { } known) return known;
                try
                {
                    _everythingRunning = ev.IsRunning();
                }
                catch (Exception x)
                {
                    Trace.TraceWarning(@"SearchEngine: Everything nicht nutzbar: " + x.Message);
                    _everythingRunning = false;
                }
                return _everythingRunning.Value;
            }

            /// <summary>
            /// Die Muster für Everything, je eines: „Muster“ an <c>;</c> geteilt (I3; „*.*“ heißt alles), „Teil des Namens“ als <c>*Teil*</c>. Leer:
            /// Everything wird nicht gefragt (kein Name, regulärer Ausdruck oder ein Teil mit <c>;</c>).
            /// </summary>
            IReadOnlyList<string> EverythingPatterns()
            {
                if (string.IsNullOrWhiteSpace(_q.Name)) return [];
                switch (_q.NameMode)
                {
                    case NameMode.Contains:
                        return _q.Name.Contains(';') ? [] : [@"*" + _q.Name + @"*"];
                    case NameMode.Pattern:
                        var list = new List<string>();
                        foreach (string raw in _q.Name.Split(';'))
                        {
                            string p = raw.Trim();
                            if (p == @"*.*") p = @"*";
                            if (p.Length > 0 && !list.Contains(p, StringComparer.OrdinalIgnoreCase)) list.Add(p);
                        }
                        return list;
                    default:
                        return [];
                }
            }

            /// <summary>
            /// Die Namenssuche über Everything (auf dem Thread des Wächters). Erst den Ort selbst fragen: fehlt er oder lässt er sich nicht fragen →
            /// Lücke „nicht erreichbar“; kennt Everything ihn nicht (I3: z. B. Netz- oder Wechsellaufwerk) → false, der Ort wird durchlaufen. Treffer
            /// in Ordnern, die der Durchlauf überspringt (versteckt, System, Link, ausgeschlossen – M3), zählen nicht. Scheitert Everything: false.
            /// Probe (S4-R28 (3)): die oberste Ebene des Ortes wird einmal selbst gelesen; weicht Everythings Antwort dort ab (in Everything
            /// ausgeschlossen, versteckte Dateien nicht erfasst …), ist das in <see cref="SearchGaps.EverythingMismatch"/> vermerkt und es gilt false.
            /// </summary>
            bool FromEverything(IEverything ev, IReadOnlyList<string> patterns, string dir, IReadOnlyList<string> excluded, string scope,
                ChannelWriter<(string Path, FileEntry Entry)> docs, Action tick, CancellationToken token)
            {
                FileEntry? top;
                try
                {
                    top = _e._fs.Stat(dir);
                }
                catch (Exception x) when (IsFsError(x))
                {
                    top = null;
                }
                tick();
                if (top is not { IsDir: true })
                {
                    Gap(GapReason.Unreachable, dir);
                    return true;
                }
                bool covers;
                try
                {
                    covers = ev.Covers(dir);
                }
                catch (Exception x) when (x is not OperationCanceledException)
                {
                    Trace.TraceWarning(@"SearchEngine: Everything nicht nutzbar: " + x.Message);
                    covers = false;
                }
                if (!covers) return false;

                var rules = new WalkRules(_settings.SkipHidden, excluded);
                // Probe (S4-R28 (3)): die oberste Ebene einmal selbst lesen – kennt Everything dort anderes (in Everything ausgeschlossen,
                // versteckte oder Systemdateien nicht erfasst …), wird der Ort durchlaufen
                var listing = new List<FileEntry>();
                try
                {
                    foreach (FileEntry e in _e._fs.Enumerate(dir, token))
                    {
                        tick();
                        listing.Add(e);
                    }
                }
                catch (Exception x) when (IsFsError(x))
                {
                    return false;   // der Durchlauf meldet es als Lücke
                }
                bool Counts(FileEntry e)
                    => !e.IsDir || (!rules.Skips(e) && !excluded.Any(x => _cmp.Equals(FsPath.Normalize(x), FsPath.Combine(dir, e.Name))));
                var skipped = new Dictionary<string, bool>(_cmp);   // je Ordner: übersprungen? (einmal gefragt)
                try
                {
                    foreach (string pattern in patterns)
                    {
                        var expected = new HashSet<string>(_cmp);
                        foreach (FileEntry e in listing)
                            if (Counts(e) && WildcardPattern.IsMatch(e.Name, pattern)) expected.Add(e.Name);
                        var got = new HashSet<string>(_cmp);
                        IAsyncEnumerator<string> names = ev.FindNamesAsync(pattern, [dir], token).GetAsyncEnumerator(token);
                        try
                        {
                            while (names.MoveNextAsync().AsTask().GetAwaiter().GetResult())
                            {
                                tick();
                                token.ThrowIfCancellationRequested();
                                string path = FsPath.Normalize(names.Current);
                                if (_cmp.Equals(path, dir) || !FsPath.IsSameOrInside(dir, path, _cmp)) continue;
                                if (excluded.Any(x => FsPath.IsSameOrInside(x, path, _cmp)) || InSkippedFolder(dir, path, rules, skipped)) continue;
                                FileEntry? e;
                                try
                                {
                                    e = _e._fs.Stat(path);
                                }
                                catch (Exception x) when (IsFsError(x))
                                {
                                    Gap(GapReason.Unreadable, path);
                                    continue;
                                }
                                tick();
                                if (e == null || (e.IsDir && rules.Skips(e))) continue;   // wie der Durchlauf: übersprungene Ordner erscheinen nicht
                                if (_cmp.Equals(FsPath.Parent(path), dir) && WildcardPattern.IsMatch(e.Name, pattern)) got.Add(e.Name);
                                Consider(path, e, scope, docs);
                            }
                        }
                        finally
                        {
                            names.DisposeAsync().AsTask().GetAwaiter().GetResult();
                        }
                        if (!expected.SetEquals(got))
                        {
                            Trace.TraceInformation(@"SearchEngine: Everything kennt die oberste Ebene anders als der Ordner, wird durchlaufen: " + dir);
                            if (_open) _gaps.AddEverythingMismatch(dir);
                            return false;   // schon Geliefertes zählt nicht doppelt (Hit)
                        }
                    }
                }
                catch (Exception x) when (x is not OperationCanceledException and not SearchAbortedException)
                {
                    Trace.TraceWarning(@"SearchEngine: Everything scheiterte, Ordner wird durchlaufen: " + x.Message);
                    _everythingRunning = false;
                    return false;
                }
                if (_open) _gaps.SetUsedEverything();   // S4-R28: hier gelten Everythings Ausschlüsse – die Kopfzeile sagt es
                return true;
            }

            /// <summary>Liegt <paramref name="path"/> unter <paramref name="dir"/> in einem Ordner, den der Durchlauf überspringt (versteckt, System, Link)?</summary>
            bool InSkippedFolder(string dir, string path, WalkRules rules, Dictionary<string, bool> skipped)
            {
                for (string? p = FsPath.Parent(path); p != null && !_cmp.Equals(p, dir) && FsPath.IsSameOrInside(dir, p, _cmp); p = FsPath.Parent(p))
                {
                    if (!skipped.TryGetValue(p, out bool skip))
                    {
                        FileEntry? e;
                        try
                        {
                            e = _e._fs.Stat(p);
                        }
                        catch (Exception x) when (IsFsError(x))
                        {
                            e = null;
                        }
                        skip = e is not { IsDir: true } || e.IsLink || rules.Skips(e);   // nicht zu fragen: lieber weglassen als falsch zeigen
                        skipped[p] = skip;
                    }
                    if (skip) return true;
                }
                return false;
            }

            /// <summary>Liest die Dokumente (höchstens <see cref="Parallel"/> zugleich) und prüft sie.</summary>
            async Task ReadDocsAsync(ChannelReader<(string Path, FileEntry Entry)> docs, string scope)
            {
                var workers = new Task[Parallel];
                for (int i = 0; i < workers.Length; i++)
                    workers[i] = Task.Run(async () =>
                    {
                        await foreach ((string path, FileEntry e) in docs.ReadAllAsync(_ct).ConfigureAwait(false))
                            await ReadOneAsync(path, e, scope).ConfigureAwait(false);
                    }, CancellationToken.None);
                await Task.WhenAll(workers).ConfigureAwait(false);
            }

            async Task ReadOneAsync(string path, FileEntry e, string scope)
            {
                if (Volatile.Read(ref _readerBroken) != 0) return;
                if (_e._readers is not { } pool)
                {
                    ReaderUnavailable(L.T("kein Leseprozess"));
                    return;
                }
                IndexText t;
                try
                {
                    t = await pool.ReadAsync(path, interactive: true, _ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception x) when (x is FsException or ObjectDisposedException)
                {
                    // S4-R3: der Leseprozess lässt sich nicht starten – kein Zustand der Datei: einmal melden, nicht jede Datei als „nicht lesbar“
                    ReaderUnavailable(x.Message);
                    return;
                }
                if (t.State != TextState.Indexed)
                {
                    Gap(ReasonOf(t.State), path);
                    return;
                }
                if (TextMatcher.Matches(_text, t.Pages)) Hit(path, e, TextMatcher.FirstSnippet(_text, t.Pages, t.Paged), false, scope);
            }

            void ReaderUnavailable(string why)
            {
                if (Interlocked.Exchange(ref _readerBroken, 1) != 0) return;
                Trace.TraceWarning(@"SearchEngine: Leseprozess nicht verfügbar: " + why);
                Problem(L.F("Dokumenttext lässt sich nicht lesen ({0}) – Dokumente ohne Index nicht durchsucht", why));
            }
        }
    }
}
