using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Reihenfolge beim Speichern der Einstellungsdateien: nie zwei Schreibvorgänge gleichzeitig, nur der neueste Stand je Datei, ein Fehler
    /// hält die Reihe nicht an; das Speichern beim Beenden wartet (begrenzt) auf einen laufenden Schreibvorgang und löst wartende ab.
    /// </summary>
    public sealed class SettingsSaverTests
    {
        static void WaitUntil(Func<bool> done) => Assert.True(SpinWait.SpinUntil(done, 5000), "Bedingung nicht erreicht");

        [Fact]
        public async Task Saver_NewerStateSupersedesQueued_NeverTwoWritesAtOnce()
        {
            var saver = new SettingsSaver();
            var release = new ManualResetEventSlim();
            var written = new ConcurrentQueue<string>();
            int running = 0, most = 0;
            Action Write(string what, bool hold = false) => () =>
            {
                int now = Interlocked.Increment(ref running);
                lock (written) most = Math.Max(most, now);
                if (hold) release.Wait(5000);
                written.Enqueue(what);
                Interlocked.Decrement(ref running);
            };

            Task first = saver.SaveAsync("a", Write("a1", hold: true));
            WaitUntil(() => Volatile.Read(ref running) == 1);             // a1 schreibt gerade
            Task[] queued =
            {
                saver.SaveAsync("a", Write("a2")),                          // wird von a3 abgelöst
                saver.SaveAsync("b", Write("b1")),
                saver.SaveAsync("a", Write("a3")),
            };
            await Task.Delay(100, TestContext.Current.CancellationToken);
            Assert.Empty(written);                                           // b1 wartet, bis a1 fertig ist
            Assert.Equal(1, Volatile.Read(ref running));
            Assert.Equal(4, saver.Pending);                                  // einer schreibt, drei warten
            release.Set();
            await Task.WhenAll(queued);
            await first;
            Assert.Equal(0, saver.Pending);

            string[] order = written.ToArray();
            Assert.Equal(3, order.Length);
            Assert.Equal("a1", order[0]);
            Assert.Contains("b1", order);
            Assert.Contains("a3", order);
            Assert.DoesNotContain("a2", order);
            Assert.Equal(1, most);
        }

        [Fact]
        public async Task Saver_FailureReported_QueueContinues()
        {
            var saver = new SettingsSaver();
            var failures = new List<(string File, Exception Error)>();
            saver.Failed += (file, error) => failures.Add((file, error));
            var release = new ManualResetEventSlim();
            bool started = false, second = false;

            Task failing = saver.SaveAsync("a", () =>
            {
                Volatile.Write(ref started, true);
                release.Wait(5000);
                throw new IOException("gesperrt");
            });
            WaitUntil(() => Volatile.Read(ref started));
            Task next = saver.SaveAsync("b", () => second = true);
            release.Set();
            await Task.WhenAll(failing, next);                               // keiner wirft

            Assert.True(second);
            var (file, error) = Assert.Single(failures);
            Assert.Equal("a", file);
            Assert.IsType<IOException>(error);
        }

        [Fact]
        public async Task Saver_SaveNow_WaitsForWriteInFlight_SupersedesQueued()
        {
            var saver = new SettingsSaver();
            var release = new ManualResetEventSlim();
            var written = new ConcurrentQueue<string>();
            bool started = false;
            Task inFlight = saver.SaveAsync("a", () =>
            {
                Volatile.Write(ref started, true);
                release.Wait(5000);
                written.Enqueue("a1");
            });
            WaitUntil(() => Volatile.Read(ref started));
            Task queued = saver.SaveAsync("a", () => written.Enqueue("a2"));    // älter als der Stand beim Beenden
            _ = Task.Delay(200, TestContext.Current.CancellationToken).ContinueWith(_ => release.Set(), TaskScheduler.Default);

            var sw = Stopwatch.StartNew();
            Assert.True(saver.SaveNow(new (string, Action)[] { ("a", () => written.Enqueue("exit")) }, TimeSpan.FromSeconds(5)));
            Assert.True(sw.ElapsedMilliseconds >= 150, "hat nicht auf den laufenden Schreibvorgang gewartet");
            await Task.WhenAll(inFlight, queued);
            Assert.Equal(new[] { "a1", "exit" }, written.ToArray());
        }

        [Fact]
        public async Task Saver_SaveNow_GivesUpAfterTimeout_OneFailureDoesNotStopTheOthers()
        {
            var saver = new SettingsSaver();
            var release = new ManualResetEventSlim();
            bool started = false, exitWritten = false;
            Task hanging = saver.SaveAsync("a", () =>
            {
                Volatile.Write(ref started, true);
                release.Wait(5000);
            });
            WaitUntil(() => Volatile.Read(ref started));

            var sw = Stopwatch.StartNew();
            Assert.False(saver.SaveNow(new (string, Action)[] { ("b", () => exitWritten = true) }, TimeSpan.FromMilliseconds(200)));
            Assert.InRange(sw.ElapsedMilliseconds, 150, 4000);
            Assert.False(exitWritten);                                       // nie neben einem anderen Schreibvorgang
            release.Set();
            await hanging;

            var written = new List<string>();
            Assert.True(saver.SaveNow(new (string, Action)[]
            {
                ("a", () => throw new IOException("gesperrt")),
                ("b", () => written.Add("b")),
            }, TimeSpan.FromSeconds(5)));
            Assert.Equal(new[] { "b" }, written);
        }
    }
}
