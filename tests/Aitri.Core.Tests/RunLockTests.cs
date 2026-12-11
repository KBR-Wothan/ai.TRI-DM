using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>Laufsperre je Job (run.lock) und die Sperre zwischen Prozessen darunter (<see cref="FileLock"/>), samt ihrer Wartedatei.</summary>
    public class RunLockTests : IDisposable
    {
        readonly TempTree _t = new("aitri-runlock-");

        public void Dispose() => _t.Dispose();

        [Fact]
        public void RunLock_SecondTry_Null_FreeAfterDispose()
        {
            string jobDir = _t.P("Jobs/Belege");   // Ordner gibt es noch nicht
            IDisposable? first = RunLock.TryAcquire(jobDir);
            Assert.NotNull(first);
            Assert.True(File.Exists(Path.Combine(jobDir, "run.lock")));
            Assert.Null(RunLock.TryAcquire(jobDir));   // belegt
            Assert.Null(RunLock.TryAcquire(jobDir));
            first!.Dispose();
            first.Dispose();   // zweimal freigeben schadet nicht

            using (IDisposable? again = RunLock.TryAcquire(jobDir))
                Assert.NotNull(again);
            Assert.False(File.Exists(Path.Combine(jobDir, "run.lock.wait")));
            // ein anderer Job hat seine eigene Sperre
            using IDisposable? a = RunLock.TryAcquire(_t.P("Jobs/A"));
            using IDisposable? b = RunLock.TryAcquire(_t.P("Jobs/B"));
            Assert.NotNull(a);
            Assert.NotNull(b);
        }

        [Fact]
        public void FileLock_TryAcquire_CreatesNoWaitFile()
        {
            string p = _t.P("tray");
            using (FileLock.Acquire(p, TimeSpan.FromSeconds(1)))
            {
                var sw = Stopwatch.StartNew();
                Assert.Null(FileLock.TryAcquire(p));   // ein Versuch, kein Warten
                Assert.True(sw.ElapsedMilliseconds < 1000);
                Assert.False(File.Exists(p + ".lock.wait"));
            }
            using (IDisposable? got = FileLock.TryAcquire(p))
            {
                Assert.NotNull(got);
                Assert.True(File.Exists(p + ".lock"));
                Assert.Null(FileLock.TryAcquire(p));
                // auch wer mit Acquire wartet, kommt erst nach der Freigabe dran
                Assert.Throws<IOException>(() => FileLock.Acquire(p, TimeSpan.FromMilliseconds(100)));
            }
            Assert.False(File.Exists(p + ".lock.wait"));
            using (FileLock.Acquire(p, TimeSpan.FromSeconds(1))) { }
        }

        [Fact]
        public void FileLock_StaleWaitFile_AcquireStillFast()
        {
            // eine liegengebliebene Wartedatei (Wartender abgestürzt) bei freier Sperre kostet höchstens die kurze Vortrittspause (5–25 ms) je
            // Anforderung – kein Warten bis zur Zeitgrenze (5 s), kein Warten, bis die Wartedatei verschwindet, und keine Pause, die sich über die
            // Anforderungen aufsummiert. Die Grenze 500 ms liegt weit über der Pause (Spielraum für einen ausgelasteten Rechner) und weit unter 5 s.
            string p = _t.P("daten.json");
            _t.File("daten.json.lock.wait", "");
            var total = Stopwatch.StartNew();
            for (int i = 0; i < 10; i++)
            {
                var sw = Stopwatch.StartNew();
                using (FileLock.Acquire(p, TimeSpan.FromSeconds(5)))
                    Assert.True(sw.ElapsedMilliseconds < 500, $"Durchgang {i}: {sw.ElapsedMilliseconds} ms");
            }
            Assert.True(total.ElapsedMilliseconds < 2500, $"zehn Anforderungen: {total.ElapsedMilliseconds} ms");   // nicht je Anforderung länger
            var sw2 = Stopwatch.StartNew();
            using (IDisposable? h = FileLock.TryAcquire(p))
            {
                Assert.NotNull(h);
                Assert.True(sw2.ElapsedMilliseconds < 500);
            }
        }

        [Fact]
        public async Task FileLock_WaiterRemovesWaitFileAfterAcquire()
        {
            string p = _t.P("daten.json"), wait = p + ".lock.wait";
            IDisposable held = FileLock.Acquire(p, TimeSpan.FromSeconds(1));
            using var acquired = new ManualResetEventSlim();
            Task waiter = Task.Run(() =>
            {
                using (FileLock.Acquire(p, TimeSpan.FromSeconds(10)))
                {
                    acquired.Set();
                    Assert.False(File.Exists(wait));   // wer die Sperre hat, hat seine Wartedatei schon entfernt
                }
            }, TestContext.Current.CancellationToken);

            // der Wartende meldet sich mit der Wartedatei
            var sw = Stopwatch.StartNew();
            while (!File.Exists(wait) && sw.ElapsedMilliseconds < 5000) await Task.Delay(5, TestContext.Current.CancellationToken);
            Assert.True(File.Exists(wait));
            Assert.False(acquired.IsSet);

            held.Dispose();
            await waiter.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(acquired.IsSet);
            Assert.False(File.Exists(wait));
        }
    }
}
