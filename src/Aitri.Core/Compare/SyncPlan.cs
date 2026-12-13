using System;
using System.Collections.Generic;
using System.Linq;

namespace Aitri
{
    /// <summary>
    /// Was beim Angleichen mit einer Zeile des Vergleichs geschieht (Konzept 5.6). <see cref="MatchRight"/>/<see cref="MatchLeft"/>: die rechte
    /// bzw. linke Seite wird umbenannt/verschoben, sodass sie wie die andere heißt und liegt (nur für Verschobene und umbenannte Ordner).
    /// </summary>
    public enum SyncAction { Ignore, CopyToRight, CopyToLeft, DeleteLeft, DeleteRight, MatchRight, MatchLeft }

    /// <summary>
    /// Vorbelegung der Aktionen: <see cref="BothComplete"/> (beide vollständig, die Vorgabe – löscht nie) oder <see cref="RightLikeLeft"/>
    /// (rechts wie links, Spiegeln – nur ausdrücklich gewählt, löscht rechts, was links fehlt).
    /// </summary>
    public enum SyncTemplate { BothComplete, RightLikeLeft }

    /// <summary>Eine Zeile des Vergleichs mit ihrer Aktion; <see cref="Parent"/>: die Ordnerzeile, unter der sie steht (null oben).</summary>
    public sealed class SyncItem(CompareRow row)
    {
        public CompareRow Row { get; } = row ?? throw new ArgumentNullException(nameof(row));

        public SyncAction Action { get; set; }

        public SyncItem? Parent { get; internal set; }

        public IReadOnlyList<SyncItem> Children { get; internal set; } = [];
    }

    /// <summary>
    /// Zähler der Vorschau: Kopieren nach rechts bzw. links, Verschieben/Umbenennen, Löschen, Überschreiben, Byte, die kopiert werden, und ob
    /// eine Aktion auf eine Seite ohne Papierkorb schreibt oder dort löscht (<see cref="NotUndoable"/> zählt sie; F17: dann lässt sich das
    /// Angleichen nicht als Ganzes in einem Schritt zurücknehmen).
    /// </summary>
    public sealed record SyncSummary(int CopyRight, int CopyLeft, int Moves, int Deletes, int Overwrites, long Bytes, bool AnyNotUndoable)
    {
        /// <summary>So viele Aktionen schreiben auf eine Seite ohne Papierkorb oder löschen dort.</summary>
        public int NotUndoable { get; init; }

        /// <summary>Die Aktionen, die auf einer Seite ohne Papierkorb schreiben oder löschen (die Vorschau nennt sie „endgültig“).</summary>
        public IReadOnlyList<SyncItem> NotUndoableItems { get; init; } = [];

        /// <summary>So viele Aktionen fallen weg, weil der Filter ihre Zeilen ausblendet (sie bleiben unverändert; die Vorschau nennt sie).</summary>
        public int Hidden { get; init; }

        /// <summary>Gibt es überhaupt etwas zu tun?</summary>
        public int Total => CopyRight + CopyLeft + Moves + Deletes;
    }

    /// <summary>
    /// Plan des Angleichens (Konzept 5.6), ohne Oberfläche und ohne Dateisystem: Vorbelegung je Zustand, erlaubte Aktionen je Zeile, Zähler.
    /// <para>Vorbelegung <see cref="SyncTemplate.BothComplete"/>: nur links und links neuer → nach rechts kopieren; nur rechts und rechts neuer →
    /// nach links; alles andere bleibt (verschieden, Typ verschieden, nicht lesbar, verschoben, Ordner verschoben). Löschen ist nie
    /// vorbelegt. <see cref="SyncTemplate.RightLikeLeft"/>: nur links, links neuer, rechts neuer und verschieden → nach rechts; nur rechts →
    /// rechts löschen; verschoben und Ordner verschoben → rechts angleichen; Typ verschieden und nicht lesbar bleiben.</para>
    /// <para>Vorsicht (Festlegung): Eine Zeile mit Hinweis (z. B. „die linke Seite wurde nicht ganz gelesen“, Duplikat) wird beim Spiegeln nicht
    /// gelöscht; ein einseitiger Ordner, dessen Inhalt nicht gelesen wurde (Hinweis, keine Kindzeilen), erlaubt nur „nichts tun“; „Typ
    /// verschieden“ und „nicht lesbar“ ebenso.</para>
    /// </summary>
    public static class SyncPlanner
    {
        /// <summary>Alle Zeilen (auch Kindzeilen, Ordner vor ihrem Inhalt) mit ihrer Vorbelegung.</summary>
        public static IReadOnlyList<SyncItem> Plan(IReadOnlyList<CompareRow> rows, SyncTemplate t)
        {
            ArgumentNullException.ThrowIfNull(rows);
            var all = new List<SyncItem>();
            Add(rows, null, t, all);
            return all;
        }

