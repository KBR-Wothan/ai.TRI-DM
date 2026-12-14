using System;
using System.Collections.Generic;

namespace Aitri
{
    /// <summary>Ein Eintrag der Ordneransicht. Index null = Ordner ohne eigenen Eintrag im zip. Inner: Pfad im Archiv mit "/".</summary>
    public sealed record ZipNode(string Name, string Inner, bool IsDir, long Size, long PackedSize, DateTime ModifiedUtc, bool Encrypted, int? Index);

    /// <summary>
    /// Der Ordnerbaum eines zip aus den Einträgen des Zentralverzeichnisses. "\" gilt als "/", Ordner ohne eigenen Eintrag werden
    /// ergänzt, Ordner in anderer Schreibweise (nach dem übergebenen Vergleich) fallen zusammen (die erste Schreibweise gilt);
    /// Dateien gleichen Namens bleiben beide (verschiedener Index). Ordner kennen nur ihren Namen und ihren Elternordner; der
    /// volle Pfad (Inner) entsteht erst bei der Abfrage – so kostet ein Name mit tausenden Ebenen keinen quadratischen Speicher.
    /// </summary>
    public sealed class ZipTree
    {
        sealed class Folder(string name, Folder? parent)
        {
            public readonly string Name = name;
            public readonly Folder? Parent = parent;
            public Dictionary<string, Folder>? ByName;
            public int? Index;
            public DateTime? OwnTime;
            public DateTime Latest = DateTime.MinValue;
            public readonly List<Folder> Folders = [];
            public readonly List<(string Name, ZipItem Item)> Files = [];
            public long Size, Packed;
            public int FileCount;
        }

        readonly Folder _root = new("", null);
        readonly StringComparer _names;

        ZipTree(StringComparer names) => _names = names;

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
            Folder cur = _root;
            for (int i = 0; i < folders; i++) cur = Child(cur, parts[i], create: true)!;
            if (it.IsDir)
            {
                // erster eigener Eintrag gilt; Zeit und Index später doppelter Ordnereinträge bleiben außen vor
                if (cur.Index == null) { cur.Index = it.Index; cur.OwnTime = it.ModifiedUtc; }
                return;
            }
            cur.Files.Add((parts[^1], it));
            for (Folder? f = cur; f != null; f = f.Parent)
            {
                f.Size += it.Size; f.Packed += it.PackedSize; f.FileCount++;
                if (it.ModifiedUtc > f.Latest) f.Latest = it.ModifiedUtc;
            }
        }

        Folder? Child(Folder parent, string name, bool create)
        {
            if (parent.ByName != null && parent.ByName.TryGetValue(name, out Folder? f)) return f;
            if (!create) return null;
            f = new Folder(name, parent);
            (parent.ByName ??= new Dictionary<string, Folder>(_names))[name] = f;
            parent.Folders.Add(f);
            return f;
        }

        Folder? Find(string inner)
        {
            Folder? cur = _root;
            foreach (string seg in inner.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                cur = Child(cur, seg, create: false);
                if (cur == null) return null;
            }
            return cur;
        }

        static string InnerOf(Folder f)
        {
            if (f.Parent == null) return "";
            var names = new List<string>();
            for (Folder? x = f; x != null && x.Parent != null; x = x.Parent) names.Add(x.Name);
            names.Reverse();
            return string.Join('/', names);
        }

        static string Join(string inner, string name) => inner.Length == 0 ? name : inner + "/" + name;

        /// <summary>Ordner zuerst, dann Dateien, jeweils in der Reihenfolge des Archivs. "" = Wurzel.</summary>
        public IReadOnlyList<ZipNode> Children(string inner)
        {
            Folder? f = Find(inner);
            if (f == null) return [];
            string here = InnerOf(f);
            var r = new List<ZipNode>(f.Folders.Count + f.Files.Count);
            foreach (Folder d in f.Folders)
                r.Add(new ZipNode(d.Name, Join(here, d.Name), true, d.Size, d.Packed, d.OwnTime ?? (d.FileCount > 0 ? d.Latest : DateTime.MinValue), false, d.Index));
            foreach (var (name, it) in f.Files) r.Add(FileNode(here, name, it));
            return r;
        }

        static ZipNode FileNode(string folderInner, string name, ZipItem it)
            => new(name, Join(folderInner, name), false, it.Size, it.PackedSize, it.ModifiedUtc, it.Encrypted, it.Index);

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
                string here = d.Files.Count > 0 ? InnerOf(d) : "";   // der Pfad nur dort, wo Dateien liegen
                foreach (var (name, it) in d.Files) yield return FileNode(here, name, it);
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
