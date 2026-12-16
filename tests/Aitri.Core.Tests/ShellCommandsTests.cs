using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Testing;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Shell mit Eigenschaftenfenster und Windows-Menü, die beides nur aufzeichnet (es öffnet sich nie ein Fenster); alles andere reicht sie an
    /// <c>inner</c> durch (ohne: nicht unterstützt – genug für Befehlslisten wie <see cref="KeyMapTests.AllCommands"/>).
    /// </summary>
    public sealed class MenuShell(IShell? inner = null) : IShell
    {
        IShell Inner => inner ?? throw new NotSupportedException();

        /// <summary>Aufrufe von <see cref="ShowProperties"/> (Pfade).</summary>
        public List<string[]> PropertiesCalls { get; } = new();

        /// <summary>Aufrufe des Windows-Menüs (Pfade).</summary>
        public List<string[]> MenuCalls { get; } = new();

        public bool CanShowProperties => true;
        public void ShowProperties(IReadOnlyList<string> paths)
        {
            lock (PropertiesCalls) PropertiesCalls.Add(paths.ToArray());
        }

        public bool HasSystemContextMenu => true;

        /// <summary>„Öffnen mit“ des Systems vorhanden (Vorgabe: nein); der Dialog selbst öffnet sich nie.</summary>
        public bool HasSystemDialogs { get; set; }

        public Task<SystemMenuResult> ShowSystemContextMenuAsync(IReadOnlyList<string> paths, nint ownerWindow, int screenX, int screenY, CancellationToken ct)
        {
            lock (MenuCalls) MenuCalls.Add(paths.ToArray());
            return Task.FromResult(SystemMenuResult.Dismissed);
        }

        public bool CanRecycle(string path) => Inner.CanRecycle(path);
        public IReadOnlyList<RecycleFailure> Recycle(IReadOnlyList<string> paths) => Inner.Recycle(paths);
        public RecycleFailure? RestoreFromRecycleBin(string originalPath, DateTime recycledAfterUtc) => Inner.RestoreFromRecycleBin(originalPath, recycledAfterUtc);
        public bool CanRestoreFromRecycleBin(string originalPath, DateTime recycledAfterUtc) => Inner.CanRestoreFromRecycleBin(originalPath, recycledAfterUtc);
        public void OpenWithDefault(string path) => Inner.OpenWithDefault(path);
        public bool EditWithDefault(string path) => Inner.EditWithDefault(path);
        public bool IsDangerousType(string path) => Inner.IsDangerousType(path);
        public void OpenWith(string program, string arguments, string path, string workingDir) => Inner.OpenWith(program, arguments, path, workingDir);
        public void RunInTerminal(string? command, string workingDir) => Inner.RunInTerminal(command, workingDir);
        public void RunInTerminal(string? command, string workingDir, TerminalOptions options) => Inner.RunInTerminal(command, workingDir, options);
        public bool CanRunAsAdmin => inner?.CanRunAsAdmin ?? false;
        public byte[]? IconPng(string path, bool isDir, int size) => Inner.IconPng(path, isDir, size);
        public IReadOnlyList<string> WhoLocks(string path) => Inner.WhoLocks(path);
        public IDirWatcher Watch(string dir) => Inner.Watch(dir);
        public IDirWatcher WatchTree(string dir) => Inner.WatchTree(dir);
    }

    /// <summary>
    /// Windows-Anbindung (Konzept 5.4) über die Befehle: Terminal hier (Ordner des Tabs, im Listen-Tab der der Cursorzeile, im zip der Ordner
    /// des zip), Eigenschaften (Markierte bzw. Cursorzeile; aus verschiedenen Ordnern nur die Cursorzeile mit Hinweis; im zip die eigene
    /// Anzeige) und Weitere Optionen (Windows) (nur mit Windows-Menü der Shell, nicht im zip). Es startet nichts und es öffnet sich kein Fenster.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public sealed class ShellCommandsTests
    {
        public ShellCommandsTests() => L.Init("de");

        sealed class Env : IDisposable
        {
            public required TempTree T;
            public required Workspace Ws;
            public required CommandRegistry R;
            public required FakeUiHost Ui;
            public required AppServices S;
            public required IPlatform P;
            public required StubShell Stub;
            public MenuShell? Menu;
            public PanelTab Left => Ws.Left.Active;
            public string Akten => T.P("Akten");
            public string Zip => T.P("Akten/Archiv.zip");

            public CommandContext C(bool emptyArea = false) => new() { Ws = Ws, Platform = P, Ui = Ui, Services = S, EmptyArea = emptyArea };
            public Task<bool> Run(string id, bool emptyArea = false) => R.ExecuteAsync(id, C(emptyArea));
            public string? WhyNot(string id) => R.WhyNot(id, C());
            public void Select(string name) => Assert.True(Ws.Active.Active.View.TrySelect(name), name);

            /// <summary>Cursor auf "..".</summary>
            public void SelectParent()
            {
                int row = Ws.Active.Active.View.Visible.ToList().FindIndex(i => i.IsParent);
                Assert.True(row >= 0, "..");
                Ws.Active.Active.View.Cursor = row;
            }

            public void Mark(params string[] names)
            {
                foreach (string n in names)
                {
                    Select(n);
                    Ws.Active.Active.View.ToggleMark();
                }
            }

            /// <summary>Öffnet Archiv.zip im linken Tab (Enter auf dem Archiv).</summary>
            public async Task OpenZip()
            {
                Select("Archiv.zip");
                Assert.True(await Run("nav.open"));
                Assert.IsType<ZipSource>(Left.List);
            }

            /// <summary>
            /// Links eine flache Liste über Akten: Rechnungen\R-1043.pdf, Rechnungen\R-1100.pdf, Briefe\Brief.txt (Einträge aus zwei Ordnern).
            /// </summary>
            public Task ShowFlat()
                => Left.ShowListAsync(new TestListSource("Flach: Akten", Akten,
                [
                    TestListSource.Entry(T.P("Akten/Rechnungen"), "R-1043.pdf", relDir: "Rechnungen"),
                    TestListSource.Entry(T.P("Akten/Rechnungen"), "R-1100.pdf", relDir: "Rechnungen"),
                    TestListSource.Entry(T.P("Akten/Briefe"), "Brief.txt", relDir: "Briefe"),
                ], ListKind.Flat));

            public void Dispose()
            {
                foreach (var tab in Ws.Left.Tabs.Concat(Ws.Right.Tabs)) tab.Dispose();
                S.ZipTemp?.Dispose();
                T.Dispose();
            }
        }

        /// <summary>
        /// Links Akten mit Archiv.zip (Notiz.txt, Rechnungen\R-1043.pdf), Rechnungen\R-1043.pdf und R-1100.pdf, Briefe\Brief.txt und Notiz.txt;
        /// rechts Ziel. <paramref name="menu"/>: die Shell hat Eigenschaften und Windows-Menü (<see cref="MenuShell"/>), sonst keins von beiden.
        /// </summary>
        static async Task<Env> Setup(bool menu = true)
        {
            var t = new TempTree("aitri-shellcmd-");
            using (MemoryStream zip = ZipFixtures.Make(("Notiz.txt", "Hallo aus dem zip"), ("Rechnungen/R-1043.pdf", "%PDF-1.4")))
                t.File("Akten/Archiv.zip", zip.ToArray());
            t.File("Akten/Rechnungen/R-1043.pdf", "%PDF-1.4 a");
            t.File("Akten/Rechnungen/R-1100.pdf", "%PDF-1.4 b");
            t.File("Akten/Briefe/Brief.txt", "Musterstadt");
            t.File("Akten/Notiz.txt", "Notiz");
            t.Dir("Ziel");
            var win = TestPlatform.Windows();
            var stub = new StubShell(win.Shell);
            MenuShell? menuShell = menu ? new MenuShell(stub) : null;
            var p = new TestPlatform(win.Fs, menuShell ?? (IShell)stub);
            var ws = new Workspace(p, t.P("Akten"));
            await ws.Left.Active.NavigateAsync(t.P("Akten"));
            await ws.Right.Active.NavigateAsync(t.P("Ziel"));
            var s = new AppServices
            {
                Visits = new VisitStore(),
                Favorites = new Favorites(),
                Keys = KeyMap.FromTemplate("commander"),
                ZipTemp = new ZipTemp(t.Dir("tmp")),
            };
            var r = new CommandRegistry();
            CoreCommands.Register(r);
            FileCommands.Register(r);
            ViewCommands.Register(r);
            ShellCommands.Register(r, p.Shell);
            return new Env { T = t, Ws = ws, R = r, Ui = new FakeUiHost(), S = s, P = p, Stub = stub, Menu = menuShell };
        }

        // ---- Terminal hier ----

        [Fact]
        public async Task Terminal_ActiveFolder_ListTabCursorFolder_ZipContainingFolder()
        {
            using Env e = await Setup();
            // Ordner-Tab: sein Ordner, ohne Befehl
            e.Select("Notiz.txt");
            Assert.True(await e.Run("nav.terminal"));
            Assert.Equal(((string?)null, e.Akten), e.Stub.Terminals.Last());

            // Listen-Tab: der Ordner der Cursorzeile
            await e.ShowFlat();
            e.Left.View.Cursor = e.Left.View.Visible.ToList().FindIndex(i => i.Entry.Name == "Brief.txt");
            Assert.True(await e.Run("nav.terminal"));
            Assert.Equal(((string?)null, e.T.P("Akten/Briefe")), e.Stub.Terminals.Last());

            // zip-Tab: der Ordner, in dem das zip liegt – auch in einem Ordner des zip
            await e.Left.NavigateAsync(e.Akten);
            await e.OpenZip();
            e.Select("Rechnungen");
            Assert.True(await e.Run("nav.open"));
            Assert.True(await e.Run("nav.terminal"));
            Assert.Equal(((string?)null, e.Akten), e.Stub.Terminals.Last());
            Assert.Equal(3, e.Stub.Terminals.Count);
            Assert.Empty(e.Ui.Notes);
        }

        [Fact]
        public async Task Terminal_StartFails_Notified()
        {
            using Env e = await Setup();
            e.Stub.TerminalThrows = new FsException(FsError.NotFound, e.Akten, "Programm fehlt (Test)");
            Assert.True(await e.Run("nav.terminal"));
            Assert.Equal(("Programm fehlt (Test)", true), Assert.Single(e.Ui.Notes));
        }

        /// <summary>
        /// Auf einem Ordner (Rechtsklickmenü wie im Explorer): in diesem Ordner; auf einer Datei und im zip nicht verfügbar. Als Administrator nur
        /// über den eigenen Befehl. Die Wahl der Einstellungen und der Ordner des anderen Panels (AITRI_OTHER) gehen mit.
        /// </summary>
        [Fact]
        public async Task TerminalFolder_InThatFolder_AdminOnlyByOwnCommand_SettingsAndOtherPanel()
        {
            using Env e = await Setup();
            e.S.Settings.Terminal = new TerminalSettings { Shell = TerminalShell.PowerShell, UseWindowsTerminal = false, WtProfile = "Dev", ExtraArgs = "-NoLogo" };
            e.Select("Rechnungen");
            Assert.True(await e.Run("nav.terminalFolder"));
            Assert.Equal(((string?)null, e.T.P("Akten/Rechnungen")), e.Stub.Terminals.Last());
            TerminalOptions o = e.Stub.TerminalOptionsSeen.Last();
            Assert.Equal(new TerminalOptions(TerminalShell.PowerShell, false, false) { Profile = "Dev", ExtraArgs = "-NoLogo", OtherDir = e.T.P("Ziel") }, o);

            Assert.True(await e.Run("nav.terminalFolderAdmin"));
            Assert.Equal(e.T.P("Akten/Rechnungen"), e.Stub.Terminals.Last().WorkingDir);
            Assert.True(e.Stub.TerminalOptionsSeen.Last().Admin);

            // „In Terminal öffnen“ bleibt beim Ordner des Tabs, auch mit dem Cursor auf einem Ordner; als Administrator ebenso
            Assert.True(await e.Run("nav.terminal"));
            Assert.Equal(e.Akten, e.Stub.Terminals.Last().WorkingDir);
            Assert.False(e.Stub.TerminalOptionsSeen.Last().Admin);
            Assert.True(await e.Run("nav.terminalAdmin"));
            Assert.Equal(e.Akten, e.Stub.Terminals.Last().WorkingDir);
            Assert.True(e.Stub.TerminalOptionsSeen.Last().Admin);

            // auf einer Datei: kein Ordner
            e.Select("Notiz.txt");
            Assert.NotNull(e.WhyNot("nav.terminalFolder"));
            Assert.NotNull(e.WhyNot("nav.terminalFolderAdmin"));
            int count = e.Stub.Terminals.Count;
            Assert.False(await e.Run("nav.terminalFolder"));
            Assert.Equal(count, e.Stub.Terminals.Count);

            // im zip: Ordner des zip nicht
            await e.OpenZip();
            e.Select("Rechnungen");
            Assert.NotNull(e.WhyNot("nav.terminalFolder"));
            Assert.Empty(e.Ui.Notes);
        }

        /// <summary>Eine alte settings.json ohne „Terminal“ (null): wie bisher (Automatisch, Windows Terminal), nie als Administrator.</summary>
        [Fact]
        public async Task Terminal_NoTerminalSettings_Defaults()
        {
            using Env e = await Setup();
            e.S.Settings.Terminal = null!;
            Assert.True(await e.Run("nav.terminal"));
            TerminalOptions o = e.Stub.TerminalOptionsSeen.Last();
            Assert.Equal(TerminalShell.Auto, o.Shell);
            Assert.True(o.WindowsTerminal);
            Assert.False(o.Admin);
        }

        // ---- Eigenschaften ----

        [Fact]
        public async Task Properties_MarkedOrCursor_MixedFolders_CursorOnlyWithHint()
        {
            using Env e = await Setup();
            MenuShell shell = e.Menu!;
            // Markierte (im selben Ordner): ein gemeinsames Fenster
            e.Mark("Notiz.txt", "Rechnungen");
            Assert.True(await e.Run("file.properties"));
            Assert.Equal(new[] { e.T.P("Akten/Notiz.txt"), e.T.P("Akten/Rechnungen") }, Assert.Single(shell.PropertiesCalls).Order(StringComparer.Ordinal));

            // ohne Markierung: die Cursorzeile
            e.Left.View.UnmarkAll();
            e.Select("Archiv.zip");
            Assert.True(await e.Run("file.properties"));
            Assert.Equal(new[] { e.Zip }, shell.PropertiesCalls[^1]);
            Assert.Empty(e.Ui.Notes);

            // Listen-Tab: Markierte aus zwei Ordnern → nur die Cursorzeile, mit Hinweis
            await e.ShowFlat();
            List<FileItem> rows = e.Left.View.Visible.ToList();
            rows.Single(i => i.Entry.Name == "R-1043.pdf").Marked = true;
            rows.Single(i => i.Entry.Name == "Brief.txt").Marked = true;
            e.Left.View.Cursor = rows.FindIndex(i => i.Entry.Name == "Brief.txt");
            Assert.True(await e.Run("file.properties"));
            Assert.Equal(new[] { e.T.P("Akten/Briefe/Brief.txt") }, shell.PropertiesCalls[^1]);
            Assert.Equal(("Die Einträge liegen in verschiedenen Ordnern – es gilt nur die Zeile unter dem Cursor.", false), Assert.Single(e.Ui.Notes));

            // Listen-Tab, Markierte aus einem Ordner: alle (echte Pfade)
            rows.Single(i => i.Entry.Name == "Brief.txt").Marked = false;
            rows.Single(i => i.Entry.Name == "R-1100.pdf").Marked = true;
            Assert.True(await e.Run("file.properties"));
            Assert.Equal(new[] { e.T.P("Akten/Rechnungen/R-1043.pdf"), e.T.P("Akten/Rechnungen/R-1100.pdf") }, shell.PropertiesCalls[^1].Order(StringComparer.Ordinal));
            Assert.Equal(4, shell.PropertiesCalls.Count);
            Assert.Empty(e.Ui.ZipInfos);
        }

        [Fact]
        public async Task Properties_InZip_ShowsEntryInfo()
        {
            using Env e = await Setup();
            await e.OpenZip();
            e.Select("Notiz.txt");
            Assert.True(await e.Run("file.properties"));
            var (node, archive) = Assert.Single(e.Ui.ZipInfos);
            Assert.Equal("Notiz.txt", node.Inner);
            Assert.Equal(17, node.Size);
            Assert.Equal(e.Zip, archive);
            Assert.Empty(e.Menu!.PropertiesCalls);   // virtuelle Pfade gehen nie an Windows
            // auch ein Ordner im zip: die eigene Anzeige
            e.Select("Rechnungen");
            Assert.True(await e.Run("file.properties"));
            Assert.Equal("Rechnungen", e.Ui.ZipInfos[^1].Node.Inner);
            Assert.Empty(e.Menu.PropertiesCalls);
        }

        // ---- Weitere Optionen (Windows) ----

        [Fact]
        public async Task SystemMenu_NotRegistered_WhenShellHasNone()
        {
            using Env e = await Setup(menu: false);
            Assert.DoesNotContain(e.R.All, d => d.Id == "shell.systemMenu");
            Assert.Contains(e.R.All, d => d.Id == "nav.terminal");
            Assert.Contains(e.R.All, d => d.Id == "file.properties");
            // ohne Eigenschaftenfenster des Systems: nur im zip
            e.Select("Notiz.txt");
            Assert.Equal("Eigenschaften zeigt das System hier nicht an.", e.WhyNot("file.properties"));
            await e.OpenZip();
            e.Select("Notiz.txt");
            Assert.Null(e.WhyNot("file.properties"));
            // jeder Befehl hat in jeder Vorlage eine Taste oder steht in der Palette
            foreach (string template in KeyMapTemplates.Names)
            {
                var m = KeyMap.FromTemplate(template);
                foreach (CommandDef d in e.R.All.Where(d => d.Id != "cmdline.run"))
                    Assert.True(d.InPalette || m.For(d.Id).Count > 0, $"{template}: {d.Id}");
            }
            // mit Windows-Menü: registriert, in der Palette
            var withMenu = new CommandRegistry();
            ShellCommands.Register(withMenu, new MenuShell());
            Assert.True(Assert.Single(withMenu.All, d => d.Id == "shell.systemMenu").InPalette);
        }

        /// <summary>
        /// „Öffnen mit“, „In neuem Tab öffnen“ und „Eigenschaften des Ordners“ im zip: gehen nicht, jeweils mit einem Grund, der vom zip spricht
        /// (nicht vom Suchergebnis); im Ordner davor gehen sie.
        /// </summary>
        [Fact]
        public async Task OpenWith_NewTab_FolderProperties_InZip_UnavailableWithReason()
        {
            using Env e = await Setup();
            e.Menu!.HasSystemDialogs = true;
            e.Select("Notiz.txt");
            Assert.True(e.R.CanExecute("file.openWith", e.C()));
            Assert.True(e.R.CanExecute("nav.folderProperties", e.C()));
            e.Select("Rechnungen");
            Assert.True(e.R.CanExecute("nav.openInNewTab", e.C()));

            await e.OpenZip();
            e.Select("Notiz.txt");
            Assert.False(e.R.CanExecute("file.openWith", e.C()));
            Assert.Equal("Im zip lässt sich eine Datei erst nach dem Entpacken mit einem anderen Programm öffnen.", e.WhyNot("file.openWith"));
            Assert.False(await e.Run("file.openWith"));
            e.Select("Rechnungen");
            Assert.False(e.R.CanExecute("nav.openInNewTab", e.C()));
            Assert.Equal("Ein Ordner im zip lässt sich nicht in einem neuen Tab öffnen.", e.WhyNot("nav.openInNewTab"));
            Assert.False(await e.Run("nav.openInNewTab"));
            Assert.Single(e.Ws.Left.Tabs);
            Assert.False(e.R.CanExecute("nav.folderProperties", e.C(emptyArea: true)));
            Assert.Equal("Ordner im zip haben keine Eigenschaften des Systems – erst entpacken.", e.WhyNot("nav.folderProperties"));
            Assert.False(await e.Run("nav.folderProperties", emptyArea: true));
            Assert.Empty(e.Menu.PropertiesCalls);
        }

        [Fact]
        public async Task SystemMenu_InZip_UnavailableWithReason()
        {
            using Env e = await Setup();
            await e.OpenZip();
            e.Select("Notiz.txt");
            Assert.Equal("Im zip gibt es das Windows-Menü nicht.", e.WhyNot("shell.systemMenu"));
            Assert.False(await e.Run("shell.systemMenu"));
            Assert.Empty(e.Ui.SystemMenus);
        }

        [Fact]
        public async Task SystemMenu_MarkedOrCursor_EmptyAreaAndParentIsFolder_MixedCursorOnly()
        {
            using Env e = await Setup();
            e.Mark("Notiz.txt", "Archiv.zip");
            Assert.True(await e.Run("shell.systemMenu"));
            Assert.Equal(new[] { e.Zip, e.T.P("Akten/Notiz.txt") }, e.Ui.SystemMenus[^1].Order(StringComparer.Ordinal));

            // Menü der freien Fläche: das Hintergrundmenü des Ordners (nie der Ordner als Eintrag), auch wenn etwas markiert ist
            Assert.True(await e.Run("shell.systemMenu", emptyArea: true));
            Assert.Equal(new[] { e.Akten }, e.Ui.SystemMenus[^1]);
            Assert.True(e.Ui.SystemMenuBackgrounds[^1]);

            // Cursor auf "..", nichts markiert: ebenso
            e.Left.View.UnmarkAll();
            e.SelectParent();
            Assert.True(await e.Run("shell.systemMenu"));
            Assert.Equal(new[] { e.Akten }, e.Ui.SystemMenus[^1]);
            Assert.True(e.Ui.SystemMenuBackgrounds[^1]);

            // Listen-Tab, Markierte aus zwei Ordnern: nur die Cursorzeile, mit Hinweis
            await e.ShowFlat();
            List<FileItem> rows = e.Left.View.Visible.ToList();
            rows.Single(i => i.Entry.Name == "R-1043.pdf").Marked = true;
            rows.Single(i => i.Entry.Name == "Brief.txt").Marked = true;
            e.Left.View.Cursor = rows.FindIndex(i => i.Entry.Name == "R-1043.pdf");
            Assert.True(await e.Run("shell.systemMenu"));
            Assert.Equal(new[] { e.T.P("Akten/Rechnungen/R-1043.pdf") }, e.Ui.SystemMenus[^1]);
            Assert.Single(e.Ui.Notes);
            Assert.Equal(4, e.Ui.SystemMenus.Count);
            Assert.Equal(new[] { false, true, true, false }, e.Ui.SystemMenuBackgrounds);   // Einträge: ihr eigenes Menü
        }
    }
}
