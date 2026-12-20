using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Aitri
{
    /// <summary>
    /// Ein Laufwerk bzw. eine Netzfreigabe, wie restic einen Windows-Pfad in einem Stand führt (<see cref="SourceVolumes.Locate"/>):
    /// <see cref="Subtree"/> der oberste Eintrag des Stands ("/C" bzw. "/\\server\share"), <see cref="Folder"/> der Ordner dafür unter dem
    /// Zielordner des Wiederherstellens ("C" bzw. "server\share"), <see cref="Rel"/> der Pfad darin ("/Daten/Docs", "" für die Wurzel) und
    /// <see cref="Shown"/> die Anzeige ("C:" bzw. "\\server\share").
    /// </summary>
    public sealed record SourceVolume(string Subtree, string Folder, string Rel, string Shown)
    {
        /// <summary>Eine Netzfreigabe (kein Laufwerksbuchstabe)?</summary>
        public bool IsShare => Subtree.StartsWith(@"/\\", StringComparison.Ordinal);
    }

    /// <summary>
    /// Wo restic (0.20.0, unter Windows) die Quellen eines Stands ablegt – die eine Regel für das Wiederherstellen (Sicherungskern), die Anzeige im
    /// Dialog „Wiederherstellen“ und den Fingerabdruck des Notfallblatts (<see cref="BackupJobDefinition.Fingerprint"/>). Reine Textarbeit, ohne
    /// Dateizugriff; hier im Kern, damit Dialog und Job ohne den Sicherungskern auskommen. So in den Ständen von restic gesehen ("restic ls"),
    /// auch für einen Netzpfad.
    /// <para>Eine Windows-Regel: sie löst Pfade mit <see cref="Path.GetFullPath(string)"/> des laufenden Systems auf. Unter macOS ist ein
    /// Windows-Pfad dort relativ – eine Portierung muss die Regel rein textuell fassen oder den Fingerabdruck dort nicht auswerten (Review 0.8.1 M6).</para>
    /// </summary>
    public static class SourceVolumes
    {
        /// <summary>
        /// Laufwerk bzw. Freigabe eines Windows-Pfads (vollständig, ggf. mit "\\?\" bzw. "\\?\UNC\" davor – das Präfix zählt nicht). Weder
        /// Laufwerks- noch Netzpfad: <see cref="ArgumentException"/>.
        /// </summary>
        public static SourceVolume Locate(string windowsPath)
        {
            ArgumentNullException.ThrowIfNull(windowsPath);
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(WithoutDevicePrefix(windowsPath)));
            if (full.Length >= 2 && full[1] == ':' && char.IsLetter(full[0]))
            {
                string letter = char.ToUpperInvariant(full[0]).ToString();
                return new SourceVolume(@"/" + letter, letter, full.Substring(2).Replace('\\', '/').TrimEnd('/'), letter + @":");
            }
            string[] parts = full.TrimStart('\\').Split('\\');
            if (!full.StartsWith(@"\\", StringComparison.Ordinal) || parts.Length < 2 || parts[0].Length == 0 || parts[1].Length == 0
                || parts[0] == "?" || parts[0] == ".")
                throw new ArgumentException(L.F("Ungültiger Pfad: {0}", windowsPath), nameof(windowsPath));
            string rel = parts.Length > 2 ? @"/" + string.Join(@"/", parts.Skip(2)) : "";
            return new SourceVolume(@"/\\" + parts[0] + @"\" + parts[1], parts[0] + @"\" + parts[1], rel.TrimEnd('/'), @"\\" + parts[0] + @"\" + parts[1]);
        }

        /// <summary>Die Laufwerke und Freigaben der Pfade in deren Reihenfolge, jedes einmal (ohne Rücksicht auf Groß-/Kleinschreibung); ein
        /// leerer oder ungültiger Pfad und einer, der weder Laufwerks- noch Netzpfad ist, zählt nicht.</summary>
        public static IReadOnlyList<SourceVolume> Of(IEnumerable<string?>? paths)
        {
            var list = new List<SourceVolume>();
            foreach (string? s in paths ?? [])
            {
                if (string.IsNullOrWhiteSpace(s)) continue;
                SourceVolume v;
                try { v = Locate(s); }
                catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
                if (!list.Any(x => string.Equals(x.Subtree, v.Subtree, StringComparison.OrdinalIgnoreCase))) list.Add(v);
            }
            return list;
        }

        /// <summary>Wo eine Quelle nach dem Wiederherstellen unter <paramref name="dir"/> liegt: das Laufwerk bzw. die Freigabe als erster Ordner
        /// ("&lt;dir&gt;\C\Daten\Docs", "&lt;dir&gt;\server\share\Docs"). <paramref name="dir"/> muss ein vollständiger Pfad sein.</summary>
        public static string RestoredPath(string dir, string sourcePath)
        {
            ArgumentNullException.ThrowIfNull(dir);
            SourceVolume v = Locate(sourcePath);
            string root = Path.Combine(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir.Trim())), v.Folder);
            return v.Rel.Length == 0 ? root : Path.Combine(root, v.Rel.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
        }

        /// <summary>"\\?\C:\x" → "C:\x", "\\?\UNC\server\share" → "\\server\share" (auch "\\.\…"); sonst unverändert.</summary>
        static string WithoutDevicePrefix(string p)
        {
            foreach (string unc in new[] { @"\\?\UNC\", @"\\.\UNC\" })
                if (p.StartsWith(unc, StringComparison.OrdinalIgnoreCase)) return @"\\" + p.Substring(unc.Length);
            foreach (string dev in new[] { @"\\?\", @"\\.\" })
                if (p.StartsWith(dev, StringComparison.Ordinal) && p.Length > dev.Length + 1 && p[dev.Length + 1] == ':') return p.Substring(dev.Length);
            return p;
        }
    }
}
