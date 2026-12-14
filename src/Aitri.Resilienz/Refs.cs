using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Aitri.Resilienz
{
    /// <summary>Ein Verweis aus einem Dokument (Excel-Verknüpfung, Hyperlink, Verknüpfungsdatei) auf eine Datei oder einen Ordner.</summary>
    public class RefInfo
    {
        public string Doc;        // Dokument, in dem der Verweis steht
        public string Kind;       // Art (deutscher Schlüssel)
        public string Raw;        // Verweis so, wie er im Dokument steht
        public string Abs;        // aufgelöster vollständiger Pfad (null = kein Dateiverweis)
        public string Entry;      // Office: Teil der ZIP-Datei (…/_rels/….rels)
        public string RelId;      // Office: Id der Beziehung
        public bool Exists;
    }

    /// <summary>Verweis, zerlegt in Pfadabschnitte – erlaubt das Ersetzen einzelner Namen unter Beibehaltung der Schreibweise.</summary>
    class RefPath
    {
        public string Prefix = "", Fragment = "";
        public readonly List<string> Segs = new List<string>();   // Abschnitte, wie sie im Verweis stehen
        public readonly List<string> Seps = new List<string>();   // Trennzeichen nach jedem Abschnitt
        public readonly List<string> Abs = new List<string>();    // vollständiger Pfad bis zu diesem Abschnitt (null = nicht umbenennbar)
        public string Full;
        public bool Encoded;

        static readonly Regex Scheme = new Regex("^[A-Za-z][A-Za-z0-9+.-]+:");

        static string Dec(string s, bool enc)
        {
            if (!enc || s.IndexOf('%') < 0) return s;
            try { return Uri.UnescapeDataString(s); } catch (Exception) { return s; }
        }

        /// <summary>Zerlegt und löst auf. encoded = Verweis ist ein URI (Office, .url), Prozentzeichen sind kodiert. null = kein Dateiverweis.</summary>
        public static RefPath Parse(string docDir, string raw, bool encoded)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            var r = new RefPath();
            r.Encoded = encoded;
            string s = raw;
            int hash = s.IndexOf('#');
            if (encoded && hash >= 0) { r.Fragment = s.Substring(hash); s = s.Substring(0, hash); }
            if (s.Length == 0) return null;   // nur Sprungmarke im selben Dokument
            bool unc = false, drive = false, rootRel = false;
            int pos = 0;
            if (s.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                pos = 5;
                int slashes = 0;
                while (pos < s.Length && (s[pos] == '/' || s[pos] == '\\')) { pos++; slashes++; }
                if (pos + 1 < s.Length && char.IsLetter(s[pos]) && (s[pos + 1] == ':' || s[pos + 1] == '|')) drive = true;
                else unc = true;
                if (slashes == 0) return null;
            }
            else if (Scheme.IsMatch(s) && !(s.Length > 1 && s[1] == ':')) return null;   // http:, mailto: …
            else if (s.StartsWith("\\\\") || s.StartsWith("//")) { unc = true; pos = 2; }
            else if (s.Length >= 2 && char.IsLetter(s[0]) && s[1] == ':') drive = true;
            else if (s.StartsWith("\\") || s.StartsWith("/")) { rootRel = true; pos = 1; }
            r.Prefix = s.Substring(0, pos);
            // Abschnitte samt Trennzeichen
            var cur = new StringBuilder();
            for (int i = pos; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '/' || c == '\\') { r.Segs.Add(cur.ToString()); r.Seps.Add(c.ToString()); cur.Length = 0; }
                else cur.Append(c);
            }
            r.Segs.Add(cur.ToString()); r.Seps.Add("");
            string path = unc || drive ? null : rootRel ? Native.VolumeRoot(docDir) : docDir;
            for (int i = 0; i < r.Segs.Count; i++)
            {
                string d = Dec(r.Segs[i], encoded);
                if (unc && i == 0) { path = "\\\\" + d; r.Abs.Add(null); continue; }
                if (unc && i == 1) { path = path + "\\" + d; r.Abs.Add(null); continue; }
                if (drive && i == 0) { path = d.Substring(0, 1) + ":\\"; r.Abs.Add(null); continue; }
                if (d.Length == 0 || d == ".") { r.Abs.Add(null); continue; }
                if (d == "..") { path = Native.ParentOf(path) ?? path; r.Abs.Add(null); continue; }
                path = Native.Join(path, d);
                r.Abs.Add(path);
            }
            if (path == null || (unc && r.Segs.Count < 2)) return null;
            r.Full = path.Length > 3 ? path.TrimEnd('\\') : path;
            return r;
        }

        /// <summary>Neuer Verweis, bei dem umbenannte Abschnitte ersetzt sind; null = nichts geändert.</summary>
        public string Rewrite(Func<string, string> translate)
        {
            bool changed = false;
            var sb = new StringBuilder(Prefix);
            for (int i = 0; i < Segs.Count; i++)
            {
                string seg = Segs[i];
                if (Abs[i] != null)
                {
                    string now = translate(Abs[i]);
                    string oldName = Native.NameOf(Abs[i]), newName = Native.NameOf(now);
                    if (!string.Equals(oldName, newName, StringComparison.Ordinal))
                    {
                        seg = Encoded && (seg.IndexOf('%') >= 0 || newName.IndexOfAny(new[] { '#', '%' }) >= 0) ? Uri.EscapeDataString(newName) : newName;
                        changed = true;
                    }
                }
                sb.Append(seg).Append(Seps[i]);
            }
            return changed ? sb.Append(Fragment).ToString() : null;
        }

        /// <summary>Verweis auf ein ganz neues Ziel in der Schreibweise des alten (relativ bleibt relativ, file: bleibt file:).</summary>
        public static string Make(string docDir, string oldRaw, string target, bool encoded)
        {
            var old = Parse(docDir, oldRaw, encoded);
            string sep = oldRaw.IndexOf('/') >= 0 && oldRaw.IndexOf('\\') < 0 ? "/" : "\\";
            bool enc = encoded && oldRaw.IndexOf('%') >= 0;
            Func<string, string> E = x => enc ? Uri.EscapeDataString(x) : x;
            string frag = old != null ? old.Fragment : "";
            bool relative = old != null && old.Prefix.Length == 0 && !(oldRaw.Length >= 2 && oldRaw[1] == ':') && !oldRaw.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
            if (relative && string.Equals(Native.VolumeRoot(docDir), Native.VolumeRoot(target), StringComparison.OrdinalIgnoreCase))
            {
                string[] a = docDir.TrimEnd('\\').Split('\\'), b = target.Split('\\');
                int k = 0;
                while (k < a.Length && k < b.Length - 1 && string.Equals(a[k], b[k], StringComparison.OrdinalIgnoreCase)) k++;
                var parts = new List<string>();
                for (int i = k; i < a.Length; i++) parts.Add("..");
                for (int i = k; i < b.Length; i++) parts.Add(E(b[i]));
                return string.Join(sep, parts.ToArray()) + frag;
            }
            string body;
            if (target.StartsWith("\\\\")) body = string.Join(sep, target.Substring(2).Split('\\').Select(E).ToArray());
            else body = target.Substring(0, 2) + sep + string.Join(sep, target.Substring(3).Split('\\').Select(E).ToArray());
            string prefix;
            if (oldRaw.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) prefix = target.StartsWith("\\\\") ? "file://" : "file:///";
            else prefix = target.StartsWith("\\\\") ? sep + sep : "";
            if (prefix.StartsWith("file:")) body = body.Replace('\\', '/');
            return prefix + body + frag;
        }
    }

    public static partial class Engine
    {
        static readonly HashSet<string> RefOfficeExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".docx", ".docm", ".dotx", ".dotm", ".xlsx", ".xlsm", ".xltx", ".xltm", ".xlam", ".pptx", ".pptm", ".potx", ".potm", ".ppsx", ".ppsm" };
        static readonly HashSet<string> RefOldExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".xls", ".xlt", ".doc", ".dot", ".ppt", ".pps" };
        const string RelNs = "http://schemas.openxmlformats.org/package/2006/relationships";

        static string KindOf(string type)
        {
            string t = (type ?? "").ToLowerInvariant();
            if (t.EndsWith("externallinkpath") || t.Contains("xlexternallinkpath")) return "Excel-Verknüpfung";
            if (t.EndsWith("/hyperlink")) return "Hyperlink";
            if (t.EndsWith("/attachedtemplate")) return "Dokumentvorlage";
            if (t.EndsWith("/oleobject")) return "Verknüpftes Objekt";
            if (t.EndsWith("/image")) return "Verknüpftes Bild";
            if (t.EndsWith("/subdocument")) return "Filialdokument";
            return "Externer Verweis";
        }

        /// <summary>Alle Datei-Verweise eines Office-Dokuments (aus den Beziehungsdateien *.rels mit TargetMode="External").</summary>
        static List<RefInfo> OfficeRefs(string doc)
        {
            var res = new List<RefInfo>();
            string dir = Native.ParentOf(doc);
            using (var fs = Native.OpenRead(doc))
            {
                var head = new byte[4];
                int n = ReadFull(fs, head, 4);
                if (n == 4 && head[0] == 0xD0 && head[1] == 0xCF) throw new RefDocException(L.T("Kennwortgeschützt – Verweise nicht lesbar"));
                fs.Seek(0, SeekOrigin.Begin);
                using (var za = new ZipArchive(fs, ZipArchiveMode.Read))
                    foreach (ZipArchiveEntry e in za.Entries)
                    {
                        if (!e.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)) continue;
                        var xd = new XmlDocument();
                        using (Stream s = e.Open()) xd.Load(s);
                        foreach (XmlElement rel in xd.GetElementsByTagName("Relationship", RelNs))
                        {
                            if (!string.Equals(rel.GetAttribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase)) continue;
                            string raw = rel.GetAttribute("Target");
                            RefPath rp = RefPath.Parse(dir, raw, true);
                            if (rp == null) continue;
                            res.Add(new RefInfo { Doc = doc, Kind = KindOf(rel.GetAttribute("Type")), Raw = raw, Abs = rp.Full, Entry = e.FullName, RelId = rel.GetAttribute("Id") });
                        }
                    }
            }
            return res;
        }

        class RefDocException : Exception { public RefDocException(string m) : base(m) { } }

        /// <summary>Ziel einer Windows-Verknüpfung (.lnk) aus dem Binärformat (MS-SHLLINK), ohne die Verknüpfung aufzulösen.</summary>
        static string LnkTarget(string path)
        {
            byte[] b;
            using (var fs = Native.OpenRead(path))
            {
                if (fs.Length > (4 << 20)) return null;
                b = new byte[fs.Length];
                ReadFull(fs, b, b.Length);
            }
            if (b.Length < 0x4C || BitConverter.ToInt32(b, 0) != 0x4C) return null;
            uint flags = BitConverter.ToUInt32(b, 0x14);
            int pos = 0x4C;
            if ((flags & 1) != 0) pos += 2 + BitConverter.ToUInt16(b, pos);
            if ((flags & 2) == 0 || pos + 0x1C > b.Length) return null;
            int li = pos;
            int liHeader = BitConverter.ToInt32(b, li + 4);
            uint liFlags = BitConverter.ToUInt32(b, li + 8);
            int localOff = BitConverter.ToInt32(b, li + 16), netOff = BitConverter.ToInt32(b, li + 20), suffixOff = BitConverter.ToInt32(b, li + 24);
            bool uni = liHeader >= 0x24;
            string suffix = uni && BitConverter.ToInt32(b, li + 32) > 0 ? Utf16Z(b, li + BitConverter.ToInt32(b, li + 32)) : AnsiZ(b, li + suffixOff);
            if ((liFlags & 1) != 0)
            {
                string local = uni && BitConverter.ToInt32(b, li + 28) > 0 ? Utf16Z(b, li + BitConverter.ToInt32(b, li + 28)) : AnsiZ(b, li + localOff);
                return Native.Join(local, suffix);
            }
            if ((liFlags & 2) != 0)
            {
                int cn = li + netOff;
                int nameOff = BitConverter.ToInt32(b, cn + 8);
                string net = nameOff > 0x14 && BitConverter.ToInt32(b, cn + 20) > 0 ? Utf16Z(b, cn + BitConverter.ToInt32(b, cn + 20)) : AnsiZ(b, cn + nameOff);
                return Native.Join(net, suffix);
            }
            return null;
        }

        static string AnsiZ(byte[] b, int o) { int e = o; while (e < b.Length && b[e] != 0) e++; return Encoding.Default.GetString(b, o, e - o); }
        static string Utf16Z(byte[] b, int o) { int e = o; while (e + 1 < b.Length && (b[e] != 0 || b[e + 1] != 0)) e += 2; return Encoding.Unicode.GetString(b, o, e - o); }

        static string UrlLine(string text)
        {
            foreach (string line in text.Split('\n'))
            {
                string l = line.Trim();
                if (l.StartsWith("URL=", StringComparison.OrdinalIgnoreCase)) return l.Substring(4);
            }
            return null;
        }

        static string ReadText(string path)
        {
            using (var fs = Native.OpenRead(path))
            using (var sr = new StreamReader(fs, Encoding.Default, true)) return sr.ReadToEnd();
        }

        /// <summary>Liest alle Verweise einer Datei; leere Liste, wenn die Datei keine Verweise enthalten kann.</summary>
        static List<RefInfo> RefsOf(string path)
        {
            string ext = Path.GetExtension(path);
            if (RefOfficeExt.Contains(ext)) return OfficeRefs(path);
            var res = new List<RefInfo>();
            string dir = Native.ParentOf(path);
            if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                string t = LnkTarget(path);
                if (t != null) res.Add(new RefInfo { Doc = path, Kind = "Verknüpfung (.lnk)", Raw = t, Abs = t.Length > 3 ? t.TrimEnd('\\') : t });
            }
            else if (ext.Equals(".url", StringComparison.OrdinalIgnoreCase))
            {
                string raw = UrlLine(ReadText(path));
                RefPath rp = raw == null ? null : RefPath.Parse(dir, raw, true);
                if (rp != null) res.Add(new RefInfo { Doc = path, Kind = "Internetverknüpfung (.url)", Raw = raw, Abs = rp.Full });
            }
            return res;
        }

        static bool IsRefCandidate(string path)
        {
            string ext = Path.GetExtension(path);
            return RefOfficeExt.Contains(ext) || ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) || ext.Equals(".url", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Sucht in allen Office-Dokumenten, .lnk- und .url-Dateien nach Verweisen auf Dateien und Ordner.</summary>
        public static List<RefInfo> FindRefs(List<ScanItem> files, bool online, Progress p, List<Rec> problems)
        {
            var res = new List<RefInfo>();
            var exists = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var docs = files.Where(f => IsRefCandidate(f.Path)).ToList();
            int i = 0;
            foreach (ScanItem f in files)
                if (RefOldExt.Contains(Path.GetExtension(f.Path)))
                    problems.Add(FileRec(C.Ref, P.RefOld, f, L.T("Altes Office-Format: Verknüpfungen und Hyperlinks darin werden nicht erkannt. Tipp: im neuen Format (.xlsx/.docx) speichern.")));
            foreach (ScanItem f in docs)
            {
                if (p.Cancel) break;
                if ((++i & 15) == 0) p.Text = L.F("Lese Verweise … {0} von {1}", i.ToString("N0"), docs.Count.ToString("N0"));
                if (f.Online && !online) { problems.Add(FileRec(C.Ref, P.RefLocked, f, L.T("Nur online vorhanden – Lesen hätte einen Download ausgelöst"))); continue; }
                List<RefInfo> refs;
                try { refs = RefsOf(f.Path); }
                catch (RefDocException ex) { problems.Add(FileRec(C.Ref, P.RefLocked, f, ex.Message)); continue; }
                catch (Exception ex) { problems.Add(FileRec(C.Ref, P.RefLocked, f, L.T("Nicht lesbar") + ": " + ex.Message)); continue; }
                foreach (RefInfo r in refs)
                {
                    bool e;
                    if (!exists.TryGetValue(r.Abs, out e)) exists[r.Abs] = e = Native.Exists(r.Abs);
                    r.Exists = e;
                    res.Add(r);
                }
            }
            return res;
        }

        public static List<Rec> RefRecs(List<RefInfo> refs, string root)
        {
            string prefix = root.TrimEnd('\\') + "\\";
            var res = new List<Rec>();
            foreach (RefInfo r in refs)
            {
                string prob = !r.Exists ? P.RefBroken : r.Abs.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? P.RefInside : P.RefOutside;
                var rec = new Rec { Cat = C.Ref, Problem = prob, Dir = Native.ParentOf(r.Doc) ?? "", Name = Native.NameOf(r.Doc) };
                rec.Detail = L.T(r.Kind) + ": " + r.Abs + (string.Equals(r.Raw, r.Abs, StringComparison.OrdinalIgnoreCase) ? "" : "  [" + r.Raw + "]");
                res.Add(rec);
            }
            return res;
        }

        /// <summary>Vorschläge für Verweise ins Leere: gibt es im Ordner genau eine Datei mit demselben Namen, wird sie als neues Ziel vorgeschlagen.</summary>
        public static List<RenameProposal> PlanRefFixes(List<RefInfo> refs, List<ScanItem> files)
        {
            var byName = files.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var res = new List<RenameProposal>();
            foreach (RefInfo r in refs.Where(x => !x.Exists))
            {
                List<ScanItem> c;
                if (!byName.TryGetValue(Native.NameOf(r.Abs), out c) || c.Count != 1) continue;
                res.Add(new RenameProposal { Dir = r.Doc, OldName = r.Abs, NewName = c[0].Path, Reason = L.T(r.Kind), Tag = r });
            }
            return res;
        }

        // ---------- Dokumente ändern ----------
        class RefChange { public RefInfo R; public string NewRaw; }

        /// <summary>Schreibt geänderte Verweise in ein Dokument. Das Original wird vorher in die Quarantäne gesichert (für „Rückgängig…“).</summary>
        static List<Rec> RewriteDoc(string doc, List<RefChange> changes, string qDir, Progress p)
        {
            var res = new List<Rec>();
            string dir = Native.ParentOf(doc) ?? "", name = Native.NameOf(doc);
            string detail = string.Join(" | ", changes.Select(c => L.T(c.R.Kind) + ": " + c.R.Raw + " → " + c.NewRaw).ToArray());
            Func<string, string, Rec> fail = (status, np) => Result(C.ResErr, "Verweis anpassen", dir, name, false, 0, detail, np ?? "", L.T("Fehler") + ": " + status);
            uint attr; long size, wt; int err;
            if (!Native.GetInfo(doc, out attr, out size, out wt, out err)) { res.Add(fail(Native.ErrText(err), null)); return res; }
            string ext = Path.GetExtension(doc);
            bool lnk = ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase);
            byte[] newBytes = null;
            try
            {
                if (RefOfficeExt.Contains(ext)) newBytes = PatchOffice(doc, changes);
                else if (ext.Equals(".url", StringComparison.OrdinalIgnoreCase))
                {
                    string text = ReadText(doc);
                    string old = UrlLine(text);
                    var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim().StartsWith("URL=", StringComparison.OrdinalIgnoreCase) ? "URL=" + changes[0].NewRaw : l);
                    newBytes = Encoding.Default.GetBytes(string.Join("\r\n", lines.ToArray()));
                    if (old == null) throw new InvalidDataException(L.T("Keine URL-Zeile gefunden"));
                }
            }
            catch (Exception ex) { res.Add(fail(ex.Message, null)); return res; }

            string dstDir = Native.Join(qDir, SourcePathAsFolders(dir));
            if (!Native.EnsureDir(dstDir, out err)) { res.Add(fail(L.T("Quarantäne-Ordner kann nicht angelegt werden") + " – " + Native.ErrText(err), null)); return res; }
            string backup = FreeTarget(dstDir, name), error;
            if (lnk)
            {
                // Verknüpfungen über Windows selbst ändern; vorher eine geprüfte Kopie sichern
                if (!CopyVerified(doc, backup, size, p, out error)) { res.Add(fail(error, null)); return res; }
                try
                {
                    Type t = Type.GetTypeFromProgID("WScript.Shell");
                    object shell = Activator.CreateInstance(t);
                    object sc = t.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { doc });
                    sc.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { changes[0].NewRaw });
                    sc.GetType().InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, sc, null);
                }
                catch (Exception ex)
                {
                    int e2; Native.DeleteFile(backup, out e2);
                    res.Add(fail((ex.InnerException ?? ex).Message, null)); return res;
                }
            }
            else
            {
                if (!MoveAny(doc, backup, false, p, out error)) { res.Add(fail(error, null)); return res; }
                try
                {
                    using (var fo = Native.OpenCreate(doc)) fo.Write(newBytes, 0, newBytes.Length);
                    Native.SetWriteTime(doc, wt);
                }
                catch (Exception ex)
                {
                    int e2; Native.DeleteFile(doc, out e2);
                    string back;
                    MoveAny(backup, doc, false, p, out back);
                    res.Add(fail(ex.Message + " – " + L.T("Original unverändert"), null)); return res;
                }
            }
            res.Add(Result(C.ResOk, "Verweis angepasst", dir, name, false, size, detail, backup, "OK"));
            return res;
        }

        /// <summary>Neue Fassung eines Office-Dokuments mit geänderten Verweisen (nur die betroffenen .rels-Teile werden neu geschrieben).</summary>
        static byte[] PatchOffice(string doc, List<RefChange> changes)
        {
            var ms = new MemoryStream();
            using (var fs = Native.OpenRead(doc)) fs.CopyTo(ms);
            using (var za = new ZipArchive(ms, ZipArchiveMode.Update, true))
            {
                foreach (var g in changes.GroupBy(c => c.R.Entry))
                {
                    ZipArchiveEntry e = za.GetEntry(g.Key);
                    if (e == null) throw new InvalidDataException(L.F("Teil {0} nicht gefunden", g.Key));
                    var xd = new XmlDocument();
                    xd.PreserveWhitespace = true;
                    using (Stream s = e.Open()) xd.Load(s);
                    foreach (RefChange c in g)
                    {
                        bool hit = false;
                        foreach (XmlElement rel in xd.GetElementsByTagName("Relationship", RelNs))
                            if (rel.GetAttribute("Id") == c.R.RelId && rel.GetAttribute("Target") == c.R.Raw) { rel.SetAttribute("Target", c.NewRaw); hit = true; }
                        if (!hit) throw new InvalidDataException(L.F("Verweis {0} nicht mehr vorhanden", c.R.Raw));
                    }
                    using (Stream s = e.Open())
                    {
                        s.SetLength(0);
                        var ws = new XmlWriterSettings { Encoding = new UTF8Encoding(false) };
                        using (XmlWriter w = XmlWriter.Create(s, ws)) xd.Save(w);
                    }
                }
            }
            return ms.ToArray();
        }

        static List<Rec> ApplyChanges(List<RefChange> changes, string qDir, Progress p)
        {
            var res = new List<Rec>();
            foreach (var g in changes.GroupBy(c => c.R.Doc, StringComparer.OrdinalIgnoreCase))
            {
                if (p.Cancel) break;
                p.Text = L.F("Passe Verweise an … {0}", Native.NameOf(g.Key));
                res.AddRange(RewriteDoc(g.Key, g.ToList(), qDir, p));
            }
            return res;
        }

        /// <summary>Führt bestätigte Vorschläge aus PlanRefFixes aus (NewName = neues Ziel als vollständiger Pfad).</summary>
        public static List<Rec> ExecRefFixes(List<RenameProposal> props, string qDir, Progress p)
        {
            var changes = new List<RefChange>();
            foreach (RenameProposal pr in props.Where(x => x.Checked))
            {
                var r = (RefInfo)pr.Tag;
                bool lnk = r.Doc.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
                string target = pr.NewName.Trim().Trim('"');
                changes.Add(new RefChange { R = r, NewRaw = lnk ? target : RefPath.Make(Native.ParentOf(r.Doc), r.Raw, target, true) });
            }
            return ApplyChanges(changes, qDir, p);
        }

        /// <summary>
        /// Nach dem Umbenennen: Verweise in Dokumenten des Ordners, die auf umbenannte Dateien oder Ordner zeigten, auf die neuen Namen umstellen.
        /// renames = Ergebniszeilen von ExecRenames. Liefert Ergebniszeilen „Verweis angepasst“.
        /// </summary>
        public static List<Rec> UpdateRefsAfterRename(Options o, List<Rec> renames, string qDir, Progress p)
        {
            var done = renames.Where(r => r.Cat == C.ResOk && r.Action == "Umbenannt" && r.NewPath.Length > 0).OrderBy(r => Depth(r.Dir)).ToList();
            if (done.Count == 0) return new List<Rec>();
            // Zuordnung alter → neuer Pfad, aufgebaut von oben nach unten, damit auch Pfade mit bereits neuen Ordnernamen passen
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Func<string, string> translate = null;
            translate = delegate (string path)
            {
                string vr = Native.VolumeRoot(path);
                if (path.Length <= vr.Length) return path;
                string cur = vr.TrimEnd('\\');
                foreach (string comp in path.Substring(vr.Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string cand = cur + "\\" + comp, m;
                    cur = map.TryGetValue(cand, out m) ? m : cand;
                }
                return cur;
            };
            foreach (Rec r in done)
            {
                string parent = translate(r.Dir.TrimEnd('\\'));
                map[Native.Join(parent, r.Name)] = Native.Join(parent, Native.NameOf(r.NewPath));
            }
            p.Text = L.T("Suche Verweise auf umbenannte Dateien …");
            var sc = new Scanner(o, p) { Collect = true };
            sc.Run();
            var changes = new List<RefChange>();
            foreach (ScanItem f in sc.AllFiles.Where(x => IsRefCandidate(x.Path) && !x.Online))
            {
                if (p.Cancel) break;
                List<RefInfo> refs;
                try { refs = RefsOf(f.Path); } catch (Exception) { continue; }
                foreach (RefInfo r in refs)
                {
                    if (Native.Exists(r.Abs)) continue;
                    string now = translate(r.Abs);
                    if (string.Equals(now, r.Abs, StringComparison.OrdinalIgnoreCase) || !Native.Exists(now)) continue;
                    string raw;
                    if (f.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) raw = now;
                    else
                    {
                        RefPath rp = RefPath.Parse(Native.ParentOf(f.Path), r.Raw, true);
                        raw = rp == null ? null : rp.Rewrite(translate);
                    }
                    if (raw != null) changes.Add(new RefChange { R = r, NewRaw = raw });
                }
            }
            return ApplyChanges(changes, qDir, p);
        }
    }
}
