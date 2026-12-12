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
    /// <item><b>Mit Index</b> (Schalter an, der Ort liegt in einem Suchort, Typ nicht „Ordner“ – F5): Kandidaten über FTS5 (je Wort ab 3 Zeichen
    /// <see cref="ISearchIndex.FilesContaining"/>, eine Phrase in ihre Wörter geteilt und UND-verknüpft – F3; nur kurze Wörter:
    /// <see cref="ISearchIndex.AllTextFiles"/>), Merkmale über die gespeicherten Angaben vorgefiltert, dann jede Kandidatendatei mit
    /// <see cref="TextMatcher"/> über ihre Seiten geprüft. Im aktuellen bzw. markierten Ordner werden Unterordner, die der Suchort ausschließt,
    /// zusätzlich ohne Index durchsucht. Treffer aus nicht erreichbaren Suchorten werden gezeigt und gekennzeichnet.</item>
    /// <item><b>Ohne Index</b>: <see cref="TreeWalker"/> (Regeln wie der Index), Kandidaten nach Merkmalen vorgefiltert, Dokumente über den
    /// <see cref="ReaderPool"/> (<c>interactive</c>), dann <see cref="TextMatcher"/> – dasselbe Ergebnis wie mit Index. Läuft Everything und gibt es
    /// ein Namensmuster, beantwortet Everything die Namenssuche. Kommt das Lesen eines Ortes <see cref="ScopeTimeout"/> lang nicht weiter, gilt er als
    /// nicht erreichbar (Lücke), und die Suche geht weiter.</item>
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

        /// <param name="index">Der Index, je Lauf einmal geholt (F1: er kann wechseln); null = keiner.</param>
        /// <param name="readers">Die Leseprozesse für Dokumenttext; null = keine (Inhaltssuche ohne Index meldet das).</param>
        /// <param name="settings">Die Sucheinstellungen (Suchorte, versteckte Ordner), je Lauf einmal geholt.</param>
        /// <param name="clock">Die Uhr für <see cref="ScopeTimeout"/> (Tests treiben sie); Vorgabe die des Rechners.</param>
        public SearchEngine(IFileSystem fs, Func<ISearchIndex?> index, ReaderPool? readers, IEverything? everything, Func<SearchSettings> settings,
            IClock? clock = null)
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

        static void Observe(Task t) => t.ContinueWith(static x => _ = x.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);

        /// <summary>Eine Arbeit auf einem eigenen Thread (ein hängendes Dateisystem blockiert keinen Thread des Pools).</summary>
        static Task OnThread(Action work, string name)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var t = new Thread(() =>
            {
                try
                {
                    work();
                    tcs.TrySetResult();
                }
                catch (OperationCanceledException e) { tcs.TrySetCanceled(e.CancellationToken); }
                catch (Exception e) { tcs.TrySetException(e); }
            })
            { IsBackground = true, Name = name };
            t.Start();
            return tcs.Task;
        }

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
                var result = new List<Scope>();
                for (int i = 0; i < raw.Count; i++)
                {
                    Scope s = raw[i];
                    bool covered = false;
                    for (int j = 0; j < raw.Count && !covered; j++)
                    {
                        Scope r = raw[j];
                        if (i == j || !FsPath.IsSameOrInside(r.Path, s.Path, _cmp)) continue;
                        if (_cmp.Equals(r.Path, s.Path) && j > i) continue;   // derselbe Ort: der erste bleibt
                        covered = !r.Excluded.Any(x => FsPath.IsSameOrInside(x, s.Path, _cmp));
                    }
                    if (!covered) result.Add(s);
                }
                return result;
            }

            async Task SearchAsync(Scope s)
            {
                if (_index != null && !_folders)   // F5: der Index kennt nur Dateien – Ordner findet der Durchlauf
                {
                    IndexRoot? root = null;
                    try
                    {
                        root = _index.RootOf(s.Path);
                    }
                    catch (Exception x) when (IsIndexGone(x))
                    {
                        IndexGone(x);
                    }
                    if (root != null && FromIndex(s, root))
                    {
                        // im aktuellen bzw. markierten Ordner auch, was der Suchort ausschließt (bei „alle Suchorte“ gelten die Ausschlüsse)
                        if (!s.Location)
                            foreach (string x in root.Excluded)
                                if (FsPath.IsSameOrInside(s.Path, x, _cmp) && !_cmp.Equals(FsPath.Normalize(x), s.Path))
                                    await WalkAsync(FsPath.Normalize(x), [], s.Path).ConfigureAwait(false);
                        return;
                    }
                }
                await WalkAsync(s.Path, s.Excluded, s.Path).ConfigureAwait(false);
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

            /// <summary>Sucht einen Ort über den Index; false, wenn der Index dabei wegfiel (dann wird der Ort durchlaufen).</summary>
            bool FromIndex(Scope s, IndexRoot root)
            {
                ISearchIndex index = _index!;
                var gaps = new List<(GapReason Reason, string Path)>();   // erst, wenn der Index den Ort ganz beantwortet hat
                try
                {
                    _gaps.SetUsedIndex();
                    if (_roots.Count == 0) _roots = index.Roots();
                    if (!root.Complete) Problem(L.F("Der Index für {0} ist noch im Aufbau – Ergebnis womöglich unvollständig", root.Path));
                    IReadOnlySet<long>? candidates = _content ? Candidates(index, s.Path) : null;
                    var verify = new List<IndexedFile>();
                    // zügig aufzählen (die Aufzählung hält einen Lesestand offen): Text erst danach
                    foreach (IndexedFile f in index.FilesUnder(s.Path, _ct))
                    {
                        _ct.ThrowIfCancellationRequested();
                        if (s.Excluded.Count > 0 && s.Excluded.Any(x => FsPath.IsSameOrInside(x, f.Path, _cmp))) continue;
                        if (!Selects(f.Entry)) continue;
                        if (!_content)
                        {
                            Hit(f.Path, f.Entry, null, Unreachable(f.Path, root), s.Path);
                            continue;
                        }
                        switch (f.State)
                        {
                            case TextState.Indexed:
                                if (candidates!.Contains(f.Id)) verify.Add(f);
                                break;
                            case TextState.Pending:
                                gaps.Add((GapReason.IndexIncomplete, f.Path));
                                break;
                            case TextState.None:
                                if (ContentTypes.IsUnsupportedDocument(f.Entry.Name)) gaps.Add((GapReason.Unsupported, f.Path));
                                break;
                            default:
                                gaps.Add((ReasonOf(f.State), f.Path));
                                break;
                        }
                    }
                    foreach (IndexedFile f in verify)
                    {
                        _ct.ThrowIfCancellationRequested();
                        IReadOnlyList<string>? pages = index.PageTexts(f.Path);
                        if (pages == null)
                        {
                            gaps.Add((GapReason.IndexIncomplete, f.Path));   // eben geändert: noch nicht wieder gelesen
                            continue;
                        }
                        if (TextMatcher.Matches(_text, pages))
                            Hit(f.Path, f.Entry, TextMatcher.FirstSnippet(_text, pages, IsPaged(f.Path)), Unreachable(f.Path, root), s.Path);
                    }
                }
                catch (Exception x) when (IsIndexGone(x))
                {
                    IndexGone(x);
                    return false;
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
                if (_e._everything is { } ev && !string.IsNullOrEmpty(_q.Name) && _q.NameMode != NameMode.Regex && EverythingRunning(ev)
                    && await FromEverythingAsync(ev, dir, excluded, scope).ConfigureAwait(false))
                    return;

                var docs = Channel.CreateUnbounded<(string Path, FileEntry Entry)>(new UnboundedChannelOptions { SingleWriter = true });
                using var walkCts = CancellationTokenSource.CreateLinkedTokenSource(_ct);
                CancellationToken token = walkCts.Token;
                long progress = 0;
                Task walker = OnThread(() =>
                {
                    try
                    {
                        var rules = new WalkRules(_settings.SkipHidden, excluded);
                        foreach (WalkItem item in TreeWalker.Walk(_e._fs, dir, rules, includeDirs: _folders, (d, x) =>
                        {
                            Interlocked.Increment(ref progress);
                            WalkError(dir, d, x);
                        }, token))
                        {
                            Interlocked.Increment(ref progress);
                            Consider(FsPath.Combine(item.Dir, item.Entry.Name), item.Entry, scope, docs.Writer);
                        }
                    }
                    finally
                    {
                        docs.Writer.TryComplete();
                    }
                }, @"aitri-search-walk");
                Task reading = ReadDocsAsync(docs.Reader, scope);

                // Wächter: kommt das Lesen des Ortes ScopeTimeout lang nicht weiter, gilt er als nicht erreichbar (Review Focus 2)
                long seen = 0;
                while (true)
                {
                    Task first;
                    using (var timer = CancellationTokenSource.CreateLinkedTokenSource(_ct))
                    {
                        first = await Task.WhenAny(walker, _e._clock.Delay(ScopeTimeout, timer.Token)).ConfigureAwait(false);
                        timer.Cancel();
                    }
                    if (first == walker) break;
                    _ct.ThrowIfCancellationRequested();
                    long now = Interlocked.Read(ref progress);
                    if (now == seen)
                    {
                        walkCts.Cancel();   // aufgeben; was der Thread noch tut, liefert nichts mehr
                        Observe(walker);
                        docs.Writer.TryComplete();
                        Trace.TraceInformation(@"SearchEngine: Ort nicht erreichbar (keine Antwort): " + dir);
                        Gap(GapReason.Unreachable, dir);
                        break;
                    }
                    seen = now;
                }

                Exception? walkError = null;
                if (walker.IsCompleted)
                {
                    try
                    {
                        await walker.ConfigureAwait(false);
                    }
                    catch (Exception x)
                    {
                        walkError = x;
                    }
                }
                await reading.ConfigureAwait(false);
                if (walkError != null) ExceptionDispatchInfo.Throw(walkError);
            }

            /// <summary>Ein Ordner ließ sich nicht lesen: der Ort selbst → nicht erreichbar; ein Unterordner → nicht lesbar. Nie still.</summary>
            void WalkError(string scopeDir, string dir, FsException x)
            {
                Trace.TraceInformation(@"SearchEngine: nicht lesbar: " + dir + @": " + x.Message);
                if (_cmp.Equals(FsPath.Normalize(dir), FsPath.Normalize(scopeDir))) Gap(GapReason.Unreachable, scopeDir);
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

            /// <summary>Die Namenssuche über Everything; false, wenn Everything dabei scheitert (dann wird der Ort durchlaufen).</summary>
            async Task<bool> FromEverythingAsync(IEverything ev, string dir, IReadOnlyList<string> excluded, string scope)
            {
                string pattern = _q.NameMode == NameMode.Contains ? @"*" + _q.Name + @"*" : _q.Name;
                var docs = Channel.CreateUnbounded<(string Path, FileEntry Entry)>(new UnboundedChannelOptions { SingleWriter = true });
                Task reading = ReadDocsAsync(docs.Reader, scope);
                bool ok = true;
                try
                {
                    await foreach (string path in ev.FindNamesAsync(pattern, [dir], _ct).ConfigureAwait(false))
                    {
                        _ct.ThrowIfCancellationRequested();
                        if (!FsPath.IsSameOrInside(dir, path, _cmp) || excluded.Any(x => FsPath.IsSameOrInside(x, path, _cmp))) continue;
                        FileEntry? e;
                        try
                        {
                            e = _e._fs.Stat(path);
                        }
                        catch (Exception x) when (x is FsException or IOException or UnauthorizedAccessException)
                        {
                            Gap(GapReason.Unreadable, path);
                            continue;
                        }
                        if (e != null) Consider(path, e, scope, docs.Writer);
                    }
                }
                catch (Exception x) when (x is not OperationCanceledException and not SearchAbortedException)
                {
                    Trace.TraceWarning(@"SearchEngine: Everything scheiterte, Ordner wird durchlaufen: " + x.Message);
                    _everythingRunning = false;
                    ok = false;
                }
                finally
                {
                    docs.Writer.TryComplete();
                }
                await reading.ConfigureAwait(false);
                return ok;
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
