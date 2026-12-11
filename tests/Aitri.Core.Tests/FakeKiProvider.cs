using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

// Eigenständig (nur Kern-Typen und System), damit andere Testprojekte die Datei mitbenutzen können, z. B. in ai.TRI.Tests:
//   <Compile Include="..\Aitri.Core.Tests\FakeKiProvider.cs" Link="FakeKiProvider.cs" />
namespace Aitri.Testing
{
    /// <summary>
    /// KI-Anbieter für Tests: liefert der Reihe nach vorgegebene Antworten (JSON, Ablehnung, unbrauchbare Antwort oder Ausnahme), jeweils mit
    /// Verbrauch, und zeichnet jede Anfrage samt Modell und Aufwand auf. Ist keine Antwort mehr vorgegeben, wirft er
    /// <see cref="InvalidOperationException"/> (ein Test soll nie unbemerkt mehr senden als gedacht). Nie ein Netzaufruf.
    /// </summary>
    public sealed class FakeKiProvider : IKiProvider
    {
        /// <summary>Eine Anfrage; <see cref="Token"/> ist das Abbruch-Token, das beim Anbieter ankam (für Abbruchtests).</summary>
        public sealed record Call(KiRequest Request, string Model, string Effort, CancellationToken Token);

        readonly Queue<Func<KiRequest, string, KiResult>> _replies = new();
        readonly List<Call> _calls = new();

        /// <summary>Verbrauch, wenn eine Antwort keinen eigenen mitbringt.</summary>
        public KiUsage DefaultUsage { get; set; } = new(100, 20, 0);

        /// <summary>Gesetzt: das Modell, das die Antwort als benutztes Modell meldet (z. B. nach einer Umleitung); sonst das angefragte.</summary>
        public string? AnswerModel { get; set; }

        /// <summary>Gesetzt: jede Anfrage wartet darauf (oder auf den Abbruch), bevor sie antwortet – für Wartehinweis- und Abbruchtests.</summary>
        public Task? WaitBefore { get; set; }

        /// <summary>Antwort von <see cref="TestAsync"/>: null = Verbindung in Ordnung, sonst die Meldung.</summary>
        public string? TestReply { get; set; }

        /// <summary>Alle Anfragen in der Reihenfolge des Eingangs (auch solche, die mit einer Ausnahme endeten).</summary>
        public IReadOnlyList<Call> Calls { get { lock (_calls) return _calls.ToArray(); } }

        /// <summary>Nächste Antwort: dieses JSON.</summary>
        public FakeKiProvider Reply(string json, KiUsage? usage = null)
        {
            JsonElement e = Parse(json);
            return Enqueue((_, model) => new KiResult(e, usage ?? DefaultUsage, model, null));
        }

        /// <summary>
        /// Nächste Antwort ohne JSON, mit dieser Meldung: eine Ablehnung (<see cref="KiResult.IsRefusal"/>, auf Wunsch mit der Kategorie des
        /// Anbieters). Die Meldung kann – wie bei einem fremden Anbieter – auch Text der KI sein.
        /// </summary>
        public FakeKiProvider Refuse(string message, KiUsage? usage = null, string? category = null)
            => Enqueue((_, model) => new KiResult(null, usage ?? DefaultUsage, model, message, IsRefusal: true, RefusalCategory: category));

        /// <summary>Nächste Anfrage endet mit dieser Ausnahme (Netz, Anmeldung …), ohne Verbrauch.</summary>
        public FakeKiProvider Fail(Exception e) => Enqueue((_, _) => throw e);

        /// <summary>Nächste Antwort frei gebaut (z. B. abhängig von der Anfrage).</summary>
        public FakeKiProvider Enqueue(Func<KiRequest, string, KiResult> reply)
        {
            lock (_replies) _replies.Enqueue(reply);
            return this;
        }

        public async Task<KiResult> SendAsync(KiRequest r, string model, string effort, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (_calls) _calls.Add(new Call(r, model, effort, ct));
            if (WaitBefore is { } wait) await wait.WaitAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            Func<KiRequest, string, KiResult> next;
            lock (_replies)
            {
                if (_replies.Count == 0) throw new InvalidOperationException("FakeKiProvider: keine Antwort vorgegeben");
                next = _replies.Dequeue();
            }
            return next(r, AnswerModel ?? model);
        }

        /// <summary>Antwortet mit <see cref="TestReply"/> und meldet dabei <see cref="DefaultUsage"/> als Verbrauch der Probe.</summary>
        public Task<string?> TestAsync(string model, CancellationToken ct, Action<string, KiUsage>? answered = null)
        {
            answered?.Invoke(AnswerModel ?? model, DefaultUsage);
            return Task.FromResult(TestReply);
        }

        static JsonElement Parse(string json)
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }
    }
}
