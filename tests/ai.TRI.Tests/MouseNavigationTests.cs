using System;
using System.Linq;
using Aitri.Dialogs;
using Aitri.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>Maus-Navigation (B4): Zurück/Vor-Tasten der Maus, ◀ ▶ ↑ vor der Pfadleiste, × am Tab.</summary>
    public class MouseNavigationTests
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

        static FilePanel PanelOf(Window w, string name) => w.FindControl<FilePanel>(name)!;

        static PathBar BarOf(Window w, string panel) => PanelOf(w, panel).FindControl<PathBar>("PathLine")!;

        static string MessageOf(Window w) => w.FindControl<TextBlock>("MessageText")!.Text ?? "";

        static Point CenterIn(Control c, Window w) => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), w)!.Value;

        static void Click(Window w, Point at, MouseButton button = MouseButton.Left)
        {
            w.MouseDown(at, button);
            w.MouseUp(at, button);
            Pump.Until(() => true);
        }

        static void Go(AppRuntime rt, PanelSide side, string path)
        {
            var tab = side.Active;
            _ = tab.NavigateAsync(path);
            Pump.Until(() => tab.Path == path && tab.State == LoadState.Idle);
        }

        /// <summary>Ordner a mit Unterordner sub; der linke Tab war in a und ist jetzt in a\sub (Verlauf: zurück möglich).</summary>
        static (string A, string Sub) WithSub(TestEnv env)
        {
            string a = env.Folder("a", "eins.txt");
            string sub = env.Folder(System.IO.Path.Combine("a", "sub"), "zwei.txt");
            return (a, sub);
        }

        // ---- Maustasten Zurück/Vor ----

        [AvaloniaFact]
        public void XButton1_GoesBack_XButton2_GoesForward()
        {
            using var env = new TestEnv();
            var (a, sub) = WithSub(env);
            var (w, rt) = Open(env, a, a);
            Go(rt, rt.Ws.Left, sub);
            Point over = CenterIn(PanelOf(w, "LeftPanel").FileList, w);

            Click(w, over, MouseButton.XButton1);
            Pump.Until(() => rt.Ws.Left.Active.Path == a && rt.Ws.Left.Active.State == LoadState.Idle);
            Click(w, over, MouseButton.XButton2);
            Pump.Until(() => rt.Ws.Left.Active.Path == sub && rt.Ws.Left.Active.State == LoadState.Idle);
            w.Close();
        }

        [AvaloniaFact]
        public void XButton_OverOtherPanel_ActivatesItFirst()
        {
            using var env = new TestEnv();
            var (a, sub) = WithSub(env);
            var (w, rt) = Open(env, a, a);
            Go(rt, rt.Ws.Left, sub);
            Go(rt, rt.Ws.Right, sub);
            Assert.Equal(Side.Left, rt.Ws.ActiveSide);

            Click(w, CenterIn(PanelOf(w, "RightPanel").FileList, w), MouseButton.XButton1);
            Pump.Until(() => rt.Ws.Right.Active.Path == a && rt.Ws.Right.Active.State == LoadState.Idle);
            Assert.Equal(Side.Right, rt.Ws.ActiveSide);
            Assert.Equal(sub, rt.Ws.Left.Active.Path);
            w.Close();
        }

        [AvaloniaFact]
        public void XButton_WithOverlayOpen_DoesNothing()
        {
            using var env = new TestEnv();
            var (a, sub) = WithSub(env);
            var (w, rt) = Open(env, a, a);
            Go(rt, rt.Ws.Left, sub);
            Press(w, Key.P, PhysicalKey.P, RawInputModifiers.Control);
            var overlays = w.FindControl<OverlayHost>("Overlays")!;
            Pump.Until(() => overlays.Current != null);

            Click(w, CenterIn(PanelOf(w, "LeftPanel").FileList, w), MouseButton.XButton1);
            Pump.Until(() => true);
            Assert.Equal(sub, rt.Ws.Left.Active.Path);
            Assert.NotNull(overlays.Current);
            w.Close();
        }

        [AvaloniaFact]
        public void XButton_WhileEditingPath_DoesNothing()
        {
            using var env = new TestEnv();
            var (a, sub) = WithSub(env);
            var (w, rt) = Open(env, a, a);
            Go(rt, rt.Ws.Left, sub);
            var bar = BarOf(w, "LeftPanel");
            Press(w, Key.L, PhysicalKey.L, RawInputModifiers.Control);
            Pump.Until(() => bar.IsEditing && bar.FindControl<TextBox>("Edit")!.IsFocused);

            Click(w, CenterIn(PanelOf(w, "LeftPanel").FileList, w), MouseButton.XButton1);
            Pump.Until(() => true);
            Assert.Equal(sub, rt.Ws.Left.Active.Path);
            Assert.True(bar.IsEditing);
            w.Close();
        }

        [AvaloniaFact]
        public void XButton_WhileCommandLineFocused_DoesNothing()
        {
            using var env = new TestEnv();
            var (a, sub) = WithSub(env);
            var (w, rt) = Open(env, a, a);
            Go(rt, rt.Ws.Left, sub);
            w.FocusCommandLine(null);
            var input = w.FindControl<CommandLine>("CmdLine")!.InputBox;
            Pump.Until(() => input.IsFocused);

            Click(w, CenterIn(PanelOf(w, "LeftPanel").FileList, w), MouseButton.XButton1);
            Pump.Until(() => true);
            Assert.Equal(sub, rt.Ws.Left.Active.Path);
            Assert.True(input.IsFocused);
            w.Close();
        }

        [AvaloniaFact]
        public void XButton_NoHistory_ShowsReason()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);

            Click(w, CenterIn(PanelOf(w, "LeftPanel").FileList, w), MouseButton.XButton1);
            Pump.Until(() => MessageOf(w) == "Kein Ordner im Verlauf.");
            Assert.Equal(a, rt.Ws.Left.Active.Path);
            w.Close();
        }

        // ---- ◀ ▶ ↑ ----

        static Button Nav(Window w, string panel, string name) => BarOf(w, panel).FindControl<Button>(name)!;

        /// <summary>Abgeblendete ◀ ▶ sind keine grauen Kacheln: die Knopffläche bleibt durchsichtig wie bei den bedienbaren, nur die Schrift ist gedämpft.</summary>
        [AvaloniaFact]
        public void PathBar_DisabledNavButtons_NoGreyTile()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            Button back = Nav(w, "LeftPanel", "NavBack"), up = Nav(w, "LeftPanel", "NavUp");
            Assert.False(back.IsEnabled);   // frischer Tab: kein Verlauf
            Assert.True(up.IsEnabled);
            static Avalonia.Media.IBrush? Face(Button b) => b.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().First(p => p.Name == "PART_ContentPresenter").Background;
            Pump.Until(() => back.GetVisualDescendants().Any());
            Avalonia.Media.IBrush? face = Face(back);
            Assert.True(face == null || face is Avalonia.Media.ISolidColorBrush { Color.A: 0 }, $"abgeblendet: {face}");
            Assert.True(back.Opacity < 1);   // Schrift gedämpft
            w.Close();
        }

        [AvaloniaFact]
        public void PathBar_NavButtons_EnabledFollowsHistory()
        {
            using var env = new TestEnv();
            var (a, sub) = WithSub(env);
            var (w, rt) = Open(env, a, a);
            Button back = Nav(w, "LeftPanel", "NavBack"), fwd = Nav(w, "LeftPanel", "NavForward"), up = Nav(w, "LeftPanel", "NavUp");

            Assert.False(back.IsEnabled);
            Assert.False(fwd.IsEnabled);
            Assert.True(up.IsEnabled);

            Go(rt, rt.Ws.Left, sub);
            Pump.Until(() => back.IsEnabled);
            Assert.False(fwd.IsEnabled);

            Click(w, CenterIn(back, w));
            Pump.Until(() => rt.Ws.Left.Active.Path == a && fwd.IsEnabled);
            Assert.False(back.IsEnabled);

            string root = FsPath.Root(a);
            Go(rt, rt.Ws.Left, root);
            Pump.Until(() => !up.IsEnabled);
            w.Close();
        }

        [AvaloniaFact]
        public void PathBar_NavButtons_Click_Navigates()
        {
            using var env = new TestEnv();
            var (a, sub) = WithSub(env);
            var (w, rt) = Open(env, sub, sub);
            Assert.Equal(Side.Left, rt.Ws.ActiveSide);

            // ↑ in der rechten Pfadleiste: das rechte Panel wird aktiv und geht nach oben
            Click(w, CenterIn(Nav(w, "RightPanel", "NavUp"), w));
            Pump.Until(() => rt.Ws.Right.Active.Path == a && rt.Ws.Right.Active.State == LoadState.Idle);
            Assert.Equal(Side.Right, rt.Ws.ActiveSide);
            Assert.Equal(sub, rt.Ws.Left.Active.Path);

            Click(w, CenterIn(Nav(w, "RightPanel", "NavBack"), w));
            Pump.Until(() => rt.Ws.Right.Active.Path == sub && rt.Ws.Right.Active.State == LoadState.Idle);
            Click(w, CenterIn(Nav(w, "RightPanel", "NavForward"), w));
            Pump.Until(() => rt.Ws.Right.Active.Path == a && rt.Ws.Right.Active.State == LoadState.Idle);
            w.Close();
        }

        [AvaloniaFact]
        public void PathBar_NavButtons_TooltipShowsCurrentKey()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            Button back = Nav(w, "LeftPanel", "NavBack");

            string key = KeyDisplay.First(w.Keys, "nav.back")!;
            Assert.False(string.IsNullOrEmpty(key));
            Assert.Equal($"Zurück ({key})", ToolTip.GetTip(back));
            Assert.Equal("Zurück", Avalonia.Automation.AutomationProperties.GetName(back));

            w.Keys.Set("nav.back", new[] { KeyChord.Parse("Ctrl+Shift+K") });
            w.MouseMove(CenterIn(back, w));
            Pump.Until(() => true);
            string now = KeyDisplay.First(w.Keys, "nav.back")!;
            Assert.NotEqual(key, now);
            Assert.Equal($"Zurück ({now})", ToolTip.GetTip(back));

            w.Keys.Set("nav.back", Array.Empty<KeyChord>());
            w.MouseMove(CenterIn(Nav(w, "LeftPanel", "NavUp"), w));
            w.MouseMove(CenterIn(back, w));
            Pump.Until(() => true);
            Assert.Equal("Zurück", ToolTip.GetTip(back));
            w.Close();
        }

        /// <summary>Mausbewegung über der Pfadleiste: die Hinweise von ◀ ▶ ↑ werden nur neu gesetzt, wenn ein anderer Knopf überfahren wird, nicht bei jeder Bewegung.</summary>
        [AvaloniaFact]
        public void PathBar_NavTips_RefreshOnlyWhenHoveredButtonChanges()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            var bar = BarOf(w, "LeftPanel");
            // gezählt wird nur das Überfahren (NavHoverRefreshCount): die Auffrischung der Knöpfe beim Neuzeichnen der Panels kommt zu einem vom
            // Dispatcher bestimmten Zeitpunkt und gehört nicht zu dem, was hier geprüft wird. Die Knöpfe müssen gelegt sein, bevor ihre Lage gilt.
            Pump.Until(() => Nav(w, "LeftPanel", "NavBack").Bounds.Width > 0 && Nav(w, "LeftPanel", "NavUp").Bounds.Width > 0);
            Point back = CenterIn(Nav(w, "LeftPanel", "NavBack"), w);
            w.MouseMove(back);
            Pump.Until(() => bar.NavHoverRefreshCount == 1);
            int n = bar.NavHoverRefreshCount;

            w.MouseMove(back + new Vector(1, 0));
            w.MouseMove(back + new Vector(-1, 1));
            Pump.Until(() => true);
            Assert.Equal(n, bar.NavHoverRefreshCount);            // derselbe Knopf: nichts neu

            w.MouseMove(CenterIn(Nav(w, "LeftPanel", "NavUp"), w));
            Pump.Until(() => bar.NavHoverRefreshCount == n + 1);  // ein anderer Knopf: einmal neu
            Assert.Equal(n + 1, bar.NavHoverRefreshCount);
            w.Close();
        }

        // ---- × am Tab ----

        [AvaloniaFact]
        public void TabClose_AutomationName_FollowsLanguage()
        {
            using var env = new TestEnv();
            L.Init("de");
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            var strip = StripOf(w, "LeftPanel");
            Press(w, Key.T, PhysicalKey.T, RawInputModifiers.Control);
            Pump.Until(() => rt.Ws.Left.Tabs.Count == 2 && strip.Items.Count == 2);
            Assert.Equal("Tab schließen", Avalonia.Automation.AutomationProperties.GetName(CloseOf(strip, 0)));

            L.Init("en");
            try
            {
                w.Retranslate();
                Assert.Equal("Close tab", Avalonia.Automation.AutomationProperties.GetName(CloseOf(strip, 0)));
                Assert.StartsWith("Close tab", (string?)ToolTip.GetTip(CloseOf(strip, 0)));
            }
            finally { L.Init("de"); }   // auch wenn eine Prüfung scheitert: nie Englisch für die folgenden Tests stehen lassen
            w.Close();
        }

        static TabStrip StripOf(Window w, string panel) => PanelOf(w, panel).FindControl<TabStrip>("TabBar")!;

        static Button CloseOf(TabStrip strip, int i) => strip.Items[i].GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("close"));

        static bool HasClose(TabStrip strip, int i) => strip.Items[i].GetVisualDescendants().OfType<Button>().Any(b => b.Classes.Contains("close"));

        static Point TabCenter(TabStrip strip, int i, Window w) => CenterIn(strip.Items[i], w);

        static void Hover(Window w, Point p)
        {
            w.MouseMove(p);
            Pump.Until(() => true);
        }

        [AvaloniaFact]
        public void TabClose_OnlyOneTab_NoCloseButton()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            var strip = StripOf(w, "LeftPanel");
            Assert.Single(strip.Items);
            Hover(w, TabCenter(strip, 0, w));
            Assert.False(HasClose(strip, 0));
            w.Close();
        }

        [AvaloniaFact]
        public void TabClose_Click_ClosesThatTab_NotTheActiveOne()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            var strip = StripOf(w, "LeftPanel");
            Press(w, Key.T, PhysicalKey.T, RawInputModifiers.Control);
            Press(w, Key.T, PhysicalKey.T, RawInputModifiers.Control);
            Pump.Until(() => rt.Ws.Left.Tabs.Count == 3 && strip.Items.Count == 3);
            var third = rt.Ws.Left.Tabs[2];
            var first = rt.Ws.Left.Tabs[0];
            rt.Ws.Left.ActiveIndex = 0;
            w.SyncPanels();
            Pump.Until(() => strip.Items[0].Classes.Contains("active"));

            Hover(w, TabCenter(strip, 2, w));
            Button x = CloseOf(strip, 2);
            Pump.Until(() => x.IsVisible && x.Bounds.Width > 0);
            Assert.Equal(14, x.Bounds.Width);
            Assert.Equal(14, x.Bounds.Height);
            Click(w, CenterIn(x, w));

            Pump.Until(() => rt.Ws.Left.Tabs.Count == 2 && strip.Items.Count == 2);
            Assert.DoesNotContain(third, rt.Ws.Left.Tabs);
            Assert.Same(first, rt.Ws.Left.Active);
            Assert.Equal(0, rt.Ws.Left.ActiveIndex);
            w.Close();
        }

        [AvaloniaFact]
        public void TabClose_DoubleClick_ClosesAtMostOnePerClick_NeverLast()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            var strip = StripOf(w, "LeftPanel");
            Press(w, Key.T, PhysicalKey.T, RawInputModifiers.Control);
            Pump.Until(() => rt.Ws.Left.Tabs.Count == 2 && strip.Items.Count == 2);

            Hover(w, TabCenter(strip, 0, w));
            Button x = CloseOf(strip, 0);
            Pump.Until(() => x.IsVisible && x.Bounds.Width > 0);
            Point at = CenterIn(x, w);
            w.MouseDown(at, MouseButton.Left);
            w.MouseUp(at, MouseButton.Left);
            w.MouseDown(at, MouseButton.Left, RawInputModifiers.LeftMouseButton);
            w.MouseUp(at, MouseButton.Left);
            Pump.Until(() => true);

            Assert.Single(rt.Ws.Left.Tabs);
            Assert.Single(strip.Items);
            Assert.False(HasClose(strip, 0));
            w.Close();
        }

        [AvaloniaFact]
        public void TabClose_DoubleClickInMiddleOfThree_ClosesOnlyOne()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            var strip = StripOf(w, "LeftPanel");
            Press(w, Key.T, PhysicalKey.T, RawInputModifiers.Control);
            Press(w, Key.T, PhysicalKey.T, RawInputModifiers.Control);
            Pump.Until(() => rt.Ws.Left.Tabs.Count == 3 && strip.Items.Count == 3);

            Hover(w, TabCenter(strip, 1, w));
            Button x = CloseOf(strip, 1);
            Pump.Until(() => x.IsVisible && x.Bounds.Width > 0);
            Point at = CenterIn(x, w);
            w.MouseDown(at, MouseButton.Left);
            w.MouseUp(at, MouseButton.Left);
            w.MouseDown(at, MouseButton.Left, RawInputModifiers.LeftMouseButton);
            w.MouseUp(at, MouseButton.Left);
            Pump.Until(() => true);

            Assert.Equal(2, rt.Ws.Left.Tabs.Count);
            w.Close();
        }

        [AvaloniaFact]
        public void TabMiddleClick_LastTab_StaysOpen()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            var strip = StripOf(w, "LeftPanel");
            Click(w, TabCenter(strip, 0, w), MouseButton.Middle);
            Pump.Until(() => true);
            Assert.Single(rt.Ws.Left.Tabs);
            Assert.Single(strip.Items);
            w.Close();
        }
    }
}
