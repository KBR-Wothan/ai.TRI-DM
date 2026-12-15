using System;
using System.Collections.Generic;
using System.Linq;

namespace Aitri.Resilienz
{
    /// <summary>Was „Prüfen“ (U3) aus den Befunden ändern kann – Bereinigen, Namen reparieren, Namen bzw. Pfade kürzen.</summary>
    public enum CheckFix { Clean, Repair, ShortNames, ShortPaths }

    /// <summary>Was „Bereinigen“ in die Quarantäne verschiebt (<see cref="CheckActions.PlanClean"/>).</summary>
    public sealed class CleanPlan
    {
        public List<Rec> Junk = new List<Rec>(), Empty = new List<Rec>(), Dups = new List<Rec>();
        /// <summary>Die markierten KI-Hinweise (ohne Markierung keine).</summary>
        public List<Rec> Hints = new List<Rec>();
        /// <summary>
        /// Markierte KI-Hinweise auf die verbleibende Datei einer Gruppe inhaltlich gleicher Dateien, aus der „Bereinigen“ die anderen entfernt:
        /// sie bleiben stehen (je Gruppe bleibt eine) und werden mit Grund <see cref="KeptReason"/> als übersprungen gemeldet.
        /// </summary>
        public List<Rec> HintsKept = new List<Rec>();
        /// <summary>Grund (deutscher Schlüssel) für <see cref="HintsKept"/>.</summary>
        public const string KeptReason = "von inhaltlich gleichen Dateien bleibt je Gruppe eine";
        /// <summary>Angezeigte KI-Hinweise, die mangels Markierung außen vor bleiben (für den Satz in der Rückfrage).</summary>
        public int HintsLeftOut;
        public int Count => Junk.Count + Empty.Count + Dups.Count + Hints.Count;
    }

    /// <summary>
    /// Planen der Änderungen aus den Befunden einer Prüfung (U3, Teil 2). Ausgeführt wird mit <see cref="Engine.ExecDelete"/> (Quarantäne) und
    /// <see cref="Engine.ExecRenames"/>; das Aufzeichnen fürs Rückgängigmachen übernimmt die Oberfläche (<see cref="Steps"/>).
    /// </summary>
    public static class CheckActions
    {
        /// <summary>Datenmüll aus den Befunden (Thumbs.db, ~$-Dateien, .DS_Store …): das, was „Bereinigen“ in die Quarantäne verschiebt.</summary>
        public static List<Rec> Junk(CheckResult r) => r.Recs.Where(x => x.Cat == C.Junk).ToList();

        /// <summary>
        /// Was „Bereinigen“ erfasst: Datenmüll, leere Ordner und inhaltlich gleiche Dateien (Teil 4; je Gruppe bleibt eine), dazu KI-Hinweise
        /// (Stand 6) – diese nur, wenn <paramref name="marked"/>: der Befund gehört zu den markierten, nicht bloß zu den angezeigten.
        /// </summary>
        public static bool IsClean(Rec x, bool marked)
            => x.Cat == C.Junk || x.Problem == P.EmptyDir || x.Cat == C.Dup && x.Problem == P.Same || marked && x.Cat == C.KiHint;

