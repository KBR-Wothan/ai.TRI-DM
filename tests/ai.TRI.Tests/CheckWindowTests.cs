using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using Aitri.Controls;
using Aitri.Dialogs;
using Aitri.Resilienz;
using Aitri.Views;
using Avalonia;
using Avalonia.Automation;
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

        static (MainWindow, CheckWindow, AppRuntime) Open(TestEnv env, string folder)
        {
            var (w, cw, rt) = Start(env, folder);
            Pump.Until(() => cw.Result != null && !cw.Busy, 20000);
            Pump.Until(() => cw.FindingList.ContainerFromIndex(0) != null);
            return (w, cw, rt);
        }

        /// <summary>Öffnet das Prüfen-Fenster, ohne auf das Ergebnis zu warten.</summary>
        static (MainWindow, CheckWindow, AppRuntime) Start(TestEnv env, string folder)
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
            Pump.Until(() => (cw = w.Host.CheckWindow) != null, 20000);
            return (w, cw!, rt);
        }

        static void ClickItem(MenuItem item)
        {
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump.Until(() => true);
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
            var (w, cw, _) = Open(env, Sample(env));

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

        // ---- Anti-Freeze ----

        /// <summary>Ob ein gewählter Pfad ein Ordner ist, fragt das Prüfen-Fenster im Hintergrund, nie auf dem UI-Thread (Netzlaufwerk).</summary>
        [AvaloniaFact]
        public void DirectoryProbe_NeverOnUiThread()
        {
            using var env = new TestEnv();
            var seen = new System.Collections.Concurrent.ConcurrentQueue<(string Path, bool OnUi)>();
            Func<string, bool> before = CheckWindow.DirExists;
            CheckWindow.DirExists = p =>
            {
                seen.Enqueue((p, Dispatcher.UIThread.CheckAccess()));
                return Directory.Exists(p);
            };
            try
            {
                string root = Sample(env);
                var (w, cw, _) = Open(env, root);
                Assert.Contains(seen, s => s.Path == root);
                Assert.All(seen, s => Assert.False(s.OnUi, s.Path + " auf dem UI-Thread geprüft"));
                Assert.True(cw.Result!.Sources.Count > 0);
                cw.Close();
                w.Close();
            }
            finally { CheckWindow.DirExists = before; }
        }

        /// <summary>
        /// Eine weitere Prüfung sperrt das Fenster ab ihrem Start, schon während die Auswahl noch antworten muss (hängendes Netzlaufwerk):
        /// „Weitere Prüfungen“, „Bereinigen“ und F5 starten in dieser Zeit nichts Zweites.
        /// </summary>
        [AvaloniaFact]
        public void OtherAsync_DuringProbe_BusyAndSecondActionBlocked()
        {
            using var env = new TestEnv();
            Func<string, bool> before = CheckWindow.DirExists;
            TimeSpan limit = CheckWindow.DirProbeLimit;
            var gate = new System.Threading.Tasks.TaskCompletionSource();
            int calls = 0;
            try
            {
                var (w, cw, _) = Open(env, Sample(env));
                Category(cw, "Datenmüll");
                Assert.True(cw.CleanButton.IsEnabled);
                CheckWindow.DirProbeLimit = TimeSpan.FromMinutes(1);
                CheckWindow.DirExists = p =>
                {
                    System.Threading.Interlocked.Increment(ref calls);
                    gate.Task.Wait();
                    return Directory.Exists(p);
                };

                ClickItem(cw.MoreItems[0]);                             // „Geschützte oder beschädigte Dateien finden“
                Pump.Until(() => System.Threading.Volatile.Read(ref calls) == 1);
                Assert.True(cw.Busy);
                Assert.False(cw.MoreButton.IsEnabled);
                Assert.False(cw.CleanButton.IsEnabled);

                ClickItem(cw.MoreItems[1]);                             // eine zweite weitere Prüfung
                ClickButton(cw.CleanButton);
                Press(cw, Key.F5, PhysicalKey.F5);
                Pump.Until(() => true);
                Assert.Equal(1, System.Threading.Volatile.Read(ref calls));
                Assert.Empty(cw.OwnedWindows.OfType<ConfirmDialog>());

                gate.SetResult();
                Pump.Until(() => !cw.Busy, 20000);
                Assert.Equal(1, System.Threading.Volatile.Read(ref calls));
                Assert.True(cw.MoreButton.IsEnabled);
                cw.Close();
                w.Close();
            }
            finally
            {
                gate.TrySetResult();
                CheckWindow.DirExists = before;
                CheckWindow.DirProbeLimit = limit;
            }
        }

        /// <summary>Öffnen ohne gespeicherte Befundliste fragt die Auswahl nur einmal, ob sie Ordner ist (nicht noch einmal fürs Einlesen).</summary>
        [AvaloniaFact]
        public void Open_NoCache_ProbesOnce()
        {
            using var env = new TestEnv();
            Func<string, bool> before = CheckWindow.DirExists;
            var counts = new System.Collections.Concurrent.ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            CheckWindow.DirExists = p =>
            {
                counts.AddOrUpdate(p, 1, (_, n) => n + 1);
                return Directory.Exists(p);
            };
            try
            {
                string root = Sample(env);
                var (w, cw, _) = Open(env, root);
                Assert.Null(cw.Result!.CachedAt);                        // wirklich eingelesen, nicht aus dem Speicher
                Assert.Equal(new[] { root }, counts.Keys.ToArray());
                Assert.All(counts, c => Assert.Equal(1, c.Value));
                cw.Close();
                w.Close();
            }
            finally { CheckWindow.DirExists = before; }
        }

        /// <summary>Hängt die Abfrage der Auswahl beim Öffnen, ist das Fenster schon beschäftigt (alles gesperrt).</summary>
        [AvaloniaFact]
        public void Open_DuringProbe_Busy()
        {
            using var env = new TestEnv();
            Func<string, bool> before = CheckWindow.DirExists;
            TimeSpan limit = CheckWindow.DirProbeLimit;
            var gate = new System.Threading.Tasks.TaskCompletionSource();
            int calls = 0;
            CheckWindow.DirProbeLimit = TimeSpan.FromMinutes(1);
            CheckWindow.DirExists = p =>
            {
                System.Threading.Interlocked.Increment(ref calls);
                gate.Task.Wait();
                return Directory.Exists(p);
            };
            try
            {
                var (w, cw, _) = Start(env, Sample(env));
                Pump.Until(() => System.Threading.Volatile.Read(ref calls) == 1, 20000);
                Pump.Until(() => true);
                Assert.True(cw.Busy);
                Assert.False(cw.MoreButton.IsEnabled);

                gate.SetResult();
                Pump.Until(() => cw.Result != null && !cw.Busy, 20000);
                Assert.True(cw.MoreButton.IsEnabled);
                cw.Close();
                w.Close();
            }
            finally
            {
                gate.TrySetResult();
                CheckWindow.DirExists = before;
                CheckWindow.DirProbeLimit = limit;
            }
        }

        /// <summary>
        /// Neue Auswahl aus dem Dateimanager, während die alte Auswahl noch nicht antwortet (hängendes Netzlaufwerk): die alte Abfrage wird
        /// verworfen, die neue Auswahl wird danach von selbst geprüft – nicht erst mit F5.
        /// </summary>
        [AvaloniaFact]
        public void SetPaths_DuringHangingProbe_NewSelectionChecked()
        {
            using var env = new TestEnv();
            Func<string, bool> before = CheckWindow.DirExists;
            TimeSpan limit = CheckWindow.DirProbeLimit;
            var gate = new System.Threading.Tasks.TaskCompletionSource();
            string hanging = Sample(env);
            string other = env.Folder("andere", "a.txt", "b.txt");
            int calls = 0;
            CheckWindow.DirProbeLimit = TimeSpan.FromMinutes(1);
            CheckWindow.DirExists = p =>
            {
                if (string.Equals(p, hanging, StringComparison.OrdinalIgnoreCase))
                {
                    System.Threading.Interlocked.Increment(ref calls);
                    gate.Task.Wait();
                }
                return Directory.Exists(p);
            };
            try
            {
                var (w, cw, _) = Start(env, hanging);
                Pump.Until(() => System.Threading.Volatile.Read(ref calls) == 1, 20000);
                Assert.True(cw.Busy);
                // jeden Text der Statuszeile mitschreiben: die neue Auswahl hat abgebrochen, nicht der Benutzer – kein rotes „Abgebrochen.“
                var shown = new System.Collections.Generic.List<string>();
                cw.StatusBlock.PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty) shown.Add(cw.Status); };

                cw.SetPaths(new[] { other });
                Pump.Until(() => cw.Result != null && !cw.Busy, 20000);
                Assert.Contains(cw.Result!.Sources, s => string.Equals(s.Root.TrimEnd('\\'), other.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
                Assert.Equal(1, System.Threading.Volatile.Read(ref calls));   // die alte Auswahl wurde nicht noch einmal abgefragt
                Assert.DoesNotContain(shown, s => s.StartsWith("Abgebrochen", StringComparison.Ordinal));
                cw.Close();
                w.Close();
            }
            finally
            {
                gate.TrySetResult();
                CheckWindow.DirExists = before;
                CheckWindow.DirProbeLimit = limit;
            }
        }

        /// <summary>Esc während die Auswahl nicht antwortet: das Warten endet sofort (nicht erst nach der Zeitgrenze), kein „Lese ein …“ bleibt stehen.</summary>
        [AvaloniaFact]
        public void Cancel_DuringHangingProbe_EndsPromptly()
        {
            using var env = new TestEnv();
            Func<string, bool> before = CheckWindow.DirExists;
            TimeSpan limit = CheckWindow.DirProbeLimit;
            var gate = new System.Threading.Tasks.TaskCompletionSource();
            int calls = 0;
            try
            {
                var (w, cw, _) = Open(env, Sample(env));
                CheckWindow.DirProbeLimit = TimeSpan.FromMinutes(1);
                CheckWindow.DirExists = p =>
                {
                    System.Threading.Interlocked.Increment(ref calls);
                    gate.Task.Wait();
                    return Directory.Exists(p);
                };

                Press(cw, Key.F5, PhysicalKey.F5);
                Pump.Until(() => System.Threading.Volatile.Read(ref calls) == 1);
                Assert.True(cw.Busy);
                Press(cw, Key.Escape, PhysicalKey.Escape);
                Pump.Until(() => !cw.Busy, 5000);                       // weit unter der Zeitgrenze von einer Minute
                Assert.DoesNotContain("Lese ein", cw.Status, StringComparison.Ordinal);
                Assert.StartsWith("Abgebrochen", cw.Status, StringComparison.Ordinal);
                Assert.True(cw.IsVisible);                              // Esc hat abgebrochen, nicht das Fenster geschlossen
                cw.Close();
                w.Close();
            }
            finally
            {
                gate.TrySetResult();
                CheckWindow.DirExists = before;
                CheckWindow.DirProbeLimit = limit;
            }
        }

        // ---- Mehrfachauswahl ----

        [AvaloniaFact]
        public void MultiSelect_CtrlShift_CopyPathCopiesAllSelected()
        {
            using var env = new TestEnv();
            var (w, cw, _) = Open(env, Sample(env));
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
            var (w, cw, _) = Open(env, Sample(env));
            Category(cw, "Datenmüll");
            Click(cw, 0);
            Click(cw, 1, RawInputModifiers.Control);

            ClickButton(cw.CleanButton);
            ConfirmDialog? d = null;
            Pump.Until(() => (d = cw.OwnedWindows.OfType<ConfirmDialog>().FirstOrDefault()) != null);
            Assert.StartsWith("Betrifft 2 markierte Befunde.\nIn den Quarantäne-Ordner verschoben werden: 2 Elemente", d!.Message);
            d.Close(false);
            Pump.Until(() => !cw.OwnedWindows.Any());
            Assert.All(cw.Shown, r => Assert.True(File.Exists(r.FullPath)));
            cw.Close();
            w.Close();
        }

        /// <summary>
        /// Eine Regel für alle Aktionen: die gewählten Befunde, ohne Auswahl alle angezeigten. Nichts ist vorgewählt; die Knöpfe nennen die
        /// Zahl, Hinweis und Rückfragen sagen „markierte“ bzw. „alle angezeigten“.
        /// </summary>
        [AvaloniaFact]
        public void Scope_NothingSelected_AllShown_OneRow_OnlyThatRow()
        {
            using var env = new TestEnv();
            var (w, cw, _) = Open(env, Sample(env));
            Category(cw, "Datenmüll");
            Assert.Empty(Selected(cw));                                  // nicht vorgewählt
            Assert.Equal("_Bereinigen (3) …", cw.CleanButton.Content);
            Assert.Equal("_Endgültig löschen (0) …", cw.DeleteButton.Content);   // nie implizit alle angezeigten
            Assert.Equal("_Namen kürzen (0) …", cw.NamesButton.Content);
            Assert.Equal("Wirkt auf alle 3 angezeigten Befunde.", ToolTip.GetTip(cw.CleanButton));

            ClickButton(cw.CleanButton);
            ConfirmDialog? c = null;
            Pump.Until(() => (c = cw.OwnedWindows.OfType<ConfirmDialog>().FirstOrDefault()) != null);
            Assert.StartsWith("Betrifft alle 3 angezeigten Befunde.\nIn den Quarantäne-Ordner verschoben werden: 3 Elemente", c!.Message);
            c.Close(false);
            Pump.Until(() => !cw.OwnedWindows.Any());

            // eine Zeile angeklickt: nur sie – auch nach Strg+A und zurück auf eine
            Click(cw, 1);
            Assert.Equal("_Bereinigen (1) …", cw.CleanButton.Content);
            Assert.Equal("Wirkt auf 1 markierter Befund.", ToolTip.GetTip(cw.CleanButton));
            cw.FindingList.Focus();
            Press(cw, Key.A, PhysicalKey.A, RawInputModifiers.Control);
            Assert.Equal("_Bereinigen (3) …", cw.CleanButton.Content);
            Click(cw, 0, RawInputModifiers.Control);
            Click(cw, 2, RawInputModifiers.Control);
            Assert.Equal(new[] { 1 }, Selected(cw));
            Assert.Equal("_Bereinigen (1) …", cw.CleanButton.Content);
            ClickButton(cw.CleanButton);
            Pump.Until(() => (c = cw.OwnedWindows.OfType<ConfirmDialog>().FirstOrDefault()) != null);
            Assert.StartsWith("Betrifft 1 markierter Befund.\nIn den Quarantäne-Ordner verschoben werden: 1 Elemente", c!.Message);
            c.Close(false);
            Pump.Until(() => !cw.OwnedWindows.Any());

            ClickButton(cw.DeleteButton);
            DeleteDialog d = WaitForDelete(cw);
            Assert.StartsWith("1 Element: desktop.ini", d.AffectedText);
            ClickButton(d.CancelButton);
            Pump.Until(() => !cw.OwnedWindows.Any());
            Assert.All(cw.Shown, r => Assert.True(File.Exists(r.FullPath)));
            cw.Close();
            w.Close();
        }

        /// <summary>
        /// Endgültig löschen fällt nie auf „alle angezeigten“ zurück: ohne Markierung ist der Knopf aus (mit Grund), Umschalt+Entf zeigt
        /// keine Rückfrage, löscht nichts und nennt den Grund in der Statuszeile.
        /// </summary>
        [AvaloniaFact]
        public void DeletePermanent_NothingSelected_DisabledAndKeyDoesNothing()
        {
            using var env = new TestEnv();
            var (w, cw, rt) = Open(env, Sample(env));
            Category(cw, "Datenmüll");
            string[] all = cw.Shown.Select(r => r.FullPath).ToArray();
            const string Reason = "Erst Befunde markieren – endgültig gelöscht wird nur, was markiert ist.";
            Assert.Empty(Selected(cw));
            Assert.False(cw.DeleteButton.IsEnabled);
            Assert.Equal(Reason, ToolTip.GetTip(cw.DeleteButton));
            Assert.True(ToolTip.GetShowOnDisabled(cw.DeleteButton));
            Assert.True(cw.CleanButton.IsEnabled);                     // Bereinigen (Quarantäne) bleibt bei „alle angezeigten“
            cw.FindingList.ContainerFromIndex(0)!.Focus();               // Tastaturfokus in der Liste, aber nichts markiert
            Pump.Until(() => true);
            Assert.Empty(Selected(cw));
            Pump.Until(() => true);
            Press(cw, Key.Delete, PhysicalKey.Delete, RawInputModifiers.Shift);
            Press(cw, Key.F8, PhysicalKey.F8, RawInputModifiers.Shift);
            Pump.Until(() => cw.Status == Reason);
            Pump.Until(() => true);
            Assert.Empty(cw.OwnedWindows);
            Assert.Empty(rt.Services.Queue!.Jobs);
            Assert.Empty(Selected(cw));
            Assert.All(all, p => Assert.True(File.Exists(p), p));
            cw.Close();
            w.Close();
        }

        /// <summary>Oberste Pfade: Doppelte und Enthaltenes fallen weg, „a b“ neben „a\x“ bleibt; 20 000 Pfade in kurzer Zeit (O(n log n)).</summary>
        [AvaloniaFact]
        public void TopMost_ReducesNested_Fast()
        {
            Assert.Equal(new[] { @"d:\a", @"d:\a b" }, CheckWindow.TopMost(new[] { @"D:\a b", @"D:\a\x", @"D:\A", @"D:\a\x\y.txt", @"D:\a" }).Select(p => p.ToLowerInvariant()).Order(StringComparer.Ordinal));
            Assert.Equal(new[] { @"D:\a b\c", @"D:\ab" }, CheckWindow.TopMost(new[] { @"D:\ab", @"D:\a b\c" }).OrderBy(p => p, StringComparer.Ordinal));

            var many = new System.Collections.Generic.List<string>();
            for (int i = 0; i < 10_000; i++)
            {
                many.Add(@"D:\Archiv\Ordner " + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
                many.Add(@"D:\Archiv\Ordner " + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + @"\desktop.ini");
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var top = CheckWindow.TopMost(many);
            sw.Stop();
            Assert.Equal(10_000, top.Count);
            Assert.DoesNotContain(top, p => p.EndsWith("desktop.ini", StringComparison.Ordinal));
            Assert.True(sw.ElapsedMilliseconds < 2000, sw.ElapsedMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Das Fenster schließt, während der Löschauftrag läuft: der Auftrag läuft in der Warteschlange zu Ende (die Dateien sind weg), das
        /// geschlossene Fenster zeigt nichts mehr an und prüft nicht neu.
        /// </summary>
        [AvaloniaFact]
        public void DeletePermanent_WindowClosedWhileJobRuns_JobFinishes_NoUiUpdates()
        {
            using var env = new TestEnv();
            var (w, cw, rt) = Open(env, Sample(env));
            Category(cw, "Datenmüll");
            string[] all = cw.Shown.Select(r => r.FullPath).ToArray();
            Click(cw, 0);
            Click(cw, 1, RawInputModifiers.Control);
            JobQueue queue = rt.Services.Queue!;
            bool closed = false;
            queue.Changed += _ =>
            {
                if (closed || !Dispatcher.UIThread.CheckAccess()) return;
                closed = true;
                cw.Close();                                             // gleich beim Einreihen, bevor der Auftrag fertig ist
            };
            string before = cw.Status;
            ClickButton(cw.DeleteButton);
            DeleteDialog d = WaitForDelete(cw);
            ClickButton(d.DeleteButton);
            Pump.Until(() => closed);
            Pump.Until(() => queue.Jobs.Count == 1 && queue.Jobs[0].IsFinished, 20000);
            Pump.Until(() => true);
            Assert.False(File.Exists(all[0]));
            Assert.False(File.Exists(all[1]));
            Assert.True(File.Exists(all[2]));
            Assert.Equal(before, cw.Status);                            // keine Zusammenfassung, kein neues Prüfen
            Assert.Null(w.Host.CheckWindow);
            w.Close();
        }

        // ---- Rechtsklickmenü ----

        [AvaloniaFact]
        public void RightClick_OpensMenu_EntriesAndStates()
        {
            using var env = new TestEnv();
            var (w, cw, _) = Open(env, Sample(env));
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
            var (w, cw, _) = Open(env, Sample(env));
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
            var (w, cw, _) = Open(env, Sample(env));
            Category(cw, "Datenmüll");
            string[] all = cw.Shown.Select(r => r.FullPath).ToArray();
            Click(cw, 0);
            Click(cw, 2, RawInputModifiers.Control);
            Assert.True(cw.DeleteButton.IsEnabled);

            // Umschalt+Entf (Taste des Hauptfensters): Rückfrage mit Anzahl, „nicht rückgängig“; Abbrechen löscht nichts
            Press(cw, Key.Delete, PhysicalKey.Delete, RawInputModifiers.Shift);
            DeleteDialog d = WaitForDelete(cw);
            Assert.StartsWith("2 markierte Befunde\n", d.AffectedText);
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

        // ---- Kontrollkästchen ----

        /// <summary>Das Kästchen der Zeile (in der sichtbaren, virtualisierten Zeile).</summary>
        static CheckBox Box(CheckWindow cw, int row)
        {
            RowPoint(cw, row);
            return cw.FindingList.ContainerFromIndex(row)!.GetVisualDescendants().OfType<CheckBox>().First();
        }

        static void ClickControl(CheckWindow cw, Control c, RawInputModifiers mods = RawInputModifiers.None)
        {
            Pump.Until(() => c is { IsArrangeValid: true, Bounds.Height: > 0 });
            Point p = c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), cw)!.Value;
            cw.MouseDown(p, MouseButton.Left, mods);
            cw.MouseUp(p, MouseButton.Left, mods);
            Pump.Until(() => true);
        }

        static void ClickBox(CheckWindow cw, int row) => ClickControl(cw, Box(cw, row));

        /// <summary>Kästchen anklicken markiert die Zeile, nochmals anklicken hebt die Markierung auf; Markieren per Klick/Strg+Klick kreuzt an.</summary>
        [AvaloniaFact]
        public void Checkbox_TogglesMark_AndBack()
        {
            using var env = new TestEnv();
            var (w, cw, _) = Open(env, Sample(env));
            Category(cw, "Datenmüll");
            Assert.All(new[] { 0, 1, 2 }, i => Assert.False(Box(cw, i).IsChecked));

            ClickBox(cw, 1);
            Assert.Equal(new[] { 1 }, Selected(cw));
            Assert.True(Box(cw, 1).IsChecked);
            ClickBox(cw, 1);
            Assert.Empty(Selected(cw));
            Assert.False(Box(cw, 1).IsChecked);

            // umgekehrt: markiert (Klick, Strg+Klick) heißt angekreuzt
            Click(cw, 0);
            Click(cw, 2, RawInputModifiers.Control);
            Assert.True(Box(cw, 0).IsChecked);
            Assert.False(Box(cw, 1).IsChecked);
            Assert.True(Box(cw, 2).IsChecked);
            Click(cw, 2, RawInputModifiers.Control);
            Assert.False(Box(cw, 2).IsChecked);
            cw.Close();
            w.Close();
        }

        /// <summary>Kästchen in der Kopfzeile: alle bzw. keinen; teilweise markiert = unbestimmt; Strg+A kreuzt es an.</summary>
        [AvaloniaFact]
        public void HeaderCheckbox_AllNoneIndeterminate()
        {
            using var env = new TestEnv();
            var (w, cw, _) = Open(env, Sample(env));
            Category(cw, "Datenmüll");
            CheckBox head = cw.HeaderCheck;
            Assert.False(head.IsChecked);

            ClickBox(cw, 0);
            Assert.Null(head.IsChecked);                                 // teilweise
            ClickControl(cw, head);
            Assert.Equal(new[] { 0, 1, 2 }, Selected(cw));               // unbestimmt → alle
            Assert.True(head.IsChecked);
            Assert.All(new[] { 0, 1, 2 }, i => Assert.True(Box(cw, i).IsChecked));
            Assert.Equal("_Bereinigen (3) …", cw.CleanButton.Content);
            ClickControl(cw, head);
            Assert.Empty(Selected(cw));                                  // alle → keinen
            Assert.False(head.IsChecked);
            Assert.Equal("_Endgültig löschen (0) …", cw.DeleteButton.Content);

            Assert.Equal("Alle Befunde markieren", AutomationProperties.GetName(head));
            Click(cw, 0);                                                // Fokus in die Liste, dann Strg+A
            Press(cw, Key.A, PhysicalKey.A, RawInputModifiers.Control);
            Assert.True(head.IsChecked);
            // alle markiert: ein Klick hebt die Markierung auf – das sagt der Name für den Bildschirmleser (und der Hinweis)
            Assert.Equal("Markierung aller Befunde aufheben", AutomationProperties.GetName(head));
            Assert.Equal("Markierung aller angezeigten Befunde aufheben", ToolTip.GetTip(head));
            Click(cw, 1);
            Assert.Null(head.IsChecked);
            Assert.Equal("Alle Befunde markieren", AutomationProperties.GetName(head));
            ClickControl(cw, head);                                      // alle
            ClickControl(cw, head);                                      // keinen
            Assert.Empty(Selected(cw));
            Assert.Equal("Alle Befunde markieren", AutomationProperties.GetName(head));
            Assert.Equal("Alle angezeigten Befunde markieren bzw. keinen", ToolTip.GetTip(head));

            // Kategorie wechseln: nichts markiert, Kopfkästchen leer
            Category(cw, "Alle Kategorien");
            Assert.Empty(Selected(cw));
            Assert.False(head.IsChecked);
            cw.Close();
            w.Close();
        }

        /// <summary>Leertaste kreuzt die Zeile mit dem Tastaturfokus an bzw. ab, ohne die übrigen Markierungen anzutasten.</summary>
        [AvaloniaFact]
        public void Space_TogglesFocusedRow()
        {
            using var env = new TestEnv();
            var (w, cw, _) = Open(env, Sample(env));
            Category(cw, "Datenmüll");
            Click(cw, 0);
            Assert.Equal(new[] { 0 }, Selected(cw));
            Press(cw, Key.Space, PhysicalKey.Space);
            Assert.Empty(Selected(cw));
            Assert.False(Box(cw, 0).IsChecked);
            Press(cw, Key.Space, PhysicalKey.Space);
            Assert.Equal(new[] { 0 }, Selected(cw));

            Click(cw, 2, RawInputModifiers.Control);
            Assert.Equal(new[] { 0, 2 }, Selected(cw));
            Press(cw, Key.Space, PhysicalKey.Space);                    // Fokus auf Zeile 2
            Assert.Equal(new[] { 0 }, Selected(cw));
            Press(cw, Key.Space, PhysicalKey.Space);
            Assert.Equal(new[] { 0, 2 }, Selected(cw));
            Assert.True(Box(cw, 2).IsChecked);
            cw.Close();
            w.Close();
        }

        /// <summary>
        /// Nicht benachbarte Zeilen nur mit der Tastatur markieren: Strg+Pfeil bewegt den Fokus, ohne die Markierung zu ändern, die Leertaste
        /// kreuzt die Zeile mit dem Fokus an. Der Hinweis unten nennt das.
        /// </summary>
        [AvaloniaFact]
        public void CtrlArrowAndSpace_MarkNonAdjacentRows()
        {
            using var env = new TestEnv();
            var (w, cw, _) = Open(env, Sample(env));
            Category(cw, "Datenmüll");
            Assert.Contains(cw.GetVisualDescendants().OfType<TextBlock>(),
                t => (t.Text ?? "").StartsWith("Mehrere Befunde wählen", StringComparison.Ordinal) && t.Text!.Contains("nicht benachbarte auch mit der Tastatur: Strg+Pfeil und Leertaste", StringComparison.Ordinal));   // „auch“: Strg+Klick geht ebenso

            Click(cw, 0);                                                // Fokus in die Liste (markiert Zeile 0)
            Press(cw, Key.Space, PhysicalKey.Space);                    // Zeile 0 ab
            Assert.Empty(Selected(cw));
            Press(cw, Key.Space, PhysicalKey.Space);                    // Zeile 0 an
            Assert.Equal(new[] { 0 }, Selected(cw));
            Press(cw, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Control);
            Press(cw, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Control);
            Assert.Equal(new[] { 0 }, Selected(cw));                    // nur der Fokus ist gewandert
            Press(cw, Key.Space, PhysicalKey.Space);
            Assert.Equal(new[] { 0, 2 }, Selected(cw));                 // 0 und 2, nicht 1
            Assert.False(Box(cw, 1).IsChecked);
            Assert.True(Box(cw, 2).IsChecked);
            cw.Close();
            w.Close();
        }

        /// <summary>Ein Klick aufs Kästchen ändert nur diese Zeile; ein Klick auf die Zeile selbst wählt wie bisher nur sie.</summary>
        [AvaloniaFact]
        public void Checkbox_ClickKeepsOtherMarks()
        {
            using var env = new TestEnv();
            var (w, cw, _) = Open(env, Sample(env));
            Category(cw, "Datenmüll");
            Click(cw, 0);
            Click(cw, 1, RawInputModifiers.Control);
            Assert.Equal(new[] { 0, 1 }, Selected(cw));
            ClickBox(cw, 2);
            Assert.Equal(new[] { 0, 1, 2 }, Selected(cw));
            ClickBox(cw, 0);
            Assert.Equal(new[] { 1, 2 }, Selected(cw));
            Click(cw, 2);
            Assert.Equal(new[] { 2 }, Selected(cw));
            cw.Close();
            w.Close();
        }

        /// <summary>Mit Kästchen markiert: „Bereinigen“ nennt die Zahl auf dem Knopf und in der Rückfrage; das Menü wirkt ebenso.</summary>
        [AvaloniaFact]
        public void Clean_UsesCheckedRows_CountInButtonAndConfirmation()
        {
            using var env = new TestEnv();
            var (w, cw, _) = Open(env, Sample(env));
            Category(cw, "Datenmüll");
            ClickBox(cw, 0);
            ClickBox(cw, 2);
            Assert.Equal("_Bereinigen (2) …", cw.CleanButton.Content);
            Assert.Equal("Wirkt auf 2 markierte Befunde.", ToolTip.GetTip(cw.CleanButton));
            Assert.Equal("_Endgültig löschen (2) …", cw.DeleteButton.Content);

            ClickButton(cw.CleanButton);
            ConfirmDialog? d = null;
            Pump.Until(() => (d = cw.OwnedWindows.OfType<ConfirmDialog>().FirstOrDefault()) != null);
            Assert.StartsWith("Betrifft 2 markierte Befunde.\nIn den Quarantäne-Ordner verschoben werden: 2 Elemente", d!.Message);
            d.Close(false);
            Pump.Until(() => !cw.OwnedWindows.Any());

            Click(cw, 2, button: MouseButton.Right);
            Pump.Until(() => cw.OpenMenu != null);
            Assert.Equal("2 markierte Elemente", CommandMenu.TitleOf(cw.OpenMenu!));
            Assert.Equal(new[] { 0, 2 }, Selected(cw));
            cw.OpenMenu!.Close();
            Assert.All(cw.Shown, r => Assert.True(File.Exists(r.FullPath)));
            cw.Close();
            w.Close();
        }

        /// <summary>Endgültig löschen wirkt nur auf die angekreuzten Befunde.</summary>
        [AvaloniaFact]
        public void DeletePermanent_OnlyChecked()
        {
            using var env = new TestEnv();
            var (w, cw, _) = Open(env, Sample(env));
            Category(cw, "Datenmüll");
            string[] all = cw.Shown.Select(r => r.FullPath).ToArray();
            Assert.False(cw.DeleteButton.IsEnabled);
            ClickBox(cw, 0);
            ClickBox(cw, 2);
            Assert.True(cw.DeleteButton.IsEnabled);
            ClickButton(cw.DeleteButton);
            DeleteDialog d = WaitForDelete(cw);
            Assert.StartsWith("2 markierte Befunde\n", d.AffectedText);
            ClickButton(d.DeleteButton);
            Pump.Until(() => !File.Exists(all[0]) && !File.Exists(all[2]), 20000);
            Pump.Until(() => !cw.Busy && cw.Result != null && cw.Result.Recs.Count(r => r.Cat == C.Junk) == 1, 20000);
            Assert.True(File.Exists(all[1]));
            cw.Close();
            w.Close();
        }

        /// <summary>Namen für Bildschirmleser: Kästchen je Zeile, Kopfkästchen (per Tastatur erreichbar, Leertaste), die Zeile selbst.</summary>
        [AvaloniaFact]
        public void Checkboxes_AccessibleNames()
        {
            using var env = new TestEnv();
            var (w, cw, _) = Open(env, Sample(env));
            Category(cw, "Datenmüll");
            Assert.Equal("Befund markieren: " + cw.Shown[0].FullPath, Avalonia.Automation.AutomationProperties.GetName(Box(cw, 0)));
            Assert.NotEqual(Avalonia.Automation.AutomationProperties.GetName(Box(cw, 0)), Avalonia.Automation.AutomationProperties.GetName(Box(cw, 1)));   // gleiche Namen, verschiedene Ordner
            Assert.False(Box(cw, 0).Focusable);                          // die Zeile behält den Fokus
            Control row = cw.FindingList.ContainerFromIndex(0)!;
            Assert.Contains(cw.Shown[0].FullPath, Avalonia.Automation.AutomationProperties.GetName(row), StringComparison.Ordinal);

            CheckBox head = cw.HeaderCheck;
            Assert.Equal("Alle Befunde markieren", Avalonia.Automation.AutomationProperties.GetName(head));
            Assert.True(head.Focusable);
            Assert.True(head.IsTabStop);
            head.Focus(NavigationMethod.Tab);
            Pump.Until(() => head.IsFocused);
            Press(cw, Key.Space, PhysicalKey.Space);
            Assert.Equal(new[] { 0, 1, 2 }, Selected(cw));
            cw.Close();
            w.Close();
        }

        // ---- KI-Hinweise (Stand 6): Bereinigen nur markiert ----

        const string OnlyMarked = "KI-Hinweise werden nur bereinigt, wenn sie markiert sind.";

        /// <summary>Legt Dateien im Prüfordner an und fügt dem Ergebnis KI-Hinweise darauf hinzu, wie es der Hinweislauf tut; zeigt die Kategorie KI-Hinweis.</summary>
        static void AddHints(CheckWindow cw, string root, params string[] names)
        {
            foreach (string n in names)
            {
                string full = Path.Combine(root, n);
                File.WriteAllText(full, "Inhalt");
                var info = new FileInfo(full);
                cw.Result!.Recs.Add(CleanupHints.ToRec(new CleanupHint(new HintFile(root, n, info.Length, info.LastWriteTimeUtc), HintKind.Copy, "sieht aus wie eine Kopie")));
            }
            cw.ShowResultForTest(cw.Result!);
            Category(cw, "KI-Hinweis");
            Assert.Equal(names.Length, cw.Shown.Count);
        }

        static ConfirmDialog WaitForConfirm(CheckWindow cw)
        {
            ConfirmDialog? d = null;
            Pump.Until(() => (d = cw.OwnedWindows.OfType<ConfirmDialog>().FirstOrDefault()) != null);
            return d!;
        }

        /// <summary>Review Focus 3: ohne Markierung bleiben die Hinweise unberührt und die Rückfrage sagt es; zwei markiert – genau die zwei in die Quarantäne.</summary>
        [AvaloniaFact]
        public void Clean_KiHintsOnlyWhenMarked()
        {
            using var env = new TestEnv();
            string root = Sample(env);
            var (w, cw, _) = Open(env, root);
            AddHints(cw, root, "Brief - Kopie.txt", "Brief (2).txt", "Brief alt.txt");
            string[] hints = cw.Shown.Select(r => r.FullPath).ToArray();

            // nichts markiert, nur Hinweise angezeigt: nichts zu bereinigen, der Grund steht im Hinweis des Knopfs
            Assert.Equal("_Bereinigen (0) …", cw.CleanButton.Content);
            Assert.False(cw.CleanButton.IsEnabled);
            Assert.Contains(OnlyMarked, ToolTip.GetTip(cw.CleanButton) as string, StringComparison.Ordinal);

            // alle Kategorien, nichts markiert: Datenmüll ja, Hinweise nein – die Rückfrage sagt es
            Category(cw, "Alle Kategorien");
            Assert.Equal("_Bereinigen (3) …", cw.CleanButton.Content);
            Assert.Contains(OnlyMarked, ToolTip.GetTip(cw.CleanButton) as string, StringComparison.Ordinal);
            ClickButton(cw.CleanButton);
            ConfirmDialog d = WaitForConfirm(cw);
            Assert.Contains("3 Elemente Datenmüll", d.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("markierte KI-Hinweise", d.Message, StringComparison.Ordinal);
            Assert.Contains(OnlyMarked, d.Message, StringComparison.Ordinal);
            d.Close(false);
            Pump.Until(() => !cw.OwnedWindows.Any());

            // zwei Hinweise markiert: genau die zwei; der dritte angezeigte bleibt, die Rückfrage nennt beides
            Category(cw, "KI-Hinweis");
            ClickBox(cw, 0);
            ClickBox(cw, 2);
            Assert.Equal("_Bereinigen (2) …", cw.CleanButton.Content);
            ClickButton(cw.CleanButton);
            d = WaitForConfirm(cw);
            Assert.StartsWith("Betrifft 2 markierte Befunde.\nIn den Quarantäne-Ordner verschoben werden: 2 markierte KI-Hinweise", d.Message);
            Assert.Contains(OnlyMarked, d.Message, StringComparison.Ordinal);
            d.Close(true);
            Pump.Until(() => !File.Exists(hints[0]) && !File.Exists(hints[2]), 20000);
            Pump.Until(() => !cw.Busy && cw.Result != null, 20000);
            Assert.True(File.Exists(hints[1]));
            string q = ResilienzPaths.Quarantine;
            Assert.Equal(2, Directory.GetFiles(q, "Brief*", SearchOption.AllDirectories).Length);
            Assert.Equal(3, Directory.GetFiles(root, "desktop.ini", SearchOption.AllDirectories).Length);   // Datenmüll unberührt
            cw.Close();
            w.Close();
        }

        /// <summary>Review Focus 5: eine Datei verschwindet zwischen Hinweis und Bereinigen – übersprungen mit Grund, die anderen verschoben, Rückgängig holt sie zurück.</summary>
        [AvaloniaFact]
        public void Clean_KiHintFileChangedMeanwhile_Skipped()
        {
            using var env = new TestEnv();
            string root = Sample(env);
            var (w, cw, rt) = Open(env, root);
            AddHints(cw, root, "Angebot - Kopie.txt", "Angebot (2).txt", "Angebot alt.txt");
            string[] hints = cw.Shown.Select(r => r.FullPath).ToArray();
            ClickControl(cw, cw.HeaderCheck);                                      // alle markieren
            Assert.Equal(new[] { 0, 1, 2 }, Selected(cw));
            Assert.Equal("_Bereinigen (3) …", cw.CleanButton.Content);
            ClickButton(cw.CleanButton);
            ConfirmDialog d = WaitForConfirm(cw);
            Assert.Contains("3 markierte KI-Hinweise", d.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(OnlyMarked, d.Message, StringComparison.Ordinal);
            File.Delete(hints[1]);                                                 // nach dem Hinweis, vor dem Ausführen
            d.Close(true);
            Pump.Until(() => !File.Exists(hints[0]) && !File.Exists(hints[2]), 20000);
            Pump.Until(() => !cw.Busy && cw.Result != null && cw.Status.Contains("Bereinigen (Quarantäne)", StringComparison.Ordinal), 20000);
            Assert.Contains("Bereinigen (Quarantäne): 2 erledigt, 1 übersprungen, 0 Fehler", cw.Status, StringComparison.Ordinal);
            Assert.Contains(hints[1] + ": Übersprungen: nicht mehr vorhanden", cw.Status, StringComparison.Ordinal);

            UndoAction act = rt.Services.Undo!.LatestOpen()!;
            Assert.Equal("Bereinigen (Quarantäne)", act.Title);
            Assert.Equal(2, act.Steps.Count);                                      // eine Aktion, nur die verschobenen
            var job = new UndoJob(rt.Platform, rt.Services.Undo!, act);
            rt.Services.Queue!.Enqueue(job);
            Pump.Until(() => job.IsFinished, 20000);
            Assert.True(File.Exists(hints[0]) && File.Exists(hints[2]));
            Assert.False(File.Exists(hints[1]));                                   // nichts erfunden
            cw.Close();
            w.Close();
        }

        /// <summary>Ein markierter Hinweis geht in die Quarantäne und kommt mit einem Schritt Rückgängig unverändert zurück.</summary>
        [AvaloniaFact]
        public void Clean_KiHint_UndoRestores()
        {
            using var env = new TestEnv();
            string root = Sample(env);
            var (w, cw, rt) = Open(env, root);
            AddHints(cw, root, "Liste - Kopie.txt");
            string hint = cw.Shown[0].FullPath;
            ClickBox(cw, 0);
            ClickButton(cw.CleanButton);
            ConfirmDialog d = WaitForConfirm(cw);
            Assert.Contains("1 markierter KI-Hinweis", d.Message, StringComparison.Ordinal);
            d.Close(true);
            Pump.Until(() => !File.Exists(hint), 20000);
            Pump.Until(() => !cw.Busy && cw.Result != null && cw.Status.Contains("Bereinigen (Quarantäne)", StringComparison.Ordinal), 20000);
            UndoAction act = rt.Services.Undo!.LatestOpen()!;
            UndoStep step = Assert.Single(act.Steps);
            Assert.Equal(UndoStepKind.Moved, step.Kind);
            Assert.Equal(hint, step.From, StringComparer.OrdinalIgnoreCase);
            Assert.StartsWith(ResilienzPaths.Quarantine, step.To, StringComparison.OrdinalIgnoreCase);
            var job = new UndoJob(rt.Platform, rt.Services.Undo!, act);
            rt.Services.Queue!.Enqueue(job);
            Pump.Until(() => job.IsFinished, 20000);
            Assert.Equal("Inhalt", File.ReadAllText(hint));
            Assert.False(File.Exists(step.To));
            cw.Close();
            w.Close();
        }

        /// <summary>
        /// Endgültig löschen nimmt nie KI-Hinweise: nur Hinweise markiert – Knopf und Menüpunkt gesperrt mit Grund; gemischt – nur der andere
        /// Befund wird gelöscht, die Zahl zählt keine Hinweise.
        /// </summary>
        [AvaloniaFact]
        public void Delete_KiHintsNeverPermanent()
        {
            const string Never = "KI-Hinweise lassen sich nur bereinigen (Quarantäne), nicht endgültig löschen.";
            using var env = new TestEnv();
            string root = Sample(env);
            var (w, cw, _) = Open(env, root);
            AddHints(cw, root, "Notiz - Kopie.txt", "Notiz (2).txt");
            string[] hints = cw.Shown.Select(r => r.FullPath).ToArray();
            ClickBox(cw, 0);
            ClickBox(cw, 1);
            Assert.Equal("_Endgültig löschen (0) …", cw.DeleteButton.Content);
            Assert.False(cw.DeleteButton.IsEnabled);
            Assert.Equal(Never, ToolTip.GetTip(cw.DeleteButton));
            Press(cw, Key.F8, PhysicalKey.F8, RawInputModifiers.Shift);              // auch per Taste nicht
            Assert.Empty(cw.OwnedWindows.OfType<OverlayWindow>());
            Assert.Equal(Never, cw.Status);
            Click(cw, 1, button: MouseButton.Right);
            Assert.Equal(new[] { 0, 1 }, Selected(cw));
            Pump.Until(() => cw.OpenMenu != null);
            Assert.False(Item(cw.OpenMenu!, "check.deletePermanent").IsEnabled);
            cw.OpenMenu!.Close();

            // gemischt: ein Hinweis und ein Datenmüll – gelöscht wird nur der Datenmüll
            Category(cw, "Alle Kategorien");
            int hintRow = cw.Shown.ToList().FindIndex(r => r.FullPath == hints[0]);
            int junkRow = cw.Shown.ToList().FindIndex(r => r.Cat == C.Junk);
            string junk = cw.Shown[junkRow].FullPath;
            ClickBox(cw, hintRow);
            ClickBox(cw, junkRow);
            Assert.Equal(2, Selected(cw).Length);
            Assert.Equal("_Endgültig löschen (1) …", cw.DeleteButton.Content);
            Assert.Contains(Never, ToolTip.GetTip(cw.DeleteButton) as string, StringComparison.Ordinal);
            ClickButton(cw.DeleteButton);
            DeleteDialog d = WaitForDelete(cw);
            Assert.StartsWith("1 Element: desktop.ini", d.AffectedText);
            ClickButton(d.DeleteButton);
            Pump.Until(() => !File.Exists(junk), 20000);
            Pump.Until(() => !cw.Busy && cw.Result != null && cw.Result.Recs.Count(r => r.Cat == C.Junk) == 2, 20000);
            Assert.All(hints, h => Assert.True(File.Exists(h), h));
            cw.Close();
            w.Close();
        }

        /// <summary>
        /// Nach dem Bereinigen eines markierten Hinweises (und nach F5) bleiben die übrigen gültigen Hinweise in der Liste; ein zwischenzeitlich
        /// geänderter fällt weg. Erst ein neuer Hinweislauf ersetzt die Hinweise.
        /// </summary>
        [AvaloniaFact]
        public void Clean_KiHint_RemainingHintsKept()
        {
            using var env = new TestEnv();
            string root = Sample(env);
            var (w, cw, _) = Open(env, root);
            AddHints(cw, root, "Plan - Kopie.txt", "Plan (2).txt", "Plan alt.txt", "Plan v2.txt");
            string[] hints = cw.Shown.Select(r => r.FullPath).ToArray();
            string gone = hints[0], changed = hints[3];
            File.AppendAllText(changed, " geändert");
            ClickBox(cw, 0);
            ClickButton(cw.CleanButton);
            ConfirmDialog d = WaitForConfirm(cw);
            Assert.Contains("1 markierter KI-Hinweis", d.Message, StringComparison.Ordinal);
            d.Close(true);
            Pump.Until(() => !File.Exists(gone), 20000);
            Pump.Until(() => !cw.Busy && cw.Result != null && cw.Status.Contains("Bereinigen (Quarantäne)", StringComparison.Ordinal), 20000);
            string[] Left() => cw.Result!.Recs.Where(r => r.Cat == C.KiHint).Select(r => r.FullPath).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            string[] expected = new[] { hints[1], hints[2] }.OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Assert.Equal(expected, Left());
            Category(cw, "KI-Hinweis");
            Assert.Equal(2, cw.Shown.Count);
            Assert.True(File.Exists(changed));                                     // nichts geändert, nur nicht mehr als Hinweis

            // F5: neu einlesen – die gültigen Hinweise bleiben
            CheckResult before = cw.Result!;
            System.Threading.Tasks.Task t = cw.CheckForTestAsync();
            Pump.Until(() => t.IsCompleted, 20000);
            Assert.Null(t.Exception);
            Assert.NotSame(before, cw.Result);
            Assert.Equal(expected, Left());
            cw.Close();
            w.Close();
        }

        // ---- Bildlaufposition bleibt beim Neuaufbau ----

        /// <summary>Ordner mit 300 Unterordnern, je eine desktop.ini (300 Befunde Datenmüll).</summary>
        static string Many(TestEnv env)
        {
            string root = env.Folder("viele");
            for (int i = 0; i < 300; i++)
                File.WriteAllText(Path.Combine(env.Folder(Path.Combine("viele", "d" + i.ToString("000", System.Globalization.CultureInfo.InvariantCulture))), "desktop.ini"), "[x]");
            return root;
        }

        static int[] Realized(CheckWindow cw) => cw.FindingList.GetRealizedContainers().Select(c => cw.FindingList.IndexFromContainer(c)).Where(i => i >= 0).ToArray();

        static bool Near250(CheckWindow cw) => Realized(cw).Any(i => i >= 240 && i <= 260) && cw.FindingList.ContainerFromIndex(0) == null;

        /// <summary>Nach „Bereinigen“ einer markierten Zeile weit unten wird neu geprüft – die Liste bleibt an der Stelle, springt nicht nach oben.</summary>
        [AvaloniaFact]
        public void Clean_KeepsScrollPosition()
        {
            using var env = new TestEnv();
            var (w, cw, _) = Open(env, Many(env));
            Category(cw, "Datenmüll");
            Assert.Equal(300, cw.Shown.Count);
            string gone = cw.Shown[250].FullPath;
            ClickBox(cw, 250);
            Assert.Equal(new[] { 250 }, Selected(cw));
            Pump.Until(() => Near250(cw));

            ClickButton(cw.CleanButton);
            ConfirmDialog? d = null;
            Pump.Until(() => (d = cw.OwnedWindows.OfType<ConfirmDialog>().FirstOrDefault()) != null);
            Assert.StartsWith("Betrifft 1 markierter Befund.", d!.Message);
            d.Close(true);
            Pump.Until(() => !File.Exists(gone), 20000);
            Pump.Until(() => !cw.Busy && cw.Result != null && cw.Result.Recs.Count(r => r.Cat == C.Junk) == 299, 20000);
            Assert.Equal(299, cw.Shown.Count);
            Pump.Until(() => Near250(cw));

            // andere Kategorie: beginnt oben
            Category(cw, "Alle Kategorien");
            Assert.NotNull(cw.FindingList.ContainerFromIndex(0));
            cw.Close();
            w.Close();
        }

        /// <summary>Neu bewerten (geänderte Grenzwerte) baut die Liste neu auf, ohne an den Anfang zu springen.</summary>
        [AvaloniaFact]
        public void Reevaluate_KeepsScrollPosition()
        {
            using var env = new TestEnv();
            var (w, cw, _) = Open(env, Many(env));
            Category(cw, "Datenmüll");
            CheckResult before = cw.Result!;
            RowPoint(cw, 250);
            Pump.Until(() => Near250(cw));

            System.Threading.Tasks.Task t = cw.ReevaluateForTestAsync();
            Pump.Until(() => t.IsCompleted);
            Assert.Null(t.Exception);
            Assert.NotSame(before, cw.Result);                           // neu aufgebaut
            Assert.Equal(300, cw.Shown.Count);
            Pump.Until(() => Near250(cw));
            cw.Close();
            w.Close();
        }

        /// <summary>Wirt ohne Hauptfenster; zählt Zugriffe aufs Dateisystem vom UI-Thread.</summary>
        sealed class ManyHost : ICheckHost
        {
            readonly FakePlatform _platform = new();
            public int FsOnUi;
            public System.Threading.Tasks.Task ShowInFilesAsync(string dir, string name) => System.Threading.Tasks.Task.CompletedTask;
            public System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<System.Collections.Generic.KeyValuePair<string, string>>> TermsAsync()
                => System.Threading.Tasks.Task.FromResult<System.Collections.Generic.IReadOnlyList<System.Collections.Generic.KeyValuePair<string, string>>>([]);
            public KiService? Ki => null;
            public bool KiAvailable(KiFeature f) => false;
            public System.Threading.Tasks.Task<KiResult?> SendKiAsync(KiRequest r, System.Threading.CancellationToken ct, Action<string>? failed = null, Avalonia.Controls.Window? owner = null) => System.Threading.Tasks.Task.FromResult<KiResult?>(null);
            public UndoJournal? Undo => null;
            public IFileSystem Fs { get { if (Dispatcher.UIThread.CheckAccess()) FsOnUi++; return _platform.Fs; } }
            public void Changed(System.Collections.Generic.IReadOnlyList<PathChange> changes) { }
            public KeyMap Keys { get; } = KeyMap.FromTemplate(KeyMapTemplates.Commander);
            public Job? DeletePermanent(System.Collections.Generic.IReadOnlyList<string> paths) => null;
        }

        /// <summary>5 000 Befunde: nur sichtbare Zeilen sind angelegt; Kopfkästchen an und aus geht schnell und ohne Dateizugriff auf dem UI-Thread.</summary>
        [AvaloniaFact]
        public void ManyFindings_StaysResponsive()
        {
            const int N = 5000;
            var recs = new System.Collections.Generic.List<Rec>(N);
            for (int i = 0; i < N; i++)
                recs.Add(new Rec { Cat = C.Junk, Problem = "desktop.ini", Dir = @"D:\Archiv\Ordner " + i.ToString(System.Globalization.CultureInfo.InvariantCulture), Name = "desktop.ini", Size = 10 });
            var host = new ManyHost();
            int dirOnUi = 0;
            Func<string, bool> before = CheckWindow.DirExists;
            CheckWindow.DirExists = _ => { if (Dispatcher.UIThread.CheckAccess()) dirOnUi++; return false; };
            try
            {
                var cw = new CheckWindow(new[] { @"D:\Archiv" }, host, autoCheck: false) { Width = 1180, Height = 720 };
                cw.Show();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                cw.ShowResultForTest(new CheckResult { Files = N, Recs = recs });
                Pump.Until(() => cw.FindingList.ContainerFromIndex(0) != null);
                long show = sw.ElapsedMilliseconds;
                int realized = cw.FindingList.GetRealizedContainers().Count();
                Assert.True(realized < 200, realized.ToString(System.Globalization.CultureInfo.InvariantCulture));

                sw.Restart();
                ClickControl(cw, cw.HeaderCheck);
                Pump.Until(() => cw.FindingList.Selection.SelectedIndexes.Count == N);
                long all = sw.ElapsedMilliseconds;
                Assert.True(cw.HeaderCheck.IsChecked);
                Assert.Equal("_Bereinigen (5000) …", cw.CleanButton.Content);
                sw.Restart();
                ClickControl(cw, cw.HeaderCheck);
                Pump.Until(() => cw.FindingList.Selection.SelectedIndexes.Count == 0);
                long none = sw.ElapsedMilliseconds;
                Assert.False(cw.HeaderCheck.IsChecked);
                Assert.True(show < 3000 && all < 1500 && none < 1500, $"{show} / {all} / {none} ms");
                Assert.Equal(0, dirOnUi);
                Assert.Equal(0, host.FsOnUi);
                cw.Close();
            }
            finally { CheckWindow.DirExists = before; }
        }
    }
}
