namespace Aitri
{
    /// <summary>Gemeinsame Dienste der Befehle; wächst mit späteren Aufgaben (Einstellungen, Warteschlange).</summary>
    public sealed class AppServices
    {
        public required VisitStore Visits;
        public required Favorites Favorites;
        public required KeyMap Keys;
        public AppSettings Settings = new();
        /// <summary>Warteschlange der Dateiaufträge; null, solange die Oberfläche keine angelegt hat (z. B. in Befehlstests).</summary>
        public JobQueue? Queue;
    }
}
