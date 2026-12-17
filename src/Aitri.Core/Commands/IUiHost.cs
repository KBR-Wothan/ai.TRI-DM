using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>Dateien und Ordner in der Zwischenablage: volle Pfade; <c>Cut</c>: ausgeschnitten (Einfügen verschiebt).</summary>
    public sealed record FileClipboard(IReadOnlyList<string> Paths, bool Cut);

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

        /// <summary>Setzt den Fokus in das Suchfeld oben rechts (alles darin markiert). Ohne Suchfeld: nichts.</summary>
        Task FocusSearchBoxAsync() => Task.CompletedTask;

        /// <summary>Setzt den Fokus in die Befehlszeile und fügt, falls angegeben, Text an der Einfügemarke ein.</summary>
        Task FocusCommandLineAsync(string? insert);

        /// <summary>
        /// Einstellungsfenster; mit <paramref name="group"/> (z. B. <see cref="SearchCommands.SettingsGroup"/>) steht es an dieser Gruppe, der
        /// Fokus auf ihrer ersten Option (F19).
        /// </summary>
        Task ShowSettingsAsync(string? group = null);

        /// <summary>Einstellungen „KI-Programme (MCP)“ (Konzept 5.6.1): Freigaben, Belegdaten je Mandant, Claude Desktop eintragen.</summary>
        Task ShowMcpSettingsAsync();

        /// <summary>Fenster „MCP-Verlauf“ (Konzept 5.6.7): Liste mit Filtern, Export als CSV.</summary>
        Task ShowMcpHistoryAsync();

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
        /// „Nach Updates suchen“: das Updatefenster – fragt die Veröffentlichungen auf GitHub ab, bietet eine neuere Version mit gültiger Signatur
        /// an und installiert sie auf Klick (Hilfsprozess, Neustart, Rücksprung bei Fehlern). Daneben der Weg über die Release-Seite.
        /// </summary>
        Task CheckUpdatesAsync();

        /// <summary>
        /// Kopier-/Verschiebedialog (F5/F6) mit dem Vorschlag (Ziel = Ordner des inaktiven Panels, Optionen aus den Einstellungen);
        /// liefert die bestätigte, ggf. geänderte Anfrage.
        /// </summary>
        Task<CopyRequest?> AskCopyAsync(CopyRequest proposal);

        /// <summary>
        /// Packen (Alt+F5): Dialog mit dem Vorschlag (neues zip im Ordner des anderen Panels, Name aus dem Eintrag bzw. Ordner), Ziel und
        /// Komprimierung änderbar; liefert die bestätigte Anfrage. Nur Eingaben, kein Dateizugriff.
        /// </summary>
        Task<PackRequest?> AskPackAsync(PackRequest proposal);

        /// <summary>
        /// Entpacken (Alt+F9, F5 im zip): Dialog mit dem Vorschlag (Ordner des anderen Panels; „direkt hinein“ oder „in Unterordner {Archivname}“),
        /// Ziel und Wahl änderbar; liefert die bestätigte Anfrage. Nur Eingaben, kein Dateizugriff.
        /// </summary>
        Task<UnpackRequest?> AskUnpackAsync(UnpackRequest proposal);

        /// <summary>
        /// Prüfsummen erstellen: Dialog mit dem Vorschlag (SHA-256, eine gemeinsame Datei im Ordner des Tabs), Art und „je Datei“ änderbar; liefert
        /// die bestätigte Anfrage, null = abgebrochen. Nur Eingaben, kein Dateizugriff.
        /// </summary>
        Task<ChecksumRequest?> AskChecksumAsync(ChecksumRequest proposal);

        /// <summary>
        /// Enter auf einer Prüfsummendatei: „Prüfen“ (Vorgabe) oder „Öffnen“ (Standardprogramm); Esc = null, nichts geschieht. Nur eine Frage.
        /// </summary>
        Task<ChecksumOpen?> AskChecksumOpenAsync(string fileName);

        /// <summary>
        /// Das Ergebnis einer Prüfung in einem eigenen Fenster: Zähler, Liste (Probleme oben), Filter, Export als Text. Die Daten kommen vom
        /// fertigen <paramref name="job"/> (<see cref="ChecksumVerifyJob.Results"/>), das Zeigen liest keine Dateien; fertig, wenn das Fenster zu ist.
        /// </summary>
        Task ShowChecksumResultAsync(ChecksumVerifyJob job);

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
        /// <paramref name="hint"/> (übersetzt): ein Hinweis unter dem Feld, z. B. „Im zip wird nur nach Namen gesucht.“ (Alt+F7 im zip).
        /// </summary>
        Task<string?> AskNameAsync(string title, string initial, Func<string, string?> validate, string? hint = null);

        /// <summary>
        /// Eigenschaften eines Eintrags im zip (Alt+Enter, Konzept 5.1): Größe gepackt und entpackt, Datum, verschlüsselt ja/nein, Pfad im zip;
        /// <paramref name="displayPath"/> ist das Archiv (beim inneren zip sein Pfad im äußeren). Nur aus dem Speicher, ohne Dateizugriff.
        /// </summary>
        Task ShowZipEntryInfoAsync(ZipNode node, string displayPath);

        /// <summary>
        /// „Weitere Optionen (Windows)“: das Kontextmenü des Systems (<see cref="IShell.ShowSystemContextMenuAsync(IReadOnlyList{string}, nint, int, int, SystemMenuOptions, CancellationToken)"/>) für
        /// <paramref name="paths"/> (echte Pfade, alle im selben Ordner) – am Mauszeiger, wenn ein Rechtsklick es ausgelöst hat, sonst an der
        /// Cursorzeile; Besitzer ist das Hauptfenster. Der UI-Thread wartet nie darauf; antwortet der Aufbau nicht rechtzeitig, kommt ein Hinweis.
        /// <paramref name="background"/>: <paramref name="paths"/> ist ein Ordner, gezeigt wird das Menü seiner freien Fläche
        /// (<see cref="SystemMenuOptions.Background"/>). Ein Umschalt+Rechtsklick bringt die erweiterten Einträge mit.
        /// </summary>
        Task ShowSystemMenuAsync(IReadOnlyList<string> paths, bool background = false);

        /// <summary>
        /// Beginnt das Umbenennen des Eintrags unter dem Cursor direkt in der Liste (F2); <paramref name="path"/> ist sein voller Pfad
        /// (<see cref="CommandSelection.CurrentPath"/>, in einem Listen-Tab im Ordner des Eintrags). Übernommen wird mit
        /// <see cref="FileOps.Rename(IFileSystem, string, string, UndoJournal?, Action{string}?)"/> und dem Rückgängig-Journal der Dienste
        /// – nicht auf dem UI-Thread, sie greift auf das Dateisystem zu –, danach Ansicht aktualisieren und den Cursor auf den neuen Namen setzen
        /// (ein Listen-Tab bekommt die Änderung über <see cref="AppServices.Changes"/>).
        /// </summary>
        Task BeginInlineRenameAsync(string path);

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
        /// Fenster offen ist – gelesen wird danach im Hintergrund. <paramref name="options"/> (aus einem Suchergebnis): Suchbegriff in der Suchzeile,
        /// erstes Vorkommen markiert, PDF/.docx als gelesener Text (<see cref="ViewerKind.Document"/>).
        /// </summary>
        Task OpenViewerAsync(IReadOnlyList<string> panelFiles, int index, ViewerOptions? options = null);

        /// <summary>
        /// Suchdialog (Alt+F7, Konzept 5.3) mit dem Vorschlag (aktueller Ordner samt Unterordnern, „Index verwenden“ an); liefert die bestätigte
        /// Suche, null = abgebrochen. Bietet er für den aktuellen Ordner „Index anlegen“ an und wird das gewählt, legt die Oberfläche den Suchort
        /// an (im Hintergrund) und die gelieferte Suche läuft sofort ohne Index.
        /// </summary>
        Task<SearchQuery?> AskSearchAsync(SearchQuery proposal);

        /// <summary>
        /// Nimmt <paramref name="folder"/> als Suchort auf und baut seinen Index im Hintergrund auf (Befehl <c>index.create</c>; Knopf „Index
        /// anlegen“ in der Kopfzeile eines Suchergebnisses ohne Index und in den Einstellungen). Geht es nicht, sagt eine Meldung warum.
        /// </summary>
        Task CreateIndexAsync(string folder);

        /// <summary>Die Dateien, die die Suche <paramref name="s"/> nicht durchsucht hat, je Grund (Lückenzeile, <c>search.gaps</c>).</summary>
        Task ShowGapsAsync(SearchSource s);

        /// <summary>
        /// Optionen des Ordnervergleichs (Umschalt+F2, Konzept 5.5) mit den gemerkten <paramref name="s"/> als Vorschlag: Unterordner,
        /// Verschobene erkennen, Inhalt vergleichen, „1 Stunde Versatz ignorieren“, Ausschlüsse. Bestätigt, merkt die Oberfläche die Wahl in
        /// <see cref="AppSettings.Compare"/> (ersetzt, F9) und speichert sie im Hintergrund. Null = abgebrochen.
        /// </summary>
        Task<CompareOptions?> AskCompareAsync(CompareSettings s);

        /// <summary>
        /// Zeigt die Vergleichsansicht über beiden Panels (die Panels bleiben darunter erhalten) und startet den Vergleich von
        /// <paramref name="left"/> und <paramref name="right"/> im Hintergrund; fertig, sobald die Ansicht offen ist (Esc bricht den Vergleich ab
        /// bzw. schließt die Ansicht).
        /// </summary>
        Task ShowCompareAsync(string left, string right, CompareOptions o);

        /// <summary>
        /// Vorschau des Angleichens (Konzept 5.6, Strg+Eingabe in der Vergleichsansicht): Zähler (<paramref name="s"/>), die Liste der Aktionen
        /// (Überschreiben und Löschen hervorgehoben), bei Zielen ohne Papierkorb der Hinweis „{0} Aktionen lassen sich nicht rückgängig machen“
        /// mit Pflicht-Kästchen „Ich habe verstanden“. Standardknopf „Abbrechen“, wenn gelöscht, überschrieben oder nicht rückgängig gemacht werden
        /// kann. True = ausführen (bei <see cref="SyncSummary.AnyNotUndoable"/> nur mit dem Kästchen).
        /// </summary>
        Task<bool> ConfirmSyncAsync(SyncSummary s, IReadOnlyList<SyncItem> items);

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
        /// Absenderliste eines Jobs (die eigene oder die mitbenutzte eines anderen Jobs) ansehen und bearbeiten – direkt, ohne das Job-Fenster;
        /// mit „Aus dem Archiv …“, wenn der Archivbestand des Jobs eingelesen ist. Fertig, wenn der Dialog zu ist.
        /// </summary>
        Task EditSendersAsync(InboxJob job);

        /// <summary>
        /// Benennung für alle Jobs (Vorlage, Hinweise, Höchstlänge, Seiten an die KI, Abkürzungen) im eigenen Fenster ansehen und ändern;
        /// gespeichert in naming.json. Fertig, wenn das Fenster zu ist.
        /// </summary>
        Task EditNamingAsync();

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

        /// <summary>
        /// „Resilienz › Prüfen“ für <paramref name="paths"/> (Ordner und Dateien) öffnen (Plan U3); ein schon offenes Prüffenster übernimmt die neue Auswahl.
        /// <paramref name="startHints"/>: danach die KI-Aufräum-Hinweise holen (<c>check.kiHints</c>, Stand 6).
        /// </summary>
        Task OpenCheckAsync(IReadOnlyList<string> paths, bool startHints = false);

        /// <summary>
        /// „Daten verteilen › Spiegeln“ (Plan U4) öffnen – oder, ist das Fenster schon offen, nach vorn holen. <paramref name="newJob"/>: danach gleich
        /// einen neuen Spiegel-Job anlegen.
        /// </summary>
        Task OpenMirrorAsync(bool newJob = false);

        /// <summary>
        /// „Resilienz › Daten sichern“ (Spec 4.12) öffnen – oder, ist das Fenster schon offen, nach vorn holen. <paramref name="newJob"/>: danach gleich
        /// einen neuen Sicherungs-Job anlegen.
        /// </summary>
        Task OpenBackupAsync(bool newJob = false);

        /// <summary>„Resilienz › Wiederherstellen …“ (Spec 4.9): Stand eines verschlüsselten Ziels wählen und in einen neuen oder leeren Ordner holen.</summary>
        Task OpenRestoreAsync();

        /// <summary>
        /// „Resilienz › Aus dem CSS ArchiveManager übernehmen …“ (U6, Spec 4.14): fragt nach der <c>CSS ArchiveManager.ini</c>, übernimmt die eigenen
        /// Abkürzungen als Begriffe nach Einstellungen → Benennung und kopiert den Ideenspeicher; Originale bleiben unverändert, Wiederholen schadet nicht.
        /// </summary>
        Task ImportLegacyAsync();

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

        /// <summary>
        /// Legt Dateien und Ordner in die Zwischenablage des Systems (Strg+C / Strg+X), so dass auch der Explorer sie einfügen kann;
        /// <paramref name="cut"/>: ausschneiden (Einfügen verschiebt). Ist sie nicht erreichbar, wirft die Methode mit übersetzter Meldung.
        /// </summary>
        Task SetFileClipboardAsync(IReadOnlyList<string> paths, bool cut) => throw new InvalidOperationException(L.T("Die Zwischenablage ist nicht erreichbar."));

        /// <summary>Dateien und Ordner in der Zwischenablage (auch aus dem Explorer); null, wenn sie keine enthält.</summary>
        Task<FileClipboard?> GetFileClipboardAsync() => Task.FromResult<FileClipboard?>(null);

        /// <summary>Leert die Zwischenablage (nach dem Einfügen ausgeschnittener Dateien, wie im Explorer).</summary>
        Task ClearClipboardAsync() => Task.CompletedTask;

        /// <summary>Führt ein KI-Werkzeug von Stand 4.1 aus (Zusammenfassen, Ordner aufräumen, Fehler erklären) – Ablauf, Rückfrage, Dialoge.</summary>
        Task RunKiToolAsync(KiTool tool);

        /// <summary>Kurze Meldung in der Statuszeile; <paramref name="message"/> ist bereits übersetzt.</summary>
        void Notify(string message, bool error = false);
    }
}
