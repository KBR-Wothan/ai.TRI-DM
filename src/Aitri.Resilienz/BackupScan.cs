using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Aitri.Resilienz.Tests")]

namespace Aitri.Resilienz
{
    /// <summary>Eine Datei im Index einer Sicherung.</summary>
    public sealed class IndexEntry
    {
        public string Rel;        // "<Quellname>/<Pfad>" mit '/'
        public long Size;
        public long WriteTime;    // FILETIME UTC
        public string Hash;       // "sha256:<hex>" oder leer
        public bool Online;       // Cloud-Platzhalter, nicht gelesen
    }

    /// <summary>Liest eine Quelle ein (nur Dateien) und benennt Quellen.</summary>
    public static class SourceScan
    {
        public static List<IndexEntry> Scan(string sourceRoot, string sourceName, ExcludeRules rules,
            bool downloadOnline, Progress p, List<string> warnings, List<string> skipped = null,
            List<string> unreadable = null)
        {
            return Scan(sourceRoot, sourceName, rules, downloadOnline, p, warnings, skipped,
                (Func<string, List<FsEntry>>)null, unreadable);
        }

        // lister == null: echtes Dateisystem; Rückgabe null = Ordner nicht lesbar (Testhaken).
        // unreadable: nicht lesbare Ordner relativ zur Quelle, mit '/' am Ende ("" = die Quelle selbst).
        internal static List<IndexEntry> Scan(string sourceRoot, string sourceName, ExcludeRules rules,
            bool downloadOnline, Progress p, List<string> warnings, List<string> skipped,
            Func<string, List<FsEntry>> lister, List<string> unreadable = null)
        {
            var result = new List<IndexEntry>();
            if (lister == null)
            {
                lister = dir =>
                {
                    int err;
                    var l = Native.List(dir, out err);
                    if (err != 0)
                    {
                        if (warnings != null)
                            warnings.Add(L.F("Ordner nicht lesbar: {0} ({1})", dir, Native.ErrText(err)));
                        return null;
                    }
                    return l;
                };
            }
            int count = 0;
            Walk(sourceRoot, "", sourceName, rules, p, warnings, skipped, unreadable, lister, result, ref count);
            return result;
        }

        static void Walk(string dir, string relDir, string sourceName, ExcludeRules rules, Progress p,
            List<string> warnings, List<string> skipped, List<string> unreadable, Func<string, List<FsEntry>> lister,
            List<IndexEntry> result, ref int count)
        {
            if (p != null && p.Cancel) throw new OperationCanceledException();
            var list = lister(dir);
            if (list == null)
            {
                if (unreadable != null) unreadable.Add(relDir.Length == 0 ? "" : relDir + "/");
                return;
            }
            foreach (var fe in list)
            {
                if (p != null && p.Cancel) throw new OperationCanceledException();
                string rel = relDir.Length == 0 ? fe.Name : relDir + "/" + fe.Name;
                string full = Native.Join(dir, fe.Name);
                bool isDir = fe.IsDir;
                if (fe.IsLink)
                {
                    if (skipped != null) skipped.Add(isDir ? rel + "/" : rel);
                    continue;
                }
                if (rules != null && rules.Matches(rel, isDir, full))
                {
                    if (skipped != null) skipped.Add(isDir ? rel + "/" : rel);
                    continue;
                }
                if (isDir)
                {
                    Walk(full, rel, sourceName, rules, p, warnings, skipped, unreadable, lister, result, ref count);
                    continue;
                }
                result.Add(new IndexEntry
                {
                    Rel = sourceName + "/" + rel,
                    Size = fe.Size,
                    WriteTime = fe.WriteTime,
                    Hash = "",
                    Online = fe.IsCloudPlaceholder,
                });
                if (p != null && (++count & 255) == 0)
                    p.Text = L.T("Lese Quelle …") + " " + count.ToString("N0");
            }
        }

        /// <summary>Letzter Ordnername; bei Kollision "Name (2)", "Name (3)" … Nie "." oder ".." (R26).</summary>
        public static string SourceName(string sourceRoot, IEnumerable<string> taken)
        {
            string root = (sourceRoot ?? "").TrimEnd('\\', '/');
            string name = Path.GetFileName(root);
            // "D:\Daten\Fotos\." oder "…\Fotos\..": der Name des Ordners, auf den der Pfad zeigt. Sonst zeigte der Ordner
            // der Quelle am Ziel auf die Zielwurzel oder darüber.
            if (name.Length > 0 && name.Trim().Trim('.').Length == 0)
            {
                try { root = Path.GetFullPath(root).TrimEnd('\\', '/'); }
                catch (Exception) { root = ""; }
                name = Path.GetFileName(root);
            }
            if (string.IsNullOrEmpty(name))
            {
                // Laufwerkswurzel "D:" oder Freigabe ohne Namen
                name = Regex.Replace(root, "[\\\\/:?*\"<>|]+", "").Trim();
            }
            if (name.Trim().Trim('.').Length == 0) name = "Quelle";
            var set = new HashSet<string>(taken ?? new string[0], StringComparer.OrdinalIgnoreCase);
            string cand = name;
            for (int i = 2; set.Contains(cand); i++) cand = name + " (" + i + ")";
            return cand;
        }
    }

    /// <summary>Unterschiede zwischen letztem Stand und jetzigem Zustand der Quelle.</summary>
    public sealed class ChangeSet
    {
        public List<IndexEntry> New = new List<IndexEntry>();
        public List<IndexEntry> Changed = new List<IndexEntry>();
        public List<IndexEntry> Deleted = new List<IndexEntry>();
        public List<IndexEntry> Online = new List<IndexEntry>();
        public List<IndexEntry> Unchanged = new List<IndexEntry>();
        Dictionary<string, IndexEntry> lastCi = new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Alter Eintrag (ohne Beachtung der Schreibweise) aus dem letzten Stand; null = keiner.</summary>
        public IndexEntry LastOf(string rel)
        {
            IndexEntry o;
            return rel != null && lastCi.TryGetValue(rel, out o) ? o : null;
        }

        public static ChangeSet Diff(IReadOnlyDictionary<string, IndexEntry> last, List<IndexEntry> now)
        {
            var cs = new ChangeSet();
            cs.lastCi = new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var lastCi = cs.lastCi;
            if (last != null) foreach (var kv in last) lastCi[kv.Key] = kv.Value;

            foreach (var n in now)
            {
                seen.Add(n.Rel);
                if (n.Online) { IndexEntry ol; cs.Online.Add(lastCi.TryGetValue(n.Rel, out ol) ? ol : n); continue; }
                IndexEntry o;
                // auch neu: bisher nur als Cloud-Platzhalter bekannt – die Sicherung hatte nie eine Fassung
                if (!lastCi.TryGetValue(n.Rel, out o) || o.Online) cs.New.Add(n);
                else if (!string.Equals(o.Rel, n.Rel, StringComparison.Ordinal)
                    || o.Size != n.Size || o.WriteTime != n.WriteTime) cs.Changed.Add(n);
                else cs.Unchanged.Add(n);
            }
            foreach (var kv in lastCi)
                if (!seen.Contains(kv.Key)) cs.Deleted.Add(kv.Value);
            return cs;
        }
    }
}
