using System;
using System.Collections.Generic;
using System.Linq;

namespace Aitri
{
    /// <summary>Relative Pfade des Vergleichs ("" = Hauptordner, Teile mit <see cref="FsPath.Separator"/>).</summary>
    internal static class RelPath
    {
        static readonly char Sep = FsPath.Separator;

        public static string Combine(string dir, string name) => dir.Length == 0 ? name : dir + Sep + name;

        /// <summary>Der Ordner darüber ("" für einen Eintrag im Hauptordner).</summary>
        public static string Parent(string rel)
        {
            int i = rel.LastIndexOf(Sep);
            return i < 0 ? "" : rel.Substring(0, i);
        }

        /// <summary>Liegt <paramref name="path"/> unter <paramref name="dir"/> (nicht gleich)? "" enthält alles außer sich selbst.</summary>
        public static bool IsInside(string path, string dir, StringComparison sc)
            => dir.Length == 0
                ? path.Length > 0
                : path.Length > dir.Length && path[dir.Length] == Sep && string.Compare(path, 0, dir, 0, dir.Length, sc) == 0;

        public static int Depth(string rel)
        {
            if (rel.Length == 0) return 0;
            int n = 1;
            foreach (char c in rel) if (c == Sep) n++;
            return n;
        }

        public static StringComparison Comparison(StringComparer c) => ReferenceEquals(c, StringComparer.Ordinal) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        /// <summary>Zählt eine Datei in jedem Ordner über ihr (ohne den Hauptordner).</summary>
        public static void CountInAncestors(Dictionary<string, int> counts, string fileRel)
        {
            for (string dir = Parent(fileRel); dir.Length > 0; dir = Parent(dir))
                counts[dir] = counts.TryGetValue(dir, out int n) ? n + 1 : 1;
        }

        /// <summary>Der nächste Ordner aus <paramref name="map"/>, in dem <paramref name="rel"/> liegt oder der er selbst ist (mit <paramref name="self"/>).</summary>
        public static T? Nearest<T>(Dictionary<string, T> map, string rel, bool self) where T : class
        {
            if (map.Count == 0) return null;
            for (string dir = self ? rel : Parent(rel); dir.Length > 0; dir = Parent(dir))
                if (map.TryGetValue(dir, out T? hit)) return hit;
            return null;
        }
    }

    /// <summary>Ein angenommener umbenannter bzw. verschobener Ordner: links <see cref="Left"/> (wie er dort heißt), rechts <see cref="Right"/>.</summary>
    internal sealed class FolderMove(string left, string right, FolderMove? parent)
    {
        public string Left { get; } = left;
        public string Right { get; } = right;
        /// <summary>Die umbenannte Ordnerzeile, in der diese als Kind steht (verschachtelt, von oben nach unten).</summary>
        public FolderMove? Parent { get; } = parent;
        /// <summary>Nach dem Umschreiben über den Pfad neu gepaart, nicht dieselbe verschobene Datei: der Aufrufer stuft sie ein.</summary>
        public List<(CompareFile L, CompareFile R)> Repaired { get; } = [];
    }

    /// <summary>
    /// Umbenannte bzw. verschobene Ordner (Konzept 5.5, nach den Dateien, nur mit „Verschobene erkennen“):
    /// <code>
    /// Kandidaten: je Paar verschobener Dateien l = A/S, r = B/S (S gemeinsamer Rest, mindestens der Dateiname) → (A, B) für jede Ebene, A ≠ B
    /// gilt, wenn treffer ≥ 2 und treffer ≥ 0,9 × max(nL, nR)   (nL, nR: alle Dateien unter A links bzw. B rechts – F30)
    /// Reihenfolge: Tiefe von A aufsteigend, treffer absteigend, Ordinal; ein Ordner je Seite höchstens einmal
    /// Annehmen: die noch ungepaarten Dateien unter A (links) werden auf B umgeschrieben und über den Pfad neu gepaart (F29: über den Pfad
    ///           gepaarte Zeilen sind endgültig und bleiben, wie sie sind); danach die Kandidaten erneut (verschachtelte Fälle)
    /// </code>
    /// </summary>
    internal static class FolderMoveDetector
    {
        sealed class KeyComparer(StringComparer c) : IEqualityComparer<(string A, string B)>
        {
            public bool Equals((string A, string B) x, (string A, string B) y) => c.Equals(x.A, y.A) && c.Equals(x.B, y.B);
            public int GetHashCode((string A, string B) k) => HashCode.Combine(c.GetHashCode(k.A), c.GetHashCode(k.B));
        }

