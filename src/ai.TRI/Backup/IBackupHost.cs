using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace Aitri.Views
{
    /// <summary>Was am Ort eines verschlüsselten Ziels liegt (Spec 4.8): leer, eine verschlüsselte Sicherung, etwas anderes, nicht erreichbar.</summary>
    public enum TargetFolderState { Empty, Repository, Foreign, Unreachable }

    /// <summary>
    /// Ergebnis der Prüfung eines Zielorts ohne Kennwort: Zustand, Text (bei <see cref="TargetFolderState.Foreign"/> und
    /// <see cref="TargetFolderState.Unreachable"/> der Grund). Marken kennt die Prüfung ohne Kennwort nicht; die liefert
    /// <see cref="IBackupHost.ConnectAsync"/>.
    /// </summary>
    public sealed record RepoProbe(TargetFolderState State, string Message);

    /// <summary>
    /// Ergebnis von „Vorhandene Sicherung verbinden“: <see cref="Error"/> null = das Kennwort öffnet die Sicherung; dann ihre Kennung und die
    /// Marken ihrer Stände (ai.TRI und ArchiveManager; leer = noch keine Stände). <see cref="WrongPassword"/>: der Fehler ist ein falsches
    /// Kennwort (nicht: nicht erreichbar, gesperrt, Zeitgrenze).
    /// </summary>
    public sealed record RepoConnect(string? Error, string RepoId, IReadOnlyList<string> Tags, bool WrongPassword = false);

    /// <summary>
    /// Die Marken einer verbundenen Sicherung (für „Marke der Stände …“, Schlussprüfung B-M10): <see cref="Current"/> die gemerkte, unter der dieser
    /// Job sichert, <see cref="Own"/> die eigene Marke des Jobs, <see cref="Tags"/> die Marken der Stände dort (leer = noch keine Stände),
    /// <see cref="Others"/> Marken, unter denen ein anderer Job dieses Einstellungsorts in dieselbe Sicherung sichert (Marke → Name des Jobs).
    /// </summary>
    public sealed record RepoTags(string Current, string Own, IReadOnlyList<string> Tags, IReadOnlyDictionary<string, string>? Others = null);

    /// <summary>Ein Ziel, an dem der Schlüssel eines eingegebenen Kennworts als „alter Schlüssel“ vermerkt ist (nach einem Kennwortwechsel).</summary>
    public sealed record OldKeyHit(string TargetId, string TargetName, string KeyId);

    /// <summary>
    /// Ergebnis der Prüfung von „Kennwort eingeben“: <see cref="AnyBound"/> = der Job hat mindestens ein verschlüsseltes Ziel mit gemerkter
    /// Sicherung (sonst lässt sich nichts prüfen); <see cref="Error"/> null = das Kennwort öffnet mindestens eine gebundene Sicherung und keine
    /// lehnt es ab. <see cref="OldKeys"/>: dort ist sein Schlüssel als alter Schlüssel vermerkt – es ist ein früheres Kennwort.
    /// </summary>
    public sealed record PasswordEntryCheck(bool AnyBound, string? Error, IReadOnlyList<OldKeyHit> OldKeys);

    /// <summary>
    /// Was die Oberfläche der Verschlüsselung (Job-Dialog, Notfallblatt, Kennwort ändern und eingeben; Spec 4.5–4.8) von ai.TRI braucht. Die
    /// Dialoge kennen den Sicherungskern nicht (testbar ohne Windows und ohne restic). Jeder Aufruf mit Datei, restic oder rclone läuft im
    /// Hintergrund; das Kennwort steht in keiner Meldung, keinem Argument und keinem Protokoll.
    /// </summary>
    public interface IBackupHost
    {
        /// <summary>Was liegt am Ort des Ziels (ohne Kennwort, nur lesend)? Abbruch über <paramref name="ct"/>.</summary>
        Task<RepoProbe> ProbeAsync(JobTarget t, CancellationToken ct);

        /// <summary>Öffnet die Sicherung am Ort des Ziels lesend mit <paramref name="password"/>: Kennung und Marken, sonst der Grund.</summary>
        Task<RepoConnect> ConnectAsync(JobTarget t, string password, CancellationToken ct);

        /// <summary>
        /// „Kennwort eingeben“: prüft <paramref name="password"/> lesend gegen jede gemerkte Sicherung der verschlüsselten Ziele des Jobs und
        /// sieht nach, ob sein Schlüssel dort als alter Schlüssel vermerkt ist. Speichert nichts.
        /// </summary>
        Task<PasswordEntryCheck> CheckPasswordAsync(BackupJobDefinition job, string password, CancellationToken ct);

        /// <summary>Das Notfallblatt (HTML) zum Job mit <paramref name="password"/>; ruft restic für die Version auf – nur so, im Hintergrund (F7).</summary>
        Task<string> SheetHtmlAsync(BackupJobDefinition job, string password, CancellationToken ct);

        /// <summary>Speichert das Notfallblatt unter <paramref name="path"/> (ai.TRI behält keine Kopie).</summary>
        Task SaveSheetAsync(string path, string html);

        /// <summary>Das abgelegte Kennwort des Jobs (Zustand und Wert); ein Lesefehler wirft (kein „fehlt“).</summary>
        Task<JobSecret> ReadSecretAsync(Guid jobId);

        /// <summary>Legt das Kennwort des Jobs ab (ersetzt ein vorhandenes).</summary>
        Task WriteSecretAsync(Guid jobId, string password);

        /// <summary>Warum sich das Kennwort jetzt nicht ändern lässt (Job läuft oder wartet, eine Sicherung läuft); null = es geht.</summary>
        Task<string?> PasswordChangeBlockerAsync(BackupJobDefinition job);

        /// <summary>
        /// Ändert das Kennwort des gespeicherten Jobs (Spec 4.7; speichert selbst den neuen Kennwortstand, alle verschlüsselten Ziele sind danach
        /// unbestätigt). Rückgabe: was geschah (für den Nutzer). Wirft mit Grund, wenn nichts geändert wurde (<see cref="InvalidOperationException"/>,
        /// <see cref="ArgumentException"/>, abgebrochen: <see cref="OperationCanceledException"/>) – dann gilt das bisherige Kennwort.
        /// </summary>
        Task<string> ChangePasswordAsync(Guid jobId, string newPassword, IProgress<string> progress, CancellationToken ct);

        /// <summary>Dateidialog „Speichern unter“ für das Notfallblatt; null = abgebrochen.</summary>
        Task<string?> PickSavePathAsync(Window owner, string suggestedName);

        /// <summary>Entfernt das Kennwort des Jobs (nur mit dem Job, Spec 4.5).</summary>
        Task DeleteSecretAsync(Guid jobId);

        /// <summary>
        /// Ort oder Konto eines verschlüsselten Ziels geändert: liegt am neuen Ort <paramref name="after"/> dieselbe Sicherung wie die gemerkte des
        /// Ziels <paramref name="before"/>? null = ja (oder das Ziel hat noch keine Sicherung); sonst der Grund.
        /// </summary>
        Task<string?> SameRepositoryAsync(BackupJobDefinition job, JobTarget before, JobTarget after, CancellationToken ct);

        /// <summary>Merkt die verbundene Sicherung (Kennung und Marke; null = die eigene Marke des Jobs) für das Ziel eines gespeicherten Jobs.</summary>
        Task BindAsync(Guid jobId, string targetId, string repoId, string? tag);

        /// <summary>
        /// Die Marken der verbundenen Sicherung des gespeicherten verschlüsselten Ziels <paramref name="t"/> (lesend, mit dem abgelegten Kennwort, im
        /// Hintergrund, abbrechbar). Keine Bindung, Kennwort fehlt, andere Sicherung am Ort, restic gescheitert: <see cref="InvalidOperationException"/>
        /// mit fertigem Text; abgebrochen: <see cref="OperationCanceledException"/>.
        /// </summary>
        Task<RepoTags> TagsAsync(BackupJobDefinition job, JobTarget t, CancellationToken ct);

        /// <summary>
        /// „Marke der Stände …“ (Jobs immer änderbar, Schlussprüfung B-M10): das Ziel des gespeicherten Jobs setzt künftig die Stände mit
        /// <paramref name="tag"/> fort. Erst wird sein Notfallblatt unbestätigt (die Befehle nennen die Marke), dann die Marke gemerkt; die lokal
        /// gezählten Stände gelten nicht mehr. Fehler: <see cref="InvalidOperationException"/> bzw. Dateifehler.
        /// </summary>
        Task RetagAsync(Guid jobId, string targetId, string tag);

        /// <summary>
        /// Das eingegebene (frühere) Kennwort gilt wieder: seine Schlüssel nicht mehr als alte Schlüssel vermerken (sonst versuchte jeder Lauf
        /// vergeblich, den Schlüssel zu entfernen, mit dem er gerade arbeitet) und einen neuen Kennwortstand setzen – das bestätigte Notfallblatt
        /// gehört zu einem anderen Kennwort, das Blatt zum abgelegten ist neu zu bestätigen.
        /// </summary>
        Task KeepKeysAsync(Guid jobId, IReadOnlyList<OldKeyHit> keys);

        // ---------- Wiederherstellen (Spec 4.9) ----------

        /// <summary>
        /// Die Stände des verschlüsselten Ziels <paramref name="t"/> mit seiner Marke, neueste zuerst (restic im Hintergrund, Job und Ziel frisch
        /// aus dem Speicher). Kennwort fehlt oder nicht lesbar, Ziel entfernt, restic gescheitert: <see cref="InvalidOperationException"/> mit
        /// fertigem Text (restic wird ohne Kennwort nicht gestartet); abgebrochen: <see cref="OperationCanceledException"/>.
        /// </summary>
        Task<IReadOnlyList<SnapshotInfo>> SnapshotsAsync(BackupJobDefinition job, JobTarget t, CancellationToken ct);

        /// <summary>Darf in <paramref name="dir"/> wiederhergestellt werden (vollständiger Pfad, nicht vorhanden oder leer, außerhalb der Quellen und
        /// des Ziels)? null = ja, sonst der Grund. Im Hintergrund, ohne restic.</summary>
        Task<string?> CheckDestinationAsync(BackupJobDefinition job, JobTarget t, string dir);

        /// <summary>
        /// Stellt den Stand <paramref name="snapshotId"/> – ganz (<paramref name="includePath"/> null) oder nur die Quelle mit diesem Pfad – in
        /// <paramref name="dir"/> wieder her, als Auftrag der Warteschlange (<see cref="RestoreQueueJob"/>). Der Auftrag liest Job, Ziel und Kennwort
        /// beim Start neu und prüft den Ordner unmittelbar vorher erneut; das Ende meldet ein Hinweis.
        /// </summary>
        void StartRestore(BackupJobDefinition job, JobTarget t, string snapshotId, string? includePath, string dir);
    }
}
