namespace Aitri
{
    /// <summary>
    /// Geheime Werte des angemeldeten Benutzers (z. B. KI-Schlüssel): nie im Klartext auf der Platte, nie Teil exportierter Einstellungen.
    /// </summary>
    public interface ISecretStore
    {
        /// <summary>Der Wert oder null – auch, wenn er nicht lesbar ist (Datei kaputt oder gesperrt, Wert eines anderen Benutzers), ohne Ausnahme.</summary>
        string? Get(string name);

        /// <summary>Speichert den Wert; null löscht ihn. Lässt er sich nicht speichern, kommt eine <see cref="FsException"/>.</summary>
        void Set(string name, string? value);
    }
}
