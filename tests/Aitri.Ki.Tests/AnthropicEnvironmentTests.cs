using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using Xunit;
using static Aitri.Ki.Tests.AnthropicProviderTests;
using static Aitri.Ki.Tests.KiTestData;

namespace Aitri.Ki.Tests
{
    /// <summary>Tests, die Umgebungsvariablen des Prozesses setzen: laufen allein, nie neben anderen Tests.</summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class EnvironmentCollection
    {
        public const string Name = "Umgebungsvariablen";
    }

    [Collection(EnvironmentCollection.Name)]
    public class AnthropicEnvironmentTests
    {
        /// <summary>
        /// Alle Variablen, die das SDK liest (Ziel, Anmeldung, Profile, Telemetrie). Gesetzt, damit ein Lesen auffiele: fremde Adresse,
        /// fremde Schlüssel, nicht vorhandenes Profil bzw. Token-Datei, Telemetrie mit Inhalt.
        /// </summary>
        static readonly Dictionary<string, string> Hostile = new()
        {
            ["ANTHROPIC_BASE_URL"] = "https://elsewhere.example.test",
            ["ANTHROPIC_API_KEY"] = "sk-ant-from-environment",
            ["ANTHROPIC_AUTH_TOKEN"] = "token-from-environment",
            ["ANTHROPIC_PROFILE"] = "aitri-test-missing-profile",
            ["ANTHROPIC_CONFIG_DIR"] = Path.Combine(Path.GetTempPath(), "aitri-test-" + Guid.NewGuid().ToString("N")),
            ["ANTHROPIC_FEDERATION_RULE_ID"] = "fdrl_from_environment",
            ["ANTHROPIC_IDENTITY_TOKEN_FILE"] = Path.Combine(Path.GetTempPath(), "aitri-test-" + Guid.NewGuid().ToString("N"), "token"),
            ["ANTHROPIC_SERVICE_ACCOUNT_ID"] = "svac_from_environment",
            ["ANTHROPIC_OPEN_TELEMETRY"] = "true",
            ["ANTHROPIC_OPEN_TELEMETRY_TRACES_CONTENT_MODE"] = "content",
        };

        [Fact]
        public async Task Anthropic_EnvironmentVariables_ChangeNothing()
        {
            var saved = new Dictionary<string, string?>();
            foreach (var kv in Hostile)
            {
                saved[kv.Key] = Environment.GetEnvironmentVariable(kv.Key);
                Environment.SetEnvironmentVariable(kv.Key, kv.Value);
            }
            var spans = new List<string>();
            using var listener = new ActivityListener
            {
                ShouldListenTo = s => s.Name.StartsWith("com.anthropic", StringComparison.Ordinal),
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStarted = a => { lock (spans) spans.Add(a.Source.Name + " " + a.DisplayName); },
            };
            ActivitySource.AddActivityListener(listener);
            try
            {
                var h = new RecordingHandler().Reply(HttpStatusCode.OK, Message(TextBlocks("""{"name":"a"}""")));
                IKiProvider p = KiProviderFactory.Create(Config(), Secrets(), h);

                KiResult r = await p.SendAsync(Request(new KiText("vertraulich")), "claude-opus-5-5", "low", TestContext.Current.CancellationToken);

                Assert.NotNull(r.Json);
                var seen = Assert.Single(h.Requests);
                Assert.Equal("https://api.anthropic.com/v1/messages", seen.Uri.GetLeftPart(UriPartial.Path));
                Assert.Equal("Bearer " + Key, seen.Header("Authorization"));
                foreach (var kv in Hostile)
                    Assert.DoesNotContain(seen.Headers.Values, v => v.Contains(kv.Value, StringComparison.Ordinal));
                Assert.Empty(spans);   // keine Spans – also auch kein Anfrageinhalt in Telemetrie, kein traceparent vom SDK
            }
            finally
            {
                foreach (var kv in saved) Environment.SetEnvironmentVariable(kv.Key, kv.Value);
            }
        }
    }
}
