using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Schnellsprung (Strg+G) als Überlagerung oben in der Fenstermitte: Teile eines Ordnernamens tippen, Treffer nach
    /// <see cref="QuickJump.Rank"/> mit hervorgehobenen Suchteilen, Favoriten mit Stern. Enter (oder Klick) liefert den Ordner, Entf
    /// entfernt den gewählten Eintrag aus dem Besuchsverlauf (am Ende des Suchtexts; mitten darin löscht Entf wie gewohnt ein Zeichen,
    /// Umschalt+Entf entfernt immer), Esc schließt.
    /// </summary>
    public partial class QuickJumpDialog : Overlay
    {
        /// <summary>Leichte Auswahl am Ort: das Fenster bleibt hell.</summary>
        public override bool DimsBackground => false;

        public const int MaxHits = 50;
        const string Star = "★";

        VisitStore _visits = new();
        Favorites _favorites = new();
        Func<DateTime> _now = () => DateTime.UtcNow;
        string? _favoritesKey;
        IReadOnlyList<JumpHit> _hits = Array.Empty<JumpHit>();
        readonly List<TextBlock> _paths = new(), _stars = new();

        public QuickJumpDialog()
        {
            InitializeComponent();
            Query.AddHandler(KeyDownEvent, OnQueryKeyDown, RoutingStrategies.Tunnel);
            Query.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty) Refresh(0);
            };
            List.RowClicked += Choose;
        }

        public QuickJumpDialog(VisitStore visits, Favorites favorites, Func<DateTime> nowUtc, string? favoritesKey = null) : this()
        {
            _favoritesKey = favoritesKey;
            _visits = visits;
            _favorites = favorites;
            _now = nowUtc;
            Refresh(0);
        }

        // für Tests
        internal IReadOnlyList<JumpHit> Hits => _hits;
        internal int SelectedIndex => List.SelectedIndex;
        internal TextBox QueryBox => Query;
        internal TextBlock PathBlock(int i) => _paths[i];
        internal string StarText(int i) => _stars[i].Text ?? "";

        public override void FocusInitial() => Query.Focus(NavigationMethod.Tab);

        void Refresh(int select)
        {
            string query = Query.Text ?? "";
            _hits = QuickJump.Rank(query, _visits, _favorites, _now(), MaxHits);
            string[] tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            _paths.Clear();
            _stars.Clear();
            List.SetRows(_hits.Select(h => (Row(h, tokens), true)).ToList(), select);
            NoMatch.Text = _visits.All.Count == 0 && _favorites.Items.Count == 0 ? EmptyHint.QuickJumpEmpty(_favoritesKey) : L.T("Keine Treffer");
            NoMatch.IsVisible = _hits.Count == 0;
        }

        Control Row(JumpHit hit, string[] tokens)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("22,*,Auto") };
            var star = new TextBlock { Text = hit.IsFavorite ? Star : "", VerticalAlignment = VerticalAlignment.Center };
            var path = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            Highlight(path, hit.Path, tokens);
            Grid.SetColumn(path, 1);
            grid.Children.Add(star);
            grid.Children.Add(path);
            if (hit.IsFavorite && _favorites.ByPath(hit.Path) is { } fav && fav.Name.Length > 0)
            {
                var name = new TextBlock { Text = fav.Name, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                name.Classes.Add("muted");
                Grid.SetColumn(name, 2);
                grid.Children.Add(name);
            }
            _stars.Add(star);
            _paths.Add(path);
            return grid;
        }

        /// <summary>Der Pfad als Folge von Abschnitten; Stellen, an denen ein Suchwort steht (ohne Groß-/Kleinschreibung), fett.</summary>
        static void Highlight(TextBlock block, string text, string[] tokens)
        {
            var hit = new bool[text.Length];
            foreach (string t in tokens)
                for (int at = text.IndexOf(t, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(t, at + 1, StringComparison.OrdinalIgnoreCase))
                    Array.Fill(hit, true, at, t.Length);
            var inlines = new InlineCollection();
            for (int start = 0; start < text.Length;)
            {
                int end = start;
                while (end < text.Length && hit[end] == hit[start]) end++;
                var run = new Run(text.Substring(start, end - start));
                if (hit[start]) run.FontWeight = FontWeight.Bold;
                inlines.Add(run);
                start = end;
            }
            block.Inlines = inlines;
        }

        void OnQueryKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Delete && (e.KeyModifiers == KeyModifiers.Shift || (e.KeyModifiers == KeyModifiers.None && CaretAtEnd())))
            {
                RemoveSelected();
                e.Handled = true;
                return;
            }
            if (e.KeyModifiers != KeyModifiers.None) return;
            switch (e.Key)
            {
                case Key.Down: List.Move(1); break;
                case Key.Up: List.Move(-1); break;
                case Key.PageDown: List.Page(1); break;
                case Key.PageUp: List.Page(-1); break;
                case Key.Enter: Choose(List.SelectedIndex); break;
                case Key.Escape: Cancel(); break;
                default: return;
            }
            e.Handled = true;
        }

        /// <summary>Entf hätte im Suchfeld nichts zu löschen (Einfügemarke am Ende, nichts markiert).</summary>
        bool CaretAtEnd() => Query.SelectionStart == Query.SelectionEnd && Query.CaretIndex >= (Query.Text?.Length ?? 0);

        void RemoveSelected()
        {
            int i = List.SelectedIndex;
            if (i < 0 || i >= _hits.Count) return;
            _visits.Remove(_hits[i].Path);   // ein Favorit bleibt (nur sein Besuch ist weg)
            Refresh(i);
        }

        void Choose(int i)
        {
            if (i >= 0 && i < _hits.Count) Close(_hits[i].Path);
        }
    }
}
