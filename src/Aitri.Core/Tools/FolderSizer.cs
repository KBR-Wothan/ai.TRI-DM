using System;
using System.Threading;

namespace Aitri
{
    /// <summary>
    /// Die Größe eines Ordners: Summe aller Dateien darunter (<see cref="Bytes"/>, <see cref="Files"/>). <see cref="AtLeast"/>: ein
    /// Unterordner war nicht lesbar – die wahre Größe ist mindestens so groß; <see cref="Problem"/> nennt den ersten solchen Ordner (null,
    /// wenn alles gelesen wurde).
    /// </summary>
    public sealed record FolderSize(long Bytes, int Files, bool AtLeast, string? Problem);

    /// <summary>
    /// Berechnet die Größe eines Ordners (Konzept 5.2, Leertaste und „Alle Ordnergrößen“). Verknüpfungen, symbolische Links und Junctions
    /// werden nie verfolgt (sie zählten sonst doppelt oder führten aus dem Ordner hinaus), Links auf Dateien nicht mitgezählt. Versteckte
    /// Dateien und Ordner zählen mit: sie belegen Platz. Liest das Dateisystem (träge, Eintrag für Eintrag) – nie auf dem UI-Thread; der
    /// Abbruch wird je Eintrag geprüft, ein Netzlaufwerk hält also nur so lange auf, wie ein einzelner Lesevorgang dauert.
    /// </summary>
    public static class FolderSizer
    {
        /// <exception cref="OperationCanceledException">Über <paramref name="ct"/> abgebrochen (auch mitten in einem Ordner).</exception>
        public static FolderSize Measure(IFileSystem fs, string dir, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(fs);
            ArgumentException.ThrowIfNullOrEmpty(dir);
            var rules = new WalkRules(SkipHidden: false, ExcludedDirs: Array.Empty<string>());
            long bytes = 0;
            int files = 0;
            string? problem = null;
            // ein nicht lesbarer Ordner (auch der Ausgangsordner) wird gemeldet, der Durchlauf geht mit dem nächsten weiter
            foreach (WalkItem item in TreeWalker.Walk(fs, dir, rules, includeDirs: false, (unreadable, _) => problem ??= L.F("Nicht lesbar: {0}", unreadable), ct))
            {
                if (item.Entry.IsLink) continue;
                bytes += item.Entry.Size;
                files++;
            }
            return new FolderSize(bytes, files, problem != null, problem);
        }
    }
}
