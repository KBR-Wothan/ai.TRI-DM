#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Testing;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>
    /// Namen kürzen und Abkürzungen vorschlagen über <see cref="KiService"/> (seit U1 statt eigenem Claude-Zugang): Funktion, Datenart und Aufwand
    /// stehen fest, Antworten werden geprüft übernommen, Sperren und Netzfehler kommen als Meldung zurück – nie gesendet ohne Einrichtung.
    /// </summary>
    public sealed class NameKiTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "aitri-nameki-" + Guid.NewGuid().ToString("N"));
        readonly Secrets _secrets = new Secrets();
        readonly FakeKiProvider _fake = new FakeKiProvider();

        sealed class Secrets : ISecretStore
        {
            readonly Dictionary<string, string> _d = new Dictionary<string, string>();
            public string? Get(string name) => _d.TryGetValue(name, out string? v) ? v : null;
            public void Set(string name, string? value) { if (value == null) _d.Remove(name); else _d[name] = value; }
        }

        public NameKiTests() => Directory.CreateDirectory(_dir);

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        KiService Service(bool withKey = true)
        {
            if (withKey) _secrets.Set(KiService.KeyName("claude"), "sk-test");
            var s = new KiSettings
            {
                Providers = { new KiProviderConfig { Id = "claude", Name = "Claude (Anthropic)", Kind = KiProviderKind.Anthropic } },
                Routes = { [KiFeature.ShortenNames] = new KiRoute { ProviderId = "claude" } },
            };
            var ledger = new KiUsageLedger(_dir);
            var gate = new KiGate(s, new SettingsStore(new SettingsPlace(_dir, false, true, null)), ledger);
            return new KiService(s, gate, ledger, _ => _fake, _secrets);
        }

        static AiNames Collected(params string[] names)
        {
            var ai = new AiNames();
            foreach (string n in names) ai.Get(n, 15, "Ordner");
            ai.Collecting = false;
            return ai;
        }

        [Fact]
        public async Task Shorten_ValidAnswer_TakenOver_FeatureNamesMedium()
        {
            AiNames ai = Collected("Zusammenfassung der Sitzung", "Protokoll der Besprechung");
            _fake.Reply("""{"items":[{"id":1,"name":"Zsfg Sitzung","note":"gekürzt"},{"id":2,"name":"Protokoll der Besprechung lang","note":""}]}""");

            string? problem = await NameKi.ShortenAsync(Service(), ai, "de", null!, new Progress(), true, true, null!, CancellationToken.None);

            Assert.Null(problem);
            FakeKiProvider.Call call = Assert.Single(_fake.Calls);
            Assert.Equal(KiFeature.ShortenNames, call.Request.Feature);
            Assert.Equal(KiData.Names, call.Request.Sends);
            Assert.Equal("medium", call.Effort);
            Assert.Equal("Zsfg Sitzung", ai.Get("Zusammenfassung der Sitzung", 15, "Ordner"));
            Assert.Null(ai.Get("Protokoll der Besprechung", 15, "Ordner"));   // zu lang: bleibt bei den Regeln
            Assert.Equal(1, ai.Answered);
        }

        [Fact]
        public async Task Shorten_NoKey_MessageAndNothingSent()
        {
            AiNames ai = Collected("Zusammenfassung der Sitzung");
            string? problem = await NameKi.ShortenAsync(Service(withKey: false), ai, "de", null!, new Progress(), true, true, null!, CancellationToken.None);
            Assert.False(string.IsNullOrEmpty(problem));
            Assert.Empty(_fake.Calls);
        }

        [Fact]
        public async Task Shorten_WithoutConsent_NotInteractive_Blocked()
        {
            AiNames ai = Collected("Zusammenfassung der Sitzung");
            string? problem = await NameKi.ShortenAsync(Service(), ai, "de", null!, new Progress(), false, false, "job1", CancellationToken.None);
            Assert.False(string.IsNullOrEmpty(problem));
            Assert.Empty(_fake.Calls);
        }

        [Fact]
        public async Task Shorten_NetworkError_ReturnsMessage_StopsBatches()
        {
            AiNames ai = Collected(Enumerable.Range(1, 61).Select(i => "Sehr langer Dateiname Nummer " + i).ToArray());
            _fake.Fail(new HttpRequestException("Keine Verbindung"));
            string? problem = await NameKi.ShortenAsync(Service(), ai, "de", null!, new Progress(), true, true, null!, CancellationToken.None);
            Assert.Equal("Keine Verbindung", problem);
            Assert.Single(_fake.Calls);   // zweites Paket (Name 61) nicht mehr gesendet
        }

        [Fact]
        public async Task Shorten_Refusal_KeepsRules_ContinuesWithNextBatch()
        {
            AiNames ai = Collected(Enumerable.Range(1, 61).Select(i => "Sehr langer Dateiname Nummer " + i).ToArray());
            _fake.Refuse("abgelehnt").Reply("""{"items":[{"id":61,"name":"Datei 61","note":""}]}""");
            string? problem = await NameKi.ShortenAsync(Service(), ai, "de", null!, new Progress(), true, true, null!, CancellationToken.None);
            Assert.Null(problem);
            Assert.Equal(2, _fake.Calls.Count);
            string first = ((KiText)Assert.Single(_fake.Calls[0].Request.Parts)).Text;
            Assert.Contains("\"id\":60,", first);
            Assert.DoesNotContain("\"id\":61,", first);   // Pakete zu 60 Namen
            Assert.Equal("Datei 61", ai.Get("Sehr langer Dateiname Nummer 61", 15, "Ordner"));
        }
    }
}
