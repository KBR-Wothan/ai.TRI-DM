using System;
using System.Collections.Generic;
using System.Linq;
using Aitri.Controls;
using Aitri.Dialogs;
using Aitri.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>Markierung in Akzentfarbe mit Häkchen (B6): Vorgabe Akzent, „Rot mit Häkchen“ wählbar, Häkchen-Spalte immer reserviert, Cursorzeile bleibt lesbar.</summary>
    public class MarkStyleTests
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

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None, string? text = null)
        {
            w.KeyPress(key, mods, physical, text);
            w.KeyRelease(key, mods, physical, text);
            Pump.Until(() => true);
        }

        static FileListControl ListOf(Window w, string panel) => w.FindControl<FilePanel>(panel)!.FindControl<FileListControl>("List")!;

        static string Names3(TestEnv env) => env.Folder("a", "eins.txt", "zwei.txt", "drei.txt");

        /// <summary>Zeichnet die Liste neu und wartet darauf.</summary>
        static void Redraw(FileListControl list)
        {
            int n = list.RenderCount;
            list.InvalidateVisual();
            Pump.Until(() => list.RenderCount > n);
        }

        static Color ColorOf(IBrush? b) => Assert.IsAssignableFrom<ISolidColorBrush>(b).Color;

        static ISolidColorBrush BrushResource(StyledElement e, string key, ThemeVariant theme)
        {
            Assert.True(e.TryFindResource(key, theme, out object? value), key);
            return Assert.IsAssignableFrom<ISolidColorBrush>(value);
        }

        static Color Over(Color top, double alpha, Color bottom)
        {
            byte Mix(byte t, byte b) => (byte)Math.Round(t * alpha + b * (1 - alpha));
            return Color.FromRgb(Mix(top.R, bottom.R), Mix(top.G, bottom.G), Mix(top.B, bottom.B));
        }

        static double Contrast(Color a, Color b)
        {
            static double Lin(byte v) { double c = v / 255.0; return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
            static double Lum(Color c) => 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
            double la = Lum(a), lb = Lum(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        /// <summary>Eine Datei (nicht "..") der linken Liste.</summary>
        static FileItem FileAt(AppRuntime rt, int n) => rt.Ws.Left.Active.View.Visible.Where(i => !i.IsParent).ElementAt(n);

        [AvaloniaFact]
        public void MarkStyle_Accent_MarkedRowNotRed()
        {
            using var env = new TestEnv();
            string a = Names3(env);
            var (w, rt) = Open(env, a, a);
            var list = ListOf(w, "LeftPanel");
            Assert.Equal(MarkStyle.Accent, list.MarkStyle);
            FileItem item = FileAt(rt, 1), plain = FileAt(rt, 2);
            item.Marked = true;
            Redraw(list);

            Assert.Equal(1, list.ChecksRendered);
            Color text = ColorOf(list.RowTextBrush(item));
            Assert.NotEqual(ColorOf(list.MarkedForeground), text);                // nicht rot
            Assert.Equal(ColorOf(list.Foreground), text);                          // normale Vordergrundfarbe
            Assert.Equal(ColorOf(list.RowTextBrush(plain)), text);
            Assert.Equal(ColorOf(list.MarkAccentForeground), ColorOf(list.LastCheckBrush));   // Häkchen in der Akzentfarbe
            w.Close();
        }

        [AvaloniaFact]
        public void MarkStyle_Red_KeepsRedText()
        {
            using var env = new TestEnv();
            string a = Names3(env);
            var (w, rt) = Open(env, a, a);
            var list = ListOf(w, "LeftPanel");
            list.MarkStyle = MarkStyle.Red;
            FileItem item = FileAt(rt, 1);
            item.Marked = true;
            Redraw(list);

            Assert.Equal(1, list.ChecksRendered);
            Assert.Equal(ColorOf(list.MarkedForeground), ColorOf(list.RowTextBrush(item)));
            Assert.Equal(ColorOf(list.MarkedForeground), ColorOf(list.LastCheckBrush));       // Häkchen ebenfalls rot
            Assert.Equal(BrushResource(w, "AitriMarkedForeground", w.ActualThemeVariant).Color, ColorOf(list.MarkedForeground));
            w.Close();
        }

        [AvaloniaFact]
        public void Marking_DoesNotShiftNameText()
        {
            using var env = new TestEnv();
            string a = Names3(env);
            var (w, rt) = Open(env, a, a);
            var list = ListOf(w, "LeftPanel");
            foreach (MarkStyle style in new[] { MarkStyle.Accent, MarkStyle.Red })
            {
                list.MarkStyle = style;
                FileItem item = FileAt(rt, 0);
                item.Marked = false;
                list.NameTextX = new Dictionary<FileItem, double>();
                Redraw(list);
                Assert.Equal(0, list.ChecksRendered);
                double before = list.NameTextX[item];

                item.Marked = true;
                Redraw(list);
                Assert.Equal(1, list.ChecksRendered);
                Assert.Equal(before, list.NameTextX[item]);                        // die 14 px sind immer reserviert
                // und liegen im Namensfeld: der Name beginnt hinter Rand, Häkchenspalte, Symbol
                Assert.Equal(6 + 14 + 16 + 4, before);
                item.Marked = false;
            }
            w.Close();
        }

        [AvaloniaFact]
        public void MarkedCursorRow_CheckStillVisible_LightAndDark()
        {
            using var env = new TestEnv();
            string a = Names3(env);
            var (w, rt) = Open(env, a, a);
            var list = ListOf(w, "LeftPanel");
            var view = rt.Ws.Left.Active.View;
            FileItem item = FileAt(rt, 1);
            view.Cursor = view.Visible.ToList().IndexOf(item);
            item.Marked = true;
            try
            {
                foreach (ThemeMode mode in new[] { ThemeMode.Light, ThemeMode.Dark })
                {
                    App.ApplyTheme(mode);
                    ThemeVariant theme = mode == ThemeMode.Light ? ThemeVariant.Light : ThemeVariant.Dark;
                    Pump.Until(() => w.ActualThemeVariant == theme);
                    Redraw(list);
                    Pump.Until(() => list.ChecksRendered == 1);

                    // das Häkchen wird nach Cursor und Zeilengrund gezeichnet (Zeichenreihenfolge in Render); gegen die Cursorzeile mit Markierung und gegen den Panelgrund mindestens 3:1 (WCAG Nicht-Text-Kontrast)
                    ISolidColorBrush check = BrushResource(w, "AitriMarkAccentForeground", theme);
                    ISolidColorBrush tint = BrushResource(w, "AitriMarkAccentBackground", theme);
                    Color cursorBg = BrushResource(w, "AitriCursorBackground", theme).Color;
                    Assert.Equal(check.Color, ColorOf(list.LastCheckBrush));
                    Assert.NotEqual(default, tint.Color);
                    Assert.Equal(mode == ThemeMode.Light ? 0.12 : 0.20, tint.Opacity, 3);
                    Color underCheck = Over(tint.Color, tint.Opacity, cursorBg);   // Cursorgrund, darüber der Zeilengrund
                    Assert.NotEqual(cursorBg, underCheck);                         // Markierung ist auf der Cursorzeile zu sehen
                    Assert.True(Contrast(check.Color, underCheck) >= 3.0, $"{mode}: Häkchen auf Cursor+Markierung {Contrast(check.Color, underCheck):0.00}");
                    Assert.True(Contrast(check.Color, BrushResource(w, "AitriPanelBackground", theme).Color) >= 3.0, $"{mode}: Häkchen auf Panelgrund");
                    // Rot: Häkchen = AitriMarkedForeground; Cursor liegt dort über dem Zeilengrund
                    Color red = BrushResource(w, "AitriMarkedForeground", theme).Color;
                    Assert.True(Contrast(red, cursorBg) >= 3.0, $"{mode}: rotes Häkchen auf Cursor");
                    Assert.True(Contrast(red, BrushResource(w, "AitriPanelBackground", theme).Color) >= 3.0, $"{mode}: rotes Häkchen auf Panelgrund");
                    Assert.True(Contrast(red, BrushResource(w, "AitriMarkedBackground", theme).Color) >= 3.0, $"{mode}: rotes Häkchen auf Zeilengrund");
                }
            }
            finally { App.ApplyTheme(ThemeMode.System); }
            w.Close();
        }

        /// <summary>
        /// Rückfall der Häkchenfarbe: reicht die Richtung nach dem Panelgrund nicht (heller Panelgrund, aber ein dunkler zweiter Grund – Schwarz
        /// schafft gegen diesen keine 3:1), wird die andere Richtung genommen; das Ergebnis reicht gegen alle Gründe.
        /// </summary>
        [AvaloniaFact]
        public void MarkContrast_FirstDirectionFails_TakesTheOther()
        {
            Color panel = Color.Parse("#808080"), dark = Color.Parse("#303030"), check = Color.Parse("#606060");
            Assert.True(MarkContrast.Ratio(Colors.Black, dark) < MarkContrast.Minimum);   // abdunkeln kann gegen den dunklen Grund nicht reichen
            Color c = MarkContrast.Readable(check, new[] { panel, dark });
            Assert.True(MarkContrast.Ratio(c, panel) >= MarkContrast.Minimum, $"{c} gegen Panel {MarkContrast.Ratio(c, panel):0.00}");
            Assert.True(MarkContrast.Ratio(c, dark) >= MarkContrast.Minimum, $"{c} gegen dunklen Grund {MarkContrast.Ratio(c, dark):0.00}");
        }

        /// <summary>Alle Zeichenschritte in ihrer Reihenfolge; <c>Nested</c>: innerhalb einer verschobenen Gruppe (Häkchen und Symbole).</summary>
        static IEnumerable<(Drawing Drawing, bool Nested)> Steps(DrawingGroup group, bool nested = false)
        {
            foreach (Drawing d in group.Children)
                if (d is DrawingGroup inner)
                    foreach (var s in Steps(inner, true)) yield return s;
                else yield return (d, nested);
        }

        /// <summary>
        /// Zeichenreihenfolge der markierten Cursorzeile (Akzent, aktives Panel), belegt an den tatsächlich aufgezeichneten Zeichenschritten:
        /// erst der Cursorgrund, dann die durchscheinende Tönung, dann das Häkchen – und danach füllt nichts mehr die Zeile, der Cursorgrund
        /// übermalt das Häkchen also nie.
        /// </summary>
        [AvaloniaFact]
        public void MarkedCursorRow_DrawOrder_CursorThenTintThenCheck()
        {
            using var env = new TestEnv();
            string a = Names3(env);
            var (w, rt) = Open(env, a, a);
            var list = ListOf(w, "LeftPanel");
            Assert.True(list.IsActivePanel);
            var view = rt.Ws.Left.Active.View;
            FileItem item = FileAt(rt, 1);
            int index = view.Visible.ToList().IndexOf(item);
            view.Cursor = index;
            item.Marked = true;
            // Ursache des Wacklers: die Symbole kommen asynchron aus dem Cache; sobald eines geladen ist, zeichnet die Liste ein Bitmap, und der
            // aufzeichnende DrawingContext (DrawingGroup) kann keine Bitmaps (NotImplementedException). Hier zählt nur die Reihenfolge der
            // Flächen: ohne Symbolcache zeichnet die Liste ausschließlich die neutralen Vektorsymbole.
            list.Icons = null;
            Redraw(list);

            var recorded = new DrawingGroup();
            using (DrawingContext ctx = recorded.Open()) list.Render(ctx);
            var steps = Steps(recorded).ToList();

            Color cursorBg = ColorOf(list.CursorBackground), tint = ColorOf(list.MarkAccentBackground), check = ColorOf(list.LastCheckBrush);
            double top = index * list.RowHeight, bottom = top + list.RowHeight;
            // eine Fläche über die Zeilenbreite (Grund), nicht ein Symbol; die Lage steht in den Grenzen der aufgezeichneten Geometrie
            bool FillsRow((Drawing Drawing, bool Nested) s, Func<ISolidColorBrush, bool> brush)
                => s.Drawing is GeometryDrawing { Brush: ISolidColorBrush b, Geometry: { } g } && brush(b)
                    && g.Bounds.Top < bottom && g.Bounds.Bottom > top && g.Bounds.Width > 100;
            int cursorAt = steps.FindIndex(s => FillsRow(s, b => b.Color == cursorBg));
            int tintAt = steps.FindIndex(s => FillsRow(s, b => b.Color == tint && b.Opacity < 1));
            int checkAt = steps.FindIndex(s => s.Nested && s.Drawing is GeometryDrawing { Pen.Brush: ISolidColorBrush p } && p.Color == check);
            Assert.True(cursorAt >= 0 && tintAt > cursorAt && checkAt > tintAt, $"Reihenfolge: Cursor {cursorAt}, Tönung {tintAt}, Häkchen {checkAt}");
            Assert.DoesNotContain(steps.Skip(checkAt + 1), s => FillsRow(s, b => b.Color.A > 0 && b.Opacity > 0));
            w.Close();
        }

        static int MaxChannelDiff(Color a, Color b) => Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));

        /// <summary>
        /// Die Tönung markierter Zeilen gleicht nicht der Cursorfarbe (R12): Tönung über dem Panelgrund und Cursorgrund unterscheiden sich in
        /// mindestens einem Farbkanal um 20 (von 255), ebenso eine unmarkierte Cursorzeile und eine markierte Zeile ohne Cursor – die
        /// Cursorzeile zwischen markierten Zeilen bleibt so erkennbar. Hell und dunkel, für jede der Akzentfarben (die Tönung ist die
        /// Akzentfarbe des Systems mit der Deckkraft aus dem Thema).
        /// </summary>
        [AvaloniaTheory]
        [MemberData(nameof(Accents))]
        public void MarkTint_DiffersClearlyFromCursor_AnyAccent_LightAndDark(string hex)
        {
            Color accent = Color.Parse(hex);
            var w = new Window();
            foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                ISolidColorBrush tintBrush = BrushResource(w, "AitriMarkAccentBackground", theme);
                Assert.True(w.TryFindResource("SystemAccentColor", theme, out object? system));
                Assert.Equal(Assert.IsType<Color>(system), tintBrush.Color);   // die Tönung ist die Akzentfarbe: hier durch jede ersetzbar
                (Color Color, double Opacity) tint = (accent, tintBrush.Opacity);
                Color panel = BrushResource(w, "AitriPanelBackground", theme).Color;
                Color cursor = BrushResource(w, "AitriCursorBackground", theme).Color;
                Color tintOverPanel = Over(tint.Color, tint.Opacity, panel);
                Assert.True(MaxChannelDiff(tintOverPanel, cursor) >= 20, $"{theme}: Tönung {tintOverPanel} gegen Cursor {cursor}");

                // so wie gezeichnet: unmarkierte Cursorzeile = Cursorgrund (deckend) auf dem Panel; markierte Zeile ohne Cursor = Tönung auf dem Panel
                Color unmarkedCursorRow = Over(cursor, cursor.A / 255.0, panel);
                Color markedRow = tintOverPanel;
                Assert.True(MaxChannelDiff(unmarkedCursorRow, markedRow) >= 20, $"{theme}: Cursorzeile {unmarkedCursorRow} gegen markierte Zeile {markedRow}");
                // und die markierte Cursorzeile (Tönung über dem Cursorgrund) hebt sich ebenso von den markierten Nachbarn ab
                Assert.True(MaxChannelDiff(Over(tint.Color, tint.Opacity, cursor), markedRow) >= 20, $"{theme}: markierte Cursorzeile gegen markierte Zeile");
            }
        }

        /// <summary>Akzentfarben für die Kontrastprüfungen: Standard, kräftige Farben, sehr hell (Gelb, Weiß), sehr dunkel (Schwarz), Grau.</summary>
        public static TheoryData<string> Accents => new() { "#0078D4", "#E81123", "#FFB900", "#107C10", "#8764B8", "#00B7C3", "#767676", "#FFFFFF", "#000000" };

        /// <summary>Die Abstufung, die die FluentTheme aus einer Akzentfarbe ableitet (so wie aus der Akzentfarbe von Windows).</summary>
        static Color Shade(Color accent, string key)
        {
            var palette = new Avalonia.Themes.Fluent.ColorPaletteResources { Accent = accent };
            Assert.True(palette.TryGetResource(key, null, out object? value), key);
            return Assert.IsType<Color>(value);
        }

        /// <summary>
        /// Setzt die Akzentfarbe des Programms, wie sie vom System käme: die Grundfarbe und die beiden Abstufungen, aus denen das Thema
        /// Häkchen und Tönung baut (über den Anwendungsressourcen, vor denen der FluentTheme). Null nimmt sie wieder weg.
        /// </summary>
        static void UseAccent(Color? accent)
        {
            var resources = Application.Current!.Resources;
            foreach (string key in new[] { "SystemAccentColor", "SystemAccentColorDark1", "SystemAccentColorLight2" })
            {
                if (accent is { } a) resources[key] = key == "SystemAccentColor" ? a : Shade(a, key);
                else resources.Remove(key);
            }
        }

        /// <summary>
        /// R7 für jede Akzentfarbe: das gezeichnete Häkchen hat gegen den Panelgrund, die markierte Zeile und die markierte Cursorzeile
        /// mindestens 3:1 (WCAG Nicht-Text-Kontrast), im hellen und im dunklen Thema – auch bei sehr hellen, sehr dunklen und grauen Akzenten.
        /// </summary>
        [AvaloniaTheory]
        [MemberData(nameof(Accents))]
        public void Check_Contrast_AnyAccent_LightAndDark(string hex)
        {
            Color accent = Color.Parse(hex);
            using var env = new TestEnv();
            string a = Names3(env);
            var (w, rt) = Open(env, a, a);
            var list = ListOf(w, "LeftPanel");
            var view = rt.Ws.Left.Active.View;
            FileItem item = FileAt(rt, 1);
            view.Cursor = view.Visible.ToList().IndexOf(item);
            item.Marked = true;
            try
            {
                UseAccent(accent);
                foreach (ThemeMode mode in new[] { ThemeMode.Light, ThemeMode.Dark })
                {
                    App.ApplyTheme(mode);
                    ThemeVariant theme = mode == ThemeMode.Light ? ThemeVariant.Light : ThemeVariant.Dark;
                    Pump.Until(() => w.ActualThemeVariant == theme);
                    Pump.Until(() => list.MarkAccentBackground is ISolidColorBrush b && b.Color == accent);   // die Akzentfarbe ist angekommen
                    Redraw(list);
                    Pump.Until(() => list.ChecksRendered == 1);

                    Color check = ColorOf(list.LastCheckBrush);
                    var tint = Assert.IsAssignableFrom<ISolidColorBrush>(list.MarkAccentBackground);
                    Color panel = BrushResource(w, "AitriPanelBackground", theme).Color;
                    Color cursorBg = BrushResource(w, "AitriCursorBackground", theme).Color;
                    Color markedRow = Over(tint.Color, tint.Opacity, panel);
                    Color markedCursorRow = Over(tint.Color, tint.Opacity, cursorBg);
                    Assert.True(Contrast(check, panel) >= 3.0, $"{hex} {mode}: Häkchen {check} auf Panelgrund {Contrast(check, panel):0.00}");
                    Assert.True(Contrast(check, markedRow) >= 3.0, $"{hex} {mode}: Häkchen {check} auf markierter Zeile {Contrast(check, markedRow):0.00}");
                    Assert.True(Contrast(check, markedCursorRow) >= 3.0,
                        $"{hex} {mode}: Häkchen {check} auf markierter Cursorzeile {Contrast(check, markedCursorRow):0.00}");
                }
            }
            finally
            {
                UseAccent(null);
                App.ApplyTheme(ThemeMode.System);
            }
            w.Close();
        }

        /// <summary>Das Umbenennen-Feld (F2) beginnt am gezeichneten Namen (abzüglich seines Innenabstands von 4 px), nicht über dem Symbol – mit und ohne Markierung.</summary>
        [AvaloniaFact]
        public void NameCellRect_AgreesWithDrawnNameText()
        {
            using var env = new TestEnv();
            string a = Names3(env);
            var (w, rt) = Open(env, a, a);
            var list = ListOf(w, "LeftPanel");
            var view = rt.Ws.Left.Active.View;
            FileItem item = FileAt(rt, 1);
            int index = view.Visible.ToList().IndexOf(item);
            list.NameTextX = new Dictionary<FileItem, double>();
            foreach (bool marked in new[] { false, true })
            {
                item.Marked = marked;
                Redraw(list);
                Rect cell = list.NameCellRect(index)!.Value;
                Assert.Equal(list.NameTextX[item] - 4, cell.X);
                Assert.True(cell.X >= 6 + 14 + 16, "das Feld liegt rechts von Häkchen und Symbol");
            }
            w.Close();
        }

        [AvaloniaFact]
        public void Settings_MarkStyle_ChangeAppliesImmediately()
        {
            using var env = new TestEnv();
            string a = Names3(env);
            var (w, rt) = Open(env, a, a);
            Assert.Equal(MarkStyle.Accent, rt.Services.Settings.Mark);
            Press(w, Key.OemComma, PhysicalKey.Comma, RawInputModifiers.Control);   // Strg+, (app.settings)
            w.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);
            SettingsWindow? s = null;
            Pump.Until(() => (s = w.FindControl<OverlayHost>("Overlays")!.Current as SettingsWindow) != null);
            Pump.Until(() => s!.SearchBox.IsFocused);
            Assert.Equal(0, s!.MarkBox.SelectedIndex);
            Assert.Contains("mark", s.VisibleOptions);

            // per Tastatur: Alt+M (Zugriffstaste „_Markierung“), ↓ wählt „Rot mit Häkchen“
            Press(w, Key.M, PhysicalKey.M, RawInputModifiers.Alt, "m");
            Pump.Until(() => s.MarkBox.IsFocused);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Pump.Until(() => rt.Services.Settings.Mark == MarkStyle.Red);
            Pump.Until(() => ListOf(w, "LeftPanel").MarkStyle == MarkStyle.Red && ListOf(w, "RightPanel").MarkStyle == MarkStyle.Red);
            Pump.Until(() => env.Peek<AppSettings>(SettingsStore.SettingsFile).Mark == MarkStyle.Red);   // und ist gleich gespeichert

            // sofort sichtbar: eine markierte Zeile ist jetzt rot
            var list = ListOf(w, "LeftPanel");
            FileItem item = FileAt(rt, 0);
            item.Marked = true;
            Redraw(list);
            Assert.Equal(ColorOf(list.MarkedForeground), ColorOf(list.RowTextBrush(item)));

            s.MarkBox.SelectedIndex = 0;
            Pump.Until(() => rt.Services.Settings.Mark == MarkStyle.Accent && list.MarkStyle == MarkStyle.Accent);
            Redraw(list);
            Assert.NotEqual(ColorOf(list.MarkedForeground), ColorOf(list.RowTextBrush(item)));
            w.Close();
        }
    }
}
