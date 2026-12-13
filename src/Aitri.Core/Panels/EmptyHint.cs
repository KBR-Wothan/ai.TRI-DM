namespace Aitri
{
    /// <summary>Hinweise für leere Zustände (B9): was die Liste statt nichts sagt und was der Schnellsprung ohne Verlauf zeigt. Die Taste kommt fertig als Text.</summary>
    public static class EmptyHint
    {
        /// <summary>
        /// Hinweis für eine Liste ohne Einträge; null, wenn sie Einträge hat oder noch gelesen wird. Leerer Ordner (mit Taste von „Neuer Ordner“),
        /// nur versteckte Einträge (mit Taste von „Versteckte Dateien ein/aus“) oder ein Filter, der alles ausblendet.
        /// </summary>
        public static string? ForList(DirectoryView view, bool loading, string? mkdirKey, string? hiddenKey)
        {
            if (loading || view.ShownCount > 0) return null;
            if (view.AllCount == 0 && view.IsList) return L.T("Die Liste ist leer.");   // Suchergebnis, flache Ansicht: kein Ordner zum Anlegen
            if (view.AllCount == 0)
                return !string.IsNullOrEmpty(mkdirKey) ? L.F("Dieser Ordner ist leer – {0} legt einen Ordner an.", mkdirKey) : L.T("Dieser Ordner ist leer.");
            if (view.UnfilteredCount == 0)
                return !string.IsNullOrEmpty(hiddenKey) ? L.F("Hier liegen nur versteckte Einträge – {0} zeigt sie.", hiddenKey) : L.T("Hier liegen nur versteckte Einträge.");
            if (view.IsFiltered) return L.T("Kein Eintrag passt zum Filter – Esc hebt ihn auf.");
            return null;
        }

        /// <summary>Schnellsprung ohne besuchte Ordner und ohne Favoriten; <paramref name="favoritesKey"/> ist die Taste von „Favoriten bearbeiten“.</summary>
        public static string QuickJumpEmpty(string? favoritesKey)
            => !string.IsNullOrEmpty(favoritesKey)
                ? L.F("Noch keine Ordner besucht. Hier erscheinen zuletzt besuchte Ordner und Favoriten (Favoriten bearbeiten: {0}).", favoritesKey)
                : L.T("Noch keine Ordner besucht. Hier erscheinen zuletzt besuchte Ordner und Favoriten.");
    }
}
