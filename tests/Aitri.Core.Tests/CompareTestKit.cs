using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Eine Seite des Vergleichs im Speicher: Dateien mit Inhalt und Änderungszeit, wahlweise mit Beachtung der Groß-/Kleinschreibung (wie ein NAS),
    /// zählt die gelesenen Dateien, kann Ordner scheitern oder hängen lassen.
    /// </summary>
    public sealed class MemSide : ICompareSide
    {
        public static readonly DateTime T0 = new(2026, 3, 2, 10, 0, 0, DateTimeKind.Utc);
        static readonly char Sep = FsPath.Separator;

        readonly object _lock = new();
        readonly Dictionary<string, List<FileEntry>> _dirs;
        readonly Dictionary<string, byte[]> _content;
        readonly Dictionary<string, FsException> _failDirs;
        readonly Dictionary<string, FsException> _failReads;

        public MemSide(string root, bool caseSensitive = false)
        {
            Root = root;
            Names = caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
            _dirs = new(Names) { [""] = [] };
            _content = new(Names);
            _failDirs = new(Names);
            _failReads = new(Names);
        }

        public string Root { get; }
        public StringComparer Names { get; }

        /// <summary>Pfad mit dem Trennzeichen der Plattform aus Teilen ("A", "B", "x.pdf").</summary>
        public static string P(params string[] parts) => string.Join(Sep, parts);

        /// <summary>Legt eine Datei an (samt Ordnern); Inhalt als Text (UTF-8), Größe = Bytes.</summary>
        public MemSide File(string rel, string content, DateTime? modified = null) => File(rel, Encoding.UTF8.GetBytes(content), modified);

        public MemSide File(string rel, byte[] content, DateTime? modified = null)
        {
            lock (_lock)
            {
                string dir = Parent(rel);
                EnsureDir(dir);
                _dirs[dir].Add(new FileEntry { Name = Name(rel), Kind = EntryKind.File, Size = content.Length, ModifiedUtc = modified ?? T0 });
                _content[rel] = content;
            }
            return this;
        }

        public MemSide Dir(string rel, bool link = false)
        {
            lock (_lock)
            {
                EnsureDir(rel);
                if (link) _dirs[Parent(rel)].First(e => Names.Equals(e.Name, Name(rel))).IsLink = true;
            }
            return this;
        }

        void EnsureDir(string rel)
        {
            if (rel.Length == 0 || _dirs.ContainsKey(rel)) return;
            string parent = Parent(rel);
            EnsureDir(parent);
            _dirs[rel] = [];
            _dirs[parent].Add(new FileEntry { Name = Name(rel), Kind = EntryKind.Directory, ModifiedUtc = T0 });
        }

        static string Parent(string rel) { int i = rel.LastIndexOf(Sep); return i < 0 ? "" : rel.Substring(0, i); }
        static string Name(string rel) { int i = rel.LastIndexOf(Sep); return i < 0 ? rel : rel.Substring(i + 1); }

        /// <summary>Das Lesen dieses Ordners scheitert (Zugriff verweigert).</summary>
        public void FailDir(string rel) { lock (_lock) _failDirs[rel] = new FsException(FsError.AccessDenied, rel, "Zugriff verweigert"); }

        /// <summary>Das Lesen dieser Datei scheitert (wird gerade verwendet).</summary>
        public void FailRead(string rel) { lock (_lock) _failReads[rel] = new FsException(FsError.InUse, rel, "Wird verwendet"); }

        /// <summary>Wird zu Beginn jedes Lesens eines Ordners aufgerufen, auf dem lesenden Thread (z. B. um ihn hängen zu lassen).</summary>
        public Action<string>? Listing { get; set; }

        /// <summary>Wird bei jedem Öffnen einer Datei aufgerufen, auf dem lesenden Thread.</summary>
        public Action<string>? Opening { get; set; }

        /// <summary>Alle geöffneten Dateien (relativ).</summary>
        public ConcurrentBag<string> Opened { get; } = new();

        public IEnumerable<FileEntry> List(string relDir, CancellationToken ct)
        {
            Listing?.Invoke(relDir);
            List<FileEntry> snapshot;
            lock (_lock)
            {
                if (_failDirs.TryGetValue(relDir, out FsException? fail)) throw fail;
                if (!_dirs.TryGetValue(relDir, out List<FileEntry>? list)) throw new FsException(FsError.NotFound, relDir, "Nicht gefunden");
                snapshot = list.ToList();
            }
            foreach (FileEntry e in snapshot)
            {
                ct.ThrowIfCancellationRequested();
                yield return e;
            }
        }

        public FileEntry? Stat(string rel)
        {
            lock (_lock)
            {
                string dir = Parent(rel);
                return _dirs.TryGetValue(dir, out List<FileEntry>? list) ? list.FirstOrDefault(e => Names.Equals(e.Name, Name(rel))) : null;
            }
        }

        public Stream OpenRead(string rel)
        {
            Opening?.Invoke(rel);
            Opened.Add(rel);
            lock (_lock)
            {
                if (_failReads.TryGetValue(rel, out FsException? fail)) throw fail;
                return new MemoryStream(_content[rel], writable: false);
            }
        }
    }

    /// <summary>Hilfen der Vergleichstests.</summary>
    public static class CompareKit
    {
        public static CancellationToken Ct => TestContext.Current.CancellationToken;
        public static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

        public static string P(params string[] parts) => MemSide.P(parts);

        public static CompareOptions Opts(bool recursive = true, bool moved = true, bool content = false, bool hour = false, params string[] excludes)
            => new(recursive, moved, content, hour, excludes);

        /// <summary>Eine Uhr, deren Wartezeiten nur der Test beendet (der Wächter schlägt nie von selbst an).</summary>
        public static FakeClock HeldClock() => new(MemSide.T0) { HoldDelays = true };

        public static async Task<IReadOnlyList<CompareRow>> Run(ICompareSide l, ICompareSide r, CompareOptions? o = null,
            Action<IReadOnlyList<CompareRow>>? onRows = null, IClock? clock = null)
            => await FolderCompare.RunAsync(l, r, o ?? Opts(), onRows, null, Ct, clock ?? HeldClock()).WaitAsync(Wait, Ct);

        /// <summary>Kurzform einer Zeile zum Vergleichen: „Zustand links → rechts“.</summary>
        public static string S(CompareRow r) => r.State + " " + (r.Left ?? "-") + " > " + (r.Right ?? "-");

        public static string[] Short(IEnumerable<CompareRow> rows) => rows.Select(S).Order(StringComparer.Ordinal).ToArray();

        /// <summary>Alle Zeilen samt Kindern (in die Tiefe).</summary>
        public static IEnumerable<CompareRow> All(IEnumerable<CompareRow> rows)
        {
            foreach (CompareRow r in rows)
            {
                yield return r;
                foreach (CompareRow c in All(r.Children)) yield return c;
            }
        }

        public static async Task Until(Func<bool> cond, string what)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!cond())
            {
                if (sw.Elapsed > Wait) throw new TimeoutException(what);
                await Task.Delay(10, Ct);
            }
        }
    }
}
