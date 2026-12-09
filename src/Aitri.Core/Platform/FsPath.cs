using System;
using System.IO;

namespace Aitri
{
    /// <summary>
    /// Reine Zeichenkettenarbeit an Pfaden – die einzige Stelle im Programm, die Trennzeichen und Wurzeln kennt.
    /// Wurzeln: "C:\" (Laufwerk), "\\Server\Freigabe\" (UNC), "\" (ohne Laufwerk). Präfixe wie \\?\ sind Sache der Plattform.
    /// </summary>
    public static class FsPath
    {
        static readonly char Sep = Path.DirectorySeparatorChar;
        static readonly char Alt = Path.AltDirectorySeparatorChar;

        static bool IsSep(char c) => c == Sep || c == Alt;

        static string Norm(string p) => Alt == Sep ? p : p.Replace(Alt, Sep);

        /// <summary>Hängt einen Namen an einen Ordner; Ordner mit Trennzeichen am Ende (Wurzeln) werden richtig behandelt.</summary>
        public static string Combine(string dir, string name)
        {
            if (string.IsNullOrEmpty(dir)) return name;
            if (string.IsNullOrEmpty(name)) return dir;
            return IsSep(dir[^1]) ? dir + name : dir + Sep + name;
        }

        /// <summary>Wurzel des Pfads einschließlich Trennzeichen am Ende ("" bei relativen Pfaden).</summary>
        public static string Root(string path)
        {
            string p = Norm(path);
            if (p.Length >= 2 && p[0] == Sep && p[1] == Sep)
            {
                int i1 = p.IndexOf(Sep, 2);
                if (i1 < 0) return p;                       // nur "\\Server"
                int i2 = p.IndexOf(Sep, i1 + 1);
                return i2 < 0 ? (p[^1] == Sep ? p : p + Sep) : p.Substring(0, i2 + 1);
            }
            if (p.Length >= 2 && p[1] == ':') return p.Substring(0, 2) + Sep;
            if (p.Length >= 1 && p[0] == Sep) return Sep.ToString();
            return "";
        }

        /// <summary>Pfad mit einheitlichem Trennzeichen und ohne Trennzeichen am Ende (außer bei der Wurzel).</summary>
        static string Trim(string path, out string root)
        {
            string p = Norm(path);
            root = Root(p);
            string body = p.Length > root.Length ? p.Substring(root.Length).TrimEnd(Sep) : "";
            // Wurzel ohne Trennzeichen am Ende ("\\Server"): nichts anzuhängen
            return root + body;
        }

        /// <summary>Einheitliche Schreibweise für Vergleiche: ein Trennzeichen, keins am Ende (außer bei der Wurzel).</summary>
        public static string Normalize(string path) => Trim(path, out _);

        /// <summary>Übergeordneter Ordner; null bei einer Wurzel (und bei einem einfachen Namen).</summary>
        public static string? Parent(string path)
        {
            string p = Trim(path, out string root);
            if (p.Length <= root.Length) return null;
            int idx = p.LastIndexOf(Sep);
            if (idx < root.Length) return root.Length == 0 ? null : root;
            return p.Substring(0, idx);
        }

        /// <summary>Letzter Namensteil; bei einer Wurzel die Wurzel selbst.</summary>
        public static string Name(string path)
        {
            string p = Trim(path, out string root);
            if (p.Length <= root.Length) return root;
            return p.Substring(p.LastIndexOf(Sep) + 1);
        }

        /// <summary>Ist child gleich parent oder liegt darunter? Vergleich über cmp (siehe IFileSystem.NameComparer).</summary>
        public static bool IsSameOrInside(string parent, string child, StringComparer cmp)
        {
            string p = Trim(parent, out _), c = Trim(child, out _);
            if (cmp.Equals(p, c)) return true;
            if (p.Length == 0 || p[^1] != Sep) p += Sep;
            return c.Length >= p.Length && cmp.Equals(c.Substring(0, p.Length), p);
        }

        /// <summary>Zerlegt in Wurzel (falls vorhanden) und die Namen darunter, z. B. "C:\", "Daten", "Sich".</summary>
        public static string[] Segments(string path)
        {
            string p = Trim(path, out string root);
            var list = new System.Collections.Generic.List<string>();
            if (root.Length > 0) list.Add(root);
            if (p.Length > root.Length) list.AddRange(p.Substring(root.Length).Split(Sep, StringSplitOptions.RemoveEmptyEntries));
            return list.ToArray();
        }
    }
}
