using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Aitri.Resilienz
{
    /// <summary>Gruppe inhaltlich gleicher Dateien.</summary>
    public class DupGroup
    {
        public int No;
        public string Hash;
        public List<FileItem> Files = new List<FileItem>();
        public long Size { get { return Files.Count > 0 ? Files[0].Size : 0; } }
    }

    /// <summary>Prüfungen, die den Inhalt der Dateien lesen: Duplikate, geschützte/beschädigte Dateien, Prüfsummenliste.</summary>
    public static partial class Engine
    {
        const int Block = 1 << 20;

        public static Rec FileRec(string cat, string problem, FileItem f, string detail)
        {
            var r = new Rec();
            r.Cat = cat; r.Problem = problem; r.Dir = f.Dir; r.Name = f.Name; r.Size = f.Size; r.Detail = detail ?? "";
            return r;
        }

        static string Hex(byte[] h)
        {
            var sb = new StringBuilder(h.Length * 2);
            foreach (byte b in h) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        /// <summary>SHA-256 einer ganzen Datei; zählt die gelesenen Bytes in done und meldet den Fortschritt.</summary>
        static string HashFile(string path, Progress p, ref long done, long total, string label)
        {
            var buf = new byte[Block];
            using (var sha = SHA256.Create())
            using (var fs = Native.OpenRead(path))
            {
                int n;
                while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                {
                    if (p.Cancel) throw new OperationCanceledException();
                    sha.TransformBlock(buf, 0, n, null, 0);
                    done += n;
                    p.Text = label + " " + (total > 0 ? Math.Min(100, done * 100 / total) : 100) + " % (" + Fmt.Size(done) + " / " + Fmt.Size(total) + ") – " + Native.NameOf(path);
                }
                sha.TransformFinalBlock(buf, 0, 0);
                return Hex(sha.Hash);
            }
        }

        /// <summary>SHA-256 einer ganzen Datei als Hex in Kleinbuchstaben (ohne Fortschrittsanzeige).</summary>
        public static string Sha256Hex(string path)
        {
            long done = 0;
            return HashFile(path, new Progress(), ref done, 0, "");
        }

        /// <summary>Schneller Vorab-Vergleich: SHA-256 über Anfang und Ende der Datei (je 64 KB).</summary>
        static string QuickHash(string path, long size)
        {
            const int part = 64 << 10;
            using (var sha = SHA256.Create())
            using (var fs = Native.OpenRead(path))
            {
                var buf = new byte[part];
                int n = ReadFull(fs, buf, part);
                sha.TransformBlock(buf, 0, n, null, 0);
                if (size > 2 * part)
                {
                    fs.Seek(size - part, SeekOrigin.Begin);
                    n = ReadFull(fs, buf, part);
                    sha.TransformBlock(buf, 0, n, null, 0);
                }
                sha.TransformFinalBlock(buf, 0, 0);
                return Hex(sha.Hash);
            }
        }

        static int ReadFull(Stream s, byte[] buf, int count)
        {
            int got = 0, n;
            while (got < count && (n = s.Read(buf, got, count - got)) > 0) got += n;
            return got;
        }

        // ================= Duplikate =================
        /// <summary>
        /// Sucht inhaltlich gleiche Dateien: erst gleiche Größe, dann Anfang und Ende, zuletzt die vollständige SHA-256-Prüfsumme.
        /// Leere Dateien und (ohne online = true) reine Cloud-Platzhalter werden nicht verglichen. Lesefehler landen in problems.
        /// </summary>
        public static List<DupGroup> FindDuplicates(List<FileItem> files, bool online, Progress p, List<Rec> problems)
        {
            var groups = new List<DupGroup>();
            var bySize = files.Where(f => f.Size > 0 && (online || !f.Online)).GroupBy(f => f.Size).Where(g => g.Count() > 1).ToList();
            int total = bySize.Sum(g => g.Count()), i = 0;
            var stage2 = new List<List<FileItem>>();
            foreach (var g in bySize)
            {
                var byQuick = new Dictionary<string, List<FileItem>>(StringComparer.Ordinal);
                foreach (FileItem f in g)
                {
                    if (p.Cancel) return groups;
                    if ((++i & 15) == 0) p.Text = L.F("Vergleiche Anfang und Ende gleich großer Dateien … {0} von {1}", i.ToString("N0"), total.ToString("N0"));
                    string q;
                    try { q = QuickHash(f.Path, f.Size); }
                    catch (Exception ex) { problems.Add(FileRec(C.Access, P.Unreadable, f, ex.Message)); continue; }
                    List<FileItem> l;
                    if (!byQuick.TryGetValue(q, out l)) byQuick[q] = l = new List<FileItem>();
                    l.Add(f);
                }
                foreach (var l in byQuick.Values) if (l.Count > 1) stage2.Add(l);
            }
            long bytes = stage2.Where(l => l[0].Size > (128 << 10)).Sum(l => l.Sum(f => f.Size)), done = 0;
            foreach (var l in stage2)
            {
                var byFull = new Dictionary<string, List<FileItem>>(StringComparer.Ordinal);
                foreach (FileItem f in l)
                {
                    if (p.Cancel) return groups;
                    string h;
                    try
                    {
                        // bis 128 KB deckt der Vorab-Vergleich bereits den ganzen Inhalt ab – trotzdem vollständig rechnen (billig)
                        long dummy = 0;
                        h = f.Size > (128 << 10) ? HashFile(f.Path, p, ref done, bytes, L.T("Vergleiche vollständige Inhalte …")) : HashFile(f.Path, new Progress(), ref dummy, 0, "");
                    }
                    catch (OperationCanceledException) { return groups; }
                    catch (Exception ex) { problems.Add(FileRec(C.Access, P.Unreadable, f, ex.Message)); continue; }
                    List<FileItem> m;
                    if (!byFull.TryGetValue(h, out m)) byFull[h] = m = new List<FileItem>();
                    m.Add(f);
                }
                foreach (var kv in byFull)
                    if (kv.Value.Count > 1)
                    {
                        var dg = new DupGroup { Hash = kv.Key };
                        dg.Files.AddRange(kv.Value.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase));
                        groups.Add(dg);
                    }
            }
            // größte Platzverschwendung zuerst
            groups = groups.OrderByDescending(g => g.Size * (g.Files.Count - 1)).ToList();
            for (int k = 0; k < groups.Count; k++) groups[k].No = k + 1;
            return groups;
        }

        public static List<Rec> DupRecs(List<DupGroup> groups)
        {
            var res = new List<Rec>();
            foreach (DupGroup g in groups)
                foreach (FileItem f in g.Files)
                    res.Add(FileRec(C.Dup, P.Same, f, L.F("Gruppe {0} · {1} gleiche Dateien · SHA-256 {2}…", g.No, g.Files.Count, g.Hash.Substring(0, 12))));
            return res;
        }

        // ================= Geschützte oder beschädigte Dateien =================
        static readonly HashSet<string> OoxmlExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".docx", ".docm", ".dotx", ".dotm", ".xlsx", ".xlsm", ".xltx", ".xltm", ".xlsb", ".xlam", ".pptx", ".pptm", ".potx", ".potm", ".ppsx", ".ppsm", ".vsdx", ".vsdm" };
        static readonly HashSet<string> OdfExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".odt", ".ods", ".odp", ".odg", ".ott", ".ots", ".otp" };
        static readonly HashSet<string> CfbExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".doc", ".dot", ".xls", ".xlt", ".ppt", ".pps", ".pot", ".msg", ".vsd", ".pub" };

        static bool Starts(byte[] b, int n, params byte[] sig)
        {
            if (n < sig.Length) return false;
            for (int i = 0; i < sig.Length; i++) if (b[i] != sig[i]) return false;
            return true;
        }

        static bool StartsText(byte[] b, int n, string s) { return Starts(b, n, Encoding.ASCII.GetBytes(s)); }

        /// <summary>Erwartete Anfangsbytes je Endung (nur für verbreitete Formate mit eindeutiger Kennung).</summary>
        static bool? MagicMatches(string ext, byte[] b, int n)
        {
            switch (ext)
            {
                case ".pdf":
                    {
                        // „%PDF“ muss in den ersten 1.024 Bytes stehen
                        string head = Encoding.ASCII.GetString(b, 0, Math.Min(n, 1024));
                        return head.Contains("%PDF");
                    }
                case ".zip": return Starts(b, n, 0x50, 0x4B, 0x03, 0x04) || Starts(b, n, 0x50, 0x4B, 0x05, 0x06);
                case ".7z": return Starts(b, n, 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C);
                case ".rar": return StartsText(b, n, "Rar!");
                case ".jpg": case ".jpeg": return Starts(b, n, 0xFF, 0xD8, 0xFF);
                case ".png": return Starts(b, n, 0x89, 0x50, 0x4E, 0x47);
                case ".gif": return StartsText(b, n, "GIF8");
                case ".bmp": return StartsText(b, n, "BM");
                case ".tif": case ".tiff": return Starts(b, n, 0x49, 0x49, 0x2A, 0x00) || Starts(b, n, 0x4D, 0x4D, 0x00, 0x2A);
                case ".rtf": return StartsText(b, n, "{\\rtf");
                case ".mp4": case ".m4a": case ".m4v": return n >= 8 && Encoding.ASCII.GetString(b, 4, 4) == "ftyp";
                default: return null;
            }
        }

        static bool AllZero(byte[] b, int n) { for (int i = 0; i < n; i++) if (b[i] != 0) return false; return true; }

        /// <summary>Prüft eine einzelne Datei; liefert (Problem, Erklärung) oder null, wenn nichts auffällt.</summary>
        static KeyValuePair<string, string>? CheckOne(FileItem f)
        {
            string ext = Path.GetExtension(f.Name).ToLowerInvariant();
            var head = new byte[4096];
            int n;
            using (var fs = Native.OpenRead(f.Path))
            {
                n = ReadFull(fs, head, head.Length);
                if (n > 0 && AllZero(head, n))
                {
                    bool tailZero = true;
                    if (f.Size > head.Length)
                    {
                        var tail = new byte[4096];
                        fs.Seek(Math.Max(0, f.Size - tail.Length), SeekOrigin.Begin);
                        int m = ReadFull(fs, tail, tail.Length);
                        tailZero = AllZero(tail, m);
                    }
                    if (tailZero) return Pair(P.Zeros, "Typisch für abgebrochene Kopien oder defekte Datenträger – die Datei lässt sich meist nicht mehr öffnen");
                }
                if (ext == ".pdf" && n > 0 && Encoding.ASCII.GetString(head, 0, Math.Min(n, 1024)).Contains("%PDF"))
                {
                    // Verschlüsselung steht im Trailer am Dateiende (bei „linearisierten“ PDFs auch am Anfang)
                    const int part = 256 << 10;
                    var buf = new byte[(int)Math.Min(part, f.Size)];
                    fs.Seek(Math.Max(0, f.Size - buf.Length), SeekOrigin.Begin);
                    int m = ReadFull(fs, buf, buf.Length);
                    string tail = Encoding.ASCII.GetString(buf, 0, m);
                    string first = Encoding.ASCII.GetString(head, 0, n);
                    if (tail.Contains("/Encrypt") || first.Contains("/Encrypt"))
                        return Pair(P.PdfLocked, "Die PDF ist verschlüsselt: entweder mit Kennwort zum Öffnen oder mit Einschränkungen (Drucken, Kopieren). Für die Langzeitarchivierung ungeeignet (PDF/A verbietet Verschlüsselung)");
                }
                if (ext == ".zip" && Starts(head, n, 0x50, 0x4B, 0x03, 0x04) && n >= 8 && (head[6] & 1) != 0)
                    return Pair(P.Protected, "ZIP-Archiv mit Kennwort – ohne Kennwort ist der Inhalt später nicht mehr lesbar");
            }
            if (f.Size == 0) return null;

            if (OoxmlExt.Contains(ext) || OdfExt.Contains(ext))
            {
                if (Starts(head, n, 0xD0, 0xCF, 0x11, 0xE0))
                    return OoxmlExt.Contains(ext)
                        ? Pair(P.Protected, "Office-Datei mit Kennwort zum Öffnen – ohne Kennwort ist der Inhalt später nicht mehr lesbar")
                        : Pair(P.WrongType, "Altes Office-Format unter neuer Endung");
                if (!Starts(head, n, 0x50, 0x4B, 0x03, 0x04)) return Pair(P.WrongType, "Erwartet wird ein ZIP-basiertes Office-Format");
                try
                {
                    using (var fs = Native.OpenRead(f.Path))
                    using (var za = new ZipArchive(fs, ZipArchiveMode.Read))
                    {
                        if (OoxmlExt.Contains(ext))
                        {
                            if (za.GetEntry("[Content_Types].xml") == null) return Pair(P.Damaged, "Pflichtbestandteil [Content_Types].xml fehlt");
                        }
                        else
                        {
                            ZipArchiveEntry man = za.GetEntry("META-INF/manifest.xml");
                            if (man == null) return Pair(P.Damaged, "Pflichtbestandteil META-INF/manifest.xml fehlt");
                            using (var sr = new StreamReader(man.Open(), Encoding.UTF8))
                                if (sr.ReadToEnd().Contains("encryption-data")) return Pair(P.Protected, "OpenDocument-Datei mit Kennwort – ohne Kennwort ist der Inhalt später nicht mehr lesbar");
                        }
                    }
                }
                catch (InvalidDataException ex) { return Pair(P.Damaged, L.T("ZIP-Struktur defekt") + ": " + ex.Message); }
                return null;
            }
            if (CfbExt.Contains(ext))
            {
                if (Starts(head, n, 0xD0, 0xCF, 0x11, 0xE0)) return null;
                if (Starts(head, n, 0x50, 0x4B, 0x03, 0x04)) return Pair(P.WrongType, "Neues Office-Format (ZIP) unter alter Endung");
                return Pair(P.WrongType, "Erwartet wird das alte Office-Format (OLE)");
            }
            bool? ok = MagicMatches(ext, head, n);
            if (ok == false) return Pair(P.WrongType, L.F("Die ersten Bytes passen nicht zum Format {0} – Datei beschädigt oder falsch benannt", ext));
            return null;
        }

        static KeyValuePair<string, string>? Pair(string problem, string detail) { return new KeyValuePair<string, string>(problem, detail); }

        public static List<Rec> CheckContent(List<FileItem> files, bool online, Progress p, out int skippedOnline)
        {
            var res = new List<Rec>();
            skippedOnline = 0;
            int i = 0;
            foreach (FileItem f in files)
            {
                if (p.Cancel) break;
                if ((++i & 31) == 0) p.Text = L.F("Prüfe Dateiinhalte … {0} von {1}", i.ToString("N0"), files.Count.ToString("N0"));
                if (f.Online && !online) { skippedOnline++; continue; }
                try
                {
                    var r = CheckOne(f);
                    if (r != null) res.Add(FileRec(C.Content, r.Value.Key, f, L.T(r.Value.Value)));
                }
                catch (Exception ex) { res.Add(FileRec(C.Access, P.Unreadable, f, ex.Message)); }
            }
            return res;
        }

        // ================= Prüfsummenliste =================
        static string Rel(string root, string path)
        {
            string prefix = root.EndsWith("\\") ? root : root + "\\";
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? path.Substring(prefix.Length) : path;
        }

        /// <summary>
        /// Schreibt eine Prüfsummenliste im verbreiteten Format „SHA-256 *relativer/Pfad“ (lesbar u. a. mit sha256sum -c und 7-Zip).
        /// Liefert die Dateien, die nicht aufgenommen werden konnten.
        /// </summary>
        public static List<Rec> WriteManifest(List<FileItem> files, string root, string file, bool online, Progress p, out int count, out long bytes)
        {
            var res = new List<Rec>();
            count = 0; bytes = 0;
            var todo = files.Where(f => online || !f.Online).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
            foreach (FileItem f in files.Where(f => !online && f.Online)) res.Add(FileRec(C.Sum, P.NotChecked, f, L.T("Nicht in der Liste – Lesen hätte einen Download ausgelöst")));
            long total = todo.Sum(f => f.Size), done = 0;
            string tmp = file + ".tmp";
            using (var w = new StreamWriter(tmp, false, new UTF8Encoding(false)))
            {
                w.NewLine = "\n";
                foreach (FileItem f in todo)
                {
                    if (p.Cancel) break;
                    string h;
                    try { h = HashFile(f.Path, p, ref done, total, L.T("Berechne Prüfsummen …")); }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex) { res.Add(FileRec(C.Access, P.Unreadable, f, ex.Message)); continue; }
                    w.WriteLine(h + " *" + Rel(root, f.Path).Replace('\\', '/'));
                    count++; bytes += f.Size;
                }
            }
            if (p.Cancel) { try { File.Delete(tmp); } catch (Exception) { } return res; }
            if (File.Exists(file)) File.Delete(file);
            File.Move(tmp, file);
            return res;
        }

        static readonly Regex SumLine = new Regex(@"^\s*\\?([0-9a-fA-F]{64}) [ *](.+?)\s*$");

        /// <summary>Vergleicht den Ordner mit einer Prüfsummenliste. ok = Anzahl unveränderter Dateien.</summary>
        public static List<Rec> VerifyManifest(List<FileItem> files, string root, string manifest, bool online, Progress p, out int ok, out int listed)
        {
            var res = new List<Rec>();
            ok = 0; listed = 0;
            var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in File.ReadAllLines(manifest, Encoding.UTF8))
            {
                Match m = SumLine.Match(line);
                if (!m.Success) continue;
                string rel = m.Groups[2].Value.Replace('/', '\\');
                if (rel.StartsWith(".\\")) rel = rel.Substring(2);
                expected[rel] = m.Groups[1].Value.ToLowerInvariant();
            }
            listed = expected.Count;
            if (listed == 0) throw new InvalidOperationException(L.T("In der gewählten Datei stehen keine SHA-256-Prüfsummen."));
            var present = new Dictionary<string, FileItem>(StringComparer.OrdinalIgnoreCase);
            foreach (FileItem f in files) present[Rel(root, f.Path)] = f;
            string manFull = Path.GetFullPath(manifest);
            long total = expected.Keys.Where(present.ContainsKey).Select(k => present[k]).Where(f => online || !f.Online).Sum(f => f.Size), done = 0;
            foreach (var kv in expected.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (p.Cancel) break;
                FileItem f;
                if (!present.TryGetValue(kv.Key, out f))
                {
                    string full = Native.Join(root, kv.Key);
                    var r = new Rec { Cat = C.Sum, Problem = P.SumMissing, Dir = Native.ParentOf(full) ?? "", Name = Native.NameOf(full), Detail = L.T("Steht in der Prüfsummenliste, ist im Ordner aber nicht vorhanden") };
                    res.Add(r);
                    continue;
                }
                if (f.Online && !online) { res.Add(FileRec(C.Sum, P.NotChecked, f, L.T("Lesen hätte einen Download ausgelöst"))); continue; }
                string h;
                try { h = HashFile(f.Path, p, ref done, total, L.T("Prüfe gegen Prüfsummenliste …")); }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { res.Add(FileRec(C.Access, P.Unreadable, f, ex.Message)); continue; }
                if (h == kv.Value) ok++;
                else res.Add(FileRec(C.Sum, P.SumChanged, f, L.F("Erwartet {0}…, gefunden {1}…", kv.Value.Substring(0, 12), h.Substring(0, 12))));
            }
            if (!p.Cancel)
                foreach (var kv in present.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                    if (!expected.ContainsKey(kv.Key) && !string.Equals(kv.Value.Path, manFull, StringComparison.OrdinalIgnoreCase))
                        res.Add(FileRec(C.Sum, P.SumExtra, kv.Value, L.T("Im Ordner vorhanden, aber nicht in der Prüfsummenliste (neu hinzugekommen oder umbenannt)")));
            return res;
        }

        // ================= Leere Ordner =================
        /// <summary>
        /// Entfernt leere Ordner (Quarantäne oder endgültig). Wird dadurch der übergeordnete Ordner leer, wird er ebenfalls entfernt –
        /// höchstens bis unterhalb des geprüften Ordners.
        /// </summary>
        public static List<Rec> ExecEmptyDirs(List<Rec> items, string root, string qDir, bool permanent, Progress p)
        {
            var res = new List<Rec>();
            string rootNorm = root.TrimEnd('\\');
            var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var queue = new List<Rec>(items.OrderByDescending(r => r.FullPath.Length));
            for (int i = 0; i < queue.Count; i++)
            {
                Rec r = queue[i];
                if (!done.Add(r.FullPath)) continue;
                int err;
                List<FsEntry> l = Native.List(r.FullPath, out err);
                if (err == 0 && l.Count > 0)
                {
                    res.Add(Result(C.ResSkip, permanent ? "Löschen" : "Quarantäne", r.Dir, r.Name, true, 0, L.T(P.EmptyDir), "", Skip("Ordner ist inzwischen nicht mehr leer")));
                    continue;
                }
                List<Rec> one = ExecDelete(new List<Rec> { r }, qDir, permanent, p);
                res.AddRange(one);
                if (one.Count == 1 && one[0].Cat == C.ResOk)
                {
                    string parent = r.Dir.TrimEnd('\\');
                    if (parent.Length > rootNorm.Length && parent.StartsWith(rootNorm + "\\", StringComparison.OrdinalIgnoreCase) && !done.Contains(parent))
                    {
                        List<FsEntry> pl = Native.List(parent, out err);
                        if (err == 0 && pl.Count == 0)
                            queue.Add(new Rec { Cat = C.Hint, Problem = P.EmptyDir, Dir = Native.ParentOf(parent) ?? "", Name = Native.NameOf(parent), IsDir = true, Detail = L.T("Durch das Entfernen leer geworden") });
                    }
                }
            }
            return res;
        }
    }
}