        static List<SyncItem> Add(IReadOnlyList<CompareRow> rows, SyncItem? parent, SyncTemplate t, List<SyncItem> all)
        {
            var list = new List<SyncItem>(rows.Count);
            foreach (CompareRow r in rows)
            {
                var item = new SyncItem(r) { Parent = parent };
                item.Action = Preset(r, t);
                all.Add(item);
                list.Add(item);
                item.Children = Add(r.Children, item, t, all);
            }
            return list;
        }

        /// <summary>
        /// Eine eigene Kopie des Plans für einen Auftrag (dieselben Zeilen, dieselbe Baumform): was danach in der Ansicht geändert wird, ändert den
        /// laufenden Auftrag nicht. Zeilen, für die <paramref name="include"/> nicht gilt (z. B. vom Filter ausgeblendet), bekommen „nichts tun“.
        /// </summary>
        public static IReadOnlyList<SyncItem> Effective(IReadOnlyList<SyncItem> items, Func<CompareRow, bool> include)
        {
            ArgumentNullException.ThrowIfNull(items);
            ArgumentNullException.ThrowIfNull(include);
            var copies = new Dictionary<SyncItem, SyncItem>(ReferenceEqualityComparer.Instance);
            var all = new List<SyncItem>(items.Count);
            foreach (SyncItem it in items)
            {
                var c = new SyncItem(it.Row) { Action = include(it.Row) ? it.Action : SyncAction.Ignore };
                copies[it] = c;
                all.Add(c);
            }
            foreach (SyncItem it in items)
            {
                SyncItem c = copies[it];
                c.Parent = it.Parent != null && copies.TryGetValue(it.Parent, out SyncItem? p) ? p : null;
                c.Children = it.Children.Where(copies.ContainsKey).Select(x => copies[x]).ToArray();
            }
            return all;
        }

        /// <summary>
        /// Wie viele Aktionen des Plans (flach, wie <see cref="Plan"/>) wegfallen, weil <paramref name="include"/> ihre Zeile nicht zeigt – wie
        /// <see cref="Effective"/> sie auf „nichts tun“ setzt.
        /// </summary>
        public static int HiddenCount(IReadOnlyList<SyncItem> items, Func<CompareRow, bool> include)
        {
            ArgumentNullException.ThrowIfNull(items);
            ArgumentNullException.ThrowIfNull(include);
            return items.Count(i => i.Action != SyncAction.Ignore && !include(i.Row));
        }

        /// <summary>Die Vorbelegung einer Zeile (immer eine erlaubte Aktion).</summary>
        public static SyncAction Preset(CompareRow row, SyncTemplate t)
        {
            ArgumentNullException.ThrowIfNull(row);
            SyncAction a = t == SyncTemplate.BothComplete
                ? row.State switch
                {
                    CompareState.LeftOnly or CompareState.LeftNewer => SyncAction.CopyToRight,
                    CompareState.RightOnly or CompareState.RightNewer => SyncAction.CopyToLeft,
                    _ => SyncAction.Ignore,
                }
                : row.State switch
                {
                    CompareState.LeftOnly or CompareState.LeftNewer or CompareState.RightNewer or CompareState.Different => SyncAction.CopyToRight,
                    CompareState.RightOnly when row.Note == null => SyncAction.DeleteRight,
                    CompareState.Moved or CompareState.FolderMoved => SyncAction.MatchRight,
                    _ => SyncAction.Ignore,
                };
            return Allowed(row).Contains(a) ? a : SyncAction.Ignore;
        }

