using System;
using System.IO;
using System.Threading;

namespace Aitri
{
    /// <summary>
    /// Sperre zwischen Prozessen über die Datei &lt;path&gt;.lock (FileShare.None). Allgemein verwendbar:
    /// path ist die Datei, die geschützt werden soll (sie muss nicht existieren).
    /// </summary>
    public static class FileLock
    {
        const int RetryMs = 25;

        /// <summary>Wartet bis zu <paramref name="timeout"/> auf die Sperre; danach IOException. Dispose gibt sie frei.</summary>
        public static IDisposable Acquire(string path, TimeSpan timeout)
        {
            string lockPath = path + ".lock";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    var fs = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    return new Handle(fs);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    if (sw.Elapsed >= timeout)
                        throw new IOException(L.T("Sperre nicht erhalten: ") + lockPath, e);   // kann angezeigt werden: übersetzt
                }
                Thread.Sleep(RetryMs / 5 + Random.Shared.Next(RetryMs - RetryMs / 5 + 1));   // 5–25 ms Jitter gegen Unfairness
            }
        }

        sealed class Handle : IDisposable
        {
            FileStream? _fs;
            public Handle(FileStream fs) => _fs = fs;
            public void Dispose() { _fs?.Dispose(); _fs = null; }
        }
    }
}
