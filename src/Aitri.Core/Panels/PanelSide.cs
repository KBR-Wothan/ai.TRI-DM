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
            Tabs.RemoveAt(i);
            tab.Dispose();
            if (i < ActiveIndex) ActiveIndex--;
            if (ActiveIndex >= Tabs.Count) ActiveIndex = Tabs.Count - 1;
        }

        /// <summary>Wechselt zum nächsten (delta &gt; 0) oder vorigen Tab, am Rand rundherum.</summary>
        public void NextTab(int delta)
        {
            int n = Tabs.Count;
            ActiveIndex = (((ActiveIndex + delta) % n) + n) % n;
        }
    }
}
