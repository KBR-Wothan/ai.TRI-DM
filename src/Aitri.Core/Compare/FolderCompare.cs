using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Der rekursive Ordnervergleich (Konzept 5.5), ohne Oberfläche. Beide Seiten werden parallel durchlaufen (je ein eigener Thread unter einem
    /// Wächter), gepaart über den relativen Pfad (ohne Groß-/Kleinschreibung, wenn eine Seite sie nicht beachtet). Endgültige Zeilen kommen
    /// laufend über <c>onRows</c>, sobald ein Ordner auf beiden Seiten gelesen ist; Verschobene, umbenannte Ordner und alles Einseitige
    /// erst am Ende nach der Erkennung.
    /// <para>Ehrlichkeit (Konzept, Nicht-Ziele): Lässt sich ein Ordner einer Seite nicht lesen, steht er als <see cref="CompareState.Unreadable"/>
    /// mit Seite und Grund da, und über das, was die andere Seite dort hat, wird nichts behauptet (kein „nur links“). Antwortet eine Seite
    /// <see cref="SideTimeout"/> lang nicht (hängendes Netzlaufwerk), wird sie aufgegeben: eine Zeile „nicht erreichbar – Vergleich
    /// unvollständig“, Gefundenes bleibt. Abbrechen wirkt sofort (<see cref="OperationCanceledException"/>); die schon gelieferten Zeilen
    /// hat der Aufrufer. „Gleich“ heißt nie etwas Ungelesenes.</para>
    /// </summary>
    public static class FolderCompare
    {
        /// <summary>So lange ohne Fortschritt gilt eine Seite als nicht erreichbar (wie die Suche, Review Focus 2).</summary>
        public static readonly TimeSpan SideTimeout = TimeSpan.FromSeconds(10);

        static readonly TimeSpan Hour = TimeSpan.FromHours(1);

        /// <summary>
        /// Der Zustand zweier Einträge desselben Pfads nach den Merkmalen (F34: auch für die Ansicht nach dem Angleichen): Datei ↔ Ordner →
        /// <see cref="CompareState.TypeMismatch"/>; zwei Ordner → <see cref="CompareState.Equal"/>; Zeitabstand ≤ 2 s (mit
        /// <see cref="CompareOptions.IgnoreHourOffset"/> auch genau eine Stunde ± 2 s) und gleiche Größe → <see cref="CompareState.Equal"/>, bei
        /// gleicher Zeit und anderer Größe <see cref="CompareState.Different"/>, sonst die neuere Seite. Liest keinen Inhalt: mit
        /// <see cref="CompareOptions.Content"/> heißt <see cref="CompareState.Equal"/> hier nur „Merkmale gleich“ – der Inhalt ist noch zu prüfen.
        /// </summary>
        public static CompareState Classify(FileEntry left, FileEntry right, CompareOptions o)
        {
            ArgumentNullException.ThrowIfNull(left);
            ArgumentNullException.ThrowIfNull(right);
            ArgumentNullException.ThrowIfNull(o);
            if (left.IsDir != right.IsDir) return CompareState.TypeMismatch;
            if (left.IsDir) return CompareState.Equal;
            TimeSpan dt = left.ModifiedUtc - right.ModifiedUtc;
            TimeSpan abs = dt.Duration();
            bool sameTime = abs <= CompareOptions.Tolerance || (o.IgnoreHourOffset && (abs - Hour).Duration() <= CompareOptions.Tolerance);
            if (!sameTime) return dt > TimeSpan.Zero ? CompareState.LeftNewer : CompareState.RightNewer;
            return left.Size == right.Size ? CompareState.Equal : CompareState.Different;
        }

        /// <summary>
        /// Vergleicht zwei Seiten. <paramref name="onRows"/> bekommt die Zeilen, sobald sie endgültig sind (auf einem Hintergrund-Thread);
        /// <paramref name="progress"/> die Zahl der bisher gelesenen Einträge. Rückgabe: alle Zeilen. <paramref name="clock"/>: die Uhr des
        /// Wächters (Tests); Vorgabe die des Rechners. <paramref name="detecting"/>: beide Seiten sind gelesen, jetzt werden Verschobene gesucht
        /// (nur mit <see cref="CompareOptions.DetectMoved"/>; auf einem Hintergrund-Thread, für die Kopfzeile der Ansicht). Nichts davon läuft auf
        /// dem aufrufenden Thread (auch nicht das Paaren): die Seiten werden auf eigenen Threads gelesen, der Rest im Pool.
        /// </summary>
        public static Task<IReadOnlyList<CompareRow>> RunAsync(ICompareSide left, ICompareSide right, CompareOptions o,
            Action<IReadOnlyList<CompareRow>>? onRows, IProgress<int>? progress, CancellationToken ct, IClock? clock = null, Action? detecting = null)
        {
            ArgumentNullException.ThrowIfNull(left);
            ArgumentNullException.ThrowIfNull(right);
            ArgumentNullException.ThrowIfNull(o);
            return Task.Run(() => new Run(left, right, o, onRows, progress, clock ?? SystemClock.Instance, ct, detecting).ExecuteAsync(), ct);
        }

        enum EvKind { Listing, Finished, Hung, Faulted }

        sealed record Ev(EvKind Kind, int Side, string Rel, List<FileEntry>? Entries, FsException? Error, Exception? Fault = null);

        /// <summary>Ein gelesener Ordner einer Seite (<see cref="Rel"/> in deren Schreibweise); mit <see cref="Error"/> unvollständig.</summary>
        sealed record Listing(string Rel, List<FileEntry> Entries, FsException? Error);

        sealed class Run(ICompareSide left, ICompareSide right, CompareOptions o, Action<IReadOnlyList<CompareRow>>? onRows,
            IProgress<int>? progress, IClock clock, CancellationToken ct, Action? detecting)
        {
            const int Lx = 0, Rx = 1;
            readonly ICompareSide[] _sides = [left, right];
            // Paarung ohne Groß-/Kleinschreibung, sobald eine Seite sie nicht beachtet (Windows)
            readonly StringComparer _cmp = !left.Names.Equals(@"a", @"A") && !right.Names.Equals(@"a", @"A") ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
            readonly Dictionary<string, Listing>[] _listed = new Dictionary<string, Listing>[2];
            readonly Dictionary<string, FileEntry>[] _dirEntry = new Dictionary<string, FileEntry>[2];
            readonly HashSet<string>[] _oneSided = new HashSet<string>[2];
            readonly HashSet<string>[] _typeMismatch = new HashSet<string>[2];
            HashSet<string> _paired = null!;
            HashSet<string> _conflicts = null!;
            // bricht die Threads der Seiten ab: Abbruch des Aufrufers oder ein Fehler des Vergleichs
            readonly CancellationTokenSource _abort = CancellationTokenSource.CreateLinkedTokenSource(ct);
            CancellationToken Token => _abort.Token;
            readonly List<string>[] _pairedFiles = [[], []];
            readonly List<CompareFile>[] _only = [[], []];
            readonly bool[] _ended = new bool[2];
            readonly int[] _hung = new int[2];
            // Hänger beim Lesen einzelner Dateien hintereinander, je Seite; ab StallsUntilHung gilt die Seite als nicht erreichbar
            readonly int[] _hashStalls = new int[2];
            const int StallsUntilHung = 3;
            readonly string?[] _current = new string?[2];
            readonly List<CompareRow> _rows = [];
            int _entries;

            void Init()
            {
                for (int s = 0; s < 2; s++)
                {
                    _listed[s] = new(_cmp);
                    _dirEntry[s] = new(_cmp);
                    _oneSided[s] = new(_cmp);
                    _typeMismatch[s] = new(_cmp);
                }
                _paired = new(_cmp);
                _conflicts = new(_cmp);
            }

            public async Task<IReadOnlyList<CompareRow>> ExecuteAsync()
            {
                Init();
                Token.ThrowIfCancellationRequested();
                try
                {
                    IReadOnlyList<CompareRow> rows = await CompareAsync().ConfigureAwait(false);
                    _abort.Dispose();
                    return rows;
                }
                catch
                {
                    // die Threads der Seiten aufhören lassen; die Quelle bleibt ungeräumt (ein hängender Thread hält vielleicht ihr Token)
                    _abort.Cancel();
                    throw;
                }
            }

            async Task<IReadOnlyList<CompareRow>> CompareAsync()
            {
                var events = Channel.CreateUnbounded<Ev>(new UnboundedChannelOptions { SingleReader = true });
                Task watchLeft = WatchSideAsync(Lx, events.Writer), watchRight = WatchSideAsync(Rx, events.Writer);
                try
                {
                    int open = 2;
                    while (open > 0)
                    {
                        Ev ev = await events.Reader.ReadAsync(ct).ConfigureAwait(false);
                        if (_ended[ev.Side]) continue;   // eine aufgegebene Seite liefert nichts mehr
                        switch (ev.Kind)
                        {
                            case EvKind.Listing:
                                await OnListingAsync(ev).ConfigureAwait(false);
                                break;
                            case EvKind.Finished:
                                _ended[ev.Side] = true;
                                open--;
                                break;
                            case EvKind.Hung:
                                _ended[ev.Side] = true;
                                Volatile.Write(ref _hung[ev.Side], 1);
                                open--;
                                Trace.TraceInformation(@"FolderCompare: Seite antwortet nicht, aufgegeben: " + _sides[ev.Side].Root);
                                Emit([new CompareRow(CompareState.Unreadable, ev.Side == Lx ? ev.Rel : null, ev.Side == Rx ? ev.Rel : null, null, null, true,
                                    HungNote(ev.Side), [])]);
                                break;
                            case EvKind.Faulted:
                                ExceptionDispatchInfo.Throw(ev.Fault!);
                                break;
                        }
                    }
                }
                finally
                {
                    OwnThread.Observe(watchLeft);
                    OwnThread.Observe(watchRight);
                }

                List<CompareRow> end = await FinishAsync().ConfigureAwait(false);
                if (end.Count > 0)
                {
                    _rows.AddRange(end);
                    onRows?.Invoke(end);
                }
                return _rows;
            }

            void Emit(List<CompareRow> rows)
            {
                if (rows.Count == 0) return;
                _rows.AddRange(rows);
                onRows?.Invoke(rows);
            }

            // ---- Durchlauf je Seite (eigener Thread, Wächter) ----

            async Task WatchSideAsync(int s, ChannelWriter<Ev> events)
            {
                var cts = CancellationTokenSource.CreateLinkedTokenSource(Token);
                var beat = new Beat(clock);
                Task<bool> work = OwnThread.Run(() => Walk(s, events, beat.Tick, cts.Token), @"aitri-compare-walk");
                bool done;
                try
                {
                    done = await WatchAsync(work, beat, cts).ConfigureAwait(false);
                }
                catch
                {
                    cts.Cancel();
                    OwnThread.Observe(work);
                    throw;
                }
                if (!done)
                {
                    events.TryWrite(new Ev(EvKind.Hung, s, Volatile.Read(ref _current[s]) ?? "", null, null));
                    return;   // die Quelle bleibt ungeräumt: ein hängender Thread hält vielleicht noch ihr Token
                }
                try
                {
                    await work.ConfigureAwait(false);
                    events.TryWrite(new Ev(EvKind.Finished, s, "", null, null));
                }
                catch (OperationCanceledException) when (Token.IsCancellationRequested)
                {
                    // der Leser bricht selbst ab
                }
                catch (Exception x)
                {
                    events.TryWrite(new Ev(EvKind.Faulted, s, "", null, null, x));
                }
                cts.Dispose();
            }

            /// <summary>
            /// Wartet auf <paramref name="work"/>; kommt sie <see cref="SideTimeout"/> lang nicht weiter, gerechnet ab dem letzten Fortschritt
            /// (I2: genau 10 s, nicht 10 bis 20), wird sie aufgegeben: false. Abbruch über ct wirft.
            /// </summary>
            async Task<bool> WatchAsync(Task work, Beat beat, CancellationTokenSource workCts)
            {
                while (true)
                {
                    TimeSpan wait = beat.Last + SideTimeout - clock.UtcNow;
                    if (wait <= TimeSpan.Zero)
                    {
                        workCts.Cancel();   // aufgeben; was der Thread noch tut, zählt nicht mehr
                        OwnThread.Observe(work);
                        return false;
                    }
                    Task first;
                    using (var timer = CancellationTokenSource.CreateLinkedTokenSource(Token))
                    {
                        first = await Task.WhenAny(work, clock.Delay(wait, timer.Token)).ConfigureAwait(false);
                        timer.Cancel();
                    }
                    if (first == work) return true;
                    Token.ThrowIfCancellationRequested();
                }
            }

            /// <summary>Wann eine Arbeit zuletzt vorankam (Zeit der Uhr des Wächters); <see cref="Tick"/> ruft die Arbeit auf ihrem Thread.</summary>
            sealed class Beat(IClock clock)
            {
                long _last = clock.UtcNow.Ticks;

                public void Tick() => Volatile.Write(ref _last, clock.UtcNow.Ticks);

                public DateTime Last => new(Volatile.Read(ref _last), DateTimeKind.Utc);
            }

            /// <summary>Durchläuft eine Seite in die Tiefe; je Ordner ein Ereignis (mit Lesefehler, wenn einer auftrat). Links werden nicht betreten.</summary>
            bool Walk(int s, ChannelWriter<Ev> events, Action tick, CancellationToken token)
            {
                var pending = new Stack<string>();
                pending.Push("");
                while (pending.Count > 0)
                {
                    token.ThrowIfCancellationRequested();
                    string rel = pending.Pop();
                    Volatile.Write(ref _current[s], rel);
                    var entries = new List<FileEntry>();
                    FsException? error = null;
                    try
                    {
                        foreach (FileEntry e in _sides[s].List(rel, token))
                        {
                            token.ThrowIfCancellationRequested();
                            tick();
                            if (!Excluded(e.Name)) entries.Add(e);
                        }
                    }
                    catch (Exception x) when (x is not OperationCanceledException && JobErrors.Classify(x, Full(s, rel)) is { } fe)
                    {
                        error = fe;
                    }
                    tick();
                    events.TryWrite(new Ev(EvKind.Listing, s, rel, entries, error));
                    if (!o.Recursive) break;
                    for (int i = entries.Count - 1; i >= 0; i--)
                        if (entries[i].IsDir && !entries[i].IsLink) pending.Push(RelPath.Combine(rel, entries[i].Name));
                }
                return true;
            }

            bool Excluded(string name)
            {
                foreach (string pattern in o.Excludes)
                    if (!string.IsNullOrWhiteSpace(pattern) && WildcardPattern.IsMatch(name, pattern)) return true;
                return false;
            }

            string Full(int s, string rel) => rel.Length == 0 ? _sides[s].Root : FsPath.Combine(_sides[s].Root, rel);

            // ---- Paarung über den Pfad (laufend) ----

            async Task OnListingAsync(Ev ev)
            {
                int s = ev.Side, other = 1 - s;
                var listing = new Listing(ev.Rel, ev.Entries!, ev.Error);
                _entries += listing.Entries.Count;
                progress?.Report(_entries);
                if (!_listed[s].TryAdd(ev.Rel, listing))
                {
                    // zwei Ordner, die sich nur in der Schreibweise unterscheiden (eine Seite beachtet sie): nicht verglichen
                    _conflicts.Add(ev.Rel);
                    Emit([new CompareRow(CompareState.Unreadable, s == Lx ? ev.Rel : null, s == Rx ? ev.Rel : null, null, null, true, CaseConflictNote(), [])]);
                    return;
                }
                foreach (FileEntry e in listing.Entries)
                    if (e.IsDir) _dirEntry[s].TryAdd(RelPath.Combine(ev.Rel, e.Name), e);
                if (ev.Error != null)
                    Emit([new CompareRow(CompareState.Unreadable, s == Lx ? ev.Rel : null, s == Rx ? ev.Rel : null, DirEntry(Lx, s == Lx ? ev.Rel : null),
                        DirEntry(Rx, s == Rx ? ev.Rel : null), true, ReadNote(s, ev.Error.Message), [])]);
                if (_conflicts.Contains(ev.Rel)) return;
                if (_listed[other].TryGetValue(ev.Rel, out Listing? counterpart))
                    await PairAsync(s == Lx ? listing : counterpart, s == Lx ? counterpart : listing).ConfigureAwait(false);
            }

            FileEntry? DirEntry(int s, string? rel) => rel != null && _dirEntry[s].TryGetValue(rel, out FileEntry? e) ? e : null;

            /// <summary>Ein Ordner, auf beiden Seiten gelesen: seine Einträge über den Namen paaren. Einseitiges nur, wo die andere Seite ganz gelesen ist.</summary>
            async Task PairAsync(Listing l, Listing r)
            {
                _paired.Add(l.Rel);
                bool leftComplete = l.Error == null, rightComplete = r.Error == null;
                var rows = new List<CompareRow>();
                var rightByName = new Dictionary<string, FileEntry>(_cmp);
                foreach (FileEntry e in r.Entries)
                    if (!rightByName.TryAdd(e.Name, e))
                        rows.Add(new CompareRow(CompareState.Unreadable, null, RelPath.Combine(r.Rel, e.Name), null, e, e.IsDir, CaseConflictNote(), []));
                var leftNames = new HashSet<string>(_cmp);
                foreach (FileEntry le in l.Entries)
                {
                    string lp = RelPath.Combine(l.Rel, le.Name);
                    if (!leftNames.Add(le.Name))
                    {
                        rows.Add(new CompareRow(CompareState.Unreadable, lp, null, le, null, le.IsDir, CaseConflictNote(), []));
                        continue;
                    }
                    if (rightByName.Remove(le.Name, out FileEntry? re))
                    {
                        string rp = RelPath.Combine(r.Rel, re.Name);
                        if (le.IsDir && re.IsDir)
                        {
                            if (le.IsLink || re.IsLink)
                                rows.Add(new CompareRow(CompareState.Unreadable, lp, rp, le, re, true, LinkNote(), []));
                            else if (!string.Equals(le.Name, re.Name, StringComparison.Ordinal))
                                rows.Add(new CompareRow(CompareState.Moved, lp, rp, le, re, true, null, []));
                        }
                        else if (le.IsDir != re.IsDir)
                        {
                            rows.Add(new CompareRow(CompareState.TypeMismatch, lp, rp, le, re, false, null, []));
                            int dirSide = le.IsDir ? Lx : Rx;
                            string dirPath = le.IsDir ? lp : rp;
                            _oneSided[dirSide].Add(dirPath);   // der Ordner samt Inhalt liegt nur auf dieser Seite
                            _typeMismatch[dirSide].Add(dirPath);
                            if (le.IsDir) _pairedFiles[Rx].Add(rp);
                            else _pairedFiles[Lx].Add(lp);
                        }
                        else
                        {
                            rows.Add(await PairFilesAsync(lp, le, rp, re, null, null).ConfigureAwait(false));
                            _pairedFiles[Lx].Add(lp);
                            _pairedFiles[Rx].Add(rp);
                        }
                    }
                    else if (rightComplete) Only(Lx, lp, le);
                    // sonst: rechts nicht ganz gelesen – keine Behauptung „nur links“
                }
                if (leftComplete)
                    foreach (FileEntry re in rightByName.Values) Only(Rx, RelPath.Combine(r.Rel, re.Name), re);
                Emit(rows);
            }

            void Only(int s, string rel, FileEntry e)
            {
                if (e.IsDir) _oneSided[s].Add(rel);
                else _only[s].Add(new CompareFile(rel, e, s == Lx));
            }

            /// <summary>Zwei Dateien desselben Pfads; mit „Inhalt“ und gleichen Merkmalen beide gelesen (bekannte Prüfsummen werden genutzt).</summary>
            async Task<CompareRow> PairFilesAsync(string lp, FileEntry le, string rp, FileEntry re, string? leftHash, string? rightHash)
            {
                CompareState state = Classify(le, re, o);
                if (state == CompareState.Equal && o.Content)
                {
                    string? note;
                    if (leftHash == null)
                    {
                        (leftHash, note) = await HashAsync(Lx, lp).ConfigureAwait(false);
                        if (note != null) return new CompareRow(CompareState.Unreadable, lp, rp, le, re, false, note, []);
                    }
                    if (rightHash == null)
                    {
                        (rightHash, note) = await HashAsync(Rx, rp).ConfigureAwait(false);
                        if (note != null) return new CompareRow(CompareState.Unreadable, lp, rp, le, re, false, note, []);
                    }
                    if (leftHash != rightHash) state = CompareState.Different;
                }
                if (state == CompareState.Equal && !string.Equals(le.Name, re.Name, StringComparison.Ordinal)) state = CompareState.Moved;   // nur die Schreibweise
                return new CompareRow(state, lp, rp, le, re, false, null, []);
            }

            // ---- Prüfsummen (eigener Thread je Datei, Wächter) ----

            /// <summary>SHA-256 einer Datei; bei einem Lesefehler oder einer hängenden Seite stattdessen der Hinweis (Seite und Grund).</summary>
            async Task<(string? Hash, string? Note)> HashAsync(int s, string rel)
            {
                if (Volatile.Read(ref _hung[s]) != 0) return (null, HungNote(s));
                var cts = CancellationTokenSource.CreateLinkedTokenSource(Token);
                var beat = new Beat(clock);
                Task<string> work = OwnThread.Run(() => Sha256(s, rel, beat.Tick, cts.Token), @"aitri-compare-hash");
                bool done;
                try
                {
                    done = await WatchAsync(work, beat, cts).ConfigureAwait(false);
                }
                catch
                {
                    cts.Cancel();
                    OwnThread.Observe(work);
                    throw;
                }
                if (!done)
                {
                    // eine einzelne langsame Datei (Cloud-Platzhalter, der erst lädt) ist nur selbst unlesbar; erst mehrere Hänger hintereinander
                    // heißen: die Seite antwortet nicht mehr (sonst wartete jede weitere Datei 10 s)
                    if (Interlocked.Increment(ref _hashStalls[s]) >= StallsUntilHung)
                    {
                        Volatile.Write(ref _hung[s], 1);
                        Trace.TraceInformation(@"FolderCompare: Lesen hängt wiederholt, Seite aufgegeben: " + Full(s, rel));
                    }
                    else Trace.TraceInformation(@"FolderCompare: Lesen hängt, Datei übersprungen: " + Full(s, rel));
                    return (null, StalledNote(s));
                }
                Interlocked.Exchange(ref _hashStalls[s], 0);
                cts.Dispose();
                try
                {
                    return (await work.ConfigureAwait(false), null);
                }
                catch (Exception x) when (x is not OperationCanceledException && JobErrors.Classify(x, Full(s, rel)) is { } fe)
                {
                    return (null, ReadNote(s, fe.Message));
                }
            }

            string Sha256(int s, string rel, Action tick, CancellationToken token)
            {
                using Stream stream = _sides[s].OpenRead(rel);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = new byte[81920];
                int n;
                while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    hash.AppendData(buffer, 0, n);
                    tick();
                }
                return Convert.ToHexString(hash.GetHashAndReset());
            }

            /// <summary>Liest die Kandidaten der Verschobenen, zwei zugleich.</summary>
            async Task HashAllAsync(List<CompareFile> files)
            {
                int next = -1;
                async Task Worker()
                {
                    int i;
                    while ((i = Interlocked.Increment(ref next)) < files.Count)
                    {
                        CompareFile f = files[i];
                        (f.Hash, f.Unreadable) = await HashAsync(f.IsLeft ? Lx : Rx, f.Rel).ConfigureAwait(false);
                    }
                }
                await Task.WhenAll(Worker(), Worker()).ConfigureAwait(false);
            }

            // ---- Ende: Einseitiges, Verschobene, umbenannte Ordner ----

            /// <summary>Liegt der Ordner (oder einer darüber) nur auf dieser Seite – sicher, weil die andere Seite den Ordner darüber ganz gelesen hat?</summary>
            bool IsOneSided(int s, string rel)
            {
                for (string dir = rel; dir.Length > 0; dir = RelPath.Parent(dir))
                    if (_oneSided[s].Contains(dir)) return true;
                return false;
            }

            async Task<List<CompareRow>> FinishAsync()
            {
                // Inhalt einseitiger Ordner; Ordner, die nur eine Seite gelesen hat, ohne dass das sicher einseitig ist, bleiben ohne Aussage
                for (int s = 0; s < 2; s++)
                    foreach (Listing listing in _listed[s].Values)
                    {
                        if (_paired.Contains(listing.Rel) || _conflicts.Contains(listing.Rel)) continue;
                        if (!IsOneSided(s, listing.Rel))
                        {
                            Trace.TraceInformation(@"FolderCompare: ohne Gegenstück gelesen, keine Aussage: " + Full(s, listing.Rel));
                            continue;
                        }
                        foreach (FileEntry e in listing.Entries)
                            if (!e.IsDir) _only[s].Add(new CompareFile(RelPath.Combine(listing.Rel, e.Name), e, s == Lx));
                    }

                List<FolderMove> moves = [];
                if (o.DetectMoved)
                {
                    detecting?.Invoke();
                    await HashAllAsync(MovedDetector.ToHash(_only[Lx], _only[Rx])).ConfigureAwait(false);
                    var left = _only[Lx].Where(f => f.Unreadable == null).ToList();
                    var right = _only[Rx].Where(f => f.Unreadable == null).ToList();
                    MovedDetector.Pair(left, right);
                    moves = FolderMoveDetector.Run(left, right,
                        _pairedFiles[Lx].Concat(_only[Lx].Where(f => f.Unreadable != null).Select(f => f.Rel)),
                        _pairedFiles[Rx].Concat(_only[Rx].Select(f => f.Rel)), new HashSet<string>(_dirEntry[Rx].Keys, _cmp), _cmp);
                }
                Token.ThrowIfCancellationRequested();
                return await BuildRowsAsync(moves).ConfigureAwait(false);
            }

            async Task<List<CompareRow>> BuildRowsAsync(List<FolderMove> moves)
            {
                var byLeft = new Dictionary<string, FolderMove>(_cmp);
                var byRight = new Dictionary<string, FolderMove>(_cmp);
                foreach (FolderMove m in moves)
                {
                    byLeft.TryAdd(m.Left, m);
                    byRight.TryAdd(m.Right, m);
                }
                var top = new List<CompareRow>();
                var kids = new Dictionary<FolderMove, List<CompareRow>>();
                foreach (FolderMove m in moves) kids[m] = [];
                void Add(CompareRow row, FolderMove? owner) => (owner == null ? top : kids[owner]).Add(row);
                FolderMove? OwnerOf(int s, string rel) => RelPath.Nearest(s == Lx ? byLeft : byRight, rel, self: false);

                // umgeschrieben und über den Pfad neu gepaart: nur Abweichungen als Kinder
                foreach (FolderMove m in moves)
                    foreach (var (l, r) in m.Repaired)
                    {
                        CompareRow row = await PairFilesAsync(l.Rel, l.Entry, r.Rel, r.Entry, l.Hash, r.Hash).ConfigureAwait(false);
                        if (row.State != CompareState.Equal) kids[m].Add(row);
                    }

                // Verschobene, Unlesbare und die übrigen Einseitigen
                var onlyFiles = new List<CompareFile>[] { [], [] };
                for (int s = 0; s < 2; s++)
                    foreach (CompareFile f in _only[s])
                    {
                        if (f.Settled) continue;
                        if (f.Unreadable != null)
                            Add(new CompareRow(CompareState.Unreadable, s == Lx ? f.Rel : null, s == Rx ? f.Rel : null, s == Lx ? f.Entry : null,
                                s == Rx ? f.Entry : null, false, f.Unreadable, []), OwnerOf(s, f.Rel));
                        else if (f.Partner != null)
                        {
                            if (s == Rx) continue;   // einmal je Paar
                            Add(new CompareRow(CompareState.Moved, f.Rel, f.Partner.Rel, f.Entry, f.Partner.Entry, false, null, []),
                                OwnerOf(Lx, f.Rel) ?? OwnerOf(Rx, f.Partner.Rel));
                        }
                        else onlyFiles[s].Add(f);
                    }
                // Ist eine Seite nicht ganz gelesen (Ordner oder Datei unlesbar, Hänger, Link, Namenskonflikt), tragen die „nur“-Zeilen der
                // anderen Seite einen Hinweis: die Datei kann im ungelesenen Teil an anderer Stelle liegen.
                bool[] incomplete = new bool[2];
                for (int s = 0; s < 2; s++)
                {
                    bool Touches(CompareRow r) => r.State == CompareState.Unreadable && (s == Lx ? r.Left : r.Right) != null;
                    incomplete[s] = Volatile.Read(ref _hung[s]) != 0 || _rows.Any(Touches) || kids.Values.Any(k => k.Any(Touches))
                        || _only[s].Any(f => f.Unreadable != null);
                }
                for (int s = 0; s < 2; s++) Collapse(s, onlyFiles[s], byLeft, byRight, Add, OwnerOf, incomplete[1 - s] ? IncompleteNote(1 - s) : null);

                // die Ordnerzeilen, verschachtelt
                CompareRow MoveRow(FolderMove m)
                {
                    List<CompareRow> children = kids[m];
                    foreach (FolderMove inner in moves)
                        if (inner.Parent == m) children.Add(MoveRow(inner));
                    return new CompareRow(CompareState.FolderMoved, m.Left, m.Right, DirEntry(Lx, m.Left), DirEntry(Rx, m.Right), true, null, Sorted(children));
                }
                foreach (FolderMove m in moves)
                    if (m.Parent == null) top.Add(MoveRow(m));
                return Sorted(top);
            }

            /// <summary>
            /// Ordner, die (nach der Erkennung) nur auf einer Seite liegen, werden zu einer Zeile mit ihrem Inhalt als Kindern (Unterordner
            /// verschachtelt). Ein Ordner, dessen Dateien alle anderswo erkannt wurden (verschoben, unlesbar), bekommt keine leere Zeile; ein
            /// wirklich leerer schon.
            /// </summary>
            void Collapse(int s, List<CompareFile> files, Dictionary<string, FolderMove> byLeft, Dictionary<string, FolderMove> byRight,
                Action<CompareRow, FolderMove?> add, Func<int, string, FolderMove?> ownerOf, string? otherIncomplete)
            {
                CompareState state = s == Lx ? CompareState.LeftOnly : CompareState.RightOnly;
                CompareRow FileRow(CompareFile f) => new(state, s == Lx ? f.Rel : null, s == Rx ? f.Rel : null, s == Lx ? f.Entry : null,
                    s == Rx ? f.Entry : null, false, Join(f.DuplicateOf == null ? null : L.F("Duplikat von {0}", f.DuplicateOf.Rel), otherIncomplete), []);

                // was die andere Seite an Ordnern hat – links in den umgeschriebenen Pfaden
                var otherDirs = new HashSet<string>(_cmp);
                if (s == Lx) otherDirs.UnionWith(_dirEntry[Rx].Keys);
                else foreach (string d in _dirEntry[Lx].Keys) otherDirs.Add(VirtualLeft(d, byLeft));

                var folders = new HashSet<string>(_cmp);
                foreach (string d in _dirEntry[s].Keys)
                {
                    if (!IsOneSided(s, d) || _typeMismatch[s].Contains(d) || (s == Lx ? byLeft : byRight).ContainsKey(d)) continue;
                    if (otherDirs.Contains(s == Lx ? VirtualLeft(d, byLeft) : d)) continue;
                    folders.Add(d);
                }
                var hasFiles = new HashSet<string>(_cmp);
                foreach (CompareFile f in _only[s])
                    for (string d = RelPath.Parent(f.Rel); d.Length > 0 && hasFiles.Add(d); d = RelPath.Parent(d)) { }

                var content = new Dictionary<string, List<CompareRow>>(_cmp);
                foreach (string d in folders) content[d] = [];
                foreach (CompareFile f in files)
                {
                    string dir = RelPath.Parent(f.Rel);
                    if (content.TryGetValue(dir, out List<CompareRow>? list)) list.Add(FileRow(f));
                    else add(FileRow(f), ownerOf(s, f.Rel));
                }
                // tiefste zuerst, damit jede Ordnerzeile ihre Unterordner schon hat
                foreach (string d in folders.OrderByDescending(RelPath.Depth).ThenBy(x => x, StringComparer.Ordinal))
                {
                    List<CompareRow> children = content[d];
                    if (children.Count == 0 && hasFiles.Contains(d)) continue;
                    FileEntry entry = _dirEntry[s][d];
                    string? note = entry.IsLink ? LinkNote()
                        : _listed[s].TryGetValue(d, out Listing? listing) ? (listing.Error == null ? null : ReadNote(s, listing.Error.Message))
                        : o.Recursive ? NotReadNote() : null;
                    var row = new CompareRow(state, s == Lx ? d : null, s == Rx ? d : null, s == Lx ? entry : null, s == Rx ? entry : null, true,
                        Join(note, otherIncomplete), Sorted(children));
                    string parent = RelPath.Parent(d);
                    if (content.TryGetValue(parent, out List<CompareRow>? up)) up.Add(row);
                    else add(row, ownerOf(s, d));
                }
            }

            /// <summary>Ein linker Ordner unter den angenommenen Umbenennungen (der nächste umbenannte Ordner darüber oder er selbst).</summary>
            string VirtualLeft(string dir, Dictionary<string, FolderMove> byLeft)
            {
                FolderMove? m = RelPath.Nearest(byLeft, dir, self: true);
                return m == null ? dir : m.Right + dir.Substring(m.Left.Length);
            }

            static List<CompareRow> Sorted(List<CompareRow> rows)
            {
                rows.Sort((a, b) => string.CompareOrdinal(a.Left ?? a.Right, b.Left ?? b.Right));
                return rows;
            }

            // ---- Hinweise ----

            static string ReadNote(int s, string reason)
                => s == Lx ? L.F("Links nicht lesbar: {0}", reason) : L.F("Rechts nicht lesbar: {0}", reason);

            static string HungNote(int s)
                => s == Lx
                    ? L.F("Links nicht erreichbar (keine Antwort seit {0} s) – Vergleich unvollständig", (int)SideTimeout.TotalSeconds)
                    : L.F("Rechts nicht erreichbar (keine Antwort seit {0} s) – Vergleich unvollständig", (int)SideTimeout.TotalSeconds);

            static string StalledNote(int s)
                => s == Lx
                    ? L.F("Links: keine Antwort beim Lesen seit {0} s", (int)SideTimeout.TotalSeconds)
                    : L.F("Rechts: keine Antwort beim Lesen seit {0} s", (int)SideTimeout.TotalSeconds);

            /// <summary>Für „nur links/rechts“: die andere Seite ist nicht ganz gelesen, die Datei kann dort im ungelesenen Teil liegen.</summary>
            static string IncompleteNote(int other)
                => other == Rx
                    ? L.T("Die rechte Seite wurde nicht ganz gelesen – die Datei kann dort an anderer Stelle liegen")
                    : L.T("Die linke Seite wurde nicht ganz gelesen – die Datei kann dort an anderer Stelle liegen");

            /// <summary>Zwei Hinweise in einer Zeile (einer kann fehlen).</summary>
            static string? Join(string? a, string? b) => a == null ? b : b == null ? a : a + @"; " + b;

            static string LinkNote() => L.T("Verknüpfung (Link oder Junction) – Inhalt nicht verglichen");

            static string NotReadNote() => L.T("Inhalt nicht gelesen");

            static string CaseConflictNote() => L.T("Mehrere Einträge, die sich nur in der Schreibweise unterscheiden – nicht verglichen");
        }
    }
}
