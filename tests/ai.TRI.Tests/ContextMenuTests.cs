using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using Aitri.Controls;
using Aitri.Dialogs;
using Aitri.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Eigenes Rechtsklickmenü aus den Befehlen (A2): auf einer Zeile, auf der freien Fläche, auf dem Spaltenkopf und auf einem Tab; per
    /// Kontextmenü-Taste/Umschalt+F10. Review Focus 2: Rechtsklick auf eine nicht markierte Zeile wirkt nur auf sie, die Markierung bleibt.
    /// Review Focus 3: das Menü zeigt die geltenden Tasten. Nichts landet im echten Papierkorb (<see cref="FakePlatform"/>).
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class ContextMenuTests : IDisposable
    {
        public ContextMenuTests() => L.Init("de");
        public void Dispose() => L.Init(L.Detect());

        // ---- Hilfen ----

        static (MainWindow, AppRuntime) Open(TestEnv env, string left, string right, IPlatform? platform = null)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            env.Session(left, right);
            var rt = env.Start(platform ?? new FakePlatform());
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            return (w, rt);
        }

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
        {
            w.KeyPress(key, mods, physical, null);
            w.KeyRelease(key, mods, physical, null);
            Pump.Until(() => true);
        }

        static FilePanel PanelOf(Window w, string name) => w.FindControl<FilePanel>(name)!;

        static FileListControl ListOf(Window w) => PanelOf(w, "LeftPanel").FileList;

        static Point RowPoint(Window w, int row)
        {
            FileListControl list = ListOf(w);
            return list.TranslatePoint(list.RowRect(row)!.Value.Center, w)!.Value;
        }

        static Point CenterOf(Window w, Control c) => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), w)!.Value;

        static ContextMenu RightClick(MainWindow w, Point at)
        {
            w.MouseDown(at, MouseButton.Right);
            w.MouseUp(at, MouseButton.Right);
            Pump.Until(() => w.OpenMenu != null);
            return w.OpenMenu!;
        }

        static ContextMenu RightClickRow(MainWindow w, AppRuntime rt, string name)
        {
            int row = rt.Ws.Left.Active.View.Visible.ToList().FindIndex(i => !i.IsParent && i.Entry.Name == name);
            Assert.True(row >= 0, name);
            return RightClick(w, RowPoint(w, row));
        }

        static void CloseMenu(MainWindow w)
        {
            w.OpenMenu?.Close();
            Pump.Until(() => w.OpenMenu == null);
        }

        static string[] Ids(ContextMenu m) => CommandMenu.CommandItems(m).Select(i => CommandMenu.IdOf(i)!).ToArray();

        static MenuItem Item(ContextMenu m, string id) => CommandMenu.AllCommandItems(m).Single(i => CommandMenu.IdOf(i) == id);

        static string[] Marked(AppRuntime rt) => rt.Ws.Left.Active.View.Visible.Where(i => i.Marked).Select(i => i.Entry.Name).ToArray();

        static void Mark(AppRuntime rt, params string[] names)
        {
            DirectoryView v = rt.Ws.Left.Active.View;
            foreach (string n in names)
            {
                Assert.True(v.TrySelect(n), n);
                v.ToggleMark();
            }
        }

        static string? ClipboardText(Window w)
        {
            string? text = null;
            bool done = false;
            Dispatcher.UIThread.Post(async () =>
            {
                text = await w.Clipboard!.TryGetTextAsync();
                done = true;
            });
            Pump.Until(() => done);
            return text;
        }

        static T WaitForOverlay<T>(Window w) where T : Overlay
        {
            var host = w.FindControl<OverlayHost>("Overlays")!;
            T? o = null;
            Pump.Until(() => (o = host.Current as T) != null);
            return o!;
        }

        static T WaitForPrompt<T>(Window w) where T : Overlay
        {
            T o = WaitForOverlay<T>(w);
            Pump.Until(() => o.AcceptsInput);
            return o;
        }

        static string File(string dir, string name)
        {
            string p = Path.Combine(dir, name);
            System.IO.File.WriteAllText(p, "1");
            return p;
        }

        // ---- Zeile ----

        /// <summary>Die Einträge auf einer Zeile, je mit der geltenden Taste (ohne Taste ohne Tastentext); der Kopf nennt den Namen.</summary>
        [AvaloniaFact]
        public void RowMenu_Items_WithCurrentKeys()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt");
            var (w, rt) = Open(env, a, a);

            ContextMenu m = RightClickRow(w, rt, "zwei.txt");
            Assert.Equal("zwei.txt", rt.Ws.Left.Active.View.Current!.Entry.Name);   // der Cursor springt auf die Zeile
            Assert.Equal("zwei.txt", CommandMenu.TitleOf(m));
            string[] ids =
            {
                "nav.open", "file.openWith", "view.file", "edit.file", "clip.cut", "clip.copy", "file.copy", "file.move", "file.rename", "file.delete",
                "file.deletePermanent", "nav.copyPath", "check.audit", "checksum.create", "checksum.verify", "file.properties", "shell.systemMenu",
            };
            Assert.Equal(ids, Ids(m));
            Assert.Equal(new[] { "Öffnen", "Öffnen mit …", "Ansehen", "Bearbeiten", "Ausschneiden", "Kopieren", "In anderes Panel kopieren",
                "In anderes Panel verschieben", "Umbenennen", "In den Papierkorb",
                "Endgültig löschen", "Als Pfad kopieren", "Prüfen (Archivtauglichkeit) …", "Prüfsummen erstellen", "Prüfsummen prüfen", "Eigenschaften",
                "Weitere Optionen (Windows)" },
                CommandMenu.CommandItems(m).Select(i => CommandMenu.HeaderOf(i).Name));
            foreach (string id in ids)
                Assert.Equal(KeyDisplay.First(w.Keys, id), CommandMenu.HeaderOf(Item(m, id)).Key);
            Assert.Equal("F5", CommandMenu.HeaderOf(Item(m, "file.copy")).Key);
            Assert.Equal("Strg+C", CommandMenu.HeaderOf(Item(m, "clip.copy")).Key);
            Assert.Equal("Umschalt+F8", CommandMenu.HeaderOf(Item(m, "file.deletePermanent")).Key);
            Assert.NotNull(CommandMenu.HeaderOf(Item(m, "file.properties")).Key);         // Alt+Eingabe wie im Explorer
            Assert.NotNull(CommandMenu.HeaderOf(Item(m, "nav.copyPath")).Key);            // Strg+Umschalt+C wie im Explorer
            // Prüfen gibt es nur unter Windows (sonst ausgegraut mit Grund)
            Assert.All(CommandMenu.CommandItems(m), i => Assert.True(i.IsEnabled || (!OperatingSystem.IsWindows() && CommandMenu.IdOf(i) == "check.audit"), CommandMenu.IdOf(i)));
            w.Close();
        }

        /// <summary>
        /// Review Focus 2: zwei Einträge markiert, Rechtsklick auf eine nicht markierte Zeile, „In den Papierkorb“: der Dialog nennt nur sie,
        /// nur sie landet im Papierkorb, die Markierung bleibt unverändert.
        /// </summary>
        [AvaloniaFact]
        public void RightClickUnmarked_WhileOthersMarked_RecycleOnlyThatRow_MarksKept()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            File(a, "a.txt");
            string b = File(a, "b.txt");
            File(a, "c.txt");
            var platform = new FakePlatform { CanRecycleResult = true };
            var (w, rt) = Open(env, a, a, platform);
            Pump.Until(() => rt.Ws.Left.Active.View.TrySelect("c.txt"));
            Mark(rt, "a.txt", "c.txt");

            ContextMenu m = RightClickRow(w, rt, "b.txt");
            Assert.Equal("b.txt", CommandMenu.TitleOf(m));
            Assert.Equal(new[] { "a.txt", "c.txt" }, Marked(rt));
            Assert.Contains("file.rename", Ids(m));                     // eine Zeile: Umbenennen, nicht Mehrfach-Umbenennen
            Assert.DoesNotContain("file.multiRename", Ids(m));
            CommandMenu.Click(m, "file.delete");
            var dlg = WaitForPrompt<DeleteDialog>(w);
            Assert.Equal("1 Element: b.txt\n1 Datei (1 B)", dlg.AffectedText);
            Press(w, Key.Enter, PhysicalKey.Enter);                    // „In den Papierkorb“ ist der Standardknopf
            Pump.Until(() => rt.Services.Queue!.Jobs.Count == 1);
            Pump.Until(() => rt.Services.Queue!.Jobs[0].IsFinished, 20000);
            Assert.Equal(new[] { b }, platform.Recycled.ToArray());
            Assert.Equal(new[] { "a.txt", "c.txt" }, Marked(rt));
            w.Close();
        }

        /// <summary>Rechtsklick auf eine markierte Zeile: das Menü wirkt auf alle Markierten; der Kopf nennt die Zahl.</summary>
        [AvaloniaFact]
        public void RightClickMarked_ActsOnAllMarked_HeaderSaysCount()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "a.txt", "b.txt", "c.txt");
            var (w, rt) = Open(env, a, a);
            Mark(rt, "a.txt", "c.txt");
            Assert.True(rt.Ws.Left.Active.View.TrySelect("b.txt"));

            ContextMenu m = RightClickRow(w, rt, "c.txt");
            Assert.Equal("2 markierte Elemente", CommandMenu.TitleOf(m));
            Assert.Equal("c.txt", rt.Ws.Left.Active.View.Current!.Entry.Name);
            Assert.Contains("file.multiRename", Ids(m));             // mehrere: Mehrfach-Umbenennen statt Umbenennen
            Assert.DoesNotContain("file.rename", Ids(m));
            Assert.Equal(("Mehrfach-Umbenennen", KeyDisplay.First(w.Keys, "file.multiRename")), CommandMenu.HeaderOf(Item(m, "file.multiRename")));
            CommandMenu.Click(m, "nav.copyPath");
            Pump.Until(() => w.FindControl<TextBlock>("MessageText")!.Text == "2 Pfade kopiert");
            Assert.Equal(new[] { Path.Combine(a, "a.txt"), Path.Combine(a, "c.txt") }, ClipboardText(w)!.Split(Environment.NewLine));
            Assert.Equal(new[] { "a.txt", "c.txt" }, Marked(rt));
            w.Close();
        }

        /// <summary>Nicht verfügbare Einträge sind deaktiviert; ihr Hinweis nennt den Grund (auch auf dem deaktivierten Eintrag).</summary>
        [AvaloniaFact]
        public void RowMenu_UnavailableDisabled_TooltipReason()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            env.Folder(Path.Combine("a", "sub"));
            var (w, rt) = Open(env, a, a);

            ContextMenu m = RightClickRow(w, rt, "sub");
            MenuItem edit = Item(m, "edit.file");                     // ein Ordner lässt sich nicht bearbeiten
            Assert.False(edit.IsEnabled);
            Assert.Equal("„Bearbeiten“ ist gerade nicht möglich.", ToolTip.GetTip(edit));
            Assert.True(ToolTip.GetShowOnDisabled(edit));
            MenuItem copy = Item(m, "file.copy");
            Assert.True(copy.IsEnabled);
            Assert.Null(ToolTip.GetTip(copy));
            Assert.Contains("nav.openInNewTab", Ids(m));             // Ordner: „In neuem Tab öffnen“ statt „Öffnen mit“
            Assert.DoesNotContain("file.openWith", Ids(m));
            w.Close();
        }

        /// <summary>
        /// Wie im Explorer: auf einem Ordner „In Terminal öffnen“ (in diesem Ordner), auf einer Datei nicht; als Administrator nur als eigener
        /// Eintrag, wenn die Plattform es kann (auch auf der freien Fläche).
        /// </summary>
        [AvaloniaFact]
        public void FolderRow_OpenInTerminal_AdminAsOwnEntry()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            string sub = env.Folder(Path.Combine("a", "sub"));
            var platform = new FakePlatform { TerminalAdmin = true };
            var (w, rt) = Open(env, a, a, platform);

            ContextMenu m = RightClickRow(w, rt, "eins.txt");
            Assert.DoesNotContain("nav.terminalFolder", Ids(m));
            CloseMenu(w);

            m = RightClickRow(w, rt, "sub");
            Assert.Equal("In Terminal öffnen", CommandMenu.HeaderOf(Item(m, "nav.terminalFolder")).Name);
            Assert.Equal("In Terminal öffnen (Administrator)", CommandMenu.HeaderOf(Item(m, "nav.terminalFolderAdmin")).Name);
            CommandMenu.Click(m, "nav.terminalFolder");
            Pump.Until(() => platform.TerminalRuns.Count == 1);
            Assert.Equal(((string?)null, sub), platform.TerminalRuns.Single());
            Assert.False(platform.TerminalOptionsSeen.Single().Admin);
            CloseMenu(w);

            FileListControl list = ListOf(w);
            Point free = list.TranslatePoint(new Point(list.Bounds.Width / 2, list.Bounds.Height - 4), w)!.Value;
            m = RightClick(w, free);
            Assert.Contains("nav.terminalAdmin", Ids(m));
            CommandMenu.Click(m, "nav.terminalAdmin");
            Pump.Until(() => platform.TerminalRuns.Count == 2);
            Assert.Equal(((string?)null, a), platform.TerminalRuns.Last());
            Assert.True(platform.TerminalOptionsSeen.Last().Admin);
            w.Close();
        }

        // ---- freie Fläche, Spaltenkopf, Tab ----

        [AvaloniaFact]
        public void EmptyAreaMenu_Items()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt");
            var (w, rt) = Open(env, a, a);
            DirectoryView view = rt.Ws.Left.Active.View;
            Assert.True(view.TrySelect("eins.txt"));
            view.ToggleMark();
            Assert.True(view.TrySelect("zwei.txt"));
            FileListControl list = ListOf(w);
            Point free = list.TranslatePoint(new Point(list.Bounds.Width / 2, list.Bounds.Height - 4), w)!.Value;

            ContextMenu m = RightClick(w, free);
            Assert.Null(CommandMenu.TitleOf(m));
            // wie im Explorer: Ansicht › · Sortieren nach › | Einfügen · Rückgängig | Neu › | Neu laden · Prüfen | In Terminal öffnen · Eigenschaften
            // … und zuletzt „Weitere Optionen (Windows)“ (Stand 5)
            Assert.Equal(new[] { "clip.paste", "undo.last", "nav.refresh", "check.auditFolder", "nav.terminal", "nav.folderProperties", "shell.systemMenu" },
                Ids(m));
            Assert.Equal(new[] { "Einfügen", "Rückgängig", "Neu laden", "Ordner prüfen (Archivtauglichkeit) …", "In Terminal öffnen", "Eigenschaften",
                "Weitere Optionen (Windows)" },
                CommandMenu.CommandItems(m).Select(i => CommandMenu.HeaderOf(i).Name));
            var subs = CommandMenu.Submenus(m);
            Assert.Equal(new[] { "Ansicht", "Sortieren nach", "Neu" }, subs.Select(x => x.Label));
            Assert.Equal(new[] { "view.hidden", "view.flat", "view.quick", "view.columns" }, subs[0].Ids);
            Assert.Equal(new[] { "view.sortName", "view.sortDate", "view.sortExt", "view.sortSize", "view.sortCreated", "view.sortAscending",
                "view.sortDescending" }, subs[1].Ids);
            Assert.Equal(new[] { "file.mkdir", "file.newFile" }, subs[2].Ids);
            Assert.Equal("Ordner", CommandMenu.HeaderOf(Item(m, "file.mkdir")).Name);
            Assert.Equal(KeyDisplay.First(w.Keys, "file.mkdir"), CommandMenu.HeaderOf(Item(m, "file.mkdir")).Key);
            Assert.Equal(KeyDisplay.First(w.Keys, "nav.refresh"), CommandMenu.HeaderOf(Item(m, "nav.refresh")).Key);
            MenuItem hidden = Item(m, "view.hidden");
            Assert.Equal("Ausgeblendete Elemente", CommandMenu.HeaderOf(hidden).Name);
            Assert.Equal(MenuItemToggleType.CheckBox, hidden.ToggleType);
            Assert.False(hidden.IsChecked);
            // Sortieren nach: Auswahlpunkte für Spalte und Richtung
            Assert.Equal(MenuItemToggleType.Radio, Item(m, "view.sortName").ToggleType);
            Assert.True(Item(m, "view.sortName").IsChecked);
            Assert.False(Item(m, "view.sortSize").IsChecked);
            Assert.True(Item(m, "view.sortAscending").IsChecked);
            Assert.False(Item(m, "view.sortDescending").IsChecked);
            Assert.Equal("zwei.txt", view.Current!.Entry.Name);     // Cursor und Markierung bleiben
            Assert.Equal(new[] { "eins.txt" }, Marked(rt));

            CommandMenu.Click(m, "view.hidden");
            Pump.Until(() => view.ShowHidden);
            CloseMenu(w);
            m = RightClick(w, free);
            Assert.True(Item(m, "view.hidden").IsChecked);
            CommandMenu.Click(m, "view.sortDescending");
            Pump.Until(() => view.Descending && view.Sort == SortKey.Name);
            CloseMenu(w);
            m = RightClick(w, free);
            Assert.True(Item(m, "view.sortDescending").IsChecked);
            Assert.False(Item(m, "view.sortAscending").IsChecked);
            w.Close();
        }

        /// <summary>
        /// Die Explorer-Befehle: Eigenschaften (Zeile, Alt+Eingabe, freie Fläche = Ordner), Öffnen mit (Datei), In neuem Tab öffnen (Ordner),
        /// In Terminal öffnen (Ordner des Tabs). Die Dialoge des Systems zeichnet <see cref="FakePlatform"/> nur auf.
        /// </summary>
        [AvaloniaFact]
        public void ExplorerCommands_PropertiesOpenWithNewTabTerminal()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            string sub = env.Folder(Path.Combine("a", "sub"));
            var platform = new FakePlatform();
            var (w, rt) = Open(env, a, a, platform);

            ContextMenu m = RightClickRow(w, rt, "eins.txt");
            CommandMenu.Click(m, "file.properties");
            Pump.Until(() => platform.PropertiesShown.Count == 1);
            Assert.Equal(Path.Combine(a, "eins.txt"), platform.PropertiesShown.Single());
            CloseMenu(w);

            m = RightClickRow(w, rt, "eins.txt");
            CommandMenu.Click(m, "file.openWith");
            Pump.Until(() => platform.OpenWithShown.Count == 1);
            Assert.Equal(Path.Combine(a, "eins.txt"), platform.OpenWithShown.Single());
            CloseMenu(w);

            // Alt+Eingabe: Eigenschaften der Cursorzeile
            Assert.True(rt.Ws.Left.Active.View.TrySelect("sub"));
            Press(w, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Alt);
            Pump.Until(() => platform.PropertiesShown.Count == 2);
            Assert.Equal(sub, platform.PropertiesShown.Last());
            Assert.Equal(a, rt.Ws.Left.Active.Path);                  // Alt+Eingabe öffnet den Ordner nicht

            // freie Fläche: Eigenschaften des Ordners, Terminal im Ordner
            FileListControl list = ListOf(w);
            Point free = list.TranslatePoint(new Point(list.Bounds.Width / 2, list.Bounds.Height - 4), w)!.Value;
            m = RightClick(w, free);
            CommandMenu.Click(m, "nav.folderProperties");
            Pump.Until(() => platform.PropertiesShown.Count == 3);
            Assert.Equal(a, platform.PropertiesShown.Last());
            CloseMenu(w);
            m = RightClick(w, free);
            CommandMenu.Click(m, "nav.terminal");
            Pump.Until(() => platform.TerminalRuns.Count == 1);
            Assert.Equal(((string?)null, a), platform.TerminalRuns.Single());
            CloseMenu(w);

            // Ordner: in neuem Tab öffnen (gleich aktiv, der alte Tab bleibt)
            m = RightClickRow(w, rt, "sub");
            CommandMenu.Click(m, "nav.openInNewTab");
            Pump.Until(() => rt.Ws.Left.Tabs.Count == 2);
            Assert.Equal(new[] { a, sub }, rt.Ws.Left.Tabs.Select(t => t.Path));
            Assert.Equal(1, rt.Ws.Left.ActiveIndex);
            w.Close();
        }

        [AvaloniaFact]
        public void HeaderMenu_OpensColumns()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            Control header = PanelOf(w, "LeftPanel").ColumnHeaderControl;
            SortKey sort = rt.Ws.Left.Active.View.Sort;

            ContextMenu m = RightClick(w, CenterOf(w, header));
            Assert.Equal(sort, rt.Ws.Left.Active.View.Sort);             // Rechtsklick sortiert nicht
            Assert.Equal(new[] { "view.columns" }, Ids(m));
            Assert.Equal("Spalten wählen …", CommandMenu.HeaderOf(Item(m, "view.columns")).Name);
            CommandMenu.Click(m, "view.columns");
            WaitForOverlay<ColumnsDialog>(w);
            w.Close();
        }

        [AvaloniaFact]
        public void TabMenu_CloseDuplicateOthers()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt"), b = env.Folder("b", "zwei.txt");
            env.Store.Save(SettingsStore.SessionFile, new SessionState
            {
                LeftTabs = [new TabState { Path = a }, new TabState { Path = b }],
                RightTabs = [new TabState { Path = a }],
            });
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            var rt = env.Start(new FakePlatform());
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Loaded(rt);
            var strip = PanelOf(w, "LeftPanel").FindControl<TabStrip>("TabBar")!;
            Pump.Until(() => strip.Items.Count == 2);
            PanelSide side = rt.Ws.Left;
            side.ActiveIndex = 1;
            w.SyncPanels();

            // Rechtsklick auf den ersten Tab: er wird aktiv, die Befehle wirken auf ihn
            ContextMenu m = RightClick(w, CenterOf(w, strip.Items[0]));
            Assert.Equal(0, side.ActiveIndex);
            Assert.Equal(new[] { "tab.close", "tab.duplicate", "tab.closeOthers", "tab.favorite" }, Ids(m));
            Assert.Equal(new[] { "Schließen", "Duplizieren", "Andere schließen", "Favoritenreiter" },
                CommandMenu.CommandItems(m).Select(i => CommandMenu.HeaderOf(i).Name));
            Assert.False(Item(m, "tab.favorite").IsChecked);
            Assert.Equal(KeyDisplay.First(w.Keys, "tab.close"), CommandMenu.HeaderOf(Item(m, "tab.close")).Key);
            Assert.Null(CommandMenu.HeaderOf(Item(m, "tab.duplicate")).Key);

            CommandMenu.Click(m, "tab.duplicate");
            Pump.Until(() => side.Tabs.Count == 3 && strip.Items.Count == 3);
            Assert.Equal(new[] { a, a, b }, side.Tabs.Select(t => t.Path));
            Assert.Equal(1, side.ActiveIndex);
            CloseMenu(w);

            m = RightClick(w, CenterOf(w, strip.Items[2]));
            Assert.Equal(2, side.ActiveIndex);
            CommandMenu.Click(m, "tab.closeOthers");
            Pump.Until(() => side.Tabs.Count == 1 && strip.Items.Count == 1);
            Assert.Equal(b, side.Active.Path);
            CloseMenu(w);

            // nur noch ein Tab: „Schließen“ und „Andere schließen“ nicht verfügbar, mit Grund
            m = RightClick(w, CenterOf(w, strip.Items[0]));
            Assert.False(Item(m, "tab.close").IsEnabled);
            Assert.False(Item(m, "tab.closeOthers").IsEnabled);
            Assert.Equal("Es ist nur ein Tab offen.", ToolTip.GetTip(Item(m, "tab.closeOthers")));
            Assert.True(Item(m, "tab.duplicate").IsEnabled);
            w.Close();
        }

        // ---- Tastatur ----

        /// <summary>
        /// Umschalt+F10 und die Kontextmenü-Taste öffnen das Menü der Cursorzeile (nicht markiert, andere markiert: nur sie); Pfeile und
        /// Enter wählen wie in Menüs üblich, Esc schließt.
        /// </summary>
        [AvaloniaFact]
        public void ShiftF10_OpensRowMenu_ForCursor()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt");
            string sub = env.Folder(Path.Combine("a", "sub"));
            var (w, rt) = Open(env, a, a);
            Mark(rt, "eins.txt");
            Assert.True(rt.Ws.Left.Active.View.TrySelect("zwei.txt"));

            Press(w, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
            Pump.Until(() => w.OpenMenu != null);
            Assert.Equal("zwei.txt", CommandMenu.TitleOf(w.OpenMenu!));
            Assert.Equal(PlacementMode.BottomEdgeAlignedLeft, w.OpenMenu!.Placement);   // an der Zeile, nicht am Mauszeiger
            TopLevel popup = TopLevel.GetTopLevel(Item(w.OpenMenu!, "nav.open"))!;
            popup.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            popup.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump.Until(() => w.OpenMenu == null);
            Assert.Equal(new[] { "eins.txt" }, Marked(rt));

            // Kontextmenü-Taste auf dem Ordner: ↓ auf „Öffnen“, Enter öffnet ihn
            Assert.True(rt.Ws.Left.Active.View.TrySelect("sub"));
            Press(w, Key.Apps, PhysicalKey.ContextMenu);
            Pump.Until(() => w.OpenMenu != null);
            Assert.Equal("sub", CommandMenu.TitleOf(w.OpenMenu!));
            popup = TopLevel.GetTopLevel(Item(w.OpenMenu!, "nav.open"))!;
            popup.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            popup.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Pump.Until(() => true);
            popup.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            popup.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump.Until(() => rt.Ws.Left.Active.Path == sub);
            Pump.Until(() => w.OpenMenu == null);
            w.Close();
        }

        /// <summary>Review Focus 3: eigene Belegung erscheint im Menü; ein Befehl ohne Taste erscheint ohne Tastentext.</summary>
        [AvaloniaFact]
        public void CustomBinding_ShownInMenu()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            w.Keys.Set("file.copy", new[] { KeyChord.Parse("Ctrl+Shift+K") });
            w.Keys.Set("file.move", Array.Empty<KeyChord>());

            ContextMenu m = RightClickRow(w, rt, "eins.txt");
            Assert.Equal(("In anderes Panel kopieren", "Strg+Umschalt+K"), CommandMenu.HeaderOf(Item(m, "file.copy")));
            Assert.Equal(("In anderes Panel verschieben", (string?)null), CommandMenu.HeaderOf(Item(m, "file.move")));
            w.Close();
        }

        /// <summary>Mac-Vorlage: Strg+Klick wirkt wie ein Rechtsklick (und markiert nicht).</summary>
        [AvaloniaFact]
        public void MacTemplate_CtrlClick_OpensMenu()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt");
            var (w, rt) = Open(env, a, a);
            w.SetKeys(KeyMap.FromTemplate(KeyMapTemplates.Mac));
            int row = rt.Ws.Left.Active.View.Visible.ToList().FindIndex(i => i.Entry.Name == "zwei.txt");
            Point p = RowPoint(w, row);
            w.MouseDown(p, MouseButton.Left, RawInputModifiers.Control);
            w.MouseUp(p, MouseButton.Left, RawInputModifiers.Control);
            Pump.Until(() => w.OpenMenu != null);
            Assert.Equal("zwei.txt", CommandMenu.TitleOf(w.OpenMenu!));
            Assert.Empty(Marked(rt));
            w.Close();
        }

        /// <summary>R14: in der Mac-Vorlage markiert Cmd+Klick (wie im Finder), ohne Menü; in der Commander-Vorlage markiert Strg+Klick.</summary>
        [AvaloniaFact]
        public void MacTemplate_CmdClick_Marks()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt");
            var (w, rt) = Open(env, a, a);
            int row = rt.Ws.Left.Active.View.Visible.ToList().FindIndex(i => i.Entry.Name == "zwei.txt");
            Point p = RowPoint(w, row);
            w.MouseDown(p, MouseButton.Left, RawInputModifiers.Control);
            w.MouseUp(p, MouseButton.Left, RawInputModifiers.Control);
            Pump.Until(() => true);
            Assert.Equal(new[] { "zwei.txt" }, Marked(rt));          // Commander: Strg+Klick markiert

            w.SetKeys(KeyMap.FromTemplate(KeyMapTemplates.Mac));
            int row1 = rt.Ws.Left.Active.View.Visible.ToList().FindIndex(i => i.Entry.Name == "eins.txt");
            Point q = RowPoint(w, row1);
            w.MouseDown(q, MouseButton.Left, RawInputModifiers.Meta);
            w.MouseUp(q, MouseButton.Left, RawInputModifiers.Meta);
            Pump.Until(() => true);
            Assert.Equal(new[] { "eins.txt", "zwei.txt" }, Marked(rt));
            Assert.Null(w.OpenMenu);
            w.MouseDown(p, MouseButton.Left, RawInputModifiers.Meta);   // Cmd+Klick nimmt die Markierung wieder weg
            w.MouseUp(p, MouseButton.Left, RawInputModifiers.Meta);
            Pump.Until(() => true);
            Assert.Equal(new[] { "eins.txt" }, Marked(rt));
            w.Close();
        }

        // ---- Auswahl beim Öffnen festhalten (R13) ----

        /// <summary>Nur die Ansicht ohne den Eintrag <paramref name="name"/> (wie nach dem Neuladen, wenn die Datei verschwunden ist).</summary>
        static void RemoveFromView(AppRuntime rt, string name)
        {
            DirectoryView v = rt.Ws.Left.Active.View;
            var rest = v.Visible.Where(i => !i.IsParent && i.Entry.Name != name).Select(i => i.Entry).ToList();
            v.SetEntries(rest, hasParent: v.Visible.Any(i => i.IsParent));
        }

        static string MessageOf(Window w) => w.FindControl<TextBlock>("MessageText")!.Text ?? "";

        /// <summary>
        /// Rechtsklick auf b.txt, danach verschwindet b.txt aus der Liste (der Cursor fällt auf c.txt): „In den Papierkorb“ führt nichts aus
        /// und sagt, dass der Eintrag nicht mehr da ist – auch ohne Rückfrage (ConfirmRecycle aus) landet c.txt nicht im Papierkorb.
        /// </summary>
        [AvaloniaFact]
        public void RowMenu_EntryGoneBeforeClick_NothingRuns_Notice()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "a.txt", "b.txt", "c.txt");
            var platform = new FakePlatform { CanRecycleResult = true };
            var (w, rt) = Open(env, a, a, platform);
            rt.Services.Settings.ConfirmRecycle = false;

            ContextMenu m = RightClickRow(w, rt, "b.txt");
            RemoveFromView(rt, "b.txt");
            Assert.Equal("c.txt", rt.Ws.Left.Active.View.Current!.Entry.Name);
            CommandMenu.Click(m, "file.delete");
            Pump.Until(() => MessageOf(w) == "Der Eintrag ist nicht mehr da.");
            Pump.Until(() => true);
            Assert.Empty(rt.Services.Queue!.Jobs);
            Assert.Empty(platform.Recycled);
            w.Close();
        }

        /// <summary>Markierter Fall: zwischen Öffnen und Klick verschwindet einer der Markierten – nichts wird ausgeführt, Hinweis.</summary>
        [AvaloniaFact]
        public void RowMenuMarked_SelectionChangedBeforeClick_NothingRuns_Notice()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "a.txt", "b.txt", "c.txt");
            var platform = new FakePlatform { CanRecycleResult = true };
            var (w, rt) = Open(env, a, a, platform);
            rt.Services.Settings.ConfirmRecycle = false;
            Mark(rt, "a.txt", "c.txt");

            ContextMenu m = RightClickRow(w, rt, "c.txt");
            Assert.Equal("2 markierte Elemente", CommandMenu.TitleOf(m));
            RemoveFromView(rt, "a.txt");
            Assert.Equal(new[] { "c.txt" }, Marked(rt));
            CommandMenu.Click(m, "file.delete");
            Pump.Until(() => MessageOf(w) == "Der Eintrag ist nicht mehr da.");
            Pump.Until(() => true);
            Assert.Empty(rt.Services.Queue!.Jobs);
            Assert.Empty(platform.Recycled);

            // unverändert: das Menü wirkt wie geöffnet
            CloseMenu(w);
            m = RightClickRow(w, rt, "c.txt");
            CommandMenu.Click(m, "nav.copyPath");
            Pump.Until(() => MessageOf(w) == "Pfad kopiert");
            Assert.Equal(Path.Combine(a, "c.txt"), ClipboardText(w));
            w.Close();
        }

        /// <summary>
        /// Wurde das Loslassen der öffnenden Taste nie im Menü gesehen, schließt ein späteres Drücken und Loslassen der Kontextmenü-Taste das
        /// Menü trotzdem (jeder Tastendruck im Menü beendet die Ausnahme fürs erste Loslassen).
        /// </summary>
        [AvaloniaFact]
        public void KeyboardMenu_LaterAppsPress_Closes()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            Assert.True(rt.Ws.Left.Active.View.TrySelect("eins.txt"));
            w.KeyPress(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);   // Loslassen geht verloren
            Pump.Until(() => w.OpenMenu != null);
            TopLevel popup = TopLevel.GetTopLevel(Item(w.OpenMenu!, "nav.open"))!;
            popup.KeyPress(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
            popup.KeyRelease(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
            Pump.Until(() => w.OpenMenu == null);
            w.Close();
        }

        // ---- weitere Fälle ----

        /// <summary>F5 aus dem Menü einer nicht markierten Zeile (andere markiert): der Kopierdialog nennt nur diese Zeile.</summary>
        [AvaloniaFact]
        public void RowMenuCopy_UnmarkedRow_DialogNamesOnlyThatRow()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "a.txt", "b.txt", "c.txt");
            string b = env.Folder("b");
            var (w, rt) = Open(env, a, b);
            Mark(rt, "a.txt", "c.txt");

            ContextMenu m = RightClickRow(w, rt, "b.txt");
            CommandMenu.Click(m, "file.copy");
            CopyDialog dlg = WaitForOverlay<CopyDialog>(w);
            Assert.Equal("b.txt\n" + L.F("aus {0}", a), dlg.SourceText);
            Assert.StartsWith("„b.txt“", dlg.SummaryText);
            Assert.Equal(new[] { "a.txt", "c.txt" }, Marked(rt));
            w.Close();
        }

        /// <summary>Rechtsklick ins inaktive Panel: es wird aktiv, das Menü wirkt auf seine Zeile.</summary>
        [AvaloniaFact]
        public void RightClickInactivePanel_OpensThatPanelsMenu()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "links.txt");
            string b = env.Folder("b", "rechts.txt");
            var (w, rt) = Open(env, a, b);
            Assert.Equal(Side.Left, rt.Ws.ActiveSide);
            FileListControl right = PanelOf(w, "RightPanel").FileList;
            int row = rt.Ws.Right.Active.View.Visible.ToList().FindIndex(i => i.Entry.Name == "rechts.txt");
            ContextMenu m = RightClick(w, right.TranslatePoint(right.RowRect(row)!.Value.Center, w)!.Value);
            Assert.Equal(Side.Right, rt.Ws.ActiveSide);
            Assert.Equal("rechts.txt", CommandMenu.TitleOf(m));
            CommandMenu.Click(m, "nav.copyPath");
            Pump.Until(() => MessageOf(w) == "Pfad kopiert");
            Assert.Equal(Path.Combine(b, "rechts.txt"), ClipboardText(w));
            w.Close();
        }

        // ---- Fix-Welle nach der Gesamtprüfung ----

        /// <summary>
        /// I1: Eine eigene Änderung legt Strg+Umschalt+C auf „Kopieren“. „Pfad kopieren“ zeigt dann nirgends diese (verdeckte) Taste –
        /// weder im Rechtsklickmenü noch in der Palette; „Kopieren“ zeigt sie.
        /// </summary>
        [AvaloniaFact]
        public void ShadowedKey_NotShownForCommand()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            w.Keys.Set("file.copy", new[] { KeyChord.Parse("F5"), KeyChord.Parse("Ctrl+Shift+C") });
            w.KeysEdited();
            Assert.Equal("file.copy", w.Keys.Lookup(KeyChord.Parse("Ctrl+Shift+C")));

            ContextMenu m = RightClickRow(w, rt, "eins.txt");
            Assert.Equal(("Als Pfad kopieren", (string?)null), CommandMenu.HeaderOf(Item(m, "nav.copyPath")));
            Assert.Equal(("In anderes Panel kopieren", "F5"), CommandMenu.HeaderOf(Item(m, "file.copy")));
            CloseMenu(w);

            w.Execute("app.palette");
            var palette = WaitForOverlay<CommandPalette>(w);
            Assert.Equal("", palette.Items.Single(i => i.Id == "nav.copyPath").Shortcut);
            Assert.Equal("F5, Strg+Umschalt+C", palette.Items.Single(i => i.Id == "file.copy").Shortcut);
            w.Close();
        }

        /// <summary>
        /// M4: Rechtsklick auf einen Tab des inaktiven Panels – „Schließen“ schließt genau diesen Tab. Ist bis zum Klick ein anderer Tab aktiv
        /// geworden, wird nichts geschlossen, nur gemeldet.
        /// </summary>
        [AvaloniaFact]
        public void TabMenu_InactivePanel_ClosesThatTab()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt"), b = env.Folder("b", "zwei.txt"), c = env.Folder("c", "drei.txt");
            env.Store.Save(SettingsStore.SessionFile, new SessionState
            {
                LeftTabs = [new TabState { Path = a }],
                RightTabs = [new TabState { Path = a }, new TabState { Path = b }, new TabState { Path = c }],
            });
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            var rt = env.Start(new FakePlatform());
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Loaded(rt);
            var strip = PanelOf(w, "RightPanel").FindControl<TabStrip>("TabBar")!;
            Pump.Until(() => strip.Items.Count == 3);
            PanelSide right = rt.Ws.Right;
            right.ActiveIndex = 2;
            w.SyncPanels();
            Pump.Until(() => strip.Items.Count == 3 && strip.Items[2].Bounds.Width > 0 && strip.Items[2].Bounds.X > 0);   // neu aufgebaut: erst nach dem Layout anklicken
            Assert.Equal(Side.Left, rt.Ws.ActiveSide);

            ContextMenu m = RightClick(w, CenterOf(w, strip.Items[1]));
            Assert.Equal(Side.Right, rt.Ws.ActiveSide);
            Assert.Equal(1, right.ActiveIndex);
            CommandMenu.Click(m, "tab.close");
            Pump.Until(() => right.Tabs.Count == 2 && strip.Items.Count == 2);
            Assert.Equal(new[] { a, c }, right.Tabs.Select(t => t.Path));
            Assert.Single(rt.Ws.Left.Tabs);
            CloseMenu(w);

            // bis zum Klick ist ein anderer Tab aktiv: nichts schließen, Hinweis
            m = RightClick(w, CenterOf(w, strip.Items[0]));
            Assert.Equal(0, right.ActiveIndex);
            right.ActiveIndex = 1;
            w.SyncPanels();
            Pump.Until(() => true);
            CommandMenu.Click(m, "tab.close");
            Pump.Until(() => MessageOf(w) == "Der Tab ist nicht mehr aktiv.");
            Pump.Until(() => true);
            Assert.Equal(new[] { a, c }, right.Tabs.Select(t => t.Path));
            w.Close();
        }

        /// <summary>M3: Der Kopf des Rechtsklickmenüs kürzt einen 255 Zeichen langen Namen auf die Grenze; die Endung bleibt sichtbar.</summary>
        [AvaloniaFact]
        public void RowMenu_LongName_TitleShortened()
        {
            using var env = new TestEnv();
            string longName = new string('n', 251) + ".pdf";
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            DirectoryView v = rt.Ws.Left.Active.View;
            FileEntry eins = v.Visible.Single(i => i.Entry.Name == "eins.txt").Entry;
            v.SetEntries(new[] { eins, new FileEntry { Name = longName, Size = 5 } }, hasParent: true);   // nur in der Ansicht: kein so langer Pfad auf der Platte
            w.SyncPanels();
            Pump.Until(() => true);

            ContextMenu m = RightClickRow(w, rt, longName);
            string title = CommandMenu.TitleOf(m)!;
            Assert.True(title.Length <= Format.ShortNameMax, title.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(Format.Shorten(longName), title);
            Assert.EndsWith("….pdf", title);
            w.Close();
        }
    }
}
