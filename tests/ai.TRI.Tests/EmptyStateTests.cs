using System;
using System.IO;
using Aitri.Controls;
using Aitri.Views;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>Leere Zustände erklären (B9): leerer Ordner, Filter ohne Treffer, Schnellsprung ohne Verlauf, Umbelegung der Taste.</summary>
    public class EmptyStateTests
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

        static FilePanel PanelOf(Window w) => w.FindControl<FilePanel>("LeftPanel")!;

        static FileListControl ListOf(Window w) => PanelOf(w).FindControl<FileListControl>("List")!;

        static string StatusOf(Window w) => PanelOf(w).FindControl<PanelStatus>("Status")!.FindControl<TextBlock>("SummaryText")!.Text ?? "";

        [AvaloniaFact]
        public void EmptyFolder_ListShowsHint_StatusShowsLeer()
        {
            using var env = new TestEnv();
            L.Init("de");
            string empty = env.Folder("leer");
            string full = env.Folder("voll", "a.txt");
            var (w, rt) = Open(env, empty, full);

            string key = KeyDisplay.First(rt.Services.Keys, "file.mkdir")!;
            Pump.Until(() => ListOf(w).EmptyHint != null && ListOf(w).HintRendered);
            Assert.Equal($"Dieser Ordner ist leer – {key} legt einen Ordner an.", ListOf(w).EmptyHint);
            Assert.StartsWith("leer", StatusOf(w));
            Assert.DoesNotContain("markiert", StatusOf(w));
            // die rechte Seite hat Einträge: kein Hinweis
            Assert.Null(w.FindControl<FilePanel>("RightPanel")!.FindControl<FileListControl>("List")!.EmptyHint);
            w.Close();
        }

        /// <summary>
        /// Schmales Panel (Fenster in Mindestbreite, Liste um 300 px): der lange Hinweis „nur versteckte Einträge“ bricht um und wird nicht
        /// mit „…“ gekürzt – die Taste am Satzende bleibt lesbar.
        /// </summary>
        [AvaloniaFact]
        public void NarrowList_LongHint_WrapsInsteadOfEllipsis()
        {
            using var env = new TestEnv();
            L.Init("de");
            string hidden = env.Folder("versteckt", "geheim.txt");
            File.SetAttributes(Path.Combine(hidden, "geheim.txt"), FileAttributes.Hidden);
            var (w, rt) = Open(env, hidden, hidden);
            w.Width = 640;
            Pump.Until(() => Math.Abs(w.Bounds.Width - 640) < 0.5);

            var list = ListOf(w);
            string key = KeyDisplay.First(rt.Services.Keys, "view.hidden")!;
            Pump.Until(() => list.EmptyHint == $"Hier liegen nur versteckte Einträge – {key} zeigt sie.");
            Pump.Until(() => list.Bounds.Width is > 100 and < 330);
            int n = list.RenderCount;
            list.InvalidateVisual();
            Pump.Until(() => list.RenderCount > n && list.HintRendered);

            // in einer Zeile passte der Satz nicht in die Liste
            double oneLine = new TextLayout(list.EmptyHint, new Typeface(list.FontFamily), list.FontSize, Brushes.Gray).WidthIncludingTrailingWhitespace;
            Assert.True(oneLine > list.Bounds.Width - 12, $"Hinweis {oneLine:0} px, Liste {list.Bounds.Width:0} px");
            Assert.False(list.HintTrimmed);
            Assert.True(list.HintLines > 1, $"{list.HintLines} Zeile(n)");
            w.Close();
        }

        [AvaloniaFact]
        public void FilterHidesAll_ListShowsFilterHint()
        {
            using var env = new TestEnv();
            L.Init("de");
            string a = env.Folder("a", "alpha.txt", "beta.txt");
            var (w, rt) = Open(env, a, a);
            Assert.Null(ListOf(w).EmptyHint);

            w.KeyTextInput("zzzz");
            Pump.Until(() => ListOf(w).EmptyHint != null);
            Assert.Equal("Kein Eintrag passt zum Filter – Esc hebt ihn auf.", ListOf(w).EmptyHint);
            Pump.Until(() => ListOf(w).HintRendered);
            Assert.Equal(0, rt.Ws.Left.Active.View.ShownCount);
            w.Close();
        }

        [AvaloniaFact]
        public void QuickJump_NoHistory_ShowsHint()
        {
            using var env = new TestEnv();
            L.Init("de");
            env.Start();
            var d = new Aitri.Dialogs.QuickJumpDialog(new VisitStore(), new Favorites(), () => DateTime.UtcNow, "Strg+D");
            var hint = d.FindControl<TextBlock>("NoMatch")!;
            Assert.True(hint.IsVisible);
            Assert.Equal("Noch keine Ordner besucht. Hier erscheinen zuletzt besuchte Ordner und Favoriten (Favoriten bearbeiten: Strg+D).", hint.Text);
        }

        /// <summary>Mit Verlauf (oder Favoriten) und einer Eingabe ohne Treffer: weiter „Keine Treffer“, nicht der Hinweis für die leere Liste.</summary>
        [AvaloniaFact]
        public void QuickJump_WithHistory_NoMatch_SaysNoMatches()
        {
            using var env = new TestEnv();
            L.Init("de");
            string a = env.Folder("a", "eins.txt");
            env.Start();
            var favorites = new Favorites { Items = new System.Collections.Generic.List<Favorite> { new("Eins", a, null) } };
            var d = new Aitri.Dialogs.QuickJumpDialog(new VisitStore(), favorites, () => DateTime.UtcNow, "Strg+D");
            var hint = d.FindControl<TextBlock>("NoMatch")!;
            Assert.False(hint.IsVisible);
            d.FindControl<TextBox>("Query")!.Text = "gibtesnichtqq";
            Pump.Until(() => hint.IsVisible);
            Assert.Equal("Keine Treffer", hint.Text);
        }

        /// <summary>Sprachwechsel: der Hinweis der leeren Liste kommt gleich in der neuen Sprache.</summary>
        [AvaloniaFact]
        public void EmptyHint_FollowsLanguage()
        {
            using var env = new TestEnv();
            L.Init("de");
            string empty = env.Folder("leer");
            var (w, rt) = Open(env, empty, empty);
            string key = KeyDisplay.First(rt.Services.Keys, "file.mkdir")!;
            Pump.Until(() => ListOf(w).EmptyHint != null);
            Assert.Equal($"Dieser Ordner ist leer – {key} legt einen Ordner an.", ListOf(w).EmptyHint);
            try
            {
                L.Init("en");
                w.Retranslate();
                string enKey = KeyDisplay.First(rt.Services.Keys, "file.mkdir")!;
                Pump.Until(() => ListOf(w).EmptyHint == $"This folder is empty – {enKey} creates a folder.");
            }
            finally { L.Init("de"); }
            w.Close();
        }

        [AvaloniaFact]
        public void EmptyHint_FollowsRebinding()
        {
            using var env = new TestEnv();
            L.Init("de");
            string empty = env.Folder("leer");
            var (w, rt) = Open(env, empty, empty);
            Pump.Until(() => ListOf(w).EmptyHint != null);
            string before = ListOf(w).EmptyHint!;

            var keys = rt.Services.Keys;
            keys.Set("file.mkdir", [new KeyChord(Mods.Ctrl | Mods.Alt, "M")]);
            w.SetKeys(keys);
            string now = KeyDisplay.First(keys, "file.mkdir")!;
            Assert.Equal($"Dieser Ordner ist leer – {now} legt einen Ordner an.", ListOf(w).EmptyHint);
            Assert.NotEqual(before, ListOf(w).EmptyHint);
            w.Close();
        }

        [AvaloniaFact]
        public void FilterHidesAll_EscClearsHint_ListShowsAllAgain()
        {
            using var env = new TestEnv();
            L.Init("de");
            string a = env.Folder("a", "alpha.txt", "beta.txt");
            var (w, rt) = Open(env, a, a);

            w.KeyTextInput("zzzz");
            Pump.Until(() => ListOf(w).EmptyHint != null);
            Pump.Until(() => ListOf(w).HintRendered);   // der Hinweis war wirklich zu sehen
            w.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            w.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump.Until(() => ListOf(w).EmptyHint == null);
            var view = rt.Ws.Left.Active.View;
            Assert.False(view.IsFiltered);
            Assert.Equal(2, view.ShownCount);
            Pump.Until(() => !ListOf(w).HintRendered);
            w.Close();
        }

        [AvaloniaFact]
        public void FailedTab_NoEmptyHint_StatusNotLeer()
        {
            using var env = new TestEnv();
            L.Init("de");
            string denied = env.Folder("gesperrt");
            string ok = env.Folder("ok", "a.txt");
            env.Session(denied, ok);
            var platform = new FakePlatform();
            platform.DeniedDirs.Add(denied);
            var rt = env.Start(platform);
            var w = App.CreateMainWindow(rt);
            w.Show();

            Pump.Until(() => rt.Ws.Left.Active.State == LoadState.Failed);
            Pump.Until(() => ErrorShown(w));
            Assert.Null(ListOf(w).EmptyHint);
            Assert.False(ListOf(w).HintRendered);
            Assert.NotEqual("leer", StatusOf(w));
            w.Close();
        }

        [AvaloniaFact]
        public void FailedTab_StatusShowsNoSelectionSummary()
        {
            using var env = new TestEnv();
            L.Init("de");
            string denied = env.Folder("gesperrt");
            string ok = env.Folder("ok", "a.txt");
            env.Session(denied, ok);
            var platform = new FakePlatform();
            platform.DeniedDirs.Add(denied);
            var rt = env.Start(platform);
            var w = App.CreateMainWindow(rt);
            w.Show();

            Pump.Until(() => rt.Ws.Left.Active.State == LoadState.Failed);
            Pump.Until(() => ErrorShown(w));
            Assert.Equal("", StatusOf(w));
            w.Close();
        }

        static bool ErrorShown(Window w) => PanelOf(w).FindControl<PanelStatus>("Status")!.FindControl<TextBlock>("ErrorText")!.IsVisible;
    }
}
