using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using Aitri.Controls;
using Aitri.Views;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Flache Ansicht an der Oberfläche (Konzept 5.4): Strg+B zeigt alle Dateien unter dem Ordner als Listen-Tab „Flach: …“ und noch einmal
    /// zurück (Cursor auf dem Ordner der aktuellen Datei); Esc bricht das Einlesen ab und lässt die Teilliste mit Hinweis stehen; ein nicht
    /// lesbarer Ordner steht in der Statuszeile. Nichts davon liest auf dem UI-Thread. Texte auf Deutsch.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class FlatViewUiTests : IDisposable
    {
        public void Dispose() => L.Init(L.Detect());

        static (MainWindow, AppRuntime) Open(TestEnv env, string left, string right, FakePlatform platform)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            env.Store.Save(SettingsStore.SessionFile, new SessionState
            {
                Width = 2000,
                LeftTabs = [new TabState { Path = left }],
                RightTabs = [new TabState { Path = right }],
            });
            var rt = env.Start(platform);
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            return (w, rt);
        }

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
        {
            w.KeyPress(key, mods, physical, null);
            w.KeyRelease(key, mods, physical, null);
            Pump.Until(() => true);
        }

        static void CtrlB(Window w) => Press(w, Key.B, PhysicalKey.B, RawInputModifiers.Control);

        static FilePanel PanelOf(Window w, string name) => w.FindControl<FilePanel>(name)!;
        static FileListControl ListOf(Window w) => PanelOf(w, "LeftPanel").FindControl<FileListControl>("List")!;
        static ColumnHeader HeaderOf(Window w) => PanelOf(w, "LeftPanel").FindControl<ColumnHeader>("Header")!;
        static TabStrip StripOf(Window w) => PanelOf(w, "LeftPanel").FindControl<TabStrip>("TabBar")!;
        static PanelStatus StatusOf(Window w) => PanelOf(w, "LeftPanel").FindControl<PanelStatus>("Status")!;

        static string File(string dir, string name)
        {
            Directory.CreateDirectory(dir);
            string p = Path.Combine(dir, name);
            System.IO.File.WriteAllText(p, "x");
            return p;
        }

        [AvaloniaFact]
        public void CtrlB_TogglesFlatAndBack()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            File(Path.Combine(a, "A"), "Rechnung.pdf");
            string notiz = File(Path.Combine(a, "B", "C"), "Notiz.txt");
            var platform = new FakePlatform();
            var (w, rt) = Open(env, a, a, platform);
            PanelTab tab = rt.Ws.Left.Active;
            Pump.Until(() => ListOf(w).IsFocused);
            Assert.Equal("a", StripOf(w).TitleOf(0));

            CtrlB(w);
            Pump.Until(() => tab.IsList && tab.State == LoadState.Idle && tab.View.Visible.Count == 3);
            Assert.Equal(ListKind.Flat, tab.List!.Kind);
            Pump.Until(() => StripOf(w).TitleOf(0) == "Flach: a");
            Assert.Equal(new[] { "Notiz.txt", "Rechnung.pdf", "eins.txt" }, tab.View.Visible.Select(i => i.Entry.Name).Order(StringComparer.Ordinal));
            Assert.DoesNotContain(tab.View.Visible, i => i.Entry.IsDir);   // nur Dateien
            Pump.Until(() => HeaderOf(w).DrawnTitles.Contains("Ordner"));
            FileItem item = tab.View.Visible.Single(i => i.Entry.Name == "Notiz.txt");
            Pump.Until(() => ListOf(w).DrawnText(item, "folder") == Path.Combine("B", "C"));
            Assert.False(StatusOf(w).FindControl<Control>("PartialNotice")!.IsVisible);   // vollständig

            // zurück: Ordneransicht, der Cursor auf dem Ordner, der die aktuelle Datei enthält
            Assert.True(tab.View.TrySelectPath(notiz));
            CtrlB(w);
            Pump.Until(() => !tab.IsList && tab.State == LoadState.Idle && tab.View.Current?.Entry.Name == "B");
            Assert.Equal(a, tab.Path);
            Pump.Until(() => StripOf(w).TitleOf(0) == "a");
            Assert.Empty(platform.FsUiThreadCalls);   // nichts davon las auf dem UI-Thread
            w.Close();
        }

        [AvaloniaFact]
        public void CtrlB_EscCancels_PartialHint()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            File(Path.Combine(a, "A"), "Rechnung.pdf");
            string stau = Path.Combine(a, "Stau");
            File(stau, "spaeter.txt");
            using var gate = new ManualResetEventSlim(false);
            // der Ordner „Stau“ antwortet nicht (wie ein hängendes Netzlaufwerk)
            var platform = new FakePlatform { EnumerateGated = d => string.Equals(d, stau, StringComparison.OrdinalIgnoreCase), EnumerateGate = gate };
            try
            {
                var (w, rt) = Open(env, a, a, platform);
                PanelTab tab = rt.Ws.Left.Active;
                Pump.Until(() => ListOf(w).IsFocused);

                CtrlB(w);
                // was schon gefunden ist, erscheint, obwohl das Lesen stockt
                Pump.Until(() => tab.IsList && tab.View.Visible.Count == 2 && platform.EnumerateGatedCalls == 1);
                Assert.Equal(LoadState.Loading, tab.State);
                Pump.Until(() => ListOf(w).IsFocused);

                Press(w, Key.Escape, PhysicalKey.Escape);

                Pump.Until(() => tab.State == LoadState.Idle);
                Assert.True(tab.IsList);
                Assert.True(tab.Cancelled);
                Assert.Equal(new[] { "Rechnung.pdf", "eins.txt" }, tab.View.Visible.Select(i => i.Entry.Name).Order(StringComparer.Ordinal));
                var status = StatusOf(w);
                Pump.Until(() => status.FindControl<Control>("PartialNotice")!.IsEffectivelyVisible);
                Assert.StartsWith("Von Ihnen abgebrochen (Esc oder „Abbrechen“) – Liste unvollständig", status.FindControl<TextBlock>("PartialText")!.Text, StringComparison.Ordinal);
                Assert.Empty(platform.FsUiThreadCalls);
                w.Close();
            }
            finally { gate.Set(); }
        }

        /// <summary>Ein Unterordner lässt sich nicht lesen: die übrigen Dateien erscheinen, die Statuszeile nennt den Ordner.</summary>
        [AvaloniaFact]
        public void CtrlB_UnreadableFolder_NamedInStatus()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            string gesperrt = Path.Combine(a, "Gesperrt");
            File(gesperrt, "geheim.txt");
            var platform = new FakePlatform();
            platform.DeniedDirs.Add(gesperrt);
            var (w, rt) = Open(env, a, a, platform);
            PanelTab tab = rt.Ws.Left.Active;
            Pump.Until(() => ListOf(w).IsFocused);

            CtrlB(w);
            Pump.Until(() => tab.IsList && tab.State == LoadState.Idle);
            Assert.Equal(new[] { "eins.txt" }, tab.View.Visible.Select(i => i.Entry.Name));
            var status = StatusOf(w);
            Pump.Until(() => status.FindControl<Control>("PartialNotice")!.IsEffectivelyVisible);
            Assert.Equal("Nicht lesbar: Gesperrt – Liste unvollständig", status.FindControl<TextBlock>("PartialText")!.Text);
            w.Close();
        }
    }
}
