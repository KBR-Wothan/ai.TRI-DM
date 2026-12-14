using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Aitri.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Aitri.Dialogs
{
    /// <summary>Ein Eintrag des Laufwerksmenüs; <c>Path</c> null bei Hinweisen und Überschriften (nicht wählbar).</summary>
    public sealed record DriveMenuEntry(string? Path, string Text, bool Selectable);

    /// <summary>
    /// Laufwerksmenü (Alt+F1 / Alt+F2) am jeweiligen Panel: Laufwerke mit Bezeichnung und freiem Platz, dann Netzlaufwerke, danach
    /// Favoriten. Erscheint sofort; die Laufwerke werden im Hintergrund gelesen (ein getrenntes Netzlaufwerk kann dauern) und stehen bis
    /// dahin als „…“ da. Einen Laufwerksbuchstaben tippen wählt das Laufwerk (auch schon vor dem Laden), ↑/↓ wählen, Enter (oder Klick)
    /// liefert den Ordner, Esc schließt.
    /// </summary>
    public partial class DriveMenu : Overlay
    {
        /// <summary>Leichte Auswahl am Ort: das Fenster bleibt hell.</summary>
        public override bool DimsBackground => false;

        const string Loading = "…";

        /// <summary>Eine Zeile: Eintrag, Haupttext, Nebentext (gedämpft, rechts).</summary>
        sealed record Line(DriveMenuEntry Entry, string Main, string Detail, bool Network = false);

        readonly List<DriveMenuEntry> _entries = new();
        readonly List<Line> _favorites = new();
        List<Line>? _drives;   // null: noch nicht gelesen
        string? _error;
        char? _pendingLetter;
        bool _moved;           // die Auswahl wurde per Taste bewegt

        public DriveMenu()
        {
            InitializeComponent();
            List.RowClicked += Choose;
        }

        /// <param name="keyLabel">Anzeige der Favoritentaste (1–9), z. B. "Alt+3"; null, wenn der Befehl keine Taste hat.</param>
        public DriveMenu(IFileSystem fs, Favorites favorites, Func<int, string?> keyLabel) : this()
        {
            foreach (Favorite f in favorites.Items)
            {
                if (string.IsNullOrWhiteSpace(f.Path)) continue;
                string main = "★ " + (f.Name.Length > 0 ? f.Name : f.Path);
                string detail = f.Key is int k && keyLabel(k) is { } key ? f.Path + "  " + key : f.Path;
                _favorites.Add(new Line(new DriveMenuEntry(f.Path, main + "  " + detail, true), main, detail));
            }
            Rebuild();
            _ = LoadAsync(fs);
        }

        // für Tests
        internal IReadOnlyList<DriveMenuEntry> Entries => _entries;
        internal int SelectedIndex => List.SelectedIndex;
        internal string? SelectedPath => List.SelectedIndex >= 0 ? _entries[List.SelectedIndex].Path : null;

        /// <summary>Laufwerke im Hintergrund lesen (nie auf dem UI-Thread); ist das Menü inzwischen zu, verfallen sie.</summary>
        async Task LoadAsync(IFileSystem fs)
        {
            IReadOnlyList<DriveEntry> drives;
            try
            {
                drives = await Task.Run(fs.Drives);
            }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: das Menü zeigt den Grund und bleibt für die Favoriten bedienbar
                Trace.TraceWarning("DriveMenu: " + ex.GetType().Name + ": " + ex.Message);
                drives = Array.Empty<DriveEntry>();
                _error = ex.Message;
            }
            if (IsClosed) return;

            _drives = drives.Where(d => d.Kind != DriveKind.Network).Concat(drives.Where(d => d.Kind == DriveKind.Network))
                .Select(DriveLine).ToList();
            string? keep = _moved ? SelectedPath : null;   // einen selbst gewählten Favoriten nicht wegnehmen
            char? letter = _pendingLetter;
            _pendingLetter = null;
            Rebuild();
            if (letter is char c && SelectLetter(c)) return;
            if (keep != null) List.Select(_entries.FindIndex(e => e.Path == keep));
        }

        static Line DriveLine(DriveEntry d)
        {
            string root = d.Root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (root.Length == 0) root = d.Root;
            string main = d.Label.Length > 0 ? root + "  " + d.Label : root;
            string detail = d.Total > 0 ? L.F("{0} frei", Format.Size(d.Free, FileColumns.Culture)) : L.T("nicht bereit");
            return new Line(new DriveMenuEntry(d.Root, main + "  " + detail, true), main, detail, d.Kind == DriveKind.Network);
        }

        /// <summary>Baut die Zeilen neu: Laufwerke (bis dahin „…“), Netzlaufwerke, Favoriten – die beiden letzten mit Überschrift.</summary>
        void Rebuild()
        {
            var lines = new List<Line>();
            void Info(string text) => lines.Add(new Line(new DriveMenuEntry(null, text, false), text, ""));

            if (_drives == null) Info(Loading);
            else
            {
                lines.AddRange(_drives.Where(d => !d.Network));
                if (_drives.Any(d => d.Network)) Info(L.T("Netzlaufwerke"));
                lines.AddRange(_drives.Where(d => d.Network));
                if (_error != null) Info(_error);
                else if (_drives.Count == 0) Info(L.T("(keine Laufwerke)"));
            }
            if (_favorites.Count > 0) Info(L.T("Favoriten"));
            lines.AddRange(_favorites);

            _entries.Clear();
            _entries.AddRange(lines.Select(l => l.Entry));
            List.SetRows(lines.Select(l => (Row(l), l.Entry.Selectable)).ToList(), 0);
        }

        static Control Row(Line l)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var main = new TextBlock { Text = l.Main, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            if (!l.Entry.Selectable) main.Classes.Add("muted");
            grid.Children.Add(main);
            if (l.Detail.Length > 0)
            {
                var detail = new TextBlock { Text = l.Detail, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                detail.Classes.Add("muted");
                Grid.SetColumn(detail, 1);
                grid.Children.Add(detail);
            }
            return grid;
        }

        /// <summary>Wählt das (erste) Laufwerk mit diesem Buchstaben; false, wenn es keines gibt oder die Laufwerke noch fehlen.</summary>
        bool SelectLetter(char letter)
        {
            if (_drives == null) return false;
            foreach (Line d in _drives)
                if (d.Entry.Path is { Length: > 0 } p && char.ToUpperInvariant(p[0]) == char.ToUpperInvariant(letter))
                {
                    List.Select(_entries.IndexOf(d.Entry));
                    return true;
                }
            return false;
        }

        protected override void OnTextInput(TextInputEventArgs e)
        {
            base.OnTextInput(e);
            if (e.Handled || e.Text is not { Length: 1 } t || !char.IsLetter(t[0])) return;
            if (!SelectLetter(t[0]) && _drives == null) _pendingLetter = t[0];   // gilt, sobald die Laufwerke da sind
            e.Handled = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
            switch (e.Key)
            {
                case Key.Down: List.Move(1); break;
                case Key.Up: List.Move(-1); break;
                case Key.PageDown: List.Page(1); break;
                case Key.PageUp: List.Page(-1); break;
                case Key.Home: List.Select(0); break;
                case Key.End: List.Select(List.Count - 1); break;
                case Key.Enter: Choose(List.SelectedIndex); break;
                default: return;
            }
            _moved = true;
            e.Handled = true;
        }

        void Choose(int i)
        {
            if (i >= 0 && i < _entries.Count && _entries[i] is { Selectable: true, Path: { } path }) Close(path);
        }
    }
}
