using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using Aitri.Controls;
using Aitri.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Xunit;

namespace Aitri.Tests
{
    public class FilePanelTests
    {
        // ---- Hilfen ----

        static FileEntry FileE(string name, long size = 0) => new() { Name = name, Size = size, ModifiedUtc = new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc) };

        static FileEntry DirE(string name) => new() { Name = name, Kind = EntryKind.Directory };

        static DirectoryView ViewOf(bool hasParent, params FileEntry[] entries)
        {
            var v = new DirectoryView(StringComparer.OrdinalIgnoreCase);
            v.SetEntries(entries, hasParent);
            return v;
        }

        static DirectoryView BigView(int n)
            => ViewOf(true, Enumerable.Range(0, n).Select(i => FileE($"datei{i:D6}.txt", i)).ToArray());

        /// <summary>Die Liste allein in einem Fenster (ohne Hauptfenster und Tastenweiterleitung), einmal gezeichnet.</summary>
        static (Window, FileListControl) ShowList(DirectoryView view, IconCache? icons = null, string? folder = null)
        {
            var list = new FileListControl { View = view, Icons = icons, Folder = folder };
            var w = new Window { Width = 800, Height = 600, Content = list };
            w.Show();
            list.Focus();
            RenderNow(list);
            return (w, list);
        }

        /// <summary>Bis die Liste (wieder) gezeichnet wurde.</summary>
        static void RenderNow(FileListControl list)
        {
            int before = list.RenderCount;
            list.InvalidateVisual();
            Pump.Until(() => list.RenderCount > before);
        }

        static (MainWindow, AppRuntime) Open(TestEnv env, string left, string right, IPlatform? platform = null)
        {
            env.Session(left, right);
            var rt = env.Start(platform);
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Loaded(rt);
            return (w, rt);
        }

        static FilePanel PanelOf(Window w, string name) => w.FindControl<FilePanel>(name)!;

        static FileListControl ListOf(FilePanel p) => p.FindControl<FileListControl>("List")!;

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
        {
            w.KeyPress(key, mods, physical, null);
            w.KeyRelease(key, mods, physical, null);
            Pump.Until(() => true);
        }

        static Point At(Visual v, Point local, Window w) => v.TranslatePoint(local, w)!.Value;

        static void Click(Window w, Point at, MouseButton button = MouseButton.Left, RawInputModifiers mods = RawInputModifiers.None)
        {
            w.MouseDown(at, button, mods);
            w.MouseUp(at, button, mods);
            Pump.Until(() => true);
        }

        static Point CenterOf(Visual v) => new(v.Bounds.Width / 2, v.Bounds.Height / 2);

        static Point RowPoint(FileListControl list, int row, Window w) => At(list, list.RowRect(row)!.Value.Center, w);

        static string[] Names(DirectoryView v) => v.Visible.Where(i => !i.IsParent).Select(i => i.Entry.Name).ToArray();

        static Color ColorOf(IBrush? b) => Assert.IsAssignableFrom<ISolidColorBrush>(b).Color;

        static Color Resource(StyledElement e, string key, ThemeVariant theme)
        {
            Assert.True(e.TryFindResource(key, theme, out object? value), key);
            return value switch
            {
                ISolidColorBrush b => b.Color,
                Color c => c,
                _ => throw new InvalidOperationException(key),
            };
        }

        // ---- Liste: Zeichnen und Bildlauf ----

        [AvaloniaFact]
        public void List_100kItems_RendersOnlyVisibleRows()
        {
            var view = BigView(100_000);
            var (w, list) = ShowList(view);
            int visible = (int)Math.Ceiling(list.Bounds.Height / list.RowHeight);
            Assert.InRange(visible, 5, 100);
            Assert.InRange(list.RowsRendered, 1, visible + 2);

            // mitten in der Liste: wieder nur die sichtbaren Zeilen, der Cursor ist darunter
            view.Cursor = 50_000;
            list.Refresh();
            RenderNow(list);
            Assert.InRange(list.RowsRendered, 1, visible + 2);
            Assert.InRange(50_000, list.TopRow, list.TopRow + list.VisibleRows - 1);
            w.Close();
        }

        [AvaloniaFact]
        public void List_ScrollToEnd_Under50ms()
        {
            var view = BigView(100_000);
            var (w, list) = ShowList(view);
            // erste Aufrufe (JIT) nicht mitmessen
            Press(w, Key.End, PhysicalKey.End);
            RenderNow(list);
            Press(w, Key.Home, PhysicalKey.Home);
            RenderNow(list);
            Assert.Equal(0, list.TopRow);
            GC.Collect();   // Aufräumen nach dem Anlegen der 100.000 Einträge nicht mitmessen
            GC.WaitForPendingFinalizers();

            int before = list.RenderCount;
            var sw = Stopwatch.StartNew();
            w.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
            Pump.Until(() => list.RenderCount > before);
            sw.Stop();

            Assert.Equal(view.Visible.Count - 1, view.Cursor);
            Assert.Equal(view.Visible.Count - list.VisibleRows, list.TopRow);
            Assert.True(sw.ElapsedMilliseconds < 50, $"Ende bis gezeichnet: {sw.ElapsedMilliseconds} ms");
            w.Close();
        }

