using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    public enum DirChangeKind { Created, Deleted, Changed, Renamed, Overflow }

    /// <summary>Eine Änderung in einem überwachten Ordner. <c>Name</c> ist relativ zum Ordner, <c>OldName</c> nur bei Renamed gesetzt.</summary>
    public sealed record DirChange(DirChangeKind Kind, string Name, string? OldName);

    /// <summary>Ein Pfad, der nicht in den Papierkorb kam (er liegt unverändert dort, wo er war). Message ist bereits übersetzt.</summary>
    public sealed record RecycleFailure(string Path, FsError Error, string Message);

    /// <summary>Überwacht einen Ordner. Änderungen kommen gebündelt (höchstens alle 200 ms) auf einem Hintergrundthread.</summary>
    public interface IDirWatcher : IDisposable
    {
        event Action<IReadOnlyList<DirChange>> Changed;
    }

    /// <summary>
    /// Ergebnis von <see cref="IShell.ShowSystemContextMenuAsync(IReadOnlyList{string}, nint, int, int, SystemMenuOptions, CancellationToken)"/>: ein Eintrag gewählt (<c>Done</c>; ausgeführt wird er danach), das Menü
    /// ohne Wahl geschlossen oder abgebrochen (<c>Dismissed</c>), für diese Pfade gibt es keins (<c>Unavailable</c>), oder der Aufbau
    /// dauerte zu lange (<c>TimedOut</c>, z. B. Netzlaufwerk oder eine hängende Erweiterung).
    /// </summary>
    public enum SystemMenuResult { Done, Dismissed, Unavailable, TimedOut }

    /// <summary>
    /// Wie das Kontextmenü des Systems aufgebaut wird: <c>Background</c> – das Menü der freien Fläche eines Ordners statt das seiner Einträge;
    /// <c>ExtendedVerbs</c> – mit den erweiterten Einträgen (wie Umschalt+Rechtsklick im Explorer).
    /// </summary>
    [Flags]
    public enum SystemMenuOptions { None = 0, Background = 1, ExtendedVerbs = 2 }

    /// <summary>Dienste des Betriebssystems rund um Papierkorb, Programme, Symbole, Sperren und Ordnerüberwachung.</summary>
    public interface IShell
    {
        /// <summary>False bei Netzlaufwerk, Wechseldatenträger ohne Papierkorb oder Pfad &gt; 260 Zeichen.</summary>
        bool CanRecycle(string path);

        /// <summary>
        /// Verschiebt in den Papierkorb, ohne Rückfragen der Shell, und löscht nie endgültig. Leere Liste = alles liegt im Papierkorb;
        /// schon fehlende Pfade gelten als erledigt. Was nicht in den Papierkorb kam, bleibt liegen und steht mit eigener Ursache in der Liste.
        /// Nur Fehler ohne Datei (z. B. Shell nicht startbar) werden als <see cref="FsException"/> geworfen.
        /// </summary>
        IReadOnlyList<RecycleFailure> Recycle(IReadOnlyList<string> paths);

        /// <summary>
        /// Holt ein Element aus dem Papierkorb an seinen Originalort zurück: das älteste mit diesem Originalpfad, das nach
        /// <paramref name="recycledAfterUtc"/> − 5 s gelöscht wurde (eine Ortszeit wird umgerechnet) – also das selbst gelöschte, nicht
        /// eine später am selben Ort entstandene und anderswo gelöschte Fassung. Null = zurückgeholt. Überschrieben wird nie: Ist der
        /// Originalpfad belegt, bleibt alles, wie es ist (<see cref="FsError.AlreadyExists"/>); nichts Passendes im Papierkorb →
        /// <see cref="FsError.NotFound"/>.
        /// </summary>
        RecycleFailure? RestoreFromRecycleBin(string originalPath, DateTime recycledAfterUtc);

        /// <summary>
        /// Fände <see cref="RestoreFromRecycleBin"/> ein Element? Dieselbe Suche (das älteste mit diesem Originalpfad ab
        /// <paramref name="recycledAfterUtc"/> − 5 s), ohne etwas zu verschieben; ob der Originalpfad frei ist, prüft sie nicht.
        /// Nicht lesbarer Papierkorb: false.
        /// </summary>
        bool CanRestoreFromRecycleBin(string originalPath, DateTime recycledAfterUtc);

        void OpenWithDefault(string path);

        /// <summary>
        /// Öffnet die Datei zum Bearbeiten (Verb „edit“). False: ihr Typ hat dafür nichts eingetragen – dann ist nichts gestartet; ob sie
        /// stattdessen geöffnet werden darf, entscheidet der Aufrufer (eine ausführbare Datei zu „öffnen“ hieße, sie zu starten).
        /// </summary>
        bool EditWithDefault(string path);

        /// <summary>
        /// Startet „öffnen“ bei diesem Dateityp ein Programm (Programme, Installationspakete, Skripte, Verknüpfungen …)? Es zählt die Endung
        /// des Namens wie beim System; mindestens die Liste des Kerns (<see cref="ViewCommands.IsActiveType"/>), dazu, was das System selbst
        /// für gefährlich hält. Ein Name ohne Endung: false.
        /// </summary>
        bool IsDangerousType(string path);

        /// <summary>
        /// Startet ein externes Programm (Betrachter/Editor) für <paramref name="path"/>, ohne weiteres Fenster als das des Programms.
        /// <c>%1</c> in <paramref name="arguments"/> steht für den Pfad in Anführungszeichen; fehlt es, wird der Pfad angehängt.
        /// </summary>
        void OpenWith(string program, string arguments, string path, string workingDir);

        /// <summary>
        /// Neues Fenster im Ordner: Windows Terminal, sonst mit Befehl <c>cmd /k</c>, ohne Befehl (<c>command</c> null, „Terminal hier“)
        /// PowerShell.
        /// </summary>
        void RunInTerminal(string? command, string workingDir);

        /// <summary>
        /// Wie <see cref="RunInTerminal(string?, string)"/>, mit der gewählten Shell, mit oder ohne Windows Terminal und auf Wunsch als
        /// Administrator (<see cref="TerminalOptions.Admin"/>, nur wenn <see cref="CanRunAsAdmin"/>; bricht der Nutzer die Rückfrage der
        /// Benutzerkontensteuerung ab, startet nichts und es gibt keinen Fehler). Fehlt die gewählte Shell: <see cref="FsException"/>.
        /// </summary>
        void RunInTerminal(string? command, string workingDir, TerminalOptions options) => RunInTerminal(command, workingDir);

        /// <summary>Welche Shells und ob Windows Terminal installiert sind (sieht nur an festen, lokalen Orten nach).</summary>
        TerminalInfo DetectTerminals() => TerminalInfo.None;

        /// <summary>Lässt sich ein Terminal als Administrator starten (Windows: Benutzerkontensteuerung)?</summary>
        bool CanRunAsAdmin => false;

        /// <summary>Gibt es das Eigenschaftenfenster des Systems (<see cref="ShowProperties"/>)?</summary>
        bool CanShowProperties => false;

        /// <summary>
        /// Eigenschaftenfenster des Systems: ein Pfad – seine Eigenschaften; mehrere (alle im selben Ordner) – ein gemeinsames Fenster. Kehrt
        /// zurück, sobald das Fenster angefordert ist (es bleibt offen, bis der Nutzer es schließt); kann blockieren (Netzlaufwerk), also nie
        /// auf dem UI-Thread rufen. Fehler: <see cref="FsException"/>.
        /// </summary>
        void ShowProperties(IReadOnlyList<string> paths) => throw new NotSupportedException();

        /// <summary>Gibt es das Kontextmenü des Systems (<see cref="ShowSystemContextMenuAsync(IReadOnlyList{string}, nint, int, int, SystemMenuOptions, CancellationToken)"/>, „Weitere Optionen (Windows)“)?</summary>
        bool HasSystemContextMenu => false;

        /// <summary>
        /// Zeigt das Kontextmenü des Systems für <paramref name="paths"/> (alle im selben Ordner) an der Bildschirmstelle
        /// (<paramref name="screenX"/>, <paramref name="screenY"/>, physische Pixel) und führt den gewählten Eintrag aus.
        /// <paramref name="ownerWindow"/>: das Fenster, das danach wieder aktiv wird (0 = keins). Kehrt sofort mit einer Aufgabe zurück –
        /// Aufbau und Anzeige laufen auf einem eigenen Faden, der aufrufende Thread wartet nie; <paramref name="ct"/> schließt das Menü.
        /// </summary>
        Task<SystemMenuResult> ShowSystemContextMenuAsync(IReadOnlyList<string> paths, nint ownerWindow, int screenX, int screenY, CancellationToken ct)
            => Task.FromResult(SystemMenuResult.Unavailable);

        /// <summary>
        /// Wie <see cref="ShowSystemContextMenuAsync(IReadOnlyList{string}, nint, int, int, CancellationToken)"/> mit <paramref name="options"/>:
        /// <see cref="SystemMenuOptions.Background"/> – <paramref name="paths"/> ist genau ein Ordner, gezeigt wird das Menü seiner freien
        /// Fläche (Neu, Einfügen …), nie das des Ordners als Eintrag (dort stünde „Löschen“ für den Ordner, in dem man steht);
        /// <see cref="SystemMenuOptions.ExtendedVerbs"/> – auch die erweiterten Einträge (Umschalt+Rechtsklick). Vorgabe: ohne Optionen wie
        /// die Grundform, ein Hintergrundmenü gibt es nicht.
        /// </summary>
        Task<SystemMenuResult> ShowSystemContextMenuAsync(IReadOnlyList<string> paths, nint ownerWindow, int screenX, int screenY,
            SystemMenuOptions options, CancellationToken ct)
            => (options & SystemMenuOptions.Background) != 0
                ? Task.FromResult(SystemMenuResult.Unavailable)
                : ShowSystemContextMenuAsync(paths, ownerWindow, screenX, screenY, ct);

        /// <summary>
        /// Gibt es den Dialog „Öffnen mit“ des Systems (<see cref="ShowOpenWith"/>)? Nur unter Windows. Das Eigenschaftenfenster meldet
        /// <see cref="CanShowProperties"/>.
        /// </summary>
        bool HasSystemDialogs => false;

        /// <summary>
        /// Zeigt den Dialog „Öffnen mit“ des Systems für eine Datei: das gewählte Programm öffnet sie. Kehrt zurück, wenn der Dialog zu ist.
        /// Ohne <see cref="HasSystemDialogs"/>: <see cref="NotSupportedException"/>.
        /// </summary>
        void ShowOpenWith(string path) => throw new NotSupportedException();

        /// <summary>PNG-Bytes des Symbols; null = kein Symbol.</summary>
        byte[]? IconPng(string path, bool isDir, int size);

        /// <summary>Namen der Programme, die die Datei gerade halten; leer, wenn keines bekannt ist.</summary>
        IReadOnlyList<string> WhoLocks(string path);

        IDirWatcher Watch(string dir);

        /// <summary>
        /// Überwacht einen Ordner samt allen Unterordnern (Suchindex). <see cref="DirChange.Name"/> und <see cref="DirChange.OldName"/> sind
        /// relativ zu <paramref name="dir"/>, mit dem Trennzeichen der Plattform zwischen den Ordnern (z. B. „Sub\a.pdf“). Überlauf oder ein Ordner,
        /// der nicht mehr erreichbar ist: <see cref="DirChangeKind.Overflow"/>. Fehlt der Ordner: <see cref="FsException"/>.
        /// </summary>
        IDirWatcher WatchTree(string dir);
    }
}
