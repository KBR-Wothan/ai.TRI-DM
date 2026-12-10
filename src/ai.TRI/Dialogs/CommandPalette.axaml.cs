using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Aitri.Dialogs
{
    /// <summary>Ein Befehl in der Palette: Name und Kategorie übersetzt, Tastenkürzel in der Anzeige der eingestellten Sprache.</summary>
    public sealed record PaletteItem(string Id, string Name, string Category, string Shortcut);

    /// <summary>
    /// Antwort der KI-Anbindung der Palette: der geprüfte Plan – oder keiner, dann mit der Meldung, die der Nutzer schon in der Meldungszeile
    /// sieht (Ablehnung, unbrauchbare Antwort, Netz …), bzw. ohne Meldung, wenn nichts gesendet wurde (Rückfrage abgebrochen, abgebrochen).
    /// </summary>
    public sealed record PaletteKiAnswer(PalettePlan? Plan, string? Problem);

    /// <summary>
    /// Befehlspalette (Strg+P) als Überlagerung oben in der Fenstermitte. Zeigt nur die Befehle, die beim Öffnen ausführbar sind; Tippen
    /// sucht unscharf im Namen (<see cref="FuzzyMatch"/>), ↑/↓/Bild↑/Bild↓ wählen, Enter (oder Klick) liefert die Kennung des Befehls,
    /// Esc schließt. Ausgeführt wird vom Aufrufer über die Registry.
    /// <para>
    /// Mit KI (nur wenn der Aufrufer eine Anbindung mitgibt, also die Funktion eingerichtet ist): Hat der Text keinen guten Treffer (der beste
    /// schlechter als ein Präfixtreffer je Wort) oder beginnt er mit „?“, steht als letzte Zeile „Mit KI: „Text““ (mit „?“ nur sie). Enter
    /// darauf fragt im Hintergrund; die Palette zeigt solange den Wartehinweis, Esc schließt sie und bricht die Anfrage ab, Weitertippen
    /// bricht nur die Anfrage ab (nichts Getipptes geht verloren). Die Antwort erscheint als Vorschauzeile mit der Zusammenfassung des
    /// geprüften Plans; erst Enter darauf liefert den <see cref="PalettePlan"/> als Ergebnis – ausgeführt wird vom Aufrufer. Eine Ablehnung
    /// oder unbrauchbare Antwort steht als Meldung über der Liste; ausgeführt wird nichts.
    /// </para>
    /// </summary>
    public partial class CommandPalette : Overlay
    {
        const string ErrorClass = "error", MutedClass = "muted";

        IReadOnlyList<PaletteItem> _all = Array.Empty<PaletteItem>();
        IReadOnlyList<string> _recent = Array.Empty<string>();
        List<PaletteItem> _shown = new();
        Func<string, CancellationToken, Task<PaletteKiAnswer>>? _ki;
        string? _kiSentence;                 // Satz der KI-Zeile; null = keine KI-Zeile
        CancellationTokenSource? _kiRun;     // laufende Anfrage; null = keine
        PalettePlan? _preview;               // Antwort der KI, bis Enter oder eine Änderung des Texts
        string? _problem;                    // Meldung zur letzten Anfrage, bis zur nächsten Änderung des Texts

        public CommandPalette()
        {
            InitializeComponent();
            Query.AddHandler(KeyDownEvent, OnQueryKeyDown, RoutingStrategies.Tunnel);
            Query.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty) OnQueryChanged();
            };
            List.RowClicked += Choose;
        }

        /// <param name="available">Die jetzt ausführbaren Befehle der Palette, in der Reihenfolge der Registrierung.</param>
        /// <param name="recent">Zuletzt benutzte Befehle, der neueste zuerst (<see cref="CommandRegistry.Recent"/>).</param>
        /// <param name="ki">
        /// Anbindung an die KI (null = keine KI-Zeile): sendet den Satz und liefert den geprüften Plan; vom UI-Thread, abbrechbar.
        /// </param>
        public CommandPalette(IReadOnlyList<PaletteItem> available, IReadOnlyList<string> recent,
            Func<string, CancellationToken, Task<PaletteKiAnswer>>? ki = null) : this()
        {
            _all = available;
            _recent = recent;
            _ki = ki;
            Refresh();
        }

        // für Tests
        internal IReadOnlyList<PaletteItem> Items => _shown;
        internal int SelectedIndex => List.SelectedIndex;
        internal int RowCount => List.Count;
        internal TextBox QueryBox => Query;
        internal string? KiRowText => _kiRun == null && _preview == null && _kiSentence != null ? KiLabel(_kiSentence) : null;
        internal bool IsWaiting => _kiRun != null;
        internal PalettePlan? Preview => _preview;
        internal string? PreviewText => _preview == null ? null : PreviewLabel(_preview);
        internal string? NoteText => KiNote.IsVisible ? KiNote.Text : null;
        internal bool NoteIsError => KiNote.Classes.Contains(ErrorClass);

        public override void FocusInitial() => Query.Focus(NavigationMethod.Tab);

        /// <summary>
        /// Leere Eingabe: zuletzt benutzte (neueste zuerst), dann alle übrigen in ihrer Reihenfolge. Sonst nur Treffer, beste zuerst; bei
        /// gleicher Wertung zuerst die zuletzt benutzten (neueste zuerst), dann nach Name.
        /// </summary>
        internal static List<PaletteItem> Filter(IReadOnlyList<PaletteItem> all, string query, IReadOnlyList<string> recent)
        {
            int Rank(string id)
            {
                for (int i = 0; i < recent.Count; i++)
                    if (recent[i] == id) return i;
                return int.MaxValue;
            }

            if (string.IsNullOrWhiteSpace(query)) return all.OrderBy(p => Rank(p.Id)).ToList();   // stabil: der Rest bleibt in Reihenfolge
            var byName = StringComparer.Create(FileColumns.Culture, ignoreCase: true);
            return all
                .Select(p => (Item: p, Score: FuzzyMatch.Score(query, p.Name)))
                .Where(h => h.Score != null)
                .OrderByDescending(h => h.Score)
                .ThenBy(h => Rank(h.Item.Id))
                .ThenBy(h => h.Item.Name, byName)
                .Select(h => h.Item)
                .ToList();
        }

        /// <summary>Der Text hat sich geändert: eine laufende Anfrage, ihre Vorschau und Meldung gelten nicht mehr.</summary>
        void OnQueryChanged()
        {
            CancelKi();
            _preview = null;
            _problem = null;
            Refresh();
        }

        void Refresh()
        {
            KiNote.IsVisible = false;
            if (_kiRun != null)
            {
                List.SetRows(Array.Empty<(Control, bool)>(), 0);
                NoMatch.IsVisible = false;
                ShowNote(L.T("Warte auf die KI … – Esc bricht ab"), error: false);
                return;
            }
            if (_preview is { } plan)
            {
                List.SetRows([(PreviewRow(plan), true)], 0);
                NoMatch.IsVisible = false;
                return;
            }

            string query = Query.Text ?? "";
            bool forced = _ki != null && query.TrimStart().StartsWith('?');   // „?“ am Anfang: nur die KI
            _shown = forced ? new List<PaletteItem>() : Filter(_all, query, _recent);
            _kiSentence = KiSentence(query, forced);
            var rows = _shown.Select(p => (Row(p), true)).ToList();
            if (_kiSentence != null) rows.Add((KiRow(_kiSentence), true));
            List.SetRows(rows, 0);
            NoMatch.IsVisible = _shown.Count == 0 && !forced;
            if (_problem != null) ShowNote(_problem, error: true);
        }

        /// <summary>Satz für die KI-Zeile oder null: nur mit KI, nicht leer, und nur ohne guten Treffer (oder mit „?“).</summary>
        string? KiSentence(string query, bool forced)
        {
            if (_ki == null) return null;
            string sentence = PaletteTranslator.Sentence(query);
            if (sentence.Length == 0) return null;
            if (!forced && _shown.Count > 0 && FuzzyMatch.Score(query, _shown[0].Name) is { } best && FuzzyMatch.IsStrong(best, query)) return null;
            return sentence;
        }

        void ShowNote(string text, bool error)
        {
            KiNote.Text = text;
            KiNote.Classes.Set(ErrorClass, error);
            KiNote.Classes.Set(MutedClass, !error);
            KiNote.IsVisible = true;
        }

        static string KiLabel(string sentence) => L.F("Mit KI: „{0}“", sentence);

        static string PreviewLabel(PalettePlan plan) => L.F("Vorschau: {0}", plan.Summary);

        static Control Row(PaletteItem p)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            grid.Children.Add(new TextBlock { Text = p.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            grid.Children.Add(Muted(p.Category, 1, TextAlignment.Left));
            grid.Children.Add(Muted(p.Shortcut, 2, TextAlignment.Right));
            return grid;
        }

        static Control KiRow(string sentence)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            grid.Children.Add(new TextBlock { Text = KiLabel(sentence), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            grid.Children.Add(Muted(L.T("KI"), 1, TextAlignment.Left));
            grid.Children.Add(Muted("", 2, TextAlignment.Right));
            return grid;
        }

        /// <summary>Vorschau des Plans (ganz, umbrochen); rechts, was Enter tut.</summary>
        static Control PreviewRow(PalettePlan plan)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            grid.Children.Add(new TextBlock { Text = PreviewLabel(plan), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            grid.Children.Add(Muted(plan.ModifiesFiles ? L.T("Enter: ausführen, mit Rückfrage") : L.T("Enter: ausführen"), 1, TextAlignment.Right));
            return grid;
        }

        static TextBlock Muted(string text, int column, TextAlignment align)
        {
            var t = new TextBlock { Text = text, Margin = new Thickness(16, 0, 0, 0), TextAlignment = align, VerticalAlignment = VerticalAlignment.Center };
            if (column == 2) t.MinWidth = 110;
            t.Classes.Add(MutedClass);
            Grid.SetColumn(t, column);
            return t;
        }

        void OnQueryKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            switch (e.Key)
            {
                case Key.Down: List.Move(1); break;
                case Key.Up: List.Move(-1); break;
                case Key.PageDown: List.Page(1); break;
                case Key.PageUp: List.Page(-1); break;
                case Key.Enter: Choose(List.SelectedIndex); break;
                case Key.Escape:
                    CancelKi();
                    Cancel();
                    break;
                default: return;
            }
            e.Handled = true;
        }

        void Choose(int i)
        {
            if (_kiRun != null) return;   // es wird gewartet
            if (_preview != null)
            {
                if (i == 0) Close(_preview);
                return;
            }
            if (i >= 0 && i < _shown.Count) Close(_shown[i].Id);
            else if (i == _shown.Count && _kiSentence != null) _ = AskKiAsync(_kiSentence);
        }

        /// <summary>Fragt die KI im Hintergrund; zeigt danach die Vorschau oder die Meldung – außer die Anfrage wurde inzwischen abgebrochen.</summary>
        async Task AskKiAsync(string sentence)
        {
            var run = new CancellationTokenSource();
            _kiRun = run;
            _problem = null;
            Refresh();
            PaletteKiAnswer answer;
            try
            {
                answer = await _ki!(sentence, run.Token);
            }
            catch (OperationCanceledException) when (run.IsCancellationRequested)
            {
                answer = new PaletteKiAnswer(null, null);
            }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: eine KI-Anfrage darf die Palette nie beenden; die Meldung nennt nur die Art des Fehlers
                Trace.TraceError(@"CommandPalette: KI " + ex.GetType().Name);
                answer = new PaletteKiAnswer(null, L.F("Die KI-Anfrage ist gescheitert: {0}", ex.GetType().Name));
            }
            bool current = ReferenceEquals(_kiRun, run);
            run.Dispose();
            if (!current || IsClosed) return;   // abgebrochen (Weitertippen, Schließen): nichts mehr zeigen
            _kiRun = null;
            _preview = answer.Plan;
            _problem = answer.Plan == null ? answer.Problem : null;
            Refresh();
        }

        void CancelKi()
        {
            if (_kiRun is not { } run) return;
            _kiRun = null;
            run.Cancel();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            CancelKi();   // geschlossen oder verdrängt: eine laufende Anfrage bricht ab
        }
    }
}
