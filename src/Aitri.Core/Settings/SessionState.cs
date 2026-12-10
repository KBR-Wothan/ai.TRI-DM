using System;
using System.Collections.Generic;

namespace Aitri
{
    public sealed class TabState
    {
        public string Path = "";
        public SortKey Sort;
        public bool Descending;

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