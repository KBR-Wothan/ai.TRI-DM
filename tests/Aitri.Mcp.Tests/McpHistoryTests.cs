using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Aitri.Core.Tests;
using Xunit;

namespace Aitri.Mcp.Tests
{
    /// <summary>Der MCP-Verlauf (Konzept 5.6.7): Datei je Monat, ohne Inhalte, 12 Monate, Filter, CSV ohne Formeln.</summary>
    public sealed class McpHistoryTests : IDisposable
    {
        readonly TempTree _dir = new("aitri-mcp-history-");
        DateTime _now = new(2026, 12, 14, 9, 30, 0, DateTimeKind.Utc);

        public void Dispose() => _dir.Dispose();

        McpHistory History() => new(_dir.Root, () => _now);

        static McpLogEntry Entry(DateTime utc, string client = "Claude Desktop", string tool = "list_folder", string result = McpLogEntry.Ok)
            => new(utc, client, tool, ["Archiv/2025"], null, 12, 34, result);

        string Folder => Path.Combine(_dir.Root, McpHistory.Folder);

        [Fact]
        public void History_MonthFiles_NoContents()
        {
            McpHistory h = History();
            h.Append(Entry(new DateTime(2026, 11, 30, 23, 59, 0, DateTimeKind.Utc)));
            h.Append(Entry(new DateTime(2026, 12, 1, 0, 1, 0, DateTimeKind.Utc)));
            h.Append(new McpLogEntry(new DateTime(2026, 12, 2, 8, 0, 0, DateTimeKind.Utc), "Claude Code", "propose_file_plan", ["Archiv/a.pdf", "Archiv/b.pdf"],
                "type=invoice; client=privat", 3, 120, McpLogEntry.Ok, "P-ABC234", "waiting"));

            Assert.Equal(["2026-11.jsonl", "2026-12.jsonl"], Directory.GetFiles(Folder).Select(Path.GetFileName).Order());
            Assert.Single(File.ReadAllLines(Path.Combine(Folder, "2026-11.jsonl")));
            string[] dec = File.ReadAllLines(Path.Combine(Folder, "2026-12.jsonl"));
            Assert.Equal(2, dec.Length);

            // jede Zeile ein Objekt nur mit den Feldern des Eintrags – es gibt kein Feld für Text oder Werte
            string[] allowed = ["utc", "client", "tool", "paths", "query", "hits", "ms", "result", "plan", "decision"];
            foreach (string line in dec)
                Assert.All(JsonDocument.Parse(line).RootElement.EnumerateObject(), p => Assert.Contains(p.Name, allowed));
            Assert.Equal(["Client", "Decision", "Hits", "Ms", "Paths", "Plan", "Query", "Result", "Tool", "Utc"],
                typeof(McpLogEntry).GetProperties().Where(p => p.Name != "EqualityContract").Select(p => p.Name).Order());

            McpLogEntry plan = h.Read(DateTime.MinValue, DateTime.MaxValue, null, "propose_file_plan").Single();
            Assert.Equal(["Archiv/a.pdf", "Archiv/b.pdf"], plan.Paths);
            Assert.Equal("type=invoice; client=privat", plan.Query);
            Assert.Equal(3, plan.Hits);
            Assert.Equal(120, plan.Ms);
            Assert.Equal("P-ABC234", plan.Plan);
            Assert.Equal("waiting", plan.Decision);
            Assert.Equal(DateTimeKind.Utc, plan.Utc.Kind);
            Assert.Equal(new DateTime(2026, 12, 2, 8, 0, 0, DateTimeKind.Utc), plan.Utc);
        }

