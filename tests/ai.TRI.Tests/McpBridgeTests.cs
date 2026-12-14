using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Testing;
using Avalonia.Headless.XUnit;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>Zeilen über einen Strom schicken und empfangen (für stdio der Brücke und die MCP-Pipe), mit Warten auf Bedingungen.</summary>
    sealed class LineChannel : IDisposable
    {
        public static readonly TimeSpan Hang = TimeSpan.FromSeconds(60);

        readonly Stream _write;
        readonly object _sync = new();
        readonly List<string> _lines = [];
        readonly SemaphoreSlim _arrived = new(0);
        readonly Task _reading;
        readonly IDisposable[] _owned;

        public LineChannel(Stream read, Stream write, params IDisposable[] owned)
        {
            _write = write;
            _owned = owned;
            _reading = Task.Run(async () =>
            {
                var reader = new McpLineReader(read, 64 * 1024 * 1024);
                try
                {
                    while (true)
                    {
                        McpLineRead r = await reader.ReadAsync(CancellationToken.None);
                        if (r.Kind == McpLineKind.End) break;
                        if (r.Kind == McpLineKind.Line)
                            lock (_sync) _lines.Add(r.Text!);
                        _arrived.Release();
                    }
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException) { }
                Ended = true;
                _arrived.Release();
            });
        }

        /// <summary>Die Gegenseite hat geschlossen (Ende des Lesens).</summary>
        public volatile bool Ended;

        public Task Reading => _reading;

        public IReadOnlyList<string> Lines
        {
            get { lock (_sync) return _lines.ToList(); }
        }

        public IReadOnlyList<JsonElement> Messages => Lines.Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList();

        public async Task SendAsync(string line)
        {
            byte[] b = Encoding.UTF8.GetBytes(line + "\n");
            await _write.WriteAsync(b);
            await _write.FlushAsync();
        }

        public async Task<JsonElement> WaitForAsync(Func<JsonElement, bool> match)
        {
            var sw = Stopwatch.StartNew();
            while (true)
            {
                foreach (JsonElement e in Messages)
                    if (match(e)) return e;
                if (Ended) throw new IOException("Ende ohne die erwartete Nachricht; bisher: " + string.Join(" | ", Lines));
                TimeSpan left = Hang - sw.Elapsed;
                if (left <= TimeSpan.Zero) throw new TimeoutException("Nachricht nicht gekommen; bisher: " + string.Join(" | ", Lines));
                await _arrived.WaitAsync(left);
            }
        }

        public async Task<string> WaitForLineAsync(Func<string, bool> match)
        {
            var sw = Stopwatch.StartNew();
            while (true)
            {
                foreach (string l in Lines)
                    if (match(l)) return l;
                if (Ended) throw new IOException("Ende ohne die erwartete Zeile; bisher: " + string.Join(" | ", Lines));
                TimeSpan left = Hang - sw.Elapsed;
                if (left <= TimeSpan.Zero) throw new TimeoutException("Zeile nicht gekommen; bisher: " + string.Join(" | ", Lines));
                await _arrived.WaitAsync(left);
            }
        }

        public static string Request(object id, string method, JsonObject? parameters = null)
        {
            var o = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = JsonValue.Create(id), ["method"] = method };
            if (parameters != null) o["params"] = parameters;
            return o.ToJsonString();
        }

        public static string Initialize(object id, string name = "Testprogramm") => Request(id, "initialize", new JsonObject
        {
            ["protocolVersion"] = "2025-03-26",
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = name, ["version"] = "1.0" },
        });

        public static bool IsResponseTo(JsonElement e, object id)
            => e.TryGetProperty("id", out JsonElement i)
               && (id is string s ? i.ValueKind == JsonValueKind.String && i.GetString() == s : i.ValueKind == JsonValueKind.Number && i.GetRawText() == id.ToString());

        public static bool IsMethod(JsonElement e, string method) => e.TryGetProperty("method", out JsonElement m) && m.GetString() == method;

        public static int ErrorCode(JsonElement e) => e.GetProperty("error").GetProperty("code").GetInt32();

        public static string ErrorMessage(JsonElement e) => e.GetProperty("error").GetProperty("message").GetString()!;

        public void Dispose()
        {
            foreach (IDisposable d in _owned) d.Dispose();
        }
    }

    /// <summary>
    /// Ersatz für die MCP-Pipe des Infobereichs: einige Instanzen stehen von Anfang an bereit (kein Moment ohne freie Instanz, auch unter Last),
    /// jede Verbindung zeichnet ihre Zeilen auf und antwortet über <see cref="Answer"/>. <see cref="DropConnections"/> bricht alle Verbindungen ab
    /// (wie ein beendeter Infobereich); die übrigen Instanzen nehmen weiter an.
    /// </summary>
    sealed class FakeMcpPipe : IDisposable
    {
        readonly CancellationTokenSource _stop = new();
        readonly List<NamedPipeServerStream> _instances = [];
        readonly object _sync = new();

        public FakeMcpPipe(string name, int instances = 4)
        {
            Name = name;
            for (int i = 0; i < instances; i++)
            {
                var s = new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 64 * 1024, 64 * 1024);
                _instances.Add(s);
                _ = ServeAsync(s);
            }
        }

        public string Name { get; }

        /// <summary>Antwort auf eine Zeile (null = keine).</summary>
        public Func<string, string?> Answer { get; set; } = line =>
        {
            JsonElement e = JsonDocument.Parse(line).RootElement;
            if (!e.TryGetProperty("id", out JsonElement id)) return null;
            return "{\"jsonrpc\":\"2.0\",\"id\":" + id.GetRawText() + ",\"result\":{\"from\":\"fake\"}}";
        };

        /// <summary>Je Verbindung die empfangenen Zeilen, in der Reihenfolge der Verbindungen.</summary>
        public List<List<string>> Connections { get; } = [];

        public IReadOnlyList<string> Received(int connection)
        {
            lock (_sync) return connection < Connections.Count ? Connections[connection].ToList() : [];
        }

        public int ConnectionCount
        {
            get { lock (_sync) return Connections.Count; }
        }

        /// <summary>Verbindungen, deren Gegenseite (die Brücke) geschlossen hat.</summary>
        public int Closed;

        readonly List<NamedPipeServerStream> _connected = [];

        async Task ServeAsync(NamedPipeServerStream s)
        {
            try
            {
                await s.WaitForConnectionAsync(_stop.Token);
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException) { return; }
            List<string> lines = [];
            lock (_sync)
            {
                Connections.Add(lines);
                _connected.Add(s);
            }
            var reader = new McpLineReader(s, 16 * 1024 * 1024);
            try
            {
                while (true)
                {
                    McpLineRead r = await reader.ReadAsync(_stop.Token);
                    if (r.Kind == McpLineKind.End) break;
                    if (r.Kind != McpLineKind.Line) continue;
                    lock (_sync) lines.Add(r.Text!);
                    string? answer = Answer(r.Text!);
                    if (answer == null) continue;
                    byte[] b = Encoding.UTF8.GetBytes(answer + "\n");
                    await s.WriteAsync(b, _stop.Token);
                    await s.FlushAsync(_stop.Token);
                }
                Interlocked.Increment(ref Closed);
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException) { }
        }

        /// <summary>Unaufgefordert an alle verbundenen Brücken schreiben (z. B. eine Benachrichtigung).</summary>
        public async Task PushAsync(string line)
        {
            NamedPipeServerStream[] all;
            lock (_sync) all = _connected.ToArray();
            foreach (NamedPipeServerStream s in all)
            {
                byte[] b = Encoding.UTF8.GetBytes(line + "\n");
                await s.WriteAsync(b);
                await s.FlushAsync();
            }
        }

        /// <summary>Alle bestehenden Verbindungen brechen ab (der Infobereich endet); freie Instanzen nehmen weiter an.</summary>
        public void DropConnections()
        {
            NamedPipeServerStream[] all;
            lock (_sync)
            {
                all = _connected.ToArray();
                _connected.Clear();
            }
            foreach (NamedPipeServerStream s in all) s.Dispose();
        }

        public void Dispose()
        {
            _stop.Cancel();
            lock (_sync) foreach (NamedPipeServerStream s in _instances) s.Dispose();
        }
    }

    /// <summary>Die Brücke im eigenen Prozess: stdin/stdout über anonyme Pipes, die Pipe des Infobereichs mit eigenem Testnamen.</summary>
    sealed class BridgeRun : IDisposable
    {
        readonly AnonymousPipeServerStream _toBridge = new(PipeDirection.Out, HandleInheritability.None);
        readonly AnonymousPipeServerStream _fromBridge = new(PipeDirection.In, HandleInheritability.None);
        readonly AnonymousPipeClientStream _stdin, _stdout;
        readonly CancellationTokenSource _cts = new();

        public BridgeRun(string pipeName, Func<bool> startTray, TimeSpan wait)
        {
            _stdin = new AnonymousPipeClientStream(PipeDirection.In, _toBridge.ClientSafePipeHandle);
            _stdout = new AnonymousPipeClientStream(PipeDirection.Out, _fromBridge.ClientSafePipeHandle);
            Client = new LineChannel(_fromBridge, _toBridge);
            Exit = Task.Run(async () =>
            {
                try
                {
                    return await McpBridge.RunAsync(_stdin, _stdout, pipeName, startTray, wait, _cts.Token);
                }
                finally
                {
                    _stdout.Dispose();   // wie das Ende des Prozesses: der Client sieht das Ende der Ausgabe
                }
            });
        }

        /// <summary>Der Client (das KI-Programm): schreibt auf stdin der Brücke, liest ihr stdout.</summary>
        public LineChannel Client { get; }

        public Task<int> Exit { get; }

        /// <summary>stdin zu (das KI-Programm endet).</summary>
        public void CloseStdin() => _toBridge.Dispose();

        public void Dispose()
        {
            _cts.Cancel();
            _toBridge.Dispose();
            try { Exit.Wait(TimeSpan.FromSeconds(10)); }
            catch (AggregateException) { }
            _stdin.Dispose();
            _fromBridge.Dispose();
        }
    }

    /// <summary>
    /// Die Brücke <c>ai.TRI.exe --mcp</c> (Konzept 5.6.2, Festlegung 2 des Bauplans) im eigenen Prozess, mit einem Ersatz der MCP-Pipe des
    /// Infobereichs: durchreichen, Infobereich starten und warten, Abbruch der Pipe, Ende von stdin, ausgeschalteter Server.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class McpBridgeTests : IDisposable
    {
        readonly string _settings = Path.Combine(Path.GetTempPath(), "aitri-bridge-" + Guid.NewGuid().ToString("N"));

        public McpBridgeTests() => Directory.CreateDirectory(_settings);

        public void Dispose()
        {
            try { Directory.Delete(_settings, true); }
            catch (IOException) { }
        }

        static string TestPipe() => "ai.TRI-test-" + Guid.NewGuid().ToString("N") + "-mcp";

        static readonly TimeSpan ShortWait = TimeSpan.FromMilliseconds(1500);

        [Fact]
        public async Task Bridge_RelaysBothWays_Unchanged()
        {
            using var tray = new FakeMcpPipe(TestPipe());
            tray.Answer = line => line.Contains("\"ping\"") ? "{ \"id\" : 7 ,\"result\":{\"text\":\"Grüße \\u00fc\"},  \"jsonrpc\":\"2.0\"}" : null;
            int starts = 0;
            using var run = new BridgeRun(tray.Name, () => { starts++; return true; }, ShortWait);

            // ungewöhnliche Schreibweise, Umlaute, Leerraum: kommt Byte für Byte so an
            string request = "{ \"method\" : \"ping\", \"id\":7 ,\"jsonrpc\":\"2.0\", \"params\":{\"x\":\"Rechnungen\\\\R-1043.pdf ä\"} }";
            await run.Client.SendAsync(request);
            string answer = await run.Client.WaitForLineAsync(l => l.Contains("Grüße"));
            Assert.Equal("{ \"id\" : 7 ,\"result\":{\"text\":\"Grüße \\u00fc\"},  \"jsonrpc\":\"2.0\"}", answer);
            Assert.Equal([request], tray.Received(0));

            // Benachrichtigungen in beide Richtungen
            string note = "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":{\"requestId\":7}}";
            await run.Client.SendAsync(note);
            await Until(() => tray.Received(0).Count == 2);
            Assert.Equal(note, tray.Received(0)[1]);
            string changed = "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/tools/list_changed\"}";
            await tray.PushAsync(changed);
            Assert.Equal(changed, await run.Client.WaitForLineAsync(l => l.Contains("list_changed")));

            Assert.Equal(0, starts);   // der Infobereich lief schon
            Assert.Equal(1, tray.ConnectionCount);
        }

        [Fact]
        public async Task Bridge_NoTray_StartsTrayAndWaits10s_ThenErrors()
        {
            Assert.Equal(TimeSpan.FromSeconds(10), McpBridge.TrayWait);
            string pipe = TestPipe();

            // der gestartete Infobereich öffnet seine Pipe erst nach einer Weile: die Brücke wartet auf ihn
            FakeMcpPipe? late = null;
            int starts = 0;
            using (var run = new BridgeRun(pipe, () =>
            {
                starts++;
                _ = Task.Run(async () =>
                {
                    await Task.Delay(700);
                    late = new FakeMcpPipe(pipe);
                });
                return true;
            }, TimeSpan.FromSeconds(30)))
            {
                await run.Client.SendAsync(LineChannel.Initialize(1));
                JsonElement ok = await run.Client.WaitForAsync(e => LineChannel.IsResponseTo(e, 1));
                Assert.Equal("fake", ok.GetProperty("result").GetProperty("from").GetString());
                Assert.Equal(1, starts);
            }
            late?.Dispose();

            // es kommt keiner: nach der Wartezeit Fehler „antwortet nicht“; die nächste Anfrage sofort ebenso, ohne neuen Start
            starts = 0;
            using (var run = new BridgeRun(TestPipe(), () => { starts++; return true; }, ShortWait))
            {
                var sw = Stopwatch.StartNew();
                await run.Client.SendAsync(LineChannel.Initialize(1));
                JsonElement e = await run.Client.WaitForAsync(x => LineChannel.IsResponseTo(x, 1));
                Assert.True(sw.Elapsed >= ShortWait, "gewartet: " + sw.Elapsed);
                Assert.Equal(-32002, LineChannel.ErrorCode(e));
                Assert.Equal(L.T("ai.TRI antwortet nicht – läuft ai.TRI? (Infobereich)"), LineChannel.ErrorMessage(e));
                Assert.Equal(1, starts);

                sw.Restart();
                await run.Client.SendAsync(LineChannel.Request(2, "tools/list"));
                JsonElement e2 = await run.Client.WaitForAsync(x => LineChannel.IsResponseTo(x, 2));
                Assert.Equal(-32002, LineChannel.ErrorCode(e2));
                Assert.True(sw.Elapsed < ShortWait, "zweite Anfrage: " + sw.Elapsed);
                Assert.Equal(1, starts);
            }

            // der Start selbst scheitert: ebenso „antwortet nicht“
            using (var run = new BridgeRun(TestPipe(), () => throw new FsException(FsError.NotFound, "ai.TRI.exe", "fehlt"), ShortWait))
            {
                await run.Client.SendAsync(LineChannel.Request(3, "ping"));
                Assert.Equal(-32002, LineChannel.ErrorCode(await run.Client.WaitForAsync(x => LineChannel.IsResponseTo(x, 3))));
            }
        }

        [Fact]
        public async Task Bridge_PipeLost_PendingErrored_Reconnects_ReplaysInitialize()
        {
            using var tray = new FakeMcpPipe(TestPipe());
            tray.Answer = line =>
            {
                JsonElement e = JsonDocument.Parse(line).RootElement;
                if (!e.TryGetProperty("id", out JsonElement id) || LineChannel.IsMethod(e, "tools/call")) return null;   // tools/call hängt
                return "{\"jsonrpc\":\"2.0\",\"id\":" + id.GetRawText() + ",\"result\":{\"method\":\"" + e.GetProperty("method").GetString() + "\"}}";
            };
            int starts = 0;
            using var run = new BridgeRun(tray.Name, () => { starts++; return true; }, ShortWait);
            string init = LineChannel.Initialize(1, "Claude Desktop");
            await run.Client.SendAsync(init);
            await run.Client.WaitForAsync(e => LineChannel.IsResponseTo(e, 1));
            await run.Client.SendAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
            await run.Client.SendAsync(LineChannel.Request("lauf-5", "tools/call", new JsonObject { ["name"] = "search" }));
            await Until(() => tray.Received(0).Count == 3);

            tray.DropConnections();   // der Infobereich wurde beendet
            JsonElement lost = await run.Client.WaitForAsync(e => LineChannel.IsResponseTo(e, "lauf-5"));
            Assert.Equal(-32002, LineChannel.ErrorCode(lost));
            Assert.Equal(L.T("ai.TRI wurde beendet."), LineChannel.ErrorMessage(lost));

            // die nächste Anfrage verbindet neu: Anmeldung eingespielt (ohne Antwort an den Client), dann die Anfrage
            await run.Client.SendAsync(LineChannel.Request(6, "tools/list"));
            JsonElement list = await run.Client.WaitForAsync(e => LineChannel.IsResponseTo(e, 6));
            Assert.Equal("tools/list", list.GetProperty("result").GetProperty("method").GetString());
            IReadOnlyList<string> second = tray.Received(1);
            Assert.Equal(3, second.Count);
            JsonElement replay = JsonDocument.Parse(second[0]).RootElement;
            Assert.Equal("initialize", replay.GetProperty("method").GetString());
            Assert.Equal("Claude Desktop", replay.GetProperty("params").GetProperty("clientInfo").GetProperty("name").GetString());
            Assert.Equal("2025-03-26", replay.GetProperty("params").GetProperty("protocolVersion").GetString());
            Assert.True(LineChannel.IsMethod(JsonDocument.Parse(second[1]).RootElement, "notifications/initialized"));
            Assert.Equal(LineChannel.Request(6, "tools/list"), second[2]);

            // der Client sah genau eine Antwort auf initialize, und eine Meldung, dass sich die Werkzeuge geändert haben können
            Assert.Single(run.Client.Messages, e => e.TryGetProperty("result", out JsonElement r) && r.TryGetProperty("method", out JsonElement m)
                && m.GetString() == "initialize");
            Assert.Contains(run.Client.Messages, e => LineChannel.IsMethod(e, "notifications/tools/list_changed"));
            Assert.Equal(0, starts);
        }

        [Fact]
        public async Task Bridge_StdinClosed_Exits0()
        {
            using var tray = new FakeMcpPipe(TestPipe());
            using (var run = new BridgeRun(tray.Name, () => true, ShortWait))
            {
                await run.Client.SendAsync(LineChannel.Request(1, "ping"));
                await run.Client.WaitForAsync(e => LineChannel.IsResponseTo(e, 1));
                run.CloseStdin();
                Assert.Equal(0, await run.Exit.WaitAsync(LineChannel.Hang));
                await Until(() => tray.Closed == 1);   // die Pipe ist zu: der Infobereich bricht offene Aufrufe ab
                await run.Client.Reading.WaitAsync(LineChannel.Hang);
            }

            // ohne je verbunden zu sein: kein Start, Exit 0
            int starts = 0;
            using (var run = new BridgeRun(TestPipe(), () => { starts++; return true; }, ShortWait))
            {
                run.CloseStdin();
                Assert.Equal(0, await run.Exit.WaitAsync(LineChannel.Hang));
            }
            Assert.Equal(0, starts);
        }

        [Fact]
        public async Task Bridge_ServerOff_NoTrayStarted_ReturnsOffError()
        {
            // wie im Programm: der Schalter aus mcp.json (hier fehlt sie: Vorgabe aus), gestartet würde nur bei „an“
            int started = 0;
            Func<bool> startTray = () => McpBridge.StartTray(_settings, () => started++);
            using (var run = new BridgeRun(TestPipe(), startTray, ShortWait))
            {
                await run.Client.SendAsync(LineChannel.Initialize(1));
                JsonElement init = await run.Client.WaitForAsync(e => LineChannel.IsResponseTo(e, 1));
                Assert.Equal("2025-03-26", init.GetProperty("result").GetProperty("protocolVersion").GetString());
                Assert.Equal("ai.TRI", init.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());
                await run.Client.SendAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");

                var sw = Stopwatch.StartNew();
                await run.Client.SendAsync(LineChannel.Request(2, "tools/list"));
                JsonElement list = await run.Client.WaitForAsync(e => LineChannel.IsResponseTo(e, 2));
                Assert.Equal(-32001, LineChannel.ErrorCode(list));
                Assert.Equal(McpProtocol.ServerOffMessage, LineChannel.ErrorMessage(list));
                Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(900), "ausgeschaltet antwortet sofort: " + sw.Elapsed);
                await run.Client.SendAsync(LineChannel.Request(3, "tools/call", new JsonObject { ["name"] = "list_folder" }));
                Assert.Equal(-32001, LineChannel.ErrorCode(await run.Client.WaitForAsync(e => LineChannel.IsResponseTo(e, 3))));
                await run.Client.SendAsync(LineChannel.Request(4, "ping"));
                Assert.Equal(JsonValueKind.Object, (await run.Client.WaitForAsync(e => LineChannel.IsResponseTo(e, 4))).GetProperty("result").ValueKind);
                await run.Client.SendAsync("kein JSON");
                Assert.Equal(-32700, LineChannel.ErrorCode(await run.Client.WaitForAsync(e => e.TryGetProperty("error", out JsonElement x)
                    && x.GetProperty("code").GetInt32() == -32700)));
            }
            Assert.Equal(0, started);

            // eingeschaltet: dieselbe Abfrage startet den Infobereich
            new SettingsStore(new SettingsPlace(_settings, true, true, null)).Save(McpSettings.FileName, new McpSettings { Enabled = true });
            Assert.True(McpBridge.StartTray(_settings, () => started++));
            Assert.Equal(1, started);
        }

        static async Task Until(Func<bool> condition)
        {
            var sw = Stopwatch.StartNew();
            while (!condition())
            {
                if (sw.Elapsed > LineChannel.Hang) throw new TimeoutException("Bedingung nicht erreicht");
                await Task.Delay(10);
            }
        }
    }

    /// <summary>
    /// Die gebaute exe aus einer Temp-Kopie mit portable.txt (Einstellungsort daneben, nie der echte), wie <see cref="CommandLineJobTests"/>.
    /// Jeder gestartete Prozess wird beendet – auch der Infobereich, den die Brücke startet (gefunden über den Pfad der Temp-Kopie).
    /// </summary>
    [Collection(CommandLineCollection.Name)]
    [SupportedOSPlatform("windows")]
    public sealed class McpBridgeExeTests : IDisposable
    {
        readonly string _root = Path.Combine(Path.GetTempPath(), "aitri-mcp-exe-" + Guid.NewGuid().ToString("N"));
        readonly List<Process> _started = [];
        readonly HashSet<int> _bridgeIds = [];   // ids der gestarteten Brücken (bleiben gültig, auch wenn die Prozesse freigegeben sind)

        string ExeDir => Path.Combine(_root, "programm");
        string Exe => Path.Combine(ExeDir, "ai.TRI.exe");
        string SettingsDir => Path.Combine(ExeDir, SettingsLocation.PortableFolder);

        public McpBridgeExeTests()
        {
            L.Init(L.Detect());   // die Brücke spricht die Sprache des Systems
            CommandLineJobTests.CopyProgram(AppContext.BaseDirectory, ExeDir);
            File.WriteAllText(Path.Combine(ExeDir, SettingsLocation.PortableMarker), "");
        }

        public void Dispose()
        {
            KillTrays();
            foreach (Process p in _started)
            {
                try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                p.Dispose();
            }
            KillTrays();   // falls eine Brücke eben noch einen startete
            for (int i = 0; i < 50; i++)
            {
                try
                {
                    Directory.Delete(_root, true);
                    return;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
            }
        }

        /// <summary>Die ai.TRI-Prozesse aus der Temp-Kopie außer den selbst gestarteten Brücken (also: Infobereiche).</summary>
        List<Process> Trays()
        {
            var found = new List<Process>();
            foreach (Process p in Process.GetProcessesByName("ai.TRI"))
            {
                string? path = null;
                try { path = p.MainModule?.FileName; }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
                if (path != null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(Exe), StringComparison.OrdinalIgnoreCase)
                    && !_bridgeIds.Contains(p.Id))
                    found.Add(p);
                else p.Dispose();
            }
            return found;
        }

        void KillTrays()
        {
            foreach (Process p in Trays())
            {
                try
                {
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(10000);
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                p.Dispose();
            }
        }

        /// <summary>Startet <c>ai.TRI.exe --mcp</c> mit umgeleitetem stdin/stdout (wie ein KI-Programm).</summary>
        (Process P, LineChannel Client) StartBridge()
        {
            var psi = new ProcessStartInfo(Exe)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = ExeDir,
            };
            psi.ArgumentList.Add("--mcp");
            Process p = Process.Start(psi)!;
            _started.Add(p);
            _bridgeIds.Add(p.Id);
            _ = p.StandardError.ReadToEndAsync();
            return (p, new LineChannel(p.StandardOutput.BaseStream, p.StandardInput.BaseStream));
        }

        [Fact]
        public async Task Bridge_RealExe_InitializeAndServerOffError()
        {
            (Process p, LineChannel client) = StartBridge();
            await client.SendAsync(LineChannel.Initialize(1));
            JsonElement init = await client.WaitForAsync(e => LineChannel.IsResponseTo(e, 1));
            Assert.Equal("ai.TRI", init.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());
            await client.SendAsync(LineChannel.Request(2, "tools/list"));
            JsonElement list = await client.WaitForAsync(e => LineChannel.IsResponseTo(e, 2));
            Assert.Equal(-32001, LineChannel.ErrorCode(list));
            Assert.Equal(L.T("In ai.TRI ist der MCP-Server ausgeschaltet – Einstellungen → KI-Programme."), LineChannel.ErrorMessage(list));

            await Task.Delay(1000);
            Assert.Empty(Trays());   // kein Infobereich entstanden
            Assert.False(File.Exists(Path.Combine(SettingsDir, McpSettings.FileName)));   // die Brücke schreibt keine Einstellungen

            p.StandardInput.Close();
            await p.WaitForExitAsync().WaitAsync(LineChannel.Hang);
            Assert.Equal(0, p.ExitCode);
        }

        [Fact]
        public async Task Bridge_RealExe_ServerOn_StartsTray()
        {
            new SettingsStore(new SettingsPlace(SettingsDir, true, true, null)).Save(McpSettings.FileName, new McpSettings { Enabled = true });
            (Process p, LineChannel client) = StartBridge();
            await client.SendAsync(LineChannel.Initialize(1, "Claude Desktop"));
            JsonElement init = await client.WaitForAsync(e => LineChannel.IsResponseTo(e, 1));
            Assert.Equal("2025-03-26", init.GetProperty("result").GetProperty("protocolVersion").GetString());
            await client.SendAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
            await client.SendAsync(LineChannel.Request(2, "tools/list"));
            JsonElement list = await client.WaitForAsync(e => LineChannel.IsResponseTo(e, 2));
            Assert.Equal(JsonValueKind.Array, list.GetProperty("result").GetProperty("tools").ValueKind);   // die Werkzeuge folgen in Tasks 13–16

            Process tray = Assert.Single(Trays());
            Assert.False(tray.HasExited);

            // stdin zu: die Brücke endet mit 0, und das Ende ihrer Ausgabe kommt, obwohl der Infobereich weiterläuft (er erbte ihre Leitungen nicht)
            p.StandardInput.Close();
            await p.WaitForExitAsync().WaitAsync(LineChannel.Hang);
            Assert.Equal(0, p.ExitCode);
            await client.Reading.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(tray.HasExited);
            tray.Dispose();
        }

        [Fact]
        public async Task Start_McpBranch_NoAvalonia()
        {
            (Process p, LineChannel client) = StartBridge();
            await client.SendAsync(LineChannel.Request(1, "ping"));
            await client.WaitForAsync(e => LineChannel.IsResponseTo(e, 1));

            p.Refresh();
            Assert.Equal(IntPtr.Zero, p.MainWindowHandle);   // kein Fenster
            string[] modules = p.Modules.Cast<ProcessModule>().Select(m => m.ModuleName).ToArray();
            Assert.Contains(modules, m => m.Equals("ai.TRI.dll", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(modules, m => m.StartsWith("Avalonia", StringComparison.OrdinalIgnoreCase));

            p.StandardInput.Close();
            await p.WaitForExitAsync().WaitAsync(LineChannel.Hang);
            Assert.Equal(0, p.ExitCode);
        }
    }

    /// <summary>Der Infobereich öffnet die MCP-Pipe neben dem Kanal, prüft den Schalter selbst und schließt sie beim Beenden.</summary>
    [SupportedOSPlatform("windows")]
    public sealed class TrayMcpTests : IDisposable
    {
        readonly TestEnv _env = new();
        readonly List<TrayHost> _trays = [];

        public void Dispose()
        {
            foreach (TrayHost t in _trays) t.Dispose();
            _env.Dispose();
        }

        static async Task<NamedPipeClientStream?> TryConnect(string name, int ms = 1000)
        {
            var c = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await c.ConnectAsync(ms);
                return c;
            }
            catch (Exception e) when (e is TimeoutException or IOException)
            {
                c.Dispose();
                return null;
            }
        }

        [AvaloniaFact]
        public void Tray_StartsMcpPipe_StopsOnExit()
        {
            Directory.CreateDirectory(_env.SettingsDir);
            var store = new JobStore(new SettingsPlace(_env.SettingsDir, true, true, null));
            var host = new JobHost(store, [new FakeJobRunner()]);
            var mcp = new TrayMcp(_env.SettingsDir);
            var tray = new TrayHost(store, host, _env.SettingsDir, SystemClock.Instance, _ => { }, null, mcp);
            _trays.Add(tray);
            tray.Start(atLogon: false);
            string name = McpProtocol.PipeName(_env.SettingsDir);

            NamedPipeClientStream? pipe = null;
            Pump.Until(() => (pipe = Task.Run(() => TryConnect(name, 200)).GetAwaiter().GetResult()) != null);
            using var client = new LineChannel(pipe!, pipe!, pipe!);
            Assert.False(mcp.ToolsBuilt);   // nichts gebaut vor dem ersten Aufruf

            JsonElement Ask(string line, object id)
            {
                Task.Run(() => client.SendAsync(line)).GetAwaiter().GetResult();
                JsonElement? got = null;
                Pump.Until(() => (got = client.Messages.Where(e => LineChannel.IsResponseTo(e, id)).Cast<JsonElement?>().FirstOrDefault()) != null);
                return got!.Value;
            }

            Assert.Equal("ai.TRI", Ask(LineChannel.Initialize(1), 1).GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());
            // ohne mcp.json: der Infobereich antwortet selbst „ausgeschaltet“
            Assert.Equal(-32001, LineChannel.ErrorCode(Ask(LineChannel.Request(2, "tools/list"), 2)));
            int reads = mcp.SettingsReads;
            Ask(LineChannel.Request(3, "ping"), 3);
            Assert.Equal(reads, mcp.SettingsReads);   // unverändert: nicht neu gelesen

            // eingeschaltet (gespeichert wie vom Einstellungsfenster): gilt ab der nächsten Anfrage
            _env.Store.Save(McpSettings.FileName, new McpSettings { Enabled = true });
            JsonElement list = Ask(LineChannel.Request(4, "tools/list"), 4);
            Assert.Equal(JsonValueKind.Array, list.GetProperty("result").GetProperty("tools").ValueKind);
            Assert.True(mcp.ToolsBuilt);
            Assert.True(mcp.SettingsReads > reads);

            // Beenden: die Pipe ist zu, die Verbindung endet
            bool exited = false;
            tray.Exited += () => exited = true;
            tray.Exit();
            Pump.Until(() => exited && client.Ended);
            Assert.Null(Task.Run(() => TryConnect(name, 300)).GetAwaiter().GetResult());
        }

        /// <summary>
        /// Pläne im Infobereich: Anlegen des Gastgebers fasst sie nicht an; beim ersten Zugriff (Start) laufen die wartenden eines früheren Laufs ab,
        /// beim Beenden die eigenen (im Hintergrund). Die eigene Warteschlange beantwortet Rückfragen ohne Nutzer.
        /// </summary>
        [Fact]
        public async Task TrayMcp_Plans_WaitingExpireAtStartAndExit()
        {
            Directory.CreateDirectory(_env.SettingsDir);
            static List<PlanAction> Actions() => [new PlanAction { Kind = FilePlanKind.Name, Data = new JsonObject { ["op"] = "mkdir", ["path"] = "Archiv/Neu" } }];
            var earlier = new PlanStore(_env.SettingsDir, SystemClock.Instance);
            Plan old = earlier.Add("Claude Desktop", Actions());

            var mcp = new TrayMcp(_env.SettingsDir);
            Assert.Equal(PlanState.Waiting, earlier.Get(old.Id)!.State);   // Anlegen kostet nichts
            Plan fresh = await Task.Run(() =>
            {
                Assert.Equal(PlanState.Expired, mcp.Plans.Get(old.Id)!.State);   // erster Zugriff = Start
                return mcp.Plans.Add("Claude Desktop", Actions());
            }, TestContext.Current.CancellationToken);
            Assert.IsType<AutoSkipPrompt>(typeof(JobQueue).GetField("_prompt", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(mcp.PlanQueue));

            mcp.Dispose();   // Beenden
            var sw = Stopwatch.StartNew();
            while (earlier.Get(fresh.Id)!.State == PlanState.Waiting && sw.Elapsed < LineChannel.Hang)
                await Task.Delay(20, TestContext.Current.CancellationToken);
            Assert.Equal(PlanState.Expired, earlier.Get(fresh.Id)!.State);
        }
    }
}
