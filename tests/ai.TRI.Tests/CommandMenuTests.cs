using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Aitri.Controls;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// <see cref="CommandMenu.Build"/> ohne Hauptfenster: Untermenüs (wie „Ansicht ›“ im Explorer), Auswahlpunkte, leere Untermenüs und
    /// Trennlinien. Die Befehle hier prüfen den Kontext nicht.
    /// </summary>
    public sealed class CommandMenuTests : IDisposable
    {
        public CommandMenuTests() => L.Init("de");
        public void Dispose() => L.Init(L.Detect());

        static readonly CommandContext NoContext = new() { Ws = null!, Platform = null!, Ui = null!, Services = null! };

        static CommandRegistry Commands(params string[] disabled)
        {
            var r = new CommandRegistry();
            foreach (string id in new[] { "a.one", "a.two", "b.one", "b.two", "c.one" })
                r.Add(new CommandDef(id, "Befehl " + id, "Test"), _ => !disabled.Contains(id), _ => Task.CompletedTask, _ => "geht nicht");
            return r;
        }

        [AvaloniaFact]
        public void Submenus_RadioChecks_SeparatorsTrimmed()
        {
            var ran = new List<string>();
            var sep = CommandMenuEntry.Separator;
            bool second = true;
            ContextMenu m = CommandMenu.Build(null, new[]
            {
                CommandMenuEntry.Sub("Ansicht", new CommandMenuEntry("a.one", "Eins", () => true), sep, new CommandMenuEntry("a.two")),
                CommandMenuEntry.Sub("Sortieren nach",
                    new CommandMenuEntry("b.one", "Name", () => !second) { Radio = true },
                    new CommandMenuEntry("b.two", "Größe", () => second) { Radio = true }, sep),
                CommandMenuEntry.Sub("Leer"),
                sep, sep,
                new CommandMenuEntry("c.one"),
                sep,
            }, Commands("a.two"), NoContext, KeyMap.FromTemplate(KeyMapTemplates.Commander), ran.Add);

            Assert.Null(CommandMenu.TitleOf(m));                              // ein Untermenü oben ist kein Kopf
            Assert.Equal(new[] { "c.one" }, CommandMenu.CommandItems(m).Select(CommandMenu.IdOf));
            Assert.Equal(new[] { "a.one", "a.two", "b.one", "b.two", "c.one" }, CommandMenu.AllCommandItems(m).Select(CommandMenu.IdOf));
            var subs = CommandMenu.Submenus(m);
            Assert.Equal(new[] { "Ansicht", "Sortieren nach" }, subs.Select(s => s.Label));    // leeres Untermenü entfällt
            Assert.Equal(new[] { "a.one", "a.two" }, subs[0].Ids);
            // keine doppelte und keine abschließende Trennlinie
            Assert.IsType<MenuItem>(m.Items.Cast<object>().Last());
            Assert.Single(m.Items.OfType<Separator>());

            MenuItem one = CommandMenu.AllCommandItems(m).Single(i => CommandMenu.IdOf(i) == "a.one");
            Assert.Equal(MenuItemToggleType.CheckBox, one.ToggleType);
            Assert.True(one.IsChecked);
            Assert.Equal("Eins", CommandMenu.HeaderOf(one).Name);
            MenuItem two = CommandMenu.AllCommandItems(m).Single(i => CommandMenu.IdOf(i) == "a.two");
            Assert.False(two.IsEnabled);
            Assert.Equal("geht nicht", ToolTip.GetTip(two));
            MenuItem size = CommandMenu.AllCommandItems(m).Single(i => CommandMenu.IdOf(i) == "b.two");
            Assert.Equal(MenuItemToggleType.Radio, size.ToggleType);
            Assert.True(size.IsChecked);

            CommandMenu.Click(m, "b.one");                                    // auch Einträge in Untermenüs lösen aus
            Assert.Equal(new[] { "b.one" }, ran);
        }

        /// <summary>Spec 4.12: „Resilienz“ = Prüfen, Trennlinie, Daten sichern, Wiederherstellen; der Platzhalter „Daten sichern (kommt noch)“ ist weg.</summary>
        [AvaloniaFact]
        public void Menu_Resilienz_HasBackupCommands_NoPlaceholder()
        {
            MainWindow.FeatureArea area = MainWindow.FeatureAreas.Single(a => a.Name == "Resilienz");
            Assert.Equal(new string?[] { "check.audit", "check.auditFolder", null, "backup.open", "backup.new", "backup.restore" }, area.Items.Select(i => i.CommandId));
            Assert.True(area.Items[2].IsSeparator);
            Assert.DoesNotContain(MainWindow.MenuBarMenus.SelectMany(a => a.Items), i => i.Planned != null);
            var r = new CommandRegistry();
            BackupCommands.Register(r);
            Assert.All(area.Items.Where(i => i.CommandId?.StartsWith("backup.", StringComparison.Ordinal) == true),
                i => Assert.Contains(r.All, d => d.Id == i.CommandId));
        }
    }
}
