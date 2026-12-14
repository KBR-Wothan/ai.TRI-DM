using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Mcp.Tests
{
    /// <summary>
    /// Die eigene Named Pipe des MCP-Servers (Festlegung 2 des Bauplans): je Verbindung eine Sitzung, mehrere zugleich, Ende der Verbindung bricht
    /// die Aufrufe ab, nur der angemeldete Benutzer. Pipes mit eigenem Testnamen (nie die eines echten Einstellungsorts).
    /// </summary>
    public sealed class McpPipeTests
    {
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        static string TestPipe() => "ai.TRI-test-" + Guid.NewGuid().ToString("N") + "-mcp";

        [Fact]
        public void PipeName_IsJobChannelPlusMcp()
        {
            string dir = Path.Combine(Path.GetTempPath(), "aitri-mcp-name");
            Assert.Equal(JobChannelClient.PipeName(dir) + "-mcp", McpProtocol.PipeName(dir));
        }

        [Fact]
        public async Task Pipe_TwoConnections_IndependentSessions()
        {
            var echo = new TestTool("whoami") { Run = (_, call) => Task.FromResult(TestTool.Ok(new JsonObject { ["client"] = call.Client })) };
            using var host = new TestHost(echo);
            string pipe = TestPipe();
            using var server = new McpPipeServer(pipe, send => new McpSession(host, send));
            server.Start();

            using McpTestClient a = await McpTestClient.ConnectAsync(pipe, Ct);
            using McpTestClient b = await McpTestClient.ConnectAsync(pipe, Ct);
            // gleiche ids auf beiden Verbindungen: jede bekommt ihre eigene Antwort
            await a.SendLineAsync(McpTestClient.Request(1, "initialize", new JsonObject { ["protocolVersion"] = "2025-03-26", ["clientInfo"] = new JsonObject { ["name"] = "Programm A" } }));
            await b.SendLineAsync(McpTestClient.Request(1, "initialize", new JsonObject { ["protocolVersion"] = "2025-06-18", ["clientInfo"] = new JsonObject { ["name"] = "Programm B" } }));
            JsonElement ia = await a.WaitForAsync(e => McpTestClient.IsResponseTo(e, 1), Ct);
            JsonElement ib = await b.WaitForAsync(e => McpTestClient.IsResponseTo(e, 1), Ct);
            Assert.Equal("2025-03-26", ia.GetProperty("result").GetProperty("protocolVersion").GetString());
            Assert.Equal("2025-06-18", ib.GetProperty("result").GetProperty("protocolVersion").GetString());

            Task<JsonElement> ra = a.ToolAsync("whoami", ct: Ct), rb = b.ToolAsync("whoami", ct: Ct);
            // bis 2025-06-18 nur als Text, danach zusätzlich strukturiert
            Assert.Equal("Programm A", JsonDocument.Parse(McpTestClient.ToolText(await ra)).RootElement.GetProperty("client").GetString());
            Assert.False((await ra).GetProperty("result").TryGetProperty("structuredContent", out _));
            Assert.Equal("Programm B", McpTestClient.Structured(await rb).GetProperty("client").GetString());
            Assert.Single(a.Received, e => McpTestClient.IsResponseTo(e, 1));
            Assert.Single(b.Received, e => McpTestClient.IsResponseTo(e, 1));
            Assert.Equal(["Programm A", "Programm B"], host.Log().Select(e => e.Client).Order());

            // Unsinn über die Pipe: zu lange Zeile und kein UTF-8 → Fehler, die Verbindung bleibt
            await a.SendLineAsync(new string('x', McpProtocol.MaxLine + 10));
            await a.WaitForAsync(e => e.TryGetProperty("error", out JsonElement err) && err.GetProperty("code").GetInt32() == -32600, Ct);
            Assert.Equal(JsonValueKind.Object, (await a.CallAsync("ping", ct: Ct)).GetProperty("result").ValueKind);
        }

        [Fact]
        public async Task Pipe_BadUtf8_ErrorConnectionContinues()
        {
            using var host = new TestHost();
            string pipe = TestPipe();
            using var server = new McpPipeServer(pipe, send => new McpSession(host, send));
            server.Start();
            using var raw = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await raw.ConnectAsync(10000, Ct);
            // wie ein echter Client: schreiben, während gelesen wird (nie beide Seiten zugleich nur schreibend)
            var reader = new McpLineReader(raw, 1 << 20);
            Task writing = Task.Run(async () =>
            {
                await raw.WriteAsync(new byte[] { 0x7B, 0xFF, 0xFE, 0x7D, 0x0A }, Ct);
                await raw.WriteAsync(Encoding.UTF8.GetBytes(McpTestClient.Request(2, "ping") + "\r\n"), Ct);
                await raw.FlushAsync(Ct);
            }, Ct);
            McpLineRead first = await reader.ReadAsync(Ct).WaitAsync(McpTestClient.Hang, Ct);
            McpLineRead second = await reader.ReadAsync(Ct).WaitAsync(McpTestClient.Hang, Ct);
            await writing.WaitAsync(McpTestClient.Hang, Ct);
            Assert.Equal(-32700, JsonDocument.Parse(first.Text!).RootElement.GetProperty("error").GetProperty("code").GetInt32());
            Assert.Equal(2, JsonDocument.Parse(second.Text!).RootElement.GetProperty("id").GetInt32());
        }

        [Fact]
        public async Task Pipe_ClientGone_CallsCancelled()
        {
            var started = new TaskCompletionSource();
            var cancelled = new TaskCompletionSource();
            var tool = new TestTool("slow")
            {
                Run = async (_, call) =>
                {
                    started.TrySetResult();
                    try { await Task.Delay(Timeout.Infinite, call.Ct); }
                    catch (OperationCanceledException) { cancelled.TrySetResult(); throw; }
                    return TestTool.Ok(new JsonObject());
                },
            };
            using var host = new TestHost(tool);
            string pipe = TestPipe();
            using var server = new McpPipeServer(pipe, send => new McpSession(host, send));
            server.Start();

            McpTestClient c = await McpTestClient.ConnectAsync(pipe, Ct);
            await c.InitializeAsync(ct: Ct);
            await c.SendLineAsync(McpTestClient.Request(1, "tools/call", new JsonObject { ["name"] = "slow" }));
            await started.Task.WaitAsync(McpTestClient.Hang, Ct);
            c.Dispose();   // das KI-Programm ist weg
            await cancelled.Task.WaitAsync(McpTestClient.Hang, Ct);
            await Until.True(() => host.Log().Count == 1, "Aufruf im Verlauf");
            Assert.Equal(McpLogEntry.Failed, host.Log().Single().Result);

            // der Server nimmt weiter an
            using McpTestClient d = await McpTestClient.ConnectAsync(pipe, Ct);
            Assert.Equal(JsonValueKind.Object, (await d.CallAsync("ping", ct: Ct)).GetProperty("result").ValueKind);
        }

        /// <summary>
        /// Pipe-Sicherheit: jede Instanz mit <see cref="PipeOptions.CurrentUserOnly"/> (die erste zusätzlich mit FirstPipeInstance); die
        /// Zugriffsregeln der angelegten Instanzen erlauben nur dem angemeldeten Benutzer etwas. Ein zweiter Server für denselben Namen
        /// scheitert (niemand anderes kann ihn übernehmen, solange der erste läuft).
        /// </summary>
        [Fact]
        [SupportedOSPlatform("windows")]
        public async Task Pipe_OtherUser_CannotConnect()
        {
            Assert.True(McpPipeServer.Options(true).HasFlag(PipeOptions.CurrentUserOnly));
            Assert.True(McpPipeServer.Options(true).HasFlag(PipeOptions.FirstPipeInstance));
            Assert.True(McpPipeServer.Options(false).HasFlag(PipeOptions.CurrentUserOnly));
            Assert.False(McpPipeServer.Options(false).HasFlag(PipeOptions.FirstPipeInstance));

            using var host = new TestHost();
            string pipe = TestPipe();
            var created = new List<NamedPipeServerStream>();
            using var server = new McpPipeServer(pipe, send => new McpSession(host, send));
            server.Created = s => { lock (created) created.Add(s); };
            server.Start();
            using McpTestClient c = await McpTestClient.ConnectAsync(pipe, Ct);   // danach gibt es mindestens zwei Instanzen
            await c.CallAsync("ping", ct: Ct);

            SecurityIdentifier me = WindowsIdentity.GetCurrent().User!;
            NamedPipeServerStream[] instances;
            lock (created) instances = created.ToArray();
            Assert.True(instances.Length >= 2);
            foreach (NamedPipeServerStream s in instances)
            {
                PipeSecurity acl;
                try { acl = s.GetAccessControl(); }
                catch (ObjectDisposedException) { continue; }
                AuthorizationRuleCollection rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier));
                Assert.NotEmpty(rules);
                foreach (PipeAccessRule r in rules.Cast<PipeAccessRule>())
                    Assert.True(r.AccessControlType == AccessControlType.Deny || me.Equals(r.IdentityReference), "Zugriff für " + r.IdentityReference);
            }

            using var second = new McpPipeServer(pipe, send => new McpSession(host, send));
            Assert.Throws<IOException>(second.Start);
        }
    }
}
