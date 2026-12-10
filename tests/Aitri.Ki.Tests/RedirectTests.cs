using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using static Aitri.Ki.Tests.KiTestData;

namespace Aitri.Ki.Tests
{
    /// <summary>
    /// Umleitungen (3xx) befolgen die Anbieter nie: .NET entfernt beim Befolgen nur <c>Authorization</c>, nicht <c>x-api-key</c>, und 307/308
    /// schicken den Inhalt mit – Schlüssel und Daten gingen an eine andere Adresse. Stattdessen eine klare Meldung, keine zweite Anfrage.
    /// </summary>
    public class RedirectTests
    {
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        static KiProviderConfig OpenAi(string baseUrl)
            => new() { Id = "dienst", Name = "Dienst", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = baseUrl, DefaultModel = "modell" };

        static MemorySecretStore Keys(string id, string key)
        {
            var s = new MemorySecretStore();
            s.Set(KiService.KeyName(id), key);
            return s;
        }

        static string Expected(string name, int code)
            => $"{name} leitet die Anfrage an eine andere Adresse um (Status {code}) – dem folgt ai.TRI nicht. Bitte die Adresse in den KI-Einstellungen prüfen.";

        [Fact]
        public void SharedHandler_NeverFollowsRedirects() => Assert.False(KiProviderSupport.CreateHandler().AllowAutoRedirect);

        [Theory]
        [InlineData(HttpStatusCode.MovedPermanently)]
        [InlineData(HttpStatusCode.TemporaryRedirect)]
        [InlineData(HttpStatusCode.PermanentRedirect)]
        public async Task OpenAiCompatible_Redirect_Message_OneRequest(HttpStatusCode code)
        {
            var h = new RecordingHandler().Reply(code, "");
            IKiProvider p = KiProviderFactory.Create(OpenAi("https://dienst.example/v1"), Keys("dienst", "sk-geheim-1"), h);

            var e = await Assert.ThrowsAsync<HttpRequestException>(() => p.SendAsync(Request(new KiText("x")), "modell", "low", Ct));

            Assert.Equal(Expected("Dienst", (int)code), e.Message);
            Assert.Single(h.Requests);
        }

        [Fact]
        public async Task Anthropic_Redirect_Message_OneRequest()
        {
            var h = new RecordingHandler().Reply(HttpStatusCode.TemporaryRedirect, "").Reply(HttpStatusCode.TemporaryRedirect, "");
            IKiProvider p = KiProviderFactory.Create(AnthropicProviderTests.Config(), AnthropicProviderTests.Secrets(), h);

            var e = await Assert.ThrowsAsync<HttpRequestException>(() => p.SendAsync(Request(new KiText("x")), "claude-opus-5-5", "low", Ct));

            Assert.Equal(Expected("Claude (Anthropic)", 307), e.Message);
            Assert.Single(h.Requests);
        }

        /// <summary>Über den echten Verbindungs-Pool (ohne Ersatz-Handler) gegen einen umleitenden Dienst auf diesem Rechner: genau eine Anfrage.</summary>
        [Fact]
        public async Task RealHandler_BothProviders_RedirectNotFollowed()
        {
            using var server = new RedirectingServer();

            IKiProvider openAi = KiProviderFactory.Create(OpenAi(server.Url + "/v1"), Keys("dienst", "sk-geheim-2"));
            var e = await Assert.ThrowsAsync<HttpRequestException>(() => openAi.SendAsync(Request(new KiText("x")), "modell", "low", Ct));
            Assert.Equal(Expected("Dienst", 307), e.Message);
            Assert.Equal(1, server.Requests);

            IKiProvider claude = KiProviderFactory.Create(AnthropicProviderTests.Config(server.Url), AnthropicProviderTests.Secrets());
            e = await Assert.ThrowsAsync<HttpRequestException>(() => claude.SendAsync(Request(new KiText("x")), "claude-opus-5-5", "low", Ct));
            Assert.Equal(Expected("Claude (Anthropic)", 307), e.Message);
            Assert.Equal(2, server.Requests);
            Assert.DoesNotContain("/umgeleitet", string.Join(" ", server.Paths));
        }

        /// <summary>
        /// Ein Dienst auf 127.0.0.1 (nie ins Netz), der jede Anfrage mit 307 auf eine andere Adresse desselben Dienstes umleitet und die
        /// Anfragen zählt; jede Verbindung beantwortet genau eine Anfrage.
        /// </summary>
        sealed class RedirectingServer : IDisposable
        {
            readonly TcpListener _listener = new(IPAddress.Loopback, 0);
            readonly CancellationTokenSource _stop = new();
            readonly List<string> _paths = new();

            public RedirectingServer()
            {
                _listener.Start();
                _ = AcceptAsync();
            }

            public string Url => "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port;

            public int Requests { get { lock (_paths) return _paths.Count; } }

            public IReadOnlyList<string> Paths { get { lock (_paths) return _paths.ToArray(); } }

            async Task AcceptAsync()
            {
                while (!_stop.IsCancellationRequested)
                {
                    TcpClient client;
                    try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
                    catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { return; }
                    _ = ServeAsync(client);
                }
            }

            async Task ServeAsync(TcpClient client)
            {
                using (client)
                {
                    try
                    {
                        NetworkStream s = client.GetStream();
                        string head = await ReadHeadAsync(s);
                        string path = head.Split(' ', 3)[1];
                        int length = 0;
                        foreach (string line in head.Split("\r\n"))
                            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = int.Parse(line[15..].Trim());
                        byte[] body = new byte[length];
                        await s.ReadExactlyAsync(body, _stop.Token);
                        lock (_paths) _paths.Add(path);
                        byte[] reply = Encoding.ASCII.GetBytes("HTTP/1.1 307 Temporary Redirect\r\nLocation: " + Url + "/umgeleitet\r\n"
                            + "Content-Length: 0\r\nConnection: close\r\n\r\n");
                        await s.WriteAsync(reply, _stop.Token);
                    }
                    catch (Exception e) when (e is IOException or OperationCanceledException or SocketException or EndOfStreamException) { }
                }
            }

            async Task<string> ReadHeadAsync(NetworkStream s)
            {
                var head = new StringBuilder();
                byte[] one = new byte[1];
                while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                {
                    if (await s.ReadAsync(one, _stop.Token) == 0) throw new EndOfStreamException();
                    head.Append((char)one[0]);
                }
                return head.ToString();
            }

            public void Dispose()
            {
                _stop.Cancel();
                _listener.Stop();
            }
        }
    }
}
