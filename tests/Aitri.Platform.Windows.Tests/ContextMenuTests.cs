using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Platform.Windows.Tests
{
    /// <summary>
    /// Das Windows-Kontextmenü („Weitere Optionen (Windows)“) ohne Anzeige: aufgebaut für eine echte Datei (unabhängig von den installierten
    /// Erweiterungen zählt nur, dass es Einträge gibt), abgebrochen über den Token; ein hängender Aufbau endet nach 5 s mit TimedOut, ohne dass
    /// der Aufrufer wartet, und der aufgegebene Faden zeigt und führt danach nichts aus.
    /// </summary>
    public class ContextMenuTests
    {
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        /// <summary>
        /// Baut das Menü über den Testhaken auf, ohne es zu zeigen, und bricht dann über den Token ab: liefert, was gebaut wurde. Prüft das
        /// Ergebnis (Dismissed), dass nichts gezeigt wurde und dass der Faden aufräumt und endet.
        /// </summary>
        static async Task<WinContextMenu.BuildInfo> BuildOnly(string[] paths, SystemMenuOptions options)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            WinContextMenu.BuildInfo? info = null;
            bool shown = false;
            using var exited = new ManualResetEventSlim();
            var hooks = new WinContextMenu.TestHooks
            {
                Built = b =>
                {
                    info = b;
                    cts.Cancel();   // statt einer Wahl: abbrechen
                },
                Showing = () => shown = true,
                Exited = exited.Set,
            };

            SystemMenuResult result = await WinContextMenu.ShowAsync(paths, 0, 0, 0, options, cts.Token, hooks).WaitAsync(TimeSpan.FromSeconds(30), Ct);

            Assert.Equal(SystemMenuResult.Dismissed, result);
            Assert.False(shown);
            Assert.True(exited.Wait(TimeSpan.FromSeconds(10), Ct), "der Faden räumt auf und endet");
            Assert.NotNull(info);
            return info.Value;
        }

        [Fact]
        public async Task ContextMenu_BuildsForTempFile_ContainsItems_Cancelled()
        {
            using var t = new TempDir();
            string file = t.P("R-1043.txt");
            File.WriteAllText(file, "Rechnung");

            WinContextMenu.BuildInfo info = await BuildOnly([file], SystemMenuOptions.None);

            Assert.True(info.Items > 0, "Einträge: " + info.Items);
            Assert.False(info.Background);
            Assert.Equal(WinContextMenu.CMF_NORMAL | WinContextMenu.CMF_EXPLORE, info.Flags);   // eigenes Menü und Tastatur: ohne erweiterte Einträge
            Assert.True(File.Exists(file));   // nichts ausgeführt
        }

        /// <summary>Umschalt+Rechtsklick: QueryContextMenu bekommt zusätzlich CMF_EXTENDEDVERBS.</summary>
        [Fact]
        public async Task ContextMenu_ExtendedVerbs_PassesExtendedFlag()
        {
            using var t = new TempDir();
            string file = t.P("Notiz.txt");
            File.WriteAllText(file, "x");

            WinContextMenu.BuildInfo info = await BuildOnly([file], SystemMenuOptions.ExtendedVerbs);

            Assert.True(info.Items > 0);
            Assert.Equal(WinContextMenu.CMF_NORMAL | WinContextMenu.CMF_EXPLORE | WinContextMenu.CMF_EXTENDEDVERBS, info.Flags);
        }

        /// <summary>
        /// Freie Fläche: gebaut wird das Menü der freien Fläche des Ordners (CreateViewObject), nicht das des Ordners als Eintrag – das hätte
        /// „Löschen“ für den Ordner, in dem man steht. Auch mit Umschalt (erweiterte Einträge).
        /// </summary>
        [Fact]
        public async Task ContextMenu_EmptyArea_BuildsFolderBackgroundMenu()
        {
            using var t = new TempDir();
            File.WriteAllText(t.P("R-1043.txt"), "Rechnung");

            WinContextMenu.BuildInfo info = await BuildOnly([t.Path], SystemMenuOptions.Background);
            Assert.True(info.Background);
            Assert.True(info.Items > 0, "Einträge: " + info.Items);

            info = await BuildOnly([t.Path], SystemMenuOptions.Background | SystemMenuOptions.ExtendedVerbs);
            Assert.True(info.Background);
            Assert.Equal(WinContextMenu.CMF_NORMAL | WinContextMenu.CMF_EXPLORE | WinContextMenu.CMF_EXTENDEDVERBS, info.Flags);
            Assert.True(Directory.Exists(t.Path));   // nichts ausgeführt
        }

        [Fact]
        public async Task ContextMenu_EmptyArea_MissingFolder_Unavailable()
        {
            using var t = new TempDir();
            SystemMenuResult r = await WinContextMenu.ShowAsync([t.P("fehlt")], 0, 0, 0, SystemMenuOptions.Background, Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);
            Assert.Equal(SystemMenuResult.Unavailable, r);
        }

        /// <summary>
        /// Nach dem Menü wird das Hauptfenster nur wieder aktiv, wenn der Nutzer nicht in ein anderes Programm gewechselt ist: vorn ist niemand,
        /// das Menüfenster oder ein Fenster dieses Prozesses. Ohne Besitzer nie.
        /// </summary>
        [Fact]
        public void ContextMenu_Reactivate_OnlyIfNoOtherApplicationInFront()
        {
            nint owner = 1234;
            var menuWindow = (IntPtr)5678;
            Assert.True(WinContextMenu.ShouldReactivate(owner, IntPtr.Zero, menuWindow));
            Assert.True(WinContextMenu.ShouldReactivate(owner, menuWindow, menuWindow));
            Assert.False(WinContextMenu.ShouldReactivate(0, IntPtr.Zero, menuWindow));

            // ein Fenster eines anderen Prozesses (die Taskleiste gehört dem Explorer): nicht zurückholen
            IntPtr shellTray = FindWindow(@"Shell_TrayWnd", null);
            if (shellTray != IntPtr.Zero) Assert.False(WinContextMenu.ShouldReactivate(owner, shellTray, menuWindow));

            // ein Fenster dieses Prozesses: zurückholen
            IntPtr own = IntPtr.Zero;
            bool reactivate = false;
            var thread = new Thread(() =>
            {
                own = CreateWindowEx(0, @"STATIC", string.Empty, 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                reactivate = WinContextMenu.ShouldReactivate(owner, own, menuWindow);
                if (own != IntPtr.Zero) DestroyWindow(own);
            });
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
            Assert.NotEqual(IntPtr.Zero, own);
            Assert.True(reactivate);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr FindWindow(string? className, string? title);
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int w, int h,
            IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool DestroyWindow(IntPtr hwnd);

        [Fact]
        public async Task ContextMenu_MissingFile_Unavailable_NoPaths_Unavailable()
        {
            using var t = new TempDir();
            using var exited = new ManualResetEventSlim();
            SystemMenuResult missing = await WinContextMenu.ShowAsync([t.P("fehlt.txt")], 0, 0, 0, SystemMenuOptions.None, Ct, new WinContextMenu.TestHooks { Exited = exited.Set })
                .WaitAsync(TimeSpan.FromSeconds(30), Ct);
            Assert.Equal(SystemMenuResult.Unavailable, missing);
            Assert.True(exited.Wait(TimeSpan.FromSeconds(10), Ct));
            Assert.Equal(SystemMenuResult.Unavailable, await WinContextMenu.ShowAsync([], 0, 0, 0, SystemMenuOptions.None, Ct));
        }

        [Fact]
        public async Task ContextMenu_HangingBuild_TimesOutAfter5s_UiFree()
        {
            using var t = new TempDir();
            string file = t.P("Notiz.txt");
            File.WriteAllText(file, "x");
            using var hang = new ManualResetEventSlim();
            using var exited = new ManualResetEventSlim();
            bool built = false, shown = false;
            var hooks = new WinContextMenu.TestHooks
            {
                BeforeBuild = () => hang.Wait(TimeSpan.FromSeconds(30)),   // wie eine Erweiterung, die nicht antwortet
                Built = _ => built = true,
                Showing = () => shown = true,
                Exited = exited.Set,
            };

            var sw = Stopwatch.StartNew();
            Task<SystemMenuResult> call = WinContextMenu.ShowAsync([file], 0, 0, 0, SystemMenuOptions.None, Ct, hooks);
            TimeSpan returned = sw.Elapsed;
            Assert.False(call.IsCompleted);
            Assert.True(returned < TimeSpan.FromSeconds(1), "der Aufrufer wartet nicht: " + returned);

            SystemMenuResult result = await call.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            TimeSpan took = sw.Elapsed;
            Assert.Equal(SystemMenuResult.TimedOut, result);
            Assert.InRange(took, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(6));

            // der aufgegebene Faden hängt weiter; kommt er los, baut er nichts mehr auf, zeigt nichts und räumt nur auf
            Assert.False(exited.IsSet);
            hang.Set();
            Assert.True(exited.Wait(TimeSpan.FromSeconds(10), Ct));
            Assert.False(built);
            Assert.False(shown);
        }
    }
}
