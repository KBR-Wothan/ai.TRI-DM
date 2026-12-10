using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using Aitri.Controls;
using Aitri.Dialogs;
using Aitri.Views;
using Aitri.Viewer;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Schnellansicht (Strg+Q) durch das echte Hauptfenster: das inaktive Panel zeigt statt der Liste die Datei unter dem Cursor des
    /// aktiven (Text, Hex, Bild wie im Betrachter) bzw. bei Ordnern Anzahl und Größe; sie folgt dem Cursor mit Verzögerung, endet per
    /// Strg+Q, Tab und Aktivieren des Panels, und fasst nie das Dateisystem auf dem UI-Thread an.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class QuickViewTests : IDisposable
    {
        public void Dispose() => L.Init(L.Detect());

        static (MainWindow, AppRuntime, FakePlatform) Open(TestEnv env, string left, string right)
        {
            var settings = new AppSettings { Language = "de" };
            env.Store.Save(SettingsStore.SettingsFile, settings);
            env.Session(left, right);
            var p = new FakePlatform();
            var rt = env.Start(p);
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            return (w, rt, p);
        }

        static void Press(TopLevel w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
        {
            w.KeyPress(key, mods, physical, null);
            w.KeyRelease(key, mods, physical, null);
            Pump.Until(() => true);
        }

        static void CtrlQ(TopLevel w) => Press(w, Key.Q, PhysicalKey.Q, RawInputModifiers.Control);

        static FilePanel PanelOf(Window w, string name) => w.FindControl<FilePanel>(name)!;

        static string Text(string dir, string name, string text)
        {
            string path = Path.Combine(dir, name);
            File.WriteAllText(path, text, new UTF8Encoding(false));
            return path;
        }

        static void WaitText(QuickView q, string path)
            => Pump.Until(() => q.Viewer.Path == path && q.Viewer.Mode == ViewerKind.Text && q.Viewer.IndexComplete && q.Viewer.TextView.VisibleLines().Count > 0);

        static void Select(AppRuntime rt, string name) => Assert.True(rt.Ws.Left.Active.View.TrySelect(name), name);

        [AvaloniaFact]
        public void CtrlQ_ShowsCursorFileInInactivePanel()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b", "rechts.txt");
            string file = Text(a, "notiz.txt", "Zeile eins\r\nGrüße zwei\r\n");
            var (w, rt, _) = Open(env, a, b);
            Select(rt, "notiz.txt");
            var right = PanelOf(w, "RightPanel");

            CtrlQ(w);
            WaitText(right.Quick, file);

            Assert.True(rt.Ws.QuickView);
            Assert.Equal(new[] { "Zeile eins", "Grüße zwei" }, right.Quick.Viewer.TextView.VisibleLines());
            Assert.True(right.Quick.IsVisible);
            Assert.False(right.FileList.IsVisible);                       // statt der Liste
            Assert.True(PanelOf(w, "LeftPanel").FileList.IsVisible);      // das aktive Panel bleibt eine Liste
            Assert.Equal(Side.Left, rt.Ws.ActiveSide);
        }

        /// <summary>
        /// Schnelles Scrollen lädt nicht jede Datei: solange der Cursor weiterwandert, bricht jede Bewegung das Warten der vorigen ab; erst wo er
        /// stehen bleibt, wird geladen. Damit „schnell“ nicht vom Tempo des Rechners abhängt, ist die Wartezeit während der schnellen Bewegungen
        /// unendlich (es kann gar nichts laden) und erst für die letzte kurz.
        /// </summary>
        [AvaloniaFact]
        public void CursorMove_Follows_Debounced()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            for (int i = 1; i <= 6; i++) Text(a, "f" + i + ".txt", "Inhalt " + i);
            var (w, rt, _) = Open(env, a, b);
            Select(rt, "f1.txt");
            var q = PanelOf(w, "RightPanel").Quick;
            TimeSpan old = QuickView.Delay;
            try
            {
                QuickView.Delay = System.Threading.Timeout.InfiniteTimeSpan;
                CtrlQ(w);
                for (int i = 0; i < 4; i++) Press(w, Key.Down, PhysicalKey.ArrowDown);   // schnell bis f5.txt: nichts lädt
                Pump.Until(() => true);
                Assert.Empty(q.LoadedPaths);

                QuickView.Delay = TimeSpan.FromMilliseconds(30);
                Press(w, Key.Down, PhysicalKey.ArrowDown);                               // auf f6.txt bleibt er stehen
                string last = Path.Combine(a, "f6.txt");
                WaitText(q, last);
                Pump.Until(() => true);
                Assert.Equal(new[] { last }, q.LoadedPaths);                             // nur die letzte, keine dazwischen

                // langsam weiter: die nächste Datei folgt
                Press(w, Key.Up, PhysicalKey.ArrowUp);
                string prev = Path.Combine(a, "f5.txt");
                WaitText(q, prev);
                Assert.Equal(prev, q.Viewer.Path);
                Assert.Equal(new[] { last, prev }, q.LoadedPaths);
            }
            finally { QuickView.Delay = old; }
        }

        [AvaloniaFact]
        public void Folder_ShowsCountAndSize()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            string sub = Directory.CreateDirectory(Path.Combine(a, "sub")).FullName;
            Text(sub, "x.txt", new string('x', 100));
            Text(Directory.CreateDirectory(Path.Combine(sub, "tief")).FullName, "y.txt", new string('y', 28));
            var (w, rt, _) = Open(env, a, b);
            Select(rt, "sub");
            var q = PanelOf(w, "RightPanel").Quick;

            CtrlQ(w);
            Pump.Until(() => q.InfoText.Contains("Dateien: 2"));

            Assert.Contains("Ordner: 1", q.InfoText);
            Assert.Contains("128 B", q.InfoText);
            Assert.DoesNotContain("mindestens", q.InfoText);
            Assert.Equal("sub", q.InfoTitle);
            Assert.True(q.IsInfoVisible);
            Assert.False(q.Viewer.IsVisible);
            Assert.Null(q.Viewer.Path);
        }

        [AvaloniaFact]
        public void ParentEntry_ShowsNothing()
        {
            using var env = new TestEnv();
            string a = Path.Combine(env.Folder("a"), "inner");
            Directory.CreateDirectory(a);
            Text(a, "f.txt", "x");
            string b = env.Folder("b");
            var (w, rt, _) = Open(env, a, b);
            rt.Ws.Left.Active.View.Cursor = 0;   // ".."
            Assert.True(rt.Ws.Left.Active.View.Current!.IsParent);
            var q = PanelOf(w, "RightPanel").Quick;

            CtrlQ(w);
            Pump.Until(() => q.IsInfoVisible);

            Assert.Empty(q.LoadedPaths);
            Assert.Null(q.Viewer.Path);
            Assert.False(string.IsNullOrEmpty(q.InfoText));
        }

        [AvaloniaFact]
        public void CtrlQ_Again_RestoresList()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b", "r1.txt", "r2.txt", "r3.txt");
            Text(a, "notiz.txt", "x");
            var (w, rt, _) = Open(env, a, b);
            Select(rt, "notiz.txt");
            var right = PanelOf(w, "RightPanel");
            rt.Ws.Right.Active.View.TrySelect("r2.txt");
            rt.Ws.Right.Active.View.Current!.Marked = true;
            string pathBefore = rt.Ws.Right.Active.Path;

            CtrlQ(w);
            WaitText(right.Quick, Path.Combine(a, "notiz.txt"));
            CtrlQ(w);

            AssertListRestored(rt, right, pathBefore, checkMarks: true);
        }

        [AvaloniaFact]
        public void Tab_And_ActivatingInactivePanel_EndQuickView()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b", "r1.txt", "r2.txt");
            Text(a, "notiz.txt", "x");
            var (w, rt, _) = Open(env, a, b);
            Select(rt, "notiz.txt");
            var right = PanelOf(w, "RightPanel");
            rt.Ws.Right.Active.View.TrySelect("r2.txt");
            string pathBefore = rt.Ws.Right.Active.Path;

            // Tab: das andere Panel wird aktiv, die Schnellansicht endet
            CtrlQ(w);
            WaitText(right.Quick, Path.Combine(a, "notiz.txt"));
            Press(w, Key.Tab, PhysicalKey.Tab);
            Assert.Equal(Side.Right, rt.Ws.ActiveSide);
            AssertListRestored(rt, right, pathBefore);
            Assert.True(right.FileList.IsVisible);

            // Maus/Tastatur aktiviert das inaktive Panel (Fokus in dessen Liste, Klick auf Tab oder Pfadleiste fordert ihn an)
            var left = PanelOf(w, "LeftPanel");
            CtrlQ(w);                 // jetzt zeigt das linke Panel die Datei unter dem Cursor des rechten
            Pump.Until(() => rt.Ws.QuickView);
            left.FocusList();
            Pump.Until(() => true);
            Assert.Equal(Side.Left, rt.Ws.ActiveSide);
            Assert.False(rt.Ws.QuickView);
            Assert.False(left.Quick.IsVisible);
            Assert.True(left.FileList.IsVisible);
            Assert.True(left.ListHasFocus);
            Assert.Null(left.Quick.Viewer.Path);
        }

        static void AssertListRestored(AppRuntime rt, FilePanel panel, string pathBefore, bool checkMarks = false)
        {
            Assert.False(rt.Ws.QuickView);
            Assert.False(panel.Quick.IsVisible);
            Assert.True(panel.FileList.IsVisible);
            Assert.Null(panel.Quick.Viewer.Path);       // Ressourcen freigegeben
            PanelTab t = rt.Ws.Right.Active;
            Assert.Equal(pathBefore, t.Path);
            Assert.Equal("r2.txt", t.View.Current!.Entry.Name);
            if (checkMarks) Assert.Equal(new[] { "r2.txt" }, t.View.Visible.Where(i => i.Marked).Select(i => i.Entry.Name));
        }

        [AvaloniaFact]
        public void QuickView_NoFileReadOnUiThread()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            string sub = Directory.CreateDirectory(Path.Combine(a, "sub")).FullName;
            Text(sub, "x.txt", "abc");
            Text(a, "notiz.txt", "Zeile\r\nzwei");
            var (w, rt, p) = Open(env, a, b);
            var q = PanelOf(w, "RightPanel").Quick;
            while (p.FsUiThreadCalls.TryDequeue(out _)) { }   // bis hierher zählt nur die Quickview

            Select(rt, "notiz.txt");
            CtrlQ(w);
            WaitText(q, Path.Combine(a, "notiz.txt"));
            Select(rt, "sub");
            Press(w, Key.Down, PhysicalKey.ArrowDown);       // Cursor von außen gesetzt und einmal bewegt: Ordner und wieder Datei
            Press(w, Key.Up, PhysicalKey.ArrowUp);
            Pump.Until(() => q.IsInfoVisible && q.InfoText.Contains("Dateien: 1"));
            CtrlQ(w);

            Assert.False(p.ReadOnUiThread);
            Assert.Empty(p.FsUiThreadCalls);
        }

        [AvaloniaFact]
        public void FastCursorChange_StaleFolderResult_NeverOverwritesNewer()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            string sub = Directory.CreateDirectory(Path.Combine(a, "dir")).FullName;
            Text(sub, "x.txt", "abc");
            string file = Text(a, "zzz.txt", "Text");
            var (w, rt, _) = Open(env, a, b);
            var q = PanelOf(w, "RightPanel").Quick;
            Select(rt, "dir");

            CtrlQ(w);
            Select(rt, "zzz.txt");
            Press(w, Key.Down, PhysicalKey.ArrowDown);   // bleibt auf der letzten Zeile; löst den Abgleich aus
            WaitText(q, file);
            System.Threading.Thread.Sleep(300);          // ein verspätetes Ordnerergebnis hätte jetzt längst angekommen sein müssen
            Pump.Until(() => true);

            Assert.False(q.IsInfoVisible);
            Assert.True(q.Viewer.IsVisible);
            Assert.Equal(file, q.Viewer.Path);
        }

        [AvaloniaFact]
        public void ContinuationAfterTimer_WhenCancelled_DoesNothing()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), b = env.Folder("b");
            string file = Text(a, "notiz.txt", "Text");
            var (w, rt, _) = Open(env, a, b);
            var q = PanelOf(w, "RightPanel").Quick;
            TimeSpan old = QuickView.Delay;
            QuickView.Delay = TimeSpan.FromMilliseconds(30);
            try
            {
                CtrlQ(w);                            // zeigt die Quickview, folgt dem Cursor (Datei oder Ordner)
                Pump.Until(() => q.LoadedPaths.Count > 0 || q.IsInfoVisible);
                int loaded = q.LoadedPaths.Count;
                q.Follow(file + ".neu", false);      // neues Ziel; der Timer feuert, während der UI-Thread nicht pumpt
                System.Threading.Thread.Sleep(150);  // Fortsetzung steht jetzt in der Warteschlange
                q.Follow(null, false);               // Abbruch: ".." / leer
                Pump.Until(() => q.IsInfoVisible);
                Pump.Until(() => true);

                Assert.Equal(loaded, q.LoadedPaths.Count);     // das veraltete Ziel wurde nie geladen
                Assert.Null(q.Viewer.Path);
                Assert.Equal(L.T("Nichts zum Anzeigen."), q.InfoText);
            }
            finally { QuickView.Delay = old; }
        }

        [AvaloniaFact]
        public void DriveMenu_ChangingActiveSide_EndsQuickView()
        {
            using var env = new TestEnv();
            string a = env.Folder("a"), sys = env.Folder("system");
            Text(a, "notiz.txt", "x");
            char own = char.ToUpperInvariant(env.Data[0]);
            var platform = new FakePlatform { DriveList = [new DriveEntry(sys, "System", DriveKind.Fixed, 5_000_000_000, 10_000_000_000)] };
            var settings = new AppSettings { Language = "de" };
            env.Store.Save(SettingsStore.SettingsFile, settings);
            env.Session(a, a);
            var rt = env.Start(platform);
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            Select(rt, "notiz.txt");
            CtrlQ(w);
            Assert.True(rt.Ws.QuickView);

            Press(w, Key.F2, PhysicalKey.F2, RawInputModifiers.Alt);   // nav.drivesRight setzt die aktive Seite direkt
            DriveMenu? menu = null;
            Pump.Until(() => (menu = w.FindControl<OverlayHost>("Overlays")!.Current as DriveMenu) != null && menu.Entries.Any(e => e.Path == sys));
            w.KeyTextInput(char.ToLowerInvariant(own).ToString());
            Pump.Until(() => menu!.SelectedPath == sys);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Pump.Until(() => rt.Ws.Right.Active.Path == sys && rt.Ws.Right.Active.State == LoadState.Idle);

            Assert.Equal(Side.Right, rt.Ws.ActiveSide);
            Assert.False(rt.Ws.QuickView);
            Assert.True(PanelOf(w, "LeftPanel").FileList.IsVisible);
            Assert.True(PanelOf(w, "RightPanel").FileList.IsVisible);
            Assert.False(PanelOf(w, "LeftPanel").Quick.IsVisible);
            Assert.False(PanelOf(w, "RightPanel").Quick.IsVisible);
        }
    }
}
