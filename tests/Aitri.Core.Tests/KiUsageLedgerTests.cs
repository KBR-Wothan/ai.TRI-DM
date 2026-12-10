using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    public class KiUsageLedgerTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "aitri-test-" + Guid.NewGuid().ToString("N"));

        public KiUsageLedgerTests() => Directory.CreateDirectory(_dir);

        public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

        static readonly DateTime Dec = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        static readonly DateTime Nov = new(2026, 11, 30, 23, 59, 0, DateTimeKind.Utc);

        [Fact]
        public void Ledger_Month_SumsAndCosts()
        {
            var prices = KiPrices.Defaults();
            // Opus 5.5: 1 Mio. Eingabe + 1 Mio. Ausgabe = 4 + 20 = 24 USD
            Assert.Equal(24m, KiPrices.Cost(prices, "claude-opus-5-5", new KiUsage(1_000_000, 1_000_000, 0)));

            var ledger = new KiUsageLedger(_dir, () => Dec);
            ledger.Add("claude", "claude-opus-5-5", new KiUsage(1_000_000, 1_000_000, 0), 24m);
            ledger.Add("claude", "claude-opus-5-5", new KiUsage(500_000, 0, 0), KiPrices.Cost(prices, "claude-opus-5-5", new KiUsage(500_000, 0, 0)));
            ledger.Add("ollama", "llama3", new KiUsage(1000, 200, 0), KiPrices.Cost(prices, "llama3", new KiUsage(1000, 200, 0)));
            new KiUsageLedger(_dir, () => Nov).Add("claude", "claude-opus-5-5", new KiUsage(7, 7, 0), 1m);   // anderer Monat

            var m = ledger.Month(Dec);
            Assert.Equal(2, m.Count);
            var opus = m.Single(e => e.Model == "claude-opus-5-5");
            Assert.Equal(("claude", 2L, 1_500_000L, 1_000_000L, (decimal?)26m), (opus.Provider, opus.Requests, opus.In, opus.Out, opus.Cost));
            var llama = m.Single(e => e.Model == "llama3");
            Assert.Equal(("ollama", 1L, 1000L, 200L, (decimal?)null), (llama.Provider, llama.Requests, llama.In, llama.Out, llama.Cost));   // ohne Preis: nur Tokens
            Assert.Equal(26m, ledger.MonthCostUsd(Dec));

            Assert.Equal(1m, ledger.MonthCostUsd(Nov));
            Assert.Equal(7L, Assert.Single(ledger.Month(Nov)).In);
            Assert.True(File.Exists(Path.Combine(_dir, "ki-usage-2026-12.json")));
            Assert.True(File.Exists(Path.Combine(_dir, "ki-usage-2026-11.json")));
            Assert.Empty(ledger.Month(new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc)));
            Assert.Equal(0m, ledger.MonthCostUsd(new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc)));
        }

        [Fact]
        public void Prices_Defaults_CacheRead_DatedModel()
        {
            var p = KiPrices.Defaults();
            Assert.Equal(new KiPrice(4m, 20m, 0.20m), p["claude-opus-5-5"]);
            Assert.Equal(new KiPrice(2m, 10m, 0.10m), p["claude-sonnet-5-5"]);
            Assert.Equal(new KiPrice(0.10m, 0.50m), p["claude-haiku-5-5"]);
            Assert.Equal(new KiPrice(8m, 40m, 0.20m), p["claude-fable-5-2"]);
            Assert.Equal(4, p.Count);

            // Cache-Lesetokens zählen extra zum eigenen Preis; ohne eigenen Preis 10 % des Eingabepreises
            Assert.Equal(4m + 0.20m, KiPrices.Cost(p, "claude-opus-5-5", new KiUsage(1_000_000, 0, 1_000_000)));
            Assert.Equal(0.10m + 0.01m, KiPrices.Cost(p, "claude-haiku-5-5", new KiUsage(1_000_000, 0, 1_000_000)));
            Assert.Equal(0.000012m, KiPrices.Cost(p, "claude-sonnet-5-5", new KiUsage(1, 1, 0)));
            // eine datierte Fassung eines Modells kostet wie das Modell; ein bloß ähnlicher Name nicht
            Assert.Equal(24m, KiPrices.Cost(p, "claude-opus-5-5-20261101", new KiUsage(1_000_000, 1_000_000, 0)));
            Assert.Null(KiPrices.Cost(p, "claude-opus-5-55", new KiUsage(1, 1, 0)));
            Assert.Null(KiPrices.Cost(p, "", new KiUsage(1, 1, 0)));
        }

        [Fact]
        public async Task Ledger_TwoWriters_NoLostCounts()
        {
            // zwei Zähler wie aus zwei Prozessen; geschützt wird über die Sperrdatei, nicht über einen gemeinsamen Speicher
            var a = new KiUsageLedger(_dir, () => Dec);
            var b = new KiUsageLedger(_dir, () => Dec);
            const int N = 200;
            var ct = TestContext.Current.CancellationToken;
            var t1 = Task.Run(() => { for (int i = 0; i < N; i++) a.Add("claude", "claude-opus-5-5", new KiUsage(10, 1, 0), 0.01m); }, ct);
            var t2 = Task.Run(() => { for (int i = 0; i < N; i++) b.Add("claude", "claude-opus-5-5", new KiUsage(20, 2, 0), 0.02m); }, ct);
            var t3 = Task.Run(() => { for (int i = 0; i < N; i++) b.Add("ollama", "llama3", new KiUsage(1, 1, 0), null); }, ct);
            await Task.WhenAll(t1, t2, t3);

            var m = new KiUsageLedger(_dir, () => Dec).Month(Dec);
            var opus = m.Single(e => e.Provider == "claude");
            Assert.Equal(2L * N, opus.Requests);
            Assert.Equal(30L * N, opus.In);
            Assert.Equal(3L * N, opus.Out);
            Assert.Equal(0.03m * N, opus.Cost);
            Assert.Equal((long)N, m.Single(e => e.Provider == "ollama").Requests);
            // die Datei ist gültiges JSON, keine Reste
            using (JsonDocument.Parse(File.ReadAllText(Path.Combine(_dir, KiUsageLedger.FileName(Dec))))) { }
            Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        }

        [Fact]
        public void Ledger_BrokenFile_KeptAside_CountingGoesOn()
        {
            string file = Path.Combine(_dir, KiUsageLedger.FileName(Dec));
            File.WriteAllText(file, "{ kaputt");
            var ledger = new KiUsageLedger(_dir, () => Dec);
            Assert.Empty(ledger.Month(Dec));   // lesen ändert nichts
            Assert.Equal("{ kaputt", File.ReadAllText(file));

            ledger.Add("claude", "claude-opus-5-5", new KiUsage(1, 1, 0), 0.5m);
            Assert.Equal(1L, Assert.Single(ledger.Month(Dec)).Requests);
            string kept = Assert.Single(Directory.GetFiles(_dir, KiUsageLedger.FileName(Dec) + ".defekt*"));
            Assert.Equal("{ kaputt", File.ReadAllText(kept));
        }
    }
}
