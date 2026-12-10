using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using Aitri.Dialogs;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>Dialoge nennen das Betroffene (B3): Namen und Anzahl aus der Auswahl, nie „0 Ordner“, die Markierten auch bei anderem Cursor.</summary>
    [SupportedOSPlatform("windows")]
    public sealed class DialogNamesTests : IDisposable
    {
        public DialogNamesTests() => L.Init("de");
        public void Dispose() => L.Init(L.Detect());

        static (MainWindow, AppRuntime) Open(TestEnv env, string left, string right, IPlatform platform)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            env.Session(left, right);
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

        static T WaitForPrompt<T>(Window w) where T : Overlay
        {
            var host = w.FindControl<OverlayHost>("Overlays")!;
            T? o = null;
            Pump.Until(() => (o = host.Current as T) != null);
            Pump.Until(() => o!.AcceptsInput);
            return o!;
        }

        static void Make(string dir, params string[] names)
        {
            foreach (string n in names) System.IO.File.WriteAllText(Path.Combine(dir, n), "12345");
        }

        [AvaloniaFact]
        public void DeleteDialog_ShowsNames_NoZeroCounts()
        {
            L.Init("de");
            var one = new DeleteDialog(new DeleteSummary(1, 0, 5, new[] { "a.txt" }), permanent: true, noRecycle: false);
            Assert.Equal("1 Element: a.txt\n1 Datei (5 B)", one.AffectedText);
            Assert.DoesNotContain("0 Ordner", one.AffectedText + one.MessageText);

            var many = new DeleteDialog(new DeleteSummary(2, 1, 10, new[] { "a.txt", "b.txt", "sub" }), permanent: true, noRecycle: false);
            Assert.Equal("3 markierte Elemente\na.txt, b.txt, sub\n1 Ordner, 2 Dateien (10 B)", many.AffectedText);

            var folders = new DeleteDialog(new DeleteSummary(0, 2, 0, new[] { "x", "y" }), permanent: false, noRecycle: true);
            Assert.Equal("2 markierte Elemente\nx, y\n2 Ordner (0 B)", folders.AffectedText);
            Assert.DoesNotContain("0 Dateien", folders.AffectedText + folders.MessageText);

            // Papierkorb: Ordner sind nicht durchgezählt, darum keine Größe dazu
            var bin = new DeleteDialog(new DeleteSummary(0, 1, 0, new[] { "ordner" }), permanent: false, noRecycle: false);
            Assert.Equal("1 Element: ordner\n1 Ordner", bin.AffectedText);

            var long7 = new DeleteDialog(new DeleteSummary(7, 0, 0, new[] { "1", "2", "3", "4", "5", "6", "7" }), permanent: false, noRecycle: false);
            Assert.Contains("1, 2, 3, 4, 5 und 2 weitere", long7.AffectedText);

            L.Init("en");
            var en = new DeleteDialog(new DeleteSummary(2, 1, 10, new[] { "a.txt", "b.txt", "sub" }), permanent: true, noRecycle: false);
            Assert.Equal("3 marked items\na.txt, b.txt, sub\n1 folder, 2 files (10 B)", en.AffectedText);
            var enOne = new DeleteDialog(new DeleteSummary(1, 0, 5, new[] { "a.txt" }), permanent: true, noRecycle: false);
            Assert.Equal("1 item: a.txt\n1 file (5 B)", enOne.AffectedText);
        }

        /// <summary>M3: Ein 255 Zeichen langer Name erscheint im Löschdialog gekürzt (Grenze <see cref="Format.ShortNameMax"/>), mit Endung.</summary>
        [AvaloniaFact]
        public void DeleteDialog_LongName_Shortened()
        {
            L.Init("de");
            string longName = new string('n', 251) + ".pdf";
            string shortName = Format.Shorten(longName);
            Assert.True(shortName.Length <= Format.ShortNameMax);
            Assert.EndsWith("….pdf", shortName);

            var one = new DeleteDialog(new DeleteSummary(1, 0, 5, new[] { longName }), permanent: true, noRecycle: false);
            Assert.Equal("1 Element: " + shortName + "\n1 Datei (5 B)", one.AffectedText);

            var two = new DeleteDialog(new DeleteSummary(2, 0, 10, new[] { "a.txt", longName }), permanent: true, noRecycle: false);
            Assert.Equal("2 markierte Elemente\na.txt, " + shortName + "\n2 Dateien (10 B)", two.AffectedText);
            Assert.DoesNotContain(longName, one.AffectedText + two.AffectedText);
        }

        [AvaloniaFact]
        public void DeleteDialog_MarkedOther_ThanCursor_SaysMarked()
        {
            using var env = new TestEnv();
            string a = env.Folder("a");
            Make(a, "m1.txt", "m2.txt", "m3.txt", "zeiger.txt");
            var (w, rt) = Open(env, a, a, new FakePlatform { CanRecycleResult = true });
            Pump.Until(() => rt.Ws.Left.Active.View.TrySelect("m1.txt"));
            rt.Ws.Left.Active.View.MarkPattern("m*.txt", true);
            Pump.Until(() => rt.Ws.Left.Active.View.TrySelect("zeiger.txt"));      // der Cursor steht auf einer nicht markierten Zeile
            Assert.Equal(3, rt.Ws.Left.Active.View.MarkedOrCurrent().Count);

            Press(w, Key.F8, PhysicalKey.F8);
            var dlg = WaitForPrompt<DeleteDialog>(w);
            Assert.StartsWith("3 markierte Elemente", dlg.AffectedText);
            Assert.Contains("m1.txt, m2.txt, m3.txt", dlg.AffectedText);
            Assert.DoesNotContain("zeiger.txt", dlg.AffectedText);
            Assert.Contains("3 Dateien (15 B)", dlg.AffectedText);
            Press(w, Key.Escape, PhysicalKey.Escape);
            w.Close();
        }

        [AvaloniaFact]
        public void CopyDialog_ShowsSource()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            Make(a, "e1.txt", "e2.txt", "e3.txt", "e4.txt", "e5.txt", "e6.txt", "e7.txt");
            var (w, rt) = Open(env, a, b, new FakePlatform());
            Pump.Until(() => rt.Ws.Left.Active.View.TrySelect("e1.txt"));
            rt.Ws.Left.Active.View.MarkAll();

            Press(w, Key.F5, PhysicalKey.F5);
            var host = w.FindControl<OverlayHost>("Overlays")!;
            CopyDialog? dlg = null;
            Pump.Until(() => (dlg = host.Current as CopyDialog) != null);
            Assert.StartsWith("e1.txt, e2.txt, e3.txt, e4.txt, e5.txt und 2 weitere", dlg!.SourceText);
            Assert.Contains(a, dlg.SourceText);                                      // der Ordner der Quellen
            Assert.StartsWith("7 markierte Elemente", dlg.SummaryText);
            Press(w, Key.Escape, PhysicalKey.Escape);
            w.Close();
        }
    }
}
