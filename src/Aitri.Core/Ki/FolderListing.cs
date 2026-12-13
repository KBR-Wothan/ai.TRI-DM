using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>Ein Eintrag der Ordnerliste für die KI: Pfad <b>relativ</b> zum Ordner (Trenner <c>/</c>), nie ein voller Pfad.</summary>
    public sealed record FolderListEntry(string RelativePath, bool IsDir, long Size, DateTime ModifiedUtc);

    /// <summary>
    /// Die Liste für „Ordner zusammenfassen“: Namen, Größe und Änderungsdatum der Einträge bis zwei Ebenen unter dem Ordner, höchstens
    /// <see cref="MaxEntries"/>. Nur Metadaten, nie Inhalt, nie ein voller Pfad.
    /// </summary>
    public static class FolderListing
    {
        public const int MaxEntries = 300, MaxDepth = 2;

        /// <summary>
        /// Ebene für Ebene: zuerst die Einträge direkt im Ordner (Ordner zuerst, dann Dateien, je nach Name), dann die der Unterordner
        /// (nach Unterordnern gruppiert, ebenso sortiert). Versteckte und Systemeinträge fehlen immer; Verknüpfungen auf Ordner werden
        /// aufgeführt, aber nicht betreten. Läuft im Hintergrund und ist abbrechbar. Ein nicht lesbarer Unterordner wird übergangen
        /// (<c>Truncated</c> = true), ebenso gilt mehr als <see cref="MaxEntries"/> Einträge als gekürzt. Ist <paramref name="dir"/> selbst nicht
        /// lesbar, wirft die Aufgabe die <see cref="FsException"/>.
        /// </summary>
        public static Task<(IReadOnlyList<FolderListEntry> Entries, bool Truncated)> CollectAsync(IFileSystem fs, string dir, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(fs);
            return Task.Run(() => Collect(fs, dir, ct), ct);
        }

        static (IReadOnlyList<FolderListEntry>, bool) Collect(IFileSystem fs, string root, CancellationToken ct)
        {
            var result = new List<FolderListEntry>();
            bool truncated = false;
            // Ordner, die in der nächsten Ebene gelesen werden: (voller Pfad, relativer Pfad)
            var level = new List<(string Full, string Rel)> { (root, "") };
            for (int depth = 1; depth <= MaxDepth && level.Count > 0 && !truncated; depth++)
            {
                var next = new List<(string Full, string Rel)>();
                foreach ((string full, string rel) in level)
                {
                    ct.ThrowIfCancellationRequested();
                    List<FileEntry> entries;
                    try
                    {
                        entries = fs.Enumerate(full, ct).Where(e => !e.IsHidden && !e.IsSystem).ToList();
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) when (depth > 1)
                    {
                        // bewusst jeder Lesefehler eines Unterordners (Zugriff verweigert, inzwischen gelöscht, Netz weg): übergangen
                        truncated = true;
                        continue;
                    }
                    IComparer<string> cmp = fs.NameComparer;
                    foreach (FileEntry e in entries.OrderBy(e => e.IsDir ? 0 : 1).ThenBy(e => e.Name, cmp))
                    {
                        if (result.Count >= MaxEntries) { truncated = true; break; }
                        string path = rel.Length == 0 ? e.Name : rel + "/" + e.Name;
                        result.Add(new FolderListEntry(path, e.IsDir, e.IsDir ? 0 : e.Size, e.ModifiedUtc));
                        if (e.IsDir && !e.IsLink && depth < MaxDepth) next.Add((FsPath.Combine(full, e.Name), path));
                    }
                    if (truncated) break;
                }
                level = next;
            }
            return (result, truncated);
        }
    }
}
