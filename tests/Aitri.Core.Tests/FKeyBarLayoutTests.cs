using System.Linq;
using Xunit;

namespace Aitri.Core.Tests
{
    [Collection(LanguageCollection.Name)]
    public class FKeyBarLayoutTests
    {
        public FKeyBarLayoutTests() => L.Init("de");

        static KeyChord K(string s) => KeyChord.Parse(s);

        [Fact]
        public void Build_Commander_AllSlotsInOrder()
        {
            var slots = FKeyBarLayout.Build(KeyMap.FromTemplate("commander"));
            Assert.Equal(new[]
            {
                "Umbenennen", "Ansehen", "Bearbeiten", "Kopieren", "Verschieben", "Neuer Ordner", "Papierkorb", "Neue Datei",
                "Endgültig löschen", "Laufwerk links/rechts", "Sortieren", "Alle Befehle",
            }, slots.Select(s => s.Label));
            Assert.Equal(new[]
            {
                "F2", "F3", "F4", "F5", "F6", "F7", "F8", "Umschalt+F4", "Umschalt+F8", "Alt+F1/F2", "Strg+F3…F6", "Strg+P",
            }, slots.Select(s => s.KeyText));
            Assert.Equal(new[] { "nav.drivesLeft", "nav.drivesRight" }, slots[9].CommandIds);
            Assert.Equal(new[] { "view.sortName", "view.sortExt", "view.sortDate", "view.sortSize" }, slots[10].CommandIds);
            Assert.Equal(Mods.Shift, slots[7].Modifier);
            Assert.Equal(Mods.Ctrl, slots[10].Modifier);
            Assert.Equal(Mods.Alt, slots[9].Modifier);
            Assert.Equal(Mods.None, slots[0].Modifier);
        }

        /// <summary>Explorer-Vorlage: eigene Aufteilung mit den Explorer-Kürzeln, die Zwischenablage zuerst.</summary>
        [Fact]
        public void Build_Explorer_OwnSlots()
        {
            var slots = FKeyBarLayout.Build(KeyMap.FromTemplate("explorer"));
            Assert.Equal(new[]
            {
                "Ausschneiden", "Kopieren", "Einfügen", "Umbenennen", "Papierkorb", "Neuer Ordner", "Suchen", "Neu laden", "Eigenschaften",
                "Kopieren nach", "Verschieben nach", "Alle Befehle",
            }, slots.Select(s => s.Label));
            Assert.Equal(new[]
            {
                "Strg+X", "Strg+C", "Strg+V", "F2", "Entf", "Strg+Umschalt+N", "F3", "F5", "Alt+Eingabe", "Umschalt+F5", "Umschalt+F6", "Strg+P",
            }, slots.Select(s => s.KeyText));
            Assert.Equal("clip.copy", slots[1].CommandIds[0]);
        }

        [Fact]
        public void Build_Mac_UsesMacKeys()
        {
            var slots = FKeyBarLayout.Build(KeyMap.FromTemplate("mac"));
            Assert.Equal(12, slots.Count);
            Assert.DoesNotContain(slots, s => s.KeyText.StartsWith("F") && s.KeyText.Length <= 3);
            Assert.Equal("⌘⇧C", slots.Single(s => s.CommandIds[0] == "file.copy").KeyText);
            Assert.Equal("⌘⌃⌥1 / ⌘⌃⌥2 / ⌘⌃⌥5 / ⌘⌃⌥6", slots.Single(s => s.Label == "Sortieren").KeyText);   // nicht fortlaufend
            Assert.Equal("⌘⌥← / ⌘⌥→", slots.Single(s => s.Label == "Laufwerk links/rechts").KeyText);
            Assert.Equal(Mods.Ctrl | Mods.Alt | Mods.Meta, slots.Single(s => s.Label == "Sortieren").Modifier);
        }

        [Fact]
        public void Build_CustomBinding_Reflected()
        {
            var keys = KeyMap.FromTemplate("commander");
            keys.Set("file.copy", new[] { K("Ctrl+Shift+K") });
            Assert.Equal("Strg+Umschalt+K", FKeyBarLayout.Build(keys).Single(s => s.Label == "Kopieren").KeyText);

            // eine andere Belegung nimmt F5 weg: Kopieren behält keine falsche Taste
            keys = KeyMap.FromTemplate("commander");
            keys.Set("tab.new", new[] { K("F5") });
            Assert.DoesNotContain(FKeyBarLayout.Build(keys), s => s.CommandIds.Contains("file.copy"));
        }

        [Fact]
        public void Build_UnboundCommand_SlotOmitted()
        {
            var keys = KeyMap.FromTemplate("commander");
            keys.Set("file.mkdir", System.Array.Empty<KeyChord>());
            var slots = FKeyBarLayout.Build(keys);
            Assert.DoesNotContain(slots, s => s.Label == "Neuer Ordner");
            Assert.Equal(11, slots.Count);

            // Gruppe mit einem unbelegten Mitglied: die übrigen bleiben
            keys.Set("view.sortExt", System.Array.Empty<KeyChord>());
            Assert.Equal(new[] { "view.sortName", "view.sortDate", "view.sortSize" }, slots.Count == 0 ? null : FKeyBarLayout.Build(keys).Single(s => s.Label == "Sortieren").CommandIds);
        }

        [Fact]
        public void Build_SortGroup_Range_OrSingles()
        {
            var keys = KeyMap.FromTemplate("commander");
            Assert.Equal("Strg+F3…F6", FKeyBarLayout.Build(keys).Single(s => s.Label == "Sortieren").KeyText);

            keys.Set("view.sortSize", new[] { K("Ctrl+F9") });                  // nicht mehr fortlaufend
            Assert.Equal("Strg+F3 / Strg+F4 / Strg+F5 / Strg+F9", FKeyBarLayout.Build(keys).Single(s => s.Label == "Sortieren").KeyText);

            keys.Set("view.sortSize", new[] { K("Alt+F6") });                   // andere Umschalttaste
            Assert.Equal("Strg+F3 / Strg+F4 / Strg+F5 / Alt+F6", FKeyBarLayout.Build(keys).Single(s => s.Label == "Sortieren").KeyText);
        }

        [Theory]
        [InlineData("commander")]
        [InlineData("mac")]
        public void Build_NoDuplicates_NoAltF4(string template)
        {
            var keys = KeyMap.FromTemplate(template);
            var slots = FKeyBarLayout.Build(keys);
            Assert.Equal(slots.Count, slots.Select(s => s.KeyText).Distinct().Count());
            Assert.Equal(slots.SelectMany(s => s.CommandIds).Count(), slots.SelectMany(s => s.CommandIds).Distinct().Count());
            Assert.DoesNotContain(slots, s => s.CommandIds.Contains("app.quit"));
            Assert.DoesNotContain(slots, s => s.KeyText.Contains("F4") && s.KeyText.StartsWith("Alt"));
            if (template == "commander") Assert.DoesNotContain(slots, s => s.KeyText == "Umschalt+F6");
        }
    }
}