        /// <param name="left">Die einseitigen Dateien links (lesbar), samt verschobenen.</param>
        /// <param name="right">Die einseitigen Dateien rechts (lesbar), samt verschobenen.</param>
        /// <param name="fixedLeft">Alle übrigen bekannten Dateien links (über den Pfad gepaart, unlesbar) – sie zählen in nL, werden nie umgeschrieben.</param>
        /// <param name="allRight">Alle bekannten Dateien rechts (für nR).</param>
        /// <param name="rightDirs">Alle bekannten Ordner rechts: ein Ordner, den es rechts unter demselben Pfad gibt, gilt nie als umbenannt.</param>
        public static List<FolderMove> Run(IReadOnlyList<CompareFile> left, IReadOnlyList<CompareFile> right, IEnumerable<string> fixedLeft,
            IEnumerable<string> allRight, IReadOnlySet<string> rightDirs, StringComparer cmp)
        {
            StringComparison sc = RelPath.Comparison(cmp);
            var fixedCount = new Dictionary<string, int>(cmp);
            foreach (string f in fixedLeft) RelPath.CountInAncestors(fixedCount, f);
            var rightCount = new Dictionary<string, int>(cmp);
            foreach (string f in allRight) RelPath.CountInAncestors(rightCount, f);

            var usedLeft = new HashSet<string>(cmp);
            var usedRight = new HashSet<string>(cmp);
            var moves = new List<FolderMove>();
            while (true)
            {
                var pendingCount = new Dictionary<string, int>(cmp);
                var candidates = new Dictionary<(string A, string B), int>(new KeyComparer(cmp));
                foreach (CompareFile l in left)
                {
                    if (l.Settled) continue;
                    RelPath.CountInAncestors(pendingCount, l.Virtual);
                    if (l.Partner is not { Settled: false } r) continue;
                    string[] ls = l.Virtual.Split(FsPath.Separator), rs = r.Rel.Split(FsPath.Separator);
                    for (int k = 1; k < ls.Length && k < rs.Length && cmp.Equals(ls[^k], rs[^k]); k++)
                    {
                        string a = string.Join(FsPath.Separator, ls, 0, ls.Length - k), b = string.Join(FsPath.Separator, rs, 0, rs.Length - k);
                        if (cmp.Equals(a, b)) continue;
                        candidates[(a, b)] = candidates.TryGetValue((a, b), out int n) ? n + 1 : 1;
                    }
                }

                var valid = new List<(string A, string B, int Hits, int Depth)>();
                foreach (var ((a, b), hits) in candidates)
                {
                    // besteht A rechts weiter, ist A nicht „umbenannt in B“ (Fix-Runde 1): dann bleiben es einzelne Verschobene
                    if (hits < 2 || usedLeft.Contains(a) || usedRight.Contains(b) || rightDirs.Contains(a)) continue;
                    int nL = Get(fixedCount, a) + Get(pendingCount, a), nR = Get(rightCount, b);
                    if (10L * hits < 9L * Math.Max(nL, nR)) continue;   // treffer ≥ 0,9 × max(nL, nR), ganzzahlig
                    valid.Add((a, b, hits, RelPath.Depth(a)));
                }
                if (valid.Count == 0) return moves;
                valid.Sort((x, y) =>
                {
                    int c = x.Depth.CompareTo(y.Depth);
                    if (c == 0) c = y.Hits.CompareTo(x.Hits);
                    if (c == 0) c = string.CompareOrdinal(x.A, y.A);
                    if (c == 0) c = string.CompareOrdinal(x.B, y.B);
                    return c;
                });
                // Je Runde der beste Kandidat und alle weiteren, die von den schon angenommenen nicht berührt werden (kein Pfad gleich, darüber
                // oder darunter): deren Zahlen ändert das Annehmen nicht – dasselbe Ergebnis wie einer je Runde, ohne bei vielen umbenannten
                // Ordnern jedes Mal alles neu zu zählen. Berührte werden in der nächsten Runde mit den umgeschriebenen Pfaden neu geprüft.
                var taken = new List<string>();
                var round = new List<(string A, string B)>();
                foreach (var (a, b, _, _) in valid)
                {
                    if (usedLeft.Contains(a) || usedRight.Contains(b) || Touches(a, taken, sc) || Touches(b, taken, sc)) continue;
                    round.Add((a, b));
                    usedLeft.Add(a);
                    usedRight.Add(b);
                    taken.Add(a);
                    taken.Add(b);
                }
                Accept(round, left, right, moves, cmp);
            }
        }

