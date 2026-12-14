using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>Sperre „ein Lauf je Benutzer“ (&lt;DataDir&gt;\sicherung.lock).</summary>
    [Collection("BackupPaths")]
    public class RunLockTests : IDisposable
    {
        readonly TestDir dir = new TestDir();

        public RunLockTests()
        {
            BackupPaths.DataDirOverride = Path.Combine(dir.Path, "neu", "daten");   // gibt es noch nicht
        }

        public void Dispose()
        {
            BackupPaths.DataDirOverride = TestData.Default;
            dir.Dispose();
        }

        [Fact]
        public void TryAcquire_CreatesDataDir_OthersSeeItHeld_FreeAfterDispose()
        {
            string data = BackupPaths.DataDirOverride;
            Assert.False(Directory.Exists(data));
            using (var held = BackupRunLock.TryAcquire())
            {
                Assert.NotNull(held);
                Assert.True(File.Exists(Path.Combine(data, "sicherung.lock")));
                bool seen = false;
                var t = new Thread(() => seen = BackupRunLock.IsHeld());
                t.Start();
                t.Join();
                Assert.True(seen);                                  // ein anderer Thread sieht die Sperre
                Assert.Null(BackupRunLock.TryAcquire());                  // nur einmal, auch im selben Prozess
            }
            Assert.False(BackupRunLock.IsHeld());
            using (var again = BackupRunLock.TryAcquire()) Assert.NotNull(again);
        }

        // R21: Die Oberfläche fragt IsHeld immer wieder ab. Eine solche Prüfung öffnet die Datei kurz – ein Lauf, der genau
        // dann beginnt, darf deshalb nicht „läuft bereits“ melden.
        [Fact]
        public void IsHeldProbedInTightLoop_TryAcquireStillSucceeds()
        {
            int stop = 0;
            long probes = 0;
            var t = new Thread(() =>
            {
                while (Volatile.Read(ref stop) == 0)
                {
                    BackupRunLock.IsHeld();
                    Interlocked.Increment(ref probes);
                }
            });
            t.Start();
            int acquired = 0;
            try
            {
                var wait = Stopwatch.StartNew();
                while (Interlocked.Read(ref probes) == 0 && wait.ElapsedMilliseconds < 5000) Thread.Yield();
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 1500)
                {
                    using (var l = BackupRunLock.TryAcquire()) Assert.NotNull(l);
                    acquired++;
                }
            }
            finally
            {
                Volatile.Write(ref stop, 1);
                t.Join();
            }
            Assert.True(acquired > 50, "nur " + acquired + " Läufe");
            Assert.True(Interlocked.Read(ref probes) > 100, "nur " + probes + " Prüfungen");
        }
    }
}