        [AvaloniaFact]
        public void Cursor_DownKey_MovesAndScrolls()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", Enumerable.Range(0, 200).Select(i => $"f{i:D3}.txt").ToArray());
            var (w, rt) = Open(env, a, a);
            var list = ListOf(PanelOf(w, "LeftPanel"));
            var view = rt.Ws.Left.Active.View;
            Pump.Until(() => list.IsFocused);
            int rows = list.VisibleRows;
            Assert.InRange(rows, 5, 150);
            Assert.Equal(0, list.TopRow);

            // durch das echte Fenster (mit Tastenweiterleitung): Pfeiltasten erreichen die Liste
            for (int i = 0; i < rows + 5; i++) w.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Pump.Until(() => true);

            Assert.Equal(rows + 5, view.Cursor);
            Assert.True(list.TopRow > 0);
            Assert.InRange(view.Cursor, list.TopRow, list.TopRow + rows - 1);

            Press(w, Key.Up, PhysicalKey.ArrowUp);
            Assert.Equal(rows + 4, view.Cursor);
            Press(w, Key.Home, PhysicalKey.Home);
            Assert.Equal(0, view.Cursor);
            Assert.Equal(0, list.TopRow);
            Press(w, Key.PageDown, PhysicalKey.PageDown);
            Assert.Equal(rows - 1, view.Cursor);
            w.Close();
        }

        [AvaloniaFact]
        public void ShiftDown_MarksWhileMoving()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "a1.txt", "a2.txt", "a3.txt", "a4.txt", "a5.txt");
            var (w, rt) = Open(env, a, a);
            var view = rt.Ws.Left.Active.View;
            Press(w, Key.Down, PhysicalKey.ArrowDown);   // von ".." auf a1
            Assert.Equal("a1.txt", view.Current!.Entry.Name);

            for (int i = 0; i < 3; i++) w.KeyPress(Key.Down, RawInputModifiers.Shift, PhysicalKey.ArrowDown, null);
            Pump.Until(() => true);

            Assert.Equal(new[] { "a1.txt", "a2.txt", "a3.txt" }, view.Visible.Where(x => x.Marked).Select(x => x.Entry.Name));
            Assert.Equal("a4.txt", view.Current!.Entry.Name);
            // die Statuszeile zählt mit
            var summary = PanelOf(w, "LeftPanel").FindControl<PanelStatus>("Status")!.FindControl<TextBlock>("SummaryText")!;
            Pump.Until(() => summary.Text == L.F("{0} von {1} markiert, {2}", 3, 5, Format.Size(0, FileColumns.Culture)));

            // ohne Umschalt: nur bewegen
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(3, view.Visible.Count(x => x.Marked));
            w.Close();
        }

        // ---- Spaltenkopf ----

        [AvaloniaFact]
        public void HeaderClick_SortsBySize()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            File.WriteAllBytes(Path.Combine(a, "gross.bin"), new byte[3000]);
            File.WriteAllBytes(Path.Combine(a, "klein.bin"), new byte[1000]);
            File.WriteAllBytes(Path.Combine(a, "mittel.bin"), new byte[2000]);
            var (w, rt) = Open(env, a, a);
            var panel = PanelOf(w, "LeftPanel");
            var header = panel.FindControl<ColumnHeader>("Header")!;
            var view = rt.Ws.Left.Active.View;
            Assert.Equal(new[] { "gross.bin", "klein.bin", "mittel.bin" }, Names(view));

            Point at = At(header, header.ColumnRect(FileColumns.Size)!.Value.Center, w);
            Click(w, at);
            Assert.Equal(SortKey.Size, view.Sort);
            Assert.False(view.Descending);
            Assert.Equal(new[] { "klein.bin", "mittel.bin", "gross.bin" }, Names(view));
            Assert.Equal((SortKey.Size, false), (header.Sort, header.Descending));   // Sortierpfeil

            Click(w, at);
            Assert.True(view.Descending);
            Assert.Equal(new[] { "gross.bin", "mittel.bin", "klein.bin" }, Names(view));
            Assert.Equal((SortKey.Size, true), (header.Sort, header.Descending));
            w.Close();
        }

        [AvaloniaFact]
        public void Header_DragColumnEdge_ChangesWidth_SavedForBothPanels()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            var header = PanelOf(w, "LeftPanel").FindControl<ColumnHeader>("Header")!;
            var right = PanelOf(w, "RightPanel").FindControl<ColumnHeader>("Header")!;
            Rect size = header.ColumnRect(FileColumns.Size)!.Value;
            double before = size.Width;

            // linke Kante der Größenspalte 30 nach links ziehen: die Spalte wird 30 breiter
            Point from = At(header, new Point(size.X, size.Center.Y), w);
            w.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            w.MouseMove(from + new Vector(-30, 0), RawInputModifiers.LeftMouseButton);
            w.MouseUp(from + new Vector(-30, 0), MouseButton.Left, RawInputModifiers.None);
            Pump.Until(() => true);

            Assert.Equal(before + 30, header.ColumnRect(FileColumns.Size)!.Value.Width, 1);
            Assert.Equal(before + 30, right.ColumnRect(FileColumns.Size)!.Value.Width, 1);
            Assert.Equal(before + 30, rt.Session.ColumnWidths[FileColumns.Size], 1);
            Assert.Equal(SortKey.Name, rt.Ws.Left.Active.View.Sort);   // Ziehen ist kein Klick
            w.Close();
            Pump.Until(() => !w.IsVisible);
            Assert.Equal(before + 30, env.Store.Load<SessionState>(SettingsStore.SessionFile).ColumnWidths[FileColumns.Size], 1);
        }

        // ---- Panel ----

        [AvaloniaFact]
        public void ActivePanel_HasAccentBorder()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt"), b = env.Folder("b", "zwei.txt");
            var (w, rt) = Open(env, a, b);
            FilePanel left = PanelOf(w, "LeftPanel"), right = PanelOf(w, "RightPanel");
            Color accent = Resource(w, "AitriActivePanelBrush", w.ActualThemeVariant);
            Color Frame(FilePanel p) => ColorOf(p.FindControl<Border>("Frame")!.BorderBrush);

            Assert.Equal(accent, Frame(left));
            Assert.NotEqual(accent, Frame(right));
            Assert.True(ListOf(left).IsActivePanel);
            Assert.False(ListOf(right).IsActivePanel);

            Press(w, Key.Tab, PhysicalKey.Tab);
            Assert.Equal(Side.Right, rt.Ws.ActiveSide);
            Assert.NotEqual(accent, Frame(left));
            Assert.Equal(accent, Frame(right));
            Assert.False(ListOf(left).IsActivePanel);
            Assert.True(ListOf(right).IsActivePanel);
            Assert.True(ListOf(right).IsFocused);
            w.Close();
        }

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void SlowLoad_ShowsNotice_CancelKeepsOldContent()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            string netz = Path.Combine(env.Data, "netz"), hung = Path.Combine(netz, "freigabe");
            var gate = new ManualResetEventSlim(false);
            try
            {
                var (w, rt) = Open(env, a, a, new HangingPlatform(netz, gate));   // Überwachen und Lesen hängen
                var status = PanelOf(w, "LeftPanel").FindControl<PanelStatus>("Status")!;
                var notice = status.FindControl<Control>("SlowNotice")!;
                var tab = rt.Ws.Left.Active;
                Assert.False(notice.IsVisible);

                // der Ordner antwortet nicht: nach der Wartezeit erscheint der Hinweis mit beiden Knöpfen
                _ = tab.NavigateAsync(hung);
                Pump.Until(() => tab.State == LoadState.Slow && notice.IsEffectivelyVisible);
                Assert.Contains(L.T("Antwortet nicht"), status.FindControl<TextBlock>("SlowText")!.Text);
                Assert.True(status.FindControl<Button>("WaitButton")!.IsEffectivelyVisible);
                var cancel = status.FindControl<Button>("CancelButton")!;
                Assert.True(cancel.IsEffectivelyVisible);

                // Abbrechen: der Tab bleibt beim alten Inhalt
                cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump.Until(() => tab.State == LoadState.Idle && !notice.IsVisible);
                Assert.Equal(a, tab.Path);
                Assert.Equal(new[] { "eins.txt" }, Names(tab.View));

                // "weiter warten" blendet den Hinweis aus, das Laden läuft weiter; Esc in der Liste bricht ab
                _ = tab.NavigateAsync(hung);
                Pump.Until(() => tab.State == LoadState.Slow && notice.IsEffectivelyVisible);
                status.FindControl<Button>("WaitButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump.Until(() => !notice.IsVisible);
                Assert.Equal(LoadState.Slow, tab.State);
                Press(w, Key.Escape, PhysicalKey.Escape);
                Pump.Until(() => tab.State == LoadState.Idle);
                Assert.Equal(a, tab.Path);
                w.Close();
            }
            finally { gate.Set(); }
        }

        /// <summary>
        /// Das NAS antwortet nach den ersten Einträgen nicht mehr, der Nutzer bricht ab: die Liste ist unvollständig. Die Statuszeile sagt
        /// das („Unvollständig – Strg+R lädt neu“), F5 fragt vorher (Standard: Abbrechen), vollständiges Neu-Laden nimmt den Hinweis weg.
        /// </summary>
        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void PartialList_AfterCancel_StatusHint_F5Asks_RefreshClears()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            string netz = Path.Combine(env.Data, "netz");
            string nas = env.Folder(Path.Combine("netz", "nas"), "d1.txt", "d2.txt", "d3.txt");
            var gate = new ManualResetEventSlim(false);
            try
            {
                var (w, rt) = Open(env, a, a, new HangingPlatform(netz, gate, stallAfter: 2));
                var status = PanelOf(w, "LeftPanel").FindControl<PanelStatus>("Status")!;
                var hint = status.FindControl<Control>("PartialNotice")!;
                var tab = rt.Ws.Left.Active;
                Assert.False(hint.IsVisible);

                _ = tab.NavigateAsync(nas);
                Pump.Until(() => tab.Path == nas && Names(tab.View).Length == 2);   // erster Block angezeigt, dann stockt das Lesen
                Assert.False(hint.IsVisible);                                       // solange gelesen wird: „Wird gelesen …“
                tab.CancelLoad();
                Pump.Until(() => tab.State == LoadState.Idle && hint.IsEffectivelyVisible);
                Assert.Equal(L.F("Unvollständig – {0} lädt neu", KeyDisplay.First(rt.Services.Keys, "nav.refresh")!),
                    status.FindControl<TextBlock>("PartialText")!.Text);

                // F5: erst die Rückfrage, Standard ist Abbrechen – dann kein Kopierdialog, kein Auftrag
                Pump.Until(() => ListOf(PanelOf(w, "LeftPanel")).IsFocused && tab.View.TrySelect("d1.txt"));
                Press(w, Key.F5, PhysicalKey.F5);
                Aitri.Dialogs.ConfirmDialog? d = null;
                Pump.Until(() => (d = w.OwnedWindows.OfType<Aitri.Dialogs.ConfirmDialog>().FirstOrDefault(x => x.IsVisible)) != null);
                Assert.Equal(L.T("Die Liste ist unvollständig – nicht alle Einträge dieses Ordners wurden gelesen. Trotzdem nur mit den angezeigten Einträgen fortfahren?"),
                    d!.Message);
                var no = d.FindControl<Button>("NoButton")!;
                Assert.True(no.IsDefault);
                no.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump.Until(() => !d.IsVisible);
                Pump.Until(() => true);
                Assert.Null(w.FindControl<Aitri.Dialogs.OverlayHost>("Overlays")!.Current);
                Assert.Empty(rt.Services.Queue!.Jobs);

                // Netz wieder da: Neu laden liest alles, der Hinweis verschwindet
                gate.Set();
                _ = tab.RefreshAsync();
                Pump.Until(() => tab.State == LoadState.Idle && !tab.Partial && !hint.IsVisible);
                Assert.Equal(new[] { "d1.txt", "d2.txt", "d3.txt" }, Names(tab.View));
                w.Close();
            }
            finally { gate.Set(); }
        }

        /// <summary>Die Statuszeile zeigt den freien Platz; ein Filter erscheint nicht dort, sondern in der Filterzeile über der Liste.</summary>
        [AvaloniaFact]
        public void Status_ShowsFreeSpace_FilterGoesToFilterLine()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "alpha.txt", "beta.txt");
            var (w, rt) = Open(env, a, a);
            var status = PanelOf(w, "LeftPanel").FindControl<PanelStatus>("Status")!;
            var free = status.FindControl<TextBlock>("FreeText")!;
            var filter = PanelOf(w, "LeftPanel").FindControl<TextBlock>("FilterLabel")!;

            string Expected() => L.F("{0} frei", Format.Size(rt.Platform.Fs.FreeSpace(a), FileColumns.Culture));
            string before = Expected();
            Pump.Until(() => !string.IsNullOrEmpty(free.Text));
            Assert.Contains(free.Text, new[] { before, Expected() });   // dazwischen kann sich der freie Platz ändern
            Assert.False(PanelOf(w, "LeftPanel").FindControl<Border>("FilterBar")!.IsVisible);

            w.KeyTextInput("b");
            Pump.Until(() => filter.Text != null);
            Assert.Equal("b", filter.Text);
            Assert.Equal(L.F("{0} von {1} sichtbar", 1, 2), PanelOf(w, "LeftPanel").FindControl<TextBlock>("FilterCount")!.Text);
            w.Close();
        }

        // ---- Pfadleiste ----

        [AvaloniaFact]
        public void PathBar_CtrlL_EditAndEnter_Navigates()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt"), b = env.Folder("b", "zwei.txt");
            var (w, rt) = Open(env, a, a);
            var panel = PanelOf(w, "LeftPanel");
            var bar = panel.FindControl<PathBar>("PathLine")!;
            var edit = bar.FindControl<TextBox>("Edit")!;
            var segments = bar.FindControl<Control>("Segments")!;
            var list = ListOf(panel);
            Assert.False(edit.IsVisible);
            Assert.True(segments.IsVisible);

            Press(w, Key.L, PhysicalKey.L, RawInputModifiers.Control);
            Pump.Until(() => edit.IsFocused);
            Assert.True(edit.IsVisible);
            Assert.False(segments.IsVisible);
            Assert.Equal(a, edit.Text);
            // ohne Tippen keine Vorschläge (auch nicht nach der Wartezeit)
            var waited = Stopwatch.StartNew();
            while (waited.ElapsedMilliseconds < 400) Pump.Until(() => true);
            Assert.Empty(bar.Completions);

            // Tasten gehen ins Textfeld, nicht an die Liste
            edit.Text = b;
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => rt.Ws.Left.Active.Path == b && rt.Ws.Left.Active.State == LoadState.Idle);
            Assert.False(edit.IsVisible);
            Assert.True(segments.IsVisible);
            Pump.Until(() => list.IsFocused);
            Assert.Equal(new[] { "zwei.txt" }, Names(rt.Ws.Left.Active.View));

            // Esc stellt die Segmente wieder her, ohne zu wechseln
            Press(w, Key.L, PhysicalKey.L, RawInputModifiers.Control);
            Pump.Until(() => edit.IsFocused);
            edit.Text = a;
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => list.IsFocused);
            Assert.False(edit.IsVisible);
            Assert.Equal(b, rt.Ws.Left.Active.Path);
            w.Close();
        }

        [AvaloniaFact]
        public void PathBar_ClickIntoOtherPanel_EndsEdit_FocusStaysThere()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt"), b = env.Folder("b", "zwei.txt");
            var (w, rt) = Open(env, a, b);
            var bar = PanelOf(w, "LeftPanel").FindControl<PathBar>("PathLine")!;
            var edit = bar.FindControl<TextBox>("Edit")!;
            var right = ListOf(PanelOf(w, "RightPanel"));

            // einmal ohne, einmal mit offenen Vorschlägen
            foreach (bool withCompletions in new[] { false, true })
            {
                Press(w, Key.L, PhysicalKey.L, RawInputModifiers.Control);
                Pump.Until(() => edit.IsFocused);
                if (withCompletions)
                {
                    edit.Text = Path.Combine(env.Data, "b");
                    Pump.Until(() => bar.Completions.Count == 1);
                }
                Click(w, RowPoint(right, withCompletions ? 0 : 1, w));
                Pump.Until(() => !edit.IsVisible);
                Pump.Until(() => true);

                Assert.True(right.IsFocused);
                Assert.Empty(bar.Completions);
                Assert.Equal(Side.Right, rt.Ws.ActiveSide);
                Assert.Equal(withCompletions ? ".." : "zwei.txt", rt.Ws.Right.Active.View.Current!.Entry.Name);
                Assert.Equal(a, rt.Ws.Left.Active.Path);
                Press(w, Key.Tab, PhysicalKey.Tab);   // zurück nach links
                Assert.Equal(Side.Left, rt.Ws.ActiveSide);
            }
            w.Close();
        }

        [AvaloniaFact]
        public void PathBar_Typing_ShowsCompletion_DownEnterNavigates()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            string apfel = env.Folder(Path.Combine("a", "Apfel")), anker = env.Folder(Path.Combine("a", "Anker"));
            env.Folder(Path.Combine("a", "Birne"));
            var (w, rt) = Open(env, a, a);
            var bar = PanelOf(w, "LeftPanel").FindControl<PathBar>("PathLine")!;
            var edit = bar.FindControl<TextBox>("Edit")!;

            Press(w, Key.L, PhysicalKey.L, RawInputModifiers.Control);
            Pump.Until(() => edit.IsFocused);
            edit.Text = Path.Combine(a, "a");
            Pump.Until(() => bar.Completions.SequenceEqual(new[] { "Anker", "Apfel" }));

            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Press(w, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(1, bar.CompletionIndex);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => rt.Ws.Left.Active.Path == apfel && rt.Ws.Left.Active.State == LoadState.Idle);
            Assert.False(edit.IsVisible);

            // Tab übernimmt den Vorschlag ins Feld (mit Trennzeichen zum Weitertippen)
            Press(w, Key.L, PhysicalKey.L, RawInputModifiers.Control);
            Pump.Until(() => edit.IsFocused);
            edit.Text = Path.Combine(a, "An");
            Pump.Until(() => bar.Completions.SequenceEqual(new[] { "Anker" }));
            Press(w, Key.Tab, PhysicalKey.Tab);
            Assert.Equal(anker + Path.DirectorySeparatorChar, edit.Text);
            Assert.True(edit.IsFocused);
            // Esc schließt zuerst offene Vorschläge, dann die Eingabe (ein überzähliges Esc geht an die Liste und tut dort nichts)
            Press(w, Key.Escape, PhysicalKey.Escape);
            Press(w, Key.Escape, PhysicalKey.Escape);
            Assert.False(edit.IsVisible);
            Assert.Equal(apfel, rt.Ws.Left.Active.Path);
            w.Close();
        }

        [AvaloniaFact]
        public void PathBar_SegmentDropdown_ListsSiblings_ClickNavigates()
        {
            using var env = new TestEnv();
            string a = env.Folder(Path.Combine("p", "a"), "eins.txt");
            string b = env.Folder(Path.Combine("p", "b"));
            env.Folder(Path.Combine("p", "c"));
            var (w, rt) = Open(env, a, a);
            var bar = PanelOf(w, "LeftPanel").FindControl<PathBar>("PathLine")!;

            // das Untermenü des letzten Segments ("a") zeigt seine Geschwister a, b, c (gelesen im Hintergrund)
            Assert.Equal(FsPath.Segments(a).Length, bar.SegmentButtons.Count);
            bar.DropButtons[^1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => bar.SiblingItems.Select(i => i.Header as string).SequenceEqual(new[] { "a", "b", "c" }));
            Assert.Equal(FontWeight.Bold, bar.SiblingItems[0].FontWeight);   // der Ordner selbst ist hervorgehoben
            bar.SiblingItems[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump.Until(() => rt.Ws.Left.Active.Path == b && rt.Ws.Left.Active.State == LoadState.Idle);

            // Klick auf ein Segment wechselt dorthin
            string p = FsPath.Parent(b)!;
            Pump.Until(() => bar.SegmentButtons.Count == FsPath.Segments(b).Length && (string?)bar.SegmentButtons[^1].Tag == b);
            bar.SegmentButtons[^2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => rt.Ws.Left.Active.Path == p && rt.Ws.Left.Active.State == LoadState.Idle);
            w.Close();
        }

        // ---- Tabs ----

        [AvaloniaFact]
        public void Tabs_CtrlT_NewTabSamePath()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, rt) = Open(env, a, a);
            var panel = PanelOf(w, "LeftPanel");
            var strip = panel.FindControl<TabStrip>("TabBar")!;
            Assert.Single(strip.Items);

            Press(w, Key.T, PhysicalKey.T, RawInputModifiers.Control);
            Pump.Until(() => rt.Ws.Left.Tabs.Count == 2 && strip.Items.Count == 2);
            Assert.All(rt.Ws.Left.Tabs, t => Assert.Equal(a, t.Path));
            Assert.Equal(1, rt.Ws.Left.ActiveIndex);
            Assert.Contains("active", strip.Items[1].Classes);
            Assert.DoesNotContain("active", strip.Items[0].Classes);
            Assert.Equal("a", strip.TitleOf(0));
            Assert.Equal(a, ToolTip.GetTip(strip.Items[0]));

            // Klick wechselt, mittlere Taste schließt
            var title0 = (Control)((StackPanel)strip.Items[0].Child!).Children[0];   // der Titel; rechts daneben liegt das ×
            Click(w, At(title0, CenterOf(title0), w));
            Pump.Until(() => rt.Ws.Left.ActiveIndex == 0 && strip.Items[0].Classes.Contains("active"));
            Click(w, At(strip.Items[1], CenterOf(strip.Items[1]), w), MouseButton.Middle);
            Pump.Until(() => rt.Ws.Left.Tabs.Count == 1 && strip.Items.Count == 1);

            // "+" legt ebenfalls einen Tab an
            strip.FindControl<Button>("NewTabButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => rt.Ws.Left.Tabs.Count == 2 && strip.Items.Count == 2);
            Assert.True(ListOf(panel).IsFocused);
            w.Close();
        }

        [AvaloniaFact]
        public void DriveRoot_TabAndPathBarTip_ShowDriveLabel()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            string root = Path.GetPathRoot(a)!;
            DriveLabels.Reset();
            var platform = new FakePlatform { DriveList = [new DriveEntry(root, "System", DriveKind.Fixed, 5_000_000_000, 10_000_000_000)] };
            var (w, rt) = Open(env, root, a, platform);
            var left = PanelOf(w, "LeftPanel");
            var strip = left.FindControl<TabStrip>("TabBar")!;
            var bar = left.FindControl<PathBar>("PathLine")!;
            Pump.Until(() => rt.Ws.Left.Active.Path == root && strip.Items.Count == 1 && bar.SegmentButtons.Count == 1);

            // Wurzel: Karteireiter und erstes Segment der Pfadleiste nennen die Bezeichnung, im Hintergrund geholt
            Pump.Until(() => Equals(ToolTip.GetTip(strip.Items[0]), root + "  System") && Equals(ToolTip.GetTip(bar.SegmentButtons[0]), root + "  System"));
            Assert.False(platform.DrivesOnUiThread);

            // ein Ordner unter der Wurzel: der Karteireiter zeigt weiter nur den Pfad
            var rightStrip = PanelOf(w, "RightPanel").FindControl<TabStrip>("TabBar")!;
            Assert.Equal(a, ToolTip.GetTip(rightStrip.Items[0]));
            w.Close();
        }

        // ---- Maus ----

        [AvaloniaFact]
        public void Mouse_CtrlShiftClick_Mark_RightClickKeepsMarks_DoubleClickOpens()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "a1.txt", "a2.txt", "a3.txt", "a4.txt");
            string sub = env.Folder(Path.Combine("a", "sub"));
            var (w, rt) = Open(env, a, a);
            var list = ListOf(PanelOf(w, "LeftPanel"));
            var view = rt.Ws.Left.Active.View;
            Assert.Equal(new[] { "sub", "a1.txt", "a2.txt", "a3.txt", "a4.txt" }, Names(view));

            Click(w, RowPoint(list, 2, w));                                      // a1: nur Cursor
            Assert.Equal("a1.txt", view.Current!.Entry.Name);
            Assert.DoesNotContain(view.Visible, x => x.Marked);
            Click(w, RowPoint(list, 3, w), mods: RawInputModifiers.Control);       // a2 markiert
            Click(w, RowPoint(list, 5, w), mods: RawInputModifiers.Shift);         // a2 … a4 markiert
            Assert.Equal(new[] { "a2.txt", "a3.txt", "a4.txt" }, view.Visible.Where(x => x.Marked).Select(x => x.Entry.Name));
            Click(w, RowPoint(list, 2, w), MouseButton.Right);                    // Rechtsklick: Cursor auf a1, Menü, Markierung bleibt (A2)
            Assert.Equal("a1.txt", view.Current!.Entry.Name);
            Assert.Equal(3, view.Visible.Count(x => x.Marked));
            Assert.NotNull(w.OpenMenu);
            w.OpenMenu!.Close();
            Pump.Until(() => w.OpenMenu == null);
            Click(w, RowPoint(list, 2, w), mods: RawInputModifiers.Control);       // a1 dazu
            Assert.Equal(4, view.Visible.Count(x => x.Marked));
            Click(w, RowPoint(list, 3, w), mods: RawInputModifiers.Control);       // a2 wieder weg
            Assert.Equal(3, view.Visible.Count(x => x.Marked));

            // Doppelklick auf den Ordner öffnet ihn
            Point s = RowPoint(list, 1, w);
            Click(w, s);
            Click(w, s);
            Pump.Until(() => rt.Ws.Left.Active.Path == sub);
            w.Close();
        }

        [AvaloniaFact]
        public void MouseWheel_Scrolls_CursorStays()
        {
            var view = BigView(1000);
            var (w, list) = ShowList(view);
            w.MouseWheel(At(list, list.Bounds.Center, w), new Vector(0, -2), RawInputModifiers.None);
            Pump.Until(() => list.TopRow > 0);
            Assert.Equal(0, view.Cursor);
            w.Close();
        }

        // ---- Symbole ----

        [AvaloniaFact]
        public void Icons_LoadedAsync_NeutralFirst()
        {
            var shell = new GatedIconShell();
            Dispatcher ui = Dispatcher.UIThread;   // festgehalten: gepostet wird aus dem Hintergrund (siehe FakePlatform.Ui)
            var icons = new IconCache(shell, a => ui.Post(a));
            var view = ViewOf(false, FileE("a.txt"), FileE("b.txt"), FileE("c.TXT"), DirE("sub"));
            string folder = Path.Combine(Path.GetTempPath(), "aitri-icons");
            var (w, list) = ShowList(view, icons, folder);

            // zuerst neutral, angefordert wird im Hintergrund – je Endung einmal, Ordner einmal
            Assert.Equal(4, list.NeutralIconsRendered);
            Assert.Equal(0, list.BitmapIconsRendered);
            Pump.Until(() => shell.Calls.Count == 2);
            Assert.All(shell.Calls, c => Assert.False(c.OnUiThread));

            shell.Gate.Set();
            Pump.Until(() => list.BitmapIconsRendered == 4);
            Assert.Equal(0, list.NeutralIconsRendered);
            Assert.Equal(2, shell.Calls.Count);
            w.Close();
        }

        // ---- Darstellung ----

        [Fact]
        public void Columns_CellTexts()
        {
            var c = CultureInfo.GetCultureInfo("de-DE");
            var dir = new FileItem(DirE("Ordner.v2"));
            var file = new FileItem(FileE("Bericht.final.pdf", 1300));
            var parent = new FileItem(DirE(".."), isParent: true);

            Assert.Equal(L.T("<Ordner>"), FileColumns.CellText(dir, FileColumns.Size, c, splitExt: true));
            Assert.Equal("Ordner.v2", FileColumns.CellText(dir, FileColumns.Name, c, splitExt: true));
            Assert.Equal("Bericht.final", FileColumns.CellText(file, FileColumns.Name, c, splitExt: true));
            Assert.Equal("Bericht.final.pdf", FileColumns.CellText(file, FileColumns.Name, c, splitExt: false));
            Assert.Equal("pdf", FileColumns.CellText(file, FileColumns.Ext, c, splitExt: true));
            Assert.Equal("1,3 KB", FileColumns.CellText(file, FileColumns.Size, c, splitExt: true));
            Assert.Equal("..", FileColumns.CellText(parent, FileColumns.Name, c, splitExt: true));
            Assert.Equal("", FileColumns.CellText(parent, FileColumns.Size, c, splitExt: true));
            Assert.Equal("", FileColumns.CellText(parent, FileColumns.Modified, c, splitExt: true));

            var cols = new FileColumns(["size", "bogus", "ext", "size"], new Dictionary<string, double>());
            Assert.Equal(new[] { FileColumns.Name, FileColumns.Size, FileColumns.Ext }, cols.Visible);   // Name immer dabei
        }

        [AvaloniaFact]
        public void RowColors_MarkedAndCursor_DistinctInBothThemes()
        {
            var w = new Window();
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Color bg = Resource(w, "AitriPanelBackground", theme), fg = Resource(w, "AitriForeground", theme);
                Color marked = Resource(w, "AitriMarkedForeground", theme), cursor = Resource(w, "AitriCursorBackground", theme);
                Color markedBg = Resource(w, "AitriMarkedBackground", theme), inactive = Resource(w, "AitriInactiveCursorBrush", theme);

                Assert.True(Contrast(fg, cursor) >= 4.5, $"{theme}: Text auf Cursor");
                Assert.True(Contrast(marked, cursor) >= 4.5, $"{theme}: markiert auf Cursor");
                Assert.True(Contrast(marked, markedBg) >= 4.5, $"{theme}: markiert");
                Assert.True(Contrast(fg, markedBg) >= 4.5, $"{theme}: Text auf markiert");
                Assert.True(Contrast(marked, fg) >= 1.5, $"{theme}: markiert vs. normal");
                Assert.True(Contrast(inactive, bg) >= 2.5, $"{theme}: Rahmen im inaktiven Panel");
                Assert.True(Contrast(inactive, markedBg) >= 2.5, $"{theme}: Rahmen auf markiert");
                Assert.NotEqual(cursor, markedBg);
            }
        }

        static double Contrast(Color a, Color b)
        {
            static double Lin(byte v) { double c = v / 255.0; return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
            static double Lum(Color c) => 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
            double la = Lum(a), lb = Lum(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        /// <summary>Shell, deren Symbole erst nach Öffnen von <see cref="Gate"/> kommen; merkt sich, auf welchem Thread gefragt wurde.</summary>
        sealed class GatedIconShell : IShell
        {
            // 1×1 PNG, durchsichtig
            static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=");

            public ManualResetEventSlim Gate { get; } = new(false);
            public ConcurrentQueue<(string Path, bool IsDir, bool OnUiThread)> Calls { get; } = new();
            readonly Dispatcher _ui = Dispatcher.UIThread;   // beim Anlegen festgehalten (siehe FakePlatform.Ui)

            public byte[]? IconPng(string path, bool isDir, int size)
            {
                Calls.Enqueue((path, isDir, _ui.CheckAccess()));
                Gate.Wait(10000);
                return Png;
            }

            public bool CanRecycle(string path) => throw new NotSupportedException();
            public IReadOnlyList<RecycleFailure> Recycle(IReadOnlyList<string> paths) => throw new NotSupportedException();
            public RecycleFailure? RestoreFromRecycleBin(string originalPath, DateTime recycledAfterUtc) => throw new NotSupportedException();
            public bool CanRestoreFromRecycleBin(string originalPath, DateTime recycledAfterUtc) => false;
            public void OpenWithDefault(string path) => throw new NotSupportedException();
            public bool EditWithDefault(string path) => throw new NotSupportedException();
            public void OpenWith(string program, string arguments, string path, string workingDir) => throw new NotSupportedException();
            public void RunInTerminal(string? command, string workingDir) => throw new NotSupportedException();
            public bool IsDangerousType(string path) => throw new NotSupportedException();
            public IReadOnlyList<string> WhoLocks(string path) => throw new NotSupportedException();
            public IDirWatcher Watch(string dir) => throw new NotSupportedException();
            public IDirWatcher WatchTree(string dir) => throw new NotSupportedException();
        }
    }
}
