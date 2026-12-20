#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Aitri.Resilienz
{
    /// <summary>Das Kopieren des Ideenspeichers scheiterte an einer Datei; <see cref="Copied"/> und <see cref="Kept"/> zählen, was bis dahin geschah.</summary>
    public sealed class IdeasCopyException(string message, int copied, int kept, Exception inner) : IOException(message, inner)
    {
        public int Copied { get; } = copied;
        public int Kept { get; } = kept;
    }

    /// <summary>
    /// U6 (Spec 4.14): Übernahme aus dem CSS ArchiveManager – die eigenen Abkürzungen aus seiner ini und der Ideenspeicher. Liest und kopiert nur;
    /// die Originale bleiben unverändert (nur lesend geöffnet), vorhandene Dateien am Ziel bleiben. Wiederholen schadet nicht. Vom Hintergrund aufrufen.
    /// </summary>
    public static class LegacyImport
    {
        const string KeyList = "Abkuerzungen", KeyOff = "AbkuerzungenAus";

        /// <summary>
        /// Die eigenen Abkürzungen der ini (Schlüssel <c>Abkuerzungen</c>: „Lang=Kurz“, mit '|' getrennt): ohne ausgeschaltete
        /// (<c>AbkuerzungenAus</c>), ohne Einträge ohne Kurzform (Wörter zum Weglassen) und ohne Einträge, die der Werksliste gleichen (ab Werk
        /// mit anderer Kurzform zählt als eigene). Jede Langform einmal, in der Reihenfolge der ini.
        /// Fehlt die Datei oder ist sie nicht lesbar: <see cref="IOException"/> (bzw. <see cref="UnauthorizedAccessException"/>) mit dem Pfad.
        /// </summary>
        public static IReadOnlyList<KeyValuePair<string, string>> ReadAbbreviations(string iniPath)
        {
            if (!File.Exists(iniPath)) throw new FileNotFoundException(L.F("Die Datei „{0}“ gibt es nicht.", iniPath), iniPath);
            string list = "", off = "";
            // nur lesen; der ArchiveManager darf die Datei dabei offen haben
            using (var fs = new FileStream(iniPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            {
                string? line;
                while ((line = r.ReadLine()) != null)
                {
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    string key = line.Substring(0, i).Trim();
                    if (key.Equals(KeyList, StringComparison.OrdinalIgnoreCase)) list = line.Substring(i + 1).Trim();
                    else if (key.Equals(KeyOff, StringComparison.OrdinalIgnoreCase)) off = line.Substring(i + 1).Trim();
                }
            }
            var offSet = new HashSet<string>(off.Split('|').Select(s => s.Trim()).Where(s => s.Length > 0), StringComparer.OrdinalIgnoreCase);
            List<AbbrEntry> factory = Abbr.Defaults();
            var result = new List<KeyValuePair<string, string>>();
            foreach (string part in list.Split('|'))
            {
                int i = part.IndexOf('=');
                if (i <= 0) continue;
                string lng = part.Substring(0, i).Trim(), shrt = part.Substring(i + 1).Trim();
                if (lng.Length == 0 || shrt.Length == 0 || offSet.Contains(lng)) continue;
                if (factory.Any(d => d.Long.Equals(lng, StringComparison.OrdinalIgnoreCase) && d.Short == shrt)) continue;
                if (result.Any(kv => kv.Key.Equals(lng, StringComparison.OrdinalIgnoreCase))) continue;
                result.Add(new KeyValuePair<string, string>(lng, shrt));
            }
            return result;
        }

        /// <summary>
        /// Kopiert die Dateien des Ideenspeichers (oberste Ebene von <paramref name="fromDir"/>) nach <paramref name="toDir"/>; was dort schon
        /// liegt, bleibt (Kept). Jede Datei erst unter einem Zwischennamen, dann umbenannt – nie eine halbe Datei unter dem richtigen Namen.
        /// Fehlt <paramref name="fromDir"/>: (0, 0), am Ziel entsteht nichts. Scheitert eine Datei: <see cref="IdeasCopyException"/> mit den
        /// Zahlen bis dahin (Review T15 M4) – was kopiert ist, bleibt; ein neuer Versuch übernimmt den Rest.
        /// </summary>
        public static (int Copied, int Kept) CopyIdeas(string fromDir, string toDir)
        {
            if (!Directory.Exists(fromDir)) return (0, 0);
            string[] files = Directory.GetFiles(fromDir);
            if (files.Length == 0) return (0, 0);
            Directory.CreateDirectory(toDir);
            int copied = 0, kept = 0;
            try
            {
                Copy(files, toDir, ref copied, ref kept);
            }
            catch (Exception e) when (e is IOException && e is not IdeasCopyException || e is UnauthorizedAccessException)
            {
                throw new IdeasCopyException(e.Message, copied, kept, e);
            }
            return (copied, kept);
        }

        static void Copy(string[] files, string toDir, ref int copied, ref int kept)
        {
            foreach (string file in files)
            {
                string target = Path.Combine(toDir, Path.GetFileName(file));
                if (File.Exists(target))
                {
                    kept++;
                    continue;
                }
                string tmp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.Copy(file, tmp);
                    File.Move(tmp, target, overwrite: false);
                    copied++;
                }
                catch (IOException) when (File.Exists(target))
                {
                    kept++;   // inzwischen von anderer Seite angelegt: bleibt
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* bleibt liegen */ }
                }
            }
        }

        /// <summary>Der Ideenspeicher des CSS ArchiveManagers: %LOCALAPPDATA%\CSS ArchiveManager\Woerter.</summary>
        public static string DefaultIdeasDir() =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CSS ArchiveManager", "Woerter");
    }
}
