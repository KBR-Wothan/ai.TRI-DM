using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia.Input;

namespace Aitri
{
    /// <summary>
    /// Leitet Tastendrücke und Texteingaben des Hauptfensters weiter. Reihenfolge: hat ein Dialog oder eine Texteingabe die
    /// Tastatur (<see cref="IsBypassed"/>), bleibt alles unangetastet; sonst zuerst das Lostippen (<see cref="TypeAhead"/>),
    /// dann die Tastenbelegung (<see cref="KeyMap.Lookup"/> → <see cref="CommandRunner"/>). Ist der Befehl nicht verfügbar, meldet dieser den
    /// Grund bei F-Tasten, Kombinationen mit Strg/Alt/Cmd und Aufrufen der Oberfläche (<see cref="Execute"/>); einfache Tasten (Leertaste,
    /// Rücktaste, Enter …) bleiben still (Ruling R4). Der <see cref="CommandContext"/> wird je Tastendruck frisch erzeugt. Läuft auf dem
    /// UI-Thread. Die Tasten der Befehlszeile reicht diese selbst weiter (<see cref="Views.CommandLine"/>, <see cref="TextFieldKeys"/>). Ist die
    /// Vergleichsansicht offen (<see cref="ViewKeys"/>), bekommt sie nach Dialogen und Textfeldern jede Taste, und Befehle ruhen.
    /// <para>
    /// Jede Taste wirkt genau einmal: Leertaste und Ziffernblock + - * kommen als Tastendruck und danach noch als Text. Hat ein
    /// Tastendruck, der Text erzeugt, etwas bewirkt (auch eine belegte Taste, deren Befehl gerade nicht verfügbar ist), wird der Text
    /// derselben Taste verschluckt – auch wenn der Befehl inzwischen ein Textfeld geöffnet hat (Num+ → Musterabfrage). Der nächste
    /// Tastendruck hebt das wieder auf; Tasten ohne Text (Tab, F-Tasten, Strg+…) verschlucken nichts.
    /// </para>
    /// </summary>
    public sealed class KeyRouter
    {
        const string ParentCommand = "nav.parent";

        readonly CommandRunner _runner;
        bool _swallowText;   // der letzte Tastendruck hat gewirkt; sein Text darf nicht noch einmal wirken
        Mods _textMods;      // Umschalttasten des letzten Tastendrucks, für den Text, der ihm folgt

        public KeyRouter(CommandRunner runner, KeyMap k)
        {
            _runner = runner;
            Keys = k;
        }

        /// <summary>Die geltende Tastenbelegung (das Tastenbelegungsfenster kann eine neue setzen).</summary>
        public KeyMap Keys { get; set; }

        /// <summary>True, solange ein Dialog oder ein Textfeld die Tastatur hat; dann reicht der Router nichts weiter.</summary>
        public Func<bool>? IsBypassed { get; set; }

        /// <summary>
        /// Solange eine Ansicht über den Panels offen ist (Vergleichsansicht), bekommt sie jede Taste (true = erledigt); Befehle der Tastenbelegung,
        /// Lostippen und Aufrufe der Oberfläche (<see cref="Execute(string)"/>) ruhen so lange – sie wirkten auf die verdeckten Panels. Hat ein
        /// Dialog oder ein Textfeld die Tastatur (<see cref="IsBypassed"/>), gehen die Tasten wie sonst an ihn.
        /// </summary>
        public Func<KeyEventArgs, bool>? ViewKeys { get; set; }

        /// <summary>Nach einer Wirkung: Lostippen hat die Ansicht geändert, oder ein Befehl ist fertig (auch ein nicht verfügbarer).</summary>
        public event Action? Acted;

        /// <summary>True = die Taste ist erledigt (die Oberfläche markiert das Ereignis als behandelt).</summary>
        public bool HandleKeyDown(KeyEventArgs e)
        {
            _swallowText = false;
            _textMods = AvaloniaKeys.ToMods(e.KeyModifiers);
            if (Bypassed) return false;
            if (ViewKeys is { } view) return view(e);
            if (AvaloniaKeys.ToChord(e) is not { } chord) return false;

            bool text = MayProduceText(e, chord);
            CommandContext c = _runner.NewContext();
            switch (TypeAhead.Handle(c.Ws.Active.Active.View, chord, null))
            {
                case TypeAheadResult.None:
                    break;
                case TypeAheadResult.GoParent:
                    Run(ParentCommand, c, reportReason: false);   // Rücktaste: an der Wurzel still
                    return Consumed(text);
                default:
                    Acted?.Invoke();
                    return Consumed(text);
            }

            string? id = Keys.Lookup(chord);
            if (id == null) return false;
            // die Taste gehört dem Befehl, auch wenn er gerade nicht verfügbar ist (sonst landete z. B. Num + im Filter)
            Run(id, c, ReportsReason(chord));
            return Consumed(text);
        }

