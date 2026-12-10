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

        void OpenWithDefault(string path);

        /// <summary>Neues Fenster: Windows Terminal, sonst cmd /k. <c>command</c> null = nur eine Eingabeaufforderung im Ordner.</summary>
        void RunInTerminal(string? command, string workingDir);

        /// <summary>PNG-Bytes des Symbols; null = kein Symbol.</summary>
        byte[]? IconPng(string path, bool isDir, int size);

        /// <summary>Namen der Programme, die die Datei gerade halten; leer, wenn keines bekannt ist.</summary>
        IReadOnlyList<string> WhoLocks(string path);

        IDirWatcher Watch(string dir);
    }
}
