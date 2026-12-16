using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Aitri
{
    /// <summary>
    /// Autostart des Infobereichs bei der Anmeldung (Konzept 5.1; Hauptkonzept 2: eine vom Nutzer eingeschaltete, sichtbare und entfernbare
    /// Ausnahme von „keine Einträge außerhalb des Einstellungsortes“). Ein Eintrag je Einstellungsort über die Plattform
    /// (<see cref="ISystemIntegration"/>; Windows: <c>HKCU\…\Run</c>): Name „ai.TRI (&lt;8 Hex-Ziffern aus SHA-256 des Einstellungsortes&gt;)“,
    /// Wert <c>"&lt;exe&gt;" --tray --autostart</c>. Es gibt ihn nur, wenn der Nutzer ihn will (Einstellung „Infobereich beim Anmelden
    /// starten“) und ein Job einen Zeitplan hat (oder beim Anstecken sichert); geprüft beim Speichern der Einstellungen und jedes Jobs – sonst wird er entfernt.
    /// </summary>
    public static class AutostartPolicy
    {
        /// <summary>Die Schalter des Infobereich-Prozesses: <c>--tray</c>, beim Anmelden zusätzlich <c>--autostart</c>.</summary>
        public const string TrayOption = @"--tray", AutostartOption = @"--autostart";

        /// <summary>
        /// Name des Eintrags für einen Einstellungsort: „ai.TRI (“ + 8 Hex-Ziffern aus SHA-256 über den Ort (vollständiger Pfad ohne Trennzeichen am
        /// Ende; unter Windows und macOS ohne Groß-/Kleinschreibung) + „)“. Derselbe Ort ergibt immer denselben Namen, der Pfad steht nicht darin.
        /// </summary>
        public static string EntryName(string settingsDir)
        {
            ArgumentException.ThrowIfNullOrEmpty(settingsDir);
            string place = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settingsDir));
            if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) place = place.ToUpperInvariant();
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(place));
            return @"ai.TRI (" + Convert.ToHexString(hash, 0, 4).ToLowerInvariant() + @")";
        }

        /// <summary>Der Wert des Eintrags: die exe in Anführungszeichen, dann <c>--tray --autostart</c>.</summary>
        public static string CommandLine(string exePath)
        {
            ArgumentException.ThrowIfNullOrEmpty(exePath);
            return '"' + exePath + '"' + ' ' + TrayOption + ' ' + AutostartOption;
        }

        /// <summary>
        /// Soll es den Eintrag geben? Nur, wenn der Nutzer ihn will und mindestens ein Job einen Zeitplan hat (auch „beim Anmelden“) oder beim
        /// Anstecken eines Laufwerks sichert (dafür muss der Infobereich laufen).
        /// </summary>
        public static bool ShouldExist(bool userWants, IReadOnlyList<JobDefinition> jobs)
        {
            ArgumentNullException.ThrowIfNull(jobs);
            return userWants && jobs.Any(j => j?.Schedule is { Kind: not ScheduleKind.Off } || j is BackupJobDefinition { RunOnDriveArrival: true });
        }

        /// <summary>
        /// Legt den Eintrag des Einstellungsorts an bzw. setzt ihn auf <paramref name="exePath"/> (<paramref name="shouldExist"/>) oder entfernt
        /// ihn; fehlt er schon, wird nichts geschrieben. Andere Einträge (andere Orte, andere Programme) bleiben unberührt. Fehler der Plattform
        /// (<see cref="FsException"/>) gehen an den Aufrufer. Nicht auf dem UI-Thread.
        /// </summary>
        public static void Apply(ISystemIntegration s, string settingsDir, string exePath, bool shouldExist)
        {
            ArgumentNullException.ThrowIfNull(s);
            string name = EntryName(settingsDir);
            if (shouldExist) s.SetAutostart(name, CommandLine(exePath));
            else if (s.GetAutostart(name)) s.SetAutostart(name, null);
        }

        /// <summary>
        /// Hinweis beim Einschalten, wenn die exe auf einem Netzlaufwerk oder Wechseldatenträger liegt – das Laufwerk ist bei der Anmeldung
        /// evtl. noch nicht verbunden; empfohlen wird ein lokaler Programmordner. Sonst null. Fragt das Dateisystem (Laufwerksliste): nicht auf
        /// dem UI-Thread.
        /// </summary>
        public static string? LocationHint(IFileSystem fs, string exePath)
        {
            ArgumentNullException.ThrowIfNull(fs);
            ArgumentException.ThrowIfNullOrEmpty(exePath);
            DriveKind? kind;
            try
            {
                kind = fs.IsNetwork(exePath) ? DriveKind.Network : DriveOf(fs, exePath);
            }
            catch (FsException)
            {
                return null;   // nicht zu entscheiden: kein Hinweis
            }
            return kind switch
            {
                DriveKind.Network => L.T("ai.TRI liegt auf einem Netzlaufwerk – das ist bei der Anmeldung womöglich noch nicht verbunden, und der Infobereich startet dann nicht. Besser: ai.TRI in einen lokalen Programmordner legen."),
                DriveKind.Removable => L.T("ai.TRI liegt auf einem Wechseldatenträger – der ist bei der Anmeldung womöglich nicht eingesteckt, und der Infobereich startet dann nicht. Besser: ai.TRI in einen lokalen Programmordner legen."),
                _ => null,
            };
        }

        /// <summary>Die Art des Laufwerks, auf dem der Pfad liegt (aus der Laufwerksliste); null, wenn es dort nicht steht.</summary>
        static DriveKind? DriveOf(IFileSystem fs, string path)
        {
            string root = FsPath.Root(FsPath.AnchorDrive(path));
            if (root.Length == 0) return null;
            foreach (DriveEntry d in fs.Drives())
                if (fs.NameComparer.Equals(FsPath.Normalize(d.Root), FsPath.Normalize(root))) return d.Kind;
            return null;
        }
    }
}
