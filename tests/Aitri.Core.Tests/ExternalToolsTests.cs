using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Externe Betrachter und Editoren je Dateityp (<see cref="ExternalTools"/>) und die Befehle view.file, view.fileBuiltin, edit.file
    /// mit <see cref="FakeUiHost"/> und <see cref="StubShell"/> (startet nie ein Programm). In der Sprach-Sammlung wegen Meldungsvergleichen.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class ExternalToolsTests
    {
        public ExternalToolsTests() => L.Init("de");   // Sprache selbst setzen: die Reihenfolge der Klassen in der Sammlung ist nicht fest

        static ToolRule Rule(string ext, string program, string args = "%1") => new() { Extensions = ext, Program = program, Arguments = args };

        // ---- Regeln ----

        [Fact]
        public void ViewerFor_ExtensionLists_CaseInsensitive()
        {
            var tools = new ExternalTools
            {
                Viewers =
                [
                    Rule("txt", ""),                            // ohne Programm: zählt nicht
                    Rule("pdf", "leser"),
                    Rule("jpg; PNG ;*.heic, .webp", "bilder"),
                    Rule("PDF", "zweiter"),                     // die erste passende Regel gewinnt
                ],
                Editors = [Rule("md;TXT", "editor")],
            };

            Assert.Equal("leser", tools.ViewerFor("Rechnung.PDF")?.Program);
            Assert.Equal("leser", tools.ViewerFor("a.b.pdf")?.Program);
            Assert.Equal("bilder", tools.ViewerFor("foto.png")?.Program);
            Assert.Equal("bilder", tools.ViewerFor("Foto.JPG")?.Program);
            Assert.Equal("bilder", tools.ViewerFor("x.HEIC")?.Program);
            Assert.Equal("bilder", tools.ViewerFor("x.webp")?.Program);
            Assert.Equal("bilder", tools.ViewerFor(Path.Combine(Path.GetTempPath(), "ordner.pdf", "foto.png"))?.Program);   // nur der Name zählt
            Assert.Null(tools.ViewerFor("notiz.txt"));          // Regel ohne Programm
            Assert.Null(tools.ViewerFor("pdf"));                // ohne Endung
            Assert.Null(tools.ViewerFor(".pdf"));               // ".pdf" hat keine Endung (wie in der Liste)
            Assert.Null(tools.ViewerFor("foto.pngx"));
            Assert.Null(tools.ViewerFor("foto."));

            Assert.Equal("editor", tools.EditorFor("NOTIZ.txt")?.Program);
            Assert.Equal("editor", tools.EditorFor("liesmich.MD")?.Program);
            Assert.Null(tools.EditorFor("Rechnung.pdf"));       // Betrachter zählen nicht als Editoren
        }

        [Fact]
        public void Tools_SavedAndLoaded_CloneIndependent()
        {
            using var t = new TempTree("aitri-tools-");
            var store = new SettingsStore(new SettingsPlace(t.Dir("cfg"), false, true, null));
            var s = new AppSettings();
            s.Tools.Viewers.Add(Rule("pdf;jpg", "leser", "-view %1"));
            s.Tools.Editors.Add(Rule("txt", "editor"));

            AppSettings copy = s.Clone();
            copy.Tools.Viewers[0].Program = "anders";
            copy.Tools.Editors.Clear();
            Assert.Equal("leser", s.Tools.Viewers[0].Program);
            Assert.Single(s.Tools.Editors);

            store.Save(SettingsStore.SettingsFile, s);
            AppSettings back = store.Load<AppSettings>(SettingsStore.SettingsFile);
            ToolRule v = Assert.Single(back.Tools.Viewers);
            Assert.Equal(("pdf;jpg", "leser", "-view %1"), (v.Extensions, v.Program, v.Arguments));
            Assert.Equal("editor", Assert.Single(back.Tools.Editors).Program);
            Assert.Equal("%1", new ToolRule().Arguments);
        }

        [Fact]
        public void Tools_Repair_NullsFromHandEditedFile()
        {
            var tools = new ExternalTools { Viewers = null!, Editors = [null!, new ToolRule { Extensions = null!, Program = null!, Arguments = null! }] };
            tools.Repair();
            Assert.Empty(tools.Viewers);
            ToolRule r = Assert.Single(tools.Editors);
            Assert.Equal(("", "", "%1"), (r.Extensions, r.Program, r.Arguments));
        }

        // ---- Befehle ----

        sealed class Env : IDisposable
        {
            public required TempTree T;
            public required Workspace Ws;
            public required CommandRegistry R;
            public required CommandContext C;
            public required FakeUiHost Ui;
            public required AppServices S;
            public required StubShell Shell;
            public PanelTab Left => Ws.Left.Active;
            public Task<bool> Run(string id) => R.ExecuteAsync(id, C);

            public void Select(string name) => Assert.True(Left.View.TrySelect(name), name);

            public void Dispose()
            {
                foreach (var tab in Ws.Left.Tabs) tab.Dispose();
                foreach (var tab in Ws.Right.Tabs) tab.Dispose();
                T.Dispose();
            }
        }

        /// <summary>Links L (a.txt, b.pdf, "mit Leerzeichen.txt", Ordner sub), geladen und aktiv.</summary>
        static async Task<Env> Setup()
        {
            var t = new TempTree("aitri-view-");
            t.File("L/a.txt", "a");
            t.File("L/b.pdf", "%PDF");
            t.File("L/mit Leerzeichen.txt", "m");
            t.File("L/sub/s.txt", "s");
            var win = TestPlatform.Windows();
            var shell = new StubShell(win.Shell);
            var p = new TestPlatform(win.Fs, shell);
            var ws = new Workspace(p, t.P("L"));
            await ws.Left.Active.NavigateAsync(t.P("L"));
            var ui = new FakeUiHost();
            var s = new AppServices { Visits = new VisitStore(), Favorites = new Favorites(), Keys = KeyMap.FromTemplate("commander") };
            var r = new CommandRegistry();
            CoreCommands.Register(r);
            ViewCommands.Register(r);
            return new Env { T = t, Ws = ws, R = r, Ui = ui, S = s, Shell = shell, C = new CommandContext { Ws = ws, Platform = p, Ui = ui, Services = s } };
        }

        [Fact]
        public async Task ViewFile_NoRule_OpensBuiltin_WithFilesOfPanel()
        {
            using var e = await Setup();
            e.Select("b.pdf");

            Assert.True(await e.Run("view.file"));

            // nur Dateien (kein "..", kein Ordner), in Panelreihenfolge; Index der Datei unter dem Cursor
            var (files, index) = Assert.Single(e.Ui.ViewerOpens);
            Assert.Equal(new[] { e.T.P("L/a.txt"), e.T.P("L/b.pdf"), e.T.P("L/mit Leerzeichen.txt") }, files);
            Assert.Equal(1, index);
            Assert.Empty(e.Shell.OpenWithCalls);
        }

        [Fact]
        public async Task ViewFile_Rule_StartsProgram_InPanelFolder_BuiltinIgnoresRule()
        {
            using var e = await Setup();
            e.S.Settings.Tools.Viewers.Add(Rule("TXT", "leser", "/v %1"));
            e.Select("mit Leerzeichen.txt");

            Assert.True(await e.Run("view.file"));
            Assert.Equal(("leser", "/v %1", e.T.P("L/mit Leerzeichen.txt"), e.T.P("L")), Assert.Single(e.Shell.OpenWithCalls));
            Assert.Empty(e.Ui.ViewerOpens);

            Assert.True(await e.Run("view.fileBuiltin"));
            Assert.Single(e.Shell.OpenWithCalls);
            Assert.Equal(2, Assert.Single(e.Ui.ViewerOpens).Index);
        }

        [Fact]
        public async Task ViewFile_Folder_Hint_NothingOpened()
        {
            using var e = await Setup();
            e.Select("sub");
            Assert.True(e.R.CanExecute("view.file", e.C));       // Taste wirkt (Hinweis), statt still nichts zu tun
            Assert.False(e.R.CanExecute("edit.file", e.C));

            Assert.True(await e.Run("view.file"));
            Assert.True(await e.Run("view.fileBuiltin"));

            Assert.Equal(new[] { (L.T("Ordner lassen sich nicht ansehen."), false), (L.T("Ordner lassen sich nicht ansehen."), false) }, e.Ui.Notes);
            Assert.Empty(e.Ui.ViewerOpens);
            Assert.Empty(e.Shell.OpenWithCalls);

            e.Left.View.Cursor = 0;                               // ".."
            Assert.False(e.R.CanExecute("view.file", e.C));
            Assert.False(e.R.CanExecute("view.fileBuiltin", e.C));
        }

        [Fact]
        public async Task EditFile_NoRule_EditWithDefault_RuleStartsEditor()
        {
            using var e = await Setup();
            e.Select("a.txt");
            Assert.True(await e.Run("edit.file"));
            Assert.Equal(e.T.P("L/a.txt"), Assert.Single(e.Shell.Edited));

            e.S.Settings.Tools.Editors.Add(Rule("txt", "editor", "-n %1"));
            e.S.Settings.Tools.Viewers.Add(Rule("pdf", "leser"));
            Assert.True(await e.Run("edit.file"));
            Assert.Equal(("editor", "-n %1", e.T.P("L/a.txt"), e.T.P("L")), Assert.Single(e.Shell.OpenWithCalls));

            e.Select("b.pdf");                                    // Betrachterregel gilt nicht fürs Bearbeiten
            Assert.True(await e.Run("edit.file"));
            Assert.Equal(new[] { e.T.P("L/a.txt"), e.T.P("L/b.pdf") }, e.Shell.Edited);
        }

        /// <summary>
        /// F4 auf einer ausführbaren oder aktiven Datei, deren Typ kein „Bearbeiten“ kennt (z. B. .exe): nie mit dem Standardprogramm öffnen
        /// (das hieße: starten), sondern die Meldung (Ruling R40). Ein harmloser Typ ohne „Bearbeiten“ (PDF) öffnet weiter mit dem
        /// Standardprogramm; eine Editorregel gilt auch für ausführbare Typen.
        /// </summary>
        [Fact]
        public async Task EditFile_ExecutableWithoutEditVerb_NeverOpened_Message()
        {
            using var e = await Setup();
            e.T.File("L/programm.exe", "MZ");
            e.T.File("L/skript.BAT", "@echo aus");
            e.T.File("L/.cmd", "@echo aus");                      // nur Endung: Windows führt auch das aus
            await e.Left.RefreshAsync();
            e.Shell.HasEditVerb = _ => false;                     // kein Typ kennt hier „Bearbeiten“
            string message = L.T("Für diesen Dateityp ist kein Bearbeiten-Programm eingerichtet.");

            foreach (string name in new[] { "programm.exe", "skript.BAT", ".cmd" })
            {
                e.Ui.Notes.Clear();
                e.Select(name);
                Assert.True(await e.Run("edit.file"));
                Assert.Equal((message, false), Assert.Single(e.Ui.Notes));
            }
            Assert.Empty(e.Shell.Opened);                         // nie gestartet
            Assert.Empty(e.Shell.Edited);

            e.Ui.Notes.Clear();
            e.Select("b.pdf");                                    // harmlos: Standardprogramm
            Assert.True(await e.Run("edit.file"));
            Assert.Equal(e.T.P("L/b.pdf"), Assert.Single(e.Shell.Opened));
            Assert.Empty(e.Ui.Notes);

            e.S.Settings.Tools.Editors.Add(Rule("exe", "hexeditor"));   // eine Regel gilt weiterhin
            e.Select("programm.exe");
            Assert.True(await e.Run("edit.file"));
            Assert.Equal(("hexeditor", "%1", e.T.P("L/programm.exe"), e.T.P("L")), Assert.Single(e.Shell.OpenWithCalls));
            Assert.Single(e.Shell.Opened);
        }

        /// <summary>
        /// Die Liste der ausführbaren bzw. aktiven Typen (mindestens die aus Ruling R40 und die Ergänzungen aus Task 6a, auch die Typen von
        /// macOS), auch mit Punkten/Leerzeichen am Ende.
        /// </summary>
        [Theory]
        [InlineData("a.exe")] [InlineData("a.msi")] [InlineData("a.msp")] [InlineData("a.com")] [InlineData("a.scr")] [InlineData("a.bat")]
        [InlineData("a.cmd")] [InlineData("a.ps1")] [InlineData("a.psm1")] [InlineData("a.vbs")] [InlineData("a.vbe")] [InlineData("a.js")]
        [InlineData("a.jse")] [InlineData("a.wsf")] [InlineData("a.wsh")] [InlineData("a.hta")] [InlineData("a.cpl")] [InlineData("a.lnk")]
        [InlineData("a.url")] [InlineData("a.appref-ms")] [InlineData("a.reg")] [InlineData("a.jar")] [InlineData("A.EXE")]
        [InlineData("a.exe.")] [InlineData("a.exe ")] [InlineData(".bat")]
        [InlineData("a.msc")] [InlineData("a.pif")] [InlineData("a.msix")] [InlineData("a.appx")]
        [InlineData("a.app")] [InlineData("a.command")] [InlineData("a.pkg")] [InlineData("a.dmg")] [InlineData("a.tool")] [InlineData("a.workflow")]
        [InlineData("a.sh")] [InlineData("Rechner.APP")]
        public void ActiveTypes_Recognized(string name) => Assert.True(ViewCommands.IsActiveType(name), name);

        /// <summary>
        /// F4 auf einem ausführbaren Typ ohne „Bearbeiten“ (auch Typen von macOS): nie mit dem Standardprogramm öffnen (das hieße: starten),
        /// sondern die Meldung. Gefragt wird die Shell (<see cref="IShell.IsDangerousType"/>), die die Liste des Kerns kennt.
        /// </summary>
        [Theory]
        [InlineData("programm.exe")]
        [InlineData("start.appref-ms")]
        [InlineData("seite.hta")]
        [InlineData("Rechner.app")]
        [InlineData("skript.command")]
        public async Task Edit_DangerousTypes_NotOpened(string name)
        {
            using var e = await Setup();
            e.T.File("L/" + name, "x");
            await e.Left.RefreshAsync();
            e.Shell.HasEditVerb = _ => false;
            e.Select(name);

            Assert.True(await e.Run("edit.file"));

            Assert.Equal((L.T("Für diesen Dateityp ist kein Bearbeiten-Programm eingerichtet."), false), Assert.Single(e.Ui.Notes));
            Assert.Empty(e.Shell.Opened);
            Assert.Equal(e.T.P("L/" + name), Assert.Single(e.Shell.DangerousAsked));
        }

        /// <summary>Hält die Shell einen Typ für gefährlich, den die Liste nicht kennt (Windows: AssocIsDangerous), öffnet F4 ihn ebenso nicht.</summary>
        [Fact]
        public async Task Edit_ShellSaysDangerous_NotOpened()
        {
            using var e = await Setup();
            e.T.File("L/einstellung.xyz", "x");
            await e.Left.RefreshAsync();
            e.Shell.HasEditVerb = _ => false;
            e.Shell.IsDangerous = p => p.EndsWith(".xyz", StringComparison.Ordinal);
            e.Select("einstellung.xyz");

            Assert.True(await e.Run("edit.file"));

            Assert.Equal((L.T("Für diesen Dateityp ist kein Bearbeiten-Programm eingerichtet."), false), Assert.Single(e.Ui.Notes));
            Assert.Empty(e.Shell.Opened);
        }

        /// <summary>Ein harmloser Typ ohne „Bearbeiten“ (PDF) öffnet mit dem Standardprogramm, ohne Meldung.</summary>
        [Fact]
        public async Task Edit_Pdf_Opened()
        {
            using var e = await Setup();
            e.Shell.HasEditVerb = _ => false;
            e.Select("b.pdf");

            Assert.True(await e.Run("edit.file"));

            Assert.Equal(e.T.P("L/b.pdf"), Assert.Single(e.Shell.Opened));
            Assert.Equal(e.T.P("L/b.pdf"), Assert.Single(e.Shell.DangerousAsked));
            Assert.Empty(e.Ui.Notes);
        }

        [Theory]
        [InlineData("a.txt")] [InlineData("a.pdf")] [InlineData("a.docx")] [InlineData("exe")] [InlineData("a.exe.txt")] [InlineData("a")]
        public void HarmlessTypes_NotActive(string name) => Assert.False(ViewCommands.IsActiveType(name), name);

        [Fact]
        public async Task ProgramFails_ErrorMessage_NamesProgram()
        {
            using var e = await Setup();
            e.Select("a.txt");
            e.S.Settings.Tools.Viewers.Add(Rule("txt", "gibtsnicht.exe"));
            e.Shell.StartThrows = new FsException(FsError.NotFound, "gibtsnicht.exe", "Nicht (mehr) vorhanden");

            Assert.True(await e.Run("view.file"));
            var (message, error) = Assert.Single(e.Ui.Notes);
            Assert.True(error);
            Assert.Equal(L.F("{0} ließ sich nicht starten: {1}", "gibtsnicht.exe", "Nicht (mehr) vorhanden"), message);

            e.Ui.Notes.Clear();
            Assert.True(await e.Run("edit.file"));                 // ohne Editorregel: Bearbeiten des Systems scheitert
            (message, error) = Assert.Single(e.Ui.Notes);
            Assert.True(error);
            Assert.Equal(L.F("{0} lässt sich nicht bearbeiten: {1}", "a.txt", "Nicht (mehr) vorhanden"), message);
            Assert.Empty(e.Ui.ViewerOpens);
        }
    }
}
