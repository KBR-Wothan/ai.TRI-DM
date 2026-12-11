using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Core.Tests
{
    /// <summary>Dateisystem für die Archivtests: reicht an ein <see cref="FakeFileSystem"/> durch, merkt sich gelesene Ordner, kennt Änderungszeiten von Ordnern und „Netzlaufwerk“.</summary>
    public sealed class RecordingFs(FakeFileSystem inner) : IFileSystem
    {
        public FakeFileSystem Inner { get; } = inner;
        public List<string> Enumerated { get; } = new();
        public bool Network { get; set; }
        public Dictionary<string, DateTime> Mtimes { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Ersetzt, wenn gesetzt, den Namensvergleich (z. B. ein Dateisystem mit Groß-/Kleinschreibung).</summary>
        public StringComparer? Comparer { get; set; }

        public StringComparer NameComparer => Comparer ?? Inner.NameComparer;

        public IEnumerable<FileEntry> Enumerate(string dir, CancellationToken ct)
        {
            lock (Enumerated) Enumerated.Add(dir);
            return Inner.Enumerate(dir, ct);
        }

        public FileEntry? Stat(string path)
        {
            FileEntry? e = Inner.Stat(path);
            if (e != null && e.IsDir && Mtimes.TryGetValue(path, out DateTime m)) e.ModifiedUtc = m;
            return e;
        }

        public bool IsNetwork(string path) => Network;
        public void CreateDirectory(string path) => Inner.CreateDirectory(path);
        public void CreateFile(string path) => Inner.CreateFile(path);
        public void Rename(string from, string to, bool replace, bool durable = false) => Inner.Rename(from, to, replace, durable);
        public bool IsSameFile(string a, string b) => Inner.IsSameFile(a, b);
        public void DeleteFile(string path) => Inner.DeleteFile(path);
        public void DeleteEmptyDirectory(string path) => Inner.DeleteEmptyDirectory(path);
        public Stream OpenRead(string path) => Inner.OpenRead(path);
        public Stream Create(string path, bool overwrite) => Inner.Create(path, overwrite);
        public void SetMetadata(string path, DateTime modifiedUtc, DateTime createdUtc, FileAttributes? attributes) => Inner.SetMetadata(path, modifiedUtc, createdUtc, attributes);
        public long FreeSpace(string dir) => Inner.FreeSpace(dir);
        public bool IsInUse(string path) => Inner.IsInUse(path);
        public bool SameVolume(string a, string b) => Inner.SameVolume(a, b);
        public IReadOnlyList<DriveEntry> Drives() => Inner.Drives();
        /// <summary>Ersetzt, wenn gesetzt, die Namensprüfung (null = gültig).</summary>
        public Func<string, string?>? ValidateHook { get; set; }

        public string? ValidateName(string name) => ValidateHook != null ? ValidateHook(name) : Inner.ValidateName(name);
    }

    /// <summary>Baut einen <see cref="ArchiveIndex"/> aus einer Liste von Ordnern und Dateien (im Speicher, ohne Datenträger).</summary>
    public static class TestArchive
    {
        public const string Template = "{Absender} - {Betreff} - {Datum:yyMMdd}";
        public static readonly string Root = @"X:\Archiv";

        public static FileEntry F(string name, DateTime? modified = null) => new() { Name = name, Kind = EntryKind.File, Size = 1, ModifiedUtc = modified ?? DateTime.MinValue };
        public static FileEntry D(string name, DateTime? modified = null, bool link = false) => new() { Name = name, Kind = EntryKind.Directory, ModifiedUtc = modified ?? DateTime.MinValue, IsLink = link };

        /// <summary>Ordner und Dateien relativ zur Wurzel (Trenner „\“ oder „/“); fehlende Zwischenordner werden ergänzt.</summary>
        public static RecordingFs Fs(IEnumerable<(string Folder, string File, DateTime? Modified)> files, IEnumerable<string>? folders = null)
        {
            var dirs = new Dictionary<string, List<FileEntry>>(StringComparer.OrdinalIgnoreCase) { [""] = new() };
            void Ensure(string rel)
            {
                string cur = "";
                foreach (string seg in rel.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
                {
                    string next = cur.Length == 0 ? seg : cur + Path.DirectorySeparatorChar + seg;
                    if (!dirs.ContainsKey(next))
                    {
                        dirs[next] = new();
                        dirs[cur].Add(D(seg));
                    }
                    cur = next;
                }
            }
            foreach (string f in folders ?? []) Ensure(f);
            foreach (var (folder, file, modified) in files)
            {
                Ensure(folder);
                string key = string.Join(Path.DirectorySeparatorChar, folder.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries));
                dirs[key].Add(F(file, modified));
            }
            var fake = new FakeFileSystem();
            foreach (var (rel, entries) in dirs) fake.AddDir(rel.Length == 0 ? Root : FsPath.Combine(Root, rel), entries.ToArray());
            return new RecordingFs(fake);
        }

        public static ArchiveIndex Build(IEnumerable<(string Folder, string File, DateTime? Modified)> files, IEnumerable<string>? folders = null, IReadOnlyList<string>? excluded = null)
            => ArchiveIndex.BuildAsync(Fs(files, folders), Root, excluded ?? [], Template, null, null, CancellationToken.None).GetAwaiter().GetResult();

        public static ArchiveIndex Build(params (string Folder, string File)[] files) => Build(files.Select(f => (f.Folder, f.File, (DateTime?)null)));
    }

    /// <summary>Fortschritt ohne Umweg über einen Thread (anders als <see cref="Progress{T}"/>).</summary>
    public sealed class SyncProgress : IProgress<int>
    {
        public List<int> Values { get; } = new();
        public void Report(int value) { lock (Values) Values.Add(value); }
    }
}
