using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Aitri.Views
{
    /// <summary>
    /// Bezeichnungen der Laufwerke (Partitionsnamen) für die Hinweise auf „C:\“ in Karteireiter und Pfadleiste. <see cref="IFileSystem.Drives"/>
    /// fragt jedes Laufwerk ab und kann bei einem getrennten Netzlaufwerk dauern: es läuft im Hintergrund, nur eine Abfrage zugleich, und ihr
    /// Ergebnis gilt eine halbe Minute (ein umbenanntes oder neu eingestecktes Laufwerk erscheint danach).
    /// </summary>
    internal static class DriveLabels
    {
        static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(30);
        static readonly object Gate = new();
        static Task<IReadOnlyList<DriveEntry>>? _pending;
        static IFileSystem? _fs;
        static long _stamp;

        /// <summary>Ist <paramref name="path"/> eine Laufwerkswurzel („C:\“, „/“)? Nur dort zeigt der Hinweis die Bezeichnung.</summary>
        public static bool IsRoot(string path) => !string.IsNullOrEmpty(path) && FsPath.Parent(path) == null;

        /// <summary>Die Bezeichnung des Laufwerks mit der Wurzel <paramref name="root"/>; null, wenn es keine hat oder unbekannt ist.</summary>
        public static async Task<string?> LabelAsync(IFileSystem fs, string root)
        {
            Task<IReadOnlyList<DriveEntry>> task;
            lock (Gate)
            {
                if (_pending == null || !ReferenceEquals(_fs, fs) || (_pending.IsCompleted && Stopwatch.GetElapsedTime(_stamp) > MaxAge))
                {
                    _fs = fs;
                    _stamp = Stopwatch.GetTimestamp();
                    _pending = Task.Run(fs.Drives);
                }
                task = _pending;
            }
            IReadOnlyList<DriveEntry> drives;
            try { drives = await task; }
            catch { return null; }
            string want = FsPath.Normalize(root);
            foreach (DriveEntry d in drives)
                if (fs.NameComparer.Equals(FsPath.Normalize(d.Root), want))
                    return string.IsNullOrWhiteSpace(d.Label) ? null : d.Label;
            return null;
        }

        /// <summary>Hinweistext „C:\  Windows“ wie im Laufwerksmenü; ohne Bezeichnung nur die Wurzel.</summary>
        public static string Tip(string root, string? label) => string.IsNullOrEmpty(label) ? root : root + "  " + label;

        /// <summary>Vergisst die gemerkten Laufwerke (für Tests).</summary>
        internal static void Reset()
        {
            lock (Gate)
            {
                _pending = null;
                _fs = null;
            }
        }
    }
}
