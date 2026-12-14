using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Aitri.Resilienz
{
    /// <summary>Ausschlussregeln einer Sicherung (Muster, Datenmüll, Quarantäne-Ordner)
    /// und deren Umsetzung in rclone-Filterzeilen.</summary>
    public sealed class ExcludeRules
    {
        sealed class Pat
        {
            public string Text;          // wie angegeben, ohne führenden/abschließenden '/'
            public bool FolderOnly;      // endete auf '/'
            public bool Rooted;          // enthält '/' (relativ zur Quellwurzel)
            public Regex[] Segs;         // je Pfadsegment ein Glob
        }

        readonly List<Pat> pats = new List<Pat>();
        readonly bool junk;
        readonly string quarantine;      // normalisiert, ohne Schlusstrenner; null = keine Regel

        public ExcludeRules(IEnumerable<string> patterns, bool junk, string quarantineDir)
        {
            this.junk = junk;
            quarantine = Norm(quarantineDir);
            if (patterns == null) return;
            foreach (var raw in patterns)
            {
                if (raw == null) continue;
                var s = raw.Trim().Replace('\\', '/');
                if (s.Length == 0) continue;
                bool folder = s.EndsWith("/");
                s = Regex.Replace(s.Trim('/'), "[*]+", "*");   // '**' wie '*' behandeln
                if (s.Length == 0) continue;
                var parts = s.Split('/');
                var p = new Pat { Text = s, FolderOnly = folder, Rooted = parts.Length > 1, Segs = new Regex[parts.Length] };
                for (int i = 0; i < parts.Length; i++) p.Segs[i] = Glob(parts[i]);
                pats.Add(p);
            }
        }

        static string Norm(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try { return Path.GetFullPath(path).TrimEnd('\\', '/'); }
            catch { return null; }
        }

        static Regex Glob(string g)
        {
            var sb = new StringBuilder("^");
            foreach (char c in g)
            {
                if (c == '*') sb.Append(".*");
                else if (c == '?') sb.Append('.');
                else sb.Append(Regex.Escape(c.ToString()));
            }
            sb.Append('$');
            return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
        }

        /// <summary>true = Eintrag wird nicht gesichert.</summary>
        public bool Matches(string rel, bool isDir, string fullPath)
        {
            if (quarantine != null && !string.IsNullOrEmpty(fullPath))
            {
                var f = Norm(fullPath);
                if (f != null && (f.Equals(quarantine, StringComparison.OrdinalIgnoreCase)
                    || f.StartsWith(quarantine + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
            if (string.IsNullOrEmpty(rel)) return false;
            var segs = rel.Trim('/').Split('/');
            int last = segs.Length - 1;

            if (junk && Rules.JunkReason(segs[last], isDir) != null) return true;

            foreach (var p in pats)
            {
                if (!p.Rooted)
                {
                    for (int i = 0; i <= last; i++)
                    {
                        if (!p.Segs[0].IsMatch(segs[i])) continue;
                        if (i < last) return true;                      // Vorfahr-Ordner getroffen
                        if (!p.FolderOnly || isDir) return true;
                    }
                }
                else
                {
                    int n = p.Segs.Length;
                    if (segs.Length < n) continue;
                    bool all = true;
                    for (int i = 0; i < n && all; i++) all = p.Segs[i].IsMatch(segs[i]);
                    if (!all) continue;
                    if (segs.Length > n) return true;
                    if (!p.FolderOnly || isDir) return true;
                }
            }
            return false;
        }

        /// <summary>rclone-Filterzeilen: Muster, danach exakte Pfade (Ordner mit '/' am Ende);
        /// alles andere ist eingeschlossen.</summary>
        public List<string> ToRcloneFilter(IEnumerable<string> exactRelPaths)
        {
            var l = new List<string>();
            foreach (var p in pats)
            {
                // [ ] { } und Backslash sind im Muster wörtlich gemeint; * und ? bleiben Platzhalter
                var sb = new StringBuilder();
                foreach (char c in p.Text)
                {
                    if ("\\[]{}".IndexOf(c) >= 0) sb.Append('\\');
                    sb.Append(c);
                }
                string line = "- " + (p.Rooted ? "/" : "") + sb;
                if (p.FolderOnly) l.Add(line + "/**");
                else { l.Add(line); l.Add(line + "/**"); }   // auch alles unterhalb eines getroffenen Ordners
            }
            if (exactRelPaths != null)
                foreach (var r in exactRelPaths)
                {
                    // Ordner (mit '/' am Ende): der Ordner samt allem darunter
                    if (r.EndsWith("/")) { l.Add("- /" + Escape(r) + "**"); continue; }
                    // rclone entfernt Leerraum am Zeilenende; als Zeichenklasse bleibt er Teil des Namens
                    int end = r.Length;
                    while (end > 0 && char.IsWhiteSpace(r[end - 1])) end--;
                    var sb = new StringBuilder("- /").Append(Escape(r.Substring(0, end)));
                    for (int i = end; i < r.Length; i++) sb.Append('[').Append(r[i]).Append(']');
                    l.Add(sb.ToString());
                }
            return l;
        }

        /// <summary>Setzt '\' vor \ [ ] { } * ? (rclone-Glob-Sonderzeichen).</summary>
        public static string Escape(string rel)
        {
            var sb = new StringBuilder();
            foreach (char c in rel)
            {
                if ("\\[]{}*?".IndexOf(c) >= 0) sb.Append('\\');
                sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
