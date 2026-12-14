namespace Aitri
{
    /// <summary>Alles, was ein Befehl beim Ausführen braucht. Die Oberfläche erzeugt ihn je Tastendruck bzw. Aufruf frisch.</summary>
    public sealed class CommandContext
    {
        public required Workspace Ws;
        public required IPlatform Platform;
        public required IUiHost Ui;
        public required AppServices Services;

        /// <summary>
        /// Nur die Zeile unter dem Cursor zählt, nicht die Markierten (Rechtsklick auf eine nicht markierte Zeile, A2). Auswahlbefehle
        /// fragen das über <see cref="CommandSelection.Items"/> ab – für die Verfügbarkeit genauso wie für die Ausführung.
        /// </summary>
        public bool CurrentOnly { get; init; }

        /// <summary>
        /// Aufgerufen aus dem Menü der freien Fläche (unter den Einträgen bzw. auf ".."): ein Befehl, der für den Ordner selbst wirken kann
        /// („Weitere Optionen (Windows)“), nimmt den Ordner des Tabs statt der Einträge.
        /// </summary>
        public bool EmptyArea { get; init; }
    }
}
