using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Aitri.Views
{
    /// <summary>Eine Taste der Leiste: "F5", der Befehl darauf und sein (übersetzter) Name.</summary>
    public sealed record FKeyItem(string Key, string Id, string Label);

    /// <summary>
    /// F-Tasten-Leiste ganz unten: zeigt für F1–F12 die Befehle der gerade gedrückten Umschalttasten (<see cref="Modifiers"/>; Strg,
    /// Umschalt, Alt geben andere Belegungen). Nur Tasten, deren Befehl jetzt verfügbar ist (<see cref="CommandRegistry.CanExecute"/> im
    /// aktuellen Kontext) – Befehle späterer Stände gibt es nicht, also auch keine Platzhalter. Neu geprüft wird bei jeder Änderung der
    /// Umschalttasten und über <see cref="Refresh"/> (das Hauptfenster ruft es nach Navigation, Befehlen und Eingaben in der Liste).
    /// Ein Klick führt den Befehl wie die Taste aus (über den <see cref="CommandRunner"/>: ist er inzwischen nicht verfügbar, erscheint der
    /// Grund); die Knöpfe nehmen den Fokus nicht. Hat die Tastenbelegung gar keine F-Tasten (Mac-Vorlage), ist die Leiste ausgeblendet –
    /// sonst bleibt sie stehen, auch wenn gerade keine Taste verfügbar ist.
    /// </summary>
    public partial class FKeyBar : UserControl
    {
        static readonly Mods[] States = { Mods.None, Mods.Shift, Mods.Ctrl, Mods.Alt };

        readonly Dictionary<string, CommandDef> _defs = new(StringComparer.Ordinal);
        readonly List<FKeyItem> _shown = new();
        readonly List<Button> _buttons = new();
        CommandRegistry? _commands;
        Func<KeyMap>? _keys;
        Func<CommandContext>? _context;
        Action<string>? _execute;
        Mods _mods;

        public FKeyBar()
        {
            InitializeComponent();
        }

        /// <param name="keys">Die geltende Tastenbelegung (kann sich ändern; danach <see cref="Rebuild"/>).</param>
        /// <param name="context">Frischer Kontext für die Prüfung, ob ein Befehl verfügbar ist.</param>
        /// <param name="execute">Führt einen Befehl über den <see cref="CommandRunner"/> aus (wie die Taste).</param>
        public void Init(CommandRegistry commands, Func<KeyMap> keys, Func<CommandContext> context, Action<string> execute)
        {
            foreach (CommandDef d in commands.All) _defs[d.Id] = d;
            _commands = commands;
            _keys = keys;
            _context = context;
            _execute = execute;
            Rebuild();
        }

        /// <summary>Die gedrückten Umschalttasten; die Leiste zeigt deren Belegung.</summary>
        public Mods Modifiers
        {
            get => _mods;
            set
            {
                if (value == _mods) return;
                _mods = value;
                Refresh();
            }
        }

        // für Tests
        internal IReadOnlyList<FKeyItem> Shown => _shown;
        internal Button ButtonFor(string key) => _buttons[_shown.FindIndex(k => k.Key == key)];

        /// <summary>Prüft die Verfügbarkeit neu; die Knöpfe werden nur neu gebaut, wenn sich etwas geändert hat. Billig genug für jede Eingabe.</summary>
        public void Refresh()
        {
            if (_keys == null) return;
            List<FKeyItem> now = Available(_keys(), _mods).ToList();
            if (!now.SequenceEqual(_shown)) Show(now);
        }

        /// <summary>Baut die Knöpfe neu (auch nach geänderter Tastenbelegung oder Sprache).</summary>
        public void Rebuild()
        {
            if (_keys == null) return;
            KeyMap map = _keys();
            Show(Available(map, _mods).ToList());
            IsVisible = States.Any(m => Bound(map, m).Any());
        }

        void Show(List<FKeyItem> items)
        {
            _shown.Clear();
            _shown.AddRange(items);
            _buttons.Clear();
            Keys.Children.Clear();
            foreach (FKeyItem item in _shown)
            {
                var button = new Button
                {
                    Focusable = false,
                    Content = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Children =
                        {
                            new TextBlock { Text = item.Key, Classes = { "key" }, VerticalAlignment = VerticalAlignment.Center },
                            new TextBlock { Text = item.Label, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center },
                        },
                    },
                };
                button.Classes.Add("fkey");
                ToolTip.SetTip(button, new KeyChord(_mods, item.Key).Display(KeyDisplay.Mac) + "  " + item.Label);
                string id = item.Id;
                button.Click += (_, _) => _execute?.Invoke(id);
                _buttons.Add(button);
                Keys.Children.Add(button);
            }
            Keys.Columns = Math.Max(1, _shown.Count);
        }

        /// <summary>Belegte Tasten mit registriertem Befehl, der jetzt ausführbar ist.</summary>
        IEnumerable<FKeyItem> Available(KeyMap map, Mods mods)
        {
            CommandContext? c = _context?.Invoke();
            return Bound(map, mods).Where(i => c != null && _commands!.CanExecute(i.Id, c));
        }

        /// <summary>Belegte Tasten mit registriertem Befehl (verfügbar oder nicht).</summary>
        IEnumerable<FKeyItem> Bound(KeyMap map, Mods mods)
        {
            for (int n = 1; n <= 12; n++)
            {
                string key = "F" + n;
                if (map.Lookup(new KeyChord(mods, key)) is { } id && _defs.TryGetValue(id, out CommandDef? def))
                    yield return new FKeyItem(key, id, L.T(def.Name));
            }
        }
    }
}
