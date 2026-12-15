using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace Aitri.Views
{
    /// <summary>Stand eines Ziels nach dem letzten echten Lauf (ohne Probeläufe): Ergebnis übersetzt, Zeitpunkt, ausführliches Protokoll.</summary>
    public sealed record MirrorTargetState(string TargetId, string Result, DateTime? When, string? LogPath, bool Ok);

    /// <summary>Ein Cloud-Konto (rclone-Remote) als mögliches Ziel: Anzeigename, Art und Name des Remotes.</summary>
    public sealed record MirrorAccount(string Name, MirrorTargetKind Kind, string Remote);

    /// <summary>
    /// Was die Fenster von „Daten verteilen › Spiegeln“ (Plan U4) von ai.TRI brauchen: Jobs, Läufe, Probelauf, Verlauf, Konten, Prüfungen
    /// des Sicherungskerns. Die Fenster selbst kennen den Kern nicht (testbar ohne Windows).
    /// </summary>
    public interface IMirrorHost
    {
        JobStore Jobs { get; }

        /// <summary>Läuft (oder wartet) der Job hier gerade?</summary>
        bool IsBusy(string jobName);

        /// <summary>Ein Lauf hat begonnen oder ist fertig (Name des Jobs); von beliebigem Thread.</summary>
        event Action<string>? RunChanged;

        /// <summary>Lauf von Hand starten (Infobereich oder Warteschlange), mit Meldung. UI-Thread.</summary>
        Task StartRunAsync(string jobName);

        /// <summary>
        /// Probelauf: was ein Lauf jetzt je Ziel täte, ohne etwas zu ändern – je Ziel eine Kopfzeile, dann die geplanten Änderungen („+ “ neu,
        /// „* “ geändert, „- “ gelöscht). <paramref name="progress"/>: Fortschrittstext (beliebiger Thread). Im Hintergrund.
        /// </summary>
        Task<IReadOnlyList<string>> DryRunAsync(MirrorJob job, Action<string> progress, CancellationToken ct);

        /// <summary>Stand je Ziel nach dem letzten echten Lauf (fehlt ein Ziel, ist es noch nie gelaufen). Liest Dateien: nicht auf dem UI-Thread.</summary>
        IReadOnlyList<MirrorTargetState> History(MirrorJob job);

        /// <summary>Die eingerichteten Cloud-Konten. Liest Dateien: nicht auf dem UI-Thread.</summary>
        IReadOnlyList<MirrorAccount> Accounts();

        /// <summary>Was gegen das Speichern spricht (Quellen fehlen oder doppelt, Ziel in einer Quelle, Ziele ineinander – auch mit anderen
        /// Spiegel-Jobs); leer = in Ordnung. Nicht auf dem UI-Thread.</summary>
        IReadOnlyList<string> Check(MirrorJob job);

        /// <summary>Fester Unterordnername einer neuen Quelle am Ziel (aus dem Ordnernamen, eindeutig unter <paramref name="taken"/>).</summary>
        string SourceName(string path, IEnumerable<string> taken);

        /// <summary>Nach dem Löschen eines Jobs: seinen lokalen Stand und Verlauf im Datenordner entfernen.</summary>
        void Forget(MirrorJob job);

        /// <summary>Ordnerwahl, modal zu <paramref name="owner"/>; null = abgebrochen.</summary>
        Task<string?> PickFolderAsync(Window owner, string title);

        /// <summary>Datei oder Ordner mit dem zugeordneten Programm öffnen (Protokoll, Zielordner).</summary>
        void Open(string path);

        void Notify(string text, bool error);

        /// <summary>Abgleichlauf anfordern: Der nächste Lauf jedes Ziels vergleicht Quelle und Ziel vollständig. Schreibt Dateien: nicht auf dem UI-Thread.</summary>
        void RequestFull(MirrorJob job);

        /// <summary>Wartet für ein Ziel ein Abgleich (angefordert oder abgebrochen)? Liest Dateien: nicht auf dem UI-Thread.</summary>
        bool FullPending(MirrorJob job);

        /// <summary>Anmeldung eines neuen Cloud-Kontos (eigene Client-ID nur bei Google, sonst null).</summary>
        IMirrorLogin NewLogin(MirrorTargetKind kind, string name, string? clientId, string? clientSecret);

        /// <summary>„Neu anmelden“ eines vorhandenen Kontos (abgelaufene Anmeldung).</summary>
        IMirrorLogin Relogin(MirrorAccount account);

        /// <summary>Abmelden: Anmeldung und Konto entfernen. Rückgabe: warum es nicht geht (Ziele nutzen das Konto) oder null. Nicht auf dem UI-Thread.</summary>
        string? SignOut(MirrorAccount account);

        /// <summary>Hinweis vor der Anmeldung bei einem Anbieter (bei Google mit der Anleitung zur eigenen Client-ID).</summary>
        string LoginHint(MirrorTargetKind kind);
    }

    /// <summary>Wo eine Anmeldung steht: Frage an den Nutzer, Programm antwortet selbst, fertig, gescheitert, abgebrochen.</summary>
    public enum MirrorLoginPhase { Ask, Auto, Done, Failed, Cancelled }

    /// <summary>
    /// Ablauf einer Cloud-Anmeldung über rclone (ohne Oberfläche). <see cref="Start"/>, <see cref="Send"/> und <see cref="CleanUp"/> rufen rclone
    /// auf und gehören in einen Hintergrund-Thread – <see cref="Send"/> wartet bei der Browser-Anmeldung, bis sie fertig ist; <see cref="Cancel"/>
    /// geht aus jedem Thread und beendet einen laufenden Aufruf.
    /// </summary>
    public interface IMirrorLogin
    {
        MirrorAccount Account { get; }
        MirrorLoginPhase Phase { get; }

        /// <summary>Bei Failed: was schiefging.</summary>
        string Error { get; }

        /// <summary>Bei Ask: die Frage (übersetzte Erklärung, dazu ggf. rclones Einwand).</summary>
        string Question { get; }

        /// <summary>Bei Ask: Auswahl (Wert, Anzeigetext); leer = freie Eingabe.</summary>
        IReadOnlyList<KeyValuePair<string, string>> Choices { get; }

        /// <summary>Bei Ask: Vorgabe für die Antwort.</summary>
        string? Default { get; }

        /// <summary>Bei Ask: verdeckte Eingabe.</summary>
        bool Secret { get; }

        /// <summary>Bei Auto: Startet die nächste Antwort des Programms die Anmeldung im Browser?</summary>
        bool OpensBrowser { get; }

        void Start();
        void Send(string? answer);
        void Cancel();

        /// <summary>Nach Abbruch oder Fehler: ein dabei neu angelegtes Konto in rclone wieder entfernen.</summary>
        void CleanUp();
    }
}
