using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Anzahl und Größe von Dateien und Ordnern unter einem Ordner (Schnellansicht eines Ordners). Läuft ganz im Hintergrund und
    /// ist abbrechbar (<see cref="OperationCanceledException"/>). Symbolische Verknüpfungen und Verzweigungen werden nicht betreten
    /// und mit ihrer Größe nicht gezählt (eine Datei-Verknüpfung zählt als Datei, eine Ordner-Verknüpfung als Ordner-Eintrag nicht).
    /// </summary>
    public static class FolderSummary
    {
        /// <summary>
        /// Misst <paramref name="dir"/> rekursiv. Ein Unterordner, der sich nicht lesen lässt (Zugriff verweigert, verschwunden), bricht
        /// die Messung nicht ab: das Ergebnis trägt dann <c>Incomplete = true</c> („mindestens …“). Ist <paramref name="dir"/> selbst
        /// nicht lesbar, wirft die Aufgabe die <see cref="FsException"/>.
        /// </summary>
        public static Task<(int Files, int Folders, long Bytes, bool Incomplete)> MeasureAsync(IFileSystem fs, string dir, CancellationToken ct)
            => Task.Run(() => Measure(fs, dir, ct), ct);

        static (int Files, int Folders, long Bytes, bool Incomplete) Measure(IFileSystem fs, string root, CancellationToken ct)
        {
            int files = 0, folders = 0;
            long bytes = 0;
            bool incomplete = false;
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                string dir = pending.Pop();
                try
                {
                    foreach (FileEntry e in fs.Enumerate(dir, ct))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (e.IsDir)
                        {
                            if (e.IsLink) continue;
                            folders++;
                            pending.Push(FsPath.Combine(dir, e.Name));
                        }
                        else
                        {
                            files++;
                            if (!e.IsLink) bytes += e.Size;
                        }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception) when (dir != root)
                {
                    // bewusst jeder Lesefehler eines Unterordners (Zugriff verweigert, inzwischen gelöscht, Netz weg): zählt nicht als Abbruch
                    incomplete = true;
                }
            }
            return (files, folders, bytes, incomplete);
        }
    }
}
