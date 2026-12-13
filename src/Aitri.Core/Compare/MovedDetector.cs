using System;
using System.Collections.Generic;
using System.Linq;

namespace Aitri
{
    /// <summary>
    /// Eine Datei, die nach der Paarung über den Pfad nur auf einer Seite liegt – Kandidat für „verschoben“. <see cref="Virtual"/>: der Pfad
    /// nach den angenommenen Ordner-Umbenennungen (nur links, sonst gleich <see cref="Rel"/>). <see cref="Settled"/>: nach einer
    /// Ordner-Umbenennung über den Pfad neu gepaart (gleich → nicht mehr gezeigt, sonst Kind der Ordnerzeile).
    /// </summary>
    internal sealed class CompareFile(string rel, FileEntry entry, bool isLeft)
    {
        public string Rel { get; } = rel;
        public FileEntry Entry { get; } = entry;
        public bool IsLeft { get; } = isLeft;
        public string Virtual { get; set; } = rel;
        /// <summary>SHA-256 (hex), wenn gelesen.</summary>
        public string? Hash { get; set; }
        /// <summary>Hinweis, wenn die Datei sich nicht lesen ließ (Seite und Grund) – dann wird sie nicht gepaart.</summary>
        public string? Unreadable { get; set; }
        /// <summary>Die verschobene Gegenstück-Datei der anderen Seite (gleicher Inhalt).</summary>
        public CompareFile? Partner { get; set; }
        /// <summary>Überzählige Datei gleichen Inhalts: der gepaarte Zwilling derselben Seite.</summary>
        public CompareFile? DuplicateOf { get; set; }
        public bool Settled { get; set; }
    }

    /// <summary>
    /// Verschobene und umbenannte Dateien (Konzept 5.5): unter den Einseitigen Gruppen gleicher Größe &gt; 0 mit Kandidaten auf beiden Seiten
    /// (nur diese werden gelesen), dann je SHA-256 gierig gepaart nach
    /// <c>score(l, r) = (Name gleich ohne Groß/Klein ? 1 : 0) + NameSimilarity.Score(l, r)</c>, höchstes zuerst, bei Gleichstand nach der
    /// Ordinal-Reihenfolge der Pfade; jede Datei höchstens einmal. Überzählige bleiben einseitig mit Verweis auf ihren gepaarten Zwilling.
    /// </summary>
    internal static class MovedDetector
    {
        /// <summary>Die Dateien, die gelesen werden müssen: Größe &gt; 0 und dieselbe Größe gibt es auch auf der anderen Seite.</summary>
        public static List<CompareFile> ToHash(IReadOnlyList<CompareFile> left, IReadOnlyList<CompareFile> right)
        {
            var leftSizes = new HashSet<long>();
            var rightSizes = new HashSet<long>();
            foreach (CompareFile f in left) if (f.Entry.Size > 0) leftSizes.Add(f.Entry.Size);
            foreach (CompareFile f in right) if (f.Entry.Size > 0) rightSizes.Add(f.Entry.Size);
            var result = new List<CompareFile>();
            foreach (CompareFile f in left) if (f.Entry.Size > 0 && rightSizes.Contains(f.Entry.Size)) result.Add(f);
            foreach (CompareFile f in right) if (f.Entry.Size > 0 && leftSizes.Contains(f.Entry.Size)) result.Add(f);
            return result;
        }

        /// <summary>Paart Dateien gleicher Größe und gleicher Prüfsumme (ohne Prüfsumme oder unlesbar: nie) und setzt die Duplikat-Verweise.</summary>
        public static void Pair(IReadOnlyList<CompareFile> left, IReadOnlyList<CompareFile> right)
        {
            var groups = new Dictionary<(long, string), (List<CompareFile> L, List<CompareFile> R)>();
            foreach (CompareFile f in left.Concat(right))
            {
                if (f.Hash == null || f.Unreadable != null || f.Entry.Size <= 0) continue;
                var key = (f.Entry.Size, f.Hash);
                if (!groups.TryGetValue(key, out var g)) groups[key] = g = ([], []);
                (f.IsLeft ? g.L : g.R).Add(f);
            }
            foreach (var (l, r) in groups.Values)
            {
                if (l.Count == 0 || r.Count == 0) continue;
                // Stufe 1: gleicher Name. Solche Paare haben score ≥ 1,7, alle anderen ≤ 1 – die Regel nimmt sie also zuerst, und je Name
                // getrennt (die Namensgruppen teilen keine Datei): dasselbe Ergebnis wie eine gemeinsame Liste.
                var leftByName = new Dictionary<string, List<CompareFile>>(StringComparer.OrdinalIgnoreCase);
                var rightByName = new Dictionary<string, List<CompareFile>>(StringComparer.OrdinalIgnoreCase);
                foreach (CompareFile a in l) Bucket(leftByName, a);
                foreach (CompareFile b in r) Bucket(rightByName, b);
                foreach (var (name, ls) in leftByName)
                    if (rightByName.TryGetValue(name, out List<CompareFile>? rs)) Greedy(ls, rs, sameName: 1);
                // Stufe 2: die übrigen nach der Namensähnlichkeit
                Greedy(l.Where(f => f.Partner == null).ToList(), r.Where(f => f.Partner == null).ToList(), sameName: 0);
                MarkDuplicates(l);
                MarkDuplicates(r);
            }
        }

