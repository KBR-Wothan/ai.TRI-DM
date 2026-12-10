using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Core.Tests
{
    /// <summary>Eigener Ordner im Temp-Verzeichnis mit Helfern zum Anlegen; wird beim Dispose samt Inhalt entfernt.</summary>
    public sealed class TempTree : IDisposable
    {
        public string Root { get; }

        public TempTree(string prefix = "aitri-copy-")
        {
            Root = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        /// <summary>Pfad unter der Wurzel; Teile mit '/' werden zerlegt.</summary>
        public string P(string rel) => Path.Combine(new[] { Root }.Concat(rel.Split('/', StringSplitOptions.RemoveEmptyEntries)).ToArray());

        public string Dir(string rel)
        {
            string p = P(rel);
            Directory.CreateDirectory(p);
            return p;
        }

        public string File(string rel, string content, DateTime? modifiedUtc = null) => File(rel, System.Text.Encoding.UTF8.GetBytes(content), modifiedUtc);

        public string File(string rel, byte[] content, DateTime? modifiedUtc = null)
        {
            string p = P(rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            System.IO.File.WriteAllBytes(p, content);
            if (modifiedUtc != null) System.IO.File.SetLastWriteTimeUtc(p, modifiedUtc.Value);
            return p;
        }

        public static byte[] Random(int size, int seed)
        {
            var b = new byte[size];
            new Random(seed).NextBytes(b);
            return b;
        }

        /// <summary>Alle Dateien und Ordner unter <paramref name="dir"/> (relativ, sortiert) – für Vorher/Nachher-Vergleiche.</summary>
        public static string[] Snapshot(string dir)
            => Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(dir, p) + (System.IO.File.Exists(p) ? ":" + new FileInfo(p).Length : "/"))
                .OrderBy(s => s, StringComparer.Ordinal).ToArray();

        public static string[] PartFiles(string dir)
            => Directory.EnumerateFiles(dir, "*.aitri-part", SearchOption.AllDirectories).ToArray();

        public void Dispose()
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    var root = new DirectoryInfo(Root);
                    if (!root.Exists) return;
                    // Dateien parallel löschen (bei 100.000 Dateien ein Vielfaches schneller); Schreibschutz verhindert das Löschen
                    var files = root.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }).ToArray();
                    Parallel.ForEach(files, f =>
                    {
                        if ((f.Attributes & FileAttributes.ReadOnly) != 0) f.Attributes = FileAttributes.Normal;
                        f.Delete();
                    });
                    root.Delete(true);
                    return;
                }
                catch (IOException) { Thread.Sleep(100); }
                catch (UnauthorizedAccessException) { Thread.Sleep(100); }
                catch (AggregateException) { Thread.Sleep(100); }
            }
        }
    }
}
