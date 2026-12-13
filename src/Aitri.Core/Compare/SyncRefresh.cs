using System;
using System.Collections.Generic;
using System.Linq;

namespace Aitri
{
    /// <summary>
    /// Nach dem Angleichen: die betroffenen Zeilen neu bestimmen (Konzept 5.6) – beide Seiten lesen (<see cref="ICompareSide.Stat"/>) und den
    /// Zustand über <see cref="FolderCompare.Classify"/> (F34, ohne Suche nach Verschobenen); übersprungene Zeilen tragen ihren Grund als
    /// Hinweis. Zeilen, die der Lauf nicht berührt hat, bleiben dieselben Objekte. Liest das Dateisystem – nur im Hintergrund aufrufen.
    /// </summary>
    public static class SyncRefresh
    {
        /// <summary>
        /// Die neuen Zeilen der obersten Ebene; <paramref name="replaced"/> bekommt je ersetzter Zeile die neue (null: die Zeile entfällt, weil
        /// auf keiner Seite mehr etwas liegt).
        /// </summary>
        public static IReadOnlyList<CompareRow> Rebuild(IReadOnlyList<CompareRow> rows, IReadOnlyList<SyncItem> items, SyncJob job,
            ICompareSide left, ICompareSide right, CompareOptions o, Dictionary<CompareRow, CompareRow?> replaced)
        {
            ArgumentNullException.ThrowIfNull(rows);
            ArgumentNullException.ThrowIfNull(items);
            ArgumentNullException.ThrowIfNull(job);
            ArgumentNullException.ThrowIfNull(replaced);
            var byRow = new Dictionary<CompareRow, SyncItem>(ReferenceEqualityComparer.Instance);
            foreach (SyncItem it in items) byRow.TryAdd(it.Row, it);
            var skipped = new Dictionary<SyncItem, string>(ReferenceEqualityComparer.Instance);
            foreach (var (it, why) in job.Skipped) skipped.TryAdd(it, why);
            var result = new List<CompareRow>();
            foreach (CompareRow r in rows)
                if (Build(r, false) is { } built) result.Add(built);
            return result;

            CompareRow? Build(CompareRow row, bool moved)
            {
                byRow.TryGetValue(row, out SyncItem? it);
                // in einem angeglichenen Ordner haben sich die Pfade aller Kindzeilen geändert
                bool inMoved = moved || (it != null && it.Action is SyncAction.MatchRight or SyncAction.MatchLeft);
                var children = new List<CompareRow>();
                bool childChanged = false;
                foreach (CompareRow c in row.Children)
                {
                    CompareRow? nc = Build(c, inMoved);
                    if (!ReferenceEquals(nc, c)) childChanged = true;
                    if (nc != null) children.Add(nc);
                }
                bool touched = it != null && (it.Action != SyncAction.Ignore || moved);
                if (!touched && !childChanged) return row;
                CompareRow fresh;
                if (it == null || !touched) fresh = row with { Children = children };
                else
                {
                    var (lp, rp) = job.PathsAfter(it);
                    FileEntry? le = Stat(left, lp), re = Stat(right, rp);
                    string? note = skipped.TryGetValue(it, out string? why) ? L.F("Übersprungen: {0}", why) : null;
                    if (le == null && re == null)
                    {
                        replaced[row] = null;
                        return null;
                    }
                    CompareState state = le != null && re != null ? FolderCompare.Classify(le, re, o)
                        : le != null ? CompareState.LeftOnly : CompareState.RightOnly;
                    bool folder = (le ?? re)!.IsDir;
                    fresh = new CompareRow(state, le != null ? lp : null, re != null ? rp : null, le, re, folder, note, children);
                }
                replaced[row] = fresh;
                return fresh;
            }
        }

        static FileEntry? Stat(ICompareSide side, string rel)
        {
            try
            {
                return side.Stat(rel);
            }
            catch (Exception e) when (JobErrors.Classify(e, rel) != null)
            {
                return null;
            }
        }
    }

    /// <summary>Wie Aktionen in der Ansicht und der Vorschau heißen.</summary>
    public static class SyncTexts
    {
        /// <summary>Kurz für die Spalte „Aktion“ der Vergleichsansicht („→ kopieren“, „✕ rechts löschen“ …); leer bei „nichts tun“.</summary>
        public static string Short(SyncItem it)
        {
            ArgumentNullException.ThrowIfNull(it);
            bool over = SyncPlanner.Overwrites(it);
            return it.Action switch
            {
                SyncAction.CopyToRight => over ? L.T("→ überschreiben") : L.T("→ kopieren"),
                SyncAction.CopyToLeft => over ? L.T("← überschreiben") : L.T("← kopieren"),
                SyncAction.DeleteLeft => L.T("✕ links löschen"),
                SyncAction.DeleteRight => L.T("✕ rechts löschen"),
                SyncAction.MatchRight => L.T("⇄ rechts angleichen"),
                SyncAction.MatchLeft => L.T("⇄ links angleichen"),
                _ => "",
            };
        }

        /// <summary>Löschen oder Überschreiben (in der Vorschau und der Spalte hervorgehoben).</summary>
        public static bool IsDanger(SyncItem it)
        {
            ArgumentNullException.ThrowIfNull(it);
            return it.Action is SyncAction.DeleteLeft or SyncAction.DeleteRight || SyncPlanner.Overwrites(it);
        }

        /// <summary>Eine Zeile der Vorschau („Kopieren nach rechts: a.pdf“); <paramref name="permanent"/>: auf einer Seite ohne Papierkorb.</summary>
        public static string Line(SyncItem it, bool permanent)
        {
            ArgumentNullException.ThrowIfNull(it);
            CompareRow r = it.Row;
            string path = r.Left ?? r.Right ?? "";
            string text = it.Action switch
            {
                SyncAction.CopyToRight => SyncPlanner.Overwrites(it) ? L.F("Überschreiben rechts: {0}", path) : L.F("Kopieren nach rechts: {0}", path),
                SyncAction.CopyToLeft => SyncPlanner.Overwrites(it) ? L.F("Überschreiben links: {0}", r.Right ?? path) : L.F("Kopieren nach links: {0}", r.Right ?? path),
                SyncAction.DeleteLeft => L.F("Löschen links: {0}", r.Left ?? ""),
                SyncAction.DeleteRight => L.F("Löschen rechts: {0}", r.Right ?? ""),
                SyncAction.MatchRight => L.F("Rechts umbenennen/verschieben: {0} → {1}", r.Right ?? "", r.Left ?? ""),
                SyncAction.MatchLeft => L.F("Links umbenennen/verschieben: {0} → {1}", r.Left ?? "", r.Right ?? ""),
                _ => "",
            };
            if (r.IsFolder) text += FsPath.Separator;
            return permanent ? text + @" – " + L.T("endgültig (kein Papierkorb)") : text;
        }
    }
}