        /// <summary>Druckbarer Text (auch über AltGr) für das Lostippen. True = erledigt.</summary>
        public bool HandleTextInput(string text)
        {
            Mods mods = _textMods;
            _textMods = Mods.None;
            if (string.IsNullOrEmpty(text)) return false;
            // vor der Prüfung auf ein Textfeld: öffnet der Befehl eines Tastendrucks ein Textfeld (Num+ → Musterabfrage), gehört der
            // Text derselben Taste nicht hinein
            if (_swallowText)
            {
                _swallowText = false;
                return true;
            }
            if (Bypassed || ViewKeys != null) return false;
            if (TypeAhead.Handle(_runner.NewContext().Ws.Active.Active.View, new KeyChord(mods, ""), text) == TypeAheadResult.None) return false;
            Acted?.Invoke();
            return true;
        }

        /// <summary>
        /// Führt einen Befehl aus, den die Oberfläche selbst auslöst (Doppelklick, F-Tasten-Leiste, Befehlspalette, Befehlszeile); ist er nicht
        /// verfügbar, erscheint der Grund als Meldung.
        /// </summary>
        public void Execute(string id) => Run(id, _runner.NewContext(), reportReason: true);

        /// <summary>
        /// Führt einen Befehl aus, den die offene Vergleichsansicht selbst auslöst (nur Strg+Z / Cmd+Z → <c>undo.last</c> nach dem Angleichen):
        /// anders als <see cref="Execute(string)"/> auch, solange die Ansicht offen ist. Fertig, wenn der Befehl fertig ist.
        /// </summary>
        public Task ExecuteFromView(string id) => RunAsync(id, _runner.NewContext(), reportReason: true);

        /// <summary>Wie <see cref="Execute(string)"/> mit einem eigenen Kontext (Rechtsklickmenü: <see cref="CommandContext.CurrentOnly"/>).</summary>
        public void Execute(string id, CommandContext c) => Run(id, c, reportReason: true);

        bool Bypassed => IsBypassed?.Invoke() == true;

        /// <summary>Ruling R4: den Grund eines nicht verfügbaren Befehls nur bei F-Tasten und Kombinationen mit Strg, Alt oder Cmd melden.</summary>
        static bool ReportsReason(KeyChord chord)
            => TextFieldKeys.IsFunctionKey(chord.Key) || (chord.Mods & (Mods.Ctrl | Mods.Alt | Mods.Meta)) != 0;

        bool Consumed(bool producesText)
        {
            _swallowText = producesText;
            return true;
        }

        /// <summary>
        /// Folgt diesem Tastendruck noch ein Text? Meldet die Plattform den Text der Taste, gilt der; sonst: ohne Strg/Alt/Cmd erzeugen
        /// Buchstaben, Ziffern, Leertaste, Satzzeichen und Ziffernblock + - * Text.
        /// </summary>
        static bool MayProduceText(KeyEventArgs e, KeyChord chord)
        {
            if (e.KeyText != null)
            {
                foreach (char ch in e.KeyText) if (char.IsControl(ch)) return false;
                return e.KeyText.Length > 0;
            }
            if ((chord.Mods & (Mods.Ctrl | Mods.Alt | Mods.Meta)) != 0) return false;
            return e.Key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or Key.Space or Key.Add or Key.Subtract or Key.Multiply
                or Key.OemPipe or Key.OemComma or Key.OemPeriod or Key.OemPlus or Key.OemMinus or Key.OemOpenBrackets or Key.OemCloseBrackets;
        }

        void Run(string id, CommandContext c, bool reportReason)
        {
            if (ViewKeys != null)
            {
                Trace.TraceInformation(@"KeyRouter: " + id + @" ruht, solange die Vergleichsansicht offen ist");
                return;
            }
            _ = RunAsync(id, c, reportReason);
        }

        async Task RunAsync(string id, CommandContext c, bool reportReason)
        {
            try
            {
                await _runner.RunAsync(id, c, reportReason);
                Acted?.Invoke();
            }
            catch (Exception ex)
            {
                // der Runner meldet Gründe und Fehler des Befehls selbst; was sonst scheitert, darf nicht unbeobachtet verloren gehen
                Trace.TraceError("KeyRouter: " + id + " warf " + ex);
            }
        }
    }
}
