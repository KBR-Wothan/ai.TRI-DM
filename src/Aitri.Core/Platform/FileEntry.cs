using System;
using System.IO;

namespace Aitri
{
    public enum EntryKind { File, Directory }

    /// <summary>Ein Eintrag eines Ordners (Datei oder Ordner) mit den Angaben, die die Liste braucht.</summary>
    public sealed class FileEntry
    {
        public required string Name { get; set; }
        public EntryKind Kind { get; set; }
        public long Size { get; set; }
        public DateTime ModifiedUtc { get; set; }
        public DateTime CreatedUtc { get; set; }
        public FileAttributes Attributes { get; set; }
        /// <summary>Symbolische Verknüpfung oder Verzweigung (Junction).</summary>
        public bool IsLink { get; set; }
        /// <summary>Cloud-Platzhalter: Inhalt liegt nicht lokal, Zugriff lädt ihn herunter.</summary>
        public bool IsCloudPlaceholder { get; set; }
        public bool IsHidden { get; set; }
        public bool IsSystem { get; set; }
        public bool IsDir => Kind == EntryKind.Directory;

        /// <summary>
        /// Eine Kopie mit anderem Namen (umbenannt oder verschoben); alle übrigen Angaben – auch später hinzukommende – gehen mit
        /// (<see cref="object.MemberwiseClone"/>). Der Eintrag selbst bleibt unverändert (er kann geteilt sein).
        /// </summary>
        public FileEntry WithName(string name)
        {
            var copy = (FileEntry)MemberwiseClone();
            copy.Name = name;
            return copy;
        }
    }
}