        /// <summary>Ist <paramref name="path"/> gleich einem der Pfade, liegt darüber oder darunter?</summary>
        static bool Touches(string path, List<string> taken, StringComparison sc)
        {
            foreach (string t in taken)
                if (string.Equals(path, t, sc) || RelPath.IsInside(path, t, sc) || RelPath.IsInside(t, path, sc)) return true;
            return false;
        }

        static int Get(Dictionary<string, int> d, string key) => d.TryGetValue(key, out int n) ? n : 0;

        /// <summary>
        /// Nimmt die Ordner einer Runde an (sie berühren sich nicht): schreibt die ungepaarten Dateien unter A auf B um und paart sie über den
        /// Pfad neu – je ein Durchgang über alle Dateien für die ganze Runde.
        /// </summary>
        static void Accept(List<(string A, string B)> round, IReadOnlyList<CompareFile> left, IReadOnlyList<CompareFile> right, List<FolderMove> moves,
            StringComparer cmp)
        {
            var byA = new Dictionary<string, string>(cmp);
            foreach (var (a, b) in round) byA[a] = b;
            // der Ordner, wie er links wirklich heißt: aus einer Datei darunter (der Rest unter dem Ordner bleibt beim Umschreiben gleich)
            var original = new Dictionary<string, string>(cmp);
            foreach (CompareFile l in left)
            {
                if (l.Settled) continue;
                string? a = NearestKey(byA, l.Virtual);
                if (a == null) continue;
                if (!original.ContainsKey(a))
                {
                    int below = RelPath.Depth(l.Virtual) - RelPath.Depth(a);
                    string[] orig = l.Rel.Split(FsPath.Separator);
                    original[a] = string.Join(FsPath.Separator, orig, 0, orig.Length - below);
                }
                l.Virtual = byA[a] + l.Virtual.Substring(a.Length);
            }

            var byRight = new Dictionary<string, FolderMove>(cmp);
            foreach (FolderMove m in moves) byRight.TryAdd(m.Right, m);
            var added = new Dictionary<string, FolderMove>(cmp);
            foreach (var (a, b) in round)
            {
                var move = new FolderMove(original[a], b, RelPath.Nearest(byRight, b, self: false));
                moves.Add(move);
                added[b] = move;
            }

            var byPath = new Dictionary<string, CompareFile>(cmp);
            foreach (CompareFile r in right)
                if (!r.Settled && NearestKey(added, r.Rel) != null) byPath.TryAdd(r.Rel, r);
            foreach (CompareFile l in left)
            {
                if (l.Settled || !byPath.Remove(l.Virtual, out CompareFile? r)) continue;
                l.Settled = r.Settled = true;
                if (ReferenceEquals(l.Partner, r)) continue;   // dieselbe verschobene Datei: gleich, nicht mehr gezeigt
                // über den Pfad gepaart: frühere Partner anderswo werden wieder einseitig
                if (l.Partner != null) l.Partner.Partner = null;
                if (r.Partner != null) r.Partner.Partner = null;
                l.Partner = r.Partner = null;
                added[NearestKey(added, r.Rel)!].Repaired.Add((l, r));
            }
        }

        /// <summary>Der nächste Ordner aus <paramref name="map"/> über <paramref name="rel"/> (nicht er selbst).</summary>
        static string? NearestKey<T>(Dictionary<string, T> map, string rel)
        {
            for (string dir = RelPath.Parent(rel); dir.Length > 0; dir = RelPath.Parent(dir))
                if (map.ContainsKey(dir)) return dir;
            return null;
        }
    }
}
