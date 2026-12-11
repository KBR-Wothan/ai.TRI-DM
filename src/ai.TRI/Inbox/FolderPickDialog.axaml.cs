using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Aitri.Dialogs;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Aitri.Inbox
{
    /// <summary>Ergebnis der Ordnerauswahl: Ordner relativ zur Archivwurzel (Trennzeichen des Systems) und ob er neu ist (★).</summary>
    public sealed record FolderChoice(string Folder, bool IsNew);

    /// <summary>
    /// Ordnerauswahl der Vorschlagsliste (Strg+O, Konzept 5.8): die Ordner unter der Archivwurzel aus dem Archivbestand ohne ausgeschlossene
    /// (<see cref="ArchiveIndex.TargetFolders"/>), in dessen Reihenfolge. Lostippen filtert (jedes Wort muss im Pfad vorkommen, ohne Groß-/Kleinschreibung);
    /// ist der getippte Text kein vorhandener Ordner, steht „★ Neuer Ordner „…““ als Vorschlag darunter (allein, wenn nichts passt) – angelegt wird
    /// er erst mit der Freigabe, geprüft (eine neue Ebene unter einem vorhandenen Ordner) von der Vorschlagsliste. ↑/↓, Bild↑/Bild↓ wählen,
    /// Eingabe (oder Klick) übernimmt, Esc bricht ab. Ergebnis: <see cref="FolderChoice"/>, null = abgebrochen. Braucht kein Dateisystem.
    /// </summary>
    public partial class FolderPickDialog : Overlay
    {
        const string Star = "★";
        /// <summary>So viele Treffer zeigt die Liste höchstens (große Archive).</summary>
        const int MaxRows = 300;

        IReadOnlyList<string> _folders = [];
        StringComparer _names = StringComparer.OrdinalIgnoreCase;
        readonly List<FolderChoice> _choices = new();

        public FolderPickDialog()
        {
            InitializeComponent();
            FilterBox.AddHandler(KeyDownEvent, OnFilterKeyDown, RoutingStrategies.Tunnel);
            FilterBox.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty) Refresh(null);
            };
            List.RowClicked += Choose;
        }

        /// <param name="folders">Ordner relativ zur Wurzel (aus dem Archivbestand, ohne ausgeschlossene).</param>
        /// <param name="current">Der jetzige Ordner der Zeile (gewählt, wenn er in der Liste steht).</param>
        /// <param name="names">Vergleich von Namen wie das Dateisystem.</param>
        public FolderPickDialog(IReadOnlyList<string> folders, string current, StringComparer names) : this()
        {
            _folders = folders;
            _names = names;
            Refresh(current);
        }

        // für Tests
        internal IReadOnlyList<FolderChoice> Choices => _choices;
        internal int SelectedIndex => List.SelectedIndex;
        internal TextBox Filter => FilterBox;

        public override void FocusInitial() => FilterBox.Focus(NavigationMethod.Tab);

        /// <summary>Der getippte Ordner: Trenner vereinheitlicht, ohne Leerzeichen und Trenner am Rand; "" ohne Eingabe.</summary>
        string Typed()
        {
            string t = (FilterBox.Text ?? "").Trim().Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            return t.Trim(Path.DirectorySeparatorChar, ' ');
        }

        /// <summary>Filtert neu und wählt <paramref name="select"/> (sonst den ersten Treffer).</summary>
        void Refresh(string? select)
        {
            string typed = Typed();
            string[] words = (FilterBox.Text ?? "").Split([' ', '/', '\\'], StringSplitOptions.RemoveEmptyEntries);
            _choices.Clear();
            foreach (string f in _folders)
            {
                if (words.All(w => f.Contains(w, StringComparison.CurrentCultureIgnoreCase))) _choices.Add(new FolderChoice(f, false));
                if (_choices.Count >= MaxRows) break;
            }
            if (typed.Length > 0 && !_folders.Any(f => _names.Equals(f, typed))) _choices.Add(new FolderChoice(typed, true));
            List.SetRows(_choices.Select(c => (Row(c), true)).ToList(), 0);
            int at = select == null ? -1 : _choices.FindIndex(c => !c.IsNew && _names.Equals(c.Folder, select));
            if (at >= 0) List.Select(at);
            NoMatch.Text = _folders.Count == 0 ? L.T("Der Archivbestand kennt noch keine Ordner.") : L.T("Keine Treffer");
            NoMatch.IsVisible = _choices.Count == 0;
        }

        static Control Row(FolderChoice c)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("22,*") };
            grid.Children.Add(new TextBlock { Text = c.IsNew ? Star : "", VerticalAlignment = VerticalAlignment.Center });
            var text = new TextBlock
            {
                Text = c.IsNew ? L.F("Neuer Ordner „{0}“", c.Folder) : c.Folder,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 2),
            };
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            return grid;
        }

        void OnFilterKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            switch (e.Key)
            {
                case Key.Down: List.Move(1); break;
                case Key.Up: List.Move(-1); break;
                case Key.PageDown: List.Page(1); break;
                case Key.PageUp: List.Page(-1); break;
                case Key.Enter:
                    // getippter Text ist schon da, auch wenn die Liste noch nicht nachgezogen hat
                    int keep = List.SelectedIndex;
                    if (keep < 0 || keep >= _choices.Count) Refresh(null);
                    Choose(List.SelectedIndex);
                    break;
                case Key.Escape: Cancel(); break;
                default: return;
            }
            e.Handled = true;
        }

        void Choose(int i)
        {
            if (i >= 0 && i < _choices.Count) Close(_choices[i]);
        }
    }
}
