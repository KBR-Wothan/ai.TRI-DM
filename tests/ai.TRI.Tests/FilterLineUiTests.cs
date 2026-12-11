using System.Linq;
using Aitri.Controls;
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

        static TextBlock FilterOf(Window w) => PanelOf(w).FindControl<TextBlock>("FilterLabel")!;

        static TextBlock CountOf(Window w) => PanelOf(w).FindControl<TextBlock>("FilterCount")!;

        /// <summary>Die ganze Zeile als ein Text: „Filter · x von y sichtbar“ (links der Filter, rechts die Zahlen).</summary>
        static string LabelOf(Window w) => FilterOf(w).Text is { } f ? f + " · " + CountOf(w).Text : "";

        /// <summary>
        /// Langer Filter im schmalen Panel: gekürzt wird nur der Filtertext (mit „…“), „x von y sichtbar“ steht rechts ganz und ungekürzt
        /// vor dem ×.
        /// </summary>
        [AvaloniaFact]
        public void FilterLine_LongFilter_TrimsFilterNotCounts()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "alpha.txt", "beta.txt", "gamma.txt");
            var (w, rt) = Open(env, a, a);
            w.Width = 640;
            Pump.Until(() => System.Math.Abs(w.Bounds.Width - 640) < 0.5);
            string longFilter = new string('q', 80);
            w.KeyTextInput(longFilter);
            Pump.Until(() => BarOf(w).IsVisible && rt.Ws.Left.Active.View.Filter == longFilter);
            Pump.Until(() => CountOf(w).Bounds.Width > 0 && FilterOf(w).Bounds.Width > 0);

            Assert.Equal(longFilter, FilterOf(w).Text);
            Assert.Equal("0 von 3 sichtbar", CountOf(w).Text);
            // die Zahlen: ganz gemessen, nicht gekürzt, im Balken links vom ×
            TextBlock count = CountOf(w);
            Assert.True(count.Bounds.Width + 0.5 >= count.DesiredSize.Width - count.Margin.Left - count.Margin.Right);
            Assert.False(count.TextLayout.TextLines.Any(l => l.HasCollapsed));
            var close = PanelOf(w).FindControl<Button>("FilterClose")!;
            Assert.True(count.Bounds.Right <= close.Bounds.Left + 0.5, $"Zahlen {count.Bounds} überdecken × {close.Bounds}");
            Assert.True(close.Bounds.Right <= BarOf(w).Bounds.Width + 0.5);
            // der Filter wird gekürzt
            Assert.True(FilterOf(w).TextLayout.TextLines.Any(l => l.HasCollapsed), "der lange Filter wird mit … gekürzt");
            Assert.True(FilterOf(w).Bounds.Right <= count.Bounds.Left + 0.5);
            w.Close();
        }

        /// <summary>Andere Schriftgröße oder kompakte Zeilen bei sichtbarer Filterzeile: sie ist gleich so hoch wie eine Zeile der Liste.</summary>
        [AvaloniaFact]
        public void FilterLine_Height_FollowsSettingsWhileVisible()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "alpha.txt", "beta.txt");
            var (w, rt) = Open(env, a, a);
            w.KeyTextInput("al");
            Pump.Until(() => BarOf(w).IsVisible);
            var list = PanelOf(w).FindControl<FileListControl>("List")!;
            Assert.Equal(list.RowHeight, BarOf(w).Height);

            PanelOf(w).ApplySettings(new AppSettings { FontSize = 24 });
            Assert.True(list.RowHeight > 30);
            Assert.Equal(list.RowHeight, BarOf(w).Height);

            PanelOf(w).ApplySettings(new AppSettings { Compact = true, FontSize = 9 });
            Assert.Equal(FileListControl.CompactRowHeight, list.RowHeight);
            Assert.Equal(list.RowHeight, BarOf(w).Height);
            Assert.True(BarOf(w).IsVisible);
            w.Close();
        }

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
            // vorher liegt der Fokus nachweislich woanders (Befehlszeile): erst der Klick auf × bringt ihn in die Liste
            w.FocusCommandLine(null);
            Pump.Until(() => w.FindControl<CommandLine>("CmdLine")!.InputBox.IsFocused);
            Assert.False(panel.ListHasFocus);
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

            // echter Tabwechsel über die Tab-Leiste (Klick auf den Titel; rechts im Tab liegt das ×)
            var strip = PanelOf(w).FindControl<TabStrip>("TabBar")!;
            Pump.Until(() => strip.Items.Count == 2);
            ClickTab(w, strip, 0);
            Pump.Until(() => rt.Ws.Left.ActiveIndex == 0 && BarOf(w).IsVisible);
            Assert.Equal("al", FilterOf(w).Text);
            ClickTab(w, strip, 1);
            Pump.Until(() => rt.Ws.Left.ActiveIndex == 1 && !BarOf(w).IsVisible);
            w.Close();
        }

        static void ClickTab(Window w, TabStrip strip, int i)
        {
            TextBlock title = strip.Items[i].GetVisualDescendants().OfType<TextBlock>().First();
            Point at = title.TranslatePoint(new Point(title.Bounds.Width / 2, title.Bounds.Height / 2), w)!.Value;
            w.MouseDown(at, MouseButton.Left);
            w.MouseUp(at, MouseButton.Left);
            Pump.Until(() => true);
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
