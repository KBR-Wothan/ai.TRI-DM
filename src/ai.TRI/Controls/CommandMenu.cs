using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace Aitri.Controls
{
    /// <summary>
    /// Ein Eintrag eines Rechtsklickmenüs: der Befehl, wahlweise ein eigener Text (deutsch, über <see cref="L.T"/> angezeigt; sonst der
    /// Name des Befehls) und ein Häkchen (Abfrage beim Aufbau; null = keins). <see cref="Separator"/> trennt Gruppen.
    /// </summary>
    public sealed record CommandMenuEntry(string Id, string? Label = null, Func<bool>? IsChecked = null)
    {
        public static readonly CommandMenuEntry Separator = new("-");
    }

    /// <summary>
    /// Baut ein Rechtsklickmenü (A2) aus Befehlen: je Eintrag der Name, rechts daneben die geltende Taste (<see cref="KeyDisplay.First"/>;
    /// ohne Taste kein Tastentext). Ob ein Eintrag verfügbar ist, sagt <see cref="CommandRegistry.WhyNot"/> mit dem Kontext, mit dem der
    /// Eintrag auch ausgeführt wird (R1); nicht verfügbare sind deaktiviert, ihr Hinweis nennt den Grund. Oben steht wahlweise ein Kopf
    /// (deaktiviert): worauf das Menü wirkt. Ein Klick ruft <c>run</c> mit der Befehls-Id. Läuft auf dem UI-Thread, ohne Dateizugriff.
    /// </summary>
    public static class CommandMenu
    {
        const string TitleClass = "menuTitle";

        public static ContextMenu Build(string? title, IReadOnlyList<CommandMenuEntry> entries, CommandRegistry commands, CommandContext context,
            KeyMap keys, Action<string> run)
        {
            var items = new List<Control>();
            if (title != null)
            {
                var head = new MenuItem { Header = title, IsEnabled = false, FontWeight = FontWeight.SemiBold };
                head.Classes.Add(TitleClass);
                items.Add(head);
                items.Add(new Separator());
            }
            foreach (CommandMenuEntry e in entries)
            {
                if (ReferenceEquals(e, CommandMenuEntry.Separator))
                {
                    if (items.Count > 0 && items[^1] is not Separator) items.Add(new Separator());
                    continue;
                }
                CommandDef? def = commands.All.FirstOrDefault(d => d.Id == e.Id);
                string name = L.T(e.Label ?? def?.Name ?? e.Id);
                var item = new MenuItem { Header = WithKey(name, KeyDisplay.First(keys, e.Id)), Tag = e.Id };
                if (commands.WhyNot(e.Id, context) is { } why)
                {
                    item.IsEnabled = false;
                    ToolTip.SetTip(item, why);
                    ToolTip.SetShowOnDisabled(item, true);
                }
                if (e.IsChecked != null)
                {
                    item.ToggleType = MenuItemToggleType.CheckBox;
                    item.IsChecked = e.IsChecked();
                }
                string id = e.Id;
                item.Click += (_, _) => run(id);
                items.Add(item);
            }
            if (items.Count > 0 && items[^1] is Separator) items.RemoveAt(items.Count - 1);
            return new ContextMenu { ItemsSource = items };
        }

        /// <summary>Name, rechts daneben die Taste (gedämpft); ohne Taste nur der Name.</summary>
        static object WithKey(string name, string? key)
        {
            if (string.IsNullOrEmpty(key)) return name;
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            grid.Children.Add(new TextBlock { Text = name });
            var k = new TextBlock { Text = key, Margin = new Thickness(24, 0, 0, 0), Opacity = 0.6 };
            Grid.SetColumn(k, 1);
            grid.Children.Add(k);
            return grid;
        }

        /// <summary>
        /// Rechtsklick – oder, wo Strg+Klick wie ein Rechtsklick wirkt (Mac-Vorlage), Strg+Klick mit der linken Taste ohne weitere
        /// Umschalttasten.
        /// </summary>
        public static bool IsMenuPress(PointerPointProperties p, KeyModifiers m, bool ctrlClickIsRightClick)
            => p.IsRightButtonPressed || (ctrlClickIsRightClick && p.IsLeftButtonPressed && m == KeyModifiers.Control);

        /// <summary>Die Einträge mit Befehl (ohne Kopf und Trennlinien).</summary>
        internal static IReadOnlyList<MenuItem> CommandItems(ContextMenu menu)
            => menu.Items.OfType<MenuItem>().Where(i => i.Tag is string).ToList();

        /// <summary>Der Kopf (deaktivierte erste Zeile); null ohne Kopf.</summary>
        internal static string? TitleOf(ContextMenu menu)
            => menu.Items.OfType<MenuItem>().FirstOrDefault() is { Tag: null, Header: string t } ? t : null;

        /// <summary>Befehls-Id eines Eintrags.</summary>
        internal static string? IdOf(MenuItem item) => item.Tag as string;

        /// <summary>Für Tests: Name und Taste eines Eintrags (Taste null, wenn keine gezeigt wird).</summary>
        internal static (string Name, string? Key) HeaderOf(MenuItem item)
            => item.Header is Grid g
                ? (((TextBlock)g.Children[0]).Text ?? "", ((TextBlock)g.Children[1]).Text)
                : (item.Header as string ?? "", null);

        /// <summary>Löst den Eintrag mit der Befehls-Id aus (für Tests wie ein Klick).</summary>
        internal static void Click(ContextMenu menu, string id)
            => CommandItems(menu).Single(i => IdOf(i) == id).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }
}
