using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aitri
{
    /// <summary>
    /// Verbrauchszähler je Monat (UTC) in <c>ki-usage-&lt;jjjj-MM&gt;.json</c> im Einstellungsordner: je Anbieter und Modell Anfragen, Tokens und
    /// geschätzte Kosten. Mehrere Prozesse zählen gemeinsam: Lesen, Ändern und Schreiben geschehen vollständig unter der Sperrdatei
    /// <c>&lt;Datei&gt;.lock</c> (<see cref="FileLock"/>, bis 2 s), geschrieben wird atomar über eine ".tmp"-Datei. Eine kaputte Datei wird nie
    /// überschrieben: <see cref="Add"/> legt sie als <c>&lt;Datei&gt;.defekt-&lt;JJJJMMTT-hhmmss&gt;</c> beiseite und zählt in einer neuen weiter;
    /// solange sie daliegt, gilt der Monat als beschädigt (<see cref="IsDamaged"/> – der Nutzer prüft und löscht sie). Datei- und Sperrzugriffe:
    /// nicht auf dem UI-Thread.
    /// </summary>
    public sealed class KiUsageLedger
    {
        static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(2);
        static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
        const int MaxBrokenCopies = 1000;

        readonly string _dir;
        readonly Func<DateTime> _utcNow;

        /// <param name="dir">Einstellungsordner.</param>
        /// <param name="utcNow">Uhr für den Monat einer Buchung und für <see cref="CurrentUtc"/> (Tests); ohne: <see cref="DateTime.UtcNow"/>.</param>
        public KiUsageLedger(string dir, Func<DateTime>? utcNow = null)
        {
            _dir = dir;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        /// <summary>Jetzt nach der Uhr dieses Zählers – bestimmt den laufenden Monat (auch für das Monatslimit).</summary>
        public DateTime CurrentUtc => _utcNow();

        /// <summary>Dateiname des Monats, z. B. ki-usage-2026-12.json.</summary>
        public static string FileName(DateTime utc)
            => @"ki-usage-" + Utc(utc).ToString(@"yyyy-MM", CultureInfo.InvariantCulture) + @".json";

        /// <summary>
        /// Bucht eine Anfrage im laufenden Monat. costUsd null: Modell ohne Preis (nur Tokens). Sperre nicht erhalten oder Datei nicht lesbar →
        /// IOException, nichts geändert. Ist die Datei kaputt, wird sie zuerst beiseitegelegt (nie überschrieben), gezählt wird neu.
        /// </summary>
        public void Add(string providerId, string model, KiUsage u, decimal? costUsd)
        {
            DateTime now = _utcNow();
            string path = Path.Combine(_dir, FileName(now));
            Directory.CreateDirectory(_dir);
            using (FileLock.Acquire(path, LockTimeout))
            {
                UsageFile? data = Read(path);
                if (data == null)
                {
                    SetAside(path, now);
                    data = new UsageFile();
                }
                Entry? e = data.Entries.Find(x => x.Provider == providerId && x.Model == model);
                if (e == null) data.Entries.Add(e = new Entry { Provider = providerId, Model = model });
                e.Requests++;
                e.Input += u.InputTokens;
                e.Output += u.OutputTokens;
                e.CacheRead += u.CacheReadTokens;
                if (costUsd is decimal c) e.CostUsd = (e.CostUsd ?? 0m) + c;
                Write(path, data);
            }
        }

        /// <summary>
        /// Verbrauch des Monats von <paramref name="utc"/> je Anbieter und Modell (nach Anbieter, dann Modell sortiert). Cost: Summe der gebuchten
        /// Kosten; null, wenn keine Anfrage einen Preis hatte. Eine kaputte Datei zählt hier als leer (beiseitegelegt wird sie beim nächsten Buchen;
        /// ob der Monat verlässlich gezählt ist, sagt <see cref="IsDamaged"/>).
        /// </summary>
        public IReadOnlyList<(string Provider, string Model, long Requests, long In, long Out, decimal? Cost)> Month(DateTime utc)
        {
            string path = Path.Combine(_dir, FileName(utc));
            if (!File.Exists(path)) return [];   // ohne Datei keine Sperre: so entsteht keine Sperrdatei, wo nichts gezählt wird
            UsageFile? data;
            using (FileLock.Acquire(path, LockTimeout))
                data = Read(path);
            if (data == null) return [];
            return data.Entries
                .OrderBy(e => e.Provider, StringComparer.Ordinal).ThenBy(e => e.Model, StringComparer.Ordinal)
                .Select(e => (e.Provider, e.Model, e.Requests, e.Input, e.Output, e.CostUsd))
                .ToArray();
        }

        /// <summary>Geschätzte Kosten des Monats in USD (Anfragen ohne Preis zählen nicht mit).</summary>
        public decimal MonthCostUsd(DateTime utc) => Month(utc).Sum(e => e.Cost ?? 0m);

        /// <summary>
        /// Ist der Zähler des Monats von <paramref name="utc"/> nicht verlässlich? Ja, wenn die Monatsdatei kaputt (kein gültiger Inhalt) oder
        /// nicht lesbar ist (gesperrt, kein Zugriff, Sperre nicht erhalten) oder wenn eine beiseitegelegte Datei dieses Monats
        /// (<c>&lt;Datei&gt;.defekt-…</c>) daliegt – bis der Nutzer sie geprüft und gelöscht hat. Fehlt die Datei, ist nichts beschädigt.
        /// Ändert nichts (legt höchstens die Sperrdatei an). Dateizugriff: nicht auf dem UI-Thread.
        /// </summary>
        public bool IsDamaged(DateTime utc)
        {
            string name = FileName(utc);
            string path = Path.Combine(_dir, name);
            try
            {
                if (Directory.Exists(_dir) && Directory.EnumerateFiles(_dir, name + @".defekt-*").Any()) return true;
                if (!File.Exists(path)) return false;
                using (FileLock.Acquire(path, LockTimeout))
                    return File.Exists(path) && Read(path) == null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
        }

        static DateTime Utc(DateTime t) => t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : t;

        /// <summary>Unter der Sperre: Inhalt der Datei; fehlt sie, ein leerer; kaputt (kein gültiges JSON dieser Form) → null.</summary>
        static UsageFile? Read(string path)
        {
            if (!File.Exists(path)) return new UsageFile();
            string text = File.ReadAllText(path, Encoding.UTF8);
            try
            {
                UsageFile? data = JsonSerializer.Deserialize<UsageFile>(text, Json);
                if (data?.Entries == null || data.Entries.Any(e => e?.Provider == null || e.Model == null)) return null;
                return data;
            }
            catch (JsonException) { return null; }
        }

        static void Write(string path, UsageFile data)
        {
            string tmp = path + @".tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    byte[] b = new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(data, Json));
                    fs.Write(b, 0, b.Length);
                    fs.Flush(true);
                }
                File.Move(tmp, path, overwrite: true);
            }
            catch
            {
                try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
        }

        /// <summary>
        /// Unter der Sperre: kaputte Datei als "&lt;Datei&gt;.defekt-&lt;JJJJMMTT-hhmmss&gt;" (Uhr des Zählers) beiseitelegen – umbenannt, nie
        /// überschrieben. Gelingt das nicht: Ausnahme, die Datei bleibt, wie sie ist.
        /// </summary>
        static void SetAside(string path, DateTime utc)
        {
            string stamp = Utc(utc).ToString(@"yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            for (int n = 1; n <= MaxBrokenCopies; n++)
            {
                string aside = path + @".defekt-" + stamp + (n == 1 ? "" : "-" + n.ToString(CultureInfo.InvariantCulture));
                if (File.Exists(aside)) continue;
                File.Move(path, aside, overwrite: false);
                return;
            }
            throw new IOException(L.T("Die kaputte Verbrauchsdatei ließ sich nicht sichern: ") + path);
        }

        sealed class UsageFile
        {
            [JsonPropertyName(@"entries")] public List<Entry> Entries { get; set; } = [];
        }

        sealed class Entry
        {
            [JsonPropertyName(@"provider")] public string Provider { get; set; } = "";
            [JsonPropertyName(@"model")] public string Model { get; set; } = "";
            [JsonPropertyName(@"requests")] public long Requests { get; set; }
            [JsonPropertyName(@"inputTokens")] public long Input { get; set; }
            [JsonPropertyName(@"outputTokens")] public long Output { get; set; }
            [JsonPropertyName(@"cacheReadTokens")] public long CacheRead { get; set; }
            [JsonPropertyName(@"costUsd")] public decimal? CostUsd { get; set; }
        }
    }
}
