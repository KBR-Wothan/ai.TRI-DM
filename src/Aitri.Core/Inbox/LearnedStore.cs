using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Aitri
{
    /// <summary>
    /// Eine Freigabe in der Vorschlagsliste (Konzept 5.7). <see cref="Sha"/>: SHA-256 der abgelegten Datei (Schlüssel; erneute Freigabe ersetzt).
    /// <see cref="Root"/>: Archivwurzel, zu der sie gehört (Gelerntes einer anderen Wurzel wird bei der Auswahl übergangen, nicht gelöscht).
    /// <see cref="KiName"/>, <see cref="KiFolder"/>: Vorschlag der KI; <see cref="FinalName"/>, <see cref="FinalFolder"/>: endgültiger Name und
    /// Ordner (relativ zur Wurzel). <see cref="Sender"/>: Kurzform. <see cref="Corrected"/>: der Vorschlag wurde geändert.
    /// </summary>
    public sealed record LearnedEntry(string Sha, string Root, string KiName, string KiFolder, string FinalName, string FinalFolder, string Sender, bool Corrected, DateTime TimeUtc);

    /// <summary>
    /// Die Freigaben und Korrekturen eines Jobs: &lt;Job-Ordner&gt;\Gelernt.json. Jeder Aufruf liest neu; Ändern unter <see cref="FileLock"/>,
    /// atomar ersetzt (siehe <see cref="TransferStore"/>); eine kaputte Datei gilt als leer und bleibt beim nächsten Schreiben als „.defekt-…“
    /// erhalten. Dateizugriffe: nicht auf dem UI-Thread.
    /// </summary>
    public sealed class LearnedStore
    {
        public const string FileName = @"Gelernt.json";

        readonly string _dir, _path;

        public LearnedStore(string jobDir)
        {
            ArgumentException.ThrowIfNullOrEmpty(jobDir);
            _dir = jobDir;
            _path = Path.Combine(jobDir, FileName);
        }

        /// <summary>Alle Einträge (frisch gelesen); fehlt die Datei oder ist sie kaputt: keine. Legt nichts an.</summary>
        public IReadOnlyList<LearnedEntry> All() => JobLedger.Load(_path, Parse) ?? [];

        /// <summary>Legt den Eintrag an oder ersetzt den mit derselben SHA-256 (ohne Groß-/Kleinschreibung).</summary>
        public void Add(LearnedEntry e)
        {
            ArgumentNullException.ThrowIfNull(e);
            ArgumentException.ThrowIfNullOrEmpty(e.Sha);
            JobLedger.Change(_dir, _path, Parse, () => new List<LearnedEntry>(), list =>
            {
                list.RemoveAll(x => Same(x.Sha, e.Sha));
                list.Add(e);
                return list;
            });
        }

        /// <summary>Entfernt den Eintrag zu dieser SHA-256 (fehlt er, ändert sich nichts).</summary>
        public void Remove(string sha)
        {
            ArgumentNullException.ThrowIfNull(sha);
            if (!File.Exists(_path)) return;
            JobLedger.Change(_dir, _path, Parse, () => new List<LearnedEntry>(), list => list.RemoveAll(x => Same(x.Sha, sha)) > 0 ? list : null);
        }

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        static List<LearnedEntry>? Parse(string text)
        {
            List<LearnedEntry?>? list = JobLedger.Deserialize<List<LearnedEntry?>>(text);
            if (list == null) return null;
            return list.Where(e => e != null && !string.IsNullOrEmpty(e.Sha))
                .Select(e => e! with
                {
                    Root = e.Root ?? "",
                    KiName = e.KiName ?? "",
                    KiFolder = e.KiFolder ?? "",
                    FinalName = e.FinalName ?? "",
                    FinalFolder = e.FinalFolder ?? "",
                    Sender = e.Sender ?? "",
                    TimeUtc = e.TimeUtc.Kind == DateTimeKind.Local ? e.TimeUtc.ToUniversalTime() : e.TimeUtc,
                })
                .ToList();
        }
    }
}
