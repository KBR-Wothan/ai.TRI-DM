using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace Aitri.Views
{
    /// <summary>
    /// Stand eines Ziels nach dem letzten echten Lauf (ohne Probeläufe): Ergebnis übersetzt, Zeitpunkt, ausführliches Protokoll. <see cref="Stands"/>:
    /// nur bei verschlüsselten Zielen, Zahl der Stände und letzter Stand (<see cref="StandsText"/>), wie der letzte gelungene Lauf sie vorfand.
    /// </summary>
    public sealed record TargetRunState(string TargetId, string Result, DateTime? When, string? LogPath, bool Ok, string? Stands = null)
    {
        /// <summary>„12 Stände, letzter 2026-12-16 10:00“ (Ortszeit); ohne Zeitpunkt nur die Zahl.</summary>
        public static string StandsText(int count, DateTime? last) => last is DateTime t
            ? L.F("{0} Stände, letzter {1}", count, t.ToString(@"yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture))
            : L.F("{0} Stände", count);
    }

    /// <summary>
    /// Ergebnis des Probelaufs eines Ziels (R4): Fingerabdruck, den der Probelauf las (<see cref="TargetJob.Fingerprint"/>; bestätigt wird nur,
    /// wenn er noch gilt), Ergebnis übersetzt, <see cref="Ok"/> = in Ordnung oder mit Warnungen (nur dann bestätigbar), Zahl der Dateien zum
    /// Kopieren, Ändern und Löschen, die ersten <see cref="MaxShown"/> zu löschenden Pfade und die Zeilen für die Anzeige des Probelaufs.
    /// </summary>
    public sealed record TargetPreview(string TargetId, string TargetName, string Fingerprint, string Result, bool Ok, int New, int Changed, int Deleted,
        IReadOnlyList<string> Deletes, IReadOnlyList<string> Lines)
    {
        /// <summary>So viele zu löschende Pfade zeigt die Bestätigung.</summary>
        public const int MaxShown = 20;
    }

    /// <summary>Ein Cloud-Konto (rclone-Remote) als mögliches Ziel: Anzeigename, Art und Name des Remotes.</summary>
    public sealed record CloudAccount(string Name, JobTargetKind Kind, string Remote);

    /// <summary>
    /// Was die Fenster der Jobs mit Zielen – „Daten verteilen › Spiegeln“ (Plan U4) und „Resilienz › Daten sichern“, eines je Art – von ai.TRI brauchen: Jobs, Läufe, Probelauf, Verlauf, Konten, Prüfungen
    /// des Sicherungskerns. Die Fenster selbst kennen den Kern nicht (testbar ohne Windows).
    /// </summary>
    public interface ITargetJobHost
    {
        /// <summary>Die Art der Jobs dieses Fensters: „spiegeln“ oder „sichern“ (<see cref="TargetJobTexts.Mirror"/>, <see cref="TargetJobTexts.Backup"/>).</summary>
        string Kind { get; }

        /// <summary>Ein neuer, leerer Job dieser Art (<see cref="MirrorJob"/> bzw. <see cref="BackupJobDefinition"/>).</summary>
        TargetJob NewJob();

        /// <summary>Bei „sichern“: Verschlüsselung (Kennwort, Notfallblatt, Probe des Zielorts; Spec 4.5–4.8); sonst null.</summary>
        IBackupHost? Backup { get; }

        /// <summary>
        /// Warum ein echter Lauf das Ziel auslässt (nicht bestätigt; bei „sichern“: Notfallblatt nicht bestätigt), mit dem Weg dorthin – derselbe
        /// Text wie im Lauf.
        /// </summary>
        string NotConfirmedText(TargetJob job, JobTarget target);

        JobStore Jobs { get; }

        /// <summary>Läuft (oder wartet) der Job hier gerade?</summary>
        bool IsBusy(string jobName);

        /// <summary>Ein Lauf hat begonnen oder ist fertig (Name des Jobs); von beliebigem Thread.</summary>
        event Action<string>? RunChanged;

        /// <summary>
        /// Lauf von Hand mit <paramref name="options"/> (Abgleichlauf, einzelnes Ziel) in diesem Prozess starten (E18: Warteschlange mit
        /// Fortschritt und Abbruch), mit Meldung. UI-Thread. Kehrt gleich zurück; die Aufgabe endet mit dem Lauf und liefert sein Ergebnis
        /// (null = nicht gestartet oder abgebrochen) – nicht darauf warten, solange das Fenster gesperrt ist.
        /// </summary>
        Task<RunResult?> StartRunAsync(string jobName, JobRunOptions options);

        /// <summary>Bricht die Läufe des Jobs ab, die hier laufen oder warten (über das Token des Laufs; was erledigt ist, bleibt).</summary>
        void CancelRun(string jobName);

        /// <summary>
        /// Probelauf über den Lauf mit Optionen (<see cref="JobRunOptions.DryRun"/>, in diesem Prozess, mit Laufsperre): was ein Lauf jetzt je Ziel
        /// täte, ohne etwas zu ändern – je Ziel eine <see cref="TargetPreview"/> mit dem Fingerabdruck, den er aus dem gespeicherten Job las.
        /// <paramref name="targets"/>: nur diese Ziele (Ids), null = alle; <paramref name="full"/>: als Abgleichlauf (zählt alles, was der Abgleich
        /// löschen würde – für die Bestätigung vor einem Abgleichlauf). Bestätigt nie etwas. <paramref name="progress"/>: Fortschrittstext (beliebiger Thread). Abbruch über <paramref name="ct"/>. Im Hintergrund.
        /// </summary>
        Task<IReadOnlyList<TargetPreview>> DryRunAsync(TargetJob job, IReadOnlyCollection<string>? targets, bool full, Action<string> progress,
            CancellationToken ct);

        /// <summary>Stand je Ziel nach dem letzten echten Lauf (fehlt ein Ziel, ist es noch nie gelaufen). Liest Dateien: nicht auf dem UI-Thread.</summary>
        IReadOnlyList<TargetRunState> History(TargetJob job);

        /// <summary>Die eingerichteten Cloud-Konten. Liest Dateien: nicht auf dem UI-Thread.</summary>
        IReadOnlyList<CloudAccount> Accounts();

        /// <summary>Was gegen das Speichern spricht (Quellen fehlen oder doppelt, Ziel in einer Quelle, Ziele ineinander – auch mit anderen
        /// Spiegel-Jobs); leer = in Ordnung. Nicht auf dem UI-Thread.</summary>
        IReadOnlyList<string> Check(TargetJob job);

        /// <summary>Fester Unterordnername einer neuen Quelle am Ziel (aus dem Ordnernamen, eindeutig unter <paramref name="taken"/>).</summary>
        string SourceName(string path, IEnumerable<string> taken);

        /// <summary>Nach dem Löschen eines Jobs: seinen lokalen Stand und Verlauf im Datenordner entfernen.</summary>
        void Forget(TargetJob job);

        /// <summary>Ordnerwahl, modal zu <paramref name="owner"/>; null = abgebrochen.</summary>
        Task<string?> PickFolderAsync(Window owner, string title);

        /// <summary>Datei oder Ordner mit dem zugeordneten Programm öffnen (Protokoll, Zielordner).</summary>
        void Open(string path);

        void Notify(string text, bool error);

        /// <summary>Wartet für ein Ziel ein Abgleich (ein Abgleichlauf wurde abgebrochen)? Liest Dateien: nicht auf dem UI-Thread.</summary>
        bool FullPending(TargetJob job);

        /// <summary>Anmeldung eines neuen Cloud-Kontos (eigene Client-ID nur bei Google, sonst null).</summary>
        IAccountLogin NewLogin(JobTargetKind kind, string name, string? clientId, string? clientSecret);

        /// <summary>„Neu anmelden“ eines vorhandenen Kontos (abgelaufene Anmeldung).</summary>
        IAccountLogin Relogin(CloudAccount account);

        /// <summary>Abmelden: Anmeldung und Konto entfernen. Rückgabe: warum es nicht geht (Ziele nutzen das Konto) oder null. Nicht auf dem UI-Thread.</summary>
        string? SignOut(CloudAccount account);

        /// <summary>Hinweis vor der Anmeldung bei einem Anbieter (bei Google mit der Anleitung zur eigenen Client-ID).</summary>
        string LoginHint(JobTargetKind kind);

        /// <summary>
        /// Zielvergleich (Spec 4.10, U16): die Quelle für die Vergleichsansicht zu Ziel <paramref name="t"/> des gespeicherten Jobs
        /// <paramref name="job"/> (per Id). Verschlüsselt, entfernt oder nicht lesbar: null und <paramref name="whyNot"/> mit Grund (bei
        /// verschlüsselten Zielen der Weg „Wiederherstellen …“, <see cref="TargetJobTexts.CompareEncrypted"/>) – ein verschlüsseltes Ziel wird
        /// abgelehnt, bevor irgendetwas gelesen wird. Liest sonst den Job: nicht auf dem UI-Thread.
        /// </summary>
        ITargetCompareSource? CompareSource(TargetJob job, JobTarget t, out string? whyNot);

        /// <summary>Zeigt den Zielvergleich in der Vergleichsansicht des Hauptfensters (nur lesen; F5 auf der Zielseite: „Kopie holen“). UI-Thread.</summary>
        void OpenCompare(ITargetCompareSource source);
    }

    /// <summary>Wo eine Anmeldung steht: Frage an den Nutzer, Programm antwortet selbst, fertig, gescheitert, abgebrochen.</summary>
    public enum AccountLoginPhase { Ask, Auto, Done, Failed, Cancelled }

    /// <summary>
    /// Ablauf einer Cloud-Anmeldung über rclone (ohne Oberfläche). <see cref="Start"/>, <see cref="Send"/> und <see cref="CleanUp"/> rufen rclone
    /// auf und gehören in einen Hintergrund-Thread – <see cref="Send"/> wartet bei der Browser-Anmeldung, bis sie fertig ist; <see cref="Cancel"/>
    /// geht aus jedem Thread und beendet einen laufenden Aufruf.
    /// </summary>
    public interface IAccountLogin
    {
        CloudAccount Account { get; }
        AccountLoginPhase Phase { get; }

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
