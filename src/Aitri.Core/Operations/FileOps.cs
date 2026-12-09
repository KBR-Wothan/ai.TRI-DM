using System;

namespace Aitri
{
    /// <summary>
    /// Kleine Dateioperationen mit sofortigem Ergebnis, ohne Warteschlange: Ordner oder leere Datei anlegen, umbenennen.
    /// Rückgabe null = erledigt, sonst die übersetzte Meldung, warum nicht (es wurde dann nichts geändert). Nichts wird ersetzt:
    /// ein vorhandener Name ist immer eine Meldung. Greift auf das Dateisystem zu – nicht auf dem UI-Thread aufrufen.
    /// </summary>
    public static class FileOps
    {
        public static string? CreateFolder(IFileSystem fs, string dir, string name) => Create(fs, dir, name, fs.CreateDirectory);

        /// <summary>Legt eine leere Datei an.</summary>
        public static string? CreateFile(IFileSystem fs, string dir, string name) => Create(fs, dir, name, fs.CreateFile);

        /// <summary>
        /// Benennt im selben Ordner um. Nur andere Groß-/Kleinschreibung (bericht.pdf → Bericht.pdf) ist kein Konflikt, sondern wird direkt
        /// umbenannt; unveränderter Name: nichts zu tun.
        /// </summary>
        public static string? Rename(IFileSystem fs, string path, string newName)
        {
            string? invalid = CheckName(fs, newName);
            if (invalid != null) return invalid;
            string? dir = FsPath.Parent(path);
            if (dir == null) return L.T("Ein Laufwerk kann nicht umbenannt werden.");
            string oldName = FsPath.Name(path);
            if (string.Equals(oldName, newName, StringComparison.Ordinal)) return null;
            string target = FsPath.Combine(dir, newName);
            return Run(path, newName, () =>
            {
                // bei gleichem Namen bis auf Groß-/Kleinschreibung „gibt es“ das Ziel – es ist der Eintrag selbst
                if (!fs.NameComparer.Equals(oldName, newName) && fs.Stat(target) != null) throw JobErrors.AlreadyExists(target);
                fs.Rename(path, target, replace: false);
            });
        }

        /// <summary>
        /// Prüft einen neuen Namen: zuerst die Regeln des Dateisystems (<see cref="IFileSystem.ValidateName"/>), dann, dass es ein einzelner
        /// Name ist und kein Pfad (kein Trennzeichen, nicht „.“ oder „..“). Reine Textprüfung; null = gültig.
        /// </summary>
        internal static string? CheckName(IFileSystem fs, string name)
        {
            string? invalid = fs.ValidateName(name);
            if (invalid != null) return invalid;
            if (name.Length == 0 || name is "." or ".." || FsPath.Name(name) != name || FsPath.Root(name).Length > 0)
                return L.T("Bitte nur einen Namen angeben, keinen Pfad.");
            return null;
        }

        static string? Create(IFileSystem fs, string dir, string name, Action<string> create)
        {
            string? invalid = CheckName(fs, name);
            if (invalid != null) return invalid;
            string path = FsPath.Combine(dir, name);
            return Run(path, name, () =>
            {
                // vorher nachsehen: eine Datei über einem gleichnamigen Ordner meldet das System sonst als „Zugriff verweigert“
                if (fs.Stat(path) != null) throw JobErrors.AlreadyExists(path);
                create(path);
            });
        }

        /// <summary>Führt die Änderung aus; Dateifehler werden zur Meldung, „existiert schon“ mit dem Namen.</summary>
        static string? Run(string path, string name, Action op)
        {
            try
            {
                op();
                return null;
            }
            catch (Exception e) when (JobErrors.Classify(e, path) is { } fe)
            {
                return fe.Error == FsError.AlreadyExists ? L.F("„{0}“ gibt es hier schon.", name) : fe.Message;
            }
        }
    }
}