        static void Bucket(Dictionary<string, List<CompareFile>> map, CompareFile f)
        {
            if (!map.TryGetValue(f.Entry.Name, out List<CompareFile>? list)) map[f.Entry.Name] = list = [];
            list.Add(f);
        }

        /// <summary>Bis zu so vielen Paaren je Gruppe wird jede Kombination bewertet (exakt nach der Regel).</summary>
        internal const long FullLimit = 250_000;

        /// <summary>Darüber: je linker Datei nur so viele rechte Nachbarn in der Ordinal-Reihenfolge der Pfade (meist dieselben Ordner).</summary>
        const int Window = 8;

        /// <summary>
        /// Gierige Paarung zweier Listen (alle gleichen Inhalts) nach score, höchstes zuerst, Gleichstand ordinal. Bis <see cref="FullLimit"/>
        /// Kombinationen exakt; darüber begrenzt (I1: sonst quadratisch, ab etwa 46.000 je Seite sogar Überlauf): bewertet werden je linker Datei
        /// nur die <see cref="Window"/> rechten Nachbarn davor und danach in der Ordinal-Reihenfolge; was danach übrig ist, wird in dieser
        /// Reihenfolge der Reihe nach gepaart. Jedes Paar hat denselben Inhalt – es ist immer eine echte Verschiebung, nur die Zuordnung unter
        /// Zwillingen ist dann eine Näherung.
        /// </summary>
        static void Greedy(List<CompareFile> l, List<CompareFile> r, double sameName)
        {
            if (l.Count == 0 || r.Count == 0) return;
            var pairs = new List<(double Score, CompareFile L, CompareFile R)>();
            bool full = (long)l.Count * r.Count <= FullLimit;
            CompareFile[] sortedRight = r.OrderBy(f => f.Rel, StringComparer.Ordinal).ToArray();
            if (full)
            {
                foreach (CompareFile a in l)
                    foreach (CompareFile b in r)
                        pairs.Add((sameName + NameSimilarity.Score(a.Rel, b.Rel), a, b));
            }
            else
            {
                string[] keys = sortedRight.Select(f => f.Rel).ToArray();
                foreach (CompareFile a in l)
                {
                    int at = Array.BinarySearch(keys, a.Rel, StringComparer.Ordinal);
                    if (at < 0) at = ~at;
                    for (int i = Math.Max(0, at - Window); i < Math.Min(keys.Length, at + Window); i++)
                        pairs.Add((sameName + NameSimilarity.Score(a.Rel, sortedRight[i].Rel), a, sortedRight[i]));
                }
            }
            pairs.Sort((x, y) =>
            {
                int c = y.Score.CompareTo(x.Score);
                if (c == 0) c = string.CompareOrdinal(x.L.Rel, y.L.Rel);
                if (c == 0) c = string.CompareOrdinal(x.R.Rel, y.R.Rel);
                return c;
            });
            foreach (var (_, a, b) in pairs)
            {
                if (a.Partner != null || b.Partner != null) continue;
                a.Partner = b;
                b.Partner = a;
            }
            if (full) return;
            // Rest der Reihe nach (ordinal) – kein Zwilling bleibt ohne Partner, solange die andere Seite noch einen hat
            using IEnumerator<CompareFile> rest = sortedRight.Where(f => f.Partner == null).GetEnumerator();
            foreach (CompareFile a in l.Where(f => f.Partner == null).OrderBy(f => f.Rel, StringComparer.Ordinal))
            {
                if (!rest.MoveNext()) break;
                a.Partner = rest.Current;
                rest.Current.Partner = a;
            }
        }

        /// <summary>Überzählige einer Seite verweisen auf den ersten gepaarten Zwilling (Ordinal-Reihenfolge der Pfade).</summary>
        static void MarkDuplicates(List<CompareFile> side)
        {
            CompareFile? twin = side.Where(f => f.Partner != null).OrderBy(f => f.Rel, StringComparer.Ordinal).FirstOrDefault();
            if (twin == null) return;
            foreach (CompareFile f in side)
                if (f.Partner == null) f.DuplicateOf = twin;
        }
    }
}
