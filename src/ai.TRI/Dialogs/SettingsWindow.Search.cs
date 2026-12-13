namespace Aitri.Dialogs
{
    /// <summary>
    /// Einstellungsfenster, Gruppe „Suche“: der Knopf „Suchorte und Index verwalten …“ mit einer Zeile, was dort steht (das Suchfeld findet die
    /// Gruppe auch über diese Zeile, z. B. „Suchorte“, „Everything“, „Index löschen“). Der Knopf führt den Befehl <c>search.locations</c> aus,
    /// der diese Überlagerung durch die Gruppe ersetzt (<see cref="SearchSettingsWindow"/>, eigene Zugriffstasten – hier sind die Buchstaben
    /// vergeben).
    /// </summary>
    public partial class SettingsWindow
    {
        /// <summary>Gruppe „Suche“ einrichten (aus dem Konstruktor, vor <see cref="ShowChoices"/>).</summary>
        void InitSearch()
        {
            _groups[SearchCommands.SettingsGroup] = SearchGroup;
            int at = _options.FindIndex(o => o.Id == "viewers");   // wie gezeigt: nach „Dateien“, vor „Programme“
            _options.Insert(at < 0 ? _options.Count : at,
                new Option(@"searchLocations", SearchLocationsRow, SearchLocationsButton, SearchLocationsButton, SearchGroup, SearchLocationsInfo));
            SearchLocationsButton.Click += (_, _) => RunHub(@"search.locations");
        }
    }
}
