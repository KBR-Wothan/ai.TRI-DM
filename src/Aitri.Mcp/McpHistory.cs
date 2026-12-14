using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aitri
{
    /// <summary>
    /// Ein Eintrag im MCP-Verlauf (Konzept 5.6.7): Zeit, Programm, Werkzeug, Pfade (relativ zur Freigabe) bzw. die Abfrage (Filter), Zahl der
    /// Treffer, Dauer, Ergebnis (<c>ok</c>, <c>denied</c>, <c>error</c>), bei Plänen Nummer und Entscheidung. Bewusst ohne Feld für Inhalte: kein
    /// gelesener Text, keine Feldwerte.
    /// </summary>
    public sealed record McpLogEntry(DateTime Utc, string Client, string Tool, IReadOnlyList<string> Paths, string? Query, int? Hits, long Ms,
        string Result, string? Plan = null, string? Decision = null)
    {
        public const string Ok = @"ok", Denied = @"denied", Failed = @"error";
    }

    /// <summary>
    /// Der MCP-Verlauf im Einstellungsort (&lt;Einstellungsort&gt;\MCP-Verlauf): eine Datei je Monat (<c>yyyy-MM.jsonl</c>, ein JSON-Objekt je
    /// Zeile), Aufbewahrung <see cref="KeepMonths"/> Monate – ältere Dateien löscht <see cref="Append"/>. Lesen überspringt kaputte Zeilen. Fehler
    /// beim Schreiben wirft <see cref="Append"/> (die Sitzung protokolliert sie und antwortet trotzdem). Für mehrere Threads.
    /// </summary>
    public sealed class McpHistory(string settingsDir, Func<DateTime> utcNow)
    {
        public const string Folder = @"MCP-Verlauf";
        public const int KeepMonths = 12;

        const string Extension = @".jsonl", MonthFormat = @"yyyy-MM";
        const string KUtc = @"utc", KClient = @"client", KTool = @"tool", KPaths = @"paths", KQuery = @"query", KHits = @"hits", KMs = @"ms",
            KResult = @"result", KPlan = @"plan", KDecision = @"decision";

        static readonly UTF8Encoding Utf8 = new(false);

        readonly object _sync = new();

        public string Dir => Path.Combine(settingsDir, Folder);

        /// <summary>Hängt den Eintrag an die Datei seines Monats an; Dateien, deren Monat seit über 12 Monaten vorbei ist, werden dabei gelöscht.</summary>
        public void Append(McpLogEntry e)
        {
            ArgumentNullException.ThrowIfNull(e);
            DateTime utc = DateTime.SpecifyKind(e.Utc, DateTimeKind.Utc);
            string line = McpProtocol.Line(ToJson(e with { Utc = utc })) + "\n";
            lock (_sync)
            {
                Directory.CreateDirectory(Dir);
                string file = Path.Combine(Dir, utc.ToString(MonthFormat, CultureInfo.InvariantCulture) + Extension);
                using (var fs = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                {
                    byte[] bytes = Utf8.GetBytes(line);
                    fs.Write(bytes, 0, bytes.Length);
                }
                Purge();
            }
        }

        /// <summary>Löscht die Monatsdateien, deren Monat vor mehr als <see cref="KeepMonths"/> Monaten endete.</summary>
        void Purge()
        {
            DateTime limit = utcNow().AddMonths(-KeepMonths);
            foreach ((string file, DateTime month) in Files())
            {
                if (month.AddMonths(1) > limit) continue;
                try { File.Delete(file); }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Trace.TraceWarning(@"McpHistory: purge " + x.GetType().Name); }
            }
        }

        /// <summary>Die Monatsdateien mit dem Beginn ihres Monats (UTC); andere Dateien im Ordner zählen nicht.</summary>
        List<(string File, DateTime Month)> Files()
        {
            var list = new List<(string, DateTime)>();
            if (!Directory.Exists(Dir)) return list;
            foreach (string f in Directory.EnumerateFiles(Dir, @"*" + Extension))
            {
                if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), MonthFormat, CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime m))
                    list.Add((f, DateTime.SpecifyKind(m, DateTimeKind.Utc)));
            }
            return list;
        }

        /// <summary>
        /// Die Einträge von <paramref name="fromUtc"/> bis <paramref name="toUtc"/> (beide eingeschlossen), wahlweise nur eines Programms bzw. eines
        /// Werkzeugs (ohne Groß-/Kleinschreibung), nach der Zeit geordnet. Ohne Verlauf: leer.
        /// </summary>
        public IReadOnlyList<McpLogEntry> Read(DateTime fromUtc, DateTime toUtc, string? client, string? tool)
        {
            fromUtc = DateTime.SpecifyKind(fromUtc, DateTimeKind.Utc);
            toUtc = DateTime.SpecifyKind(toUtc, DateTimeKind.Utc);
            var result = new List<McpLogEntry>();
            lock (_sync)
            {
                foreach ((string file, DateTime month) in Files().OrderBy(x => x.Month))
                {
                    if (month.AddMonths(1) <= fromUtc || month > toUtc) continue;
                    string[] lines;
                    try
                    {
                        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        using var r = new StreamReader(fs, Utf8);
                        lines = r.ReadToEnd().Split('\n');
                    }
                    catch (Exception x) when (x is IOException or UnauthorizedAccessException)
                    {
                        Trace.TraceWarning(@"McpHistory: read " + x.GetType().Name);
                        continue;
                    }
                    foreach (string line in lines)
                    {
                        if (line.Trim().Length == 0 || FromJson(line) is not { } e) continue;
                        if (e.Utc < fromUtc || e.Utc > toUtc) continue;
                        if (client != null && !string.Equals(e.Client, client, StringComparison.OrdinalIgnoreCase)) continue;
                        if (tool != null && !string.Equals(e.Tool, tool, StringComparison.OrdinalIgnoreCase)) continue;
                        result.Add(e);
                    }
                }
            }
            return result.OrderBy(e => e.Utc).ToList();
        }

        /// <summary>Löscht den ganzen Verlauf („Verlauf leeren“).</summary>
        public void Clear()
        {
            lock (_sync)
            {
                foreach ((string file, _) in Files()) File.Delete(file);
            }
        }

        /// <summary>
        /// Die Einträge als CSV (Trenner „;“, Kopf fest und technisch, Zeit UTC nach ISO 8601, Pfade mit „ | “ verbunden). Jedes Feld über
        /// <see cref="RunLog.Escape"/>: ein Feld, das mit = + - @ (oder Tabulator, Wagenrücklauf) anfinge, bekommt ein „'“ davor – Pfade und
        /// Abfragen stammen vom KI-Programm und dürfen im Tabellenprogramm keine Formel werden.
        /// </summary>
        public static string ToCsv(IReadOnlyList<McpLogEntry> entries)
        {
            ArgumentNullException.ThrowIfNull(entries);
            var sb = new StringBuilder();
            sb.Append(@"time;client;tool;paths;query;hits;ms;result;plan;decision").Append("\r\n");
            foreach (McpLogEntry e in entries)
            {
                string[] f =
                [
                    DateTime.SpecifyKind(e.Utc, DateTimeKind.Utc).ToString(@"yyyy-MM-dd\THH:mm:ss\Z", CultureInfo.InvariantCulture),
                    e.Client, e.Tool, string.Join(@" | ", e.Paths), e.Query ?? "",
                    e.Hits?.ToString(CultureInfo.InvariantCulture) ?? "", e.Ms.ToString(CultureInfo.InvariantCulture), e.Result,
                    e.Plan ?? "", e.Decision ?? "",
                ];
                sb.Append(string.Join(';', f.Select(RunLog.Escape))).Append("\r\n");
            }
            return sb.ToString();
        }

        static JsonObject ToJson(McpLogEntry e)
        {
            var o = new JsonObject
            {
                [KUtc] = e.Utc.ToString(@"O", CultureInfo.InvariantCulture),
                [KClient] = e.Client,
                [KTool] = e.Tool,
                [KPaths] = new JsonArray(e.Paths.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()),
                [KMs] = e.Ms,
                [KResult] = e.Result,
            };
            if (e.Query != null) o[KQuery] = e.Query;
            if (e.Hits is int hits) o[KHits] = hits;
            if (e.Plan != null) o[KPlan] = e.Plan;
            if (e.Decision != null) o[KDecision] = e.Decision;
            return o;
        }

        /// <summary>Ein Eintrag aus einer Zeile; null, wenn sie kein vollständiger Eintrag ist.</summary>
        static McpLogEntry? FromJson(string line)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(line, McpProtocol.ParseOptions);
                JsonElement r = doc.RootElement;
                if (r.ValueKind != JsonValueKind.Object
                    || Str(r, KUtc) is not { } utcText
                    || !DateTime.TryParse(utcText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime utc) || utc.Kind != DateTimeKind.Utc
                    || Str(r, KClient) is not { } client || Str(r, KTool) is not { } tool || Str(r, KResult) is not { } result
                    || !r.TryGetProperty(KMs, out JsonElement ms) || ms.ValueKind != JsonValueKind.Number || !ms.TryGetInt64(out long msValue))
                    return null;
                var paths = new List<string>();
                if (r.TryGetProperty(KPaths, out JsonElement p) && p.ValueKind == JsonValueKind.Array)
                    foreach (JsonElement x in p.EnumerateArray())
                        if (x.ValueKind == JsonValueKind.String) paths.Add(x.GetString()!);
                int? hits = r.TryGetProperty(KHits, out JsonElement h) && h.ValueKind == JsonValueKind.Number && h.TryGetInt32(out int hv) ? hv : null;
                return new McpLogEntry(utc, client, tool, paths, Str(r, KQuery), hits, msValue, result,
                    Str(r, KPlan), Str(r, KDecision));
            }
            catch (Exception x) when (x is JsonException or InvalidOperationException or FormatException)
            {
                return null;
            }
        }

        static string? Str(JsonElement o, string name)
            => o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }
}
