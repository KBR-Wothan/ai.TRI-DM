using System;

namespace Aitri
{
    /// <summary>
    /// Kleine Dateioperationen mit sofortigem Ergebnis, ohne Warteschlange: Ordner oder leere Datei anlegen, umbenennen.
    /// Rückgabe null = erledigt, sonst die übersetzte Meldung, warum nicht (es wurde dann nichts geändert). Nichts wird ersetzt:
    /// ein vorhandener Name ist immer eine Meldung. Greift auf das Dateisystem zu – nicht auf dem UI-Thread aufrufen.
    /// <para>
    /// Die Überladungen mit <see cref="UndoJournal"/> zeichnen eine erledigte Änderung als eine Aktion auf (Herkunft
    /// <see cref="UndoRecorder.UserOrigin"/>); null = nichts aufzeichnen. Lässt sich das Journal nicht schreiben, gilt die Änderung trotzdem
    /// als erledigt (Rückgabe null) und <c>undoFailed</c> bekommt die übersetzte Meldung – auf dem aufrufenden Thread.
    /// </para>
    /// </summary>
    public static class FileOps
    {
        public static string? CreateFolder(IFileSystem fs, string dir, string name) => CreateFolder(fs, dir, name, null);

        public static string? CreateFolder(IFileSystem fs, string dir, string name, UndoJournal? journal, Action<string>? undoFailed = null)
            => Create(fs, dir, name, fs.CreateDirectory, journal, L.F("Neuer Ordner: {0}", name), undoFailed);

        /// <summary>Legt eine leere Datei an.</summary>
        public static string? CreateFile(IFileSystem fs, string dir, string name) => CreateFile(fs, dir, name, null);

        /// <summary>Legt eine leere Datei an.</summary>
        public static string? CreateFile(IFileSystem fs, string dir, string name, UndoJournal? journal, Action<string>? undoFailed = null)
            => Create(fs, dir, name, fs.CreateFile, journal, L.F("Neue Datei: {0}", name), undoFailed);

        /// <summary>
        /// Benennt im selben Ordner um. Nur andere Groß-/Kleinschreibung (bericht.pdf → Bericht.pdf) ist kein Konflikt, sondern wird direkt
        /// umbenannt; unveränderter Name: nichts zu tun.
        /// </summary>
        public static string? Rename(IFileSystem fs, string path, string newName) => Rename(fs, path, newName, null);

        /// <inheritdoc cref="Rename(IFileSystem, string, string)"/>
        public static string? Rename(IFileSystem fs, string path, string newName, UndoJournal? journal, Action<string>? undoFailed = null)
        {
            string? invalid = CheckName(fs, newName);
            if (invalid != null) return invalid;
            string? dir = FsPath.Parent(path);
            if (dir == null) return L.T("Ein Laufwerk kann nicht umbenannt werden.");
            string oldName = FsPath.Name(path);
            if (string.Equals(oldName, newName, StringComparison.Ordinal)) return null;
            string target = FsPath.Combine(dir, newName);
            string? error = Run(path, newName, () =>
            {
                // bei gleichem Namen bis auf Groß-/Kleinschreibung „gibt es“ das Ziel – es ist der Eintrag selbst
                if (!fs.NameComparer.Equals(oldName, newName) && fs.Stat(target) != null) throw JobErrors.AlreadyExists(target);
                fs.Rename(path, target, replace: false);
            });
            if (error == null) Record(fs, journal, L.F("Umbenennen: {0} → {1}", oldName, newName), UndoStepKind.Renamed, path, target, undoFailed);
            return error;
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

        static string? Create(IFileSystem fs, string dir, string name, Action<string> create, UndoJournal? journal, string title,
            Action<string>? undoFailed)
        {
            string? invalid = CheckName(fs, name);
            if (invalid != null) return invalid;
            string path = FsPath.Combine(dir, name);
            string? error = Run(path, name, () =>
            {
                // vorher nachsehen: eine Datei über einem gleichnamigen Ordner meldet das System sonst als „Zugriff verweigert“
                if (fs.Stat(path) != null) throw JobErrors.AlreadyExists(path);
                create(path);
            });
            if (error == null) Record(fs, journal, title, UndoStepKind.Created, "", path, undoFailed);
            return error;
        }

        /// <summary>Zeichnet eine erledigte Änderung als eigene Aktion auf; scheitert das Journal, bekommt <paramref name="undoFailed"/> die Meldung.</summary>
        static void Record(IFileSystem fs, UndoJournal? journal, string title, UndoStepKind kind, string from, string to, Action<string>? undoFailed)
        {
            if (journal == null) return;
            var rec = new UndoRecorder(journal, title, UndoRecorder.UserOrigin);
            rec.AddAt(fs, kind, from, to);
            rec.Commit();
            if (rec.Failure != null) undoFailed?.Invoke(rec.Failure);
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
