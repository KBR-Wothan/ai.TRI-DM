using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Aitri.Dialogs
{
    /// <summary>Was das Tastenbelegungsfenster vom Programm braucht.</summary>
    public interface IKeyMapHost
    {
        /// <summary>Die geltende Belegung (Tastenweiterleitung, F-Tasten-Leiste und Dienste teilen sie).</summary>
        KeyMap Keys { get; }

        /// <summary>Die geltende Belegung wurde an Ort und Stelle geändert: überall zeigen und speichern.</summary>
        void KeysEdited();

        /// <summary>Ab jetzt gilt eine neue Belegung (Vorlage gewechselt, importiert): überall einsetzen und speichern.</summary>
        void ReplaceKeys(KeyMap keys);

        /// <summary>Ja/Nein-Rückfrage, Nein ist der Standard; true = <paramref name="yes"/>.</summary>
        Task<bool> ConfirmAsync(string message, string yes, string no);

        /// <summary>Dateidialog für eine .json-Datei (<paramref name="save"/>: speichern, sonst öffnen); liefert den lokalen Pfad oder null.</summary>
        Task<string?> PickFileAsync(bool save);
    }

    /// <summary>
    /// Eine Zeile der Liste: ein Befehl mit einer seiner Tasten (<c>Chord</c> null: der Befehl hat keine Taste), Anzeige der Taste und – liegt
    /// sie auch auf anderen Befehlen – deren Namen („auch: …“, sonst leer).
    /// </summary>
    public sealed record KeyRow(string Id, string Name, string Category, KeyChord? Chord, string KeyText, string Conflict);

    /// <summary>
    /// Tastenbelegung als Überlagerung: Vorlage (Commander / Mac-tauglich; hat die Belegung eigene Änderungen, wird vor dem Wechsel gefragt),
    /// Suchfeld (Name des Befehls oder Taste), Liste Befehl → Taste mit einer Zeile je Taste (Tab führt hinein; Tippen dort geht ins
    /// Suchfeld). Enter oder Doppelklick nimmt eine weitere Taste für den gewählten Befehl auf: der nächste Tastendruck – auch Tab, Enter und
    /// Tasten mit Alt; Esc bricht ab, Umschalttasten allein zählen nicht. Abgelehnt mit Hinweis werden reservierte Tasten (Strg+1 … Strg+3),
    /// Tasten des Lostippens (<see cref="KeyChord.IsTyping"/>, Ruling R30 – die Aufnahme läuft dann weiter) und Tasten, die einen nur per Taste
    /// erreichbaren Befehl verdecken würden. Konflikte erscheinen rot mit dem Namen des anderen Befehls (die Taste wird trotzdem belegt; beim
    /// Drücken gewinnt die eigene Änderung). Entf in der Liste oder Strg+Entf überall entfernt die gewählte Taste – nur nicht die letzte eines
    /// Befehls, der nicht in der Befehlspalette steht. Export und Import als .json über den Dateidialog (gelesen und geschrieben nie auf dem
    /// UI-Thread); der Import nimmt nur echte Tastenbelegungen, fragt vor dem Ersetzen eigener Änderungen und gibt nur per Taste erreichbaren
    /// Befehlen ohne Taste die der Vorlage zurück. Jede Änderung gilt sofort und wird gespeichert (<see cref="IKeyMapHost"/>). Esc schließt.
    /// </summary>
    public partial class KeyMapWindow : Overlay
    {
        const string ErrorClass = "error", MutedClass = "muted", RecordingClass = "recording";
        static readonly UTF8Encoding Utf8 = new(false);

        readonly List<KeyRow> _shown = new();
        readonly List<TextBlock?> _conflictBlocks = new();
        IReadOnlyList<CommandDef> _commands = Array.Empty<CommandDef>();
        string[] _keyOnly = Array.Empty<string>();   // Befehle, die nicht in der Palette stehen: nur per Taste erreichbar
        IKeyMapHost? _host;
        string? _recording;          // Befehl, für den die nächste Taste aufgenommen wird
        bool _swallowText;           // die Aufnahme hat den letzten Tastendruck genommen: sein Text gehört ihr
        bool _updating;              // die Vorlagenauswahl wird vom Programm gesetzt
        (string Id, KeyChord? Chord)? _keep;   // nach dem Neuaufbau der Liste wieder wählen

        public KeyMapWindow()
        {
            InitializeComponent();
            TemplateLabel.Target = TemplateBox;
            // die Aufnahme sieht jede Taste zuerst (vor Suchfeld, Knöpfen, Zugriffstasten und Tab-Navigation)
            AddHandler(KeyDownEvent, OnRecordKeyDown, RoutingStrategies.Tunnel);
            AddHandler(TextInputEvent, OnRecordTextInput, RoutingStrategies.Tunnel);
            AddHandler(PointerPressedEvent, (_, _) => StopRecording(idleHint: true), RoutingStrategies.Tunnel);
            AddHandler(KeyDownEvent, OnRemoveKeyDown, RoutingStrategies.Tunnel);   // Strg+Entf überall (nach der Aufnahme)
            SearchBox.AddHandler(KeyDownEvent, OnSearchKeyDown, RoutingStrategies.Tunnel);
            SearchBox.TextChanged += (_, _) => Refresh();
            // die Liste nimmt hier den Fokus (Tab vom Suchfeld): Pfeile, Enter, Entf; Text geht ins Suchfeld
            List.Focusable = true;
            List.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
            List.AddHandler(TextInputEvent, OnListTextInput, RoutingStrategies.Tunnel);
            List.RowDoubleClicked += StartRecording;
            TemplateBox.SelectionChanged += (_, _) => OnTemplateChosen();
            ExportButton.Click += (_, _) => _ = ExportAsync();
            ImportButton.Click += (_, _) => _ = ImportAsync();
            CloseButton.Click += (_, _) => Cancel();
            PickFile = save => _host?.PickFileAsync(save) ?? Task.FromResult<string?>(null);
        }

        /// <param name="commands">Alle Befehle (<see cref="CommandRegistry.All"/>), in dieser Reihenfolge gezeigt.</param>
        public KeyMapWindow(IReadOnlyList<CommandDef> commands, IKeyMapHost host) : this()
        {
            _commands = commands;
            _keyOnly = commands.Where(d => !d.InPalette).Select(d => d.Id).ToArray();
            _host = host;
            ShowTemplate(host.Keys.Template);
            Refresh();
            ShowIdleHint();
        }

        /// <summary>Dateidialog (Tests setzen einen Ersatz): <c>true</c> = speichern; liefert den Pfad oder null.</summary>
        internal Func<bool, Task<string?>> PickFile { get; set; }

        // für Tests
        internal IReadOnlyList<KeyRow> Rows => _shown;
        internal int SelectedIndex => List.SelectedIndex;
        internal bool IsRecording => _recording != null;
        internal bool ListHasFocus => List.IsFocused;
        internal string HintText => Hint.Text ?? "";
        internal bool HintIsError => Hint.Classes.Contains(ErrorClass);
        internal bool IsConflictShown(int i) => _conflictBlocks[i] is { IsVisible: true } b && b.Classes.Contains(ErrorClass) && !string.IsNullOrEmpty(b.Text);

        public override void FocusInitial() => SearchBox.Focus(NavigationMethod.Tab);

        /// <summary>Anzeigename einer Vorlage (Auswahllisten hier und in den Einstellungen).</summary>
        internal static string TemplateName(string template) => template switch
        {
            KeyMapTemplates.Mac => L.T("Mac-tauglich"),
            KeyMapTemplates.Explorer => L.T("Windows Explorer"),
            _ => L.T("Commander"),
        };

        /// <summary>
        /// Lädt eine Vorlage über <paramref name="host"/>; hat die Belegung eigene Änderungen, wird vorher gefragt (Standard: behalten).
        /// True = geladen. Wirft, wenn das Laden scheitert (die bisherige Belegung gilt dann weiter).
        /// </summary>
        internal static async Task<bool> LoadTemplateAsync(IKeyMapHost host, string template)
        {
            if (template == host.Keys.Template) return false;
            if (host.Keys.HasOverrides && !await host.ConfirmAsync(
                    L.F("Eigene Änderungen an der Tastenbelegung verwerfen und die Vorlage „{0}“ laden?", TemplateName(template)),
                    L.T("_Verwerfen und laden"), L.T("_Behalten")))
                return false;
            host.ReplaceKeys(KeyMap.FromTemplate(template));
            return true;
        }

        /// <summary>Hinweis, dass Befehle, die nur per Taste erreichbar sind, die Taste der Vorlage zurückbekommen haben (Import, Start).</summary>
        public static string RestoredMessage(IEnumerable<CommandDef> commands, IEnumerable<string> ids)
        {
            var names = commands.ToDictionary(d => d.Id, d => L.T(d.Name), StringComparer.Ordinal);
            return L.F("Ohne Taste wären diese Befehle nicht erreichbar, sie haben wieder die Taste der Vorlage: {0}",
                string.Join(", ", ids.Select(id => names.TryGetValue(id, out string? n) ? n : id)));
        }

        string NameOf(string id) => _commands.FirstOrDefault(d => d.Id == id) is { } d ? L.T(d.Name) : id;

        /// <summary>
        /// Der erste nur per Taste erreichbare Befehl, den <paramref name="change"/> (an einer Kopie der Belegung ausgeführt) unerreichbar
        /// machen würde; null, wenn die Änderung keinen aussperrt.
        /// </summary>
        string? WouldLockOut(Action<KeyMap> change)
        {
            KeyMap now = _host!.Keys, after = KeyMap.FromJson(now.ToJson());
            change(after);
            return _keyOnly.FirstOrDefault(id => now.IsReachable(id) && !after.IsReachable(id));
        }

        static string LockOutMessage(string name)
            => L.F("Abgelehnt: „{0}“ steht nicht in der Befehlspalette und wäre dann über keine Taste mehr erreichbar.", name);

        // ---- Liste ----

        /// <summary>
        /// Baut die Liste aus der geltenden Belegung: passt der Suchtext zum Namen eines Befehls, erscheinen alle seine Tasten, sonst nur die
        /// Tasten, in deren Anzeige er vorkommt.
        /// </summary>
        void Refresh()
        {
            if (_host == null) return;
            KeyMap keys = _host.Keys;
            Dictionary<KeyChord, string[]> conflicts = keys.Conflicts().ToDictionary(c => c.Chord, c => c.CommandIds);
            Dictionary<string, string> names = _commands.ToDictionary(d => d.Id, d => L.T(d.Name), StringComparer.Ordinal);
            string query = (SearchBox.Text ?? "").Trim();
            int previous = List.SelectedIndex;

            _shown.Clear();
            foreach (CommandDef d in _commands)
            {
                string name = names[d.Id], category = L.T(d.Category);
                bool nameMatches = query.Length == 0 || FuzzyMatch.Score(query, name) != null;
                IReadOnlyList<KeyChord> chords = keys.For(d.Id);
                if (chords.Count == 0)
                {
                    if (nameMatches) _shown.Add(new KeyRow(d.Id, name, category, null, "", ""));
                    continue;
                }
                foreach (KeyChord k in chords)
                {
                    string text = k.Display(KeyDisplay.Mac);
                    if (!nameMatches && !text.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                    string conflict = conflicts.TryGetValue(k, out string[]? ids) ? Others(ids, d.Id, names) : "";
                    _shown.Add(new KeyRow(d.Id, name, category, k, text, conflict));
                }
            }

            int select = 0;
            if (_keep is { } keep)
            {
                select = _shown.FindIndex(r => r.Id == keep.Id && r.Chord == keep.Chord);
                if (select < 0) select = _shown.FindIndex(r => r.Id == keep.Id);
                if (select < 0) select = Math.Min(Math.Max(previous, 0), Math.Max(_shown.Count - 1, 0));
                _keep = null;
            }
            _conflictBlocks.Clear();
            List.SetRows(_shown.Select(r => ((Control)Row(r), true)).ToList(), select);
            NoMatch.IsVisible = _shown.Count == 0;
        }

        /// <summary>„auch: …“ mit den Namen der übrigen Befehle auf einer Taste; leer, wenn es keine gibt.</summary>
        static string Others(string[] ids, string self, Dictionary<string, string> names)
        {
            var others = ids.Where(id => id != self).Select(id => names.TryGetValue(id, out string? n) ? n : id).ToList();
            return others.Count == 0 ? "" : L.F("auch: {0}", string.Join(", ", others));
        }

        Control Row(KeyRow r)
        {
            // feste Breiten: jede Zeile ist ein eigenes Raster, die Spalten sollen trotzdem untereinander stehen
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,130,160,220") };
            grid.Children.Add(new TextBlock { Text = r.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            grid.Children.Add(Cell(r.Category, 1, MutedClass));
            grid.Children.Add(r.Chord == null ? Cell("–", 2, MutedClass) : Cell(r.KeyText, 2, "key"));
            TextBlock? conflict = null;
            if (r.Conflict.Length > 0)
            {
                conflict = Cell(r.Conflict, 3, ErrorClass);
                ToolTip.SetTip(conflict, r.Conflict);   // gekürzt, wenn er nicht passt
                grid.Children.Add(conflict);
            }
            _conflictBlocks.Add(conflict);
            return grid;
        }

        static TextBlock Cell(string text, int column, string cls)
        {
            var t = new TextBlock
            {
                Text = text,
                Margin = new Thickness(16, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            t.Classes.Add(cls);
            Grid.SetColumn(t, column);
            return t;
        }

        KeyRow? SelectedRow => List.SelectedIndex >= 0 && List.SelectedIndex < _shown.Count ? _shown[List.SelectedIndex] : null;

        /// <summary>Im Suchfeld: Pfeile und Bild↑/↓ wählen, Enter nimmt auf; Entf bleibt beim Text.</summary>
        void OnSearchKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            switch (e.Key)
            {
                case Key.Down: List.Move(1); break;
                case Key.Up: List.Move(-1); break;
                case Key.PageDown: List.Page(1); break;
                case Key.PageUp: List.Page(-1); break;
                case Key.Enter: StartRecording(List.SelectedIndex); break;
                default: return;
            }
            e.Handled = true;
        }

        /// <summary>In der Liste: wählen wie im Suchfeld (dazu Pos1/Ende), Enter nimmt auf, Entf entfernt die gewählte Taste.</summary>
        void OnListKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            switch (e.Key)
            {
                case Key.Down: List.Move(1); break;
                case Key.Up: List.Move(-1); break;
                case Key.PageDown: List.Page(1); break;
                case Key.PageUp: List.Page(-1); break;
                case Key.Home: List.Select(0); break;
                case Key.End: List.Select(List.Count - 1); break;
                case Key.Enter: StartRecording(List.SelectedIndex); break;
                case Key.Delete: RemoveSelected(); break;
                default: return;
            }
            e.Handled = true;
        }

        /// <summary>Tippen, während die Liste den Fokus hat: weiter im Suchfeld.</summary>
        void OnListTextInput(object? sender, TextInputEventArgs e)
        {
            if (e.Handled || string.IsNullOrEmpty(e.Text)) return;
            SearchBox.Focus(NavigationMethod.Tab);
            SearchBox.Text = (SearchBox.Text ?? "") + e.Text;
            SearchBox.CaretIndex = SearchBox.Text.Length;
            e.Handled = true;
        }

        /// <summary>Strg+Entf entfernt die gewählte Taste, wo der Fokus in der Überlagerung auch steht.</summary>
        void OnRemoveKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Handled || e.Key != Key.Delete || e.KeyModifiers != KeyModifiers.Control) return;
            RemoveSelected();
            e.Handled = true;
        }

        /// <summary>Entfernt die gewählte Taste – nicht aber die letzte wirksame eines Befehls, der nur per Taste erreichbar ist.</summary>
        void RemoveSelected()
        {
            if (_host == null || SelectedRow is not { Chord: { } chord } row) return;
            List<KeyChord> rest = _host.Keys.For(row.Id).Where(k => k != chord).ToList();
            if (WouldLockOut(m => m.Set(row.Id, rest)) is { } locked)
            {
                ShowHint(LockOutMessage(NameOf(locked)), error: true);
                return;
            }
            _host.Keys.Set(row.Id, rest);
            _host.KeysEdited();
            _keep = (row.Id, null);
            Refresh();
            ShowHint(L.F("{0} entfernt.", row.KeyText), error: false);
        }

        // ---- Aufnehmen ----

        void StartRecording(int index)
        {
            if (_host == null || index < 0 || index >= _shown.Count) return;
            KeyRow row = _shown[index];
            _recording = row.Id;
            if (!IsKeyboardFocusWithin) SearchBox.Focus(NavigationMethod.Tab);
            ShowHint(L.F("Neue Taste für „{0}“ drücken … (Esc: abbrechen)", row.Name), error: false);
            Hint.Classes.Add(RecordingClass);
        }

        void StopRecording(bool idleHint = false)
        {
            if (_recording == null) return;
            _recording = null;
            Hint.Classes.Remove(RecordingClass);
            if (idleHint) ShowIdleHint();
        }

        /// <summary>
        /// Während der Aufnahme gehört jede Taste ihr (auch Tab und Zugriffstasten): Esc bricht ab, Umschalttasten allein warten auf die
        /// eigentliche Taste, Tasten ohne Namen und Tasten des Lostippens zeigen einen Hinweis (die Aufnahme läuft weiter), alles andere wird
        /// aufgenommen.
        /// </summary>
        void OnRecordKeyDown(object? sender, KeyEventArgs e)
        {
            _swallowText = false;
            if (_recording is not { } id) return;
            e.Handled = true;
            if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt
                or Key.LWin or Key.RWin or Key.None or Key.ImeProcessed or Key.DeadCharProcessed) return;
            _swallowText = true;
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
            {
                StopRecording(idleHint: true);
                return;
            }
            if (AvaloniaKeys.ToChord(e) is not { } chord)
            {
                ShowHint(L.T("Diese Taste lässt sich nicht belegen – bitte eine andere drücken (Esc: abbrechen)."), error: true);
                return;   // die Aufnahme läuft weiter
            }
            if (chord.IsTyping)
            {
                // Ruling R30: Buchstaben, Ziffern, Satzzeichen, Leertaste, Rücktaste gehören dem Lostippen im Panel
                ShowHint(L.F("{0} gehört zum Lostippen im Panel und lässt sich nicht belegen – mit Strg, Alt oder Cmd geht es (Esc: abbrechen).",
                    chord.Display(KeyDisplay.Mac)), error: true);
                return;   // die Aufnahme läuft weiter
            }
            Record(id, chord);
        }

        void OnRecordTextInput(object? sender, TextInputEventArgs e)
        {
            if (!_swallowText) return;
            _swallowText = false;
            e.Handled = true;
        }

        void Record(string id, KeyChord chord)
        {
            StopRecording();
            KeyMap keys = _host!.Keys;
            string shown = chord.Display(KeyDisplay.Mac);
            if (keys.IsReserved(chord))
            {
                ShowHint(L.F("{0} ist für die Bereichsumschaltung reserviert.", shown), error: true);
                return;
            }
            List<KeyChord> list = keys.For(id).ToList();
            bool had = list.Contains(chord);
            if (!had)
            {
                list.Add(chord);
                // die neue Taste geht als eigene Änderung beim Drücken vor: sie darf keinen nur per Taste erreichbaren Befehl verdecken
                if (WouldLockOut(m => m.Set(id, list)) is { } locked)
                {
                    ShowHint(LockOutMessage(NameOf(locked)), error: true);
                    return;
                }
                keys.Set(id, list);
                _host.KeysEdited();
            }
            _keep = (id, chord);
            Refresh();
            KeyRow row = _shown.FirstOrDefault(r => r.Id == id && r.Chord == chord) ?? new KeyRow(id, id, "", chord, shown, "");
            if (row.Conflict.Length > 0) ShowHint(shown + " – " + row.Conflict, error: true);
            else ShowHint(had ? L.F("{0} liegt schon auf diesem Befehl.", shown) : L.F("{0} hinzugefügt.", shown), error: false);
        }

        // ---- Vorlage ----

        void ShowTemplate(string template)
        {
            _updating = true;
            try
            {
                TemplateBox.ItemsSource = KeyMapTemplates.Names.Select(TemplateName).ToList();
                TemplateBox.SelectedIndex = Array.IndexOf(KeyMapTemplates.Names, template);
            }
            finally { _updating = false; }
        }

        void OnTemplateChosen()
        {
            int i = TemplateBox.SelectedIndex;
            if (_updating || _host == null || i < 0 || i >= KeyMapTemplates.Names.Length) return;
            _ = SwitchTemplateAsync(KeyMapTemplates.Names[i]);
        }

        /// <summary>Lädt eine Vorlage; eigene Änderungen gehen dabei verloren, deshalb wird vorher gefragt (Standard: behalten).</summary>
        async Task SwitchTemplateAsync(string template)
        {
            IKeyMapHost host = _host!;
            if (template == host.Keys.Template) return;
            StopRecording();
            try
            {
                if (!await LoadTemplateAsync(host, template))
                {
                    ShowTemplate(host.Keys.Template);
                    TemplateBox.Focus(NavigationMethod.Tab);
                    return;
                }
                ShowTemplate(template);
                Refresh();
                ShowHint(L.F("Vorlage „{0}“ geladen.", TemplateName(template)), error: false);
            }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: das Fenster bleibt bedienbar, die bisherige Belegung gilt weiter
                Trace.TraceError("KeyMapWindow: Vorlage " + template + ": " + ex);
                ShowTemplate(host.Keys.Template);
                ShowHint(ex.Message, error: true);
            }
        }

        // ---- Export / Import ----

        async Task ExportAsync()
        {
            if (_host == null) return;
            StopRecording();
            string? path = await PickFile(true);
            if (path == null) return;
            string json = _host.Keys.ToJson();   // Schnappschuss auf dem UI-Thread, geschrieben wird im Hintergrund
            try
            {
                await Task.Run(() => File.WriteAllText(path, json, Utf8));
                ShowHint(L.F("Tastenbelegung gespeichert: {0}", path), error: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                ShowHint(L.F("Die Tastenbelegung konnte nicht gespeichert werden: {0}", ex.Message), error: true);
            }
        }

        async Task ImportAsync()
        {
            if (_host == null) return;
            StopRecording();
            string? path = await PickFile(false);
            if (path == null) return;
            string text;
            try
            {
                text = await Task.Run(() => File.ReadAllText(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                ShowHint(L.F("Die Datei konnte nicht gelesen werden: {0}", ex.Message), error: true);
                return;
            }
            if (!KeyMap.TryImport(text, out KeyMap? keys))
            {
                // kein JSON, ein leeres Objekt, eine settings.json …: nichts ersetzen
                ShowHint(L.F("Die Datei enthält keine gültige Tastenbelegung: {0}", path), error: true);
                return;
            }
            try
            {
                if (_host.Keys.HasOverrides && !await _host.ConfirmAsync(
                        L.F("Eigene Änderungen an der Tastenbelegung durch die Belegung aus „{0}“ ersetzen?", Path.GetFileName(path)),
                        L.T("_Ersetzen"), L.T("_Behalten")))
                {
                    ShowHint(L.T("Nicht importiert – die eigenen Änderungen bleiben."), error: false);
                    return;
                }
            }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: ohne Antwort wird nichts ersetzt, das Fenster bleibt bedienbar
                Trace.TraceError("KeyMapWindow: Rückfrage beim Import: " + ex);
                ShowHint(ex.Message, error: true);
                return;
            }
            IReadOnlyList<string> restored = keys.EnsureReachable(_keyOnly);
            _host.ReplaceKeys(keys);
            ShowTemplate(keys.Template);
            Refresh();
            string loaded = L.F("Tastenbelegung geladen: {0}", path);
            if (restored.Count == 0) ShowHint(loaded, error: false);
            else ShowHint(loaded + " " + RestoredMessage(_commands, restored), error: true);
        }

        // ---- Hinweiszeile ----

        void ShowIdleHint() => ShowHint(
            L.T("Eingabe oder Doppelklick: weitere Taste aufnehmen · Entf in der Liste oder Strg+Entf: gewählte Taste entfernen · Esc: schließen"),
            error: false);

        void ShowHint(string text, bool error)
        {
            Hint.Text = text;
            Hint.Classes.Set(ErrorClass, error);
            Hint.Classes.Set(MutedClass, !error);
            Hint.Classes.Remove(RecordingClass);
        }
    }
}
