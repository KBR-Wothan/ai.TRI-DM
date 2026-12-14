using System;
using System.Collections.Generic;
using System.Linq;

namespace Aitri.Resilienz
{
    /// <summary>Was „Prüfen“ (U3) aus den Befunden ändern kann – Bereinigen, Namen reparieren, Namen bzw. Pfade kürzen.</summary>
    public enum CheckFix { Clean, Repair, ShortNames, ShortPaths }

    /// <summary>
    /// Planen der Änderungen aus den Befunden einer Prüfung (U3, Teil 2). Ausgeführt wird mit <see cref="Engine.ExecDelete"/> (Quarantäne) und
    /// <see cref="Engine.ExecRenames"/>; das Aufzeichnen fürs Rückgängigmachen übernimmt die Oberfläche (<see cref="Steps"/>).
    /// </summary>
    public static class CheckActions
    {
        /// <summary>Datenmüll aus den Befunden (Thumbs.db, ~$-Dateien, .DS_Store …): das, was „Bereinigen“ in die Quarantäne verschiebt.</summary>
        public static List<Rec> Junk(CheckResult r) => r.Recs.Where(x => x.Cat == C.Junk).ToList();

        /// <summary>Wie viele Befunde eine Änderung betrifft (für Knöpfe und Rückfragen).</summary>
        public static int Count(CheckResult r, CheckFix fix) => Count(r.Recs, fix);

        /// <summary>Wie viele der Befunde <paramref name="recs"/> (etwa die angezeigten oder die gewählten) eine Änderung betrifft.</summary>
        public static int Count(IEnumerable<Rec> recs, CheckFix fix)
        {
            switch (fix)
            {
                case CheckFix.Clean: return recs.Count(x => x.Cat == C.Junk);
                case CheckFix.Repair: return recs.Where(x => x.Cat == C.Name && x.Problem != P.Dup).Select(x => x.FullPath).Distinct(StringComparer.Ordinal).Count();
                case CheckFix.ShortNames: return recs.Count(x => x.Problem == P.LongName);
                default: return recs.Count(x => x.Problem == P.LongPath);
            }
        }

        /// <summary>
        /// <see cref="Count(IEnumerable{Rec}, CheckFix)"/> für alle vier Änderungen in einem Durchgang (Knöpfe bei jeder Auswahländerung);
        /// Index ist <see cref="CheckFix"/>.
        /// </summary>
        public static int[] Counts(IEnumerable<Rec> recs)
        {
            var res = new int[4];
            var repair = new HashSet<string>(StringComparer.Ordinal);
            foreach (Rec x in recs)
            {
                if (x.Cat == C.Junk) res[(int)CheckFix.Clean]++;
                if (x.Cat == C.Name && x.Problem != P.Dup) repair.Add(x.FullPath);
                if (x.Problem == P.LongName) res[(int)CheckFix.ShortNames]++;
                else if (x.Problem == P.LongPath) res[(int)CheckFix.ShortPaths]++;
            }
            res[(int)CheckFix.Repair] = repair.Count;
            return res;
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
