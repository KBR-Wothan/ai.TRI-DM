using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using Aitri.Controls;
using Aitri.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Windows-Anbindung in der Oberfläche: „Weitere Optionen (Windows)“ als letzter Eintrag beider Rechtsklickmenüs (im zip deaktiviert, mit
    /// Grund), Umschalt+Rechtsklick öffnet es direkt am Mauszeiger, Strg+Umschalt+F10 an der Cursorzeile; Besitzer ist das Hauptfenster.
    /// Die Shell zeichnet nur auf (<see cref="FakePlatform.SystemMenuCalls"/>), es öffnet sich nie ein echtes Windows-Menü.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class ShellUiTests : IDisposable
    {
        public ShellUiTests() => L.Init("de");
        public void Dispose() => L.Init(L.Detect());

        const string SystemMenu = "shell.systemMenu";

        static (MainWindow, AppRuntime, FakePlatform) Open(TestEnv env, string left, string right)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            env.Session(left, right);
            var p = new FakePlatform();
            var rt = env.Start(p);
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            return (w, rt, p);
        }

        static FileListControl ListOf(Window w) => w.FindControl<FilePanel>("LeftPanel")!.FileList;

        /// <summary>Punkt der Zeile mit diesem Namen in Fensterkoordinaten.</summary>
        static Point RowPoint(MainWindow w, AppRuntime rt, string name)
        {
            int row = rt.Ws.Left.Active.View.Visible.ToList().FindIndex(i => !i.IsParent && i.Entry.Name == name);
            Assert.True(row >= 0, name);
            FileListControl list = ListOf(w);
            return list.TranslatePoint(list.RowRect(row)!.Value.Center, w)!.Value;
        }

        static Point FreePoint(MainWindow w)
        {
            FileListControl list = ListOf(w);
            return list.TranslatePoint(new Point(list.Bounds.Width / 2, list.Bounds.Height - 4), w)!.Value;
        }

        static ContextMenu RightClick(MainWindow w, Point at)
        {
            w.MouseDown(at, MouseButton.Right);
            w.MouseUp(at, MouseButton.Right);
            Pump.Until(() => w.OpenMenu != null);
            return w.OpenMenu!;
        }

        static void CloseMenu(MainWindow w)
        {
            w.OpenMenu?.Close();
            Pump.Until(() => w.OpenMenu == null);
        }

        static string[] Ids(ContextMenu m) => CommandMenu.CommandItems(m).Select(i => CommandMenu.IdOf(i)!).ToArray();

        static MenuItem Item(ContextMenu m, string id) => CommandMenu.CommandItems(m).Single(i => CommandMenu.IdOf(i) == id);

        static PixelPoint Screen(MainWindow w, Point inWindow) => w.PointToScreen(inWindow);

        /// <summary>
        /// Zeilen- und Leerflächenmenü enden mit „Weitere Optionen (Windows)“ (Taste Strg+Umschalt+F10); der Klick fragt das Windows-Menü für die
        /// Zeile bzw. den Ordner an, am Mauszeiger, mit dem Hauptfenster als Besitzer. Im zip ist der Eintrag deaktiviert und nennt den Grund.
        /// </summary>
        [AvaloniaFact]
        public void ContextMenu_LastEntryIsWindowsOptions()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt");
            using (var za = ZipFile.Open(Path.Combine(a, "Archiv.zip"), ZipArchiveMode.Create))
            using (var s = new StreamWriter(za.CreateEntry("Notiz.txt").Open(), new UTF8Encoding(false)))
                s.Write("Hallo");
            var (w, rt, p) = Open(env, a, a);

            Point row = RowPoint(w, rt, "zwei.txt");
            ContextMenu m = RightClick(w, row);
            Assert.Equal(SystemMenu, Ids(m)[^1]);
            Assert.Equal(("Weitere Optionen (Windows)", "Strg+Umschalt+F10"), CommandMenu.HeaderOf(Item(m, SystemMenu)));
            Assert.True(Item(m, SystemMenu).IsEnabled);
            CommandMenu.Click(m, SystemMenu);
            Pump.Until(() => p.SystemMenuCalls.Count == 1);
            var call = p.SystemMenuCalls.Single();
            Assert.Equal(SystemMenuOptions.None, call.Options);   // eigenes Menü: ohne erweiterte Einträge
            Assert.Equal(new[] { Path.Combine(a, "zwei.txt") }, call.Paths);
            Assert.Equal(Screen(w, row), new PixelPoint(call.X, call.Y));   // am Mauszeiger
            Assert.Equal(w.TryGetPlatformHandle()?.Handle ?? 0, call.Owner);
            CloseMenu(w);

            // freie Fläche: der Ordner
            Point free = FreePoint(w);
            m = RightClick(w, free);
            Assert.Equal(SystemMenu, Ids(m)[^1]);
            CommandMenu.Click(m, SystemMenu);
            Pump.Until(() => p.SystemMenuCalls.Count == 2);
            call = p.SystemMenuCalls.Last();
            Assert.Equal(new[] { a }, call.Paths);
            Assert.Equal(SystemMenuOptions.Background, call.Options);   // das Menü der freien Fläche, nicht der Ordner als Eintrag
            Assert.Equal(Screen(w, free), new PixelPoint(call.X, call.Y));
            CloseMenu(w);

            // im zip: deaktiviert, mit Grund
            Assert.True(rt.Ws.Left.Active.View.TrySelect("Archiv.zip"));
            w.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            w.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            PanelTab tab = rt.Ws.Left.Active;
            Pump.Until(() => tab.List is ZipSource && tab.State == LoadState.Idle && tab.View.Visible.Count > 0);
            w.SyncPanels();
            Pump.Until(() => true);
            m = RightClick(w, RowPoint(w, rt, "Notiz.txt"));
            MenuItem zipItem = Item(m, SystemMenu);
            Assert.Equal(SystemMenu, Ids(m)[^1]);
            Assert.False(zipItem.IsEnabled);
            Assert.Equal("Im zip gibt es das Windows-Menü nicht.", ToolTip.GetTip(zipItem));
            CloseMenu(w);
            Assert.Equal(2, p.SystemMenuCalls.Count);
            w.Close();
        }

        /// <summary>
        /// Umschalt+Rechtsklick öffnet das Windows-Menü direkt (kein eigenes Menü), am Mauszeiger – für die Zeile (nicht markiert: nur sie) bzw.
        /// auf der freien Fläche für den Ordner. Strg+Umschalt+F10 öffnet es an der Cursorzeile; Umschalt+F10 bleibt beim eigenen Menü.
        /// </summary>
        [AvaloniaFact]
        public void ShiftRightClick_OpensSystemMenu()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt", "drei.txt");
            var (w, rt, p) = Open(env, a, a);
            DirectoryView view = rt.Ws.Left.Active.View;
            Assert.True(view.TrySelect("drei.txt"));
            view.ToggleMark();

            Point row = RowPoint(w, rt, "zwei.txt");
            w.MouseDown(row, MouseButton.Right, RawInputModifiers.Shift);
            w.MouseUp(row, MouseButton.Right, RawInputModifiers.Shift);
            Pump.Until(() => p.SystemMenuCalls.Count == 1);
            Assert.Null(w.OpenMenu);
            var call = p.SystemMenuCalls.Single();
            Assert.Equal(new[] { Path.Combine(a, "zwei.txt") }, call.Paths);     // nicht markiert: nur die Zeile
            Assert.Equal(SystemMenuOptions.ExtendedVerbs, call.Options);         // Umschalt: erweiterte Einträge wie im Explorer
            Assert.Equal(Screen(w, row), new PixelPoint(call.X, call.Y));
            Assert.Equal("zwei.txt", view.Current!.Entry.Name);
            Assert.True(view.Visible.Single(i => i.Entry.Name == "drei.txt").Marked);   // Markierung bleibt

            Point free = FreePoint(w);
            w.MouseDown(free, MouseButton.Right, RawInputModifiers.Shift);
            w.MouseUp(free, MouseButton.Right, RawInputModifiers.Shift);
            Pump.Until(() => p.SystemMenuCalls.Count == 2);
            Assert.Equal(new[] { a }, p.SystemMenuCalls.Last().Paths);
            Assert.Equal(SystemMenuOptions.Background | SystemMenuOptions.ExtendedVerbs, p.SystemMenuCalls.Last().Options);
            Assert.Null(w.OpenMenu);

            // Strg+Umschalt+F10: an der Cursorzeile, für die Markierten
            w.KeyPress(Key.F10, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.F10, null);
            w.KeyRelease(Key.F10, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.F10, null);
            Pump.Until(() => p.SystemMenuCalls.Count == 3);
            call = p.SystemMenuCalls.Last();
            Assert.Equal(new[] { Path.Combine(a, "drei.txt") }, call.Paths);
            Assert.Equal(SystemMenuOptions.None, call.Options);                  // Tastatur: ohne erweiterte Einträge
            FileListControl list = ListOf(w);
            Rect cell = list.NameCellRect(view.Cursor)!.Value;
            Assert.Equal(list.PointToScreen(cell.BottomLeft), new PixelPoint(call.X, call.Y));
            Assert.Null(w.OpenMenu);

            // Umschalt+F10 bleibt beim eigenen Menü
            w.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            Pump.Until(() => w.OpenMenu != null);
            w.KeyRelease(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            Assert.Equal(SystemMenu, Ids(w.OpenMenu!)[^1]);
            CloseMenu(w);
            Assert.Equal(3, p.SystemMenuCalls.Count);
            w.Close();
        }

        /// <summary>Antwortet das Windows-Menü nicht rechtzeitig, kommt der Hinweis in der Meldungszeile.</summary>
        [AvaloniaFact]
        public void SystemMenu_TimedOut_ShowsHint()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt, p) = Open(env, a, a);
            p.SystemMenuAnswer = SystemMenuResult.TimedOut;
            Assert.True(rt.Ws.Left.Active.View.TrySelect("eins.txt"));
            w.KeyPress(Key.F10, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.F10, null);
            w.KeyRelease(Key.F10, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.F10, null);
            Pump.Until(() => w.FindControl<TextBlock>("MessageText")!.Text
                == "Das Windows-Menü antwortet nicht (z. B. Netzlaufwerk oder eine Erweiterung) – später erneut versuchen.");
            w.Close();
        }
    }
}
