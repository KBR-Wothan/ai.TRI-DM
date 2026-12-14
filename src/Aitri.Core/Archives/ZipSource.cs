using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Der Inhalt eines zip-Archivs als Listen-Tab (Konzept 5.1, <see cref="ListKind.Zip"/>): ein Ordner im Archiv (<see cref="Inner"/>, "" =
    /// oberste Ebene) wie ein Ordner – Unterordner zuerst –, flach (<see cref="IsFlat"/>: alle Dateien darunter, Spalte „Ordner“ relativ zum
    /// gezeigten Ordner) oder als Namenssuche (<see cref="NameFilter"/>).
    /// <para>
    /// Jeder Eintrag hat einen virtuellen Pfad unter <see cref="DisplayPath"/> (z. B. „…\Archiv.zip\Rechnungen\R-1043.pdf“), den es auf dem
    /// Datenträger nicht gibt; <see cref="NodeOf"/> führt ihn genau zu seinem Eintrag zurück. Die Teile dieses Pfads sind die Namen im Archiv,
    /// soweit sie als Namen taugen: ein Teil, den <see cref="ZipSafety.Reject"/> ablehnt („..“, „.“, Laufwerk, verbotene Zeichen, reservierte
    /// Namen), erscheint unter <see cref="ZipSafety.SafeName"/> („..“ → „__“) – so führt kein virtueller Pfad, auch nach dem Auflösen durch das
    /// System, aus dem Archiv hinaus. Zwei Einträge, die im selben Ordner gleich hießen (doppelt im Archiv, nur in Groß-/Kleinschreibung
    /// verschieden, oder nach dem Ersetzen), bekommen beide eine Zeile: der zweite heißt „a (2).txt“. Den Namen im Archiv zeigen die
    /// Eigenschaften (<see cref="ZipNode.Inner"/>).
    /// </para>
    /// <para>
    /// Gelesen wird das Zentralverzeichnis (<see cref="ZipCatalog"/>) im Hintergrund: die Einträge der gezeigten Ebene erscheinen, sobald
    /// ihr Block gelesen ist; am Ende ersetzt die genaue Ansicht aus dem Ordnerbaum (<see cref="Tree"/>) die Liste. Ordner wechseln
    /// (<see cref="Child"/>, <see cref="Parent"/>) teilt den Baum und die Namen – nur Strg+R liest das Archiv neu. Ein beschädigtes Archiv
    /// scheitert mit <see cref="InvalidDataException"/> („beschädigt oder kein zip“), ein Lesefehler (z. B. Netzlaufwerk weg) mit
    /// <see cref="FsException"/> „… ließ sich nicht lesen“.
    /// </para>
    /// <para>
    /// Ein zip in einem zip liegt entpackt im Temp-Ordner (<see cref="ZipFile"/>); <see cref="Outer"/> ist dann die Ansicht des äußeren
    /// Archivs, in der es lag.
    /// </para>
    /// </summary>
    public sealed class ZipSource : ListSource
    {
        readonly IFileSystem _fs;
        string _baseDir;
        Names? _names;
        int _runs;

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

        /// <summary>Andere Ansicht desselben Archivs: teilt den schon gelesenen Ordnerbaum samt seinen virtuellen Namen.</summary>
        ZipSource(ZipSource like, string inner, bool flat, string? nameFilter)
            : this(like._fs, like.ZipFile, like.DisplayPath, inner, flat, nameFilter, like.Outer)
        {
            _names = like.Shared;
            _baseDir = VirtualDir(Inner);
        }

        public string ZipFile { get; }
        public string DisplayPath { get; }
        public string Inner { get; }
        public ZipSource? Outer { get; }
        public bool IsFlat { get; }
        public string? NameFilter { get; }

        /// <summary>Der Ordnerbaum des Archivs, sobald es einmal gelesen ist (sonst null).</summary>
        public ZipTree? Tree => Shared?.Tree;

        Names? Shared => Volatile.Read(ref _names);

        internal IFileSystem Fs => _fs;

        /// <summary>„Suche: {Muster}“, „Flach: {Ordner}“ bzw. der Name des Ordners (an der Wurzel der des Archivs).</summary>
        public override string Title => NameFilter != null ? L.F("Suche: {0}", NameFilter)
            : IsFlat ? L.F("Flach: {0}", FsPath.Name(_baseDir)) : FsPath.Name(_baseDir);

        /// <summary><see cref="DisplayPath"/> und <see cref="Inner"/>: der virtuelle Ordner, den die Pfadleiste zeigt.</summary>
        public override string? BaseDir => _baseDir;

        public override ListKind Kind => ListKind.Zip;

        /// <summary>Nur flach und im Suchergebnis haben die Einträge einen Ordner im Archiv; die Ordneransicht zeigt eine Ebene wie ein Ordner-Tab.</summary>
        public override bool HasFolders => IsFlat || NameFilter != null;

        /// <summary>Der Ordner, in dem das (äußerste) Archiv liegt.</summary>
        public override string? HomeDir => Outer?.HomeDir ?? FsPath.Parent(DisplayPath);

        public override SortKey InitialSort => IsFlat || NameFilter != null ? SortKey.Folder : SortKey.Name;

        // ---- Ansichten ----

        /// <summary>Der Unterordner <paramref name="folderName"/> (Name im Archiv) dieses Ordners (Ordneransicht).</summary>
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
            return Folder(FolderOf(Inner));
        }

        /// <summary>Der Ordner <paramref name="inner"/> (Pfad im Archiv) des Archivs (Ordneransicht).</summary>
        public ZipSource Folder(string inner) => new(this, inner, flat: false, nameFilter: null);

        /// <summary>Dieselbe Ansicht noch einmal (zurück aus einem inneren zip): ihr erster Lauf nimmt den schon gelesenen Baum.</summary>
        public ZipSource Copy() => new(this, Inner, IsFlat, NameFilter);

        /// <summary>
        /// Die Ordneransicht zu einem virtuellen Pfad in diesem Archiv oder einem äußeren (ein Abschnitt der Pfadleiste); null, wenn der Pfad
        /// außerhalb liegt (dann ist es ein Ordner auf dem Datenträger) oder zu keinem Ordner des Archivs gehört.
        /// </summary>
        public ZipSource? At(string virtualPath)
        {
            for (ZipSource? z = this; z != null; z = z.Outer)
            {
                string? rel = FsPath.RelativeTo(z.DisplayPath, virtualPath, z._fs.NameComparer);
                if (rel == null) continue;
                if (rel.Length == 0) return z.Folder("");
                return z.NodeOf(virtualPath) is { IsDir: true } dir ? z.Folder(dir.Inner) : null;
            }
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
        /// Der Eintrag des Archivs zu einem virtuellen Pfad der Liste (<see cref="PanelTab.PathOf"/>) – genau einer je Pfad, über die virtuellen
        /// Namen (<see cref="PathOf"/>); null außerhalb des Archivs, für das Archiv selbst, für einen unbekannten Namen oder bevor es gelesen ist.
        /// </summary>
        public ZipNode? NodeOf(string virtualPath)
        {
            Names? names = Shared;
            if (names == null || string.IsNullOrEmpty(virtualPath)) return null;
            string? rel = FsPath.RelativeTo(DisplayPath, virtualPath, _fs.NameComparer);
            if (string.IsNullOrEmpty(rel)) return null;
            string folder = "";
            ZipNode? node = null;
            foreach (string seg in rel.Split(FsPath.Separator))
            {
                if (node != null)
                {
                    if (!node.IsDir) return null;
                    folder = node.Inner;
                }
                if (!names.Of(folder).ByName.TryGetValue(seg, out node)) return null;
            }
            return node;
        }

        /// <summary>Virtueller Pfad eines Eintrags des Archivs (so heißt er in der Liste).</summary>
        public string PathOf(ZipNode node)
        {
            ArgumentNullException.ThrowIfNull(node);
            string folder = FolderOf(node.Inner);
            return FsPath.Combine(VirtualDir(folder), NameOf(node, folder));
        }

        /// <summary>Der virtuelle Name eines Eintrags in seinem Ordner <paramref name="folder"/> (ohne gelesenen Baum: der sichere Name).</summary>
        string NameOf(ZipNode node, string folder)
        {
            if (Shared is { } names && names.Of(folder).NameOf(node) is { } name) return name;
            return ZipSafety.SafeName(node.Name, _fs);
        }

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
            Names? names = Interlocked.Increment(ref _runs) == 1 ? Shared : null;
            if (names == null)
            {
                ZipTree tree = await ReadAsync(sink, ct).ConfigureAwait(false);
                names = new Names(tree, _fs);
                Volatile.Write(ref _names, names);
                _baseDir = VirtualDir(Inner);
            }
            ct.ThrowIfCancellationRequested();
            sink.Replace(Entries(names));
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

        /// <summary>Die genaue Ansicht aus dem Baum, mit den virtuellen Namen.</summary>
        List<ListEntry> Entries(Names names)
        {
            var list = new List<ListEntry>();
            if (!IsFlat && NameFilter == null)
            {
                foreach (var (node, name) in names.Of(Inner).Rows)
                    list.Add(new ListEntry(_baseDir, EntryOf(node, name), "", Encrypted: node.Encrypted));
                return list;
            }
            string? lastFolder = null;
            string dir = _baseDir, rel = "";
            Listing listing = names.Of(Inner);
            foreach (ZipNode n in names.Tree.Files(Inner))
            {
                if (!Matches(n.Name)) continue;
                string folder = FolderOf(n.Inner);
                if (!string.Equals(folder, lastFolder, StringComparison.Ordinal))
                {
                    lastFolder = folder;
                    dir = VirtualDir(folder);
                    rel = FsPath.RelativeTo(_baseDir, dir, _fs.NameComparer) ?? "";
                    listing = names.Of(folder);
                }
                list.Add(new ListEntry(dir, EntryOf(n, listing.NameOf(n) ?? ZipSafety.SafeName(n.Name, _fs)), rel, Encrypted: n.Encrypted));
            }
            return list;
        }

        static FileEntry EntryOf(ZipNode n, string name) => new()
        {
            Name = name,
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

        /// <summary>
        /// Der virtuelle Ordner zu einem Ordner im Archiv: je Teil sein virtueller Name (aus dem gelesenen Baum; davor der sichere Name). Nie
        /// ein Teil „..“ oder „.“: der Pfad bleibt unter <see cref="DisplayPath"/>.
        /// </summary>
        string VirtualDir(string inner)
        {
            if (inner.Length == 0) return DisplayPath;
            Names? names = Shared;
            string path = DisplayPath, cur = "";
            foreach (string seg in inner.Split('/'))
            {
                string? name = names?.Of(cur).FolderNameOf(seg);
                path = FsPath.Combine(path, name ?? ZipSafety.SafeName(seg, _fs));
                cur = cur.Length == 0 ? seg : cur + "/" + seg;
            }
            return path;
        }

        /// <summary>Der Ordner eines Pfads im Archiv ("" = oberste Ebene).</summary>
        internal static string FolderOf(string inner)
        {
            int cut = inner.LastIndexOf('/');
            return cut < 0 ? "" : inner.Substring(0, cut);
        }

        /// <summary>"\" wie "/", ohne leere Teile und ohne Trennzeichen am Anfang und Ende.</summary>
        static string Clean(string inner)
            => string.Join('/', inner.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries));

        // ---- virtuelle Namen ----

        /// <summary>Der Baum und die virtuellen Namen seiner Ordner (je Ordner einmal berechnet, geteilt von allen Ansichten des Archivs).</summary>
        sealed class Names(ZipTree tree, IFileSystem fs)
        {
            readonly ConcurrentDictionary<string, Listing> _folders = new(StringComparer.Ordinal);

            public ZipTree Tree => tree;

            public Listing Of(string folder) => _folders.GetOrAdd(folder, f => new Listing(tree.Children(f), fs));
        }

        /// <summary>
        /// Die Einträge eines Ordners mit ihren virtuellen Namen: sicher (<see cref="ZipSafety.SafeName"/>) und eindeutig nach dem Vergleich des
        /// Dateisystems – Ordner zuerst, dann Dateien in der Reihenfolge des Archivs; wer einen schon vergebenen Namen bekäme, heißt
        /// „Name (2).txt“, „Name (3).txt“ ….
        /// </summary>
        sealed class Listing
        {
            readonly Dictionary<int, string> _files = new();
            readonly Dictionary<string, string> _folders;

            public Listing(IReadOnlyList<ZipNode> nodes, IFileSystem fs)
            {
                ByName = new Dictionary<string, ZipNode>(fs.NameComparer);
                _folders = new Dictionary<string, string>(fs.NameComparer);
                var rows = new List<(ZipNode, string)>(nodes.Count);
                foreach (ZipNode n in nodes)
                {
                    string name = Unique(ZipSafety.SafeName(n.Name, fs), n.IsDir);
                    ByName[name] = n;
                    rows.Add((n, name));
                    if (n.IsDir) _folders.TryAdd(n.Name, name);
                    else if (n.Index is int i) _files[i] = name;
                }
                Rows = rows;
            }

            public IReadOnlyList<(ZipNode Node, string Name)> Rows { get; }

            /// <summary>Virtueller Name → Eintrag (genau einer je Name).</summary>
            public Dictionary<string, ZipNode> ByName { get; }

            public string? NameOf(ZipNode n)
                => n.IsDir ? FolderNameOf(n.Name) : n.Index is int i && _files.TryGetValue(i, out string? name) ? name : null;

            public string? FolderNameOf(string realName) => _folders.TryGetValue(realName, out string? name) ? name : null;

            string Unique(string name, bool isDir)
            {
                if (!ByName.ContainsKey(name)) return name;
                string stem = isDir ? name : Path.GetFileNameWithoutExtension(name), ext = isDir ? "" : Path.GetExtension(name);
                for (int k = 2; ; k++)
                {
                    string candidate = stem + " (" + k.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")" + ext;
                    if (!ByName.ContainsKey(candidate)) return candidate;
                }
            }
        }

        /// <summary>
        /// Was schon während des Lesens erscheint: die Einträge der gezeigten Ebene (Ordner einmal, in der ersten Schreibweise) bzw. in der
        /// flachen Ansicht die passenden Dateien darunter – alle unter ihrem sicheren Namen. Größe und Datum der Ordner, eindeutige Namen
        /// doppelter Einträge kommen mit der genauen Ansicht am Ende.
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
                    string name = ZipSafety.SafeName(parts[^1], src._fs);
                    if (flat)
                    {
                        if (it.IsDir || !src.Matches(parts[^1])) continue;
                        string dir = src.VirtualDir(string.Join('/', parts, 0, parts.Length - 1));
                        shown.Add(new ListEntry(dir, File(name, it), FsPath.RelativeTo(src._baseDir, dir, cmp) ?? "", Encrypted: it.Encrypted));
                    }
                    else if (rest == 1 && !it.IsDir) shown.Add(new ListEntry(src._baseDir, File(name, it), "", Encrypted: it.Encrypted));
                    else
                    {
                        string folder = ZipSafety.SafeName(parts[_inner.Length], src._fs);
                        if (_folders.Add(folder))
                            shown.Add(new ListEntry(src._baseDir, new FileEntry { Name = folder, Kind = EntryKind.Directory, ModifiedUtc = it.ModifiedUtc }, ""));
                    }
                }
                return shown;
            }

            static FileEntry File(string name, ZipItem it)
                => new() { Name = name, Kind = EntryKind.File, Size = it.Size, ModifiedUtc = it.ModifiedUtc, CreatedUtc = it.ModifiedUtc };
        }
    }
}
