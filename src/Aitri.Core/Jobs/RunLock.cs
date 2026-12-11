using System;
using System.IO;

namespace Aitri
{
    /// <summary>
    /// Je Job läuft höchstens ein Lauf, über alle Prozesse (Konzept 5.1 „Laufsperre“): Sperrdatei &lt;Job-Ordner&gt;\run.lock über
    /// <see cref="FileLock.TryAcquire"/>. Wer sie nicht bekommt, wartet nicht – der Job läuft schon.
    /// </summary>
    public static class RunLock
    {
        /// <summary>Sperrpfad im Job-Ordner (FileLock hängt „.lock“ an).</summary>
        public const string LockName = @"run";

        /// <summary>Die Laufsperre des Jobs in <paramref name="jobDir"/> (der Ordner wird bei Bedarf angelegt); null = belegt. Dispose gibt sie frei.</summary>
        public static IDisposable? TryAcquire(string jobDir)
        {
            Directory.CreateDirectory(jobDir);
            return FileLock.TryAcquire(Path.Combine(jobDir, LockName));
        }
    }
}
