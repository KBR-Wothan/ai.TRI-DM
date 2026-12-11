using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Aitri
{
    /// <summary>
    /// Ein Scan, den der Job verarbeitet hat (Konzept 5.2 Nr. 7). <see cref="Sha"/>: SHA-256 (Hex) des Scans im Eingang; <see cref="FirstUtc"/>:
    /// wann er verarbeitet wurde; <see cref="TransferName"/>: sein Name im Transferordner; <see cref="FinalPath"/>: Ziel im Archiv nach dem
    /// Ablegen. <see cref="OriginalMoved"/> false: der Lauf hat den Scan in den Transferordner gebracht (oder war kurz davor), aber das Original
    /// noch nicht aus dem Eingang geräumt – ein abgebrochener Lauf, den der nächste fortsetzt. <see cref="TransferSha"/>: SHA-256 der
    /// durchsuchbaren Fassung im Transfer (null bei älteren Vermerken) – nur eine Datei mit ihr unter <see cref="TransferName"/> gilt als die
    /// dieses Scans.
    /// </summary>
    public sealed record ProcessedRecord(string Sha, DateTime FirstUtc, string OriginalName, string TransferName, string? FinalPath, bool OriginalMoved,
        string? TransferSha = null);

    /// <summary>
    /// Die verarbeiteten Scans eines Jobs (Duplikatschutz): &lt;Job-Ordner&gt;\Verarbeitet.json, je SHA-256 ein Eintrag (ohne Groß-/Kleinschreibung).
    /// Jeder Aufruf liest neu; Ändern unter <see cref="FileLock"/>, atomar ersetzt (siehe <see cref="TransferStore"/>). Eine kaputte Datei gilt als
    /// leer und bleibt beim nächsten Schreiben als „.defekt-…“ erhalten. Dateizugriffe: nicht auf dem UI-Thread.
    /// </summary>
    public sealed class ProcessedList
    {
        public const string FileName = @"Verarbeitet.json";

        readonly string _dir, _path;

        public ProcessedList(string jobDir)
        {
            ArgumentException.ThrowIfNullOrEmpty(jobDir);
            _dir = jobDir;
            _path = Path.Combine(jobDir, FileName);
        }

        /// <summary>Der Eintrag zu dieser SHA-256 oder null.</summary>
        public ProcessedRecord? Find(string sha)
        {
            ArgumentNullException.ThrowIfNull(sha);
            return All().FirstOrDefault(r => Same(r.Sha, sha));
        }

        /// <summary>Alle Einträge (frisch gelesen).</summary>
        public IReadOnlyList<ProcessedRecord> All() => JobLedger.Load(_path, Parse) ?? [];

        /// <summary>Legt den Eintrag an oder ersetzt den mit derselben SHA-256.</summary>
        public void Upsert(ProcessedRecord r)
        {
            ArgumentNullException.ThrowIfNull(r);
            ArgumentException.ThrowIfNullOrEmpty(r.Sha);
            JobLedger.Change(_dir, _path, Parse, () => new List<ProcessedRecord>(), list =>
            {
                list.RemoveAll(x => Same(x.Sha, r.Sha));
                list.Add(r);
                return list;
            });
        }

        /// <summary>Entfernt den Eintrag zu dieser SHA-256 (fehlt er, ändert sich nichts).</summary>
        public void Remove(string sha)
        {
            ArgumentNullException.ThrowIfNull(sha);
            if (!File.Exists(_path)) return;
            JobLedger.Change(_dir, _path, Parse, () => new List<ProcessedRecord>(), list => list.RemoveAll(x => Same(x.Sha, sha)) > 0 ? list : null);
        }

        /// <summary>
        /// Ändert den Eintrag zu dieser SHA-256 auf dem frisch gelesenen Stand, unter der Sperre (z. B. nur <see cref="ProcessedRecord.FinalPath"/> –
        /// ein Schnappschuss von vorher würde, was ein anderer Prozess inzwischen vermerkt hat, zurückdrehen). Fehlt er: nichts geändert, false.
        /// </summary>
        public bool Change(string sha, Func<ProcessedRecord, ProcessedRecord> change)
        {
            ArgumentNullException.ThrowIfNull(sha);
            ArgumentNullException.ThrowIfNull(change);
            if (!File.Exists(_path)) return false;
            bool changed = false;
            JobLedger.Change(_dir, _path, Parse, () => new List<ProcessedRecord>(), list =>
            {
                int i = list.FindIndex(x => Same(x.Sha, sha));
                if (i < 0) return null;
                list[i] = change(list[i]) with { Sha = list[i].Sha };
                changed = true;
                return list;
            });
            return changed;
        }

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        static List<ProcessedRecord>? Parse(string text)
        {
            List<ProcessedRecord?>? list = JobLedger.Deserialize<List<ProcessedRecord?>>(text);
            if (list == null) return null;
            return list.Where(r => r != null && !string.IsNullOrEmpty(r.Sha))
                .Select(r => r! with
                {
                    OriginalName = r.OriginalName ?? "",
                    TransferName = r.TransferName ?? "",
                    FirstUtc = r.FirstUtc.Kind == DateTimeKind.Local ? r.FirstUtc.ToUniversalTime() : r.FirstUtc,
                })
                .ToList();
        }
    }

    /// <summary>
    /// Fehlversuche der Texterkennung je SHA-256 des Scans (Konzept 5.4: nach drei Fehlversuchen in den Fehlerordner): &lt;Job-Ordner&gt;\Versuche.json,
    /// unter <see cref="FileLock"/>, atomar ersetzt. Nicht gezählt wird, wenn die Werkzeuge fehlen oder ein Hilfsprozess nicht startet.
    /// </summary>
    internal sealed class OcrAttempts
    {
        public const string FileName = @"Versuche.json";

        readonly string _dir, _path;

        public OcrAttempts(string jobDir)
        {
            ArgumentException.ThrowIfNullOrEmpty(jobDir);
            _dir = jobDir;
            _path = Path.Combine(jobDir, FileName);
        }

        public int Count(string sha)
            => JobLedger.Load(_path, Parse) is { } d && d.TryGetValue(sha, out int n) ? n : 0;

        /// <summary>Zählt einen Fehlversuch; gibt die neue Zahl zurück.</summary>
        public int Add(string sha)
        {
            int count = 0;
            JobLedger.Change(_dir, _path, Parse, Empty, d =>
            {
                d.TryGetValue(sha, out int n);
                d[sha] = count = n + 1;
                return d;
            });
            return count;
        }

        /// <summary>Vergisst die Fehlversuche (geschrieben wird nur, wenn es welche gab; ohne Datei wird nichts angelegt).</summary>
        public void Remove(string sha)
        {
            if (!File.Exists(_path)) return;
            JobLedger.Change(_dir, _path, Parse, Empty, d => d.Remove(sha) ? d : null);
        }

        static Dictionary<string, int> Empty() => new(StringComparer.OrdinalIgnoreCase);

        static Dictionary<string, int>? Parse(string text)
        {
            Dictionary<string, int>? read = JobLedger.Deserialize<Dictionary<string, int>>(text);
            if (read == null) return null;
            Dictionary<string, int> d = Empty();
            foreach (KeyValuePair<string, int> kv in read)
                d[kv.Key] = d.TryGetValue(kv.Key, out int n) ? Math.Max(n, kv.Value) : kv.Value;   // von Hand doppelt eingetragen: der größere Wert
            return d;
        }
    }

    /// <summary>
    /// Seit wann jede Datei in „Originale“ liegt (Konzept 5.1: „für N Tage in &lt;Eingang&gt;\Originale, danach in den Papierkorb“):
    /// &lt;Job-Ordner&gt;\Originale.json, vollständiger Pfad → Zeitpunkt (UTC), unter <see cref="FileLock"/>, atomar ersetzt. Nicht die
    /// Änderungszeit der Datei – die ist bei einer gespeicherten Rechnung aus einer E-Mail womöglich Jahre alt. Vermerkt wird nur, was der
    /// Eingang selbst nach „Originale“ bringt (und was „Verschieben“ des Ordners im Job-Fenster mitnimmt, <see cref="ExpiredOriginals.RecordMoved"/>).
    /// Eine Datei ohne Eintrag (lag schon da, von Hand hineingelegt, Eintrag verloren) läuft nie ab (I1). Eine kaputte Datei gilt als leer:
    /// dann läuft nichts ab.
    /// </summary>
    internal sealed class OriginalsSince
    {
        public const string FileName = @"Originale.json";

        readonly string _dir, _path;
        readonly StringComparer _names;

        /// <param name="names">Vergleich der Pfade (<see cref="IFileSystem.NameComparer"/>).</param>
        public OriginalsSince(string jobDir, StringComparer names)
        {
            ArgumentException.ThrowIfNullOrEmpty(jobDir);
            ArgumentNullException.ThrowIfNull(names);
            _dir = jobDir;
            _path = Path.Combine(jobDir, FileName);
            _names = names;
        }

        /// <summary>Alle Einträge (frisch gelesen); fehlt die Datei oder ist sie kaputt: keine.</summary>
        public Dictionary<string, DateTime> Read() => JobLedger.Load(_path, Parse) ?? Empty();

        /// <summary>Vermerkt, dass <paramref name="path"/> jetzt (<paramref name="utc"/>) nach „Originale“ kam.</summary>
        public void Mark(string path, DateTime utc) => Update(d =>
        {
            d[path] = utc;
            return true;
        });

        /// <summary>Liest unter der Sperre neu und ändert; geschrieben wird nur, wenn <paramref name="change"/> true zurückgibt.</summary>
        public void Update(Func<Dictionary<string, DateTime>, bool> change)
            => JobLedger.Change(_dir, _path, Parse, Empty, d => change(d) ? d : null);

        Dictionary<string, DateTime> Empty() => new(_names);

        Dictionary<string, DateTime>? Parse(string text)
        {
            Dictionary<string, DateTime>? read = JobLedger.Deserialize<Dictionary<string, DateTime>>(text);
            if (read == null) return null;
            Dictionary<string, DateTime> d = Empty();
            foreach (KeyValuePair<string, DateTime> kv in read)
            {
                DateTime utc = kv.Value.Kind == DateTimeKind.Local ? kv.Value.ToUniversalTime() : DateTime.SpecifyKind(kv.Value, DateTimeKind.Utc);
                d[kv.Key] = d.TryGetValue(kv.Key, out DateTime t) && t > utc ? t : utc;   // doppelt (anders geschrieben): der spätere Zeitpunkt
            }
            return d;
        }
    }
}
