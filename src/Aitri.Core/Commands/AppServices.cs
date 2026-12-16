using System;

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
        /// <summary>
        /// Pfadänderungen durch ai.TRI selbst (fertige Aufträge, Umbenennen in der Liste) für die Listen-Tabs, die keine Ordnerüberwachung
        /// haben; die Oberfläche verbindet sie mit der Warteschlange und dem Arbeitsbereich.
        /// </summary>
        public OwnChanges Changes = new();
        /// <summary>Rückgängig-Journal (undo.jsonl im Einstellungsordner); null = nichts aufzeichnen (Einstellungen nur lesen, Befehlstests).</summary>
        public UndoJournal? Undo;
        /// <summary>
        /// Der einzige Weg zur KI (Zustimmung, Limit, Verbrauch); null in Befehlstests ohne KI. Ob eine Funktion eingerichtet ist, sagt er nur im
        /// Hintergrund (liest Dateien) – die Oberfläche fragt ihren Zwischenspeicher.
        /// </summary>
        public KiService? Ki;
        /// <summary>Liest Text und Seitenbilder für „Namen aus dem Inhalt“ (nie auf dem UI-Thread); null = ohne (z. B. in Befehlstests).</summary>
        public IDocumentReader? Documents;
        /// <summary>Die Jobs des Einstellungsorts (Belegeingang); null = ohne (z. B. in Befehlstests).</summary>
        public JobStore? Jobs;
        /// <summary>
        /// Kennwort je Job für verschlüsselte Ziele (Ordner <c>Sicherung\kennwort</c> im Einstellungsort); null = ohne (Befehlstests, außerhalb
        /// Windows).
        /// </summary>
        public IJobSecrets? JobSecrets;
        /// <summary>
        /// Führt Läufe in diesem Prozess aus, wenn kein Infobereich-Prozess sie übernimmt (als <see cref="JobRunJob"/> in der Warteschlange);
        /// null = ohne.
        /// </summary>
        public JobHost? Host;
        /// <summary>
        /// PDF-Werkzeuge (abgeschotteter Hilfsprozess) für „Neu vorschlagen“ im Belegeingang-Fenster (Seitenbilder); null = ohne (z. B. in
        /// Befehlstests).
        /// </summary>
        public IPdfTools? Pdf;
        /// <summary>
        /// Ob die Werkzeuge der Texterkennung bereitliegen, aus dem Speicher (im Hintergrund ermittelt, F15); null = ohne (Befehlstests, Infobereich).
        /// </summary>
        public PdfToolsStatus? PdfStatus;
        /// <summary>
        /// Kanal zum Infobereich-Prozess dieses Einstellungsorts (<see cref="JobChannelClient.PipeName"/>): „Jetzt abarbeiten“ übergibt den Lauf
        /// dorthin, wenn einer läuft; null = Läufe nur hier (<see cref="Host"/>).
        /// </summary>
        public string? JobPipe;
        /// <summary>Ist die KI-Funktion eingerichtet? Aus dem Zwischenspeicher der Oberfläche (KiUi.IsAvailable, ohne Dateizugriff); null = keine KI.</summary>
        public Func<KiFeature, bool>? KiAvailable;
        /// <summary>
        /// Der Suchindex dieses Fensters (Konzept 5.2): Schreiber oder Leser, Fortschritt, Bedienung; null = ohne Index (Infobereich, Selbsttest,
        /// Befehlstests).
        /// </summary>
        public IIndexControl? IndexControl;
        /// <summary>
        /// Der Index zum Lesen, wie er gerade ist (er kann wechseln: Übernahme, Beschädigung, Löschen – F1): je Lauf einmal holen; null = ohne
        /// Index suchen.
        /// </summary>
        public ISearchIndex? Index => IndexControl?.Index;
        /// <summary>
        /// Die Leseprozesse für Dokumenttext, höchstens zwei für Indexer und Suche ohne Index zusammen (<see cref="ReaderPool"/>); null = ohne.
        /// </summary>
        public ReaderPool? Readers;
        /// <summary>
        /// Der Suchlauf (Konzept 5.3) mit Index, Leseprozessen und Everything dieses Fensters; null = keine Suche (z. B. in Befehlstests ohne
        /// Suche).
        /// </summary>
        public SearchEngine? Search;
        /// <summary>Die zuletzt benutzten Suchen (searches.json); null = keine merken.</summary>
        public RecentSearches? Searches;
        /// <summary>
        /// Temp-Ordner für angesehene Einträge aus zip-Archiven und innere zips; angelegt beim ersten Gebrauch (<see cref="ZipCommands.Temp"/>),
        /// beim Beenden gelöscht (Hauptfenster). Null, solange kein zip-Eintrag angesehen wurde.
        /// </summary>
        public ZipTemp? ZipTemp;
    }
}
