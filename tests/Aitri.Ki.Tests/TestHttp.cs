using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Ki.Tests
{
    /// <summary>
    /// Nachgebauter HTTP-Weg: zeichnet jede Anfrage auf (Methode, Adresse, Kopfzeilen, Inhalt) und liefert der Reihe nach vorgegebene Antworten.
    /// Ist keine Antwort mehr vorgegeben, endet die Anfrage mit <see cref="InvalidOperationException"/>. Nie ein echter Netzaufruf.
    /// </summary>
    sealed class RecordingHandler : HttpMessageHandler
    {
        public sealed record Seen(HttpMethod Method, Uri Uri, IReadOnlyDictionary<string, string> Headers, string Body)
        {
            public string? Header(string name) => Headers.TryGetValue(name, out string? v) ? v : null;

            public JsonElement Json()
            {
                using var doc = JsonDocument.Parse(Body);
                return doc.RootElement.Clone();
            }
        }

        readonly Queue<(HttpStatusCode Code, string Body)> _replies = new();
        readonly List<Seen> _requests = new();

        public IReadOnlyList<Seen> Requests { get { lock (_requests) return _requests.ToArray(); } }

        public RecordingHandler Reply(HttpStatusCode code, string body)
        {
            lock (_replies) _replies.Enqueue((code, body));
            return this;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in request.Headers) headers[h.Key] = string.Join(",", h.Value);
            if (request.Content != null) foreach (var h in request.Content.Headers) headers[h.Key] = string.Join(",", h.Value);
            lock (_requests) _requests.Add(new Seen(request.Method, request.RequestUri!, headers, body));

            (HttpStatusCode Code, string Body) reply;
            lock (_replies)
            {
                if (_replies.Count == 0) throw new InvalidOperationException("RecordingHandler: keine Antwort vorgegeben");
                reply = _replies.Dequeue();
            }
            return new HttpResponseMessage(reply.Code)
            {
                Content = new StringContent(reply.Body, Encoding.UTF8, "application/json"),
                RequestMessage = request,
            };
        }
    }

    /// <summary>Ein Dienst, der nie antwortet: jede Anfrage wartet bis zum Abbruch. Zählt die Versuche.</summary>
    sealed class HangingHandler : HttpMessageHandler
    {
        int _attempts;

        public int Attempts => Volatile.Read(ref _attempts);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _attempts);
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("nicht erreichbar");
        }
    }

    sealed class MemorySecretStore : ISecretStore
    {
        readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

        public string? Get(string name)
        {
            lock (_values) return _values.TryGetValue(name, out string? v) ? v : null;
        }

        public void Set(string name, string? value)
        {
            lock (_values)
            {
                if (value == null) _values.Remove(name);
                else _values[name] = value;
            }
        }
    }

    static class KiTestData
    {
        public static JsonElement Parse(string json)
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }

        public static JsonElement Schema() => Parse("""
            {"type":"object","properties":{"name":{"type":"string"}},"required":["name"],"additionalProperties":false}
            """);

        public static KiRequest Request(params KiPart[] parts)
            => new(KiFeature.NameFromContent, "Schlage einen Dateinamen vor.", parts, Schema(), KiData.Content);

        /// <summary>Text eines Inhalts, der als Zeichenkette oder als Liste von Textblöcken kommen darf.</summary>
        public static string Text(JsonElement content) => content.ValueKind == JsonValueKind.String
            ? content.GetString()!
            : string.Concat(content.EnumerateArray().Where(b => b.GetProperty("type").GetString() == "text").Select(b => b.GetProperty("text").GetString()));
    }
}
