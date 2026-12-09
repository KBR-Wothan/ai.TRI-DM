using System;
using System.IO;

namespace ToxArchiv
{
    /// <summary>
    /// Nur ein Sicherungslauf gleichzeitig je Windows-Benutzer – über Oberfläche und --cli job hinweg. Die Sperre ist die
    /// Datei &lt;DataDir&gt;\sicherung.lock, exklusiv geöffnet (FileShare.None), solange der Lauf dauert; der Datenordner
    /// gehört dem Benutzer, also sehen alle seine Prozesse dieselbe Datei. Endet der Prozess (auch durch einen Absturz),
    /// gibt Windows die Sperre frei. Die Datei selbst bleibt liegen und ist leer.
    /// </summary>
    public static class RunLock
    {
        static string FilePath { get { return Path.Combine(BackupPaths.DataDir, "sicherung.lock"); } }

        /// <summary>Holt die Sperre; Dispose gibt sie wieder frei. null, wenn ein anderer Lauf sie hält – auch einer im
        /// selben Prozess.</summary>
        public static IDisposable TryAcquire()
        {
            try
            {
                return new FileStream(FilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) == 32 || (ex.HResult & 0xFFFF) == 33)
            {
                // ERROR_SHARING_VIOLATION / ERROR_LOCK_VIOLATION: ein anderer Lauf hält die Sperre
                return null;
            }
        }

        /// <summary>Hält gerade ein Lauf die Sperre? (Nur eine Momentaufnahme: Wer laufen will, nimmt TryAcquire.)</summary>
        public static bool IsHeld()
        {
            using (var l = TryAcquire()) return l == null;
        }
    }
}
