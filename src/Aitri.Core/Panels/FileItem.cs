using System;

namespace Aitri
{
    /// <summary>Eine Zeile der Ordneransicht: ein Eintrag samt Markierung. <c>IsParent</c> ist die Zeile "..".</summary>
    public sealed class FileItem
    {
        public FileItem(FileEntry entry, bool isParent = false)
        {
            Entry = entry;
            IsParent = isParent;
            Ext = isParent || entry.IsDir ? "" : ExtOf(entry.Name);
        }

        public FileEntry Entry { get; internal set; }
        public bool IsParent { get; }
        public bool Marked { get; set; }
        /// <summary>Endung ohne Punkt, "" bei Ordnern und Namen ohne Endung (".gitignore" hat keine).</summary>
        public string Ext { get; private set; }

        internal void SetEntry(FileEntry e)
        {
            Entry = e;
            Ext = IsParent || e.IsDir ? "" : ExtOf(e.Name);
        }

        static string ExtOf(string name)
        {
            int i = name.LastIndexOf('.');
            return i > 0 && i < name.Length - 1 ? name.Substring(i + 1) : "";
        }
    }
}
