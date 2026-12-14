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
    /// Name des Befehls) und ein Häkchen (Abfrage beim Aufbau; null = keins; mit <see cref="Radio"/> als Punkt einer Auswahl, etwa
    /// „Sortieren nach“). <see cref="Separator"/> trennt Gruppen; <see cref="Sub"/> ist ein Untermenü (wie „Ansicht ›“ im Explorer).
    /// </summary>
    public sealed record CommandMenuEntry(string Id, string? Label = null, Func<bool>? IsChecked = null)
    {
        public static readonly CommandMenuEntry Separator = new("-");

        /// <summary>Häkchen als Auswahlpunkt (eine von mehreren Möglichkeiten) statt als Kontrollkästchen.</summary>
        public bool Radio { get; init; }

        /// <summary>Die Einträge des Untermenüs; null = ein Befehl.</summary>
        public IReadOnlyList<CommandMenuEntry>? Children { get; init; }

        /// <summary>Ein Untermenü mit dem Text <paramref name="label"/> (deutsch, über <see cref="L.T"/> angezeigt).</summary>
        public static CommandMenuEntry Sub(string label, params CommandMenuEntry[] children) => new("", label) { Children = children };
    }

    /// <summary>
    /// Eine eigene Aktion eines Rechtsklickmenüs (<see cref="CommandMenu.Build(string?, IReadOnlyList{MenuAction?})"/>): Kennung (für Tests),
    /// angezeigter Name, Taste (null = keine), Grund, warum sie nicht verfügbar ist (null = verfügbar), und was ein Klick tut.
    /// </summary>
    public sealed record MenuAction(string Id, string Name, string? Key, string? WhyNot, Action Run);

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
            List<Control> items = Head(title);
            items.AddRange(Items(entries, commands, context, keys, run));
            return new ContextMenu { ItemsSource = items };
        }

        /// <summary>
        /// Ein Menü aus eigenen Aktionen eines Fensters (ohne Befehlsliste, etwa die Befunde in „Prüfen“), aufgebaut wie die übrigen: Kopf,
        /// Name mit Taste, nicht verfügbare deaktiviert mit Grund als Hinweis. null in <paramref name="actions"/> trennt Gruppen.
        /// </summary>
        public static ContextMenu Build(string? title, IReadOnlyList<MenuAction?> actions)
        {
            List<Control> items = Head(title);
            foreach (MenuAction? a in actions)
            {
                if (a == null)
                {
                    if (items.Count > 0 && items[^1] is not Separator) items.Add(new Separator());
                    continue;
                }
                var item = new MenuItem { Header = WithKey(a.Name, a.Key), Tag = a.Id };
                if (a.WhyNot is { } why)
                {
                    item.IsEnabled = false;
                    ToolTip.SetTip(item, why);
                    ToolTip.SetShowOnDisabled(item, true);
                }
                Action run = a.Run;
                item.Click += (_, _) => run();
                items.Add(item);
            }
            while (items.Count > 0 && items[^1] is Separator) items.RemoveAt(items.Count - 1);
            return new ContextMenu { ItemsSource = items };
        }

        static List<Control> Head(string? title)
        {
            var items = new List<Control>();
            if (title == null) return items;
            var head = new MenuItem { Header = title, IsEnabled = false, FontWeight = FontWeight.SemiBold };
            head.Classes.Add(TitleClass);
            items.Add(head);
            items.Add(new Separator());
            return items;
        }

        static List<Control> Items(IReadOnlyList<CommandMenuEntry> entries, CommandRegistry commands, CommandContext context, KeyMap keys,
            Action<string> run)
        {
            var items = new List<Control>();
            foreach (CommandMenuEntry e in entries)
            {
                if (ReferenceEquals(e, CommandMenuEntry.Separator))
                {
                    if (items.Count > 0 && items[^1] is not Separator) items.Add(new Separator());
                    continue;
                }
                if (e.Children != null)
                {
                    List<Control> children = Items(e.Children, commands, context, keys, run);
                    if (children.Count > 0) items.Add(new MenuItem { Header = L.T(e.Label ?? ""), ItemsSource = children });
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
                    item.ToggleType = e.Radio ? MenuItemToggleType.Radio : MenuItemToggleType.CheckBox;
                    item.IsChecked = e.IsChecked();
                }
                string id = e.Id;
                item.Click += (_, _) => run(id);
                items.Add(item);
            }
            while (items.Count > 0 && items[^1] is Separator) items.RemoveAt(items.Count - 1);
            return items;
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

        /// <summary>Die Einträge mit Befehl der obersten Ebene (ohne Kopf, Trennlinien und Untermenüs).</summary>
        internal static IReadOnlyList<MenuItem> CommandItems(ContextMenu menu)
            => menu.Items.OfType<MenuItem>().Where(i => i.Tag is string).ToList();

        /// <summary>Alle Einträge mit Befehl, auch die der Untermenüs (in der Reihenfolge des Menüs).</summary>
        internal static IReadOnlyList<MenuItem> AllCommandItems(ContextMenu menu) => Flatten(menu.Items.OfType<MenuItem>()).ToList();

        static IEnumerable<MenuItem> Flatten(IEnumerable<MenuItem> items)
        {
            foreach (MenuItem i in items)
            {
                if (i.Tag is string) yield return i;
                else if (i.ItemsSource is IEnumerable<Control> children) foreach (MenuItem c in Flatten(children.OfType<MenuItem>())) yield return c;
            }
        }

        /// <summary>Die Untermenüs der obersten Ebene: ihr Text und die Befehls-Ids darin.</summary>
        internal static IReadOnlyList<(string Label, string[] Ids)> Submenus(ContextMenu menu)
            => menu.Items.OfType<MenuItem>().Where(i => i.Tag == null && i.ItemsSource is IEnumerable<Control>)
                .Select(i => (i.Header as string ?? "", Flatten(((IEnumerable<Control>)i.ItemsSource!).OfType<MenuItem>()).Select(c => (string)c.Tag!).ToArray()))
                .ToList();

        /// <summary>Der Kopf (deaktivierte erste Zeile); null ohne Kopf.</summary>
        internal static string? TitleOf(ContextMenu menu)
            => menu.Items.OfType<MenuItem>().FirstOrDefault() is { Tag: null, Header: string t } head && head.Classes.Contains(TitleClass) ? t : null;

        /// <summary>Befehls-Id eines Eintrags.</summary>
        internal static string? IdOf(MenuItem item) => item.Tag as string;

        /// <summary>Für Tests: Name und Taste eines Eintrags (Taste null, wenn keine gezeigt wird).</summary>
        internal static (string Name, string? Key) HeaderOf(MenuItem item)
            => item.Header is Grid g
                ? (((TextBlock)g.Children[0]).Text ?? "", ((TextBlock)g.Children[1]).Text)
                : (item.Header as string ?? "", null);

        /// <summary>Löst den Eintrag mit der Befehls-Id aus (für Tests wie ein Klick).</summary>
        internal static void Click(ContextMenu menu, string id)
            => AllCommandItems(menu).Single(i => IdOf(i) == id).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }
}
