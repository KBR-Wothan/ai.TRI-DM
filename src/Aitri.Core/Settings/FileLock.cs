using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Aitri
{
    /// <summary>
    /// Sperre zwischen Prozessen über die Datei &lt;path&gt;.lock (FileShare.None). Allgemein verwendbar:
    /// path ist die Datei, die geschützt werden soll (sie muss nicht existieren).
    /// <para>Vortritt für Wartende: Wer warten muss, legt &lt;path&gt;.lock.wait an (und entfernt es, sobald er die Sperre hat). Wer die
    /// Sperre eben (vor weniger als 25 ms) selbst freigegeben hat und diese Datei sieht, wartet vor dem nächsten Versuch kurz. Sonst nähme
    /// ein Schreiber in schneller Folge die Sperre immer gleich wieder, und ein anderer, der in 5–25-ms-Abständen nachfragt, bekäme sie bei
    /// langsamem Datenträger nicht innerhalb seiner Wartezeit – sein Eintrag ginge verloren. Ohne Wartende kostet das nichts.</para>
    /// </summary>
    public static class FileLock
    {
        const int RetryMs = 25;

        /// <summary>Wann dieser Prozess eine Sperre zuletzt freigegeben hat (Stopwatch-Zeitstempel je Sperrdatei).</summary>
        static readonly ConcurrentDictionary<string, long> ReleasedAt = new(StringComparer.Ordinal);

        /// <summary>Wartet bis zu <paramref name="timeout"/> auf die Sperre; danach IOException. Dispose gibt sie frei.</summary>
        public static IDisposable Acquire(string path, TimeSpan timeout)
        {
            string lockPath = path + ".lock", waitPath = lockPath + @".wait";
            // eben selbst freigegeben und jemand wartet: ihm den Vortritt lassen
            if (ReleasedAt.TryGetValue(lockPath, out long released) && Stopwatch.GetElapsedTime(released).TotalMilliseconds < RetryMs
                && File.Exists(waitPath))
                Thread.Sleep(Jitter());
            bool waiting = false;
            var sw = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    var fs = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    if (waiting) Quietly(() => File.Delete(waitPath));   // wartet noch ein anderer, legt er sie gleich wieder an
                    return new Handle(fs, lockPath);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    if (sw.Elapsed >= timeout)
                    {
                        if (waiting) Quietly(() => File.Delete(waitPath));
                        throw new IOException(L.T("Sperre nicht erhalten: ") + lockPath, e);   // kann angezeigt werden: übersetzt
                    }
                }
                if (!waiting || !File.Exists(waitPath))
                {
                    waiting = true;
                    Quietly(() => new FileStream(waitPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete).Dispose());
                }
                Thread.Sleep(Jitter());
            }
        }

        /// <summary>
        /// Ein einziger Versuch auf &lt;path&gt;.lock, ohne zu warten und ohne &lt;path&gt;.lock.wait anzulegen: für Sperren, bei denen „belegt“
        /// eine Antwort ist und kein Grund zu warten (ein Lauf je Job, eine Infobereich-Instanz). Null = belegt (oder kein Zugriff auf die
        /// Sperrdatei). Fehlt der Ordner: DirectoryNotFoundException. Dispose gibt die Sperre frei.
        /// </summary>
        public static IDisposable? TryAcquire(string path)
        {
            string lockPath = path + @".lock";
            try
            {
                return new Handle(new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None), lockPath);
            }
            catch (Exception e) when ((e is IOException && e is not DirectoryNotFoundException) || e is UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>5–25 ms, zufällig (gegen Gleichtakt mehrerer Wartender).</summary>
        static int Jitter() => RetryMs / 5 + Random.Shared.Next(RetryMs - RetryMs / 5 + 1);

        /// <summary>Die Markierung „jemand wartet“ ist nur ein Hinweis: scheitert sie (Rechte, gerade gelöscht), geht es ohne weiter.</summary>
        static void Quietly(Action a)
        {
            try { a(); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }

        sealed class Handle(FileStream fs, string lockPath) : IDisposable
        {
            FileStream? _fs = fs;

            public void Dispose()
            {
                if (_fs == null) return;
                _fs.Dispose();
                _fs = null;
                ReleasedAt[lockPath] = Stopwatch.GetTimestamp();
            }
        }
    }
}
