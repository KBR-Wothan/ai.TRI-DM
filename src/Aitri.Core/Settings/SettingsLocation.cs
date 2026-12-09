using System;
using System.IO;

namespace Aitri
{
    /// <summary>Wo die Einstellungen liegen: Ordner, ob portabel, ob gespeichert werden kann, und ein Hinweis für den Start (sonst null).</summary>
    public sealed record SettingsPlace(string Dir, bool Portable, bool CanSave, string? Warning);

    public static class SettingsLocation
    {
        public const string PortableFolder = "Einstellungen";
        public const string AppFolder = "AI.tri";
        public const string PortableMarker = "portable.txt";

        /// <summary>
        /// Bestimmt den Einstellungsordner: "&lt;exe-Ordner&gt;\Einstellungen", wenn dort geschrieben werden kann, sonst "&lt;appDataRoot&gt;\AI.tri".
        /// Liegt portable.txt neben der exe, gilt nur der exe-Ordner; ist er nicht beschreibbar, wird nicht gespeichert (mit Hinweis).
        /// <paramref name="canWrite"/> bekommt den Ordner, in dem gespeichert werden soll, und prüft, ob man ihn anlegen/beschreiben kann.
        /// </summary>
        public static SettingsPlace Resolve(string exeDir, string appDataRoot, Func<string, bool> canWrite)
        {
            string portableDir = Path.Combine(exeDir, PortableFolder);
            bool forced = File.Exists(Path.Combine(exeDir, PortableMarker));

            if (canWrite(portableDir)) return new SettingsPlace(portableDir, true, true, null);
            if (forced)
                return new SettingsPlace(portableDir, true, false,
                    L.F("Der Programmordner ist nicht beschreibbar (portable.txt ist vorhanden). Einstellungen werden nicht gespeichert: {0}", portableDir));

            string appDir = Path.Combine(appDataRoot, AppFolder);
            if (canWrite(appDir)) return new SettingsPlace(appDir, false, true, null);
            return new SettingsPlace(appDir, false, false,
                L.F("Der Einstellungsordner ist nicht beschreibbar. Einstellungen werden nicht gespeichert: {0}", appDir));
        }
    }
}