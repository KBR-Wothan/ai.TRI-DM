using System;
using System.Collections.Generic;

namespace Aitri
{
    /// <summary>Der Text für „Pfad kopieren“. Arbeitet nur mit dem, was die Ansicht schon kennt: kein Dateizugriff, auch bei sehr vielen Einträgen.</summary>
    public static class PathText
    {
        /// <summary>
        /// Vollständige Pfade der markierten Einträge, sonst des Eintrags unter dem Cursor (nicht „..“), sonst des Ordners. Einer je Zeile
        /// (<see cref="Environment.NewLine"/>), ohne Zeilenumbruch am Ende.
        /// </summary>
        public static string ForCopy(PanelTab tab) => string.Join(Environment.NewLine, Paths(tab));

        /// <summary>Die Pfade von <see cref="ForCopy"/> einzeln (nie leer).</summary>
        public static IReadOnlyList<string> Paths(PanelTab tab) => Paths(tab, tab.View.MarkedOrCurrent());

        /// <summary>
        /// Die vollständigen Pfade der <paramref name="items"/> des Tabs (z. B. <see cref="CommandSelection.Items"/>; jeder über
        /// <see cref="PanelTab.PathOf"/>, in einer Liste mit seinem eigenen Ordner); ohne Einträge der Pfad des Ordners (nie leer).
        /// </summary>
        public static IReadOnlyList<string> Paths(PanelTab tab, IReadOnlyList<FileItem> items)
        {
            if (items.Count == 0) return new[] { tab.Path };
            var paths = new List<string>(items.Count);
            foreach (FileItem i in items) paths.Add(tab.PathOf(i));
            return paths;
        }
    }
}
