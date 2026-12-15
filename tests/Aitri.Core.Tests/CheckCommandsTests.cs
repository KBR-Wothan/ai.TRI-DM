using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>Befehle von „Resilienz › Prüfen“ (U3): worauf sie wirken (Auswahl, Cursorzeile, Ordner des Tabs) und ihr Grund außerhalb von Windows.</summary>
    [Collection(LanguageCollection.Name)]
    public class CheckCommandsTests
    {
        public CheckCommandsTests() => L.Init("de");

        static readonly string Root = Path.Combine(Path.GetTempPath(), "aitri-fake-check");
        static string P(params string[] parts) => parts.Aggregate(Root, FsPath.Combine);

        static async Task<(Workspace Ws, CommandRegistry R, CommandContext C, FakeUiHost Ui)> Setup()
        {
            var fs = new FakeFileSystem()
                .AddDir(P("L"), FakeFileSystem.Dir("sub"), FakeFileSystem.File("a.txt"), FakeFileSystem.File("b.txt"))
                .AddDir(P("L", "sub"), FakeFileSystem.File("s1"));
            var p = new FakePlatform(fs);
            var ws = new Workspace(p, P("L"));
            await ws.Left.Active.NavigateAsync(P("L"));
            await ws.Right.Active.NavigateAsync(P("L"));
            var ui = new FakeUiHost();
            var s = new AppServices { Visits = new VisitStore(), Favorites = new Favorites(), Keys = KeyMap.FromTemplate("commander") };
            var r = new CommandRegistry();
            CoreCommands.Register(r);
            CheckCommands.Register(r);
            return (ws, r, new CommandContext { Ws = ws, Platform = p, Ui = ui, Services = s }, ui);
        }

        [Fact]
        public async Task Targets_MarkedItems_ElseCursor_ElseFolder()
        {
            var (ws, _, c, _) = await Setup();
            PanelTab tab = ws.Left.Active;
            tab.View.Cursor = 0;
            Assert.True(tab.View.Current!.IsParent);
            Assert.Equal(new[] { P("L") }, CheckCommands.Targets(c));   // Cursor auf „..“: der Ordner des Tabs

            Assert.True(tab.View.TrySelect("a.txt"));
            Assert.Equal(new[] { P("L", "a.txt") }, CheckCommands.Targets(c));

            Assert.True(tab.View.TrySelect("sub"));
            tab.View.ToggleMark();
            Assert.True(tab.View.TrySelect("b.txt"));
            tab.View.ToggleMark();
            Assert.Equal(new[] { P("L", "sub"), P("L", "b.txt") }.Order(), CheckCommands.Targets(c).Order());
        }

        [Fact]
        public async Task Execute_PassesSelection_OrWhyNotOffWindows()
        {
            var (ws, r, c, ui) = await Setup();
            Assert.True(ws.Left.Active.View.TrySelect("sub"));
            if (OperatingSystem.IsWindows())
            {
                Assert.True(await r.ExecuteAsync("check.audit", c));
                Assert.True(await r.ExecuteAsync("check.auditFolder", c));
                Assert.Equal(new[] { "OpenCheckAsync:" + P("L", "sub"), "OpenCheckAsync:" + P("L") }, ui.Calls.Where(x => x.StartsWith("OpenCheck", StringComparison.Ordinal)));
            }
            else
            {
                Assert.Equal("Prüfen gibt es bisher nur unter Windows.", r.WhyNot("check.audit", c));
                Assert.Equal("Prüfen gibt es bisher nur unter Windows.", r.WhyNot("check.auditFolder", c));
            }
        }

        /// <summary>
        /// <c>check.kiHints</c>: ohne eingerichtete Funktion nicht verfügbar, mit dem Grund des KI-Befehls; eingerichtet öffnet er das Prüffenster
        /// für die Auswahl und startet die Hinweise. Keine Tasten.
        /// </summary>
        [Fact]
        public async Task Command_KiHints_NotAvailableWithoutProvider()
        {
            var (ws, r, c, ui) = await Setup();
            Assert.True(ws.Left.Active.View.TrySelect("sub"));
            Assert.Empty(c.Services.Keys.Effective("check.kiHints"));
            CommandDef def = r.All.Single(d => d.Id == "check.kiHints");
            Assert.Equal("KI-Aufräum-Hinweise …", def.Name);
            Assert.Equal("Resilienz", def.Category);
            Assert.Equal("ki aufräumen hinweise kopie duplikat version alt groß installer download temp speicherplatz", def.Keywords);
            Assert.False(r.CanExecute("check.kiHints", c));
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal("Prüfen gibt es bisher nur unter Windows.", r.WhyNot("check.kiHints", c));
                return;
            }
            Assert.Equal("Für diese Funktion ist kein KI-Anbieter eingerichtet.", r.WhyNot("check.kiHints", c));
            c.Services.KiAvailable = f => f == KiFeature.ShortenNames;   // eine andere Funktion genügt nicht
            Assert.False(r.CanExecute("check.kiHints", c));
            Assert.False(await r.ExecuteAsync("check.kiHints", c));
            Assert.DoesNotContain(ui.Calls, x => x.StartsWith("OpenCheck", StringComparison.Ordinal));

            c.Services.KiAvailable = f => f == KiFeature.CleanupHints;
            Assert.True(r.CanExecute("check.kiHints", c));
            Assert.Null(r.WhyNot("check.kiHints", c));
            Assert.True(await r.ExecuteAsync("check.kiHints", c));
            Assert.Equal(new[] { "OpenCheckAsync:" + P("L", "sub") + " +hints" }, ui.Calls.Where(x => x.StartsWith("OpenCheck", StringComparison.Ordinal)));
        }
    }
}
