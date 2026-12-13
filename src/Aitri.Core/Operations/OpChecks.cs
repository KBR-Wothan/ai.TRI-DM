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
                if (CheckSource(s, targetDir, cmp, move) is { } why) return why;
            return null;
        }

        /// <summary>
        /// Prüfung eines ganzen Auftrags, auch mit Unterordnern am Ziel (<see cref="CopyRequest.TargetSubdirs"/>, aus einem Listen-Tab): zu
        /// jeder Quelle genau einer; jeder relativ, ohne leere Teile, „.“ und „..“ – er bleibt so immer unter dem Zielordner – und aus gültigen
        /// Namen (<see cref="IFileSystem.ValidateName"/>). Sonst bricht der Auftrag ab. Danach jede Quelle gegen ihr eigenes Ziel
        /// (<see cref="CopyRequest.TargetFor"/>) wie in <see cref="Validate(IReadOnlyList{string}, string, StringComparer, bool)"/>. Liest nichts
        /// vom Datenträger (nur Namensprüfung und Vergleich des Dateisystems) – darf auf dem UI-Thread laufen.
        /// </summary>
        public static string? Validate(CopyRequest r, IFileSystem fs)
        {
            if (r.TargetSubdirs is { } subdirs)
            {
                if (subdirs.Count != r.Sources.Count) return L.T("Zu jeder Quelle gehört genau ein Unterordner am Ziel.");
                foreach (string sub in subdirs)
                    if (CheckSubdir(sub, fs) is { } why) return why;
            }
            if (!IsFull(r.TargetDir)) return L.T("Quelle und Ziel müssen vollständige Pfade sein.");
            for (int i = 0; i < r.Sources.Count; i++)
                if (CheckSource(r.Sources[i], r.TargetFor(i), fs.NameComparer, r.Move) is { } why) return why;
            return null;
        }

        /// <summary>
        /// Die Nummern der Quellen, die schon in ihrem Zielordner liegen: ihr Ordner ist ihr Ziel (<see cref="CopyRequest.TargetFor"/>),
        /// verglichen nach <paramref name="cmp"/>. Aus einem Listen-Tab haben sie nichts zu tun (Konzept 9, S4-R14): Verschieben ließe sie
        /// liegen, Kopieren legte nur ein „Name (2)“ an. Passt die Zahl der Unterordner nicht, keine (das meldet <see cref="Validate(CopyRequest, IFileSystem)"/>).
        /// </summary>
        public static IReadOnlyList<int> AlreadyInTarget(CopyRequest r, StringComparer cmp)
        {
            var list = new List<int>();
            if (r.TargetSubdirs != null && r.TargetSubdirs.Count != r.Sources.Count) return list;
            for (int i = 0; i < r.Sources.Count; i++)
                if (FsPath.Parent(r.Sources[i]) is { } dir && cmp.Equals(FsPath.Normalize(dir), FsPath.Normalize(r.TargetFor(i)))) list.Add(i);
            return list;
        }

        /// <summary>Eine Quelle gegen ihren Zielordner: vollständiger Pfad, kein Laufwerk, nicht in sich selbst, beim Verschieben nicht derselbe Ordner.</summary>
        static string? CheckSource(string s, string targetDir, StringComparer cmp, bool move)
        {
            if (!IsFull(s)) return L.T("Quelle und Ziel müssen vollständige Pfade sein.");
            string? parent = FsPath.Parent(s);
            if (parent == null)
                return move ? L.T("Ein Laufwerk kann nicht als Ganzes verschoben werden.") : L.T("Ein Laufwerk kann nicht als Ganzes kopiert werden.");
            if (FsPath.IsSameOrInside(s, targetDir, cmp))
                return move ? L.T("Ein Ordner kann nicht in sich selbst verschoben werden.") : L.T("Ein Ordner kann nicht in sich selbst kopiert werden.");
            if (move && cmp.Equals(FsPath.Normalize(parent), FsPath.Normalize(targetDir))) return L.T("Quelle und Ziel sind derselbe Ordner.");
            return null;
        }

        /// <summary>Ein Unterordner am Ziel: "" (direkt im Ziel) oder Ordnernamen, getrennt durch Trennzeichen – keine Wurzel, keine leeren Teile, „.“, „..“.</summary>
        static string? CheckSubdir(string sub, IFileSystem fs)
        {
            if (sub.Length == 0) return null;
            string notAllowed = L.F("Der Unterordner „{0}“ ist als Ziel nicht zulässig (nur Ordnernamen unter dem Zielordner).", sub);
            if (FsPath.Root(sub).Length > 0) return notAllowed;
            foreach (string part in FsPath.Split(sub))
            {
                if (part is "" or "." or "..") return notAllowed;
                if (fs.ValidateName(part) is { } why) return L.F("Der Unterordner „{0}“ ist ungültig: {1}", sub, why);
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
