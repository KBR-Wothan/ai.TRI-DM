using System;
using System.Collections.Generic;

namespace Aitri
{
    public sealed class TabState
    {
        public string Path = "";
        public SortKey Sort;
        public bool Descending;

        /// <summary>Favoritenreiter (<see cref="PanelTab.IsFavorite"/>).</summary>
        public bool Favorite;

        /// <summary>
        /// Die Tabs einer Seite für die Sitzung: nur Ordner-Tabs (Listen werden nicht wiederhergestellt, Konzept 5.1). Hätte die Seite keinen,
        /// wird der Ordner ihres aktiven Listen-Tabs als Ordner-Tab gespeichert, sortiert nach Name. <paramref name="active"/> zeigt auf den
        /// gespeicherten Tab, der dem aktiven entspricht: er selbst, bei einer Liste der nächste Ordner-Tab davor (sonst der danach).
        /// Geschlossene Favoritenreiter (<see cref="PanelSide.ClosedFavorites"/>) kommen hinter die offenen.
        /// </summary>
        public static List<TabState> FromSide(PanelSide side, out int active)
        {
            var saved = new List<TabState>();
            active = -1;
            int before = -1;   // gespeicherter Tab vor dem aktiven
            for (int i = 0; i < side.Tabs.Count; i++)
            {
                PanelTab t = side.Tabs[i];
                if (t.IsList)
                {
                    // ein Favoritenreiter, der gerade eine Liste zeigt, bleibt erhalten: mit dem Ordner, aus dem die Liste kommt
                    // (im zip der Ordner, in dem das Archiv liegt: Path ist dort ein Pfad im Archiv, den es nach einem Neustart nicht gibt)
                    if (t.IsFavorite) saved.Add(new TabState { Path = t.FolderPath, Sort = SortKey.Name, Favorite = true });
                    continue;
                }
                if (i == side.ActiveIndex) active = saved.Count;
                else if (i < side.ActiveIndex) before = saved.Count;
                saved.Add(new TabState { Path = t.Path, Sort = t.View.Sort, Descending = t.View.Descending, Favorite = t.IsFavorite });
            }
            // geschlossene Favoritenreiter: hinter die offenen, damit sie beim nächsten Start wieder links stehen
            if (side.ClosedFavorites.Count > 0)
            {
                int at = 0;
                while (at < saved.Count && saved[at].Favorite) at++;
                saved.InsertRange(at, side.ClosedFavorites);
                if (active >= at) active += side.ClosedFavorites.Count;
                if (before >= at) before += side.ClosedFavorites.Count;
            }
            if (saved.Count == 0)
            {
                saved.Add(new TabState { Path = side.Active.FolderPath, Sort = SortKey.Name });   // ein zip: der Ordner, in dem es liegt
                active = 0;
            }
            else if (active < 0) active = before >= 0 ? before : 0;
            return saved;
        }

        /// <summary>
        /// Der Ordner, in dem der Tab beim Start öffnet: der gespeicherte, wenn es ihn gibt, sonst der nächste vorhandene Elternordner,
        /// sonst <paramref name="home"/> (das Benutzerverzeichnis). Ein von Hand eingetragenes "D:" gilt als "D:\".
        /// </summary>
        public string Resolve(Func<string, bool> dirExists, string home)
        {
            string? p = string.IsNullOrWhiteSpace(Path) ? null : FsPath.Normalize(FsPath.AnchorDrive(Path));
            while (p != null)
            {
                if (dirExists(p)) return p;
                p = FsPath.Parent(p);
            }
            return home;
        }
    }

    /// <summary>session.json: Fenster, Tabs beider Seiten, aktive Seite, Spaltenbreiten, Bereich, Betrachterfenster.</summary>
    public sealed class SessionState
    {
        public double X, Y, Width = 1200, Height = 760;
        public bool Maximized;
        public List<TabState> LeftTabs = [], RightTabs = [];
        public int LeftActive, RightActive;
        public Side ActiveSide;
        public Dictionary<string, double> ColumnWidths = new();
        public string Area = "files";
        /// <summary>Betrachterfenster (F3); null = noch nie geöffnet (dann mittig über dem Hauptfenster).</summary>
        public WindowBox? Viewer;
    }

    /// <summary>Lage und Größe eines weiteren Fensters: Position in Bildpunkten, Größe in geräteunabhängigen Einheiten (wie beim Hauptfenster).</summary>
    public sealed class WindowBox
    {
        public double X, Y, Width, Height;
        public bool Maximized;
    }
}