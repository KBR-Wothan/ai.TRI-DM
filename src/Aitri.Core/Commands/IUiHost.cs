using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Was Befehle von der Oberfläche brauchen: Dialoge, Auswahllisten, Fokus, Meldungen. Implementiert von der Oberfläche,
    /// in Tests von einem Ersatz. Rückgabe null heißt jeweils: abgebrochen.
    /// </summary>
    public interface IUiHost
    {
        Task ShowPaletteAsync();

        /// <summary>Schnellsprung-Auswahl; liefert den gewählten Ordner.</summary>
        Task<string?> PickQuickJumpAsync();

        Task EditFavoritesAsync();

        /// <summary>Laufwerksmenü am Panel dieser Seite; liefert den gewählten Ordner (Laufwerk, Netzlaufwerk oder Favorit).</summary>
        Task<string?> PickDriveAsync(Side side);

        /// <summary>Fragt ein Muster wie "*.pdf;*.docx" zum Markieren (<paramref name="mark"/> true) oder Entmarkieren ab.</summary>
        Task<string?> AskPatternAsync(bool mark);

        /// <summary>Macht die Pfadleiste des aktiven Panels zur Texteingabe.</summary>
        Task FocusPathEditAsync();

        /// <summary>Setzt den Fokus in die Befehlszeile und fügt, falls angegeben, Text an der Einfügemarke ein.</summary>
        Task FocusCommandLineAsync(string? insert);

        Task ShowSettingsAsync();
        Task ShowKeyMapAsync();
        Task ShowQueueAsync();
        Task ShowColumnsAsync();

        /// <summary>
        /// Kopier-/Verschiebedialog (F5/F6) mit dem Vorschlag (Ziel = Ordner des inaktiven Panels, Optionen aus den Einstellungen);
        /// liefert die bestätigte, ggf. geänderte Anfrage.
        /// </summary>
        Task<CopyRequest?> AskCopyAsync(CopyRequest proposal);

        /// <summary>Beendet das Programm (mit den üblichen Rückfragen, z. B. bei laufenden Aufträgen).</summary>
        Task QuitAsync();

        /// <summary>Kurze Meldung in der Statuszeile; <paramref name="message"/> ist bereits übersetzt.</summary>
        void Notify(string message, bool error = false);
    }
}