        /// <summary>
        /// Was „Bereinigen“ aus <paramref name="scope"/> verschiebt. <paramref name="marked"/>: <paramref name="scope"/> sind die markierten
        /// Befunde (sonst alle angezeigten); nur dann gehen KI-Hinweise mit. <paramref name="shown"/> (null = <paramref name="scope"/>): die
        /// angezeigten Befunde, aus denen <see cref="CleanPlan.HintsLeftOut"/> gezählt wird. Ein Hinweis auf eine Datei, die schon als Datenmüll
        /// oder gleiche Kopie geht, wird nicht doppelt verschoben.
        /// </summary>
        public static CleanPlan PlanClean(CheckResult r, IReadOnlyCollection<Rec> scope, bool marked, IEnumerable<Rec> shown = null)
        {
            var plan = new CleanPlan
            {
                Junk = scope.Where(x => x.Cat == C.Junk).ToList(),
                Empty = scope.Where(x => x.Problem == P.EmptyDir).ToList(),
                Dups = DupsToRemove(r, scope),
            };
            if (marked)
            {
                var taken = new HashSet<string>(plan.Junk.Concat(plan.Dups).Select(x => x.FullPath), StringComparer.OrdinalIgnoreCase);
                // die übrigen Dateien einer Gleich-Gruppe, aus der „Bereinigen“ Kopien entfernt: je Gruppe bleibt eine – auch gegen einen Hinweis
                var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (plan.Dups.Count > 0)
                    foreach (DupGroup g in r.Dups)
                        if (g.Files.Any(f => taken.Contains(f.Path)))
                            foreach (ScanItem f in g.Files)
                                if (!taken.Contains(f.Path)) kept.Add(f.Path);
                foreach (Rec x in scope)
                {
                    if (x.Cat != C.KiHint || !taken.Add(x.FullPath)) continue;
                    if (kept.Contains(x.FullPath)) plan.HintsKept.Add(x);
                    else plan.Hints.Add(x);
                }
            }
            var picked = marked ? new HashSet<Rec>(scope, ReferenceEqualityComparer.Instance) : null;
            plan.HintsLeftOut = (shown ?? scope).Count(x => x.Cat == C.KiHint && (picked == null || !picked.Contains(x)));
            return plan;
        }

        /// <summary>
        /// Welche der inhaltlich gleichen Dateien in <paramref name="scope"/> weg dürfen: je Gruppe bleibt immer mindestens eine. Liegt die
        /// ganze Gruppe im Wirkungsbereich, bleibt die mit dem kürzesten Pfad (bei Gleichstand die älteste); sonst bleiben die übrigen.
        /// </summary>
        public static List<Rec> DupsToRemove(CheckResult r, IEnumerable<Rec> scope)
        {
            var res = new List<Rec>();
            var inScope = new HashSet<string>(scope.Where(x => x.Cat == C.Dup && x.Problem == P.Same).Select(x => x.FullPath), StringComparer.OrdinalIgnoreCase);
            if (inScope.Count == 0) return res;
            var recs = new Dictionary<string, Rec>(StringComparer.OrdinalIgnoreCase);
            foreach (Rec x in r.Recs) if (x.Cat == C.Dup && x.Problem == P.Same) recs[x.FullPath] = x;
            foreach (DupGroup g in r.Dups)
            {
                List<ScanItem> hit = g.Files.Where(f => inScope.Contains(f.Path)).ToList();
                if (hit.Count == 0) continue;
                ScanItem keep = hit.Count < g.Files.Count ? null
                    : g.Files.OrderBy(f => f.Path.Length).ThenBy(f => f.WriteTime).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).First();
                foreach (ScanItem f in hit)
                    if (!ReferenceEquals(f, keep) && recs.TryGetValue(f.Path, out Rec x)) res.Add(x);
            }
            return res;
        }

        /// <summary>Wie viele Befunde eine Änderung betrifft (für Knöpfe und Rückfragen); alle Befunde, also keine markierten (ohne KI-Hinweise).</summary>
        public static int Count(CheckResult r, CheckFix fix) => Count(r.Recs, fix, marked: false);

        /// <summary>
        /// Wie viele der Befunde <paramref name="recs"/> (etwa die angezeigten oder die gewählten) eine Änderung betrifft.
        /// <paramref name="marked"/>: <paramref name="recs"/> sind die markierten (siehe <see cref="IsClean"/>).
        /// </summary>
        public static int Count(IEnumerable<Rec> recs, CheckFix fix, bool marked)
        {
            switch (fix)
            {
                case CheckFix.Clean: return CleanCount(recs, marked);
                case CheckFix.Repair: return recs.Where(x => x.Cat == C.Name && x.Problem != P.Dup).Select(x => x.FullPath).Distinct(StringComparer.Ordinal).Count();
                case CheckFix.ShortNames: return recs.Count(x => x.Problem == P.LongName);
                default: return recs.Count(x => x.Problem == P.LongPath);
            }
        }

