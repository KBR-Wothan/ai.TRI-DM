using System;
using System.Collections.Generic;
using System.Threading;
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

        /// <summary>Öffnet die Liste der zuletzt besuchten Ordner an der Pfadleiste des aktiven Panels; die Wahl öffnet den Ordner dort.</summary>
        Task ShowRecentFoldersAsync();

        /// <summary>Setzt den Fokus in die Befehlszeile und fügt, falls angegeben, Text an der Einfügemarke ein.</summary>
        Task FocusCommandLineAsync(string? insert);

        Task ShowSettingsAsync();
        Task ShowKeyMapAsync();
        Task ShowQueueAsync();
        Task ShowColumnsAsync();

        /// <summary>
        /// Öffnet das Rechtsklickmenü der Cursorzeile des aktiven Panels, wie ein Rechtsklick auf sie (markiert: für alle Markierten, sonst nur
        /// für sie); auf ".." und in einer leeren Liste das Menü der freien Fläche. Wartet nicht auf die Wahl.
        /// </summary>
        Task ShowContextMenuAsync();

        /// <summary>Infofenster „Über ai.TRI“: Name, Version, Zweck, Funktionen, Bedienung, Urheber, Nutzungsbedingungen, Haftungsausschluss.</summary>
        Task ShowInfoAsync();

        /// <summary>
        /// Kopier-/Verschiebedialog (F5/F6) mit dem Vorschlag (Ziel = Ordner des inaktiven Panels, Optionen aus den Einstellungen);
        /// liefert die bestätigte, ggf. geänderte Anfrage.
        /// </summary>
        Task<CopyRequest?> AskCopyAsync(CopyRequest proposal);

        /// <summary>
        /// Rückfrage vor dem Löschen; true = löschen, false = nichts löschen.
        /// <list type="bullet">
        /// <item><paramref name="permanent"/>: endgültiges Löschen (Umschalt+F8); <paramref name="s"/> ist vollständig gezählt (samt Ordnerinhalt).</item>
        /// <item><paramref name="noRecycle"/>: für einen Teil der Auswahl (oder alles) gibt es keinen Papierkorb, z. B. Netzlaufwerk. Diese Einträge
        /// würden <b>endgültig</b> gelöscht – <paramref name="s"/> zählt genau sie (vollständig); die übrigen kommen in den Papierkorb.</item>
        /// <item>sonst: Bestätigung für den Papierkorb (nur bei <see cref="AppSettings.ConfirmRecycle"/>); <paramref name="s"/> zählt nur die
        /// gewählten Einträge, Ordner werden nicht durchgezählt (Bytes = Größe der gewählten Dateien).</item>
        /// </list>
        /// </summary>
        Task<bool> ConfirmDeleteAsync(DeleteSummary s, bool permanent, bool noRecycle);

        /// <summary>
        /// Fragt einen Namen ab (Neuer Ordner, Neue Datei). <paramref name="validate"/> liefert null für einen gültigen Namen, sonst die übersetzte
        /// Meldung (reine Textprüfung, ohne Dateisystem, darf bei jedem Tastendruck laufen); der Dialog übernimmt nur gültige Namen.
        /// </summary>
        Task<string?> AskNameAsync(string title, string initial, Func<string, string?> validate);

        /// <summary>
        /// Beginnt das Umbenennen des Eintrags unter dem Cursor direkt in der Liste (F2). Übernommen wird mit
        /// <see cref="FileOps.Rename(IFileSystem, string, string, UndoJournal?, Action{string}?)"/> und dem Rückgängig-Journal der Dienste
        /// – nicht auf dem UI-Thread, sie greift auf das Dateisystem zu –, danach Ansicht aktualisieren und den Cursor auf den neuen Namen setzen.
        /// </summary>
        Task BeginInlineRenameAsync();

        /// <summary>
        /// Rückfrage vor dem Rückgängigmachen: Titel der Aktion, Anzahl der Schritte, Zeit und Herkunft. Fand die Vorprüfung
        /// (<paramref name="check"/>) Probleme, nennt sie sie, und es gibt nur „Schließen“. True = zurücknehmen (nur ohne Probleme).
        /// </summary>
        Task<bool> ConfirmUndoAsync(UndoAction a, UndoCheck check);

        /// <summary>
        /// Mehrfach-Umbenennen (Strg+M): Dialog mit Vorlage, Zähler, Suchen/Ersetzen und Vorschau für die Einträge (alle im selben Ordner, in
        /// Panelreihenfolge). Liefert die bestätigte Vorschau ohne Konflikte (<see cref="RenameJob"/> setzt sie um), null = abgebrochen.
        /// </summary>
        Task<IReadOnlyList<RenameRow>?> AskMultiRenameAsync(IReadOnlyList<RenameItem> items);

        /// <summary>
        /// Rückgängig-Verlauf (<paramref name="recent"/>: neueste zuerst); schon zurückgenommene sind grau und nicht wählbar. Liefert die
        /// gewählte offene Aktion.
        /// </summary>
        Task<UndoAction?> PickUndoAsync(IReadOnlyList<(UndoAction Action, bool Undone)> recent);

        /// <summary>
        /// Ja/Nein-Frage über dem Hauptfenster; true = <paramref name="yes"/> gewählt. Texte sind bereits übersetzt ("_" vor der
        /// Zugriffstaste); <paramref name="yesIsDefault"/>: welcher Knopf auf Enter reagiert. Esc heißt Nein.
        /// </summary>
        Task<bool> ConfirmAsync(string message, string yes, string no, bool yesIsDefault);

        /// <summary>
        /// Eingebauter Betrachter (F3, Umschalt+F3) in einem eigenen Fenster für <c>panelFiles[index]</c>; N/P blättern darin durch die
        /// Dateien des Panels (<paramref name="panelFiles"/>: vollständige Pfade in Panelreihenfolge, ohne Ordner). Fertig, sobald das
        /// Fenster offen ist – gelesen wird danach im Hintergrund.
        /// </summary>
        Task OpenViewerAsync(IReadOnlyList<string> panelFiles, int index);

        /// <summary>
        /// Rückfrage vor dem Senden an die KI (Grundregeln 3 und 5): zeigt <paramref name="description"/> (<see cref="KiService.DescribeSend(KiFeature, KiData)"/>:
        /// welche Datenarten an welchen Anbieter gehen) – immer, auch wenn nur das Monatslimit der Grund ist – und bei erreichtem Limit
        /// (<paramref name="limitReached"/> nicht null) zusätzlich „Limit erreicht: x USD von y USD – trotzdem senden?“. Das Kästchen „Für diese
        /// Funktion nicht mehr fragen“ gibt es nur mit <paramref name="canRemember"/> (nicht bei „jedes Mal fragen“). Standard ist Abbrechen;
        /// Eingaben gleich nach dem Erscheinen zählen nicht. Liefert die Wahl; Abbrechen heißt: nichts senden.
        /// </summary>
        Task<KiConsentChoice> ConfirmKiSendAsync(KiFeature f, KiData sends, string description, KiLimit? limitReached, bool canRemember);

        /// <summary>
        /// Job-Fenster des Belegeingangs (Konzept 5.1): einen Job einrichten (<paramref name="job"/> null) oder jede seiner Einstellungen ändern –
        /// mit Prüfung und Meldung der Folgen beim Speichern, Vorautorisierung, Absenderliste und Gelerntem. Liefert den zuletzt gespeicherten
        /// Stand des Jobs; null = nichts gespeichert.
        /// </summary>
        Task<InboxJob?> EditJobAsync(InboxJob? job);

        /// <summary>
        /// Belegeingang-Fenster (Konzept 5.8) öffnen – oder, ist es schon offen, nach vorn holen – mit dem Job <paramref name="jobName"/> (null =
        /// der schon gewählte bzw. der erste). Fertig, sobald das Fenster offen ist.
        /// </summary>
        Task OpenInboxAsync(string? jobName);

        /// <summary>
        /// Aufgabenfenster (Konzept „Daten aus Belegen“, Stufe B) öffnen – oder, ist es schon offen, nach vorn holen. Fertig, sobald das Fenster
        /// offen ist.
        /// </summary>
        Task OpenTasksAsync();

        /// <summary>Übersichten (Konzept „Daten aus Belegen“, Stufe C) öffnen – oder, ist das Fenster schon offen, nach vorn holen.</summary>
        Task OpenOverviewsAsync();

        /// <summary>Bestandsauswertung (Konzept „Daten aus Belegen“, Stufe D) öffnen – oder, ist das Fenster schon offen, nach vorn holen.</summary>
        Task OpenBestandAsync();

        /// <summary>Kontoumsätze abgleichen (Konzept „Daten aus Belegen“, Stufe F) öffnen – oder, ist das Fenster schon offen, nach vorn holen.</summary>
        Task OpenPaymentsAsync();

        /// <summary>Wahl eines Jobs, wenn es mehrere gibt (Befehle des Belegeingangs); liefert den gewählten Namen, null = abgebrochen.</summary>
        Task<string?> PickJobAsync(IReadOnlyList<string> jobNames);

        /// <summary>
        /// Vorautorisierung nur fürs Senden beim ersten „Jetzt abarbeiten“ ohne Zustimmung (Konzept 5.8): derselbe Dialog wie im Job-Fenster.
        /// Bestätigt und gespeichert (Zustimmung des Jobs im Tor, dann die Vorautorisierung in der Job-Datei; <paramref name="job"/> bekommt sie):
        /// true. Abgebrochen oder nicht speicherbar (mit Meldung): false.
        /// </summary>
        Task<bool> AuthorizeSendAsync(InboxJob job);

        /// <summary>
        /// Führt <paramref name="work"/> aus (es arbeitet im Hintergrund). Dauert es länger als 300 ms, zeigt die Oberfläche bis zum Ende einen
        /// Wartehinweis mit <paramref name="busyText"/> (übersetzt) und „Abbrechen“ (Esc); Abbrechen bricht den Token ab. Liefert das Ergebnis;
        /// abgebrochen: <see cref="OperationCanceledException"/>.
        /// </summary>
        Task<T> RunCancelableAsync<T>(string busyText, Func<CancellationToken, Task<T>> work);

        /// <summary>Beendet das Programm (mit den üblichen Rückfragen, z. B. bei laufenden Aufträgen).</summary>
        Task QuitAsync();

        /// <summary>Legt <paramref name="text"/> in die Zwischenablage (UI-Thread). Ist sie nicht erreichbar, wirft die Methode mit übersetzter Meldung.</summary>
        Task CopyTextAsync(string text);

        /// <summary>Kurze Meldung in der Statuszeile; <paramref name="message"/> ist bereits übersetzt.</summary>
        void Notify(string message, bool error = false);
    }
}
