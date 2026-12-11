using System;
using System.IO;
using System.Security;
using System.Text.RegularExpressions;

namespace Aitri
{
    /// <summary>
    /// Arbeitsordner der Hilfsprozesse (<see cref="IProcessLauncher.CreateWorkDir"/>): Name <c>aitri-&lt;guid&gt;</c> im Temp-Ordner, Löschen
    /// durch den Aufrufer, Aufräumen liegengebliebener Ordner (Absturz). Plattformneutral; die Bezeichnung für abgeschottete Prozesse setzt
    /// der Launcher der Plattform.
    /// </summary>
    public static class WorkDirs
    {
        /// <summary>Anfang jedes Arbeitsordners.</summary>
        public const string Prefix = @"aitri-";

        /// <summary>So alt ist ein liegengebliebener Arbeitsordner mindestens, bevor er aufgeräumt wird (kein Hilfsprozess läuft so lange).</summary>
        public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(24);

        /// <summary>
        /// Genau die Namen, die ai.TRI anlegt: <c>aitri-</c> und 32 Hex-Ziffern (GUID), auch <c>aitri-ocr-</c> davor (Zwischenstand der
        /// Texterkennung). Andere Ordner mit „aitri-“ am Anfang (etwa Bau- und Testordner) zählen nicht.
        /// </summary>
        static readonly Regex Name = new(@"\Aaitri-(ocr-)?[0-9a-f]{32}\z", RegexOptions.CultureInvariant);

        /// <summary>Name eines neuen Arbeitsordners.</summary>
        public static string NewName() => Prefix + Guid.NewGuid().ToString(@"N");

        /// <summary>Ist <paramref name="name"/> der Name eines Arbeitsordners, wie ai.TRI ihn anlegt?</summary>
        public static bool IsWorkDirName(string name) => Name.IsMatch(name);

        /// <summary>
        /// Löscht in <paramref name="root"/> die Arbeitsordner (<see cref="IsWorkDirName"/>, keine Verknüpfungen), die vor mehr als
        /// <see cref="StaleAfter"/> angelegt und zuletzt geändert wurden. So gut es geht: was sich nicht löschen lässt, bleibt; wirft nie.
        /// </summary>
        public static void RemoveStale(string root, DateTime nowUtc)
        {
            try
            {
                foreach (string dir in Directory.EnumerateDirectories(root, Prefix + @"*"))
                {
                    try
                    {
                        var info = new DirectoryInfo(dir);
                        if (!IsWorkDirName(info.Name) || (info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        DateTime newest = info.CreationTimeUtc > info.LastWriteTimeUtc ? info.CreationTimeUtc : info.LastWriteTimeUtc;
                        if (nowUtc - newest >= StaleAfter) Delete(dir);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException) { }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException or ArgumentException) { }
        }

        /// <summary>
        /// Löscht einen Arbeitsordner mit allem darin, auch schreibgeschützte Dateien (die ein Hilfsprozess so hinterlassen haben kann);
        /// Verknüpfungen darin werden entfernt, nie verfolgt. True, wenn er danach nicht mehr da ist; wirft nie.
        /// </summary>
        public static bool Delete(string dir)
        {
            try
            {
                Directory.Delete(dir, recursive: true);
                return true;
            }
            catch (DirectoryNotFoundException) { return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException) { }
            try
            {
                ClearReadOnly(new DirectoryInfo(dir));
                Directory.Delete(dir, recursive: true);
                return true;
            }
            catch (DirectoryNotFoundException) { return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
            {
                return !Directory.Exists(dir);
            }
        }

        /// <summary>Nimmt „schreibgeschützt“ von allen Einträgen darunter, ohne Verknüpfungen zu folgen oder sie zu ändern.</summary>
        static void ClearReadOnly(DirectoryInfo dir)
        {
            foreach (FileSystemInfo entry in dir.EnumerateFileSystemInfos())
            {
                FileAttributes a = entry.Attributes;
                if ((a & FileAttributes.ReparsePoint) != 0) continue;
                if ((a & FileAttributes.ReadOnly) != 0) entry.Attributes = a & ~FileAttributes.ReadOnly;
                if (entry is DirectoryInfo sub) ClearReadOnly(sub);
            }
        }
    }
}
