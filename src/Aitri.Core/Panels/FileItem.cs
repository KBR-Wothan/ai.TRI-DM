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

        /// <summary>Berechnete Größe eines Ordners (Leertaste, „Alle Ordnergrößen“); null = nicht berechnet. Gilt bis zum Neuladen oder bis die Überwachung den Eintrag meldet.</summary>
        public FolderSize? DirSize { get; internal set; }

        /// <summary>Die Größe wird gerade berechnet (oder wartet darauf, dass die vorigen Ordner fertig sind).</summary>
        public bool DirSizePending { get; internal set; }

        /// <summary>Ordner des Eintrags (nur in Listen-Tabs; in Ordner-Tabs null: der Ordner des Tabs).</summary>
        public string? Dir => (this as ListItem)?.Part.Dir;

        /// <summary>Ordner relativ zum Ausgangsordner der Liste ("" = direkt darin); null ohne Ausgangsordner oder außerhalb davon.</summary>
        public string? RelDir => (this as ListItem)?.Part.RelDir;

        /// <summary>Fundstelle (Suchergebnis mit Inhaltssuche), sonst null.</summary>
        public Snippet? Hit => (this as ListItem)?.Part.Hit;

        /// <summary>Hinweis zum Eintrag (z. B. „Ort nicht erreichbar“), sonst null.</summary>
        public string? Note => (this as ListItem)?.Part.Note;

        /// <summary>Ein verschlüsselter Eintrag eines Archivs (nur Listen-Tabs eines zip, <see cref="ListEntry.Encrypted"/>).</summary>
        public bool Encrypted => this is ListItem { IsEncrypted: true };

        /// <summary>Text der Spalte „Ordner“: <see cref="RelDir"/>, wenn der Tab einen Ausgangsordner hat und der Eintrag darunter liegt, sonst <see cref="Dir"/>.</summary>
        public string? FolderText => (this as ListItem)?.Part.FolderText;

        /// <summary>Voller Pfad (Listen-Tabs, einheitlich geschrieben); null in Ordner-Tabs.</summary>
        public string? FullPath => (this as ListItem)?.Part.FullPath;

        /// <summary>Schlüssel in der Ansicht: in Listen der volle Pfad, sonst der Name.</summary>
        internal string Key => this is ListItem l ? l.Part.FullPath : Entry.Name;

        /// <summary>
        /// Sortiertext der Spalte „Ordner“ (Listen-Tabs): <see cref="FolderText"/> mit Pfadtrennzeichen als kleinstem Zeichen – so steht ein
        /// Ordner mit allem darunter vor gleich beginnenden Geschwistern ("B", "B\C", "BA"). Einmal beim Laden berechnet als
        /// <see cref="NaturalComparer.SortKey"/>: ordinal verglichen ordnet er wie der natürliche Vergleich (Konzept 5.8, Sortieren &lt; 200 ms).
        /// </summary>
        internal string? FolderKey => (this as ListItem)?.Part.FolderKey;

        /// <summary>Sortierschlüssel des Namens (Listen-Tabs, <see cref="NaturalComparer.SortKey"/>), einmal beim Laden berechnet; null in Ordner-Tabs.</summary>
        internal string? NameKey => (this as ListItem)?.Part.NameKey;

        /// <summary>
        /// Rang von <see cref="NameKey"/> und <see cref="FolderKey"/> unter allen Zeilen einer Ansicht (gleicher Schlüssel = gleicher Rang), wenn
        /// er für <paramref name="epoch"/> berechnet ist und sich die Schlüssel seither nicht geändert haben; sonst false (auch in Ordner-Tabs).
        /// </summary>
        internal bool TryRanks(int epoch, out int name, out int folder)
        {
            if (this is ListItem l && l.RankEpoch == epoch && epoch != 0)
            {
                name = l.NameRank;
                folder = l.FolderRank;
                return true;
            }
            name = folder = 0;
            return false;
        }

        /// <summary>Merkt die Ränge für <paramref name="epoch"/> (nur Listenzeilen); jede Änderung der Schlüssel macht sie ungültig.</summary>
        internal void SetRanks(int epoch, int name, int folder)
        {
            if (this is not ListItem l) return;
            l.RankEpoch = epoch;
            l.NameRank = name;
            l.FolderRank = folder;
        }

        internal void SetEntry(FileEntry e)
        {
            bool renamed = !string.Equals(e.Name, Entry.Name, StringComparison.Ordinal);
            Entry = e;
            Ext = IsParent || e.IsDir ? "" : ExtOf(e.Name);
            DirSize = null;            // der Eintrag hat sich geändert (Überwachung): die berechnete Größe gilt nicht mehr
            DirSizePending = false;    // eine noch laufende Berechnung verfällt mit ihrem Ergebnis
            if (renamed && this is ListItem l && l.Part != null) l.Rename(e.Name);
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
                // alle übrigen Angaben gehen mit – auch die berechnete Größe: der Ordner selbst hat sich nicht geändert
                FolderSize? size = DirSize;
                bool pending = DirSizePending;
                SetEntry(Entry.WithName(name));
                DirSize = size;
                DirSizePending = pending;
            }
            l.Place(FsPath.Parent(newPath) ?? newPath, null, baseDir, cmp, l.Part.Hit, l.Part.Note);
        }

        static string ExtOf(string name)
        {
            int i = name.LastIndexOf('.');
            return i > 0 && i < name.Length - 1 ? name.Substring(i + 1) : "";
        }

        /// <summary>Die Angaben einer Listenzeile (unveränderlich; Nachführen ersetzt sie).</summary>
        sealed record ListPart(string Dir, string? RelDir, string FolderText, string FolderKey, string FullPath, Snippet? Hit, string? Note, string NameKey);

        /// <summary>Eine Zeile eines Listen-Tabs: der Eintrag samt eigenem Ordner.</summary>
        sealed class ListItem : FileItem
        {
            public ListItem(ListEntry e, string dir, string? baseDir, StringComparer cmp) : base(e.Entry)
            {
                IsEncrypted = e.Encrypted;
                Place(dir, e.RelDir, baseDir, cmp, e.Hit, e.Note);
            }

            public ListPart Part { get; private set; } = null!;

            /// <summary><see cref="ListEntry.Encrypted"/>; bleibt beim Nachführen.</summary>
            public bool IsEncrypted { get; }

            /// <summary>Rang von Name und Ordner unter allen Zeilen der Ansicht, gültig für <see cref="RankEpoch"/> (0 = keiner).</summary>
            public int RankEpoch, NameRank, FolderRank;

            public void Place(string dir, string? relDir, string? baseDir, StringComparer cmp, Snippet? hit, string? note)
            {
                string? rel = baseDir == null ? relDir : relDir ?? FsPath.RelativeTo(baseDir, dir, cmp);
                string folder = baseDir != null && rel != null ? rel : dir;
                Part = new ListPart(dir, rel, folder, NaturalComparer.SortKey(SortText(folder)), FsPath.Combine(dir, Entry.Name), hit, note,
                    NaturalComparer.SortKey(Entry.Name));
                RankEpoch = 0;
            }

            /// <summary>Der Name hat sich geändert: der Sortierschlüssel folgt (Ordner und Pfad führt <see cref="Place"/> nach).</summary>
            public void Rename(string name)
            {
                Part = Part with { NameKey = NaturalComparer.SortKey(name) };
                RankEpoch = 0;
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
