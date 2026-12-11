using System;
using System.Collections.Generic;
using System.Threading;

namespace Aitri
{
    /// <summary>
    /// Zusammenfassung eines Ordnerbaums zum Zeitpunkt der Aktion (Ruling R39): Zahl der Dateien und der Ordner unter dem Ordner, Summe der
    /// Dateigrößen und die jüngste Änderungszeit aller Einträge darunter. Der Stempel eines Ordners selbst (<see cref="FileStamp"/>) ändert
    /// sich nur, wenn direkt in ihm etwas hinzukommt oder wegfällt; eine bearbeitete Datei oder etwas tiefer darin bemerkt erst diese
    /// Zusammenfassung. Verknüpfungen und Verzweigungen werden nicht betreten (sie zählen als Eintrag, eine Datei-Verknüpfung ohne Größe).
    /// </summary>
    public sealed record TreeStamp(long Files, long Dirs, long Bytes, DateTime NewestUtc)
    {
        /// <summary>Alle Einträge unter dem Ordner (Dateien und Ordner).</summary>
        public long Entries => Files + Dirs;

        /// <summary>Gleich, wenn die Zahlen übereinstimmen und die jüngste Änderungszeit höchstens 2 s abweicht (wie <see cref="FileStamp.Matches"/>).</summary>
        public bool Matches(TreeStamp other) =>
            Files == other.Files && Dirs == other.Dirs && Bytes == other.Bytes && (NewestUtc - other.NewestUtc).Duration() <= TimeSpan.FromSeconds(2);

        /// <summary>
        /// Liest den ganzen Baum unter <paramref name="dir"/>. Lässt sich ein Ordner darin nicht lesen, wirft das die Ausnahme des
        /// Dateisystems (eine unvollständige Zusammenfassung wäre nicht vergleichbar). Die Änderungszeit eines Unterordners kommt aus ihm selbst
        /// (<see cref="IFileSystem.Stat"/>), nicht aus der Liste darüber: die führt sie unter NTFS verspätet nach (erst bei der nächsten
        /// Änderung) – sonst wiche eine spätere Zusammenfassung ab, ohne dass sich etwas geändert hätte. Greift auf das Dateisystem zu – nie auf
        /// dem UI-Thread.
        /// </summary>
        public static TreeStamp Of(IFileSystem fs, string dir) => Of(fs, dir, CancellationToken.None);

        /// <summary>
        /// Wie <see cref="Of(IFileSystem, string)"/>, abbrechbar: der Abbruch reicht bis ins Aufzählen jedes Ordners und wird je Eintrag geprüft
        /// (große Ordner auf einem NAS). Abgebrochen: <see cref="OperationCanceledException"/>.
        /// </summary>
        public static TreeStamp Of(IFileSystem fs, string dir, CancellationToken ct)
        {
            long files = 0, dirs = 0, bytes = 0;
            DateTime newest = DateTime.MinValue;
            var pending = new Stack<string>();
            pending.Push(dir);
            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                string d = pending.Pop();
                foreach (FileEntry e in fs.Enumerate(d, ct))
                {
                    ct.ThrowIfCancellationRequested();
                    DateTime modified = e.ModifiedUtc;
                    if (e.IsDir)
                    {
                        dirs++;
                        if (!e.IsLink)
                        {
                            string sub = FsPath.Combine(d, e.Name);
                            modified = fs.Stat(sub)?.ModifiedUtc ?? modified;   // inzwischen weg: das Aufzählen darin meldet es gleich
                            pending.Push(sub);
                        }
                    }
                    else
                    {
                        files++;
                        if (!e.IsLink) bytes += e.Size;
                    }
                    if (modified > newest) newest = modified;
                }
            }
            return new TreeStamp(files, dirs, bytes, newest);
        }
    }
}