        /// <summary>
        /// Was für die Zeile in Frage kommt (Ignore immer zuerst): Löschen nur auf Seiten mit Eintrag, Angleichen nur für Verschobene und umbenannte
        /// Ordner, Kopieren nur von einer Seite mit Eintrag.
        /// </summary>
        public static IReadOnlyList<SyncAction> Allowed(CompareRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            switch (row.State)
            {
                case CompareState.Unreadable:
                case CompareState.TypeMismatch:
                    return [SyncAction.Ignore];
                case CompareState.Moved:
                case CompareState.FolderMoved:
                    return row.State == CompareState.FolderMoved
                        ? [SyncAction.Ignore, SyncAction.MatchRight, SyncAction.MatchLeft]
                        : [SyncAction.Ignore, SyncAction.MatchRight, SyncAction.MatchLeft, SyncAction.DeleteLeft, SyncAction.DeleteRight];
                case CompareState.LeftOnly:
                    return UnreadFolder(row) ? [SyncAction.Ignore] : [SyncAction.Ignore, SyncAction.CopyToRight, SyncAction.DeleteLeft];
                case CompareState.RightOnly:
                    return UnreadFolder(row) ? [SyncAction.Ignore] : [SyncAction.Ignore, SyncAction.CopyToLeft, SyncAction.DeleteRight];
                case CompareState.Equal:
                    return row.IsFolder ? [SyncAction.Ignore] : [SyncAction.Ignore, SyncAction.DeleteLeft, SyncAction.DeleteRight];
                default:   // links neuer, rechts neuer, verschieden
                    return row.IsFolder
                        ? [SyncAction.Ignore]
                        : [SyncAction.Ignore, SyncAction.CopyToRight, SyncAction.CopyToLeft, SyncAction.DeleteLeft, SyncAction.DeleteRight];
            }
        }

        /// <summary>Ein einseitiger Ordner, dessen Inhalt nicht gelesen wurde (Hinweis, keine Kindzeilen): was darin liegt, zeigt keine Vorschau.</summary>
        static bool UnreadFolder(CompareRow row) => row.IsFolder && row.Children.Count == 0 && row.Note != null;

        /// <summary>
        /// Setzt die Aktion einer Zeile und – bei einer Ordnerzeile – ihrer Kindzeilen, soweit sie dort erlaubt ist (ein einseitiger Ordner wird
        /// mit seinem Inhalt kopiert bzw. gelöscht); bei einem umbenannten Ordner betrifft das Angleichen nur ihn selbst. False: hier nicht erlaubt.
        /// </summary>
        public static bool SetAction(SyncItem item, SyncAction a)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (!Allowed(item.Row).Contains(a)) return false;
            item.Action = a;
            if (item.Row.State != CompareState.FolderMoved)
                foreach (SyncItem c in item.Children) Cascade(c, a);
            return true;
        }

        static void Cascade(SyncItem item, SyncAction a)
        {
            if (Allowed(item.Row).Contains(a)) item.Action = a;
            else if (a != SyncAction.Ignore) return;
            else item.Action = SyncAction.Ignore;
            foreach (SyncItem c in item.Children) Cascade(c, a);
        }

        /// <summary>Die nächste erlaubte Aktion (Leertaste in der Ansicht), rückwärts mit <paramref name="back"/>.</summary>
        public static SyncAction Next(CompareRow row, SyncAction current, bool back = false)
        {
            IReadOnlyList<SyncAction> allowed = Allowed(row);
            int i = -1;
            for (int k = 0; k < allowed.Count; k++)
                if (allowed[k] == current) i = k;
            int n = allowed.Count;
            return allowed[((i < 0 ? 0 : i + (back ? -1 : 1)) % n + n) % n];
        }

