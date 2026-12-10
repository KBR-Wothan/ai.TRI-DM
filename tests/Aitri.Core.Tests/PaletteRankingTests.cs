using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>Rangfolge der Befehlspalette mit Suchwörtern; ändert die Sprache, läuft daher nicht parallel zu anderen Sprachtests.</summary>
    [Collection(LanguageCollection.Name)]
    public class PaletteRankingTests : IDisposable
    {
        public void Dispose() => L.Init("de");

        static IReadOnlyList<CommandDef> Defs()
        {
            var r = new CommandRegistry();
            CoreCommands.Register(r);
            FileCommands.Register(r);
            ViewCommands.Register(r);
            UndoCommands.Register(r);
            return r.All.Where(d => d.InPalette).ToList();
        }

        static List<string> Ids(string query, IReadOnlyList<string>? recent = null)
            => PaletteRanking.Filter(Defs(), query, recent ?? Array.Empty<string>(), d => d.Id, d => L.T(d.Name), d => L.T(d.Keywords),
                d => d.Dangerous, StringComparer.CurrentCultureIgnoreCase).Select(d => d.Id).ToList();

        [Fact]
        public void Loeschen_RecycleFirst_PermanentAlsoListed()
        {
            L.Init("de");
            var ids = Ids("löschen");
            Assert.Contains("file.deletePermanent", ids);
            Assert.True(ids.IndexOf("file.delete") >= 0);
            Assert.True(ids.IndexOf("file.delete") < ids.IndexOf("file.deletePermanent"));
        }

        [Fact]
        public void Optionen_FindsSettings()
        {
            L.Init("de");
            Assert.Equal("app.settings", Ids("optionen").First());
        }

        [Fact]
        public void Tastatur_FindsKeymap()
        {
            L.Init("de");
            Assert.Contains("app.keymap", Ids("tastatur"));
            Assert.Equal("app.keymap", Ids("tastatur").First());
        }

        [Fact]
        public void English_Delete_RecycleFirst()
        {
            L.Init("en");
            var ids = Ids("delete");
            Assert.Contains("file.deletePermanent", ids);
            Assert.True(ids.IndexOf("file.delete") >= 0);
            Assert.True(ids.IndexOf("file.delete") < ids.IndexOf("file.deletePermanent"));
        }

        [Fact]
        public void Dangerous_BehindHarmless_AtEqualScore()
        {
            var harmless = new CommandDef("a.harmless", "Zebra", "Test", Keywords: "alpha");
            var dangerous = new CommandDef("a.danger", "Aaa", "Test", Keywords: "alpha", Dangerous: true);
            var ids = PaletteRanking.Filter(new[] { dangerous, harmless }, "alpha", new[] { "a.danger" }, d => d.Id, d => d.Name,
                d => d.Keywords, d => d.Dangerous, StringComparer.CurrentCultureIgnoreCase).Select(d => d.Id).ToList();
            Assert.Equal(new[] { "a.harmless", "a.danger" }, ids);
        }

        [Fact]
        public void KeywordHit_CountsAsStrongForKiRow()
        {
            L.Init("de");
            var def = Defs().Single(d => d.Id == "app.settings");
            int? score = FuzzyMatch.Score("optionen", L.T(def.Name), L.T(def.Keywords));
            Assert.NotNull(score);
            Assert.True(FuzzyMatch.IsStrong(score!.Value, "optionen"));
            // ein Treffer nur als Teilstück im Namen bleibt schwach
            Assert.False(FuzzyMatch.IsStrong(FuzzyMatch.Score("stellungen", "Einstellungen")!.Value, "stellungen"));
        }
    }
}
