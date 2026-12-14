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

        [Fact]
        public async Task ContextMenu_BuildsForTempFile_ContainsItems_Cancelled()
        {
            using var t = new TempDir();
            string file = t.P("R-1043.txt");
            File.WriteAllText(file, "Rechnung");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            int items = -1;
            bool shown = false;
            using var exited = new ManualResetEventSlim();
            var hooks = new WinContextMenu.TestHooks
            {
                Built = n =>
                {
                    items = n;
                    cts.Cancel();   // statt einer Wahl: abbrechen
                },
                Showing = () => shown = true,
                Exited = exited.Set,
            };

            SystemMenuResult result = await WinContextMenu.ShowAsync([file], 0, 0, 0, cts.Token, hooks).WaitAsync(TimeSpan.FromSeconds(30), Ct);

            Assert.Equal(SystemMenuResult.Dismissed, result);
            Assert.True(items > 0, "Einträge: " + items);
            Assert.False(shown);
            Assert.True(exited.Wait(TimeSpan.FromSeconds(10), Ct), "der Faden räumt auf und endet");
            Assert.True(File.Exists(file));   // nichts ausgeführt
        }

        [Fact]
        public async Task ContextMenu_MissingFile_Unavailable_NoPaths_Unavailable()
        {
            using var t = new TempDir();
            using var exited = new ManualResetEventSlim();
            SystemMenuResult missing = await WinContextMenu.ShowAsync([t.P("fehlt.txt")], 0, 0, 0, Ct, new WinContextMenu.TestHooks { Exited = exited.Set })
                .WaitAsync(TimeSpan.FromSeconds(30), Ct);
            Assert.Equal(SystemMenuResult.Unavailable, missing);
            Assert.True(exited.Wait(TimeSpan.FromSeconds(10), Ct));
            Assert.Equal(SystemMenuResult.Unavailable, await WinContextMenu.ShowAsync([], 0, 0, 0, Ct));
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
            Task<SystemMenuResult> call = WinContextMenu.ShowAsync([file], 0, 0, 0, Ct, hooks);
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
