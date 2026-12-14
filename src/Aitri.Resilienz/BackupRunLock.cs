using System;
using System.IO;
using System.Threading;

namespace Aitri.Resilienz
{
    /// <summary>
    /// Nur ein Sicherungslauf gleichzeitig je Windows-Benutzer – über Oberfläche und --cli job hinweg. Die Sperre ist die
    /// Datei &lt;DataDir&gt;\sicherung.lock, exklusiv geöffnet (FileShare.None), solange der Lauf dauert; der Datenordner
    /// gehört dem Benutzer, also sehen alle seine Prozesse dieselbe Datei. Endet der Prozess (auch durch einen Absturz),
    /// gibt Windows die Sperre frei. Die Datei selbst bleibt liegen und ist leer.
    /// </summary>
    public static class BackupRunLock
    {
        /// <summary>IsHeld öffnet die Datei zum Prüfen für einen Augenblick. Damit ein Lauf, der genau dann beginnt, nicht
        /// fälschlich „läuft bereits“ meldet, versucht TryAcquire es so oft erneut, im Abstand von RetryDelayMs.
        /// (Gemessen: Eine Prüfschleife ohne Pause ließ 9 von 2000 einzelnen Versuchen scheitern.)</summary>
        internal static int Retries = 3, RetryDelayMs = 100;

        static string FilePath { get { return Path.Combine(BackupPaths.DataDir, "sicherung.lock"); } }

        /// <summary>Holt die Sperre; Dispose gibt sie wieder frei. null, wenn ein anderer Lauf sie hält – auch einer im
        /// selben Prozess. Legt den Datenordner an, falls er fehlt.</summary>
        public static IDisposable TryAcquire()
        {
            for (int i = 0; ; i++)
            {
                var f = TryOpen();
                if (f != null || i >= Retries) return f;
                Thread.Sleep(RetryDelayMs);
            }
        }

        /// <summary>Hält gerade ein Lauf die Sperre? Nur eine Momentaufnahme mit einem einzigen Versuch: Prüfen zwei
        /// gleichzeitig, kann eine Prüfung kurz „gehalten“ sehen (dann wartet der Aufrufer nur länger). Wer laufen will,
        /// nimmt TryAcquire.</summary>
        public static bool IsHeld()
        {
            using (var f = TryOpen()) return f == null;
        }

        static FileStream TryOpen()
        {
            string path = FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) == 32 || (ex.HResult & 0xFFFF) == 33)
            {
                // ERROR_SHARING_VIOLATION / ERROR_LOCK_VIOLATION: ein anderer Lauf (oder eine Prüfung) hält sie
                return null;
            }
        }
    }
}
