using System.Linq;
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
    /// <summary>Filterzeile über der Liste (B5): erscheint beim Tippen, × und Esc heben auf, jeder Tab hat seine eigene; die Statuszeile zeigt den Filter nicht mehr.</summary>
    public class FilterLineUiTests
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

        static FilePanel PanelOf(Window w) => w.FindControl<FilePanel>("LeftPanel")!;

        static Border BarOf(Window w) => PanelOf(w).FindControl<Border>("FilterBar")!;

        static string LabelOf(Window w) => PanelOf(w).FindControl<TextBlock>("FilterLabel")!.Text ?? "";

        [AvaloniaFact]
        public void FilterLine_AppearsWhileTyping_DisappearsOnEsc()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "alpha.txt", "beta.txt", "gamma.txt");
            var (w, rt) = Open(env, a, a);
            Assert.False(BarOf(w).IsVisible);

            w.KeyTextInput("a");
            Pump.Until(() => BarOf(w).IsVisible);
            Assert.Equal(FilterLine.Text(rt.Ws.Left.Active.View, FileColumns.Culture), LabelOf(w));
            Assert.StartsWith("a · 3 von 3 ", LabelOf(w));   // alpha, beta, gamma enthalten alle ein "a"

            w.KeyTextInput("l");
            Pump.Until(() => LabelOf(w).StartsWith("al · 1 von 3 "));

            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => !BarOf(w).IsVisible);
            Assert.Equal("", rt.Ws.Left.Active.View.Filter);
            w.Close();
        }

        [AvaloniaFact]
        public void FilterLine_CloseButton_ClearsFilter_FocusStaysInList()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "alpha.txt", "beta.txt");
            var (w, rt) = Open(env, a, a);
            var panel = PanelOf(w);
            panel.FocusList();
            w.KeyTextInput("al");
            Pump.Until(() => BarOf(w).IsVisible);
            Assert.Equal(1, rt.Ws.Left.Active.View.ShownCount);

            var close = panel.FindControl<Button>("FilterClose")!;
            Assert.False(close.Focusable);
            Point at = close.TranslatePoint(new Point(close.Bounds.Width / 2, close.Bounds.Height / 2), w)!.Value;
            w.MouseDown(at, MouseButton.Left);
            w.MouseUp(at, MouseButton.Left);
            Pump.Until(() => !BarOf(w).IsVisible);

            Assert.False(rt.Ws.Left.Active.View.IsFiltered);
            Assert.Equal(2, rt.Ws.Left.Active.View.ShownCount);
            Assert.True(panel.ListHasFocus);
            w.Close();
        }

        [AvaloniaFact]
        public void FilterLine_PerTab()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "alpha.txt", "beta.txt");
            var (w, rt) = Open(env, a, a);
            w.KeyTextInput("al");
            Pump.Until(() => BarOf(w).IsVisible);

            Press(w, Key.T, PhysicalKey.T, RawInputModifiers.Control);   // neuer Tab 2, ungefiltert
            Pump.Until(() => rt.Ws.Left.Tabs.Count == 2 && !BarOf(w).IsVisible);
            Assert.Equal(1, rt.Ws.Left.ActiveIndex);

            rt.Ws.Left.ActiveIndex = 0;                                 // zurück zu Tab 1
            PanelOf(w).Show(rt.Ws.Left, true);
            Assert.True(BarOf(w).IsVisible);
            w.Close();
        }

        [AvaloniaFact]
        public void StatusLine_NoLongerShowsFilterText()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "alpha.txt", "beta.txt");
            var (w, rt) = Open(env, a, a);
            w.KeyTextInput("al");
            Pump.Until(() => BarOf(w).IsVisible);
            var status = PanelOf(w).FindControl<PanelStatus>("Status")!;
            Assert.Null(status.FindControl<TextBlock>("FilterText"));
            Assert.DoesNotContain("Filter", status.GetVisualDescendantsText());
            w.Close();
        }
    }

    static class StatusText
    {
        /// <summary>Alle Texte der TextBlöcke unter dem Steuerelement, zusammengefügt.</summary>
        public static string GetVisualDescendantsText(this Control c)
            => string.Join("|", Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(c).OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text));
    }
}
