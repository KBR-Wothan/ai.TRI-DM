using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Aitri.Controls
{
    /// <summary>
    /// Eine Spalte an ihrem Platz: linker Rand und Breite (geräteunabhängige Einheiten). <paramref name="Compact"/>: die schmale Stufe
    /// des Layouts (Datum kurz, Größe schmaler), siehe <see cref="FileColumns.Layout"/>.
    /// </summary>
    public readonly record struct ColumnSlot(string Id, double X, double Width, bool Compact = false);

    /// <summary>
    /// Text der Spalte „Fundstelle“ (<see cref="FileColumns.HitParts"/>): <paramref name="NoteLength"/> Zeichen Hinweis vorn (gedämpft),
    /// <paramref name="Marks"/> die Stellen des Suchbegriffs im ganzen Text (halbfett in Akzentfarbe).
    /// </summary>
    public sealed record HitText(string Text, int NoteLength, IReadOnlyList<(int Start, int Length)> Marks);

    /// <summary>
    /// Die Spalten der Dateiliste, gemeinsam für beide Panels und ihre Spaltenköpfe: welche gezeigt werden
    /// (<see cref="AppSettings.Columns"/>, Reihenfolge wie dort), wie breit sie sind (<see cref="SessionState.ColumnWidths"/>; das
    /// Wörterbuch wird an Ort und Stelle fortgeschrieben und mit der Sitzung gespeichert) und was in einer Zelle steht.
    /// "name" ist immer dabei und bekommt den Platz, den die übrigen (fest breiten) Spalten lassen. Listen-Tabs (Suchergebnis, flache Ansicht)
    /// haben eine eigene Instanz (<c>list</c>: <see cref="AppSettings.ListColumns"/>, dasselbe Breiten-Wörterbuch) mit den zusätzlichen
    /// Spalten „Ordner“ und „Fundstelle“. Läuft auf dem UI-Thread.
    /// </summary>
    public sealed class FileColumns
    {
        public const string Name = "name", Ext = "ext", Size = "size", Modified = "modified", Created = "created", Attributes = "attributes";
        /// <summary>Nur in Listen-Tabs: Ordner des Eintrags (relativ zum Ausgangsordner) und Fundstelle.</summary>
        public const string Folder = @"folder", Hit = @"hit";

        /// <summary>Alle Spalten der Ordner-Tabs (die Spaltenauswahl bietet diese an).</summary>
        public static readonly IReadOnlyList<string> All = [Name, Ext, Size, Modified, Created, Attributes];

        /// <summary>Alle Spalten der Listen-Tabs: <see cref="All"/>, „Ordner“, „Fundstelle“.</summary>
        public static readonly IReadOnlyList<string> ListAll = [.. All, Folder, Hit];

        /// <summary>Rechts frei für die Bildlaufleiste der Liste; Kopf und Liste rechnen gleich, damit die Spalten übereinander stehen.</summary>
        public const double ScrollBarReserve = 14;
        public const double MinNameWidth = 80, MinWidth = 24, MaxWidth = 1000;

        /// <summary>Breite des Namens, ab der das Layout nichts mehr verdichtet oder weglässt (schließt Häkchen und Symbol ein).</summary>
        public const double NameComfortWidth = 160;

        /// <summary>Schmale Stufe: Breite der Datumsspalten (Kurzdatum) und Höchstbreite der Größenspalte.</summary>
        public const double CompactDateWidth = 76, CompactSizeWidth = 64;

        static readonly IReadOnlyList<string> FolderHideOrder = [Attributes, Created, Ext, Size, Modified];
        // S4-R37: „Fundstelle“ ist der Zweck der Suche – sie fällt zuletzt weg (gibt es keine Fundstellen, wird sie gar nicht gelegt: dann ist
        // „Ordner“ die letzte)
        static readonly IReadOnlyList<string> ListHideOrder = [Attributes, Created, Ext, Size, Modified, Folder, Hit];

        static readonly Dictionary<string, double> Defaults = new()
        {
            [Ext] = 64, [Size] = 92, [Modified] = 124, [Created] = 124, [Attributes] = 56, [Folder] = 180, [Hit] = 240,
        };

        readonly IDictionary<string, double> _widths;
        readonly IReadOnlyList<string> _allowed;
        string[] _visible = [Name];

        /// <param name="list">Spalten der Listen-Tabs: auch „Ordner“ und „Fundstelle“, eigene Reihenfolge beim Weglassen.</param>
        public FileColumns(IEnumerable<string>? visible = null, IDictionary<string, double>? widths = null, bool list = false)
        {
            _widths = widths ?? new Dictionary<string, double>();
            IsList = list;
            _allowed = list ? ListAll : All;
            HideOrder = list ? ListHideOrder : FolderHideOrder;
            SetVisible(visible ?? (list ? new AppSettings().ListColumns : new AppSettings().Columns));
        }

        /// <summary>Die Spalten der Listen-Tabs.</summary>
        public bool IsList { get; }

        /// <summary>
        /// Reihenfolge, in der Spalten bei Platzmangel wegfallen: Ordner-Tabs zuerst Attribute, zuletzt Geändert; Listen zuerst Attribute,
        /// Erstellt, Endung, Größe, Geändert, dann Ordner, zuletzt Fundstelle (S4-R37; ohne Fundstellen ist Ordner die letzte).
        /// </summary>
        public IReadOnlyList<string> HideOrder { get; }

        /// <summary>Die gezeigten Spalten in ihrer Reihenfolge.</summary>
        public IReadOnlyList<string> Visible => _visible;

        /// <summary>Zählt jede Änderung (Auswahl oder Breite); Zeichner vergleichen damit ihre zwischengespeicherten Texte.</summary>
        public int Version { get; private set; }

        public event Action? Changed;

        /// <summary>Übernimmt die Auswahl: unbekannte (auch die der anderen Tab-Art) und doppelte Namen fallen weg, fehlt "name", kommt es nach vorn.</summary>
        public void SetVisible(IEnumerable<string> ids)
        {
            var list = new List<string>();
            foreach (string? raw in ids)
            {
                string id = (raw ?? "").Trim().ToLowerInvariant();
                if (_allowed.Contains(id) && !list.Contains(id)) list.Add(id);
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

        /// <summary>
        /// Spalten von links nach rechts für eine Gesamtbreite (abzüglich des Platzes der Bildlaufleiste). Der Name hat Vorrang:
        /// reicht der Platz nicht für <see cref="NameComfortWidth"/>, werden zuerst Datum und Größe schmaler (<see cref="ColumnSlot.Compact"/>),
        /// dann Spalten in <see cref="HideOrder"/> weggelassen (sie fehlen im Ergebnis); der Name bekommt den Rest, mindestens
        /// <see cref="MinNameWidth"/>. Ohne <paramref name="hits"/> (die Liste hat keine Fundstellen) wird „Fundstelle“ nicht gelegt, ohne
        /// <paramref name="folders"/> (Ordneransicht eines zip: alle Einträge in einem Ordner) „Ordner“ nicht.
        /// Gespeicherte Breiten und die Auswahl bleiben unverändert.
        /// </summary>
        public ColumnSlot[] Layout(double totalWidth, bool hits = true, bool folders = true)
        {
            double avail = Math.Max(0, totalWidth - ScrollBarReserve);
            var shown = new List<string>(_visible);
            if (!hits) shown.Remove(Hit);
            if (!folders) shown.Remove(Folder);
            bool compact = false;
            if (avail - FixedSum(shown, false) < NameComfortWidth)
            {
                compact = true;
                foreach (string id in HideOrder)
                {
                    if (avail - FixedSum(shown, true) >= NameComfortWidth) break;
                    shown.Remove(id);
                }
            }
            double nameWidth = Math.Max(MinNameWidth, avail - FixedSum(shown, compact));
            var slots = new ColumnSlot[shown.Count];
            double x = 0;
            for (int i = 0; i < slots.Length; i++)
            {
                string id = shown[i];
                double w = id == Name ? nameWidth : SlotWidth(id, compact);
                slots[i] = new ColumnSlot(id, x, w, compact && IsCompactable(id));
                x += w;
            }
            return slots;
        }

        static bool IsCompactable(string id) => id == Size || id == Modified || id == Created;

        double SlotWidth(string id, bool compact)
        {
            double w = WidthOf(id);
            if (!compact) return w;
            return id switch
            {
                Modified or Created => CompactDateWidth,
                Size => Math.Min(w, CompactSizeWidth),
                _ => w,
            };
        }

        double FixedSum(List<string> shown, bool compact)
        {
            double sum = 0;
            foreach (string id in shown)
                if (id != Name) sum += SlotWidth(id, compact);
            return sum;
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
            Folder => L.T("Ordner"),
            Hit => L.T("Fundstelle"),
            _ => id,
        };

        /// <summary>Sortierschlüssel der Spalte; null = nicht sortierbar (Attribute, Fundstelle).</summary>
        public static SortKey? SortKeyOf(string id) => id switch
        {
            Name => SortKey.Name,
            Ext => SortKey.Ext,
            Size => SortKey.Size,
            Modified => SortKey.Modified,
            Created => SortKey.Created,
            Folder => SortKey.Folder,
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
        /// "ext" ist tatsächlich gelegt): der Name einer Datei steht ohne ihre Endung da (Commander-Gewohnheit). <paramref name="compact"/>:
        /// Datumsangaben kurz (<see cref="Format.ShortDate"/>). „Ordner“: <see cref="FileItem.FolderText"/>; „Fundstelle“: <see cref="HitParts"/>.
        /// Ein verschlüsselter Eintrag eines zip (<see cref="FileItem.Encrypted"/>) hat <see cref="Locked"/> vor dem Namen.
        /// </summary>
        public static string CellText(FileItem item, string id, CultureInfo c, bool splitExt, bool compact = false)
        {
            if (item.IsParent) return id == Name ? ".." : "";
            FileEntry e = item.Entry;
            return id switch
            {
                Name => (item.Encrypted ? Locked : "") + (splitExt && item.Ext.Length > 0 ? e.Name.Substring(0, e.Name.Length - item.Ext.Length - 1) : e.Name),
                Ext => item.Ext,
                Size => e.IsDir ? FolderSizeText(item, c) : Format.Size(e.Size, c),
                Modified => compact ? Format.ShortDate(e.ModifiedUtc, c) : Format.Date(e.ModifiedUtc, c),
                Created => compact ? Format.ShortDate(e.CreatedUtc, c) : Format.Date(e.CreatedUtc, c),
                Attributes => AttributeText(e.Attributes),
                Folder => item.FolderText ?? "",
                Hit => HitParts(item)?.Text ?? "",
                _ => "",
            };
        }

        /// <summary>
        /// Größenzelle eines Ordners: "&lt;Ordner&gt;", solange sie nicht berechnet ist; „…“, solange sie berechnet wird oder wartet; danach die
        /// Größe, „mind. …“ wenn ein Unterordner nicht lesbar war (<see cref="FolderSize.AtLeast"/>).
        /// </summary>
        static string FolderSizeText(FileItem item, CultureInfo c)
        {
            if (item.DirSize is not { } size) return item.DirSizePending ? "…" : L.T("<Ordner>");
            string text = Format.Size(size.Bytes, c);
            return size.AtLeast ? L.F("mind. {0}", text) : text;
        }

        /// <summary>Vor dem Namen eines verschlüsselten Eintrags (Schloss und Leerzeichen).</summary>
        public const string Locked = "\U0001F512 ";

        /// <summary>
        /// Hinweis beim Zeigen auf eine Zeile (Tooltip der Liste): „verschlüsselt“ bei einem verschlüsselten zip-Eintrag; bei einem Ordner mit
        /// berechneter Größe die Zahl der Dateien (und, wenn ein Unterordner nicht lesbar war, welcher); sonst null.
        /// </summary>
        public static string? TipOf(FileItem? item)
        {
            if (item is not { IsParent: false }) return null;
            if (item.Encrypted) return L.T("verschlüsselt");
            if (item is not { Entry.IsDir: true, DirSize: { } size }) return null;
            string files = L.F("Dateien: {0}", size.Files.ToString("N0", Culture));
            return size.Problem is { Length: > 0 } problem ? files + "\n" + problem : files;
        }

        /// <summary>
        /// Die Spalte „Fundstelle“: vorn der Hinweis des Eintrags (z. B. „Ort nicht erreichbar“), dann „Seite {0}: “ (ohne Seitenzahl nicht)
        /// und der Ausschnitt; die Stellen des Suchbegriffs auf den ganzen Text umgerechnet. Null ohne Fundstelle und Hinweis.
        /// (Ausgeschrieben statt „S. {0}: “: tools\lang.ps1 sammelt nur Texte mit zwei Buchstaben in Folge – „S.“ bliebe im Englischen stehen.)
        /// </summary>
        public static HitText? HitParts(FileItem item)
        {
            if (item.Hit == null && string.IsNullOrEmpty(item.Note)) return null;
            string note = item.Note ?? "";
            string head = note.Length > 0 && item.Hit != null ? note + " " : note;
            if (item.Hit is not { } hit) return new HitText(head, note.Length, []);
            string page = hit.Page is { } p ? L.F("Seite {0}: ", p) : "";
            int offset = head.Length + page.Length;
            var marks = new List<(int Start, int Length)>(hit.Marks.Count);
            foreach ((int start, int length) in hit.Marks)
            {
                // nur Stellen, die im Ausschnitt liegen
                if (start < 0 || length <= 0 || start + length > hit.Text.Length) continue;
                marks.Add((offset + start, length));
            }
            return new HitText(head + page + hit.Text, note.Length, marks);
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
