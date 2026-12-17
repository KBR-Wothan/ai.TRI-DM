using System;
using System.Diagnostics;
using System.Threading;
using Xunit;

namespace Aitri.Platform.Windows.Tests
{
    /// <summary>
    /// Laufwerksmeldungen unter Windows (<see cref="WinVolumeWatcher"/>, Spec 4.11): die Maske einer Meldung wird zu Wurzeln; Start und Stop
    /// legen Thread und unsichtbares Fenster an bzw. beenden sie. Es wird kein Laufwerk angesteckt (keine echten Wechseldatenträger).
    /// </summary>
    public class VolumeWatcherTests
    {
        [Fact]
        public void Roots_UnitMask_ToLetters()
        {
            Assert.Equal([@"E:\"], WinVolumeWatcher.Roots(1u << 4));
            Assert.Equal([@"A:\", @"C:\"], WinVolumeWatcher.Roots(0b101));
            Assert.Equal([@"Z:\"], WinVolumeWatcher.Roots(1u << 25));
            Assert.Empty(WinVolumeWatcher.Roots(0));
            // Bits über Z: gibt es nicht
            Assert.Empty(WinVolumeWatcher.Roots(1u << 26));
        }

        [Fact]
        public void Watcher_StartStop_ThreadEnds()
        {
            using var w = new WinVolumeWatcher();
            Assert.False(w.IsRunning);
            w.Start();
            Assert.True(w.IsRunning);
            w.Start();   // zweimal: unschädlich
            Assert.True(w.IsRunning);
            w.Stop();
            Until(() => !w.IsRunning);
            // nach Stop wieder startbar, Stop zweimal unschädlich
            w.Start();
            Assert.True(w.IsRunning);
            w.Stop();
            w.Stop();
            Until(() => !w.IsRunning);
        }

        static void Until(Func<bool> done)
        {
            var sw = Stopwatch.StartNew();
            while (!done())
            {
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), "Bedingung nicht erreicht");
                Thread.Sleep(10);
            }
        }
    }
}
