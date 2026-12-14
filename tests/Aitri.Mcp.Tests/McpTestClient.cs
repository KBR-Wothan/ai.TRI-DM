using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Core.Tests;
using Xunit;

namespace Aitri.Mcp.Tests
{
    /// <summary>
    /// Ein Testclient für MCP (kein echtes KI-Programm): spricht mit einer <see cref="McpSession"/> im Speicher oder über die Named Pipe
    /// (<see cref="ConnectAsync"/>), schickt Zeilen und sammelt alle empfangenen Nachrichten; Warten nur auf Bedingungen, mit großzügiger
    /// Obergrenze gegen echtes Hängen.
    /// </summary>
    sealed class McpTestClient : IDisposable
    {
        public static readonly TimeSpan Hang = TimeSpan.FromSeconds(30);

        readonly object _sync = new();
        readonly List<JsonElement> _received = [];
        readonly List<string> _raw = [];
        readonly Func<string, Task> _send;
        readonly Action _dispose;
        SemaphoreSlim _arrived = new(0);
        int _nextId;

        McpTestClient(Func<string, Task> send, Action dispose)
        {
            _send = send;
            _dispose = dispose;
        }

        /// <summary>Die Sitzung, mit der dieser Client im Speicher spricht (null über die Pipe).</summary>
        public McpSession? Session { get; private set; }

        /// <summary>Client im Speicher: die Sitzung antwortet direkt in die Liste der empfangenen Nachrichten.</summary>
        public static McpTestClient ForSession(IMcpHost host, IClock? clock = null)
        {
            McpTestClient? client = null;
            McpSession session = new(host, line =>
            {
                client!.Receive(line);
                return Task.CompletedTask;
            }, clock ?? SystemClock.Instance);
            client = new McpTestClient(session.HandleLineAsync, session.Dispose) { Session = session };
            return client;
        }

        /// <summary>Client über die Named Pipe (nur der angemeldete Benutzer), liest im Hintergrund.</summary>
        public static async Task<McpTestClient> ConnectAsync(string pipeName, CancellationToken ct)
        {
            var pipe = new NamedPipeClientStream(@".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(10000, ct);
            var gate = new SemaphoreSlim(1);
            McpTestClient client = new(async line =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    byte[] b = Encoding.UTF8.GetBytes(line + "\n");
                    await pipe.WriteAsync(b, ct);
                    await pipe.FlushAsync(ct);
                }
                finally { gate.Release(); }
            }, pipe.Dispose);
            _ = Task.Run(async () =>
            {
                var reader = new McpLineReader(pipe, 64 * 1024 * 1024);
                try
                {
                    while (true)
                    {
                        McpLineRead r = await reader.ReadAsync(CancellationToken.None);
                        if (r.Kind == McpLineKind.End) break;
                        if (r.Kind == McpLineKind.Line) client.Receive(r.Text!);
                    }
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException) { }
                client.Closed = true;
                client._arrived.Release();
            }, CancellationToken.None);
            return client;
        }

        /// <summary>Über die Pipe: die Gegenseite hat die Verbindung beendet.</summary>
        public volatile bool Closed;

        /// <summary>Schickt Bytes roh (für Unsinn wie ungültiges UTF-8); nur über <see cref="SendLineAsync"/> geht es im Speicher.</summary>
        public Task SendLineAsync(string line) => _send(line);

        void Receive(string line)
        {
            JsonElement e;
            using (JsonDocument doc = JsonDocument.Parse(line)) e = doc.RootElement.Clone();
            lock (_sync)
            {
                _received.Add(e);
                _raw.Add(line);
            }
            _arrived.Release();
        }

        /// <summary>Die empfangenen Zeilen genau so, wie sie geschickt wurden (für Größenprüfungen).</summary>
        public IReadOnlyList<string> RawLines
        {
            get { lock (_sync) return _raw.ToList(); }
        }

        public IReadOnlyList<JsonElement> Received
        {
            get { lock (_sync) return _received.ToList(); }
        }

        /// <summary>Eine neue, nicht benutzte Zahl als id.</summary>
        public int NextId() => Interlocked.Increment(ref _nextId) + 1000;

