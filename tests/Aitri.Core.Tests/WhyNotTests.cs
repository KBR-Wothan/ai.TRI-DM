using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// <see cref="CommandRegistry.WhyNot"/>: null für einen ausführbaren Befehl, sonst der Grund – der eigene des Befehls oder der Vorgabetext.
    /// In der Sprach-Sammlung, weil die Texte verglichen werden.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class WhyNotTests
    {
        static readonly string Root = Path.Combine(Path.GetTempPath(), "aitri-fake-whynot");
        static string P(params string[] parts) => parts.Aggregate(Root, FsPath.Combine);

        /// <summary>Links P("L") mit Ordner "sub" und Datei "a.txt", rechts P("R"); Kern-, Datei- und Ansichtsbefehle registriert.</summary>
        static async Task<(CommandRegistry R, CommandContext C)> Setup(string template = KeyMapTemplates.Commander)
        {
            L.Init("de");
            var fs = new FakeFileSystem()
                .AddDir(P("L"), FakeFileSystem.Dir("sub"), FakeFileSystem.File("a.txt"))
                .AddDir(P("L", "sub"))
                .AddDir(P("R"));
            var p = new FakePlatform(fs);
            var ws = new Workspace(p, P("L"));
            await ws.Left.Active.NavigateAsync(P("L"));
            await ws.Right.Active.NavigateAsync(P("R"));
            var s = new AppServices { Visits = new VisitStore(), Favorites = new Favorites(), Keys = KeyMap.FromTemplate(template) };
            var r = new CommandRegistry();
            CoreCommands.Register(r);
            FileCommands.Register(r);
            ViewCommands.Register(r);
            return (r, new CommandContext { Ws = ws, Platform = p, Ui = new FakeUiHost(), Services = s });
        }

        [Fact]
        public async Task WhyNot_Executable_Null()
        {
            var (r, c) = await Setup();
            Assert.True(c.Ws.Active.Active.View.TrySelect("a.txt"));

            Assert.Null(r.WhyNot("view.file", c));
            Assert.Null(r.WhyNot("edit.file", c));
            Assert.Null(r.WhyNot("file.rename", c));
            Assert.Null(r.WhyNot("tab.new", c));
        }

        [Fact]
        public async Task WhyNot_CopyOnParent_NothingSelectedText()
        {
            var (r, c) = await Setup();
            var view = c.Ws.Active.Active.View;
            Assert.True(view.Current!.IsParent);   // gleich nach dem Laden steht der Cursor auf ".."

            Assert.Equal("„Kopieren“: nichts ausgewählt – mit ↑/↓ einen Eintrag wählen oder mit Einfg markieren.", r.WhyNot("file.copy", c));
            foreach (string id in new[] { "file.move", "file.delete", "file.deletePermanent", "file.rename", "file.openDefault",
                                          "view.file", "view.fileBuiltin", "edit.file" })
            {
                string name = L.T(r.All.Single(d => d.Id == id).Name);
                Assert.Equal(L.F("„{0}“: nichts ausgewählt – mit ↑/↓ einen Eintrag wählen oder mit {1} markieren.", name, "Einfg"), r.WhyNot(id, c));
            }

            // englisch
            L.Init("en");
            try
            {
                Assert.Equal("\"Copy\": nothing selected – use ↑/↓ to choose an entry or mark it with Ins.", r.WhyNot("file.copy", c));
            }
            finally { L.Init("de"); }
        }

        [Fact]
        public async Task WhyNot_MacTemplate_NamesItsMarkKey()
        {
            var (r, c) = await Setup(KeyMapTemplates.Mac);
            string space = new KeyChord(Mods.None, "Space").Display(OperatingSystem.IsMacOS());

            Assert.Equal($"„Kopieren“: nichts ausgewählt – mit ↑/↓ einen Eintrag wählen oder mit {space} markieren.", r.WhyNot("file.copy", c));

            // ohne Markiertaste: nur der Hinweis auf ↑/↓
            c.Services.Keys.Set("sel.toggle", Array.Empty<KeyChord>());
            Assert.Equal("„Kopieren“: nichts ausgewählt – mit ↑/↓ einen Eintrag wählen.", r.WhyNot("file.copy", c));
        }

        [Fact]
        public async Task WhyNot_OneTab_TabText()
        {
            var (r, c) = await Setup();

            Assert.Equal("Es ist nur ein Tab offen.", r.WhyNot("tab.close", c));
            Assert.Equal("Es ist nur ein Tab offen.", r.WhyNot("tab.next", c));
            Assert.Equal("Es ist nur ein Tab offen.", r.WhyNot("tab.prev", c));
            Assert.Equal("Kein Ordner im Verlauf.", r.WhyNot("nav.back", c));
            Assert.Equal("Kein Ordner im Verlauf.", r.WhyNot("nav.forward", c));

            c.Ws.Active.NewTab();
            Assert.Null(r.WhyNot("tab.close", c));
        }

        [Fact]
        public async Task WhyNot_NoOwnReason_DefaultText()
        {
            var (r, c) = await Setup();
            r.Add(new CommandDef("test.never", "Probe", "Test"), _ => false, _ => Task.CompletedTask);
            r.Add(new CommandDef("test.noReason", "Probe ohne Grund", "Test"), _ => false, _ => Task.CompletedTask, _ => null);
            r.Add(new CommandDef("test.throws", "Probe mit Fehler", "Test"), _ => false, _ => Task.CompletedTask,
                _ => throw new InvalidOperationException("kaputt"));

            Assert.Equal("„Probe“ ist gerade nicht möglich.", r.WhyNot("test.never", c));
            Assert.Equal("„Probe ohne Grund“ ist gerade nicht möglich.", r.WhyNot("test.noReason", c));
            Assert.Equal("„Probe mit Fehler“ ist gerade nicht möglich.", r.WhyNot("test.throws", c));
            // Befehl mit eigenem Grund, der hier nicht passt (Ordner unter dem Cursor bei „Bearbeiten“): Vorgabetext
            Assert.True(c.Ws.Active.Active.View.TrySelect("sub"));
            Assert.Equal("„Bearbeiten“ ist gerade nicht möglich.", r.WhyNot("edit.file", c));
            Assert.Equal("„nicht.da“ ist gerade nicht möglich.", r.WhyNot("nicht.da", c));
        }
    }
}
