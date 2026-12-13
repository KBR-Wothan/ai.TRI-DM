using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Aitri
{
    /// <summary>
    /// Eine Seite des Ordnervergleichs (Konzept 5.7: „eine Seite“, heute ein Ordner im Dateisystem, später z. B. ein Cloud-Ziel). Pfade sind
    /// relativ zu <see cref="Root"/>, gebildet mit <see cref="FsPath"/> ("" = <see cref="Root"/> selbst). Alle Aufrufe lesen die Seite – nie auf dem
    /// UI-Thread; sie können hängen (Netzlaufwerk), der Vergleich ruft sie deshalb auf eigenen Threads unter einem Wächter auf.
    /// </summary>
    public interface ICompareSide
    {
        /// <summary>Der verglichene Ordner (voller Pfad, zum Anzeigen und für spätere Aktionen).</summary>
        string Root { get; }

        /// <summary>Wie die Seite Namen vergleicht (unter Windows ohne Groß-/Kleinschreibung).</summary>
        StringComparer Names { get; }

        /// <summary>Einträge eines Ordners, träge gelesen; Fehler (auch ein fehlender Ordner) treten beim Aufzählen auf.</summary>
        IEnumerable<FileEntry> List(string relDir, CancellationToken ct);

        /// <summary>Null, wenn es den Eintrag nicht gibt.</summary>
        FileEntry? Stat(string rel);

        Stream OpenRead(string rel);
    }

    /// <summary>Ein Ordner im Dateisystem als Seite des Vergleichs.</summary>
    public sealed class FsCompareSide(IFileSystem fs, string root) : ICompareSide
    {
        readonly IFileSystem _fs = fs ?? throw new ArgumentNullException(nameof(fs));

        public string Root { get; } = FsPath.Normalize(root ?? throw new ArgumentNullException(nameof(root)));

        public StringComparer Names => _fs.NameComparer;

        string Full(string rel) => string.IsNullOrEmpty(rel) ? Root : FsPath.Combine(Root, rel);

        public IEnumerable<FileEntry> List(string relDir, CancellationToken ct) => _fs.Enumerate(Full(relDir), ct);

        public FileEntry? Stat(string rel) => _fs.Stat(Full(rel));

        public Stream OpenRead(string rel) => _fs.OpenRead(Full(rel));
    }
}
