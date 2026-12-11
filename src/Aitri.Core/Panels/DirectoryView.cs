using System;
using System.Collections.Generic;

namespace Aitri
{
    public enum SortKey { Name, Ext, Modified, Size, Created }

    public sealed record SelectionSummary(int Marked, int Total, long MarkedBytes);

    /// <summary>
    /// Sicht auf einen Ordner: sortierte Gesamtliste plus gefilterte, sichtbare Liste (".." immer oben). Gefiltert wird nach Text
    /// (<see cref="Filter"/>) und zugleich nach Kriterien (<see cref="Criteria"/>, UND-verknüpft).
    /// Filtern sortiert nicht neu; Markierungen hängen an den Einträgen und überleben Sortieren, Filtern und Neuladen.
    /// </summary>
    public sealed class DirectoryView
    {
        readonly StringComparer _cmp;
        readonly NaturalComparer _natural = new();
        readonly List<FileItem> _all = new();       // sortiert, ohne ".."
        readonly List<FileItem> _visible = new();   // ".." + gefilterte _all
        Dictionary<string, FileItem> _byName;
        FileItem? _parent;
        int _cursor;
        int _unfiltered;   // UnfilteredCount, beim Neuaufbau gezählt
        string _filter = "";
        FilterCriteria? _criteria;
        bool _showHidden;

        public DirectoryView(StringComparer cmp)
        {
            _cmp = cmp;
            _byName = new Dictionary<string, FileItem>(cmp);
        }

        public IReadOnlyList<FileItem> Visible => _visible;
        public SortKey Sort { get; private set; } = SortKey.Name;
        public bool Descending { get; private set; }
        public string Filter => _filter;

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

        public bool ShowHidden
        {
            get => _showHidden;
            set
            {
                if (_showHidden == value) return;
                _showHidden = value;
                Rebuild(CurrentName());
            }
        }

        int Clamp(int v) => _visible.Count == 0 ? 0 : Math.Max(0, Math.Min(v, _visible.Count - 1));

        string? CurrentName() => Current?.Entry.Name;

        // ---- Laden ----

        public void SetEntries(IEnumerable<FileEntry> entries, bool hasParent)
        {
            string? keep = CurrentName();
            var oldMarked = new HashSet<string>(_cmp);
            foreach (var i in _all) if (i.Marked) oldMarked.Add(i.Entry.Name);

            _all.Clear();
            _byName = new Dictionary<string, FileItem>(_cmp);
            foreach (var e in entries)
            {
                if (_byName.ContainsKey(e.Name)) continue;
                var item = new FileItem(e) { Marked = oldMarked.Contains(e.Name) };
                _byName[e.Name] = item;
                _all.Add(item);
            }
            _all.Sort(Compare);
            _parent = hasParent ? (_parent ?? new FileItem(new FileEntry { Name = "..", Kind = EntryKind.Directory }, true)) : null;
            Rebuild(keep);
        }

        public void AddEntries(IReadOnlyList<FileEntry> chunk)
        {
            string? keep = CurrentName();
            var add = new List<FileItem>(chunk.Count);
            foreach (var e in chunk)
            {
                if (_byName.TryGetValue(e.Name, out var existing))
                {
                    int ei = _all.IndexOf(existing);
                    if (ei >= 0) _all.RemoveAt(ei);
                    existing.SetEntry(e);
                    add.Add(existing);
                    continue;
                }
                var item = new FileItem(e);
                _byName[e.Name] = item;
                add.Add(item);
            }
            if (add.Count > 0)
            {
                add.Sort(Compare);
                Merge(add);
            }
            Rebuild(keep);
        }

        void Merge(List<FileItem> add)
        {
            var merged = new List<FileItem>(_all.Count + add.Count);
            int i = 0, j = 0;
            while (i < _all.Count && j < add.Count)
                merged.Add(Compare(_all[i], add[j]) <= 0 ? _all[i++] : add[j++]);
            while (i < _all.Count) merged.Add(_all[i++]);
            while (j < add.Count) merged.Add(add[j++]);
            _all.Clear();
            _all.AddRange(merged);
        }

        /// <summary>Wendet Änderungen aus der Ordnerüberwachung an. <c>stat</c> liefert den aktuellen Eintrag oder null (weg). Overflow behandelt der Aufrufer.</summary>
        public void Apply(IReadOnlyList<DirChange> changes, Func<string, FileEntry?> stat)
        {
            string? keepName = CurrentName();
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
            if (!_byName.Remove(name, out var it)) return null;
            int idx = _all.IndexOf(it);
            if (idx >= 0) _all.RemoveAt(idx);
            return it;
        }

