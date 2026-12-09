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
    /// Umschalt, Alt geben andere Belegungen). Nur Tasten, auf denen ein vorhandener Befehl liegt – Befehle späterer Stände gibt es nicht,
    /// also auch keine Platzhalter. Ein Klick führt den Befehl über die Registry aus; die Knöpfe nehmen den Fokus nicht. Hat die
    /// Tastenbelegung gar keine F-Tasten (Mac-Vorlage), ist die Leiste ausgeblendet.
    /// </summary>
    public partial class FKeyBar : UserControl
    {
        static readonly Mods[] States = { Mods.None, Mods.Shift, Mods.Ctrl, Mods.Alt };

        readonly Dictionary<string, CommandDef> _defs = new(StringComparer.Ordinal);
        readonly List<FKeyItem> _shown = new();
        readonly List<Button> _buttons = new();
        Func<KeyMap>? _keys;
        Action<string>? _execute;
        Mods _mods;

        public FKeyBar()
        {
            InitializeComponent();
        }

        /// <param name="keys">Die geltende Tastenbelegung (kann sich ändern; danach <see cref="Rebuild"/>).</param>
        /// <param name="execute">Führt einen Befehl über die Registry aus.</param>
        public void Init(CommandRegistry commands, Func<KeyMap> keys, Action<string> execute)
        {
            foreach (CommandDef d in commands.All) _defs[d.Id] = d;
            _keys = keys;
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
                Rebuild();
            }
        }

        // für Tests
        internal IReadOnlyList<FKeyItem> Shown => _shown;
        internal Button ButtonFor(string key) => _buttons[_shown.FindIndex(k => k.Key == key)];

        /// <summary>Baut die Knöpfe für die aktuellen Umschalttasten neu (auch nach geänderter Tastenbelegung oder Sprache).</summary>
        public void Rebuild()
        {
            _shown.Clear();
            _buttons.Clear();
            Keys.Children.Clear();
            if (_keys == null) return;
            KeyMap map = _keys();
            _shown.AddRange(ItemsFor(map, _mods));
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
            IsVisible = States.Any(m => ItemsFor(map, m).Any());
        }

        IEnumerable<FKeyItem> ItemsFor(KeyMap map, Mods mods)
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
