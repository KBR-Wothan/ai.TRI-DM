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
    /// <c>&lt;Datei&gt;.lock</c> (<see cref="FileLock"/>, bis 2 s), geschrieben wird atomar über eine ".tmp"-Datei. Eine kaputte Datei bleibt als
    /// <c>&lt;Datei&gt;.defekt-&lt;Zeitstempel&gt;</c> erhalten; gezählt wird dann neu. Datei- und Sperrzugriffe: nicht auf dem UI-Thread.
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

        /// <summary>Bucht eine Anfrage im laufenden Monat. costUsd null: Modell ohne Preis (nur Tokens). Sperre nicht erhalten → IOException.</summary>
        public void Add(string providerId, string model, KiUsage u, decimal? costUsd)
        {
            string path = Path.Combine(_dir, FileName(_utcNow()));
            Directory.CreateDirectory(_dir);
            using (FileLock.Acquire(path, LockTimeout))
            {
                UsageFile? data = Read(path);
                if (data == null)
                {
                    KeepBroken(path);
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
        /// Kosten; null, wenn keine Anfrage einen Preis hatte. Eine kaputte Datei zählt hier als leer (gesichert wird sie beim nächsten Buchen).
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

        /// <summary>Unter der Sperre: kaputte Datei als "&lt;Datei&gt;.defekt-&lt;Zeitstempel&gt;" sichern. Gelingt das nicht: Ausnahme – nie still überschreiben.</summary>
        static void KeepBroken(string path)
        {
            string stamp = DateTime.UtcNow.ToString(@"yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            for (int n = 1; n <= MaxBrokenCopies; n++)
            {
                string copy = path + @".defekt-" + stamp + (n == 1 ? "" : "-" + n.ToString(CultureInfo.InvariantCulture));
                if (File.Exists(copy)) continue;
                File.Copy(path, copy, overwrite: false);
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
