using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Aitri.Resilienz
{
    /// <summary>Ergebnis von <see cref="CheckRun.Run"/>: Befunde aller geprüften Einträge, Mengen und was sich nicht prüfen ließ.</summary>
    public sealed class CheckResult
    {
        public List<Rec> Recs = new List<Rec>();
        public long Files, Dirs, Bytes;
        public TimeSpan Duration;
        /// <summary>Einträge, die nicht (mehr) da sind oder sich nicht lesen ließen – je eine Zeile „Pfad: Grund“.</summary>
        public List<string> Problems = new List<string>();
        public bool Cancelled;
        /// <summary>Befunde je Prüfordner (Pfadlängen zählen ab ihm; Kürzen von Pfaden plant je Prüfordner).</summary>
        public List<KeyValuePair<string, List<Rec>>> Parts = new List<KeyValuePair<string, List<Rec>>>();
    }

    /// <summary>
    /// Prüfen einer Auswahl aus dem Dateimanager (Plan U3): jeder gewählte Ordner ist ein eigener Prüfordner – Pfadlängen und Ebenen zählen
    /// ab ihm, wie sie im Archiv ab dem hochgeladenen Ordner zählen. Einzeln gewählte Dateien werden je Elternordner gemeinsam gelesen
    /// (nur diese Ebene) und nur ihre eigenen Befunde behalten. Liest nur, ändert nichts.
    /// </summary>
    public static class CheckRun
    {
        public static CheckResult Run(IReadOnlyList<string> paths, Func<string, Options> options, Progress p)
        {
            var result = new CheckResult();
            var start = DateTime.UtcNow;
            var folders = new List<string>();
            var files = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in paths.Select(x => x.Length > 3 ? x.TrimEnd('\\') : x).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (Directory.Exists(path)) folders.Add(path);
                else if (File.Exists(path))
                {
                    string dir = Path.GetDirectoryName(path);
                    if (dir == null) { result.Problems.Add(L.F("{0}: kein Ordner darüber", path)); continue; }
                    if (!files.TryGetValue(dir, out HashSet<string> set)) files[dir] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    set.Add(path);
                }
                else result.Problems.Add(L.F("{0}: nicht gefunden", path));
            }
            // ein Ordner, der in einem anderen gewählten liegt, wird mit diesem geprüft
            folders = folders.Where(f => !folders.Any(o => Inside(f, o))).ToList();
            foreach (string dir in files.Keys.ToList())
                if (folders.Any(o => Inside(dir, o) || string.Equals(dir, o, StringComparison.OrdinalIgnoreCase))) files.Remove(dir);

            foreach (string folder in folders)
            {
                if (p.Cancel) { result.Cancelled = true; break; }
                var s = new Scanner(options(folder), p);
                try { s.Run(); }
                catch (Exception e) { result.Problems.Add(folder + ": " + e.Message); continue; }
                result.Recs.AddRange(s.Recs);
                result.Parts.Add(new KeyValuePair<string, List<Rec>>(folder, s.Recs));
                result.Files += s.Files; result.Dirs += s.Dirs; result.Bytes += s.Bytes;
            }
            foreach (KeyValuePair<string, HashSet<string>> kv in files)
            {
                if (p.Cancel) { result.Cancelled = true; break; }
                var s = new Scanner(options(kv.Key), p);
                try { s.RunLevel(); }
                catch (Exception e) { result.Problems.Add(kv.Key + ": " + e.Message); continue; }
                List<Rec> own = s.Recs.Where(r => !r.IsDir && kv.Value.Contains(r.FullPath)).ToList();
                result.Recs.AddRange(own);
                result.Parts.Add(new KeyValuePair<string, List<Rec>>(kv.Key, own));
                foreach (string f in kv.Value)
                {
                    try { result.Bytes += new FileInfo(f).Length; result.Files++; }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { result.Problems.Add(f + ": " + e.Message); }
                }
            }
            if (p.Cancel) result.Cancelled = true;
            result.Duration = DateTime.UtcNow - start;
            return result;
        }

        static bool Inside(string path, string folder)
        {
            string prefix = folder.EndsWith("\\") ? folder : folder + "\\";
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
    }
}
