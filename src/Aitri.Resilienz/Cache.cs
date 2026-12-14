using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Aitri.Resilienz
{
    /// <summary>Zuletzt eingelesene Befundliste eines Ordners, wie sie auf der Platte gespeichert wird.</summary>
    public class CachedScan
    {
        public string Root, Key;
        public bool Deep;
        public DateTime Time;
        public Scanner Scan;
        /// <summary>Einstellungen beim Einlesen (für die Neubewertung mit anderen Grenzwerten).</summary>
        public Options Opt;
    }

    /// <summary>
    /// Merkt sich das Ergebnis des Einlesens je Ordner, damit es nach einem Programmstart sofort wieder da ist.
    /// Ablage: ResilienzPaths.Check\Befundlisten, eine komprimierte Datei je geprüftem Ordner.
    /// </summary>
    public static class ScanCache
    {
        const int Magic = 0x33415343; // "CSA3" (ab hier: Einstellungen und Verzeichnis aller Einträge für die Neubewertung)

        static string Folder()
        {
            return Path.Combine(ResilienzPaths.Check, "Befundlisten");
        }

        /// <summary>Kurzer, stabiler Dateiname je Ordner (auch für die Wortzählung des Ideenspeichers).</summary>
        internal static string Hash(string root)
        {
            string norm = root.TrimEnd('\\').ToUpperInvariant();
            using (var sha = SHA1.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(norm));
                var sb = new StringBuilder();
                for (int i = 0; i < 10; i++) sb.Append(h[i].ToString("x2"));
                return sb.ToString();
            }
        }

        static string FileFor(string root) { return Path.Combine(Folder(), Hash(root) + ".scan"); }

        /// <summary>Ordner aller gespeicherten Befundlisten (liest nur den Kopf jeder Datei).</summary>
        public static List<string> Roots()
        {
            var r = new List<string>();
            foreach (var kv in RootTimes()) r.Add(kv.Key);
            return r;
        }

        /// <summary>Ordner und Zeitpunkt des Einlesens aller gespeicherten Befundlisten (liest nur den Kopf jeder Datei).</summary>
        public static List<KeyValuePair<string, DateTime>> RootTimes()
        {
            var r = new List<KeyValuePair<string, DateTime>>();
            try
            {
                string dir = Folder();
                if (!Directory.Exists(dir)) return r;
                foreach (string f in Directory.GetFiles(dir, "*.scan"))
                {
                    try
                    {
                        using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read))
                        using (var gz = new GZipStream(fs, CompressionMode.Decompress))
                        using (var rd = new BinaryReader(gz, Encoding.UTF8))
                        {
                            if (rd.ReadInt32() != Magic) continue;
                            string root = rd.ReadString();
                            rd.ReadString(); rd.ReadBoolean();   // Schlüssel der Einstellungen, Zugriffsprüfung
                            r.Add(new KeyValuePair<string, DateTime>(root, new DateTime(rd.ReadInt64())));
                        }
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
            return r;
        }

        public static void Save(Scanner sc, Options o, DateTime time)
        {
            if (Settings.ReadOnly) return;
            try
            {
                Directory.CreateDirectory(Folder());
                string file = FileFor(o.Root), tmp = file + ".tmp";
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                using (var gz = new GZipStream(fs, CompressionMode.Compress))
                using (var w = new BinaryWriter(gz, Encoding.UTF8))
                {
                    w.Write(Magic);
                    w.Write(o.Root); w.Write(o.Key()); w.Write(o.Deep); w.Write(time.Ticks);
                    w.Write(sc.Files); w.Write(sc.Dirs); w.Write(sc.Bytes);
                    w.Write(sc.Recs.Count);
                    string lastDir = null;
                    foreach (Rec r in sc.Recs)
                    {
                        // aufeinanderfolgende Befunde liegen meist im selben Ordner: den Ordner dann nicht wiederholen
                        bool same = lastDir != null && string.Equals(r.Dir, lastDir, StringComparison.Ordinal);
                        w.Write((byte)((r.IsDir ? 1 : 0) | (same ? 2 : 0)));
                        if (!same) { w.Write(r.Dir); lastDir = r.Dir; }
                        w.Write(r.Cat); w.Write(r.Problem); w.Write(r.Name); w.Write(r.Detail); w.Write(r.Size);
                    }
                    // Einstellungen beim Einlesen
                    w.Write(o.MaxPath); w.Write(o.MaxName); w.Write(o.MaxItems); w.Write(o.MaxDepth); w.Write(o.PrefixLen); w.Write(o.MaxSize);
                    w.Write(o.ICloud); w.Write(o.ByteNames); w.Write(o.Exclude ?? "");
                    // Verzeichnis aller Einträge (fehlt es, ist keine Neubewertung möglich)
                    MetaIndex idx = sc.Index;
                    w.Write(idx != null);
                    if (idx != null)
                    {
                        w.Write(idx.Entries.Count);
                        lastDir = null;
                        foreach (MetaIndex.Entry e in idx.Entries)
                        {
                            bool same = lastDir != null && ReferenceEquals(e.Dir, lastDir);
                            w.Write((byte)((e.IsDir ? 1 : 0) | (same ? 2 : 0) | (e.Junk ? 4 : 0)));
                            if (!same) { w.Write(e.Dir); lastDir = e.Dir; }
                            w.Write(e.Name);
                            if (!e.IsDir) w.Write(e.Size);
                        }
                        w.Write(idx.Counts.Count);
                        foreach (var kv in idx.Counts) { w.Write(kv.Key); w.Write(kv.Value); }
                    }
                }
                if (File.Exists(file)) File.Delete(file);
                File.Move(tmp, file);
            }
            catch (Exception) { return; }
            // Ideenspeicher: Wörter dieses Ordners neu zählen (gleicher Stand wie die gespeicherte Befundliste)
            try { WordStats.Update(o.Root, sc); } catch (Exception) { }
        }

        /// <summary>Liefert die gespeicherte Befundliste des Ordners oder null (nichts gespeichert oder nicht lesbar).</summary>
        public static CachedScan Load(string root) { return Load(root, false); }

        /// <param name="evenReadOnly">true = auch im Testlauf ohne Schreiben lesen (Ideenspeicher)</param>
        public static CachedScan Load(string root, bool evenReadOnly)
        {
            if (Settings.ReadOnly && !evenReadOnly) return null;
            try
            {
                string file = FileFor(root);
                if (!File.Exists(file)) return null;
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var gz = new GZipStream(fs, CompressionMode.Decompress))
                using (var rd = new BinaryReader(new BufferedStream(gz, 1 << 16), Encoding.UTF8))
                {
                    if (rd.ReadInt32() != Magic) return null;
                    var c = new CachedScan();
                    c.Root = rd.ReadString(); c.Key = rd.ReadString(); c.Deep = rd.ReadBoolean(); c.Time = new DateTime(rd.ReadInt64());
                    if (!string.Equals(c.Root.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return null;
                    var sc = new Scanner(null, null);
                    sc.Files = rd.ReadInt64(); sc.Dirs = rd.ReadInt64(); sc.Bytes = rd.ReadInt64();
                    int n = rd.ReadInt32();
                    if (n < 0) return null;
                    sc.Recs = new List<Rec>(n);
                    // gleiche Texte (Kategorie, Problem, Detail) nur einmal im Speicher halten
                    var pool = new Dictionary<string, string>(StringComparer.Ordinal);
                    string lastDir = "";
                    for (int i = 0; i < n; i++)
                    {
                        var r = new Rec();
                        byte f = rd.ReadByte();
                        r.IsDir = (f & 1) != 0;
                        if ((f & 2) == 0) lastDir = rd.ReadString();
                        r.Dir = lastDir;
                        r.Cat = Pool(pool, rd.ReadString()); r.Problem = Pool(pool, rd.ReadString());
                        r.Name = rd.ReadString(); r.Detail = Pool(pool, rd.ReadString()); r.Size = rd.ReadInt64();
                        sc.Recs.Add(r);
                    }
                    var o = new Options();
                    o.Root = c.Root; o.Deep = c.Deep;
                    o.MaxPath = rd.ReadInt32(); o.MaxName = rd.ReadInt32(); o.MaxItems = rd.ReadInt32(); o.MaxDepth = rd.ReadInt32(); o.PrefixLen = rd.ReadInt32(); o.MaxSize = rd.ReadInt64();
                    o.ICloud = rd.ReadBoolean(); o.ByteNames = rd.ReadBoolean();
                    string ex = rd.ReadString(); o.Exclude = ex.Length == 0 ? null : ex;
                    c.Opt = o;
                    if (rd.ReadBoolean())
                    {
                        int m = rd.ReadInt32();
                        if (m < 0) return null;
                        var idx = new MetaIndex();
                        idx.Entries = new List<MetaIndex.Entry>(m);
                        lastDir = "";
                        for (int i = 0; i < m; i++)
                        {
                            byte f = rd.ReadByte();
                            if ((f & 2) == 0) lastDir = rd.ReadString();
                            var e = new MetaIndex.Entry { Dir = lastDir, IsDir = (f & 1) != 0, Junk = (f & 4) != 0 };
                            e.Name = rd.ReadString();
                            if (!e.IsDir) e.Size = rd.ReadInt64();
                            idx.Entries.Add(e);
                        }
                        int k = rd.ReadInt32();
                        for (int i = 0; i < k; i++) { string d = rd.ReadString(); idx.Counts[d] = rd.ReadInt32(); }
                        sc.Index = idx;
                    }
                    c.Scan = sc;
                    return c;
                }
            }
            catch (Exception) { return null; }
        }

        static string Pool(Dictionary<string, string> pool, string s)
        {
            string v;
            if (pool.TryGetValue(s, out v)) return v;
            if (pool.Count < 50000) pool[s] = s;
            return s;
        }

        /// <summary>Verwirft die gespeicherte Befundliste eines Ordners (nach Änderungen am Datenbestand).</summary>
        public static void Drop(string root)
        {
            if (Settings.ReadOnly || string.IsNullOrEmpty(root)) return;
            try { File.Delete(FileFor(root)); } catch (Exception) { }
        }

        /// <summary>
        /// Verwirft die gespeicherten Befundlisten aller Ordner, in denen (oder über denen) einer der Pfade liegt – nach Änderungen, die ai.TRI
        /// selbst vorgenommen hat (Aufträge wie Kopieren, Verschieben, Löschen; Umbenennen in der Liste). Liest nur den Kopf jeder gespeicherten Liste.
        /// </summary>
        public static void DropAffected(IEnumerable<string> paths)
        {
            if (Settings.ReadOnly) return;
            var list = new List<string>();
            foreach (string x in paths) if (!string.IsNullOrEmpty(x)) list.Add(x.TrimEnd('\\'));
            if (list.Count == 0) return;
            foreach (string root in Roots())
            {
                string r = root.TrimEnd('\\');
                foreach (string x in list)
                    if (string.Equals(x, r, StringComparison.OrdinalIgnoreCase) || x.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase)
                        || r.StartsWith(x + "\\", StringComparison.OrdinalIgnoreCase))
                    {
                        Drop(root);
                        break;
                    }
            }
        }

        /// <summary>Verwirft alle gespeicherten Befundlisten (z. B. nach „Rückgängig“, das beliebige Ordner betreffen kann).</summary>
        public static void DropAll()
        {
            if (Settings.ReadOnly) return;
            try { foreach (string f in Directory.GetFiles(Folder(), "*.scan")) { try { File.Delete(f); } catch (Exception) { } } }
            catch (Exception) { }
        }
    }
}
