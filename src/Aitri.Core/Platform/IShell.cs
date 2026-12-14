using System;
using System.Collections.Generic;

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

        /// <summary>Neues Fenster: Windows Terminal, sonst cmd /k. <c>command</c> null = nur eine Eingabeaufforderung im Ordner.</summary>
        void RunInTerminal(string? command, string workingDir);

        /// <summary>
        /// Gibt es die Dialoge des Systems „Eigenschaften“ und „Öffnen mit“ (<see cref="ShowProperties"/>, <see cref="ShowOpenWith"/>)?
        /// Nur unter Windows.
        /// </summary>
        bool HasSystemDialogs => false;

        /// <summary>
        /// Zeigt den Eigenschaften-Dialog des Systems für eine Datei oder einen Ordner (wie Alt+Eingabe im Explorer). Kehrt zurück, sobald
        /// er offen ist. Ohne <see cref="HasSystemDialogs"/>: <see cref="NotSupportedException"/>.
        /// </summary>
        void ShowProperties(string path) => throw new NotSupportedException();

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
