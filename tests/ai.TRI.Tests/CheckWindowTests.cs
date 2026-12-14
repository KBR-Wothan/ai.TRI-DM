using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using Aitri.Controls;
using Aitri.Dialogs;
using Aitri.Resilienz;
using Aitri.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// „Resilienz › Prüfen“, Befundliste: Mehrfachauswahl (Strg/Umschalt+Klick, Strg+A, Umschalt+Pfeil), „Namen kürzen“ nur bei sichtbaren
    /// überlangen Namen, Rechtsklickmenü (auch Umschalt+F10/Kontextmenü-Taste) und „Endgültig löschen“ der gewählten Befunde. Geprüft wird ein
    /// echter Ordner unter Temp (drei desktop.ini als Datenmüll, ein überlanger Name).
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class CheckWindowTests : IDisposable
    {
        public CheckWindowTests() => L.Init("de");
        public void Dispose() => L.Init(L.Detect());

        static readonly string LongName = string.Concat(Enumerable.Repeat("Sehr langer Dateiname ", 6)) + "Ende.txt";   // über 120 Zeichen ohne Endung

        // ---- Hilfen ----

        /// <summary>Ordner „pruef“ mit drei Unterordnern (je eine desktop.ini) und einer Datei mit überlangem Namen.</summary>
        static string Sample(TestEnv env)
        {
            string root = env.Folder("pruef", "kurz.txt", LongName);
            foreach (string sub in new[] { "eins", "zwei", "drei" })
                File.WriteAllText(Path.Combine(env.Folder(Path.Combine("pruef", sub)), "desktop.ini"), "[x]");
            return root;
        }

        static (MainWindow, CheckWindow) Open(TestEnv env, string folder)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            env.Session(env.Data, env.Data);
            var rt = env.Start(new FakePlatform());
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            _ = w.Host.OpenCheckAsync(new[] { folder });
            CheckWindow? cw = null;
            Pump.Until(() => (cw = w.Host.CheckWindow) != null && cw.Result != null && !cw.Busy, 20000);
            Pump.Until(() => cw!.FindingList.ContainerFromIndex(0) != null);
            return (w, cw!);
        }

        static void Category(CheckWindow cw, string startsWith)
        {
            int i = cw.CategoryBox.Items.Cast<string>().ToList().FindIndex(s => s.StartsWith(startsWith, StringComparison.Ordinal));
            Assert.True(i >= 0, startsWith);
            cw.CategoryBox.SelectedIndex = i;
            Pump.Until(() => cw.FindingList.ContainerFromIndex(0) != null);
        }

        static Point RowPoint(CheckWindow cw, int row)
        {
            cw.FindingList.ScrollIntoView(row);
            Pump.Until(() => cw.FindingList.ContainerFromIndex(row) is { IsArrangeValid: true, Bounds.Height: > 0 });
            Control c = cw.FindingList.ContainerFromIndex(row)!;
            return c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), cw)!.Value;
        }

        static void Click(CheckWindow cw, int row, RawInputModifiers mods = RawInputModifiers.None, MouseButton button = MouseButton.Left)
        {
            Point p = RowPoint(cw, row);
            cw.MouseDown(p, button, mods);
            cw.MouseUp(p, button, mods);
            Pump.Until(() => true);
        }

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
        {
            w.KeyPress(key, mods, physical, null);
            w.KeyRelease(key, mods, physical, null);
            Pump.Until(() => true);
        }

        static int[] Selected(CheckWindow cw) => cw.FindingList.Selection.SelectedIndexes.OrderBy(i => i).ToArray();

        static string[] Ids(ContextMenu m) => CommandMenu.CommandItems(m).Select(i => CommandMenu.IdOf(i)!).ToArray();

        static MenuItem Item(ContextMenu m, string id) => CommandMenu.CommandItems(m).Single(i => CommandMenu.IdOf(i) == id);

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

        static DeleteDialog WaitForDelete(CheckWindow cw)
        {
            DeleteDialog? d = null;
            Pump.Until(() => (d = cw.OwnedWindows.OfType<OverlayWindow>().Select(o => o.Overlay).OfType<DeleteDialog>().FirstOrDefault()) != null);
            Pump.Until(() => d!.AcceptsInput);
            return d!;
        }

        static void ClickButton(Button b)
        {
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump.Until(() => true);
        }

        // ---- „Namen kürzen“ nur bei sichtbaren überlangen Namen ----

        [AvaloniaFact]
        public void ShortNames_OnlyWhenLongNameVisible()
        {
            using var env = new TestEnv();
            var (w, cw) = Open(env, Sample(env));

            Assert.True(cw.NamesButton.IsEnabled);                      // „Alle Kategorien“: der überlange Name ist zu sehen
            Category(cw, "Datenmüll");
            Assert.Equal(3, cw.Shown.Count);
            Assert.All(cw.Shown, r => Assert.Equal("desktop.ini", r.Name));
            Assert.False(cw.NamesButton.IsEnabled);                     // nur desktop.ini: nichts zu kürzen
            Assert.False(cw.RepairButton.IsEnabled);
            Assert.False(cw.PathsButton.IsEnabled);
            Assert.True(cw.CleanButton.IsEnabled);
            Assert.NotNull(ToolTip.GetTip(cw.NamesButton));             // der Grund steht im Hinweis
            Assert.True(ToolTip.GetShowOnDisabled(cw.NamesButton));

            // „Alle Kategorien“, aber nur desktop.ini-Zeilen gewählt: die Auswahl entscheidet
            Category(cw, "Alle Kategorien");
            Assert.True(cw.NamesButton.IsEnabled);
            int[] junk = cw.Shown.Select((r, i) => (r, i)).Where(x => x.r.Cat == C.Junk).Select(x => x.i).ToArray();
            Click(cw, junk[0]);
            Click(cw, junk[1], RawInputModifiers.Control);
            Assert.Equal(2, Selected(cw).Length);
            Assert.False(cw.NamesButton.IsEnabled);
            int longRow = cw.Shown.ToList().FindIndex(r => r.Problem == P.LongName);
            Click(cw, longRow, RawInputModifiers.Control);
            Assert.True(cw.NamesButton.IsEnabled);
            cw.Close();
            w.Close();
        }

        // ---- Mehrfachauswahl ----

        [AvaloniaFact]
        public void MultiSelect_CtrlShift_CopyPathCopiesAllSelected()
        {
            using var env = new TestEnv();
            var (w, cw) = Open(env, Sample(env));
            Category(cw, "Datenmüll");

            Click(cw, 0);
            Click(cw, 2, RawInputModifiers.Shift);                      // Umschalt+Klick: Bereich
            Assert.Equal(new[] { 0, 1, 2 }, Selected(cw));
            Click(cw, 1, RawInputModifiers.Control);                    // Strg+Klick: eine Zeile abwählen
            Assert.Equal(new[] { 0, 2 }, Selected(cw));

            // Pfad kopieren (Strg+Umschalt+C wie im Hauptfenster): alle gewählten, je Zeile ein Pfad
            Press(cw, Key.C, PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
            Pump.Until(() => ClipboardText(cw) is { } t && t.Contains('\n', StringComparison.Ordinal));
            Assert.Equal(new[] { cw.Shown[0].FullPath, cw.Shown[2].FullPath }, ClipboardText(cw)!.Split(Environment.NewLine));

            // Strg+A wählt alle, Umschalt+Pfeil erweitert
            cw.FindingList.Focus();
            Press(cw, Key.A, PhysicalKey.A, RawInputModifiers.Control);
            Assert.Equal(new[] { 0, 1, 2 }, Selected(cw));
            Click(cw, 0);
            Assert.Equal(new[] { 0 }, Selected(cw));
            Press(cw, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Shift);
            Assert.Equal(new[] { 0, 1 }, Selected(cw));
            cw.Close();
            w.Close();
        }

        /// <summary>„Bereinigen“ mit zwei gewählten Zeilen: die Rückfrage nennt zwei, Nein verschiebt nichts.</summary>
        [AvaloniaFact]
        public void Clean_TwoSelected_ConfirmationNamesTwo()
        {
            using var env = new TestEnv();
            var (w, cw) = Open(env, Sample(env));
            Category(cw, "Datenmüll");
            Click(cw, 0);
            Click(cw, 1, RawInputModifiers.Control);

            ClickButton(cw.CleanButton);
            ConfirmDialog? d = null;
            Pump.Until(() => (d = cw.OwnedWindows.OfType<ConfirmDialog>().FirstOrDefault()) != null);
            Assert.StartsWith("2 Elemente", d!.Message);
            d.Close(false);
            Pump.Until(() => !cw.OwnedWindows.Any());
            Assert.All(cw.Shown, r => Assert.True(File.Exists(r.FullPath)));
            cw.Close();
            w.Close();
        }

        // ---- Rechtsklickmenü ----

        [AvaloniaFact]
        public void RightClick_OpensMenu_EntriesAndStates()
        {
            using var env = new TestEnv();
            var (w, cw) = Open(env, Sample(env));
            Category(cw, "Datenmüll");
            Click(cw, 0);
            Click(cw, 2, RawInputModifiers.Control);

            // Rechtsklick auf eine gewählte Zeile: die Auswahl bleibt, das Menü wirkt auf beide
            Click(cw, 2, button: MouseButton.Right);
            Pump.Until(() => cw.OpenMenu != null);
            ContextMenu m = cw.OpenMenu!;
            Assert.Equal(new[] { 0, 2 }, Selected(cw));
            Assert.Equal("2 markierte Elemente", CommandMenu.TitleOf(m));
            Assert.Equal(new[] { "check.show", "check.copyPath", "check.clean", "check.deletePermanent", "check.repair", "check.shortNames", "check.shortPaths" }, Ids(m));
            Assert.Equal(new[] { "In Dateien zeigen", "Pfad kopieren", "Bereinigen …", "Endgültig löschen …", "Namen reparieren …", "Namen kürzen …", "Pfade kürzen …" },
                CommandMenu.CommandItems(m).Select(i => CommandMenu.HeaderOf(i).Name));
            Assert.Equal("Umschalt+F8", CommandMenu.HeaderOf(Item(m, "check.deletePermanent")).Key);
            Assert.True(Item(m, "check.show").IsEnabled);
            Assert.True(Item(m, "check.copyPath").IsEnabled);
            Assert.True(Item(m, "check.clean").IsEnabled);
            Assert.True(Item(m, "check.deletePermanent").IsEnabled);
            Assert.False(Item(m, "check.repair").IsEnabled);
            Assert.False(Item(m, "check.shortNames").IsEnabled);
            Assert.NotNull(ToolTip.GetTip(Item(m, "check.shortNames")));
            Assert.False(Item(m, "check.shortPaths").IsEnabled);
            CommandMenu.Click(m, "check.copyPath");
            Pump.Until(() => ClipboardText(cw) is { } t && t.Contains('\n', StringComparison.Ordinal));
            Assert.Equal(new[] { cw.Shown[0].FullPath, cw.Shown[2].FullPath }, ClipboardText(cw)!.Split(Environment.NewLine));
            m.Close();
            Pump.Until(() => cw.OpenMenu == null);

            // Rechtsklick auf eine nicht gewählte Zeile: nur sie
            Click(cw, 1, button: MouseButton.Right);
            Pump.Until(() => cw.OpenMenu != null);
            Assert.Equal(new[] { 1 }, Selected(cw));
            Assert.Equal("desktop.ini", CommandMenu.TitleOf(cw.OpenMenu!));
            cw.OpenMenu!.Close();

            // überlanger Name: „Namen kürzen“ verfügbar
            Category(cw, "Alle Kategorien");
            int longRow = cw.Shown.ToList().FindIndex(r => r.Problem == P.LongName);
            Click(cw, longRow, button: MouseButton.Right);
            Pump.Until(() => cw.OpenMenu != null);
            Assert.True(Item(cw.OpenMenu!, "check.shortNames").IsEnabled);
            Assert.False(Item(cw.OpenMenu!, "check.clean").IsEnabled);
            cw.OpenMenu!.Close();
            cw.Close();
            w.Close();
        }

        [AvaloniaFact]
        public void ShiftF10_And_AppsKey_OpenMenuForCursorRow()
        {
            using var env = new TestEnv();
            var (w, cw) = Open(env, Sample(env));
            Category(cw, "Datenmüll");
            Click(cw, 1);

            Press(cw, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
            Pump.Until(() => cw.OpenMenu != null);
            Assert.Equal("desktop.ini", CommandMenu.TitleOf(cw.OpenMenu!));
            Assert.Equal(PlacementMode.BottomEdgeAlignedLeft, cw.OpenMenu!.Placement);
            cw.OpenMenu!.Close();
            Pump.Until(() => cw.OpenMenu == null);

            Press(cw, Key.Apps, PhysicalKey.ContextMenu);
            Pump.Until(() => cw.OpenMenu != null);
            Assert.Equal(new[] { 1 }, Selected(cw));
            cw.OpenMenu!.Close();
            cw.Close();
            w.Close();
        }

        // ---- Endgültig löschen ----

        [AvaloniaFact]
        public void DeletePermanent_Selected_ConfirmNo_Then_Yes()
        {
            using var env = new TestEnv();
            var (w, cw) = Open(env, Sample(env));
            Category(cw, "Datenmüll");
            string[] all = cw.Shown.Select(r => r.FullPath).ToArray();
            Click(cw, 0);
            Click(cw, 2, RawInputModifiers.Control);
            Assert.True(cw.DeleteButton.IsEnabled);

            // Umschalt+Entf (Taste des Hauptfensters): Rückfrage mit Anzahl, „nicht rückgängig“; Abbrechen löscht nichts
            Press(cw, Key.Delete, PhysicalKey.Delete, RawInputModifiers.Shift);
            DeleteDialog d = WaitForDelete(cw);
            Assert.StartsWith("2 markierte Elemente", d.AffectedText);
            Assert.Contains("nicht rückgängig", d.MessageText, StringComparison.Ordinal);
            Assert.True(d.CancelButton.IsDefault);
            ClickButton(d.CancelButton);
            Pump.Until(() => !cw.OwnedWindows.Any());
            Pump.Until(() => true);
            Assert.All(all, p => Assert.True(File.Exists(p), p));

            // Knopf „Endgültig löschen …“, Ja: nur die beiden gewählten sind weg, die Liste ist neu geprüft
            Assert.Equal(new[] { 0, 2 }, Selected(cw));
            ClickButton(cw.DeleteButton);
            d = WaitForDelete(cw);
            ClickButton(d.DeleteButton);
            Pump.Until(() => !File.Exists(all[0]) && !File.Exists(all[2]), 20000);
            Pump.Until(() => !cw.Busy && cw.Result != null && cw.Result.Recs.Count(r => r.Cat == C.Junk) == 1, 20000);
            Assert.True(File.Exists(all[1]));
            Assert.Equal(new[] { all[1] }, cw.Shown.Select(r => r.FullPath));
            Assert.Contains("Endgültig löschen", cw.Status, StringComparison.Ordinal);

            // Umschalt+F8 öffnet die Rückfrage ebenso
            Click(cw, 0);
            Press(cw, Key.F8, PhysicalKey.F8, RawInputModifiers.Shift);
            d = WaitForDelete(cw);
            Assert.StartsWith("1 Element: desktop.ini", d.AffectedText);
            ClickButton(d.CancelButton);
            Pump.Until(() => !cw.OwnedWindows.Any());
            Assert.True(File.Exists(all[1]));
            cw.Close();
            w.Close();
        }
    }
}