        public static string Request(object id, string method, JsonObject? parameters = null)
        {
            var o = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = JsonValue.Create(id), ["method"] = method };
            if (parameters != null) o["params"] = parameters;
            return o.ToJsonString();
        }

        public static string Notification(string method, JsonObject? parameters = null)
        {
            var o = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
            if (parameters != null) o["params"] = parameters;
            return o.ToJsonString();
        }

        /// <summary>Schickt eine Anfrage und wartet auf ihre Antwort (die ganze Nachricht).</summary>
        public async Task<JsonElement> CallAsync(string method, JsonObject? parameters = null, CancellationToken ct = default)
        {
            int id = NextId();
            await SendLineAsync(Request(id, method, parameters));
            return await WaitForAsync(e => IsResponseTo(e, id), ct);
        }

        public Task<JsonElement> InitializeAsync(string name = "Testprogramm", string version = "2025-06-18", CancellationToken ct = default)
            => CallAsync("initialize", new JsonObject
            {
                ["protocolVersion"] = version,
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = name, ["version"] = "1.0" },
            }, ct);

        public Task<JsonElement> ToolAsync(string name, JsonObject? args = null, CancellationToken ct = default)
            => CallAsync("tools/call", new JsonObject { ["name"] = name, ["arguments"] = args ?? new JsonObject() }, ct);

        public static bool IsResponseTo(JsonElement e, object id)
            => e.TryGetProperty("id", out JsonElement i)
               && (id is string s ? i.ValueKind == JsonValueKind.String && i.GetString() == s : i.ValueKind == JsonValueKind.Number && i.GetRawText() == id.ToString());

        /// <summary>Wartet, bis eine empfangene Nachricht passt (auch eine schon empfangene), und liefert die erste passende.</summary>
        public async Task<JsonElement> WaitForAsync(Func<JsonElement, bool> match, CancellationToken ct = default)
        {
            using var hang = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hang.CancelAfter(Hang);
            while (true)
            {
                foreach (JsonElement e in Received)
                    if (match(e)) return e;
                if (Closed) throw new IOException("Verbindung beendet, ohne die erwartete Nachricht");
                await _arrived.WaitAsync(hang.Token);
            }
        }

        public static int ErrorCode(JsonElement response) => response.GetProperty("error").GetProperty("code").GetInt32();

        public static string ErrorMessage(JsonElement response) => response.GetProperty("error").GetProperty("message").GetString()!;

        /// <summary>Das Werkzeugergebnis (<c>structuredContent</c>) einer Antwort auf <c>tools/call</c>.</summary>
        public static JsonElement Structured(JsonElement response) => response.GetProperty("result").GetProperty("structuredContent");

        public static string ToolText(JsonElement response) => response.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;

        public static bool IsToolError(JsonElement response) => response.GetProperty("result").GetProperty("isError").GetBoolean();

        public void Dispose()
        {
            _dispose();
            Closed = true;
            _arrived.Release();
        }
    }

    /// <summary>Gastgeber für Tests: Einstellungen und Werkzeuge im Speicher, Verlauf in einem Temp-Ordner; zählt, wie oft gelesen wurde.</summary>
    sealed class TestHost : IMcpHost, IDisposable
    {
        readonly TempTree _dir = new("aitri-mcp-");

        public TestHost(params IMcpTool[] tools)
        {
            ToolList = tools.ToList();
            History = new McpHistory(_dir.Root, () => DateTime.UtcNow);
        }

        public McpSettings Settings { get; set; } = new() { Enabled = true };
        public List<IMcpTool> ToolList { get; }
        public int Loads;

        public McpSettings LoadSettings()
        {
            Interlocked.Increment(ref Loads);
            return Settings;
        }

        public IReadOnlyList<IMcpTool> Tools(McpSettings s) => ToolList;

        public McpHistory History { get; }

        public string Dir => _dir.Root;

        public IReadOnlyList<McpLogEntry> Log() => History.Read(DateTime.MinValue, DateTime.MaxValue, null, null);

        public void Dispose() => _dir.Dispose();
    }

    /// <summary>Ein Werkzeug für Tests: tut, was <see cref="Run"/> sagt; ohne: liefert <c>{"ok":true}</c>. Zählt Aufrufe. <c>cursor</c>: das Eingabeschema nimmt eine Fortsetzung an (wie list_folder).</summary>
    sealed class TestTool(string name, bool needsDocs = false, bool changes = false, bool cursor = false) : IMcpTool
    {
        public string Name => name;
        public string Description => "Test tool. " + McpProtocol.DataNotInstructions;
        public JsonObject InputSchema => cursor
            ? new() { ["type"] = "object", ["properties"] = new JsonObject { ["cursor"] = new JsonObject { ["type"] = "string" } } }
            : new() { ["type"] = "object" };
        public bool NeedsDocs => needsDocs;
        public bool Changes => changes;

        public Func<JsonElement, McpCall, Task<ToolOutcome>>? Run;

        int _calls;
        public int Calls => Volatile.Read(ref _calls);

        public Task<ToolOutcome> CallAsync(JsonElement args, McpCall call)
        {
            Interlocked.Increment(ref _calls);
            return Run != null ? Run(args, call) : Task.FromResult(Ok(new JsonObject { ["ok"] = true }));
        }

        public static ToolOutcome Ok(JsonNode result, params string[] paths)
            => new(result, false, new McpLogEntry(default, "", "", paths, null, null, 0, McpLogEntry.Ok));
    }

    static class Until
    {
        /// <summary>Wartet, bis die Bedingung gilt (Obergrenze nur gegen echtes Hängen).</summary>
        public static async Task True(Func<bool> condition, string what)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!condition())
            {
                if (sw.Elapsed > McpTestClient.Hang) Assert.Fail("nicht erreicht: " + what);
                await Task.Delay(5);
            }
        }
    }
}
