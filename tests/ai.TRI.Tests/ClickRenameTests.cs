using System;
using System.Collections.Generic;
using System.Diagnostics;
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
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Umbenennen per Klick wie im Windows-Explorer: Klick auf den Namen des schon allein gewählten Eintrags, nach der Doppelklickzeit das Feld in
    /// der Zeile; nie mit Strg/Umschalt, bei mehreren markierten, beim Ziehen, mit der rechten Taste, beim aktivierenden Klick; Bildlauf, andere
    /// Auswahl, Neuladen, Tasten und Fensterwechsel brechen ab; ein Doppelklick öffnet.
    /// </summary>
    public sealed class ClickRenameTests : IDisposable
    {
        public void Dispose() => L.Init(L.Detect());

        /// <summary>Doppelklickzeit in den Tests (kurz, damit sie schnell laufen).</summary>
        static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(250);

        // ---- Hilfen: die Liste allein ----

        static FileEntry FileE(string name) => new() { Name = name, ModifiedUtc = new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc) };

        static FileEntry DirE(string name) => new() { Name = name, Kind = EntryKind.Directory };

        static FileEntry[] Entries(int extra = 0)
            => [DirE("ordner"), FileE("andere.txt"), FileE("bericht.txt"), .. Enumerable.Range(0, extra).Select(i => FileE($"z{i:D3}.txt"))];

        sealed class Rig
        {
            public required Window W;
            public required FileListControl List;
            public required DirectoryView View;
            public required TextBox Other;
            public readonly List<FileItem> Requests = new();
            public readonly List<FileItem> Opened = new();
        }

        /// <summary>Die Liste (mit „bericht.txt“ unter dem Cursor) neben einem Textfeld in einem Fenster; die Liste hat den Fokus.</summary>
        static Rig Show(int extra = 0, int height = 600)
        {
            var view = new DirectoryView(StringComparer.OrdinalIgnoreCase);
            view.SetEntries(Entries(extra), true);
            Assert.True(view.TrySelect("bericht.txt"));
            var list = new FileListControl { View = view, DoubleClickTime = () => Delay };
            var other = new TextBox();
            DockPanel.SetDock(other, Dock.Top);
            var w = new Window { Width = 800, Height = height, Content = new DockPanel { Children = { other, list } } };
            var rig = new Rig { W = w, List = list, View = view, Other = other };
            list.RenameRequested += rig.Requests.Add;
            list.ItemActivated += rig.Opened.Add;
            w.Show();
            list.Focus();
            Pump.Until(() => list.IsFocused && list.Bounds.Height > 0);
            Wait(Delay * 2);   // das Aktivieren des Fensters beim Zeigen liegt hinter uns
            return rig;
        }

        static void Wait(TimeSpan t)
        {
            var sw = Stopwatch.StartNew();
            Pump.Until(() => sw.Elapsed >= t);
        }

        static int Row(Rig r, string name) => r.View.Visible.ToList().FindIndex(i => i.Entry.Name == name);

        /// <summary>Mitte des gezeichneten Namens einer Zeile, in Fensterkoordinaten.</summary>
        static Point NameAt(Rig r, string name)
            => r.List.TranslatePoint(r.List.NameTextRect(Row(r, name))!.Value.Center, r.W)!.Value;

        static void Click(Window w, Point p, MouseButton b = MouseButton.Left, RawInputModifiers m = RawInputModifiers.None)
        {
            w.MouseDown(p, b, m);
            w.MouseUp(p, b, m);
            Pump.Until(() => true);
        }

        /// <summary>Länger als die Doppelklickzeit gewartet: kein Umbenennen verlangt, keins geplant.</summary>
        static void AssertNoRename(Rig r)
        {
            Wait(Delay * 2.5);
            Assert.Empty(r.Requests);
            Assert.False(r.List.IsClickRenamePending);
        }

        // ---- Klick auf den Namen des gewählten Eintrags ----

        [AvaloniaFact]
        public void Click_OnNameOfSelected_RequestsRenameAfterDoubleClickTime()
        {
            var r = Show();
            var sw = Stopwatch.StartNew();
            Click(r.W, NameAt(r, "bericht.txt"));
            Assert.Empty(r.Requests);                       // nicht sofort: ein Doppelklick könnte folgen
            Assert.True(r.List.IsClickRenamePending);
            Pump.Until(() => r.Requests.Count > 0);
            Assert.True(sw.Elapsed >= Delay - TimeSpan.FromMilliseconds(20), $"{sw.Elapsed}");
            Assert.Equal("bericht.txt", Assert.Single(r.Requests).Entry.Name);
            Assert.Empty(r.Opened);
            Assert.False(r.List.IsClickRenamePending);
            r.W.Close();
        }

        [AvaloniaFact]
        public void Click_OnNotYetSelected_OnlySelects_SecondClickRenames()
        {
            var r = Show();
            Click(r.W, NameAt(r, "andere.txt"));
            Assert.Equal("andere.txt", r.View.Current!.Entry.Name);
            AssertNoRename(r);
            Click(r.W, NameAt(r, "andere.txt"));           // jetzt ist er gewählt
            Pump.Until(() => r.Requests.Count > 0);
            Assert.Equal("andere.txt", Assert.Single(r.Requests).Entry.Name);
            r.W.Close();
        }

        [AvaloniaFact]
        public void Click_BesideTheName_DoesNotRename()
        {
            var r = Show();
            Rect name = r.List.NameTextRect(Row(r, "bericht.txt"))!.Value;
            Click(r.W, r.List.TranslatePoint(new Point(name.X - 10, name.Center.Y), r.W)!.Value);     // auf dem Symbol
            Click(r.W, r.List.TranslatePoint(new Point(r.List.Bounds.Width - 40, name.Center.Y), r.W)!.Value);   // andere Spalte
            Assert.Equal("bericht.txt", r.View.Current!.Entry.Name);
            AssertNoRename(r);
            r.W.Close();
        }

        [AvaloniaFact]
        public void Click_OnFolderName_Renames_ParentNever()
        {
            var r = Show();
            Assert.True(r.View.TrySelect("ordner"));
            r.List.Refresh();
            Click(r.W, NameAt(r, "ordner"));
            Pump.Until(() => r.Requests.Count > 0);
            Assert.Equal("ordner", Assert.Single(r.Requests).Entry.Name);

            r.Requests.Clear();
            r.View.Cursor = 0;   // ".."
            r.List.Refresh();
            Click(r.W, NameAt(r, ".."));
            AssertNoRename(r);
            r.W.Close();
        }

        [AvaloniaFact]
        public void DoubleClick_Opens_AndCancelsRename()
        {
            var r = Show();
            Point p = NameAt(r, "bericht.txt");
            r.W.MouseDown(p, MouseButton.Left);
            r.W.MouseUp(p, MouseButton.Left);
            r.W.MouseDown(p, MouseButton.Left);
            r.W.MouseUp(p, MouseButton.Left);
            Pump.Until(() => r.Opened.Count > 0);
            Assert.Equal("bericht.txt", Assert.Single(r.Opened).Entry.Name);
            AssertNoRename(r);
            r.W.Close();
        }

        // ---- kein Umbenennen ----

        [AvaloniaTheory]
        [InlineData(RawInputModifiers.Control)]
        [InlineData(RawInputModifiers.Shift)]
        public void Click_WithCtrlOrShift_DoesNotRename(RawInputModifiers mods)
        {
            var r = Show();
            Click(r.W, NameAt(r, "bericht.txt"), MouseButton.Left, mods);
            AssertNoRename(r);
            r.W.Close();
        }

        [AvaloniaFact]
        public void Click_WithSeveralSelected_DoesNotRename_AloneMarkedDoes()
        {
            var r = Show();
            r.View.Visible[Row(r, "andere.txt")].Marked = true;
            Click(r.W, NameAt(r, "bericht.txt"));
            AssertNoRename(r);

            // nur der eigene Eintrag markiert: allein gewählt
            r.View.Visible[Row(r, "andere.txt")].Marked = false;
            r.View.Visible[Row(r, "bericht.txt")].Marked = true;
            Click(r.W, NameAt(r, "bericht.txt"));
            Pump.Until(() => r.Requests.Count > 0);
            r.W.Close();
        }

        [AvaloniaFact]
        public void RightClick_DoesNotRename()
        {
            var r = Show();
            int menus = 0;
            r.List.ContextMenuRequested += _ => menus++;
            Click(r.W, NameAt(r, "bericht.txt"), MouseButton.Right);
            Assert.Equal(1, menus);
            AssertNoRename(r);
            r.W.Close();
        }

        [AvaloniaFact]
        public void Drag_DoesNotRename()
        {
            var r = Show();
            int drags = 0;
            r.List.DragRequested += (_, _) => drags++;
            Point p = NameAt(r, "bericht.txt");
            r.W.MouseDown(p, MouseButton.Left);
            r.W.MouseMove(p + new Vector(30, 20), RawInputModifiers.LeftMouseButton);
            r.W.MouseUp(p + new Vector(30, 20), MouseButton.Left);
            Pump.Until(() => true);
            Assert.Equal(1, drags);
            AssertNoRename(r);
            r.W.Close();
        }

        [AvaloniaFact]
        public void FirstClick_ActivatingTheList_DoesNotRename()
        {
            var r = Show();
            r.Other.Focus();
            Pump.Until(() => r.Other.IsFocused);
            Click(r.W, NameAt(r, "bericht.txt"));          // aktiviert die Liste nur
            Assert.True(r.List.IsFocused);
            AssertNoRename(r);
            Click(r.W, NameAt(r, "bericht.txt"));          // der zweite Klick benennt um
            Pump.Until(() => r.Requests.Count > 0);
            r.W.Close();
        }

        [AvaloniaFact]
        public void FirstClick_ActivatingTheWindow_DoesNotRename()
        {
            var r = Show();
            r.W.Activate();                                // Fenster aktiviert (die Liste behält den Fokus) …
            Pump.Until(() => r.W.IsActive);
            Click(r.W, NameAt(r, "bericht.txt"));          // … und gleich geklickt: der aktivierende Klick
            AssertNoRename(r);
            Click(r.W, NameAt(r, "bericht.txt"));          // später: Umbenennen
            Pump.Until(() => r.Requests.Count > 0);
            r.W.Close();
        }

        [AvaloniaFact]
        public void Pending_CanceledByLeavingTheList()
        {
            var r = Show();
            Click(r.W, NameAt(r, "bericht.txt"));
            Assert.True(r.List.IsClickRenamePending);
            r.Other.Focus();                               // Fokus woanders (Tab, Pfadleiste, anderes Fenster)
            Pump.Until(() => r.Other.IsFocused);
            AssertNoRename(r);
            r.W.Close();
        }

        // ---- Abbruch des geplanten Umbenennens ----

        [AvaloniaFact]
        public void Pending_CanceledByScrolling()
        {
            var r = Show(extra: 200, height: 300);
            Point p = NameAt(r, "bericht.txt");
            Click(r.W, p);
            Assert.True(r.List.IsClickRenamePending);
            r.W.MouseWheel(p, new Vector(0, -1));
            Pump.Until(() => true);
            Assert.True(r.List.TopRow > 0);
            AssertNoRename(r);
            r.W.Close();
        }

        [AvaloniaFact]
        public void Pending_CanceledBySelectionChange()
        {
            var r = Show();
            Click(r.W, NameAt(r, "bericht.txt"));
            Assert.True(r.List.IsClickRenamePending);
            Assert.True(r.View.TrySelect("andere.txt"));   // von außen (Befehl, Suche)
            r.List.Refresh();
            AssertNoRename(r);

            // mit der Tastatur
            Click(r.W, NameAt(r, "andere.txt"));
            Assert.True(r.List.IsClickRenamePending);
            r.W.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            r.W.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            AssertNoRename(r);

            // Markierung von außen (Leertaste, Befehl): beim Ablauf geprüft
            Assert.True(r.View.TrySelect("bericht.txt"));
            r.List.Refresh();
            Wait(Delay * 2);
            Click(r.W, NameAt(r, "bericht.txt"));
            Assert.True(r.List.IsClickRenamePending);
            r.View.Visible[Row(r, "andere.txt")].Marked = true;
            AssertNoRename(r);
            r.W.Close();
        }

        [AvaloniaFact]
        public void Pending_CanceledByReload()
        {
            var r = Show();
            Click(r.W, NameAt(r, "bericht.txt"));
            Assert.True(r.List.IsClickRenamePending);
            r.View.SetEntries(Entries(), true);           // Ordner neu gelesen: neue Einträge, Cursor bleibt auf dem Namen
            r.List.Refresh();
            Assert.Equal("bericht.txt", r.View.Current!.Entry.Name);
            AssertNoRename(r);
            r.W.Close();
        }

        [AvaloniaFact]
        public void Pending_CanceledByOtherView()
        {
            var r = Show();
            Click(r.W, NameAt(r, "bericht.txt"));
            Assert.True(r.List.IsClickRenamePending);
            var other = new DirectoryView(StringComparer.OrdinalIgnoreCase);
            other.SetEntries(Entries(), false);
            r.List.View = other;                           // anderer Tab bzw. Ordner
            AssertNoRename(r);
            r.W.Close();
        }

        // ---- im Hauptfenster: derselbe Weg wie F2 ----

        static (MainWindow, AppRuntime) Open(TestEnv env, string folder)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            env.Session(folder, folder);
            var platform = new FakePlatform();
            ((MemorySystemIntegration)platform.Integration).DoubleClickTime = Delay;
            var rt = env.Start(platform);
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            Wait(Delay * 2);
            return (w, rt);
        }

        static OverlayHost Overlays(Window w) => w.FindControl<OverlayHost>("Overlays")!;

        static FileListControl LeftList(Window w) => w.FindControl<FilePanel>("LeftPanel")!.FindControl<FileListControl>("List")!;

        static Point NameIn(Window w, AppRuntime rt, string name)
        {
            FileListControl list = LeftList(w);
            int row = rt.Ws.Left.Active.View.Visible.ToList().FindIndex(i => i.Entry.Name == name);
            return list.TranslatePoint(list.NameTextRect(row)!.Value.Center, w)!.Value;
        }

        /// <summary>„name“ unter den Cursor der linken Liste, die den Fokus hat; dann Klick auf den Namen und warten, bis das Feld da ist.</summary>
        static InlineRename ClickRename(Window w, AppRuntime rt, string name)
        {
            var view = rt.Ws.Left.Active.View;
            Pump.Until(() => view.TrySelect(name));
            FileListControl list = LeftList(w);
            list.Refresh();
            list.Focus();
            Pump.Until(() => list.IsFocused);
            Click(w, NameIn(w, rt, name));
            Assert.Null(Overlays(w).Current);              // erst nach der Doppelklickzeit
            InlineRename? ed = null;
            Pump.Until(() => (ed = Overlays(w).Current as InlineRename) != null);
            Pump.Until(() => ed!.Box.IsFocused);
            return ed!;
        }

        static void Press(Window w, Key key, PhysicalKey physical)
        {
            w.KeyPress(key, RawInputModifiers.None, physical, null);
            w.KeyRelease(key, RawInputModifiers.None, physical, null);
            Pump.Until(() => true);
        }

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void App_ClickRename_File_StemSelected_EnterRenames()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "bericht.txt", "andere.txt");
            var (w, rt) = Open(env, a);

            var ed = ClickRename(w, rt, "bericht.txt");
            Assert.Equal("bericht.txt", ed.Box.Text);
            Assert.Equal((0, 7), (ed.Box.SelectionStart, ed.Box.SelectionEnd));   // Name ohne Endung
            w.KeyTextInput("neu");
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => Overlays(w).Current == null);
            Pump.Until(() => File.Exists(Path.Combine(a, "neu.txt")) && rt.Ws.Left.Active.View.Current?.Entry.Name == "neu.txt");
            Assert.False(File.Exists(Path.Combine(a, "bericht.txt")));
            w.Close();
        }

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void App_ClickRename_Folder_AllSelected_ClickOutsideCommits()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            Directory.CreateDirectory(Path.Combine(a, "ordner.alt"));
            var (w, rt) = Open(env, a);
            Pump.Until(() => rt.Ws.Left.Active.View.TrySelect("ordner.alt"));

            var ed = ClickRename(w, rt, "ordner.alt");
            Assert.Equal((0, 10), (ed.Box.SelectionStart, ed.Box.SelectionEnd));  // Ordner: alles, auch mit Punkt
            w.KeyTextInput("projekt");
            // Klick daneben (auf die rechte Liste): übernimmt den Namen
            FileListControl right = w.FindControl<FilePanel>("RightPanel")!.FindControl<FileListControl>("List")!;
            Click(w, right.TranslatePoint(new Point(right.Bounds.Width / 2, right.Bounds.Height - 10), w)!.Value);
            Pump.Until(() => Overlays(w).Current == null);
            Pump.Until(() => Directory.Exists(Path.Combine(a, "projekt")));
            Assert.False(Directory.Exists(Path.Combine(a, "ordner.alt")));
            w.Close();
        }

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void App_ClickRename_EscCancels_ForbiddenCharShowsExplorerHint()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "bericht.txt");
            var (w, rt) = Open(env, a);

            var ed = ClickRename(w, rt, "bericht.txt");
            w.KeyTextInput("a:b");                         // „:“ kommt nicht hinein, der Hinweis erscheint
            Pump.Until(() => ed.ErrorVisible);
            Assert.Equal("ab.txt", ed.Box.Text);
            Assert.Equal("Ein Dateiname darf keines der folgenden Zeichen enthalten:\n\\ / : * ? \" < > |", ed.ErrorText);
            Assert.False(ed.IsInvalid);                    // der Name selbst ist gültig
            w.KeyTextInput("?");                           // nur Verbotenes: nichts ändert sich, der Hinweis bleibt
            Assert.Equal("ab.txt", ed.Box.Text);
            Assert.True(ed.ErrorVisible);
            w.KeyTextInput("c");                           // weiter tippen: der Hinweis geht
            Pump.Until(() => !ed.ErrorVisible);
            Assert.Equal("abc.txt", ed.Box.Text);

            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => Overlays(w).Current == null);
            Assert.True(File.Exists(Path.Combine(a, "bericht.txt")));
            Assert.False(File.Exists(Path.Combine(a, "abc.txt")));
            w.Close();
        }

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void App_DoubleClick_OpensFolder_NoRename_F2StillWorks()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            string sub = env.Folder(Path.Combine("a", "sub"), "zwei.txt");
            var (w, rt) = Open(env, a);
            var view = rt.Ws.Left.Active.View;
            Pump.Until(() => view.TrySelect("sub"));
            FileListControl list = LeftList(w);
            list.Refresh();
            list.Focus();
            Pump.Until(() => list.IsFocused);

            Point p = NameIn(w, rt, "sub");
            w.MouseDown(p, MouseButton.Left);
            w.MouseUp(p, MouseButton.Left);
            w.MouseDown(p, MouseButton.Left);
            w.MouseUp(p, MouseButton.Left);
            Pump.Until(() => rt.Ws.Left.Active.Path == sub && rt.Ws.Left.Active.State == LoadState.Idle);
            Wait(Delay * 2.5);
            Assert.Null(Overlays(w).Current);

            // F2 öffnet das Feld wie bisher, auch wenn gerade ein Umbenennen per Klick geplant ist (nur ein Feld)
            var v2 = rt.Ws.Left.Active.View;
            Pump.Until(() => v2.TrySelect("zwei.txt"));
            list.Refresh();
            Wait(Delay * 2);
            Click(w, NameIn(w, rt, "zwei.txt"));
            Assert.True(list.IsClickRenamePending);
            Press(w, Key.F2, PhysicalKey.F2);
            var ed = Assert.IsType<InlineRename>(Overlays(w).Current ?? WaitOverlay(w));
            Assert.False(list.IsClickRenamePending);
            Wait(Delay * 2.5);
            Assert.Same(ed, Overlays(w).Current);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => Overlays(w).Current == null);
            w.Close();
        }

        static Overlay WaitOverlay(Window w)
        {
            Overlay? o = null;
            Pump.Until(() => (o = Overlays(w).Current) != null);
            return o!;
        }
    }
}
