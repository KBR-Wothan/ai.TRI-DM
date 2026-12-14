using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Eine Datei des Archivs, zerlegt nach dem Schema der Vorlage (<see cref="SchemaNameParser"/>). <see cref="Folder"/>: Ordner relativ zur
    /// Archivwurzel ("" = die Wurzel selbst), getrennt mit dem Trennzeichen des Systems. <see cref="Name"/>: Dateiname ohne Endung.
    /// <see cref="Sender"/>, <see cref="Subject"/>, <see cref="Date"/>: null, wo der Name sie nicht hergibt (nur das Jahr: 1. Januar).
    /// </summary>
    public sealed record ArchiveFile(string Folder, string Name, string? Sender, string? Subject, DateOnly? Date, DateTime ModifiedUtc);

    /// <summary>
    /// Der Archivbestand eines Belegeingang-Jobs (Konzept 5.7): alle Ordner (relativ zur Wurzel) und alle Dateinamen darunter, zerlegt in
    /// Absender, Betreff und Datum – nie Inhalte, nie vollständige Pfade. Gespeichert als <c>Archiv.json</c> im Job-Ordner.
    /// <para><see cref="BuildAsync"/> liest den Baum in einem Durchgang, in einem Hintergrundthread, abbrechbar und mit Fortschritt (Zahl der
    /// bisher gesehenen Dateien). Aus einem früheren Stand (<c>previous</c>) übernehmen lokale Ordner mit unveränderter Änderungszeit ihre
    /// Dateiliste, ohne gelesen zu werden (die Unterordner werden trotzdem einzeln geprüft); auf Netzlaufwerken, bei anderer Wurzel,
    /// Vorlage oder Ausschlussliste wird alles neu gelesen. Verknüpfungen und Junctions werden nie verfolgt, ausgeschlossene Teilbäume nie
    /// betreten, versteckte und Systemdateien nicht gezählt.</para>
    /// </summary>
    public sealed class ArchiveIndex
    {
        public const string FileName = @"Archiv.json";

        /// <summary>Ein Ordner mit seinen Dateien und seiner Änderungszeit (aus dem Eintrag im übergeordneten Ordner).</summary>
        sealed record FolderData(string Path, DateTime ModifiedUtc, IReadOnlyList<ArchiveFile> Files);

        readonly Dictionary<string, FolderData> _folders;
        readonly List<string> _order;   // Ordner ohne die Wurzel, übergeordnete vor untergeordneten
        readonly Dictionary<string, List<string>> _children;   // Ordner → Namen der Unterordner (Wurzel: "")
        readonly string _template;
        readonly string[] _excluded;
        IReadOnlyList<ArchiveFile>? _files;

        /// <summary>Die Archivwurzel (vollständiger Pfad) – nur zum Vergleichen mit der Wurzel des Jobs, nie zum Senden.</summary>
        public string Root { get; }

        public DateTime BuiltUtc { get; }

        /// <summary>Alle Ordner relativ zur Wurzel (ohne die Wurzel selbst), die übergeordneten vor den untergeordneten.</summary>
        public IReadOnlyList<string> Folders => _order;

        /// <summary>Alle Dateien (nach Ordnern in der Reihenfolge von <see cref="Folders"/>, die der Wurzel zuerst).</summary>
        public IReadOnlyList<ArchiveFile> Files => _files ??= Flatten();

        /// <summary>
        /// Die Ordner, die als Ziel in Frage kommen (Ordnerauswahl im Belegeingang): <see cref="Folders"/> ohne die in ausgeschlossenen Teilbäumen
        /// (<see cref="InboxJob.Excluded"/>, verglichen mit <paramref name="cmp"/> wie die Ordnerprüfung) – versteckte und Systemordner kennt der
        /// Bestand ohnehin nicht – und ohne die einzeln ausgeschlossenen Ordner (<paramref name="folderOnly"/>, <see cref="InboxJob.ExcludedFolderOnly"/>).
        /// Reihenfolge wie <see cref="Folders"/>.
        /// </summary>
        public IReadOnlyList<string> TargetFolders(IReadOnlyList<string>? excluded, StringComparer cmp, IReadOnlyList<string>? folderOnly = null)
        {
            ArgumentNullException.ThrowIfNull(cmp);
            return _order.Where(f => !ArchiveFolder.IsExcluded(f.Split(Path.DirectorySeparatorChar), excluded, cmp, folderOnly)).ToList();
        }

        /// <summary>Ordner (relativ zur Wurzel), die sich nicht lesen ließen – ihre Dateien fehlen. Nur nach <see cref="BuildAsync"/>, nicht gespeichert.</summary>
        public IReadOnlyList<string> Skipped { get; private set; } = [];

        ArchiveIndex(string root, DateTime builtUtc, string template, string[] excluded, Dictionary<string, FolderData> folders, List<string> order)
        {
            Root = root;
            BuiltUtc = builtUtc;
            _template = template;
            _excluded = excluded;
            _folders = folders;
            _order = order;
            _children = new Dictionary<string, List<string>>(StringComparer.Ordinal) { [""] = new() };
            foreach (string rel in order)
            {
                string parent = ParentOf(rel);
                if (!_children.TryGetValue(parent, out List<string>? list)) _children[parent] = list = new();
                list.Add(NameOf(rel));
            }
        }

        IReadOnlyList<ArchiveFile> Flatten()
        {
            var all = new List<ArchiveFile>();
            if (_folders.TryGetValue("", out FolderData? root)) all.AddRange(root.Files);
            foreach (string rel in _order)
                if (_folders.TryGetValue(rel, out FolderData? f)) all.AddRange(f.Files);
            return all;
        }

        static string ParentOf(string rel)
        {
            int i = rel.LastIndexOf(Path.DirectorySeparatorChar);
            return i < 0 ? "" : rel.Substring(0, i);
        }

        static string NameOf(string rel) => rel.Substring(rel.LastIndexOf(Path.DirectorySeparatorChar) + 1);

        /// <summary>
        /// Versteckte und Systemordner (und die Papierkörbe von Laufwerken und NAS-Geräten, auch ohne Attribut) gehören nie zum Archiv: die
        /// KI darf sie nicht als Ablageziel vorschlagen, und die Prüfung eines Vorschlags (<see cref="ProposalCheck"/>) nimmt sie nie als Ziel –
        /// auch nicht als neuen Ordner. <paramref name="e"/> null: nur nach dem Namen.
        /// </summary>
        internal static bool IsHiddenFolder(string name, FileEntry? e)
            => e is { IsHidden: true } || e is { IsSystem: true } || name.Equals(@"$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase)
                || name.Equals(@"System Volume Information", StringComparison.OrdinalIgnoreCase)
                || name.Equals(@"#recycle", StringComparison.OrdinalIgnoreCase) || name.Equals(@"@Recycle", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith(@".Trash", StringComparison.OrdinalIgnoreCase) || name.Equals(@"@eaDir", StringComparison.OrdinalIgnoreCase);

        static string Join(string rel, string name) => rel.Length == 0 ? name : rel + Path.DirectorySeparatorChar + name;

        // ---------- Einlesen ----------

        /// <summary>
        /// Liest den Archivbaum ein (Hintergrundthread). <paramref name="excluded"/>: Teilbäume relativ zur Wurzel, ohne Beachtung der
        /// Groß-/Kleinschreibung. <paramref name="previous"/>: der frühere Stand für das schnelle Aktualisieren (oder null).
        /// <paramref name="progress"/> bekommt die Zahl der bisher gesehenen Dateien (aus beliebigem Thread). Abbruch: <see cref="OperationCanceledException"/>.
        /// Kann die Wurzel nicht gelesen werden: <see cref="FsException"/>; ein unlesbarer Unterordner wird übersprungen (<see cref="Skipped"/>).
        /// </summary>
        public static Task<ArchiveIndex> BuildAsync(IFileSystem fs, string root, IReadOnlyList<string> excluded, string template, ArchiveIndex? previous,
            IProgress<int>? progress, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(fs);
            ArgumentException.ThrowIfNullOrEmpty(root);
            ArgumentNullException.ThrowIfNull(excluded);
            ArgumentNullException.ThrowIfNull(template);
            return Task.Run(() => new Builder(fs, root, excluded, template, previous, progress, ct).Run(), ct);
        }

        sealed class Builder
        {
            readonly IFileSystem _fs;
            readonly string _root, _template;
            readonly ArchiveIndex? _previous;
            readonly IProgress<int>? _progress;
            readonly CancellationToken _ct;
            readonly List<string[]> _excluded = new();
            readonly Dictionary<string, FolderData> _folders = new(StringComparer.Ordinal);
            readonly List<string> _order = new();
            readonly List<string> _skipped = new();
            readonly string[] _excludedKey;
            int _seen;

            public Builder(IFileSystem fs, string root, IReadOnlyList<string> excluded, string template, ArchiveIndex? previous, IProgress<int>? progress, CancellationToken ct)
            {
                _fs = fs;
                _root = root;
                _template = template;
                _progress = progress;
                _ct = ct;
                foreach (string e in excluded)
                {
                    string[] segs = e.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
                    if (segs.Length > 0) _excluded.Add(segs);
                }
                _excludedKey = _excluded.Select(s => string.Join('/', s).ToUpperInvariant()).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToArray();
                // wiederverwenden nur, wenn nichts anders ist und der Datenträger lokal ist (auf Netzlaufwerken sind Änderungszeiten von Ordnern nicht verlässlich)
                if (previous != null && previous._template == template && previous._excluded.SequenceEqual(_excludedKey, StringComparer.Ordinal)
                    && fs.NameComparer.Equals(FsPath.Normalize(previous.Root), FsPath.Normalize(root)) && !fs.IsNetwork(root))
                    _previous = previous;
            }

            public ArchiveIndex Run()
            {
                _ct.ThrowIfCancellationRequested();
                FileEntry? st = _fs.Stat(_root);   // die Änderungszeit der Wurzel steht in keinem Elternordner
                Visit("", _root, st is { IsDir: true } ? st.ModifiedUtc : default, isRoot: true);
                _ct.ThrowIfCancellationRequested();
                return new ArchiveIndex(_root, DateTime.UtcNow, _template, _excludedKey, _folders, _order) { Skipped = _skipped };
            }

            bool IsExcluded(string rel)
            {
                if (_excluded.Count == 0) return false;
                string[] segs = rel.Split(Path.DirectorySeparatorChar);
                foreach (string[] ex in _excluded)
                {
                    if (ex.Length != segs.Length) continue;
                    bool same = true;
                    for (int i = 0; i < ex.Length && same; i++) same = _fs.NameComparer.Equals(ex[i], segs[i]);
                    if (same) return true;
                }
                return false;
            }

            void Visit(string rel, string abs, DateTime modifiedUtc, bool isRoot)
            {
                _ct.ThrowIfCancellationRequested();
                // Eintrag in die Reihenfolge erst, wenn der Ordner sich lesen ließ (unten bzw. beim Übernehmen)

                // unverändert: die Dateiliste übernehmen, die Unterordner einzeln prüfen (ihre Änderungszeit steht nicht im Elternordner, den wir nicht lesen)
                if (_previous != null && modifiedUtc != default && _previous._folders.TryGetValue(rel, out FolderData? old) && old.ModifiedUtc == modifiedUtc)
                {
                    if (!isRoot) _order.Add(rel);
                    _folders[rel] = old;
                    Count(old.Files.Count);
                    if (_previous._children.TryGetValue(rel, out List<string>? names))
                    {
                        foreach (string name in names)
                        {
                            string childRel = Join(rel, name);
                            if (IsExcluded(childRel)) continue;
                            string childAbs = FsPath.Combine(abs, name);
                            FileEntry? child = _fs.Stat(childAbs);
                            if (child == null || !child.IsDir || child.IsLink || IsHiddenFolder(name, child)) continue;
                            Visit(childRel, childAbs, child.ModifiedUtc, isRoot: false);
                        }
                    }
                    return;
                }

                var entries = new List<FileEntry>();
                try
                {
                    foreach (FileEntry e in _fs.Enumerate(abs, _ct)) entries.Add(e);
                }
                catch (FsException) when (!isRoot)
                {
                    _skipped.Add(rel);
                    return;
                }
                entries.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));

                var files = new List<ArchiveFile>();
                foreach (FileEntry e in entries)
                {
                    if (e.IsDir) continue;
                    if (e.IsHidden || e.IsSystem || e.Name.StartsWith(@"~$", StringComparison.Ordinal)) continue;
                    string name = SchemaNameParser.StripExtension(e.Name);
                    var (sender, subject, date, _) = SchemaNameParser.Parse(name, _template);
                    files.Add(new ArchiveFile(rel, name, sender, subject, date, e.ModifiedUtc));
                }
                if (!isRoot) _order.Add(rel);
                _folders[rel] = new FolderData(rel, modifiedUtc, files);
                Count(files.Count);

                foreach (FileEntry e in entries)
                {
                    if (!e.IsDir || e.IsLink || IsHiddenFolder(e.Name, e)) continue;
                    string childRel = Join(rel, e.Name);
                    if (IsExcluded(childRel)) continue;
                    Visit(childRel, FsPath.Combine(abs, e.Name), e.ModifiedUtc, isRoot: false);
                }
            }

            void Count(int files)
            {
                _seen += files;
                _progress?.Report(_seen);
            }
        }

        // ---------- Speichern und Laden ----------

        sealed class FileDto
        {
            public string Name = "";
            public string? Sender, Subject;
            public DateOnly? Date;
            public DateTime ModifiedUtc;
        }

        sealed class FolderDto
        {
            public string Path = "";
            public DateTime ModifiedUtc;
            public List<FileDto> Files = new();
        }

        sealed class IndexDto
        {
            public int Version = 1;
            public string Root = "", Template = "";
            public DateTime BuiltUtc;
            public List<string> Excluded = new();
            public List<FolderDto> Folders = new();
        }

        /// <summary>Liest <c>Archiv.json</c> des Job-Ordners; fehlt die Datei oder ist sie kaputt: null (= noch nie eingelesen). Dateizugriff: nicht auf dem UI-Thread.</summary>
        public static ArchiveIndex? Load(string jobDir)
        {
            ArgumentException.ThrowIfNullOrEmpty(jobDir);
            IndexDto? dto = JobLedger.Load(System.IO.Path.Combine(jobDir, FileName), Parse);
            return dto == null ? null : FromDto(dto);
        }

        /// <summary>Speichert den Bestand unter Sperre atomar als <c>Archiv.json</c> im Job-Ordner.</summary>
        public void Save(string jobDir)
        {
            ArgumentException.ThrowIfNullOrEmpty(jobDir);
            var dto = new IndexDto { Root = Root, Template = _template, BuiltUtc = BuiltUtc.ToUniversalTime(), Excluded = _excluded.ToList() };
            dto.Folders.Add(ToDto(""));
            foreach (string rel in _order) dto.Folders.Add(ToDto(rel));
            JobLedger.Change(jobDir, System.IO.Path.Combine(jobDir, FileName), Parse, () => new IndexDto(), _ => dto);
        }

        FolderDto ToDto(string rel)
        {
            FolderData? f = _folders.GetValueOrDefault(rel);
            var d = new FolderDto { Path = rel, ModifiedUtc = f?.ModifiedUtc ?? default };
            if (f != null)
                foreach (ArchiveFile a in f.Files)
                    d.Files.Add(new FileDto { Name = a.Name, Sender = a.Sender, Subject = a.Subject, Date = a.Date, ModifiedUtc = a.ModifiedUtc });
            return d;
        }

        static IndexDto? Parse(string text)
        {
            IndexDto? dto = JobLedger.Deserialize<IndexDto>(text);
            return dto is { Root.Length: > 0 } && dto.Folders != null ? dto : null;
        }

        static ArchiveIndex FromDto(IndexDto dto)
        {
            var folders = new Dictionary<string, FolderData>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (FolderDto f in dto.Folders)
            {
                if (f == null || f.Path == null || folders.ContainsKey(f.Path)) continue;
                var files = new List<ArchiveFile>();
                foreach (FileDto a in f.Files ?? new List<FileDto>())
                    if (a != null && !string.IsNullOrEmpty(a.Name)) files.Add(new ArchiveFile(f.Path, a.Name, a.Sender, a.Subject, a.Date, Utc(a.ModifiedUtc)));
                folders[f.Path] = new FolderData(f.Path, Utc(f.ModifiedUtc), files);
                if (f.Path.Length > 0) order.Add(f.Path);
            }
            if (!folders.ContainsKey("")) folders[""] = new FolderData("", default, []);
            return new ArchiveIndex(dto.Root, Utc(dto.BuiltUtc), dto.Template ?? "", (dto.Excluded ?? new List<string>()).ToArray(), folders, order);
        }

        static DateTime Utc(DateTime t) => t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : t;
    }
}
