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
        /// <summary>Was eingelesen wurde, je Prüfordner – für die Neubewertung mit anderen Grenzwerten ohne erneutes Einlesen.</summary>
        public List<CheckSource> Sources = new List<CheckSource>();
        /// <summary>Gesetzt, wenn die Befunde aus der gespeicherten Befundliste stammen: Zeitpunkt des ältesten Einlesens.</summary>
        public DateTime? CachedAt;
        /// <summary>Kopfzeile statt der Zusammenfassung des Audits (Inhalt prüfen, Nachweis); null = Audit.</summary>
        public string Heading;
        /// <summary>Gruppen inhaltlich gleicher Dateien (nur nach „Inhaltlich gleiche Dateien finden“), sonst leer.</summary>
        public List<DupGroup> Dups = new List<DupGroup>();

        /// <summary>Ein neues Ergebnis mit allen Angaben dieses, nur mit anderen Befunden (flache Kopie: Listen außer <see cref="Recs"/> geteilt).</summary>
        public CheckResult WithRecs(List<Rec> recs)
        {
            var c = (CheckResult)MemberwiseClone();
            c.Recs = recs ?? throw new ArgumentNullException(nameof(recs));
            return c;
        }
    }

    /// <summary>Ein eingelesener Prüfordner: alle Befunde, das Verzeichnis seiner Einträge und (bei einzeln gewählten Dateien) welche zählen.</summary>
    public sealed class CheckSource
    {
        public string Root;
        public List<Rec> Recs;
        public MetaIndex Index;
        /// <summary>null = alle Befunde; sonst nur die dieser Dateien (einzeln gewählt).</summary>
        public HashSet<string> Only;

        internal List<Rec> Own(List<Rec> recs) { return Only == null ? recs : recs.Where(r => !r.IsDir && Only.Contains(r.FullPath)).ToList(); }
    }

    /// <summary>
    /// Prüfen einer Auswahl aus dem Dateimanager (Plan U3): jeder gewählte Ordner ist ein eigener Prüfordner – Pfadlängen und Ebenen zählen
    /// ab ihm, wie sie im Archiv ab dem hochgeladenen Ordner zählen. Einzeln gewählte Dateien werden je Elternordner gemeinsam gelesen
    /// (nur diese Ebene) und nur ihre eigenen Befunde behalten. Liest nur, ändert nichts.
    /// </summary>
    public static class CheckRun
    {
        /// <param name="cache">true = jeden eingelesenen Ordner als Befundliste speichern (<see cref="ScanCache"/>), damit er beim nächsten Öffnen sofort da ist.</param>
        public static CheckResult Run(IReadOnlyList<string> paths, Func<string, Options> options, Progress p, bool cache = false)
        {
            var result = new CheckResult();
            var start = DateTime.UtcNow;
            List<string> folders;
            Dictionary<string, HashSet<string>> files;
            Split(paths, result.Problems, out folders, out files);

            foreach (string folder in folders)
            {
                if (p.Cancel) { result.Cancelled = true; break; }
                Options o = options(folder);
                var s = new Scanner(o, p);
                try { s.Run(); }
                catch (Exception e) { result.Problems.Add(folder + ": " + e.Message); continue; }
                if (p.Cancel) { result.Cancelled = true; break; }
                Add(result, new CheckSource { Root = folder, Recs = s.Recs, Index = s.Index });
                result.Files += s.Files; result.Dirs += s.Dirs; result.Bytes += s.Bytes;
                if (cache) ScanCache.Save(s, o, DateTime.Now);
            }
            foreach (KeyValuePair<string, HashSet<string>> kv in files)
            {
                if (p.Cancel) { result.Cancelled = true; break; }
                var s = new Scanner(options(kv.Key), p);
                try { s.RunLevel(); }
                catch (Exception e) { result.Problems.Add(kv.Key + ": " + e.Message); continue; }
                Add(result, new CheckSource { Root = kv.Key, Recs = s.Recs, Index = s.Index, Only = kv.Value });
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

        static void Add(CheckResult result, CheckSource src)
        {
            List<Rec> own = src.Own(src.Recs);
            result.Sources.Add(src);
            result.Recs.AddRange(own);
            result.Parts.Add(new KeyValuePair<string, List<Rec>>(src.Root, own));
        }

        /// <summary>
        /// Die gespeicherten Befundlisten der gewählten Ordner, neu bewertet mit den jetzigen Grenzwerten – oder null, wenn die Auswahl Dateien
        /// enthält oder für einen Ordner keine (neu bewertbare) Liste vorliegt. Liest den Ordner nicht.
        /// </summary>
        public static CheckResult FromCache(IReadOnlyList<string> paths, Func<string, Options> options)
        {
            var result = new CheckResult();
            List<string> folders;
            Dictionary<string, HashSet<string>> files;
            Split(paths, result.Problems, out folders, out files);
            if (files.Count > 0 || result.Problems.Count > 0 || folders.Count == 0) return null;
            foreach (string folder in folders)
            {
                CachedScan cs = ScanCache.Load(folder);
                if (cs == null || cs.Scan.Index == null) return null;
                Options o = options(folder);
                if (!string.Equals(cs.Opt.Exclude ?? "", o.Exclude ?? "", StringComparison.OrdinalIgnoreCase)) return null;
                Add(result, new CheckSource { Root = folder, Recs = Scanner.Reevaluate(cs.Scan.Recs, cs.Scan.Index, o), Index = cs.Scan.Index });
                result.Files += cs.Scan.Files; result.Dirs += cs.Scan.Dirs; result.Bytes += cs.Scan.Bytes;
                if (result.CachedAt == null || cs.Time < result.CachedAt) result.CachedAt = cs.Time;
            }
            return result;
        }

        /// <summary>Die Befunde mit anderen Grenzwerten neu bewerten, ohne neu einzulesen; null = nicht möglich (kein Verzeichnis der Einträge).</summary>
        public static CheckResult Reevaluate(CheckResult old, Func<string, Options> options)
        {
            if (old.Sources.Count == 0 || old.Sources.Any(x => x.Index == null)) return null;
            var result = new CheckResult
            {
                Files = old.Files, Dirs = old.Dirs, Bytes = old.Bytes, Duration = old.Duration, Cancelled = old.Cancelled, CachedAt = old.CachedAt,
                Problems = new List<string>(old.Problems),
            };
            foreach (CheckSource src in old.Sources)
                Add(result, new CheckSource { Root = src.Root, Recs = Scanner.Reevaluate(src.Recs, src.Index, options(src.Root)), Index = src.Index, Only = src.Only });
            return result;
        }

        /// <summary>Teilt die Auswahl in Prüfordner und einzeln gewählte Dateien je Elternordner; ein Ordner in einem anderen gewählten zählt zu diesem.</summary>
        internal static void Split(IReadOnlyList<string> paths, List<string> problems, out List<string> folders, out Dictionary<string, HashSet<string>> files)
        {
            folders = new List<string>();
            files = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in paths.Select(x => x.Length > 3 ? x.TrimEnd('\\') : x).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (Directory.Exists(path)) folders.Add(path);
                else if (File.Exists(path))
                {
                    string dir = Path.GetDirectoryName(path);
                    if (dir == null) { problems.Add(L.F("{0}: kein Ordner darüber", path)); continue; }
                    HashSet<string> set;
                    if (!files.TryGetValue(dir, out set)) files[dir] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    set.Add(path);
                }
                else problems.Add(L.F("{0}: nicht gefunden", path));
            }
            List<string> all = folders;
            folders = folders.Where(f => !all.Any(o => Inside(f, o))).ToList();
            List<string> top = folders;
            foreach (string dir in files.Keys.ToList())
                if (top.Any(o => Inside(dir, o) || string.Equals(dir, o, StringComparison.OrdinalIgnoreCase))) files.Remove(dir);
        }

        internal static bool Inside(string path, string folder)
        {
            string prefix = folder.EndsWith("\\") ? folder : folder + "\\";
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
    }
}
