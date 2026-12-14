using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Aitri
{
    /// <summary>Sortierschlüssel; <c>Folder</c> (Listen-Tabs): Text der Spalte „Ordner“, dann Name.</summary>
    public enum SortKey { Name, Ext, Modified, Size, Created, Folder }

    public sealed record SelectionSummary(int Marked, int Total, long MarkedBytes);

    /// <summary>
    /// Sicht auf einen Ordner bzw. eine Liste: sortierte Gesamtliste plus gefilterte, sichtbare Liste (im Ordner ".." immer oben). Gefiltert
    /// wird nach Text (<see cref="Filter"/>) und zugleich nach Kriterien (<see cref="Criteria"/>, UND-verknüpft).
    /// Filtern sortiert nicht neu; Markierungen hängen an den Einträgen und überleben Sortieren, Filtern und Neuladen.
    /// <para>
    /// Ordnermodus (<see cref="SetEntries"/>): Einträge sind über ihren Namen eindeutig. Listenmodus (<see cref="SetListEntries"/>, Listen-Tabs:
    /// Suchergebnis, flache Ansicht): Einträge aus vielen Ordnern, eindeutig über den vollen Pfad (<see cref="FileItem.FullPath"/>), ohne "..".
    /// Markierungen, Cursor, <see cref="AllNames"/> und Summen arbeiten über diesen Schlüssel.
    /// </para>
    /// </summary>
    public sealed class DirectoryView
    {
        readonly StringComparer _cmp;
        readonly NaturalComparer _natural = new();
        readonly List<FileItem> _all = new();       // sortiert, ohne ".."
        readonly List<FileItem> _visible = new();   // ".." + gefilterte _all
        Dictionary<string, FileItem> _byKey;        // Ordnermodus: Name; Listenmodus: voller Pfad
        FileItem? _parent;
        int _cursor;
        int _unfiltered;   // UnfilteredCount, beim Neuaufbau gezählt
        string _filter = "";
        FilterCriteria? _criteria;
        bool _showHidden;
        bool _list;        // Listenmodus
        string? _baseDir;  // Ausgangsordner der Liste (einheitlich geschrieben), null = mehrere Orte

        public DirectoryView(StringComparer cmp)
        {
            _cmp = cmp;
            _byKey = new Dictionary<string, FileItem>(cmp);
        }

        public IReadOnlyList<FileItem> Visible => _visible;
        public SortKey Sort { get; private set; } = SortKey.Name;
        public bool Descending { get; private set; }
        public string Filter => _filter;

        /// <summary>Die Ansicht zeigt eine Liste (Einträge über den vollen Pfad), keinen Ordner.</summary>
        public bool IsList => _list;

        /// <summary>Einträge in <see cref="Visible"/> ohne ".." (Filter und Versteckt-Regel angewandt).</summary>
        public int ShownCount => _parent != null ? _visible.Count - 1 : _visible.Count;

        /// <summary>
        /// Einträge ohne "..", die die Versteckt-Regel durchlässt, ohne Text- und Kriterienfilter. Beim Neuaufbau der Ansicht gezählt (jede
        /// Änderung der Einträge, des Filters oder der Versteckt-Regel baut sie neu auf), nicht bei jeder Statusmeldung.
        /// </summary>
        public int UnfilteredCount => _unfiltered;

        /// <summary>Alle gelesenen Einträge ohne "..", auch versteckte.</summary>
        public int AllCount => _all.Count;

        /// <summary>Der Textfilter ist nicht leer oder Kriterien sind gesetzt.</summary>
        public bool IsFiltered => _filter.Length > 0 || _criteria != null;

        /// <summary>Der Kriterienfilter (zusätzlich zum Textfilter), null = keiner.</summary>
        public FilterCriteria? Criteria => _criteria;

        public int Cursor
        {
            get => _cursor;
            set => _cursor = Clamp(value);
        }

        public FileItem? Current => _visible.Count == 0 ? null : _visible[_cursor];

        /// <summary>Setzt den Cursor auf den sichtbaren Eintrag mit diesem Namen; false (Cursor bleibt), wenn es ihn nicht gibt oder er ausgeblendet ist.</summary>
        public bool TrySelect(string name)
        {
            for (int k = 0; k < _visible.Count; k++)
                if (!_visible[k].IsParent && _cmp.Equals(_visible[k].Entry.Name, name)) { _cursor = k; return true; }
            return false;
        }

        /// <summary>
        /// Setzt den Cursor auf den sichtbaren Eintrag mit diesem vollen Pfad (Listenmodus); im Ordnermodus zählt nur der Name (die Ansicht
        /// kennt ihren Ordner nicht). False (Cursor bleibt), wenn es ihn nicht gibt oder er ausgeblendet ist.
        /// </summary>
        public bool TrySelectPath(string fullPath)
        {
            string key = _list ? FsPath.Normalize(fullPath) : FsPath.Name(fullPath);
            for (int k = 0; k < _visible.Count; k++)
                if (!_visible[k].IsParent && _cmp.Equals(_visible[k].Key, key)) { _cursor = k; return true; }
            return false;
        }

        public bool ShowHidden
        {
            get => _showHidden;
            set
            {
                if (_showHidden == value) return;
                _showHidden = value;
                Rebuild(CurrentKey());
            }
        }

        int Clamp(int v) => _visible.Count == 0 ? 0 : Math.Max(0, Math.Min(v, _visible.Count - 1));

        string? CurrentKey() => Current?.Key;

        // ---- Laden ----

        public void SetEntries(IEnumerable<FileEntry> entries, bool hasParent)
        {
            string? keep = CurrentKey();
            var oldMarked = new HashSet<string>(_cmp);
            foreach (var i in _all) if (i.Marked) oldMarked.Add(i.Key);

            _list = false;
            _baseDir = null;
            _all.Clear();
            _byKey = new Dictionary<string, FileItem>(_cmp);
            foreach (var e in entries)
            {
                if (_byKey.ContainsKey(e.Name)) continue;
                var item = new FileItem(e) { Marked = oldMarked.Contains(e.Name) };
                _byKey[e.Name] = item;
                _all.Add(item);
            }
            _all.Sort(Compare);
            _parent = hasParent ? (_parent ?? new FileItem(new FileEntry { Name = "..", Kind = EntryKind.Directory }, true)) : null;
            Rebuild(keep);
        }

        public void AddEntries(IReadOnlyList<FileEntry> chunk)
        {
            string? keep = CurrentKey();
            var add = new List<FileItem>(chunk.Count);
            foreach (var e in chunk)
            {
                if (_byKey.TryGetValue(e.Name, out var existing))
                {
                    int ei = _all.IndexOf(existing);
                    if (ei >= 0) _all.RemoveAt(ei);
                    existing.SetEntry(e);
                    add.Add(existing);
                    continue;
                }
                var item = new FileItem(e);
                _byKey[e.Name] = item;
                add.Add(item);
            }
            if (add.Count > 0)
            {
                add.Sort(Compare);
                Merge(add);
            }
            Rebuild(keep);
        }

        /// <summary>
        /// Zeigt eine Liste (Listen-Tab) mit dem Ausgangsordner <paramref name="baseDir"/> (null = mehrere Orte; für die Spalte „Ordner“). Ohne
        /// "..". Markierungen und Cursor bleiben auf Einträgen, die es weiter gibt (über den vollen Pfad) – so ersetzt eine Quelle ihre Liste
        /// (Index, dann Durchlauf; Strg+R), ohne dass die Auswahl verloren geht. Ein Pfad, der doppelt kommt, zählt einmal (der erste).
        /// </summary>
        public void SetListEntries(IEnumerable<ListEntry> entries, string? baseDir) => SetListEntries(entries, baseDir, null);

        /// <summary>
        /// Wie <see cref="SetListEntries(IEnumerable{ListEntry}, string?)"/>; vorher werden die neuen Einträge um <paramref name="pending"/>
        /// nachgeführt (eigene Änderungen, die während des Laufs der Quelle kamen – sie sah noch den alten Stand), der Reihe nach je Stapel.
        /// Erst danach zählen Markierung und Cursor über den Pfad: ein markierter, inzwischen verschobener Eintrag bleibt markiert.
        /// </summary>
        internal void SetListEntries(IEnumerable<ListEntry> entries, string? baseDir, IReadOnlyList<IReadOnlyList<PathChange>>? pending)
        {
            string? keep = CurrentKey();
            var oldMarked = new HashSet<string>(_cmp);
            foreach (var i in _all) if (i.Marked) oldMarked.Add(i.Key);

            _list = true;
            _baseDir = baseDir == null ? null : FsPath.Normalize(baseDir);
            _parent = null;
            _all.Clear();
            _byKey = new Dictionary<string, FileItem>(_cmp);
            foreach (FileItem item in Pending(entries.Select(NewItem).ToList(), pending))
            {
                if (!_byKey.TryAdd(item.Key, item)) continue;
                item.Marked = oldMarked.Contains(item.Key);
                _all.Add(item);
            }
            SortList();
            Rebuild(keep);
        }

        /// <summary>
        /// Weitere Einträge einer Liste (ein Block der Quelle); ein Pfad, den es schon gibt, bekommt den neuen Eintrag (Markierung bleibt).
        /// Zeigt die Ansicht noch keine Liste, beginnt sie eine (wie <see cref="SetListEntries(IEnumerable{ListEntry}, string?)"/>).
        /// </summary>
        public void AddListEntries(IReadOnlyList<ListEntry> chunk, string? baseDir) => AddListEntries(chunk, baseDir, null);

        /// <summary>Wie <see cref="AddListEntries(IReadOnlyList{ListEntry}, string?)"/>, die neuen Einträge vorher um <paramref name="pending"/> nachgeführt.</summary>
        internal void AddListEntries(IReadOnlyList<ListEntry> chunk, string? baseDir, IReadOnlyList<IReadOnlyList<PathChange>>? pending)
        {
            if (!_list)
            {
                SetListEntries(chunk, baseDir, pending);
                return;
            }
            string? keep = CurrentKey();
            var add = new List<FileItem>(chunk.Count);
            foreach (FileItem item in Pending(chunk.Select(NewItem).ToList(), pending))
            {
                if (_byKey.TryGetValue(item.Key, out FileItem? existing))
                {
                    int ei = _all.IndexOf(existing);
                    if (ei >= 0) _all.RemoveAt(ei);
                    else add.Remove(existing);   // im selben Block schon einmal
                    item.Marked = existing.Marked;
                }
                _byKey[item.Key] = item;
                add.Add(item);
            }
            if (add.Count > 0)
            {
                add.Sort(CompareList);
                Merge(add);
            }
            Rebuild(keep);
        }

        FileItem NewItem(ListEntry e) => FileItem.ForList(e, FsPath.Normalize(e.Dir), _baseDir, _cmp);

        /// <summary>Führt neue Listenzeilen um die Stapel <paramref name="pending"/> nach (der Reihe nach); entfernte fallen weg.</summary>
        List<FileItem> Pending(List<FileItem> items, IReadOnlyList<IReadOnlyList<PathChange>>? pending)
        {
            if (pending == null || pending.Count == 0) return items;
            foreach (IReadOnlyList<PathChange> batch in pending)
            {
                if (batch.Count == 0) continue;
                var map = new PathMap(batch, _cmp);
                items.RemoveAll(item =>
                {
                    if (!map.TryMap(item.Key, out string? to)) return false;
                    if (to == null) return true;
                    item.Relocate(to, _baseDir, _cmp);
                    return false;
                });
            }
            return items;
        }

        /// <summary>Listenmodus: ganze Liste neu sortieren (gezählt für Tests: Nachführen, das nur entfernt, sortiert nicht).</summary>
        void SortList()
        {
            ListSorts++;
            if (_all.Count < 2) return;
            FileItem[] items = _all.ToArray();
            if (!Ranked(items))
            {
                _all.Sort(CompareList);   // Zeilen ohne Listenschlüssel (nie in Listen-Tabs): der Vergleich je Paar
                return;
            }
            // Konzept 5.8 (100.000 Einträge < 200 ms): sortiert wird eine Reihe kleiner Werte (Rang statt Text, Zeit, Größe) – ohne bei
            // jedem der Millionen Vergleiche Zeile, Eintrag und Texte im Speicher aufzusuchen; dieselbe Reihenfolge wie CompareList
            Dictionary<string, int>? extRank = Sort == SortKey.Ext ? ExtRanks(items) : null;
            var rows = new SortRow[items.Length];
            for (int i = 0; i < items.Length; i++)
            {
                FileItem it = items[i];
                it.TryRanks(_rankEpoch, out int name, out int folder);
                bool dir = it.Entry.IsDir;
                long primary = Sort switch
                {
                    SortKey.Name => name,
                    SortKey.Ext => extRank![it.Ext],
                    SortKey.Modified => it.Entry.ModifiedUtc.Ticks,
                    SortKey.Created => it.Entry.CreatedUtc.Ticks,
                    SortKey.Size => dir ? DirBytes(it) : it.Entry.Size,
                    _ => folder,
                };
                rows[i] = new SortRow(primary, name, folder, dir, i);
            }
            Array.Sort(rows, new SortRowComparer(Sort, Descending, items));
            _all.Clear();
            foreach (SortRow r in rows) _all.Add(items[r.Index]);
        }

        /// <summary>
        /// Listenmodus: berechnet die Ränge für das Sortieren jetzt (am Ende des Ladens, <see cref="PanelTab"/>), damit das erste Sortieren sie
        /// nicht erst berechnen muss. Ohne Wirkung, wenn sie gelten oder es keine Liste ist.
        /// </summary>
        internal void PrepareSort()
        {
            if (_list && _all.Count > 1) Ranked(_all.ToArray());
        }

        static int _epochs;
        int _rankEpoch;

        /// <summary>
        /// Haben alle Zeilen gültige Ränge (<see cref="FileItem.TryRanks"/>)? Sonst – neue Zeilen, geänderte Namen oder Ordner – werden sie für
        /// alle neu berechnet: Name und Ordner je einmal sortiert (ordinal über die beim Laden berechneten Schlüssel). False: eine Zeile ohne
        /// Listenschlüssel.
        /// </summary>
        bool Ranked(FileItem[] items)
        {
            bool all = _rankEpoch != 0;
            foreach (FileItem it in items)
            {
                if (it.NameKey == null) return false;
                if (all && !it.TryRanks(_rankEpoch, out _, out _)) all = false;
            }
            if (all) return true;
            int epoch = Interlocked.Increment(ref _epochs);
            int[] names = Ranks(items, i => i.NameKey!);
            int[] folders = Ranks(items, i => i.FolderKey ?? "");
            for (int i = 0; i < items.Length; i++) items[i].SetRanks(epoch, names[i], folders[i]);
            _rankEpoch = epoch;
            return true;
        }

        /// <summary>Rang je Zeile nach dem ordinalen Vergleich von <paramref name="key"/>; gleiche Schlüssel haben gleichen Rang.</summary>
        static int[] Ranks(FileItem[] items, Func<FileItem, string> key)
        {
            var keys = new string[items.Length];
            var order = new int[items.Length];
            for (int i = 0; i < items.Length; i++)
            {
                keys[i] = key(items[i]);
                order[i] = i;
            }
            Array.Sort(keys, order, StringComparer.Ordinal);
            var ranks = new int[items.Length];
            int rank = 0;
            for (int i = 0; i < keys.Length; i++)
            {
                if (i > 0 && !string.Equals(keys[i], keys[i - 1], StringComparison.Ordinal)) rank++;
                ranks[order[i]] = rank;
            }
            return ranks;
        }

        /// <summary>Rang je Endung nach dem natürlichen Vergleich (wenige verschiedene).</summary>
        Dictionary<string, int> ExtRanks(FileItem[] items)
        {
            var distinct = new HashSet<string>(StringComparer.Ordinal);
            foreach (FileItem it in items) distinct.Add(it.Ext);
            var sorted = distinct.ToList();
            sorted.Sort(_natural);
            var result = new Dictionary<string, int>(StringComparer.Ordinal);
            int rank = 0;
            for (int i = 0; i < sorted.Count; i++)
            {
                if (i > 0 && _natural.Compare(sorted[i], sorted[i - 1]) != 0) rank++;
                result[sorted[i]] = rank;
            }
            return result;
        }

        readonly record struct SortRow(long Primary, int Name, int Folder, bool Dir, int Index);

        /// <summary>Die Reihenfolge von <see cref="CompareList"/> über <see cref="SortRow"/>; nur bei völligem Gleichstand der volle Pfad.</summary>
        sealed class SortRowComparer(SortKey sort, bool descending, FileItem[] items) : IComparer<SortRow>
        {
            public int Compare(SortRow a, SortRow b)
            {
                if (a.Dir != b.Dir) return a.Dir ? -1 : 1;
                int r;
                if (sort == SortKey.Folder)
                {
                    r = a.Folder.CompareTo(b.Folder);
                    if (r != 0) return descending ? -r : r;
                    r = a.Name.CompareTo(b.Name);
                }
                else
                {
                    r = a.Primary.CompareTo(b.Primary);
                    if (r != 0) return descending ? -r : r;
                    r = sort == SortKey.Name ? 0 : a.Name.CompareTo(b.Name);
                    if (r == 0) r = a.Folder.CompareTo(b.Folder);
                }
                return r != 0 ? r : Math.Sign(string.CompareOrdinal(items[a.Index].Key, items[b.Index].Key));
            }
        }

        /// <summary>Wie oft die Liste ganz neu sortiert wurde (für Tests).</summary>
        internal int ListSorts { get; private set; }

        /// <summary>
        /// Ein Stapel <see cref="PathChange"/> als gleichzeitige Abbildung alter auf neue Pfade: ein Pfad selbst oder sein tiefster Vorfahr,
        /// der sich geändert hat. Vorfahren werden ohne Teilzeichenketten nachgeschlagen, wo der Vergleicher Spannen kann.
        /// </summary>
        sealed class PathMap
        {
            readonly Dictionary<string, string?> _map;
            readonly Dictionary<string, string?>.AlternateLookup<ReadOnlySpan<char>> _lookup;
            readonly bool _spans;

            public PathMap(IReadOnlyList<PathChange> changes, StringComparer cmp)
            {
                _map = new Dictionary<string, string?>(cmp);
                foreach (PathChange ch in changes) _map[FsPath.Normalize(ch.From)] = ch.To == null ? null : FsPath.Normalize(ch.To);
                _spans = _map.TryGetAlternateLookup(out _lookup);
            }

            /// <summary>True, wenn der Pfad betroffen ist; <paramref name="to"/> ist dann sein neuer Pfad oder null (entfernt).</summary>
            public bool TryMap(string key, out string? to)
            {
                if (_map.TryGetValue(key, out to)) return true;
                for (int i = key.Length - 1; i > 0; i--)
                {
                    if (!FsPath.IsSeparator(key[i])) continue;
                    bool found = _spans ? _lookup.TryGetValue(key.AsSpan(0, i), out to) : _map.TryGetValue(key.Substring(0, i), out to);
                    if (!found) continue;
                    if (to != null) to += key.Substring(i);
                    return true;
                }
                to = null;
                return false;
            }
        }

        void Merge(List<FileItem> add)
        {
            var merged = new List<FileItem>(_all.Count + add.Count);
            int i = 0, j = 0;
            // je Modus eine eigene Schleife: der Ordnermodus vergleicht genau wie vor den Listen (ohne zusätzliche Abfrage je Vergleich)
            if (_list)
            {
                while (i < _all.Count && j < add.Count)
                    merged.Add(CompareList(_all[i], add[j]) <= 0 ? _all[i++] : add[j++]);
            }
            else
            {
                while (i < _all.Count && j < add.Count)
                    merged.Add(Compare(_all[i], add[j]) <= 0 ? _all[i++] : add[j++]);
            }
            while (i < _all.Count) merged.Add(_all[i++]);
            while (j < add.Count) merged.Add(add[j++]);
            _all.Clear();
            _all.AddRange(merged);
        }

        /// <summary>Wendet Änderungen aus der Ordnerüberwachung an. <c>stat</c> liefert den aktuellen Eintrag oder null (weg). Overflow behandelt der Aufrufer.</summary>
        public void Apply(IReadOnlyList<DirChange> changes, Func<string, FileEntry?> stat)
        {
            string? keepName = CurrentKey();
            int oldCursor = _cursor;
            bool any = false;
            foreach (var ch in changes)
            {
                switch (ch.Kind)
                {
                    case DirChangeKind.Deleted:
                        any |= Remove(ch.Name) != null;
                        break;
                    case DirChangeKind.Created:
                    case DirChangeKind.Changed:
                        any |= Upsert(ch.Name, false, stat);
                        break;
                    case DirChangeKind.Renamed:
                        if (keepName != null && ch.OldName != null && _cmp.Equals(keepName, ch.OldName)) keepName = ch.Name;
                        var old = ch.OldName == null ? null : Remove(ch.OldName);
                        any |= Upsert(ch.Name, old?.Marked ?? false, stat) | old != null;
                        break;
                }
            }
            if (!any) return;
            Rebuild(keepName, oldCursor);
        }

        FileItem? Remove(string name)
        {
            if (!_byKey.Remove(name, out var it)) return null;
            int idx = _all.IndexOf(it);
            if (idx >= 0) _all.RemoveAt(idx);
            return it;
        }

        /// <summary>Legt den Eintrag neu an oder aktualisiert ihn (Markierung bleibt); gibt es ihn nicht mehr, wird er entfernt.</summary>
        bool Upsert(string name, bool marked, Func<string, FileEntry?> stat)
        {
            var e = stat(name);
            if (e == null) return Remove(name) != null;
            if (_byKey.TryGetValue(name, out var item))
            {
                int idx = _all.IndexOf(item);
                if (idx >= 0) _all.RemoveAt(idx);
                item.SetEntry(e);
            }
            else
            {
                item = new FileItem(e) { Marked = marked };
                _byKey[name] = item;
            }
            InsertSorted(item);
            return true;
        }

        void InsertSorted(FileItem item)
        {
            int lo = 0, hi = _all.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) >>> 1;
                if (Compare(_all[mid], item) < 0) lo = mid + 1; else hi = mid;
            }
            _all.Insert(lo, item);
        }

        /// <summary>
        /// Führt eigene Änderungen nach (Listenmodus; im Ordnermodus sorgt die Ordnerüberwachung dafür): ein entfernter Pfad nimmt den Eintrag
        /// (und alles darunter) heraus; ein verschobener bzw. umbenannter gibt dem Eintrag – und allem unter einem verschobenen Ordner – den
        /// neuen Pfad (Markierung und Cursor bleiben). Neue Dateien erscheinen nicht. Der Stapel ist eine gleichzeitige Abbildung alter auf
        /// neue Pfade (<see cref="Job.PathChanges"/>); je Eintrag gilt die tiefste passende Änderung; Pfade werden über <paramref name="cmp"/>
        /// verglichen. Neu sortiert wird nur, wenn ein Eintrag einen neuen Pfad bekam – Entfernen erhält die Reihenfolge.
        /// </summary>
        public void ApplyPathChanges(IReadOnlyList<PathChange> changes, StringComparer cmp)
        {
            if (!_list || changes.Count == 0 || _all.Count == 0) return;
            var map = new PathMap(changes, cmp);
            var hits = new List<(FileItem Item, string? NewPath)>();
            foreach (FileItem item in _all)
                if (map.TryMap(item.Key, out string? to)) hits.Add((item, to));
            if (hits.Count == 0) return;

            FileItem? current = Current;
            int oldCursor = _cursor;
            foreach (var (item, _) in hits) _byKey.Remove(item.Key);
            var gone = new HashSet<FileItem>(ReferenceEqualityComparer.Instance);
            bool relocated = false;
            foreach (var (item, newPath) in hits)
            {
                if (newPath == null)
                {
                    gone.Add(item);
                    continue;
                }
                item.Relocate(newPath, _baseDir, _cmp);
                relocated = true;
                // am Ziel stand schon ein Eintrag der Liste (ersetzt): der nachgeführte bleibt, mit seiner Markierung
                if (_byKey.TryGetValue(item.Key, out FileItem? replaced) && !ReferenceEquals(replaced, item)) gone.Add(replaced);
                _byKey[item.Key] = item;
            }
            if (gone.Count > 0) _all.RemoveAll(gone.Contains);
            if (relocated) SortList();
            Rebuild(current != null && !gone.Contains(current) ? current.Key : null, oldCursor);
        }

        // ---- Sortieren und Filtern ----

        public void SetSort(SortKey k) => SetSort(k, k == Sort && !Descending);

        /// <summary>Sortiert nach <paramref name="k"/> in der angegebenen Richtung (ohne Umschalten).</summary>
        public void SetSort(SortKey k, bool descending)
        {
            Sort = k;
            Descending = descending;
            string? keep = CurrentKey();
            if (_list) SortList();
            else _all.Sort(Compare);
            Rebuild(keep);
        }

        /// <summary>
        /// Ein Ordner hat eine berechnete Größe bekommen: bei „nach Größe sortiert“ ordnet sich die Ansicht neu (der Cursor bleibt auf seinem
        /// Eintrag), sonst nichts.
        /// </summary>
        internal void SizesChanged()
        {
            if (Sort != SortKey.Size) return;
            SetSort(Sort, Descending);
        }

        public void SetFilter(string text)
        {
            _filter = text ?? "";
            Rebuild(CurrentKey());
        }

        /// <summary>Setzt den Kriterienfilter (null = keiner); er wirkt zusätzlich zum Textfilter (UND).</summary>
        public void SetCriteria(FilterCriteria? c)
        {
            _criteria = c;
            Rebuild(CurrentKey());
        }

        /// <summary>Leert Text- und Kriterienfilter (Esc in der Liste, Ordnerwechsel).</summary>
        public void ClearFilters()
        {
            _filter = "";
            _criteria = null;
            Rebuild(CurrentKey());
        }

        /// <summary>
        /// Ordnermodus: Ordner immer oben; dann nach Schlüssel (bei Ordnern nach Größe: die berechnete Größe, unberechnete gelten als 0); bei Gleichstand nach Name. Unverändert wie
        /// vor den Listen – sortiert wird hier oft über 100.000 Einträge (Konzept 5.7); <see cref="SortKey.Folder"/> gibt es im Ordner nicht
        /// (es fiele auf den Namen zurück).
        /// </summary>
        int Compare(FileItem a, FileItem b)
        {
            bool da = a.Entry.IsDir, db = b.Entry.IsDir;
            if (da != db) return da ? -1 : 1;
            int r = 0;
            switch (Sort)
            {
                case SortKey.Name: r = _natural.Compare(a.Entry.Name, b.Entry.Name); break;
                case SortKey.Ext: r = _natural.Compare(a.Ext, b.Ext); break;
                case SortKey.Modified: r = a.Entry.ModifiedUtc.CompareTo(b.Entry.ModifiedUtc); break;
                case SortKey.Created: r = a.Entry.CreatedUtc.CompareTo(b.Entry.CreatedUtc); break;
                case SortKey.Size: r = da ? DirBytes(a).CompareTo(DirBytes(b)) : a.Entry.Size.CompareTo(b.Entry.Size); break;
            }
            if (r != 0) return Descending ? -r : r;
            return Sort == SortKey.Name ? 0 : _natural.Compare(a.Entry.Name, b.Entry.Name);
        }

        /// <summary>
        /// Listenmodus: wie <see cref="Compare"/>, dazu „Ordner“ (der Text der Spalte, Pfadtrennzeichen vor jedem anderen Zeichen –
        /// <see cref="FileItem.FolderKey"/>, dann Name); bei Gleichstand nach Name und danach nach Ordner (gleiche Namen aus verschiedenen
        /// Ordnern stehen fest). Name und Ordner werden über die beim Laden berechneten Schlüssel (<see cref="FileItem.NameKey"/>,
        /// <see cref="FileItem.FolderKey"/>, <see cref="NaturalComparer.SortKey"/>) ordinal verglichen – dieselbe Reihenfolge wie der natürliche
        /// Vergleich, aber ohne ihn bei jedem der Millionen Vergleiche neu zu rechnen (Konzept 5.8: 100.000 Einträge &lt; 200 ms).
        /// </summary>
        int CompareList(FileItem a, FileItem b)
        {
            bool da = a.Entry.IsDir, db = b.Entry.IsDir;
            if (da != db) return da ? -1 : 1;
            int r = 0;
            if (Sort == SortKey.Folder)
            {
                r = Math.Sign(string.CompareOrdinal(a.FolderKey ?? "", b.FolderKey ?? ""));
                if (r != 0) return Descending ? -r : r;
                r = Math.Sign(string.CompareOrdinal(NameKeyOf(a), NameKeyOf(b)));
            }
            else
            {
                switch (Sort)
                {
                    case SortKey.Name: r = Math.Sign(string.CompareOrdinal(NameKeyOf(a), NameKeyOf(b))); break;
                    case SortKey.Ext: r = _natural.Compare(a.Ext, b.Ext); break;
                    case SortKey.Modified: r = a.Entry.ModifiedUtc.CompareTo(b.Entry.ModifiedUtc); break;
                    case SortKey.Created: r = a.Entry.CreatedUtc.CompareTo(b.Entry.CreatedUtc); break;
                    case SortKey.Size: r = da ? DirBytes(a).CompareTo(DirBytes(b)) : a.Entry.Size.CompareTo(b.Entry.Size); break;
                }
                if (r != 0) return Descending ? -r : r;
                if (Sort != SortKey.Name) r = Math.Sign(string.CompareOrdinal(NameKeyOf(a), NameKeyOf(b)));
                if (r != 0) return r;
                r = Math.Sign(string.CompareOrdinal(a.FolderKey ?? "", b.FolderKey ?? ""));
            }
            return r != 0 ? r : string.CompareOrdinal(a.Key, b.Key);
        }

        /// <summary>Größe für das Sortieren nach Größe: ein berechneter Ordner (<see cref="FileItem.DirSize"/>) nach seinen Bytes, sonst 0.</summary>
        static long DirBytes(FileItem i) => i.DirSize?.Bytes ?? 0;

        /// <summary>Der Namensschlüssel einer Listenzeile (beim Laden berechnet); eine Zeile ohne (nie in Listen) bekommt ihn hier.</summary>
        static string NameKeyOf(FileItem i) => i.NameKey ?? NaturalComparer.SortKey(i.Entry.Name);

        bool IsShown(FileItem i)
            => _showHidden || !(i.Entry.IsHidden || i.Entry.IsSystem);

        /// <summary>Text- und Kriterienfilter (die Versteckt-Regel prüft <see cref="IsShown"/>).</summary>
        bool PassesFilters(FileItem i)
            => (_filter.Length == 0 || i.Entry.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase))
                && (_criteria == null || _criteria.Shows(i.Entry));

        void Rebuild(string? keepKey, int fallbackCursor = -1)
        {
            int oldCursor = fallbackCursor >= 0 ? fallbackCursor : _cursor;
            _visible.Clear();
            if (_parent != null) _visible.Add(_parent);
            int unfiltered = 0;
            foreach (var i in _all)
            {
                if (!IsShown(i)) continue;
                unfiltered++;
                if (PassesFilters(i)) _visible.Add(i);
            }
            _unfiltered = unfiltered;

            int idx = -1;
            if (keepKey != null)
                for (int k = 0; k < _visible.Count; k++)
                    if (_cmp.Equals(_visible[k].Key, keepKey)) { idx = k; break; }
            _cursor = Clamp(idx >= 0 ? idx : oldCursor);
        }

        // ---- Markieren ----

        public void ToggleMark()
        {
            var c = Current;
            if (c != null && !c.IsParent) c.Marked = !c.Marked;
        }

        /// <summary>Markiert (oder entmarkiert) sichtbare Dateien, deren Name zu einem der Muster ("*.pdf;*.docx") passt. Ordner bleiben unberührt.</summary>
        public void MarkPattern(string patterns, bool mark)
        {
            foreach (var i in _visible)
                if (!i.IsParent && !i.Entry.IsDir && WildcardPattern.IsMatch(i.Entry.Name, patterns)) i.Marked = mark;
        }

        /// <summary>
        /// Markiert (oder entmarkiert) sichtbare Einträge, die die Kriterien meinen (<see cref="FilterCriteria.Selects"/>): Ordner nur mit
        /// „nur Ordner“, ".." nie.
        /// </summary>
        public void MarkCriteria(FilterCriteria c, bool mark)
        {
            foreach (var i in _visible)
                if (!i.IsParent && c.Selects(i.Entry)) i.Marked = mark;
        }

        public void InvertMarks()
        {
            foreach (var i in _visible) if (!i.IsParent) i.Marked = !i.Marked;
        }

        public void MarkAll()
        {
            foreach (var i in _visible) if (!i.IsParent) i.Marked = true;
        }

        public void UnmarkAll()
        {
            foreach (var i in _all) i.Marked = false;
        }

        /// <summary>
        /// Die Schlüssel aller Einträge (auch ausgeblendete und weggefilterte, ohne "..") als Kopie – auch auf anderen Threads benutzbar. Im
        /// Ordnermodus die Namen (für die Prüfung „gibt es den Namen hier schon?“ ohne Dateisystemzugriff), im Listenmodus die vollen Pfade.
        /// </summary>
        public string[] AllNames()
        {
            var names = new string[_byKey.Count];
            _byKey.Keys.CopyTo(names, 0);
            return names;
        }

        /// <summary>
        /// Listenmodus: die Namen, die mehrmals vorkommen (gleiche Namen aus verschiedenen Ordnern, auch ausgeblendete), Vergleich wie die
        /// Ansicht; im Ordnermodus leer (Namen sind dort eindeutig). Für Anzeigen, die sagen müssen, welcher Eintrag gemeint ist.
        /// </summary>
        public IReadOnlySet<string> AmbiguousNames()
        {
            var twice = new HashSet<string>(_cmp);
            if (!_list) return twice;
            var seen = new HashSet<string>(_cmp);
            foreach (FileItem i in _all)
                if (!seen.Add(i.Entry.Name)) twice.Add(i.Entry.Name);
            return twice;
        }

        /// <summary>Sichtbare Markierte (ohne ".."); ohne Markierung der Eintrag unter dem Cursor.</summary>
        public IReadOnlyList<FileItem> MarkedOrCurrent()
        {
            var r = new List<FileItem>();
            foreach (var i in _visible) if (!i.IsParent && i.Marked) r.Add(i);
            if (r.Count == 0 && Current is { IsParent: false } c) r.Add(c);
            return r;
        }

        /// <summary>Markierte zählen auch dann, wenn der Filter sie ausblendet. Bytes: Dateien und Ordner, deren Größe berechnet ist.</summary>
        public SelectionSummary Summary()
        {
            int marked = 0, total = 0;
            long bytes = 0;
            foreach (var i in _all)
            {
                if (IsShown(i)) total++;
                if (!i.Marked) continue;
                marked++;
                bytes += i.Entry.IsDir ? DirBytes(i) : i.Entry.Size;
            }
            return new SelectionSummary(marked, total, bytes);
        }

        /// <summary>Nächster Eintrag ab <paramref name="start"/> (einschließlich), dessen Name mit dem Präfix beginnt; läuft am Ende um. -1 = keiner.</summary>
        public int FindPrefix(string prefix, int start)
        {
            int n = _visible.Count;
            if (n == 0 || prefix.Length == 0) return -1;
            start = ((start % n) + n) % n;
            for (int k = 0; k < n; k++)
            {
                int i = (start + k) % n;
                var it = _visible[i];
                if (!it.IsParent && it.Entry.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }
    }
}