        [Fact]
        public void History_PurgeOlderThan12Months()
        {
            Directory.CreateDirectory(Folder);
            foreach (string m in new[] { "2025-10", "2025-11", "2025-12", "2026-06" })
                File.WriteAllText(Path.Combine(Folder, m + ".jsonl"), "");
            File.WriteAllText(Path.Combine(Folder, "notizen.txt"), "bleibt");

            History().Append(Entry(_now));

            // 2025-11 endete am 1.12.2025 – vor mehr als 12 Monaten; 2025-12 endete erst am 1.1.2026
            Assert.Equal(["2025-12.jsonl", "2026-06.jsonl", "2026-12.jsonl", "notizen.txt"], Directory.GetFiles(Folder).Select(Path.GetFileName).Order());

            _now = new DateTime(2027, 1, 2, 0, 0, 0, DateTimeKind.Utc);
            History().Append(Entry(_now));
            Assert.DoesNotContain("2025-12.jsonl", Directory.GetFiles(Folder).Select(Path.GetFileName));
        }

        [Fact]
        public void History_FilterByClientToolPeriod()
        {
            McpHistory h = History();
            Assert.Empty(h.Read(DateTime.MinValue, DateTime.MaxValue, null, null));   // noch kein Verlauf
            var t0 = new DateTime(2026, 10, 5, 10, 0, 0, DateTimeKind.Utc);
            h.Append(Entry(t0, "Claude Desktop", "list_folder"));
            h.Append(Entry(t0.AddDays(30), "Claude Code", "search"));
            h.Append(Entry(t0.AddDays(40), "Claude Desktop", "search", McpLogEntry.Denied));
            h.Append(Entry(t0.AddDays(60), "Claude Desktop", "read_text"));
            File.AppendAllText(Path.Combine(Folder, "2026-11.jsonl"), "kaputt\n{\"utc\":5}\n");   // kaputte Zeilen werden übergangen

            Assert.Equal(4, h.Read(DateTime.MinValue, DateTime.MaxValue, null, null).Count);
            Assert.Equal(3, h.Read(DateTime.MinValue, DateTime.MaxValue, "claude desktop", null).Count);
            Assert.Equal(2, h.Read(DateTime.MinValue, DateTime.MaxValue, null, "search").Count);
            McpLogEntry one = Assert.Single(h.Read(DateTime.MinValue, DateTime.MaxValue, "Claude Desktop", "search"));
            Assert.Equal(McpLogEntry.Denied, one.Result);
            // Zeitraum, beide Grenzen eingeschlossen
            Assert.Equal([t0.AddDays(30), t0.AddDays(40)], h.Read(t0.AddDays(30), t0.AddDays(40), null, null).Select(e => e.Utc));
            Assert.Empty(h.Read(t0.AddDays(61), t0.AddDays(90), null, null));

            h.Clear();
            Assert.Empty(h.Read(DateTime.MinValue, DateTime.MaxValue, null, null));
        }

        [Fact]
        public void History_Csv_FormulaNeutralized()
        {
            var t = new DateTime(2026, 12, 14, 9, 30, 5, DateTimeKind.Utc);
            IReadOnlyList<McpLogEntry> entries =
            [
                new McpLogEntry(t, "=HYPERLINK(\"http://x\")", "+tool", ["-Archiv/a.pdf", "Archiv/b;c.pdf"], "@SUM(A1)", null, 7, McpLogEntry.Ok),
                new McpLogEntry(t, "\tTab", "\rCr", [], "Musterstadt", 2, 8, McpLogEntry.Denied, "P-ABC234", "-x"),
            ];
            string csv = McpHistory.ToCsv(entries);
            string[] lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal("time;client;tool;paths;query;hits;ms;result;plan;decision", lines[0]);
            Assert.Equal(3, lines.Length);
            Assert.Equal("2026-12-14T09:30:05Z;\"'=HYPERLINK(\"\"http://x\"\")\";'+tool;\"'-Archiv/a.pdf | Archiv/b;c.pdf\";'@SUM(A1);;7;ok;;", lines[1]);
            Assert.StartsWith("2026-12-14T09:30:05Z;'\tTab;\"'\rCr\";;Musterstadt;2;8;denied;P-ABC234;'-x", lines[2]);
            // kein Feld beginnt mit einem Formelzeichen
            foreach (string field in lines.Skip(1).SelectMany(l => l.Split(';')))
                Assert.False(field.Length > 0 && "=+-@\t\r".Contains(field[0]), "Feld " + field);
        }
    }
}
