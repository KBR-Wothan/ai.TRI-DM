using System;

namespace Aitri
{
    /// <summary>
    /// Eine Zeile der Ansicht: ein Eintrag samt Markierung. <c>IsParent</c> ist die Zeile "..". In einem Ordner-Tab ist der Ordner der des
    /// Tabs (<see cref="Dir"/>, <see cref="RelDir"/>, <see cref="Hit"/>, <see cref="Note"/> und <see cref="FolderText"/> sind null); in einem
    /// Listen-Tab kennt jede Zeile ihren eigenen Ordner und damit ihren vollen Pfad (<see cref="FullPath"/>). Was nur Listen brauchen, steht
    /// in einer eigenen Unterart (<see cref="ListItem"/>): eine Zeile eines Ordners bleibt so klein wie vor den Listen – das Sortieren von
    /// 100.000 Einträgen (Konzept 5.7) spürt sonst jedes Byte.
    /// </summary>
    public class FileItem
    {
        public FileItem(FileEntry entry, bool isParent = false)
        {
            Entry = entry;
            IsParent = isParent;
            Ext = isParent || entry.IsDir ? "" : ExtOf(entry.Name);
        }

        /// <summary>Zeile einer Liste: Ordner <paramref name="dir"/> (einheitlich geschrieben, <see cref="FsPath.Normalize"/>), Ausgangsordner der Liste.</summary>
        internal static FileItem ForList(ListEntry e, string dir, string? baseDir, StringComparer cmp) => new ListItem(e, dir, baseDir, cmp);

        public FileEntry Entry { get; internal set; }
        public bool IsParent { get; }
        public bool Marked { get; set; }
        /// <summary>Endung ohne Punkt, "" bei Ordnern und Namen ohne Endung (".gitignore" hat keine).</summary>
        public string Ext { get; private set; }

        /// <summary>Ordner des Eintrags (nur in Listen-Tabs; in Ordner-Tabs null: der Ordner des Tabs).</summary>
        public string? Dir => (this as ListItem)?.Part.Dir;

        /// <summary>Ordner relativ zum Ausgangsordner der Liste ("" = direkt darin); null ohne Ausgangsordner oder außerhalb davon.</summary>
        public string? RelDir => (this as ListItem)?.Part.RelDir;

        /// <summary>Fundstelle (Suchergebnis mit Inhaltssuche), sonst null.</summary>
        public Snippet? Hit => (this as ListItem)?.Part.Hit;

        /// <summary>Hinweis zum Eintrag (z. B. „Ort nicht erreichbar“), sonst null.</summary>
        public string? Note => (this as ListItem)?.Part.Note;

        /// <summary>Text der Spalte „Ordner“: <see cref="RelDir"/>, wenn der Tab einen Ausgangsordner hat und der Eintrag darunter liegt, sonst <see cref="Dir"/>.</summary>
        public string? FolderText => (this as ListItem)?.Part.FolderText;

        /// <summary>Voller Pfad (Listen-Tabs, einheitlich geschrieben); null in Ordner-Tabs.</summary>
        public string? FullPath => (this as ListItem)?.Part.FullPath;

        /// <summary>Schlüssel in der Ansicht: in Listen der volle Pfad, sonst der Name.</summary>
        internal string Key => this is ListItem l ? l.Part.FullPath : Entry.Name;

        /// <summary>
        /// Sortiertext der Spalte „Ordner“ (Listen-Tabs): <see cref="FolderText"/> mit Pfadtrennzeichen als kleinstem Zeichen – so steht ein
        /// Ordner mit allem darunter vor gleich beginnenden Geschwistern ("B", "B\C", "BA"). Einmal berechnet; der Vergleich bleibt der natürliche.
        /// </summary>
        internal string? FolderKey => (this as ListItem)?.Part.FolderKey;

        internal void SetEntry(FileEntry e)
        {
            Entry = e;
            Ext = IsParent || e.IsDir ? "" : ExtOf(e.Name);
        }

        /// <summary>
        /// Der Eintrag liegt jetzt unter <paramref name="newPath"/> (verschoben oder umbenannt; nur Listenzeilen): Ordner, Name und
        /// Spaltentext folgen; der relative Ordner wird neu berechnet, Fundstelle und Hinweis bleiben. Der bisherige <see cref="FileEntry"/>
        /// bleibt unverändert (er kann geteilt sein).
        /// </summary>
        internal void Relocate(string newPath, string? baseDir, StringComparer cmp)
        {
            if (this is not ListItem l) return;
            string name = FsPath.Name(newPath);
            if (!string.Equals(name, Entry.Name, StringComparison.Ordinal))
            {
                FileEntry e = Entry;
                SetEntry(new FileEntry
                {
                    Name = name, Kind = e.Kind, Size = e.Size, ModifiedUtc = e.ModifiedUtc, CreatedUtc = e.CreatedUtc, Attributes = e.Attributes,
                    IsLink = e.IsLink, IsCloudPlaceholder = e.IsCloudPlaceholder, IsHidden = e.IsHidden, IsSystem = e.IsSystem,
                });
            }
            l.Place(FsPath.Parent(newPath) ?? newPath, null, baseDir, cmp, l.Part.Hit, l.Part.Note);
        }

        static string ExtOf(string name)
        {
            int i = name.LastIndexOf('.');
            return i > 0 && i < name.Length - 1 ? name.Substring(i + 1) : "";
        }

        /// <summary>Die Angaben einer Listenzeile (unveränderlich; Nachführen ersetzt sie).</summary>
        sealed record ListPart(string Dir, string? RelDir, string FolderText, string FolderKey, string FullPath, Snippet? Hit, string? Note);

        /// <summary>Eine Zeile eines Listen-Tabs: der Eintrag samt eigenem Ordner.</summary>
        sealed class ListItem : FileItem
        {
            public ListItem(ListEntry e, string dir, string? baseDir, StringComparer cmp) : base(e.Entry)
                => Place(dir, e.RelDir, baseDir, cmp, e.Hit, e.Note);

            public ListPart Part { get; private set; } = null!;

            public void Place(string dir, string? relDir, string? baseDir, StringComparer cmp, Snippet? hit, string? note)
            {
                string? rel = baseDir == null ? relDir : relDir ?? FsPath.RelativeTo(baseDir, dir, cmp);
                string folder = baseDir != null && rel != null ? rel : dir;
                Part = new ListPart(dir, rel, folder, SortText(folder), FsPath.Combine(dir, Entry.Name), hit, note);
            }

            /// <summary>Trennzeichen werden zu U+0001 (kleiner als jedes Zeichen eines Namens); ohne Trennzeichen der Text selbst.</summary>
            static string SortText(string text)
            {
                int first = -1;
                for (int i = 0; i < text.Length && first < 0; i++) if (FsPath.IsSeparator(text[i])) first = i;
                if (first < 0) return text;
                return string.Create(text.Length, text, (span, t) =>
                {
                    for (int i = 0; i < t.Length; i++) span[i] = FsPath.IsSeparator(t[i]) ? '\u0001' : t[i];
                });
            }
        }
    }
}
