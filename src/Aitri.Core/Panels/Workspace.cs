using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>Beide Seiten des Dateimanagers mit ihren Tabs und die Angabe, welche Seite aktiv ist.</summary>
    public sealed class Workspace
    {
        public Workspace(IPlatform platform, string? startPath = null, Action<Action>? post = null)
        {
            string start = startPath ?? DefaultStart(platform);
            Left = new PanelSide(platform, start, post, OnVisited);
            Right = new PanelSide(platform, start, post, OnVisited);
        }

        /// <summary>Jede Seite mit eigenem Startordner (Wiederherstellen der Sitzung); jede Seite lädt nur ihren.</summary>
        public Workspace(IPlatform platform, string leftStart, string rightStart, Action<Action>? post = null)
        {
            Left = new PanelSide(platform, leftStart, post, OnVisited);
            Right = new PanelSide(platform, rightStart, post, OnVisited);
        }

        public PanelSide Left { get; private set; }
        public PanelSide Right { get; private set; }
        Side _activeSide = Side.Left;

        /// <summary>Aktive Seite; jeder Wechsel (Tab, Laufwerksmenü, Klick) beendet die Schnellansicht.</summary>
        public Side ActiveSide
        {
            get => _activeSide;
            set
            {
                if (_activeSide == value) return;
                _activeSide = value;
                QuickView = false;
            }
        }
        public PanelSide Active => ActiveSide == Side.Left ? Left : Right;
        public PanelSide Inactive => ActiveSide == Side.Left ? Right : Left;

        /// <summary>
        /// Schnellansicht (Strg+Q): das inaktive Panel zeigt statt seiner Liste die Datei unter dem Cursor des aktiven. Wird nicht
        /// gespeichert; endet beim Panelwechsel (<see cref="Switch"/>) und wenn die Oberfläche das inaktive Panel aktiviert.
        /// </summary>
        public bool QuickView { get; set; }

        /// <summary>Ein Ordner wurde in irgendeinem Tab neu geöffnet (für die Besuchsstatistik).</summary>
        public event Action<string>? Visited;

        void OnVisited(string path) => Visited?.Invoke(path);

        public void Switch()
        {
            ActiveSide = ActiveSide == Side.Left ? Side.Right : Side.Left;
        }

        /// <summary>Tauscht die Tabs der beiden Seiten; die aktive Seite bleibt, wo sie war.</summary>
        public void SwapSides() => (Left, Right) = (Right, Left);

        /// <summary>
        /// Eigene Pfadänderungen (<see cref="OwnChanges"/>) an alle Listen-Tabs beider Seiten (<see cref="PanelTab.ApplyPathChanges"/>).
        /// Vom Dispatcher-Thread (die Tabs ändern sich nur dort).
        /// </summary>
        public void ApplyPathChanges(IReadOnlyList<PathChange> changes)
        {
            if (changes.Count == 0) return;
            foreach (PanelTab t in Left.Tabs) t.ApplyPathChanges(changes);
            foreach (PanelTab t in Right.Tabs) t.ApplyPathChanges(changes);
        }

        /// <summary>
        /// Öffnet den Ordner unter dem Cursor des aktiven Panels im aktiven Tab der Zielseite ("..": den übergeordneten Ordner; in einer Liste
        /// der Ordner-Eintrag mit seinem Pfad). Auf einer Datei geschieht nichts.
        /// </summary>
        public Task OpenInOtherAsync(Side target)
        {
            var src = Active.Active;
            var cur = src.View.Current;
            string? path = cur == null ? null
                : cur.IsParent ? FsPath.Parent(src.Path)
                : cur.Entry.IsDir ? src.PathOf(cur)
                : null;
            if (path == null) return Task.CompletedTask;
            return (target == Side.Left ? Left : Right).Active.NavigateAsync(path);
        }

        /// <summary>
        /// Zeigt den Ordner des aktiven Tabs auch im aktiven Tab der anderen Seite; das aktive Panel bleibt aktiv. In einer Liste oder einem zip
        /// geschieht nichts (der Befehl ist dort gesperrt).
        /// </summary>
        public Task ShowSameFolderInOtherAsync()
        {
            var src = Active.Active;
            if (src.IsList) return Task.CompletedTask;
            return Inactive.Active.NavigateAsync(src.Path);
        }

        static string DefaultStart(IPlatform platform)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home)) return home;
            var drives = platform.Fs.Drives();
            return drives.Count > 0 ? drives[0].Root : "";
        }
    }
}
