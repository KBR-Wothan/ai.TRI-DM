using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Der Inhalt eines zip-Archivs als Listen-Tab (Konzept 5.1, <see cref="ListKind.Zip"/>): ein Ordner im Archiv (<see cref="Inner"/>, "" =
    /// oberste Ebene) wie ein Ordner – Unterordner zuerst –, flach (<see cref="IsFlat"/>: alle Dateien darunter, Spalte „Ordner“ relativ zu
    /// <see cref="Inner"/>) oder als Namenssuche (<see cref="NameFilter"/>). Jeder Eintrag hat einen virtuellen Pfad unter
    /// <see cref="DisplayPath"/> (z. B. „…\Archiv.zip\Rechnungen\R-1043.pdf“), den es auf dem Datenträger nicht gibt; <see cref="NodeOf"/>
    /// führt ihn zum Eintrag des Archivs zurück.
    /// <para>
    /// Gelesen wird das Zentralverzeichnis (<see cref="ZipCatalog"/>) im Hintergrund: die Einträge der gezeigten Ebene erscheinen, sobald
    /// ihr Block gelesen ist; am Ende ersetzt die genaue Ansicht aus dem Ordnerbaum (<see cref="Tree"/>) die Liste. Ordner wechseln
    /// (<see cref="Child"/>, <see cref="Parent"/>) teilt den Baum – nur Strg+R liest das Archiv neu. Ein beschädigtes Archiv scheitert mit
    /// <see cref="InvalidDataException"/> („beschädigt oder kein zip“), ein Lesefehler (z. B. Netzlaufwerk weg) mit <see cref="FsException"/>
    /// „… ließ sich nicht lesen“.
    /// </para>
    /// <para>
    /// Ein zip in einem zip liegt entpackt im Temp-Ordner (<see cref="ZipFile"/>); <see cref="Outer"/> ist dann die Ansicht des äußeren
    /// Archivs, in der es lag.
    /// </para>
    /// </summary>
    public sealed class ZipSource : ListSource
    {
        readonly IFileSystem _fs;
        readonly string _baseDir;
        ZipTree? _tree;
        int _runs;
        ChildrenCache? _lastChildren;

        sealed record ChildrenCache(ZipTree Tree, string Folder, IReadOnlyList<ZipNode> Nodes);

        /// <param name="fs">Zum Lesen des Archivs.</param>
        /// <param name="zipFile">Die Datei, aus der gelesen wird (beim inneren zip die entpackte Kopie im Temp-Ordner).</param>
        /// <param name="displayPath">Wie das Archiv heißt (Pfadleiste, Pfade der Einträge): beim äußeren der Pfad der Datei.</param>
        /// <param name="inner">Ordner im Archiv mit "/" ("" = oberste Ebene).</param>
        /// <param name="flat">Alle Dateien unter <paramref name="inner"/> (flache Ansicht).</param>
        /// <param name="nameFilter">Nur Einträge, deren Name passt: mit * oder ? als Muster, sonst als Teil des Namens.</param>
        /// <param name="outer">Beim inneren zip: die Ansicht des äußeren, in der es liegt.</param>
        public ZipSource(IFileSystem fs, string zipFile, string displayPath, string inner, bool flat = false, string? nameFilter = null, ZipSource? outer = null)
        {
            ArgumentNullException.ThrowIfNull(fs);
            ArgumentException.ThrowIfNullOrEmpty(zipFile);
            ArgumentException.ThrowIfNullOrEmpty(displayPath);
            _fs = fs;
            ZipFile = zipFile;
            DisplayPath = FsPath.Normalize(displayPath);
            Inner = Clean(inner ?? "");
            IsFlat = flat;
            NameFilter = string.IsNullOrWhiteSpace(nameFilter) ? null : nameFilter.Trim();
            Outer = outer;
            _baseDir = VirtualDir(Inner);
        }

        /// <summary>Andere Ansicht desselben Archivs: teilt den schon gelesenen Ordnerbaum.</summary>
        ZipSource(ZipSource like, string inner, bool flat, string? nameFilter)
            : this(like._fs, like.ZipFile, like.DisplayPath, inner, flat, nameFilter, like.Outer)
            => _tree = like.Tree;

        public string ZipFile { get; }
        public string DisplayPath { get; }
        public string Inner { get; }
        public ZipSource? Outer { get; }
        public bool IsFlat { get; }
        public string? NameFilter { get; }

        /// <summary>Der Ordnerbaum des Archivs, sobald es einmal gelesen ist (sonst null).</summary>
        public ZipTree? Tree => Volatile.Read(ref _tree);

        internal IFileSystem Fs => _fs;

        /// <summary>„Suche: {Muster}“, „Flach: {Ordner}“ bzw. der Name des Ordners (an der Wurzel der des Archivs).</summary>
        public override string Title => NameFilter != null ? L.F("Suche: {0}", NameFilter)
            : IsFlat ? L.F("Flach: {0}", FsPath.Name(_baseDir)) : FsPath.Name(_baseDir);

        /// <summary><see cref="DisplayPath"/> und <see cref="Inner"/>: der virtuelle Ordner, den die Pfadleiste zeigt.</summary>
        public override string? BaseDir => _baseDir;

        public override ListKind Kind => ListKind.Zip;

        /// <summary>Der Ordner, in dem das (äußerste) Archiv liegt.</summary>
        public override string? HomeDir => Outer?.HomeDir ?? FsPath.Parent(DisplayPath);

        public override SortKey InitialSort => IsFlat || NameFilter != null ? SortKey.Folder : SortKey.Name;

        // ---- Ansichten ----

        /// <summary>Der Unterordner <paramref name="folderName"/> dieses Ordners (Ordneransicht).</summary>
        public ZipSource Child(string folderName)
        {
            ArgumentException.ThrowIfNullOrEmpty(folderName);
            return Folder(Inner.Length == 0 ? folderName : Inner + "/" + folderName);
        }

        /// <summary>
        /// Eine Ebene höher: aus der flachen Ansicht bzw. Namenssuche der Ordner selbst, sonst sein übergeordneter Ordner; null an der obersten
        /// Ebene (dann verlässt man das Archiv).
        /// </summary>
        public ZipSource? Parent()
        {
            if (IsFlat || NameFilter != null) return Folder(Inner);
            if (Inner.Length == 0) return null;
            int cut = Inner.LastIndexOf('/');
            return Folder(cut < 0 ? "" : Inner.Substring(0, cut));
        }

        /// <summary>Der Ordner <paramref name="inner"/> des Archivs (Ordneransicht).</summary>
        public ZipSource Folder(string inner) => new(this, inner, flat: false, nameFilter: null);

        /// <summary>Dieselbe Ansicht noch einmal (zurück aus einem inneren zip): ihr erster Lauf nimmt den schon gelesenen Baum.</summary>
        public ZipSource Copy() => new(this, Inner, IsFlat, NameFilter);

        /// <summary>
        /// Die Ordneransicht zu einem virtuellen Pfad in diesem Archiv oder einem äußeren (ein Abschnitt der Pfadleiste); null, wenn der Pfad
        /// außerhalb liegt (dann ist es ein Ordner auf dem Datenträger).
        /// </summary>
        public ZipSource? At(string virtualPath)
        {
            for (ZipSource? z = this; z != null; z = z.Outer)
                if (FsPath.RelativeTo(z.DisplayPath, virtualPath, z._fs.NameComparer) is { } rel)
                    return z.Folder(rel.Replace(FsPath.Separator, '/'));
            return null;
        }

        /// <summary>Alle Dateien unter diesem Ordner (Strg+B).</summary>
        public ZipSource AsFlat() => new(this, Inner, flat: true, nameFilter: null);

        /// <summary>Namenssuche unter diesem Ordner (Alt+F7 im zip): alle Dateien darunter, deren Name passt.</summary>
        public ZipSource Search(string nameFilter)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(nameFilter);
            return new(this, Inner, flat: true, nameFilter: nameFilter);
        }

        /// <summary>
        /// Der Eintrag des Archivs zu einem virtuellen Pfad der Liste (<see cref="PanelTab.PathOf"/>); null außerhalb des Archivs, für das
        /// Archiv selbst oder bevor es gelesen ist. Zwei Einträge gleichen Namens im selben Ordner zeigt die Liste einmal (den ersten): es gilt
        /// dieser, die genaue Schreibweise vor einer anderen.
        /// </summary>
        public ZipNode? NodeOf(string virtualPath)
        {
            ZipTree? tree = Tree;
            if (tree == null || string.IsNullOrEmpty(virtualPath)) return null;
            string? rel = FsPath.RelativeTo(DisplayPath, virtualPath, _fs.NameComparer);
            if (string.IsNullOrEmpty(rel)) return null;
            string inner = rel.Replace(FsPath.Separator, '/');
            int cut = inner.LastIndexOf('/');
            string folder = cut < 0 ? "" : inner.Substring(0, cut), name = inner.Substring(cut + 1);
            // die Einträge des zuletzt gefragten Ordners bleiben gemerkt (die Schnellansicht fragt bei jeder Cursorbewegung)
            IReadOnlyList<ZipNode> children;
            if (Volatile.Read(ref _lastChildren) is { } last && ReferenceEquals(last.Tree, tree) && string.Equals(last.Folder, folder, StringComparison.Ordinal))
                children = last.Nodes;
            else
            {
                children = tree.Children(folder);
                Volatile.Write(ref _lastChildren, new ChildrenCache(tree, folder, children));
            }
            ZipNode? like = null;
            foreach (ZipNode n in children)
            {
                if (string.Equals(n.Name, name, StringComparison.Ordinal)) return n;
                if (like == null && _fs.NameComparer.Equals(n.Name, name)) like = n;
            }
            return like;
        }

        /// <summary>Virtueller Pfad eines Eintrags des Archivs (sein <see cref="ZipNode.Inner"/>).</summary>
        public string PathOf(ZipNode node) => VirtualDir(node.Inner);

        // ---- Lesen ----

        /// <summary>
        /// Liefert die Einträge (im Hintergrund). Der erste Lauf einer Ansicht, deren Archiv schon gelesen ist, nimmt den Baum; jeder weitere
        /// (Strg+R) liest das Archiv neu.
        /// </summary>
        public override Task RunAsync(IListSink sink, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(sink);
            return Task.Run(() => Run(sink, ct), ct);
        }

        async Task Run(IListSink sink, CancellationToken ct)
        {
            ZipTree? tree = Interlocked.Increment(ref _runs) == 1 ? Tree : null;
            if (tree == null)
            {
                tree = await ReadAsync(sink, ct).ConfigureAwait(false);
                Volatile.Write(ref _tree, tree);
            }
            ct.ThrowIfCancellationRequested();
            sink.Replace(Entries(tree));
        }

        /// <summary>Liest das Zentralverzeichnis; die Einträge der gezeigten Ebene gehen schon währenddessen an <paramref name="sink"/>.</summary>
        async Task<ZipTree> ReadAsync(IListSink sink, CancellationToken ct)
        {
            var items = new List<ZipItem>();
            var early = new Early(this);
            await ReadCatalogAsync(_fs, ZipFile, FsPath.Name(DisplayPath), chunk =>
            {
                items.AddRange(chunk);
                List<ListEntry> shown = early.Take(chunk);
                if (shown.Count > 0) sink.Add(shown);
            }, ct).ConfigureAwait(false);
            return ZipTree.Build(items, _fs.NameComparer);
        }

        /// <summary>
        /// Ist <paramref name="file"/> ein zip-Archiv? Liest nur das Ende und den ersten Block des Zentralverzeichnisses (im Hintergrund).
        /// Kein zip oder beschädigt: <see cref="InvalidDataException"/>; nicht lesbar: <see cref="FsException"/> „{Name} ließ sich nicht
        /// lesen: …“.
        /// </summary>
        public static Task CheckAsync(IFileSystem fs, string file, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(fs);
            ArgumentException.ThrowIfNullOrEmpty(file);
            return Task.Run(async () =>
            {
                try { await ReadCatalogAsync(fs, file, FsPath.Name(file), _ => throw new Enough(), ct).ConfigureAwait(false); }
                catch (Enough) { }   // der erste Block ist gelesen: es ist ein zip
            }, ct);
        }

        /// <summary>Der erste Block genügt (<see cref="CheckAsync"/>).</summary>
        sealed class Enough : Exception;

        /// <summary>
        /// Öffnet <paramref name="file"/> und liest das Zentralverzeichnis (<see cref="ZipCatalog.ReadAsync"/>). Ein Lese- oder Zugriffsfehler
        /// wird zur <see cref="FsException"/> „{Name} ließ sich nicht lesen: …“ – nicht zu „beschädigt“; was <paramref name="onChunk"/> wirft,
        /// kommt unverändert.
        /// </summary>
        static async Task ReadCatalogAsync(IFileSystem fs, string file, string name, Action<IReadOnlyList<ZipItem>> onChunk, CancellationToken ct)
        {
            Stream s;
            try { s = fs.OpenRead(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Unreadable(file, name, e); }
            using (s)
            {
                try { await ZipCatalog.ReadAsync(s, onChunk, ct).ConfigureAwait(false); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Unreadable(file, name, e); }
            }
        }

        /// <summary>Das Archiv ließ sich nicht lesen (nicht: es ist beschädigt).</summary>
        static FsException Unreadable(string file, string name, Exception e)
            => new(e is FsException fe ? fe.Error : FsError.Other, file, L.F("{0} ließ sich nicht lesen: {1}", name, e.Message));

        /// <summary>Die genaue Ansicht aus dem Baum.</summary>
        List<ListEntry> Entries(ZipTree tree)
        {
            var list = new List<ListEntry>();
            if (!IsFlat && NameFilter == null)
            {
                foreach (ZipNode n in tree.Children(Inner)) list.Add(new ListEntry(_baseDir, EntryOf(n), "", Encrypted: n.Encrypted));
                return list;
            }
            string? lastFolder = null;
            string dir = _baseDir, rel = "";
            foreach (ZipNode n in tree.Files(Inner))
            {
                if (!Matches(n.Name)) continue;
                string folder = FolderOf(n.Inner);
                if (!string.Equals(folder, lastFolder, StringComparison.Ordinal))
                {
                    lastFolder = folder;
                    dir = VirtualDir(folder);
                    rel = RelativeInner(folder);
                }
                list.Add(new ListEntry(dir, EntryOf(n), rel, Encrypted: n.Encrypted));
            }
            return list;
        }

        static FileEntry EntryOf(ZipNode n) => new()
        {
            Name = n.Name,
            Kind = n.IsDir ? EntryKind.Directory : EntryKind.File,
            Size = n.Size,
            ModifiedUtc = n.ModifiedUtc,
            CreatedUtc = n.ModifiedUtc,
        };

        /// <summary>
        /// Passt der Name zur Namenssuche? Mit * oder ? als Muster (<see cref="WildcardPattern"/>), sonst als Teil des Namens; ohne Namenssuche
        /// passt jeder.
        /// </summary>
        bool Matches(string name)
        {
            if (NameFilter is not { } f) return true;
            return f.IndexOfAny(['*', '?']) >= 0 ? WildcardPattern.IsMatch(name, f) : name.Contains(f, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Ordner im Archiv relativ zu <see cref="Inner"/>, mit dem Trennzeichen der Plattform (Spalte „Ordner“).</summary>
        string RelativeInner(string folder)
        {
            string rel = Inner.Length == 0 ? folder : folder.Length > Inner.Length ? folder.Substring(Inner.Length + 1) : "";
            return rel.Replace('/', FsPath.Separator);
        }

        string VirtualDir(string inner) => inner.Length == 0 ? DisplayPath : FsPath.Normalize(FsPath.Combine(DisplayPath, inner));

        static string FolderOf(string inner)
        {
            int cut = inner.LastIndexOf('/');
            return cut < 0 ? "" : inner.Substring(0, cut);
        }

        /// <summary>"\" wie "/", ohne leere Teile und ohne Trennzeichen am Anfang und Ende.</summary>
        static string Clean(string inner)
            => string.Join('/', inner.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries));

        /// <summary>
        /// Was schon während des Lesens erscheint: die Einträge der gezeigten Ebene (Ordner einmal, in der ersten Schreibweise) bzw. in der
        /// flachen Ansicht die passenden Dateien darunter. Größe und Datum der Ordner kommen erst mit der genauen Ansicht am Ende.
        /// </summary>
        sealed class Early(ZipSource src)
        {
            readonly string[] _inner = src.Inner.Length == 0 ? [] : src.Inner.Split('/');
            readonly HashSet<string> _folders = new(src._fs.NameComparer);

            public List<ListEntry> Take(IReadOnlyList<ZipItem> chunk)
            {
                var shown = new List<ListEntry>();
                bool flat = src.IsFlat || src.NameFilter != null;
                StringComparer cmp = src._fs.NameComparer;
                foreach (ZipItem it in chunk)
                {
                    string[] parts = it.FullName.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length <= _inner.Length) continue;
                    bool below = true;
                    for (int i = 0; i < _inner.Length && below; i++) below = cmp.Equals(parts[i], _inner[i]);
                    if (!below) continue;
                    int rest = parts.Length - _inner.Length;
                    string name = parts[^1];
                    if (flat)
                    {
                        if (it.IsDir || !src.Matches(name)) continue;
                        string folder = string.Join('/', parts, 0, parts.Length - 1);
                        shown.Add(new ListEntry(src.VirtualDir(folder), File(name, it), src.RelativeInner(folder), Encrypted: it.Encrypted));
                    }
                    else if (rest == 1 && !it.IsDir) shown.Add(new ListEntry(src._baseDir, File(name, it), "", Encrypted: it.Encrypted));
                    else if (_folders.Add(parts[_inner.Length]))
                        shown.Add(new ListEntry(src._baseDir, new FileEntry { Name = parts[_inner.Length], Kind = EntryKind.Directory, ModifiedUtc = it.ModifiedUtc }, ""));
                }
                return shown;
            }

            static FileEntry File(string name, ZipItem it)
                => new() { Name = name, Kind = EntryKind.File, Size = it.Size, ModifiedUtc = it.ModifiedUtc, CreatedUtc = it.ModifiedUtc };
        }
    }
}
