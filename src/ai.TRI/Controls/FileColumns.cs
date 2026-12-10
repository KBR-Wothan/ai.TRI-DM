using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Aitri.Controls
{
    /// <summary>Eine Spalte an ihrem Platz: linker Rand und Breite (geräteunabhängige Einheiten).</summary>
    public readonly record struct ColumnSlot(string Id, double X, double Width);

    /// <summary>
    /// Die Spalten der Dateiliste, gemeinsam für beide Panels und ihre Spaltenköpfe: welche gezeigt werden
    /// (<see cref="AppSettings.Columns"/>, Reihenfolge wie dort), wie breit sie sind (<see cref="SessionState.ColumnWidths"/>; das
    /// Wörterbuch wird an Ort und Stelle fortgeschrieben und mit der Sitzung gespeichert) und was in einer Zelle steht.
    /// "name" ist immer dabei und bekommt den Platz, den die übrigen (fest breiten) Spalten lassen. Läuft auf dem UI-Thread.
    /// </summary>
    public sealed class FileColumns
    {
        public const string Name = "name", Ext = "ext", Size = "size", Modified = "modified", Created = "created", Attributes = "attributes";

        /// <summary>Alle Spalten, die es gibt (die Spaltenauswahl bietet diese an).</summary>
        public static readonly IReadOnlyList<string> All = [Name, Ext, Size, Modified, Created, Attributes];

        /// <summary>Rechts frei für die Bildlaufleiste der Liste; Kopf und Liste rechnen gleich, damit die Spalten übereinander stehen.</summary>
        public const double ScrollBarReserve = 14;
        public const double MinNameWidth = 80, MinWidth = 24, MaxWidth = 1000;

        static readonly Dictionary<string, double> Defaults = new()
        {
            [Ext] = 64, [Size] = 92, [Modified] = 124, [Created] = 124, [Attributes] = 56,
        };

        readonly IDictionary<string, double> _widths;
        string[] _visible = [Name];

        public FileColumns(IEnumerable<string>? visible = null, IDictionary<string, double>? widths = null)
        {
            _widths = widths ?? new Dictionary<string, double>();
            SetVisible(visible ?? new AppSettings().Columns);
        }

        /// <summary>Die gezeigten Spalten in ihrer Reihenfolge.</summary>
        public IReadOnlyList<string> Visible => _visible;

        /// <summary>Zählt jede Änderung (Auswahl oder Breite); Zeichner vergleichen damit ihre zwischengespeicherten Texte.</summary>
        public int Version { get; private set; }

        public event Action? Changed;

        /// <summary>Übernimmt die Auswahl: unbekannte und doppelte Namen fallen weg, fehlt "name", kommt es nach vorn.</summary>
        public void SetVisible(IEnumerable<string> ids)
        {
            var list = new List<string>();
            foreach (string? raw in ids)
            {
                string id = (raw ?? "").Trim().ToLowerInvariant();
                if (All.Contains(id) && !list.Contains(id)) list.Add(id);
            }
            if (!list.Contains(Name)) list.Insert(0, Name);
            if (list.SequenceEqual(_visible)) return;
            _visible = list.ToArray();
            Bump();
        }

        /// <summary>Breite einer festen Spalte; bei "name" die Mindestbreite (sie füllt den Rest).</summary>
        public double WidthOf(string id)
        {
            if (id == Name) return MinNameWidth;
            if (_widths.TryGetValue(id, out double w) && double.IsFinite(w) && w >= MinWidth) return Math.Min(w, MaxWidth);
            return Defaults.TryGetValue(id, out double d) ? d : 80;
        }

        /// <summary>Setzt die Breite einer festen Spalte (begrenzt auf <see cref="MinWidth"/> … <see cref="MaxWidth"/>); "name" lässt sich nicht setzen.</summary>
        public void SetWidth(string id, double width)
        {
            if (id == Name || !Defaults.ContainsKey(id) || !double.IsFinite(width)) return;
            width = Math.Round(Math.Clamp(width, MinWidth, MaxWidth));
            if (_widths.TryGetValue(id, out double old) && old == width) return;
            _widths[id] = width;
            Bump();
        }

        /// <summary>Spalten von links nach rechts für eine Gesamtbreite (abzüglich des Platzes der Bildlaufleiste).</summary>
        public ColumnSlot[] Layout(double totalWidth)
        {
            double avail = Math.Max(0, totalWidth - ScrollBarReserve);
            double fixedSum = 0;
            foreach (string id in _visible)
                if (id != Name) fixedSum += WidthOf(id);
            double nameWidth = Math.Max(MinNameWidth, avail - fixedSum);
            var slots = new ColumnSlot[_visible.Length];
            double x = 0;
            for (int i = 0; i < _visible.Length; i++)
            {
                string id = _visible[i];
                double w = id == Name ? nameWidth : WidthOf(id);
                slots[i] = new ColumnSlot(id, x, w);
                x += w;
            }
            return slots;
        }

        void Bump()
        {
            Version++;
            Changed?.Invoke();
        }

        // ---- Inhalt ----

        /// <summary>Überschrift (übersetzt).</summary>
        public static string Title(string id) => id switch
        {
            Name => L.T("Name"),
            Ext => L.T("Endung"),
            Size => L.T("Größe"),
            Modified => L.T("Geändert"),
            Created => L.T("Erstellt"),
            Attributes => L.T("Attribute"),
            _ => id,
        };

        /// <summary>Sortierschlüssel der Spalte; null = nicht sortierbar (Attribute).</summary>
        public static SortKey? SortKeyOf(string id) => id switch
        {
            Name => SortKey.Name,
            Ext => SortKey.Ext,
            Size => SortKey.Size,
            Modified => SortKey.Modified,
            Created => SortKey.Created,
            _ => null,
        };

        public static bool IsRightAligned(string id) => id == Size;

        /// <summary>Kultur für Größen und Datumsangaben: die des Systems, wenn sie zur Sprache des Programms passt, sonst die der Sprache.</summary>
        public static CultureInfo Culture
        {
            get
            {
                CultureInfo c = CultureInfo.CurrentCulture;
                if (c.TwoLetterISOLanguageName == L.Current) return c;
                try { return CultureInfo.GetCultureInfo(L.Current); }
                catch (CultureNotFoundException) { return CultureInfo.InvariantCulture; }
            }
        }

        /// <summary>
        /// Text einer Zelle. Ordner zeigen "&lt;Ordner&gt;" als Größe, ".." nur seinen Namen. <paramref name="splitExt"/> (die Spalte
        /// "ext" wird gezeigt): der Name einer Datei steht ohne ihre Endung da (Commander-Gewohnheit).
        /// </summary>
        public static string CellText(FileItem item, string id, CultureInfo c, bool splitExt)
        {
            if (item.IsParent) return id == Name ? ".." : "";
            FileEntry e = item.Entry;
            return id switch
            {
                Name => splitExt && item.Ext.Length > 0 ? e.Name.Substring(0, e.Name.Length - item.Ext.Length - 1) : e.Name,
                Ext => item.Ext,
                Size => e.IsDir ? L.T("<Ordner>") : Format.Size(e.Size, c),
                Modified => Format.Date(e.ModifiedUtc, c),
                Created => Format.Date(e.CreatedUtc, c),
                Attributes => AttributeText(e.Attributes),
                _ => "",
            };
        }

        /// <summary>"rahs" mit "-" für nicht gesetzte: schreibgeschützt, Archiv, versteckt, System.</summary>
        static string AttributeText(FileAttributes a) => string.Create(4, a, (span, v) =>
        {
            span[0] = (v & FileAttributes.ReadOnly) != 0 ? 'r' : '-';
            span[1] = (v & FileAttributes.Archive) != 0 ? 'a' : '-';
            span[2] = (v & FileAttributes.Hidden) != 0 ? 'h' : '-';
            span[3] = (v & FileAttributes.System) != 0 ? 's' : '-';
        });
    }
}
