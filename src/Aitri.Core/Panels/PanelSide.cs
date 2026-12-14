using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Aitri
{
    public enum Side { Left, Right }

    /// <summary>Eine Seite des Arbeitsbereichs: mehrere Tabs, einer davon aktiv. Es bleibt immer mindestens ein Tab.</summary>
    public sealed class PanelSide
    {
        readonly IPlatform _platform;
        readonly Action<Action>? _post;
        readonly Action<string>? _visited;
        readonly string _startPath;

        public PanelSide(IPlatform platform, string startPath, Action<Action>? post = null, Action<string>? visited = null)
        {
            _platform = platform;
            _startPath = startPath;
            _post = post;
            _visited = visited;
            NewTab(startPath);
        }

        public List<PanelTab> Tabs { get; } = new();
        public int ActiveIndex { get; set; }
        public PanelTab Active => Tabs[ActiveIndex];

        /// <summary>
        /// Legt einen Tab an, macht ihn aktiv und beginnt ihn zu laden. Ohne Pfad: der Ordner des aktiven Tabs (sonst der Startordner). Mit
        /// <paramref name="countVisit"/> = false zählt das erste Anzeigen nicht als Besuch (Tab duplizieren).
        /// </summary>
        public PanelTab NewTab(string? path = null, bool countVisit = true) => AddTab(path, countVisit, null).Tab;

        /// <summary>
        /// Wie <see cref="NewTab"/> für <paramref name="path"/>, der Cursor danach auf dem Eintrag <paramref name="select"/> („Gehe zu Ordner
        /// des Eintrags“). Die Aufgabe endet, wenn der Ordner gelesen ist.
        /// </summary>
        public Task OpenTabAsync(string path, string? select) => AddTab(path, true, select).Load;

        (PanelTab Tab, Task Load) AddTab(string? path, bool countVisit, string? select)
        {
            var tab = new PanelTab(_platform, path ?? (Tabs.Count > 0 ? Active.FolderPath : _startPath), _post);
            if (_visited != null) tab.Visited += _visited;
            if (!countVisit) tab.SkipNextVisit(tab.Path);
            Tabs.Add(tab);
            ActiveIndex = Tabs.Count - 1;
            Task load = tab.NavigateAsync(tab.Path, select: select);
            return (tab, load);
        }

        /// <summary>Schließt einen Tab (und seine Ordnerüberwachung); der letzte bleibt.</summary>
        public void CloseTab(int i)
        {
            if (Tabs.Count <= 1 || i < 0 || i >= Tabs.Count) return;
            var tab = Tabs[i];
            // ein geschlossener Favoritenreiter kommt beim nächsten Start wieder (mit dem Ordner, den er zuletzt zeigte); zeigt er gerade eine
            // Liste (Suchergebnis, zip), mit deren Ordner auf dem Datenträger (FolderPath), sortiert nach Name – wie TabState.FromSide
            if (tab.IsFavorite)
                ClosedFavorites.Add(tab.IsList
                    ? new TabState { Path = tab.FolderPath, Sort = SortKey.Name, Favorite = true }
                    : new TabState { Path = tab.Path, Sort = tab.View.Sort, Descending = tab.View.Descending, Favorite = true });
            Tabs.RemoveAt(i);
            tab.Dispose();
            if (i < ActiveIndex) ActiveIndex--;
            if (ActiveIndex >= Tabs.Count) ActiveIndex = Tabs.Count - 1;
        }

        /// <summary>In dieser Sitzung geschlossene Favoritenreiter: sie werden mitgespeichert und öffnen beim nächsten Start wieder.</summary>
        public List<TabState> ClosedFavorites { get; } = new();

        /// <summary>
        /// Macht den Tab zum Favoritenreiter bzw. hebt das auf (Listen-Tabs nie). Favoritenreiter stehen links beisammen: ein neuer rückt
        /// hinter den letzten, ein aufgehobener direkt hinter die verbleibenden. Der aktive Tab bleibt aktiv.
        /// </summary>
        public void ToggleFavorite(int i)
        {
            if (i < 0 || i >= Tabs.Count || Tabs[i].IsList) return;
            PanelTab active = Active;
            PanelTab tab = Tabs[i];
            tab.IsFavorite = !tab.IsFavorite;
            Tabs.RemoveAt(i);
            int at = 0;
            while (at < Tabs.Count && Tabs[at].IsFavorite) at++;
            Tabs.Insert(at, tab);
            ActiveIndex = Tabs.IndexOf(active);
        }

        /// <summary>Wechselt zum nächsten (delta &gt; 0) oder vorigen Tab, am Rand rundherum.</summary>
        public void NextTab(int delta)
        {
            int n = Tabs.Count;
            ActiveIndex = (((ActiveIndex + delta) % n) + n) % n;
        }
    }
}