        /// <summary>Legt den Eintrag neu an oder aktualisiert ihn (Markierung bleibt); gibt es ihn nicht mehr, wird er entfernt.</summary>
        bool Upsert(string name, bool marked, Func<string, FileEntry?> stat)
        {
            var e = stat(name);
            if (e == null) return Remove(name) != null;
            if (_byName.TryGetValue(name, out var item))
            {
                int idx = _all.IndexOf(item);
                if (idx >= 0) _all.RemoveAt(idx);
                item.SetEntry(e);
            }
            else
            {
                item = new FileItem(e) { Marked = marked };
                _byName[name] = item;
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

        // ---- Sortieren und Filtern ----

        public void SetSort(SortKey k) => SetSort(k, k == Sort && !Descending);

        /// <summary>Sortiert nach <paramref name="k"/> in der angegebenen Richtung (ohne Umschalten).</summary>
        public void SetSort(SortKey k, bool descending)
        {
            Sort = k;
            Descending = descending;
            string? keep = CurrentName();
            _all.Sort(Compare);
            Rebuild(keep);
        }

        public void SetFilter(string text)
        {
            _filter = text ?? "";
            Rebuild(CurrentName());
        }

        /// <summary>Setzt den Kriterienfilter (null = keiner); er wirkt zusätzlich zum Textfilter (UND).</summary>
        public void SetCriteria(FilterCriteria? c)
        {
            _criteria = c;
            Rebuild(CurrentName());
        }

        /// <summary>Leert Text- und Kriterienfilter (Esc in der Liste, Ordnerwechsel).</summary>
        public void ClearFilters()
        {
            _filter = "";
            _criteria = null;
            Rebuild(CurrentName());
        }

        /// <summary>Ordner immer oben; dann nach Schlüssel (bei Ordnern mit Größe: nur Name); bei Gleichstand nach Name.</summary>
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
                case SortKey.Size: r = da ? 0 : a.Entry.Size.CompareTo(b.Entry.Size); break;
            }
            if (r != 0) return Descending && !(da && Sort == SortKey.Size) ? -r : r;
            return Sort == SortKey.Name ? 0 : _natural.Compare(a.Entry.Name, b.Entry.Name);
        }

        bool IsShown(FileItem i)
            => _showHidden || !(i.Entry.IsHidden || i.Entry.IsSystem);

        /// <summary>Text- und Kriterienfilter (die Versteckt-Regel prüft <see cref="IsShown"/>).</summary>
        bool PassesFilters(FileItem i)
            => (_filter.Length == 0 || i.Entry.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase))
                && (_criteria == null || _criteria.Shows(i.Entry));

        void Rebuild(string? keepName, int fallbackCursor = -1)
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
            if (keepName != null)
                for (int k = 0; k < _visible.Count; k++)
                    if (_cmp.Equals(_visible[k].Entry.Name, keepName)) { idx = k; break; }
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
        /// Die Namen aller Einträge des Ordners (auch ausgeblendete und weggefilterte, ohne ".."), als Kopie – auch auf anderen Threads
        /// benutzbar. Für die Prüfung „gibt es den Namen hier schon?“ ohne Dateisystemzugriff.
        /// </summary>
        public string[] AllNames()
        {
            var names = new string[_byName.Count];
            _byName.Keys.CopyTo(names, 0);
            return names;
        }

        /// <summary>Sichtbare Markierte (ohne ".."); ohne Markierung der Eintrag unter dem Cursor.</summary>
        public IReadOnlyList<FileItem> MarkedOrCurrent()
        {
            var r = new List<FileItem>();
            foreach (var i in _visible) if (!i.IsParent && i.Marked) r.Add(i);
            if (r.Count == 0 && Current is { IsParent: false } c) r.Add(c);
            return r;
        }

        /// <summary>Markierte zählen auch dann, wenn der Filter sie ausblendet. Bytes nur von Dateien.</summary>
        public SelectionSummary Summary()
        {
            int marked = 0, total = 0;
            long bytes = 0;
            foreach (var i in _all)
            {
                if (IsShown(i)) total++;
                if (!i.Marked) continue;
                marked++;
                if (!i.Entry.IsDir) bytes += i.Entry.Size;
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

