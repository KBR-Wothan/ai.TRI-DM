using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Aitri
{
    public enum DriveKind { Fixed, Removable, Network, Optical, Other }

    /// <summary>Ein Laufwerk. Free/Total sind 0, wenn kein Datenträger bereit ist.</summary>
    public sealed record DriveEntry(string Root, string Label, DriveKind Kind, long Free, long Total);

    /// <summary>
    /// Alles, was der Dateimanager vom Dateisystem braucht. Fehler werden als <see cref="FsException"/> gemeldet.
    /// Pfade sind vollständig (Laufwerk oder UNC); Namen werden unverändert behandelt (auch mit Leerzeichen oder
    /// Punkt am Ende, auch überlange Pfade).
    /// </summary>
    public interface IFileSystem
    {
        /// <summary>Vergleich von Namen und Pfaden (unter Windows ohne Beachtung der Groß-/Kleinschreibung).</summary>
        StringComparer NameComparer { get; }

        /// <summary>Einträge eines Ordners ohne "." und "..", träge gelesen. Fehler (auch ein fehlender Ordner) treten beim Aufzählen auf.</summary>
        IEnumerable<FileEntry> Enumerate(string dir, CancellationToken ct);

        /// <summary>Null, wenn es den Eintrag nicht gibt.</summary>
        FileEntry? Stat(string path);

        /// <summary>Legt genau einen Ordner an (der übergeordnete muss existieren); scheitert bei vorhandenem Namen mit AlreadyExists.</summary>
        void CreateDirectory(string path);

        /// <summary>Legt eine leere Datei an; scheitert bei vorhandenem Namen mit AlreadyExists.</summary>
        void CreateFile(string path);

        /// <summary>
        /// Benennt innerhalb eines Laufwerks um (auch nur Groß-/Kleinschreibung). Mit replace wird eine vorhandene Datei ersetzt.
        /// Mit durable wird die Umbenennung mit Durchschreiben angefordert und danach der Zielordner bestmöglich auf den Datenträger
        /// geschrieben (Windows: MOVEFILE_WRITE_THROUGH, dann FlushFileBuffers auf den Ordner) – Verschieben verlangt das, bevor es die
        /// Quelle löscht. Zugesichert ist es nur so weit, wie das Dateisystem es unterstützt: lokal (NTFS) ja, auf einem Netzlaufwerk
        /// (SMB/Samba) entscheidet der Server. Deshalb löscht das Programm nie eine Teildatei, die es nicht selbst angelegt hat.
        /// </summary>
        void Rename(string from, string to, bool replace, bool durable = false);

        /// <summary>
        /// Bezeichnen beide Pfade dieselbe Datei bzw. denselben Ordner auf dem Datenträger – auch über verschiedene Wege (Netzlaufwerk
        /// und UNC-Pfad, Verzweigung, subst, andere Groß-/Kleinschreibung)? Verknüpfungen werden dabei verfolgt. Fehlt einer der Pfade:
        /// false. Andere Fehler als <see cref="FsException"/>.
        /// </summary>
        bool IsSameFile(string a, string b);

        void DeleteFile(string path);
        void DeleteEmptyDirectory(string path);

        Stream OpenRead(string path);

        /// <summary>
        /// Legt eine Datei zum Schreiben an; ohne overwrite scheitert sie bei vorhandenem Namen mit AlreadyExists. Erwartet wird ein
        /// <see cref="FileStream"/> (Verschieben schreibt mit Flush(true) bis auf den Datenträger, bevor es die Quelle löscht); ein
        /// anderer Strom muss schon mit Flush() bis auf den Datenträger schreiben.
        /// </summary>
        Stream Create(string path, bool overwrite);

        /// <summary>Setzt Zeiten (UTC) und, wenn angegeben, die änderbaren Attribute (Schreibschutz, Versteckt, System, Archiv).</summary>
        void SetMetadata(string path, DateTime modifiedUtc, DateTime createdUtc, FileAttributes? attributes);

        /// <summary>
        /// Setzt die Zeiten (UTC) über den noch offenen Schreibstrom aus <see cref="Create"/> – wie der Explorer, ohne zweites Öffnen der
        /// Datei (das manche virtuellen Laufwerke nicht können). False = mit diesem Strom nicht möglich (dann bleibt es bei
        /// <see cref="SetMetadata"/> nach dem Schließen). Fehler als <see cref="FsException"/>. Standard: false.
        /// </summary>
        bool SetTimes(Stream written, DateTime modifiedUtc, DateTime createdUtc) => false;

        /// <summary>Freier Platz des Laufwerks in Byte, -1 wenn unbekannt.</summary>
        long FreeSpace(string dir);

        /// <summary>
        /// Hält ein anderes Programm die Datei gerade offen (etwa ein Scanner, der noch schreibt)? Prüft durch Öffnen ohne Mitbenutzung;
        /// nur eine Freigabeverletzung heißt true. Fehlt die Datei oder ist sie nicht lesbar: <see cref="FsException"/>.
        /// </summary>
        bool IsInUse(string path);

        bool SameVolume(string a, string b);
        bool IsNetwork(string path);
        IReadOnlyList<DriveEntry> Drives();

        /// <summary>Null = Name gültig, sonst die übersetzte Meldung, warum nicht.</summary>
        string? ValidateName(string name);

        /// <summary>
        /// Der Pfad nach Auflösung von Verknüpfungen, Verzweigungen (Junctions), Kurznamen (8.3), Laufwerkszuordnungen und Schreibweise – so,
        /// wie er auf dem Datenträger heißt (vollständig, ohne \\?\-Präfix). Null, wenn es ihn nicht gibt oder er nicht zugänglich ist (auch
        /// eine Verknüpfung, deren Ziel fehlt). Andere Fehler als <see cref="FsException"/>. Standard (ohne Auflösung): der Pfad selbst,
        /// wenn es ihn gibt – aber null (vorsichtig „nicht gefunden“), sobald er selbst oder ein Ordner darüber eine Verknüpfung ist
        /// (<see cref="FileEntry.IsLink"/>): ohne echte Auflösung könnte ein Link sonst aus einer MCP-Freigabe hinausführen. Eine Plattform
        /// mit Links muss das überschreiben.
        /// </summary>
        string? FinalPath(string path)
        {
            if (Stat(path) is not { } item || item.IsLink) return null;
            for (string? p = FsPath.Parent(path); p != null; p = FsPath.Parent(p))
                if (Stat(p) is { IsLink: true }) return null;
            return FsPath.Normalize(path);
        }
    }
}
