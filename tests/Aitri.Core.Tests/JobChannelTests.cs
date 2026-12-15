using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Testing;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Kanal zwischen Prozessen (Named Pipe, nur für den eigenen Benutzer): je Verbindung eine JSON-Zeile – „run“ (mit oder ohne Warten auf das
    /// Ergebnis) und „ping“. Ohne Infobereich-Prozess antwortet der Client nach höchstens 1 s mit null; Unsinn und zu lange Zeilen bekommen
    /// einen Fehler, der Server läuft weiter.
    /// </summary>
    public class JobChannelTests : IDisposable
    {
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        readonly TempTree _t = new("aitri-channel-");

        public void Dispose() => _t.Dispose();

        /// <summary>Ein eigener Pipe-Name je Test (kein echter Einstellungsort).</summary>
        static string TestPipe() => "ai.TRI-test-" + Guid.NewGuid().ToString("N");

        (JobHost Host, FakeJobRunner Runner) Host(params string[] jobs)
        {
            var store = new JobStore(new SettingsPlace(_t.Dir("Einstellungen"), false, true, null));
            foreach (string n in jobs)
                store.Save(new InboxJob { Name = n, InputDir = _t.Dir(n + "/Eingang"), ArchiveRoot = _t.Dir(n + "/Archiv") }, null);
            var runner = new FakeJobRunner();
            return (new JobHost(store, [runner]), runner);
        }

        /// <summary>„quit“ (vor einem Update): mit Empfänger zugesagt und danach ausgeführt; ohne abgelehnt; ohne Infobereich gilt es als erledigt.</summary>
        [Fact]
        public async Task Channel_Quit()
        {
            (JobHost host, _) = Host();
            string pipe = TestPipe();
            using (var server = new JobChannelServer(pipe, host))
            {
                server.Start();
                Assert.False(await JobChannelClient.TryQuitAsync(pipe, Ct));   // ohne Empfänger: abgelehnt
                var quit = new TaskCompletionSource();
                server.QuitRequested = () => quit.TrySetResult();
                Assert.True(await JobChannelClient.TryQuitAsync(pipe, Ct));
                await quit.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            }
            Assert.True(await JobChannelClient.TryQuitAsync(TestPipe(), Ct));   // niemand da
        }

        [Fact]
        public async Task Channel_RunWait_ReturnsResult()
        {
            (JobHost host, FakeJobRunner runner) = Host("Belege");
            string log = Path.Combine(_t.Root, "Protokolle mit Ä", "20261210-120000.csv");
            runner.Result = (j, r) => new RunResult(RunOutcome.KiSkipped, 3, 2, 1, 4, 5, 1234567890123, 42, 0.125m,
                "Zustimmung fehlt – „Belege“ warten.\nZweite Zeile mit \"Anführung\"", log);
            string pipe = TestPipe();
            using var server = new JobChannelServer(pipe, host);
            server.Start();

            Assert.True(await JobChannelClient.TryPingAsync(pipe, Ct));
            RunResult? r = await JobChannelClient.TryRunAsync(pipe, "Belege", RunReason.CommandLine, wait: true, Ct);

            Assert.NotNull(r);
            Assert.Equal(new RunResult(RunOutcome.KiSkipped, 3, 2, 1, 4, 5, 1234567890123, 42, 0.125m,
                "Zustimmung fehlt – „Belege“ warten.\nZweite Zeile mit \"Anführung\"", log), r);
            Assert.Equal(("Belege", RunReason.CommandLine), runner.Calls.Single());

            // ohne Preis (null) und ohne Protokoll
            runner.Result = (j, _) => new RunResult(RunOutcome.Busy, 0, 0, 0, 0, 0, 0, 0, null, "läuft schon", null);
            r = await JobChannelClient.TryRunAsync(pipe, "Belege", RunReason.Manual, wait: true, Ct);
            Assert.Equal(new RunResult(RunOutcome.Busy, 0, 0, 0, 0, 0, 0, 0, null, "läuft schon", null), r);

            // ohne Warten: angenommen, der Lauf geschieht im Server
            runner.Result = null;
            runner.Hold = true;
            RunResult? handed = await JobChannelClient.TryRunAsync(pipe, "Belege", RunReason.Schedule, wait: false, Ct);
            Assert.NotNull(handed);
            Assert.Null(handed!.LogPath);
            await runner.WaitForCallsAsync(3);
            Assert.True(host.IsBusy("Belege"));
            Assert.Equal(("Belege", RunReason.Schedule), runner.Calls[2]);
            runner.Release();
            await FakeJobRunner.Until(() => !host.IsBusy("Belege"));
        }

        [Fact]
        public async Task Channel_NoServer_NullWithin1s()
        {
            string pipe = TestPipe();
            var sw = Stopwatch.StartNew();
            RunResult? r = await JobChannelClient.TryRunAsync(pipe, "Belege", RunReason.CommandLine, wait: true, Ct);
            TimeSpan run = sw.Elapsed;
            Assert.Null(r);
            Assert.True(run < TimeSpan.FromMilliseconds(1500), "TryRunAsync brauchte " + run.TotalMilliseconds + " ms");

            sw.Restart();
            Assert.False(await JobChannelClient.TryPingAsync(pipe, Ct));
            Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(1500), "TryPingAsync brauchte " + sw.Elapsed.TotalMilliseconds + " ms");
        }

        [Fact]
        public async Task Channel_GarbageOrHugeLine_ErrorNoCrash()
        {
            (JobHost host, FakeJobRunner runner) = Host("Belege");
            string pipe = TestPipe();
            using var server = new JobChannelServer(pipe, host);
            server.Start();

            string[] bad =
            [
                "das ist kein JSON",
                "[1,2,3]",
                "{\"cmd\":\"format\"}",
                "{\"cmd\":\"run\"}",
                "{\"cmd\":\"run\",\"job\":5,\"reason\":\"Manual\",\"wait\":true}",
                "{\"cmd\":\"run\",\"job\":\"Belege\",\"reason\":\"Irgendwann\",\"wait\":true}",
                "{\"cmd\":\"run\",\"job\":\"Belege\",\"reason\":\"Manual\",\"wait\":\"ja\"}",
                "{\"cmd\":\"run\",\"job\":\"\",\"reason\":\"Manual\",\"wait\":true}",
                "",
            ];
            foreach (string line in bad)
            {
                (string? answer, bool closed) = await ExchangeAsync(pipe, Encoding.UTF8.GetBytes(line + "\n"));
                Assert.True(answer != null && answer.Contains("\"ok\":false") && answer.Contains("\"error\""), line + " → " + answer);
                Assert.True(closed, line);
            }

            // kein gültiges UTF-8
            (string? bytesAnswer, _) = await ExchangeAsync(pipe, [0x7B, 0xFF, 0xFE, 0x7D, 0x0A]);
            Assert.Contains("\"ok\":false", bytesAnswer);

            // eine Zeile über 64 KB (ohne Zeilenende): Fehler, Verbindung zu
            byte[] huge = Enumerable.Repeat((byte)'a', 70 * 1024).ToArray();
            (string? hugeAnswer, bool hugeClosed) = await ExchangeAsync(pipe, huge);
            Assert.Contains("\"ok\":false", hugeAnswer);
            Assert.True(hugeClosed);

            // verbinden und nichts schicken, sofort wieder schließen
            using (var c = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
                await c.ConnectAsync(1000, Ct);

            // der Server lebt und arbeitet: nichts davon hat einen Lauf gestartet
            Assert.True(await JobChannelClient.TryPingAsync(pipe, Ct));
            Assert.Empty(runner.Calls);
            RunResult? ok = await JobChannelClient.TryRunAsync(pipe, "Belege", RunReason.Manual, wait: true, Ct);
            Assert.Equal(RunOutcome.Done, ok!.Outcome);

            // ein Job, den es nicht gibt: ein Ergebnis (ungültig), kein Fehler des Kanals
            RunResult? missing = await JobChannelClient.TryRunAsync(pipe, "Gibt es nicht", RunReason.Manual, wait: true, Ct);
            Assert.Equal(RunOutcome.InvalidJob, missing!.Outcome);
        }

        /// <summary>
        /// Ein Infobereich-Prozess nimmt an, antwortet aber nicht: „ping“ und „run“ ohne Warten geben nach kurzer Zeit auf (kein Infobereich
        /// bzw. gescheitert), statt den Aufrufer festzuhalten; „run“ mit Warten wartet weiter, bis die Verbindung abbricht.
        /// </summary>
        [Fact]
        public async Task Channel_ServerAcceptsButHangs_PingAndNoWaitGiveUp()
        {
            string pipe = TestPipe();
            using var stop = new CancellationTokenSource();
            // stummer Server: drei Instanzen stehen von Anfang an bereit (eine je Verbindung des Tests), nehmen an, lesen nichts, schreiben
            // nichts. Es gibt keinen Moment ohne freie Instanz: unter Last kann der Verbindungsaufbau (1 s) nicht an einer erst nachträglich
            // angelegten Instanz scheitern.
            var instances = new System.Collections.Generic.List<NamedPipeServerStream>();
            var connected = new System.Collections.Generic.List<Task>();
            for (int i = 0; i < 3; i++)
            {
                var s = new NamedPipeServerStream(pipe, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                instances.Add(s);
                connected.Add(s.WaitForConnectionAsync(stop.Token));
            }
            // Ping und Lauf ohne Warten müssen unter dem Doppelten der Produktgrenze (ResponseTimeout) aufgeben; hang fängt nur ein echtes Hängen ab (großzügig, damit ein belasteter
            // Rechner nichts umwirft).
            TimeSpan wait = TimeSpan.FromMilliseconds(300), hang = TimeSpan.FromSeconds(60);
            try
            {
                var sw = Stopwatch.StartNew();
                Assert.False(await JobChannelClient.TryPingAsync(pipe, wait, Ct).WaitAsync(hang, Ct));
                Assert.True(sw.Elapsed < 2 * JobChannelClient.ResponseTimeout, "ping: " + sw.Elapsed.TotalMilliseconds + " ms");

                sw.Restart();
                RunResult? r = await JobChannelClient.TryRunAsync(pipe, "Belege", RunReason.Manual, wait: false, wait, Ct).WaitAsync(hang, Ct);
                Assert.True(sw.Elapsed < 2 * JobChannelClient.ResponseTimeout, "run: " + sw.Elapsed.TotalMilliseconds + " ms");
                Assert.Equal(RunOutcome.Failed, r!.Outcome);

                // mit Warten: keine Zeitgrenze (ein Lauf darf lange dauern)
                Task<RunResult?> waiting = JobChannelClient.TryRunAsync(pipe, "Belege", RunReason.Manual, wait: true, wait, Ct);
                await connected[2].WaitAsync(hang, Ct);   // die dritte Verbindung steht
                await Task.Delay(1000, Ct);   // viel länger als die Zeitgrenze oben
                Assert.False(waiting.IsCompleted);
                foreach (NamedPipeServerStream s in instances) s.Dispose();   // der Infobereich endet
                Assert.Equal(RunOutcome.Failed, (await waiting.WaitAsync(hang, Ct))!.Outcome);
            }
            finally
            {
                stop.Cancel();
                foreach (NamedPipeServerStream s in instances) s.Dispose();
                foreach (Task t in connected)
                {
                    try { await t; }
                    catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException) { }
                }
            }
            Assert.Equal(TimeSpan.FromSeconds(5), JobChannelClient.ResponseTimeout);   // im Programm: wenige Sekunden
        }

        /// <summary>
        /// Zwischen zwei Verbindungen gibt es keinen Moment ohne eigene Instanz der Pipe: sonst könnte ein anderer (Benutzer) den Namen anlegen,
        /// und der Infobereich bekäme ihn nie wieder. Geprüft nach jeder Verbindung, wenn ihre Bearbeitung schon zu Ende ist – auch nach einer, die
        /// schon beim Aufbau wieder weg war.
        /// </summary>
        [Fact]
        public async Task Channel_FastConnection_NameNeverFree()
        {
            (JobHost host, _) = Host("Belege");
            string pipe = TestPipe();
            using var server = new JobChannelServer(pipe, host);
            var stolen = new System.Collections.Concurrent.ConcurrentQueue<bool>();
            server.AfterHandOff = async handled =>
            {
                await handled;   // die Verbindung ist bearbeitet und geschlossen
                try
                {
                    using var thief = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance);
                    stolen.Enqueue(true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    stolen.Enqueue(false);
                }
            };
            server.Start();
            for (int i = 0; i < 5; i++)
            {
                Assert.True(await JobChannelClient.TryPingAsync(pipe, Ct));
                using (var c = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
                    await c.ConnectAsync(1000, Ct);   // verbinden und gleich wieder weg
            }
            await FakeJobRunner.Until(() => stolen.Count >= 10);
            Assert.DoesNotContain(true, stolen);
            Assert.True(await JobChannelClient.TryPingAsync(pipe, Ct));
        }

        [Fact]
        public async Task Channel_OtherSettingsDir_OtherPipe()
        {
            string a = _t.Dir("A/Einstellungen"), b = _t.Dir("B/Einstellungen");
            string pa = JobChannelClient.PipeName(a), pb = JobChannelClient.PipeName(b);
            Assert.Matches("^ai\\.TRI-[0-9a-f]{16}$", pa);
            Assert.Matches("^ai\\.TRI-[0-9a-f]{16}$", pb);
            Assert.NotEqual(pa, pb);
            // derselbe Ort, anders geschrieben: derselbe Name
            Assert.Equal(pa, JobChannelClient.PipeName(a + Path.DirectorySeparatorChar));
            Assert.Equal(pa, JobChannelClient.PipeName(Path.Combine(_t.Root, "A", ".", "Einstellungen")));
            if (OperatingSystem.IsWindows()) Assert.Equal(pa, JobChannelClient.PipeName(a.ToUpperInvariant()));

            (JobHost host, _) = Host("Belege");
            using var server = new JobChannelServer(pa, host);
            server.Start();
            Assert.True(await JobChannelClient.TryPingAsync(pa, Ct));
            Assert.False(await JobChannelClient.TryPingAsync(pb, Ct));

            // ein zweiter Server für denselben Ort wird abgelehnt (sonst teilten sich zwei Prozesse die Aufträge)
            using var second = new JobChannelServer(pa, host);
            Assert.ThrowsAny<IOException>(() => second.Start());
            Assert.True(await JobChannelClient.TryPingAsync(pa, Ct));
        }

        /// <summary>Schickt die Bytes (ohne auf das Ende zu warten) und liest eine Antwortzeile; closed: danach kam nichts mehr (Verbindung zu).</summary>
        static async Task<(string? Answer, bool Closed)> ExchangeAsync(string pipe, byte[] data)
        {
            using var c = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await c.ConnectAsync(1000, Ct);
            Task send = Task.Run(async () =>
            {
                try
                {
                    await c.WriteAsync(data, Ct);
                    await c.FlushAsync(Ct);
                }
                catch (IOException) { }   // der Server hat schon geschlossen
                catch (ObjectDisposedException) { }
            });
            using var reader = new StreamReader(c, new UTF8Encoding(false), false, 1024, leaveOpen: true);
            string? answer = await reader.ReadLineAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct);
            string? rest = await reader.ReadLineAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct);
            await send.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            return (answer, rest == null);
        }
    }
}