        /// <summary>
        /// <see cref="Count(IEnumerable{Rec}, CheckFix, bool)"/> für alle vier Änderungen in einem Durchgang (Knöpfe bei jeder Auswahländerung);
        /// Index ist <see cref="CheckFix"/>.
        /// </summary>
        public static int[] Counts(IEnumerable<Rec> recs, bool marked)
        {
            var res = new int[4];
            var repair = new HashSet<string>(StringComparer.Ordinal);
            foreach (Rec x in recs)
            {
                if (x.Cat == C.Name && x.Problem != P.Dup) repair.Add(x.FullPath);
                if (x.Problem == P.LongName) res[(int)CheckFix.ShortNames]++;
                else if (x.Problem == P.LongPath) res[(int)CheckFix.ShortPaths]++;
            }
            res[(int)CheckFix.Repair] = repair.Count;
            res[(int)CheckFix.Clean] = CleanCount(recs, marked);
            return res;
        }

        /// <summary>
        /// Zahl für „Bereinigen“: was <see cref="IsClean"/> erfasst; ein KI-Hinweis auf eine Datei, die schon als Datenmüll oder gleiche Kopie
        /// zählt, zählt nicht noch einmal (wie <see cref="PlanClean"/> verschiebt er sie nur einmal).
        /// </summary>
        static int CleanCount(IEnumerable<Rec> recs, bool marked)
        {
            int n = 0;
            var other = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var hints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Rec x in recs)
            {
                if (!IsClean(x, marked)) continue;
                if (x.Cat == C.KiHint) hints.Add(x.FullPath);
                else
                {
                    n++;
                    if (x.Cat == C.Junk || x.Cat == C.Dup) other.Add(x.FullPath);
                }
            }
            if (hints.Count > 0) n += hints.Count(h => !other.Contains(h));
            return n;
        }

        /// <summary>
        /// Umbenennungsvorschläge: Reparieren über alle Befunde, Kürzen je Prüfordner (<see cref="CheckResult.Parts"/>) mit dessen Grenzwerten.
        /// <paramref name="ai"/> sammelt beim ersten Aufruf die Namen für die KI (Collecting) und liefert danach ihre Vorschläge.
        /// </summary>
        public static List<RenameProposal> Plan(CheckResult r, CheckFix fix, Func<string, Options> options, List<KeyValuePair<string, string>> abbr,
            Progress p, AiNames ai)
            => Plan(r, fix, r.Recs, options, abbr, p, ai);

        /// <summary>
        /// Wie <see cref="Plan(CheckResult, CheckFix, Func{string, Options}, List{KeyValuePair{string, string}}, Progress, AiNames)"/>, aber nur
        /// für die Befunde <paramref name="only"/> (dieselben Objekte wie in <paramref name="r"/>; etwa die in der Liste gewählten).
        /// </summary>
        public static List<RenameProposal> Plan(CheckResult r, CheckFix fix, IReadOnlyCollection<Rec> only, Func<string, Options> options,
            List<KeyValuePair<string, string>> abbr, Progress p, AiNames ai)
        {
            var set = new HashSet<Rec>(only, ReferenceEqualityComparer.Instance);
            if (fix == CheckFix.Repair) return Engine.PlanRepair(r.Recs.Where(set.Contains).ToList(), p);
            var res = new List<RenameProposal>();
            foreach (KeyValuePair<string, List<Rec>> part in r.Parts)
            {
                if (p.Cancel) break;
                List<Rec> recs = part.Value.Where(set.Contains).ToList();
                if (recs.Count == 0) continue;
                Options o = options(part.Key);
                res.AddRange(fix == CheckFix.ShortNames
                    ? Engine.PlanShortNames(recs, o, abbr, p, ai)
                    : Engine.PlanShortPaths(recs, o, abbr, p, ai));
            }
            return res;
        }

        /// <summary>
        /// Die gelungenen Schritte eines Ergebnisses (Zeilen „OK“) in Ausführungsreihenfolge: (umbenannt?, von, nach). Rückgängig nimmt sie
        /// rückwärts zurück – zuerst der Ordner, dann was darin umbenannt wurde.
        /// </summary>
        public static List<(bool Renamed, string From, string To)> Steps(IEnumerable<Rec> results)
            => results.Where(x => x.Cat == C.ResOk && x.NewPath.Length > 0)
                .Select(x => (x.Action == "Umbenannt", x.FullPath, x.NewPath)).ToList();
    }
}
