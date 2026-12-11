using System;
using System.Linq;
using System.Threading.Tasks;
using Aitri.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>Adresszeile per Maus und „Pfad kopieren“ (A6): Klick auf die freie Fläche, Rechtsklickmenü, ▾ mit den zuletzt besuchten Ordnern, Strg+Umschalt+C.</summary>
    public class PathBarTests
    {
        static (MainWindow, AppRuntime) Open(TestEnv env, string left, string right)
        {
            env.Session(left, right);
            var rt = env.Start();
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Loaded(rt);
            return (w, rt);
        }

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
        {
            w.KeyPress(key, mods, physical, null);
            w.KeyRelease(key, mods, physical, null);
            Pump.Until(() => true);
        }

        static string MessageOf(Window w) => w.FindControl<TextBlock>("MessageText")!.Text ?? "";

        static void RightClick(Window w, Control c)
        {
            Point p = c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), w)!.Value;
            w.MouseDown(p, MouseButton.Right);
            w.MouseUp(p, MouseButton.Right);
            Pump.Until(() => true);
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

        static PathBar BarOf(Window w, string panel) => w.FindControl<FilePanel>(panel)!.FindControl<PathBar>("PathLine")!;

        [AvaloniaFact]
        public void CtrlShiftC_CopiesToClipboard_Notifies()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt", "drei.txt");
            var (w, rt) = Open(env, a, a);
            var view = rt.Ws.Left.Active.View;

            // Cursor auf einer Datei, nichts markiert: deren vollständiger Pfad
            Assert.True(view.TrySelect("zwei.txt"));
            Press(w, Key.C, PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
            Pump.Until(() => MessageOf(w) == "Pfad kopiert");
            Assert.Equal(FsPath.Combine(a, "zwei.txt"), ClipboardText(w));

            // zwei markierte Einträge: beide Pfade, einer je Zeile
            Assert.True(view.TrySelect("eins.txt"));
            view.ToggleMark();
            Assert.True(view.TrySelect("drei.txt"));
            view.ToggleMark();
            Press(w, Key.C, PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
            Pump.Until(() => MessageOf(w) == "2 Pfade kopiert");
            Assert.Equal(new[] { FsPath.Combine(a, "drei.txt"), FsPath.Combine(a, "eins.txt") }.OrderBy(x => x),
                ClipboardText(w)!.Split(Environment.NewLine).OrderBy(x => x));
            w.Close();
        }

        [AvaloniaFact]
        public void PathBar_ClickFreeArea_EditsWithSelection()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            w.Width = 3200;   // genug Platz neben dem langen Pfad des Testordners: es bleibt freie Fläche
            Pump.Until(() => BarOf(w, "LeftPanel").Bounds.Width > 1400);
            var bar = BarOf(w, "LeftPanel");
            var edit = bar.FindControl<TextBox>("Edit")!;
            var segments = bar.FindControl<Control>("Segments")!;
            Assert.False(bar.IsEditing);

            // Klick auf einen Pfadteil wechselt dorthin und öffnet kein Eingabefeld
            var seg = bar.SegmentButtons[^1];
            Point onSegment = seg.TranslatePoint(new Point(seg.Bounds.Width / 2, seg.Bounds.Height / 2), w)!.Value;
            w.MouseDown(onSegment, MouseButton.Left);
            w.MouseUp(onSegment, MouseButton.Left);
            Pump.Until(() => rt.Ws.Left.Active.State == LoadState.Idle && w.InputHitTest(onSegment)?.GetType().Name != "LightDismissOverlayLayer");
            Assert.False(bar.IsEditing);

            // Klick weit rechts auf die freie Fläche: Eingabefeld, der ganze Pfad markiert
            Point free = segments.TranslatePoint(new Point(segments.Bounds.Width - 6, segments.Bounds.Height / 2), w)!.Value;
            w.MouseDown(free, MouseButton.Left);
            w.MouseUp(free, MouseButton.Left);
            Pump.Until(() => bar.IsEditing && edit.IsFocused);
            Assert.Equal(a, edit.Text);
            Assert.Equal((0, a.Length), (Math.Min(edit.SelectionStart, edit.SelectionEnd), Math.Max(edit.SelectionStart, edit.SelectionEnd)));
            Assert.Equal(a, edit.SelectedText);
            Assert.False(segments.IsVisible);
            w.Close();
        }

        [AvaloniaFact]
        public void PathBar_ContextMenu_CopyAndEdit()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            var bar = BarOf(w, "LeftPanel");
            Assert.NotNull(bar.ContextMenu);
            Assert.Equal(new[] { "Ordnerpfad kopieren", "Pfad bearbeiten" }, bar.ContextItems.Select(i => PathBar.HeaderOf(i).Name));
            Assert.Equal(bar.ContextItems, bar.ContextMenu!.Items.OfType<MenuItem>());

            // „Ordnerpfad kopieren“ kopiert den Ordnerpfad, auch wenn Einträge markiert sind
            rt.Ws.Left.Active.View.MarkAll();
            bar.ContextItems[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump.Until(() => MessageOf(w) == "Pfad kopiert");
            Assert.Equal(a, ClipboardText(w));

            // „Pfad bearbeiten“ öffnet das Eingabefeld mit markiertem Pfad
            bar.ContextItems[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var edit = bar.FindControl<TextBox>("Edit")!;
            Pump.Until(() => bar.IsEditing && edit.IsFocused);
            Assert.Equal(a, edit.SelectedText);
            w.Close();
        }

        [AvaloniaFact]
        public void PathBar_RecentDropdown_OpensFolder_ByKeyboard()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt"), b = env.Folder("b", "zwei.txt"), c = env.Folder("c", "drei.txt");
            var (w, rt) = Open(env, a, a);
            // Verlauf: c zuletzt, dann b, dann a (der gerade offene Ordner steht nicht in der Liste)
            DateTime now = DateTime.UtcNow.AddHours(1);
            rt.Services.Visits.Record(b, now.AddMinutes(1));
            rt.Services.Visits.Record(c, now.AddMinutes(2));
            var bar = BarOf(w, "LeftPanel");
            var edit = bar.FindControl<TextBox>("Edit")!;

            // Strg+L, dann F4: die Liste öffnet sich, ohne Maus
            Press(w, Key.L, PhysicalKey.L, RawInputModifiers.Control);
            Pump.Until(() => edit.IsFocused);
            Press(w, Key.F4, PhysicalKey.F4);
            Pump.Until(() => bar.RecentItems.Count > 0);
            Assert.Equal(new[] { c, b }, bar.RecentItems.Select(i => i.Header as string));

            // der erste Eintrag hat den Fokus; Pfeil abwärts und Enter wählen den zweiten: der Ordner öffnet sich in diesem Panel
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => rt.Ws.Left.Active.Path == b && rt.Ws.Left.Active.State == LoadState.Idle);
            Assert.Equal(a, rt.Ws.Right.Active.Path);   // das andere Panel bleibt
            w.Close();
        }


        /// <summary>Das Menü zeigt die geltende Taste von „Pfad bearbeiten“ (auch eine eigene Belegung), der Ordnerpfad hat keinen eigenen Befehl und keine Taste.</summary>
        [AvaloniaFact]
        public void PathBar_ContextMenu_ShowsCurrentKeys()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            var bar = BarOf(w, "LeftPanel");
            string? expected = KeyDisplay.First(w.Keys, "nav.editPath");
            Assert.False(string.IsNullOrEmpty(expected));

            RightClick(w, bar);
            Assert.Equal(("Pfad bearbeiten", expected), PathBar.HeaderOf(bar.ContextItems[1]));
            Assert.Equal(("Ordnerpfad kopieren", (string?)null), PathBar.HeaderOf(bar.ContextItems[0]));
            bar.ContextMenu!.Close();
            Pump.Until(() => true);

            // Taste entfernt: kein Tastentext, nicht eine falsche Taste
            w.Keys.Set("nav.editPath", Array.Empty<KeyChord>());
            RightClick(w, bar);
            Assert.Equal(("Pfad bearbeiten", (string?)null), PathBar.HeaderOf(bar.ContextItems[1]));
            w.Close();
        }

        /// <summary>F4 öffnet die Liste nur ohne Umschalttasten; Strg+F4, Umschalt+F4 und Alt+F4 haben andere Aufgaben.</summary>
        [AvaloniaFact]
        public void PathBar_F4WithModifiers_DoesNotOpenRecentList()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt"), b = env.Folder("b", "zwei.txt");
            var (w, rt) = Open(env, a, a);
            rt.Services.Visits.Record(b, DateTime.UtcNow.AddHours(1));
            var bar = BarOf(w, "LeftPanel");
            var edit = bar.FindControl<TextBox>("Edit")!;
            Press(w, Key.L, PhysicalKey.L, RawInputModifiers.Control);
            Pump.Until(() => edit.IsFocused);

            foreach (var mods in new[] { RawInputModifiers.Control, RawInputModifiers.Shift, RawInputModifiers.Alt })
            {
                Press(w, Key.F4, PhysicalKey.F4, mods);
                Assert.Empty(bar.RecentItems);
                Assert.True(bar.IsEditing);
            }
            Press(w, Key.F4, PhysicalKey.F4);
            Pump.Until(() => bar.RecentItems.Count > 0);
            w.Close();
        }

        /// <summary>Befehl „Zuletzt besuchte Ordner“ (Palette, ohne Taste): öffnet die Liste des aktiven Panels.</summary>
        [AvaloniaFact]
        public void RecentFoldersCommand_OpensListOfActivePanel()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt"), b = env.Folder("b", "zwei.txt");
            var (w, rt) = Open(env, a, a);
            rt.Services.Visits.Record(b, DateTime.UtcNow.AddHours(1));
            Assert.Empty(rt.Services.Keys.For("nav.recentFolders"));
            Assert.Contains(rt.Commands.All, d => d.Id == "nav.recentFolders" && d.InPalette);

            w.Execute("nav.recentFolders");
            var bar = BarOf(w, "LeftPanel");
            Pump.Until(() => bar.RecentItems.Count > 0);
            Assert.Equal(new[] { b }, bar.RecentItems.Select(i => i.Header as string));
            Assert.Empty(BarOf(w, "RightPanel").RecentItems);
            w.Close();
        }
        [AvaloniaFact]
        public void PathBar_RecentDropdown_ByMouse_ListsAtMostFifteen_NewestFirst()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            DateTime now = DateTime.UtcNow.AddHours(1);
            for (int i = 0; i < 20; i++) rt.Services.Visits.Record(env.Folder("f" + i.ToString("D2")), now.AddMinutes(i));
            var bar = BarOf(w, "LeftPanel");
            var button = bar.FindControl<Button>("RecentButton")!;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => bar.RecentItems.Count > 0);
            Assert.Equal(15, bar.RecentItems.Count);
            Assert.Equal(env.Folder("f19"), bar.RecentItems[0].Header);
            Assert.Equal(env.Folder("f05"), bar.RecentItems[^1].Header);
            w.Close();
        }
    }
}