        /// <summary>Schreibt die Aktion auf ein Ziel, das es schon gibt (Kopieren über eine Datei der Gegenseite)?</summary>
        public static bool Overwrites(SyncItem item)
        {
            ArgumentNullException.ThrowIfNull(item);
            return item.Action switch
            {
                SyncAction.CopyToRight => item.Row.RightEntry != null && item.Row.Right != null && !item.Row.IsFolder,
                SyncAction.CopyToLeft => item.Row.LeftEntry != null && item.Row.Left != null && !item.Row.IsFolder,
                _ => false,
            };
        }

        /// <summary>Auf welcher Seite die Aktion schreibt oder löscht (null bei Ignore).</summary>
        public static Side? TargetSide(SyncAction a) => a switch
        {
            SyncAction.CopyToRight or SyncAction.DeleteRight or SyncAction.MatchRight => Side.Right,
            SyncAction.CopyToLeft or SyncAction.DeleteLeft or SyncAction.MatchLeft => Side.Left,
            _ => null,
        };

        /// <summary>
        /// Zähler der Vorschau. <paramref name="canRecycle"/> bekommt den vollen Pfad des Ziels (bzw. des zu Löschenden) und sagt, ob dort ein
        /// Papierkorb ist (<see cref="IShell.CanRecycle"/>, fragt das Laufwerk – nur im Hintergrund aufrufen, F16). Gezählt als „nicht
        /// rückgängig“ wird jede Aktion, die auf einer Seite ohne Papierkorb schreibt (Kopieren, Überschreiben) oder löscht (F17); Umbenennen
        /// lässt sich auch dort zurücknehmen.
        /// </summary>
        public static SyncSummary Summarize(IReadOnlyList<SyncItem> items, string leftRoot, string rightRoot, Func<string, bool> canRecycle)
        {
            ArgumentNullException.ThrowIfNull(items);
            ArgumentNullException.ThrowIfNull(canRecycle);
            int right = 0, left = 0, moves = 0, deletes = 0, overwrites = 0;
            var notUndoable = new List<SyncItem>();
            long bytes = 0;
            foreach (SyncItem it in items)
            {
                CompareRow r = it.Row;
                string? target = null;
                switch (it.Action)
                {
                    case SyncAction.Ignore:
                        continue;
                    case SyncAction.CopyToRight:
                        right++;
                        if (!r.IsFolder) bytes += r.LeftEntry?.Size ?? 0;
                        target = Full(rightRoot, r.Right ?? r.Left);
                        break;
                    case SyncAction.CopyToLeft:
                        left++;
                        if (!r.IsFolder) bytes += r.RightEntry?.Size ?? 0;
                        target = Full(leftRoot, r.Left ?? r.Right);
                        break;
                    case SyncAction.DeleteLeft:
                        deletes++;
                        target = Full(leftRoot, r.Left);
                        break;
                    case SyncAction.DeleteRight:
                        deletes++;
                        target = Full(rightRoot, r.Right);
                        break;
                    case SyncAction.MatchRight:
                    case SyncAction.MatchLeft:
                        moves++;
                        break;
                }
                if (Overwrites(it)) overwrites++;
                if (target != null && !Ask(canRecycle, target)) notUndoable.Add(it);
            }
            return new SyncSummary(right, left, moves, deletes, overwrites, bytes, notUndoable.Count > 0)
            {
                NotUndoable = notUndoable.Count,
                NotUndoableItems = notUndoable,
            };
        }

        static string Full(string root, string? rel) => string.IsNullOrEmpty(rel) ? root : FsPath.Combine(root, rel);

        /// <summary>Fehler beim Fragen gelten als „kein Papierkorb“ (vorsichtig).</summary>
        static bool Ask(Func<string, bool> canRecycle, string path)
        {
            try { return canRecycle(path); }
            catch (Exception e) when (JobErrors.Classify(e, path) != null) { return false; }
        }
    }
}
