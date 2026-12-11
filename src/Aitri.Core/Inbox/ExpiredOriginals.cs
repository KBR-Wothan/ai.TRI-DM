using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Aitri
{
    /// <summary>Ergebnis von <see cref="ExpiredOriginals.Delete"/>: wie viele endgültig gelöscht wurden, was scheiterte (übersetzt), das Protokoll.</summary>
    public sealed record OriginalsDeletion(int Deleted, IReadOnlyList<string> Problems, string? LogPath);

    /// <summary>
    /// Abgelaufene Originale ohne Papierkorb (Konzept 5.3 „Ohne Papierkorb“): ein Lauf löscht nie endgültig, er merkt sie nur vor
    /// (<see cref="JobStatus.OriginalsToDelete"/>); das Hauptfenster fragt beim Öffnen „{n} Originale älter als {d} Tage endgültig löschen?“
    /// (Standard Nein) und löscht erst nach „Ja“. Vorgemerkt sind nur Pfade – deshalb wird jeder vor dem Fragen (<see cref="Due"/>) und
    /// unmittelbar vor dem Löschen (<see cref="Delete"/>) erneut geprüft, und nie wird etwas anderes gelöscht:
    /// <list type="bullet">
    /// <item>er liegt direkt im Ordner der Originale des Jobs (dem jetzigen oder einem bisherigen, <see cref="InboxJob.Legacy"/>),</item>
    /// <item>es ist eine Datei (kein Ordner, keine Verknüpfung),</item>
    /// <item>sie liegt dort laut Vermerk (<c>Originale.json</c>, nicht nach ihrer Änderungszeit) länger als <see cref="InboxJob.KeepDays"/>,</item>
    /// <item>und sie ist noch die vermerkte: weder erstellt noch geändert nach dem Vermerk (mit einem Tag Spielraum für die Uhren von
    /// Netzlaufwerken) – eine inzwischen durch eine neue Datei gleichen Namens ersetzte bleibt.</item>
    /// </list>
    /// Was nicht (mehr) passt, fällt aus der Vormerkliste (ein späterer Lauf merkt es wieder vor, wenn es wieder passt). Dateizugriffe: nicht auf
    /// dem UI-Thread.
    /// </summary>
    public static class ExpiredOriginals
    {
        /// <summary>So viel später als ihr Vermerk dürfen Erstellungs- und Änderungszeit einer Datei sein (Uhren von NAS und Rechner gehen anders).</summary>
        static readonly TimeSpan ClockSlack = TimeSpan.FromDays(1);

        /// <summary>Grund im Protokoll: „älter als 1 Tag“ bzw. „älter als {n} Tage“ (Einzahl und Mehrzahl als eigene Texte, R27). Übersetzt.</summary>
        public static string OlderThan(int days) => days == 1 ? L.T("älter als 1 Tag") : L.F("älter als {0} Tage", days);

        /// <summary>
        /// Die Rückfrage beim Öffnen: „{n} Originale älter als {d} Tage endgültig löschen?“ – Einzahl und Mehrzahl für die Originale und für die
        /// Tage als eigene Texte (R27). Übersetzt.
        /// </summary>
        public static string Question(int count, int days)
            => count == 1
                ? days == 1 ? L.T("1 Original älter als 1 Tag endgültig löschen?") : L.F("1 Original älter als {0} Tage endgültig löschen?", days)
                : days == 1 ? L.F("{0} Originale älter als 1 Tag endgültig löschen?", count) : L.F("{0} Originale älter als {1} Tage endgültig löschen?", count, days);

        /// <summary>
        /// Die vorgemerkten Originale des Jobs, die jetzt endgültig gelöscht werden dürften (siehe Klasse), in der Reihenfolge der Liste.
        /// Vorgemerkte, die das nicht (mehr) sind, werden aus der Liste genommen. Nichts wird gelöscht.
        /// </summary>
        public static IReadOnlyList<string> Due(IFileSystem fs, InboxJob job, string jobDir, IClock clock)
        {
            ArgumentNullException.ThrowIfNull(fs);
            ArgumentNullException.ThrowIfNull(job);
            ArgumentNullException.ThrowIfNull(clock);
            JobStatus status = JobStatus.Load(jobDir);
            if (status.OriginalsToDelete.Count == 0) return [];
            Dictionary<string, DateTime> since = new OriginalsSince(jobDir, fs.NameComparer).Read();
            DateTime now = clock.UtcNow;
            var due = new List<string>();
            var rejected = new List<string>();
            foreach (string p in status.OriginalsToDelete)
            {
                if (due.Contains(p, fs.NameComparer)) continue;
                (IsDue(fs, job, since, p, now) ? due : rejected).Add(p);
            }
            // nur das Abgelehnte herausnehmen: was ein Lauf inzwischen vorgemerkt hat, bleibt
            if (rejected.Count > 0) JobStatus.Update(jobDir, s => s.OriginalsToDelete.RemoveAll(p => rejected.Contains(p, StringComparer.Ordinal)));
            return due;
        }

        /// <summary>
        /// Löscht nach der Rückfrage endgültig – nur Pfade aus <paramref name="confirmed"/>, die noch vorgemerkt sind und unmittelbar vorher die
        /// Prüfung bestehen (siehe Klasse). Gelöschte fallen aus Vormerkliste und Vermerken; alles steht in einem Protokoll des Jobs. Scheitert
        /// das Löschen einer Datei, bleibt sie vorgemerkt (der Grund steht in <see cref="OriginalsDeletion.Problems"/>).
        /// </summary>
        public static OriginalsDeletion Delete(IFileSystem fs, InboxJob job, string jobDir, IReadOnlyList<string> confirmed, IClock clock)
        {
            ArgumentNullException.ThrowIfNull(fs);
            ArgumentNullException.ThrowIfNull(job);
            ArgumentNullException.ThrowIfNull(confirmed);
            ArgumentNullException.ThrowIfNull(clock);
            List<string> queued = JobStatus.Load(jobDir).OriginalsToDelete;
            var originals = new OriginalsSince(jobDir, fs.NameComparer);
            Dictionary<string, DateTime> since = originals.Read();
            DateTime now = clock.UtcNow;
            var deleted = new List<string>();
            var rejected = new List<string>();
            var problems = new List<string>();
            using var log = new RunLog(jobDir, TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(now, DateTimeKind.Utc), clock.Zone));
            foreach (string p in confirmed.Distinct(fs.NameComparer))
            {
                string name = FsPath.Name(p);
                if (!queued.Contains(p, StringComparer.Ordinal)) continue;   // nie geprüft und gefragt: nie gelöscht
                if (!IsDue(fs, job, since, p, now))
                {
                    rejected.Add(p);
                    Log(log, name, L.T("nicht gelöscht"), L.T("Inzwischen verändert, ersetzt oder nicht mehr abgelaufen."), p);
                    continue;
                }
                try
                {
                    fs.DeleteFile(p);
                    deleted.Add(p);
                    Log(log, name, L.T("endgültig gelöscht"), L.T("nach Rückfrage im Fenster"), p);
                }
                catch (FsException e)
                {
                    problems.Add(L.F("{0}: {1}", name, e.Message));
                    Log(log, name, L.T("nicht gelöscht"), e.Message, p);
                }
            }
            if (deleted.Count + rejected.Count > 0)
            {
                var done = deleted.Concat(rejected).ToList();
                JobStatus.Update(jobDir, s => s.OriginalsToDelete.RemoveAll(p => done.Contains(p, StringComparer.Ordinal)));
            }
            if (deleted.Count > 0)
            {
                originals.Update(d =>
                {
                    bool changed = false;
                    foreach (string p in deleted) changed |= d.Remove(p);
                    return changed;
                });
            }
            return new OriginalsDeletion(deleted.Count, problems, log.Path);
        }

        /// <summary>
        /// Die Dateien aus <paramref name="files"/>, die in <c>Originale.json</c> des Jobs vermerkt sind – vor dem „Verschieben“ eines Ordners
        /// der Originale im Job-Fenster festgehalten (I1): ein Lauf während des Verschiebens vergisst die Vermerke am alten Ort. Nicht lesbar:
        /// IOException. Dateizugriffe: nicht auf dem UI-Thread.
        /// </summary>
        public static IReadOnlyCollection<string> Recorded(IFileSystem fs, string jobDir, IEnumerable<string> files)
        {
            ArgumentNullException.ThrowIfNull(fs);
            ArgumentNullException.ThrowIfNull(files);
            Dictionary<string, DateTime> since = new OriginalsSince(jobDir, fs.NameComparer).Read();
            return files.Where(f => since.ContainsKey(f)).Distinct(fs.NameComparer).ToList();
        }

        /// <summary>
        /// Nach „Verschieben“ eines Ordners der Originale (I1): vermerkt die verschobenen Originale an ihrem neuen Ort, ab <paramref name="utc"/>
        /// (die Liegezeit beginnt neu – die sichere Richtung), und vergisst den alten Ort. Nur, was vor dem Verschieben vermerkt war
        /// (<paramref name="recorded"/>, aus <see cref="Recorded"/>): eine fremde Datei, die mitverschoben wurde, bleibt ohne Vermerk und läuft
        /// nie ab. Stürzt ai.TRI zwischen Verschieben und Vermerk ab, bleibt das Original ohne Ablauf liegen. Nicht schreibbar: IOException.
        /// </summary>
        public static void RecordMoved(IFileSystem fs, string jobDir, IReadOnlyCollection<string> recorded, IReadOnlyList<(string From, string To)> moved, DateTime utc)
        {
            ArgumentNullException.ThrowIfNull(fs);
            ArgumentNullException.ThrowIfNull(recorded);
            ArgumentNullException.ThrowIfNull(moved);
            var ours = moved.Where(m => recorded.Contains(m.From, fs.NameComparer)).ToList();
            if (ours.Count == 0) return;
            DateTime at = Utc(utc);
            new OriginalsSince(jobDir, fs.NameComparer).Update(d =>
            {
                foreach ((string from, string to) in ours)
                {
                    d.Remove(from);
                    d[to] = at;
                }
                return true;
            });
        }

        /// <summary>Darf <paramref name="path"/> jetzt endgültig gelöscht werden? (siehe Klasse). Lässt sich etwas nicht prüfen: nein.</summary>
        static bool IsDue(IFileSystem fs, InboxJob job, Dictionary<string, DateTime> since, string path, DateTime now)
        {
            if (string.IsNullOrWhiteSpace(path) || !FsPath.IsFullyQualified(path)) return false;
            if (FsPath.Parent(path) is not { } parent || !InOriginals(fs, job, parent)) return false;
            if (!since.TryGetValue(path, out DateTime mark) || mark >= now - TimeSpan.FromDays(Math.Max(0, job.KeepDays))) return false;
            FileEntry? e;
            try
            {
                e = fs.Stat(path);
            }
            catch (FsException)
            {
                return false;
            }
            if (e is not { IsDir: false, IsLink: false }) return false;
            return Utc(e.CreatedUtc) <= mark + ClockSlack && Utc(e.ModifiedUtc) <= mark + ClockSlack;
        }

        static bool InOriginals(IFileSystem fs, InboxJob job, string dir)
        {
            string d = FsPath.Normalize(dir);
            foreach (string? o in new[] { job.OriginalsPath(), job.Legacy.Originals })
                if (!string.IsNullOrWhiteSpace(o) && fs.NameComparer.Equals(FsPath.Normalize(o), d)) return true;
            return false;
        }

        static DateTime Utc(DateTime t) => t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : DateTime.SpecifyKind(t, DateTimeKind.Utc);

        static string Step => L.T("Originale");

        static void Log(RunLog log, string file, string result, string reason, string target)
        {
            try { log.Add(file, Step, result, reason, target: target); }
            catch (IOException e) { Trace.TraceWarning(@"ExpiredOriginals: " + e.GetType().Name); }
        }
    }
}
