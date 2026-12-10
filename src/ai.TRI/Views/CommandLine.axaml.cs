using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Aitri.Views
{
    /// <summary>
    /// Befehlszeile unten im Hauptfenster: der Ordner des aktiven Panels als Eingabeaufforderung, daneben die Eingabe. Enter führt den Text
    /// aus (<see cref="FileCommands.RunCommandLine"/> öffnet ein Terminal; die Zeile wird danach geleert), Esc und Tab geben den Fokus an die
    /// Liste des aktiven Panels zurück, ↑/↓ blättern durch die letzten <see cref="MaxHistory"/> Befehle (nur zur Laufzeit; der angefangene
    /// Text bleibt erhalten).
    /// Tasten, die nicht dem Textfeld gehören (<see cref="TextFieldKeys.BelongsToTextField"/>: F-Tasten, Strg+P, Strg+Enter …) und in der
    /// Belegung einem Befehl zugeordnet sind, gehen an diesen Befehl (über den <see cref="CommandRunner"/>; nicht verfügbar: Grund als
    /// Meldung) – so wirken F5, F7 usw. auch, während die Schreibmarke hier steht. Bearbeitungstasten (Strg+C/V/X/A/Z/Y, Strg+←/→ …) bleiben im Feld.
    /// </summary>
    public partial class CommandLine : UserControl
    {
        public const int MaxHistory = 50;

        readonly List<string> _history = new();
        int _browse = -1;          // Stelle im Verlauf beim Blättern, -1 = nicht am Blättern
        string _draft = "";        // der Text vor dem Blättern
        Func<KeyMap>? _keys;
        Func<string, Task<bool>>? _run;
        Action<string>? _execute;
        Action? _leave;

        public CommandLine()
        {
            InitializeComponent();
            Input.AddHandler(KeyDownEvent, OnInputKeyDown, RoutingStrategies.Tunnel);
            SizeChanged += (_, e) => PromptHost.MaxWidth = Math.Max(80, e.NewSize.Width / 2);
        }

        /// <param name="keys">Die geltende Tastenbelegung.</param>
        /// <param name="run">Führt den Text aus; true = gestartet (die Zeile wird geleert), false = nicht (Fehler ist gemeldet).</param>
        /// <param name="execute">Führt einen Befehl über den <see cref="CommandRunner"/> aus (nicht verfügbar: Grund als Meldung).</param>
        /// <param name="leave">Esc: Fokus zurück in die Liste des aktiven Panels.</param>
        public void Init(Func<KeyMap> keys, Func<string, Task<bool>> run, Action<string> execute, Action leave)
        {
            _keys = keys;
            _run = run;
            _execute = execute;
            _leave = leave;
        }

        // für Tests
        internal TextBox InputBox => Input;
        internal string PromptText => Prompt.Text ?? "";
        internal IReadOnlyList<string> History => _history;

        /// <summary>Eingabeaufforderung: der Ordner des aktiven Panels.</summary>
        public void SetPrompt(string folder) => Prompt.Text = folder + ">";

        /// <summary>Fokus in die Eingabe; <paramref name="insert"/> kommt an die Einfügemarke (ersetzt eine Markierung).</summary>
        public void FocusInput(string? insert)
        {
            Input.Focus();   // nicht wie per Tab: das würde den ganzen Text markieren, das Einfügen ihn ersetzen
            if (string.IsNullOrEmpty(insert)) return;
            string text = Input.Text ?? "";
            int a = Math.Clamp(Math.Min(Input.SelectionStart, Input.SelectionEnd), 0, text.Length);
            int b = Math.Clamp(Math.Max(Input.SelectionStart, Input.SelectionEnd), a, text.Length);
            if (a == b) a = b = Math.Clamp(Input.CaretIndex, 0, text.Length);
            SetText(text.Substring(0, a) + insert + text.Substring(b), a + insert.Length);
        }

        void OnInputKeyDown(object? sender, KeyEventArgs e)
        {
            if (AvaloniaKeys.ToChord(e) is { } chord && !TextFieldKeys.BelongsToTextField(chord) && _keys?.Invoke().Lookup(chord) is { } id)
            {
                _execute?.Invoke(id);   // z. B. F5; die Einfüge-Befehle (Strg+Enter) fügen über FocusCommandLineAsync hier ein
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Tab && (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.None)
            {
                _leave?.Invoke();   // Tab führt zurück ins aktive Panel, nicht in irgendeine Liste
                e.Handled = true;
                return;
            }
            if (e.KeyModifiers != KeyModifiers.None) return;
            switch (e.Key)
            {
                case Key.Enter: Run(); break;
                case Key.Escape: _leave?.Invoke(); break;
                case Key.Up: Browse(-1); break;
                case Key.Down: Browse(1); break;
                default: return;
            }
            e.Handled = true;
        }

        void Run()
        {
            string text = Input.Text ?? "";
            if (text.Trim().Length == 0 || _run == null) return;
            Remember(text);
            _ = RunAsync(text);
        }

        async Task RunAsync(string text)
        {
            bool started;
            try { started = await _run!(text); }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: die Zeile behält den Text, das Programm läuft weiter
                Trace.TraceError("CommandLine: " + ex);
                started = false;
            }
            if (started && Input.Text == text) SetText("", 0);   // inzwischen weitergetippt: nichts wegnehmen
        }

        /// <summary>Ans Ende des Verlaufs (ein gleicher früherer Eintrag entfällt), höchstens <see cref="MaxHistory"/>.</summary>
        void Remember(string text)
        {
            _history.Remove(text);
            _history.Add(text);
            if (_history.Count > MaxHistory) _history.RemoveRange(0, _history.Count - MaxHistory);
            _browse = -1;
            _draft = "";
        }

        /// <summary>↑ (-1) älterer, ↓ (+1) neuerer Eintrag; hinter dem neuesten kommt der angefangene Text zurück.</summary>
        void Browse(int step)
        {
            if (_history.Count == 0) return;
            if (step < 0)
            {
                if (_browse < 0)
                {
                    _draft = Input.Text ?? "";
                    _browse = _history.Count - 1;
                }
                else if (_browse > 0) _browse--;
                SetText(_history[_browse], _history[_browse].Length);
            }
            else
            {
                if (_browse < 0) return;
                if (_browse < _history.Count - 1)
                {
                    _browse++;
                    SetText(_history[_browse], _history[_browse].Length);
                }
                else
                {
                    _browse = -1;
                    SetText(_draft, _draft.Length);
                }
            }
        }

        void SetText(string text, int caret)
        {
            Input.Text = text;
            Input.SelectionStart = Input.SelectionEnd = caret;
            Input.CaretIndex = caret;
        }
    }
}
