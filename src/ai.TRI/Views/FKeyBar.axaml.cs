using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace Aitri.Views
{
    /// <summary>
    /// F-Tasten-Leiste ganz unten (A5): zeigt alle wichtigen Belegungen auf einmal, in festen Plätzen (<see cref="FKeyBarLayout"/>), mit der
    /// Taste aus der geltenden Belegung. Ein Platz, dessen Befehl jetzt nicht verfügbar ist (<see cref="CommandRegistry.CanExecute"/> im
    /// aktuellen Kontext), wird blass (Deckkraft 0,45) statt ausgeblendet; ein Klick führt den Befehl wie die Taste aus (über den
    /// <see cref="CommandRunner"/>: ist er nicht verfügbar, erscheint der Grund). Plätze mit mehreren Befehlen (Sortieren, Laufwerke)
    /// öffnen bei Klick eine kleine Auswahl. Wird eine Umschalttaste gehalten (<see cref="Modifiers"/>), sind die zugehörigen Plätze
    /// hervorgehoben; die Plätze bleiben stehen. Neu geprüft wird bei jeder Änderung der Umschalttasten und über <see cref="Refresh"/>
    /// (das Hauptfenster ruft es nach Navigation, Befehlen und Eingaben in der Liste). Die Knöpfe nehmen den Fokus nicht. Für Bildschirmleser
    /// heißt jeder Platz „Beschriftung (Taste)“; ein blasser nennt als Hilfetext den Grund (<see cref="CommandRegistry.WhyNot"/>).
    /// </summary>
    public partial class FKeyBar : UserControl
    {
        /// <summary>Deckkraft eines nicht verfügbaren Platzes.</summary>
        public const double FadedOpacity = 0.45;

        readonly Dictionary<string, CommandDef> _defs = new(StringComparer.Ordinal);
        readonly List<FKeySlot> _shown = new();
        readonly List<bool> _available = new();
        readonly List<Button> _buttons = new();
        CommandRegistry? _commands;
        Func<KeyMap>? _keys;
        Func<CommandContext>? _context;
        Action<string>? _execute;
        Action? _restoreFocus;
        Mods _mods;
        ContextMenu? _choice;

        public FKeyBar()
        {
            InitializeComponent();
        }

        /// <param name="keys">Die geltende Tastenbelegung (kann sich ändern; danach <see cref="Rebuild"/>).</param>
        /// <param name="context">Frischer Kontext für die Prüfung, ob ein Befehl verfügbar ist.</param>
        /// <param name="execute">Führt einen Befehl über den <see cref="CommandRunner"/> aus (wie die Taste).</param>
        /// <param name="restoreFocus">Gibt der Liste den Fokus zurück (z. B. nachdem die Auswahl ohne Befehl geschlossen wurde).</param>
        public void Init(CommandRegistry commands, Func<KeyMap> keys, Func<CommandContext> context, Action<string> execute, Action? restoreFocus = null)
        {
            foreach (CommandDef d in commands.All) _defs[d.Id] = d;
            _commands = commands;
            _keys = keys;
            _context = context;
            _execute = execute;
            _restoreFocus = restoreFocus;
            Rebuild();
        }

        /// <summary>Die gedrückten Umschalttasten; die zugehörigen Plätze sind hervorgehoben.</summary>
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
        internal IReadOnlyList<FKeySlot> Shown => _shown;
        internal Button ButtonFor(string commandId) => _buttons[_shown.FindIndex(s => s.CommandIds.Contains(commandId))];
        internal bool IsFaded(string commandId) => ButtonFor(commandId).Opacity < 1;
        internal bool IsHot(string commandId) => ButtonFor(commandId).Classes.Contains("hot");
        internal ContextMenu? Choice => _choice;

        /// <summary>Prüft die Verfügbarkeit neu; die Knöpfe werden nur neu gebaut, wenn sich etwas geändert hat. Billig genug für jede Eingabe.</summary>
        public void Refresh()
        {
            if (_keys == null) return;
            List<FKeySlot> slots = Visible(_keys());
            List<bool> avail = slots.Select(Available).ToList();
            if (slots.Count == _shown.Count && slots.Zip(_shown).All(p => Same(p.First, p.Second)))
            {
                for (int i = 0; i < _buttons.Count; i++)
                {
                    _available[i] = avail[i];
                    Style(_buttons[i], _shown[i], avail[i]);
                }
                return;
            }
            Show(slots, avail);
        }

        /// <summary>Baut die Knöpfe neu (auch nach geänderter Tastenbelegung oder Sprache).</summary>
        public void Rebuild()
        {
            if (_keys == null) return;
            List<FKeySlot> slots = Visible(_keys());
            Show(slots, slots.Select(Available).ToList());
            IsVisible = slots.Count > 0;
        }

        static bool Same(FKeySlot a, FKeySlot b)
            => a.Label == b.Label && a.KeyText == b.KeyText && a.Modifier == b.Modifier && a.CommandIds.SequenceEqual(b.CommandIds);

        /// <summary>Die Plätze der geltenden Belegung, soweit ihre Befehle im Programm registriert sind.</summary>
        List<FKeySlot> Visible(KeyMap map)
            => FKeyBarLayout.Build(map).Where(s => s.CommandIds.Any(_defs.ContainsKey)).ToList();

        bool Available(FKeySlot slot)
        {
            CommandContext? c = _context?.Invoke();
            return c != null && slot.CommandIds.Any(id => _commands!.CanExecute(id, c));
        }

        /// <summary>Warum der (blasse) Platz nicht geht: der Grund seines ersten Befehls; nur für nicht verfügbare Plätze gefragt.</summary>
        string? Reason(FKeySlot slot)
        {
            CommandContext? c = _context?.Invoke();
            return c == null ? null : _commands!.WhyNot(slot.CommandIds[0], c);
        }

        void Style(Button button, FKeySlot slot, bool available)
        {
            button.Opacity = available ? 1 : FadedOpacity;
            AutomationProperties.SetHelpText(button, available ? null : Reason(slot));
            button.Classes.Set("hot", _mods != Mods.None && slot.Modifier == _mods);
        }

        void Show(List<FKeySlot> slots, List<bool> avail)
        {
            _shown.Clear();
            _shown.AddRange(slots);
            _available.Clear();
            _available.AddRange(avail);
            _buttons.Clear();
            Keys.Children.Clear();
            for (int i = 0; i < _shown.Count; i++)
            {
                FKeySlot slot = _shown[i];
                var button = new Button
                {
                    Focusable = false,
                    Content = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Children =
                        {
                            new TextBlock { Text = slot.KeyText, Classes = { "key" }, VerticalAlignment = VerticalAlignment.Center },
                            new TextBlock { Text = slot.Label, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center },
                        },
                    },
                };
                button.Classes.Add("fkey");
                Style(button, slot, avail[i]);
                ToolTip.SetTip(button, slot.KeyText + "  " + slot.Label);
                AutomationProperties.SetName(button, slot.Label + @" (" + slot.KeyText + @")");
                button.Click += (_, _) => Activate(button, slot);
                _buttons.Add(button);
                Keys.Children.Add(button);
            }
        }

        /// <summary>Ein Befehl: ausführen. Mehrere (Sortieren, Laufwerke): kleine Auswahl unter dem Knopf.</summary>
        void Activate(Button button, FKeySlot slot)
        {
            if (slot.CommandIds.Count == 1)
            {
                _execute?.Invoke(slot.CommandIds[0]);
                return;
            }
            var menu = new ContextMenu { Placement = PlacementMode.Top };
            KeyMap? map = _keys?.Invoke();
            bool picked = false;
            foreach (string id in slot.CommandIds)
            {
                string name = _defs.TryGetValue(id, out CommandDef? def) ? L.T(def.Name) : id;
                string? key = map == null ? null : KeyDisplay.First(map, id);
                var item = new MenuItem { Header = key == null ? name : name + "    " + key };
                string commandId = id;
                item.Click += (_, _) =>
                {
                    picked = true;
                    _choice = null;
                    _execute?.Invoke(commandId);
                };
                menu.Items.Add(item);
            }
            menu.Closed += (_, _) =>
            {
                if (!picked) _restoreFocus?.Invoke();   // nach einer Wahl gehört der Fokus dem Befehl (er kann eine Überlagerung öffnen)
            };
            _choice = menu;
            menu.Open(button);
        }
    }
}
