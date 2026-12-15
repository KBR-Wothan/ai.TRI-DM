using System;
using System.IO;

namespace Aitri
{
    /// <summary>
    /// Reine Zeichenkettenarbeit an Pfaden – die einzige Stelle im Programm, die Trennzeichen und Wurzeln kennt.
    /// Wurzeln: "C:\" (Laufwerk), "\\Server\Freigabe\" (UNC), "\" (ohne Laufwerk) und "C:" (Laufwerk ohne Trennzeichen: "C:Daten" ist
    /// relativ zum aktuellen Ordner des Laufwerks – die Wurzel ist dann nur "C:", es geht nie ein Zeichen verloren). Eingaben des Nutzers
    /// macht <see cref="AnchorDrive"/> zu "C:\Daten". Präfixe wie \\?\ sind Sache der Plattform.
    /// </summary>
    public static class FsPath
    {
        static readonly char Sep = Path.DirectorySeparatorChar;
        static readonly char Alt = Path.AltDirectorySeparatorChar;

        static bool IsSep(char c) => c == Sep || c == Alt;

        /// <summary>
        /// Das Trennzeichen, mit dem <see cref="Normalize"/> und <see cref="Combine"/> Pfade schreiben – für Abfragen, die einen Teilbaum über
        /// den Anfang des Pfads eingrenzen (Suchindex).
        /// </summary>
        public static char Separator => Sep;

        static string Norm(string p) => Alt == Sep ? p : p.Replace(Alt, Sep);

        /// <summary>
        /// Hängt einen Namen an einen Ordner; Ordner mit Trennzeichen am Ende (Wurzeln) werden richtig behandelt, ebenso ein Laufwerk ohne
        /// Trennzeichen ("C:" + "x" = "C:x", Gegenstück zu <see cref="Parent"/>).
        /// </summary>
        public static string Combine(string dir, string name)
        {
            if (string.IsNullOrEmpty(dir)) return name;
            if (string.IsNullOrEmpty(name)) return dir;
            return IsSep(dir[^1]) || (dir.Length == 2 && dir[1] == ':') ? dir + name : dir + Sep + name;
        }

        /// <summary>
        /// Wurzel des Pfads ("" bei relativen Pfaden), mit Trennzeichen am Ende, wenn der Pfad dort eins hat (bei "\\Server\Freigabe"
        /// ergänzt). Sie umfasst nie mehr Zeichen des Pfads, als sie erkannt hat: "D:backup" → "D:", "D:" → "D:".
        /// </summary>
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
            if (p.Length >= 2 && p[1] == ':') return p.Length >= 3 && p[2] == Sep ? p.Substring(0, 3) : p.Substring(0, 2);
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

        /// <summary>
        /// Nur das Trennzeichen vereinheitlicht (das andere der Plattform wird zu <see cref="Separator"/>), sonst Zeichen für Zeichen gleich –
        /// nichts gekürzt, leere Teile bleiben. Für Pfade, die geprüft und danach genau so geöffnet werden (in \\?\-Pfaden nähme Windows „/“
        /// sonst als Teil eines Namens).
        /// </summary>
        public static string UnifySeparators(string path) => Norm(path);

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
            return p.Substring(Math.Max(p.LastIndexOf(Sep) + 1, root.Length));
        }

        /// <summary>Ist child gleich parent oder liegt darunter? Vergleich über cmp (siehe IFileSystem.NameComparer).</summary>
        public static bool IsSameOrInside(string parent, string child, StringComparer cmp)
        {
            string p = Trim(parent, out _), c = Trim(child, out _);
            if (cmp.Equals(p, c)) return true;
            if (p.Length == 0 || p[^1] != Sep) p += Sep;
            return c.Length >= p.Length && cmp.Equals(c.Substring(0, p.Length), p);
        }

        /// <summary>
        /// <paramref name="path"/> relativ zu <paramref name="parent"/>: "" bei gleichem Pfad, sonst der Rest darunter (z. B. "B\C"); null,
        /// wenn der Pfad nicht darunter liegt. Vergleich über cmp.
        /// </summary>
        public static string? RelativeTo(string parent, string path, StringComparer cmp)
        {
            string p = Trim(parent, out _), c = Trim(path, out _);
            if (cmp.Equals(p, c)) return "";
            if (p.Length == 0 || p[^1] != Sep) p += Sep;
            return c.Length > p.Length && cmp.Equals(c.Substring(0, p.Length), p) ? c.Substring(p.Length) : null;
        }

        /// <summary>
        /// Der Name des obersten Eintrags direkt in <paramref name="parent"/>, unter dem <paramref name="path"/> liegt (bei "A\B\C\x.txt"
        /// unter "A": "B"); null, wenn der Pfad nicht darunter liegt oder gleich ist.
        /// </summary>
        public static string? TopBelow(string parent, string path, StringComparer cmp)
        {
            string? rel = RelativeTo(parent, path, cmp);
            if (string.IsNullOrEmpty(rel)) return null;
            int i = rel.IndexOf(Sep);
            return i < 0 ? rel : rel.Substring(0, i);
        }

        /// <summary>Ist das Zeichen ein Trennzeichen (auch das andere der Plattform)?</summary>
        public static bool IsSeparator(char c) => IsSep(c);

        /// <summary>Laufwerk ohne Trennzeichen danach: "D:" oder "D:backup" (relativ zum aktuellen Ordner des Laufwerks).</summary>
        public static bool IsDriveRelative(string path)
            => path.Length >= 2 && path[1] == ':' && (path.Length == 2 || !IsSep(path[2]));

        /// <summary>Vollständiger Pfad: Laufwerk mit Trennzeichen ("D:\…") oder UNC ("\\Server…"); nicht "D:backup", "\foo" oder "foo".</summary>
        public static bool IsFullyQualified(string path)
        {
            string p = Norm(path);
            if (p.Length >= 2 && p[0] == Sep && p[1] == Sep) return p.Length > 2;
            return p.Length >= 3 && p[1] == ':' && p[2] == Sep;
        }

        /// <summary>
        /// Für eingetippte Pfade: "D:backup" meint "D:\backup", "D:" meint "D:\" (einen aktuellen Ordner je Laufwerk kennt das Programm
        /// nicht). Alles andere bleibt, wie es ist.
        /// </summary>
        public static string AnchorDrive(string path)
            => IsDriveRelative(path) ? path.Substring(0, 2) + Sep + path.Substring(2) : path;

        /// <summary>
        /// Zerlegt einen Pfad an jedem Trennzeichen (beide der Plattform), ohne etwas zu kürzen: leere Teile bleiben ("A\\B" → "A", "", "B";
        /// "A\" → "A", ""). Für die Prüfung relativer Pfade, die genau so gemeint sein müssen, wie sie dastehen.
        /// </summary>
        public static string[] Split(string path) => Norm(path).Split(Sep);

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
