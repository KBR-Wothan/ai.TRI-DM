using System;
using System.Collections.Generic;

namespace Aitri
{
    /// <summary>Prüfungen vor einem Kopier-/Verschiebeauftrag und Hilfen für Konflikte. Reine Zeichenkettenarbeit bis auf <see cref="FreeName"/>.</summary>
    public static class OpChecks
    {
        /// <summary>
        /// Null, wenn der Auftrag starten darf; sonst die übersetzte Meldung, warum nicht: Ziel ist eine der Quellen oder liegt
        /// in einer, ein Pfad ist nicht vollständig (relativ oder leer), oder eine Quelle ist eine Laufwerkswurzel.
        /// <paramref name="move"/>: Meldungen für Verschieben; zusätzlich darf das Ziel nicht der Ordner der Quelle sein (Verschieben an
        /// denselben Ort ist sinnlos – Kopieren dorthin legt dagegen „Name (2)“ an und bleibt erlaubt).
        /// </summary>
        public static string? Validate(IReadOnlyList<string> sources, string targetDir, StringComparer cmp, bool move = false)
        {
            if (!IsFull(targetDir)) return L.T("Quelle und Ziel müssen vollständige Pfade sein.");
            foreach (string s in sources)
            {
                if (!IsFull(s)) return L.T("Quelle und Ziel müssen vollständige Pfade sein.");
                string? parent = FsPath.Parent(s);
                if (parent == null)
                    return move ? L.T("Ein Laufwerk kann nicht als Ganzes verschoben werden.") : L.T("Ein Laufwerk kann nicht als Ganzes kopiert werden.");
                if (FsPath.IsSameOrInside(s, targetDir, cmp))
                    return move ? L.T("Ein Ordner kann nicht in sich selbst verschoben werden.") : L.T("Ein Ordner kann nicht in sich selbst kopiert werden.");
                if (move && cmp.Equals(FsPath.Normalize(parent), FsPath.Normalize(targetDir))) return L.T("Quelle und Ziel sind derselbe Ordner.");
            }
            return null;
        }

        /// <summary>Vollständiger Pfad (Laufwerk mit Trennzeichen oder UNC), nicht leer; "C:foo", "C:" und "\foo" sind es nicht.</summary>
        internal static bool IsFull(string path) => !string.IsNullOrWhiteSpace(path) && FsPath.IsFullyQualified(path);

        /// <summary>
        /// Erster freier Name „Name (2).ext“, „Name (3).ext“ … in <paramref name="dir"/>. Bei Ordnern und Namen ohne Erweiterung
        /// (auch „.gitignore“) kommt die Nummer ans Ende. Fehler beim Nachsehen werden als <see cref="FsException"/> weitergegeben.
        /// </summary>
        public static string FreeName(IFileSystem fs, string dir, string name, bool isDir)
        {
            string stem = name, ext = "";
            int dot = isDir ? -1 : name.LastIndexOf('.');
            if (dot > 0)
            {
                stem = name.Substring(0, dot);
                ext = name.Substring(dot);
            }
            for (int i = 2; i < 100_000; i++)
            {
                string candidate = stem + " (" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")" + ext;
                if (fs.Stat(FsPath.Combine(dir, candidate)) == null) return candidate;
            }
            throw new FsException(FsError.AlreadyExists, FsPath.Combine(dir, name), L.T("Am Ziel existiert bereits ein Element mit diesem Namen"));
        }
    }
}
