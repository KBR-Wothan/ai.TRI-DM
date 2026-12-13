using System;
using System.Collections.Generic;

namespace Aitri
{
    /// <summary>Ein Eintrag der Ordneransicht. Index null = Ordner ohne eigenen Eintrag im zip. Inner: Pfad im Archiv mit "/".</summary>
    public sealed record ZipNode(string Name, string Inner, bool IsDir, long Size, long PackedSize, DateTime ModifiedUtc, bool Encrypted, int? Index);

    /// <summary>
    /// Der Ordnerbaum eines zip aus den Einträgen des Zentralverzeichnisses. "\" gilt als "/", Ordner ohne eigenen Eintrag werden
    /// ergänzt, Ordner in anderer Schreibweise (nach dem übergebenen Vergleich) fallen zusammen (die erste Schreibweise gilt);
    /// Dateien gleichen Namens bleiben beide (verschiedener Index).
    /// </summary>
    public sealed class ZipTree
    {
        sealed class Folder(string name, string inner)
        {
            public readonly string Name = name, Inner = inner;
            public int? Index;
            public DateTime? OwnTime;
            public DateTime Latest = DateTime.MinValue;
            public readonly List<Folder> Folders = [];
            public readonly List<ZipNode> Files = [];
            public long Size, Packed;
            public int FileCount;
        }

        readonly Folder _root = new("", "");
        readonly Dictionary<string, Folder> _byPath;

        ZipTree(StringComparer names) => _byPath = new Dictionary<string, Folder>(names) { [""] = _root };

        public static ZipTree Build(IEnumerable<ZipItem> items, StringComparer names)
        {
            var t = new ZipTree(names);
            foreach (ZipItem it in items) t.Add(it);
            return t;
        }

        void Add(ZipItem it)
        {
            string[] parts = it.FullName.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return;
            int folders = it.IsDir ? parts.Length : parts.Length - 1;
            var chain = new List<Folder>(folders + 1) { _root };
            Folder cur = _root;
            for (int i = 0; i < folders; i++)
            {
                string inner = cur.Inner.Length == 0 ? parts[i] : cur.Inner + "/" + parts[i];
                if (!_byPath.TryGetValue(inner, out Folder? f))
                {
                    f = new Folder(parts[i], inner);
                    _byPath[inner] = f;
                    cur.Folders.Add(f);
                }
                cur = f;
                chain.Add(f);
            }
            if (it.IsDir)
            {
                // erster eigener Eintrag gilt; Zeit und Index später doppelter Ordnereinträge bleiben außen vor
                if (cur.Index == null) { cur.Index = it.Index; cur.OwnTime = it.ModifiedUtc; }
                return;
            }
            string name = parts[^1];
            cur.Files.Add(new ZipNode(name, cur.Inner.Length == 0 ? name : cur.Inner + "/" + name, false, it.Size, it.PackedSize, it.ModifiedUtc, it.Encrypted, it.Index));
            foreach (Folder f in chain)
            {
                f.Size += it.Size; f.Packed += it.PackedSize; f.FileCount++;
                if (it.ModifiedUtc > f.Latest) f.Latest = it.ModifiedUtc;
            }
        }

        Folder? Find(string inner)
        {
            inner = inner.Replace('\\', '/').Trim('/');
            return _byPath.TryGetValue(inner, out Folder? f) ? f : null;
        }

        /// <summary>Ordner zuerst, dann Dateien, jeweils in der Reihenfolge des Archivs. "" = Wurzel.</summary>
        public IReadOnlyList<ZipNode> Children(string inner)
        {
            Folder? f = Find(inner);
            if (f == null) return [];
            var r = new List<ZipNode>(f.Folders.Count + f.Files.Count);
            foreach (Folder d in f.Folders)
                r.Add(new ZipNode(d.Name, d.Inner, true, d.Size, d.Packed, d.OwnTime ?? (d.FileCount > 0 ? d.Latest : DateTime.MinValue), false, d.Index));
            r.AddRange(f.Files);
            return r;
        }

        /// <summary>Alle Dateien unterhalb (flache Ansicht, Entpacken eines Ordners).</summary>
        public IEnumerable<ZipNode> Files(string inner)
        {
            Folder? f = Find(inner);
            if (f == null) yield break;
            var stack = new Stack<Folder>();
            stack.Push(f);
            while (stack.Count > 0)
            {
                Folder d = stack.Pop();
                foreach (ZipNode n in d.Files) yield return n;
                for (int i = d.Folders.Count - 1; i >= 0; i--) stack.Push(d.Folders[i]);
            }
        }

        public (long Size, long Packed, int Files) SizeOf(string inner)
        {
            Folder? f = Find(inner);
            return f == null ? (0, 0, 0) : (f.Size, f.Packed, f.FileCount);
        }

        public int TopLevelCount => _root.Folders.Count + _root.Files.Count;
    }
}
