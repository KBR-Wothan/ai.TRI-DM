using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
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

        /// <summary>Der Auslöser „beim Anstecken“ (Stand 8) geht über den Kanal hin und das Ergebnis zurück – mit und ohne Optionen.</summary>
        [Fact]
        public async Task Channel_DriveArrived_ReasonPassedThrough()
        {
            (JobHost host, FakeJobRunner runner) = Host("Belege");
            string pipe = TestPipe();
            using var server = new JobChannelServer(pipe, host);
            server.Start();

            RunResult? r = await JobChannelClient.TryRunAsync(pipe, "Belege", RunReason.DriveArrived, wait: true, Ct);
            Assert.NotNull(r);
            Assert.Equal(("Belege", RunReason.DriveArrived), runner.Calls.Single());

            // „runWith“ mit einem einzelnen Ziel (so löst das Anstecken aus)
            var store = new JobStore(new SettingsPlace(_t.Dir("Einstellungen2"), false, true, null));
            store.Save(new InboxJob { Name = "Belege", InputDir = _t.Dir("Belege2/Eingang"), ArchiveRoot = _t.Dir("Belege2/Archiv") }, null);
            var optionsRunner = new FakeOptionsJobRunner();
            var host2 = new JobHost(store, [optionsRunner]);
            string pipe2 = TestPipe();
            using var server2 = new JobChannelServer(pipe2, host2);
            server2.Start();
            var one = new JobRunOptions(TargetId: "a1b2c3d4");
            r = await JobChannelClient.TryRunAsync(pipe2, "Belege", RunReason.DriveArrived, one, wait: true, Ct);
            Assert.NotNull(r);
            Assert.Equal(("Belege", RunReason.DriveArrived, one with { NoClaim = true }), optionsRunner.Calls.Single());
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
                "{\"cmd\":\"runWith\",\"job\":\"Belege\",\"reason\":\"Manual\",\"wait\":true}",
                "{\"cmd\":\"runWith\",\"job\":\"Belege\",\"reason\":\"Manual\",\"wait\":true,\"options\":5}",
                "{\"cmd\":\"runWith\",\"job\":\"Belege\",\"reason\":\"Manual\",\"wait\":true,\"options\":{\"dryRun\":\"ja\",\"full\":false,\"target\":null}}",
                "{\"cmd\":\"runWith\",\"job\":\"Belege\",\"reason\":\"Manual\",\"wait\":true,\"options\":{\"dryRun\":true,\"full\":false,\"target\":5}}",
                "{\"cmd\":\"runWith\",\"job\":\"Belege\",\"reason\":\"Manual\",\"wait\":true,\"options\":{\"dryRun\":true,\"full\":true,\"target\":\"ab\\u0001c\"}}",
                "{\"cmd\":\"runWith\",\"job\":\"\",\"reason\":\"Manual\",\"wait\":true,\"options\":{\"dryRun\":true,\"full\":false,\"target\":null}}",
                "{\"cmd\":\"cancel\"}",
                "{\"cmd\":\"cancel\",\"job\":7}",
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

        /// <summary>
        /// Die Ergebnisse verschlüsselter Ziele (Stand 8) gehen über den Kanal und kommen unverändert zurück: Kennwort fehlt und Sicherung am Ziel
        /// fehlt oder ist eine andere – nicht als „unbekannt“ verworfen.
        /// </summary>
        [Fact]
        public void Channel_NewOutcomes_RoundTrip()
        {
            TargetResult[] targets =
            [
                new("t1", "Tresor", TargetOutcome.PasswordMissing, 0, 0, 0, 0, 0, "Kennwort fehlt", null),
                new("t2", "Cloud", TargetOutcome.RepoMismatch, 0, 0, 0, 0, 0, "andere Sicherung", null),
            ];
            var sent = new RunResult(RunOutcome.Failed, 0, 0, 0, 2, 0, 0, 0, null, "Zusammenfassung", null, Targets: targets);
            using JsonDocument doc = JsonDocument.Parse(JobChannelProtocol.OkLine(sent));
            RunResult? back = JobChannelProtocol.ReadResult(doc.RootElement.GetProperty("result"));
            Assert.NotNull(back);
            Assert.Equal(targets, back!.Targets!);
            Assert.Equal([TargetOutcome.PasswordMissing, TargetOutcome.RepoMismatch], back.Targets!.Select(t => t.Outcome));
        }

        /// <summary>
        /// „runWith“: Optionen kommen beim Lauf im Server an, die Ergebnisse je Ziel zurück (ohne geplante Löschungen und Fingerabdruck – die
        /// gehen nie über den Kanal). Auch die Vorgabe geht über „runWith“; ungültige Optionen lehnt der Server ab (null, kein Lauf).
        /// </summary>
        [Fact]
        public async Task Channel_RunWith_OptionsAndTargetsRoundTrip()
        {
            var store = new JobStore(new SettingsPlace(_t.Dir("Einstellungen"), false, true, null));
            store.Save(new InboxJob { Name = "Belege", InputDir = _t.Dir("Belege/Eingang"), ArchiveRoot = _t.Dir("Belege/Archiv") }, null);
            var runner = new FakeOptionsJobRunner();
            var host = new JobHost(store, [runner]);
            string log = Path.Combine(_t.Root, "Protokolle mit Ä", "20261215-120000.csv");
            TargetResult[] targets =
            [
                new("t1", "NAS „Keller“", TargetOutcome.Warnings, 3, 2, 1, 4, 1234567890123, "2 Dateien übersprungen\nzweite Zeile", log,
                    PlannedDeletes: ["a.txt", "b/c.txt"], Fingerprint: "abc"),
                new("t2", "Cloud", TargetOutcome.Unreachable, 0, 0, 0, 0, 0, "nicht erreichbar", null),
            ];
            runner.Result = (_, _, _) => new RunResult(RunOutcome.DoneWithErrors, 0, 0, 0, 1, 0, 0, 0, null, "Zusammenfassung", log, Targets: targets);
            string pipe = TestPipe();
            using var server = new JobChannelServer(pipe, host);
            server.Start();

            var dry = new JobRunOptions(DryRun: true, TargetId: "t1");
            RunResult? r = await JobChannelClient.TryRunAsync(pipe, "Belege", RunReason.Manual, dry, wait: true, Ct);
            Assert.NotNull(r);
            Assert.Equal(("Belege", RunReason.Manual, dry with { NoClaim = true }), runner.Calls.Single());
            Assert.Equal(RunOutcome.DoneWithErrors, r!.Outcome);
            Assert.Equal("Zusammenfassung", r.Summary);
            Assert.Equal(log, r.LogPath);
            Assert.Equal(targets.Select(t => t with { PlannedDeletes = null, Fingerprint = null }), r.Targets!);

            // Abgleichlauf ohne Ziel, und die Vorgabe: auch über runWith
            runner.Result = null;
            var full = new JobRunOptions(Full: true);
            RunResult? f = await JobChannelClient.TryRunAsync(pipe, "Belege", RunReason.Schedule, full, wait: true, Ct);
            Assert.Equal(("Belege", RunReason.Schedule, full with { NoClaim = true }), runner.Calls[1]);
            Assert.Equal(new TargetResult("t1", "Ziel", TargetOutcome.Ok, 1, 0, 0, 0, 10, "", null), Assert.Single(f!.Targets!));
            RunResult? d = await JobChannelClient.TryRunAsync(pipe, "Belege", RunReason.CommandLine, JobRunOptions.Default, wait: true, Ct);
            Assert.Equal(RunOutcome.Done, d!.Outcome);
            Assert.Equal(new JobRunOptions(NoClaim: true), runner.Calls[2].Options);

            // ohne Warten: übergeben, der Lauf geschieht im Server mit den Optionen
            runner.Hold = true;
            RunResult? handed = await JobChannelClient.TryRunAsync(pipe, "Belege", RunReason.Manual, new JobRunOptions(DryRun: true), wait: false, Ct);
            Assert.Equal(RunOutcome.Done, handed!.Outcome);
            await runner.WaitForCallsAsync(4);
            Assert.Equal(new JobRunOptions(DryRun: true, NoClaim: true), runner.Calls[3].Options);
            runner.Release();
            await FakeJobRunner.Until(() => !host.IsBusy("Belege"));

            // ungültige Optionen: der Server lehnt ab, kein Lauf; der Aufrufer bekommt null (führt selbst aus und bekommt dort „ungültig“)
            Assert.Null(await JobChannelClient.TryRunAsync(pipe, "Belege", RunReason.Manual, new JobRunOptions(TargetId: "ab\u0001c"), wait: true, Ct));
            Assert.Equal(4, runner.Calls.Count);
        }

        /// <summary>Ein älterer Infobereich kennt „runWith“ und „cancel“ nicht („Unbekannter Befehl.“): der Aufrufer bekommt null.</summary>
        [Fact]
        public async Task Channel_OldServer_RunWithUnknown_ClientGetsNull()
        {
            string pipe = TestPipe();
            string unknown = "{\"ok\":false,\"error\":\"Unbekannter Befehl.\"}";
            Task<string[]> served = ServeAsync(pipe, [unknown, unknown, unknown]);

            Assert.Null(await JobChannelClient.TryRunAsync(pipe, "Belege", RunReason.Manual, new JobRunOptions(DryRun: true), wait: true, Ct));
            Assert.Null(await JobChannelClient.TryRunAsync(pipe, "Belege", RunReason.Manual, JobRunOptions.Default, wait: false, Ct));
            Assert.Null(await JobChannelClient.TryCancelAsync(pipe, "Belege", Ct));

            string[] requests = await served.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.Contains("\"cmd\":\"runWith\"", requests[0]);
            Assert.Contains("\"dryRun\":true", requests[0]);
            Assert.Contains("\"cmd\":\"runWith\"", requests[1]);
            Assert.Contains("\"cmd\":\"cancel\"", requests[2]);
        }

        /// <summary>„cancel“ bricht den Lauf im Server ab (wer über den Kanal wartet, bekommt „abgebrochen“); danach gibt es nichts mehr abzubrechen.</summary>
        [Fact]
        public async Task Channel_Cancel_CancelsRunInServer()
        {
            var store = new JobStore(new SettingsPlace(_t.Dir("Einstellungen"), false, true, null));
            store.Save(new InboxJob { Name = "Belege", InputDir = _t.Dir("Belege/Eingang"), ArchiveRoot = _t.Dir("Belege/Archiv") }, null);
            var runner = new FakeOptionsJobRunner { Hold = true };
            var host = new JobHost(store, [runner]);
            string pipe = TestPipe();
            using var server = new JobChannelServer(pipe, host);
            server.Start();

            Task<RunResult?> waiting = JobChannelClient.TryRunAsync(pipe, "Belege", RunReason.Manual, new JobRunOptions(DryRun: true), wait: true, Ct);
            await runner.WaitForCallsAsync(1);
            Assert.True(await JobChannelClient.TryCancelAsync(pipe, "belege", Ct));

            RunResult? r = await waiting.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.Equal(RunOutcome.Failed, r!.Outcome);
            await FakeJobRunner.Until(() => !host.IsBusy("Belege"));
            Assert.False(await JobChannelClient.TryCancelAsync(pipe, "Belege", Ct));
            Assert.Single(runner.Calls);

            // kein Infobereich: null
            Assert.Null(await JobChannelClient.TryCancelAsync(TestPipe(), "Belege", Ct));
        }

        /// <summary>Eine Antwort ohne „targets“ (älterer Infobereich, oder eine Ausführung ohne Ziele) bleibt lesbar: Targets = null.</summary>
        [Fact]
        public async Task Channel_ResultWithoutTargets_StillReadable()
        {
            string pipe = TestPipe();
            string old = "{\"ok\":true,\"result\":{\"outcome\":\"Done\",\"toTransfer\":1,\"proposed\":2,\"autoFiled\":0,\"errors\":0,\"waiting\":0,"
                + "\"inputTokens\":10,\"outputTokens\":20,\"costUsd\":null,\"summary\":\"fertig\",\"logPath\":null}}";
            Task<string[]> served = ServeAsync(pipe, [old]);
            RunResult? r = await JobChannelClient.TryRunAsync(pipe, "Belege", RunReason.Manual, JobRunOptions.Default, wait: true, Ct);
            Assert.Equal(new RunResult(RunOutcome.Done, 1, 2, 0, 0, 0, 10, 20, null, "fertig", null), r);
            Assert.Null(r!.Targets);
            await served.WaitAsync(TimeSpan.FromSeconds(10), Ct);

            // ein echter Server mit einer Ausführung ohne Ziele (Belegeingang), über runWith
            (JobHost host, FakeJobRunner runner) = Host("Belege");
            string pipe2 = TestPipe();
            using var server = new JobChannelServer(pipe2, host);
            server.Start();
            RunResult? b = await JobChannelClient.TryRunAsync(pipe2, "Belege", RunReason.Manual, JobRunOptions.Default, wait: true, Ct);
            Assert.Equal(RunOutcome.Done, b!.Outcome);
            Assert.Null(b.Targets);
            Assert.Single(runner.Calls);
        }

        /// <summary>Ein fehlerhafter Eintrag in „targets“ macht das ganze Ergebnis ungültig (Failed, „Verbindung brach ab“), nicht nur den Eintrag.</summary>
        [Fact]
        public async Task Channel_BrokenTargetEntry_ResultInvalid()
        {
            const string head = "{\"ok\":true,\"result\":{\"outcome\":\"Done\",\"toTransfer\":0,\"proposed\":0,\"autoFiled\":0,\"errors\":0,\"waiting\":0,"
                + "\"inputTokens\":0,\"outputTokens\":0,\"costUsd\":null,\"summary\":\"fertig\",\"logPath\":null,\"targets\":";
            const string good = "{\"id\":\"t1\",\"name\":\"NAS\",\"outcome\":\"Ok\",\"new\":1,\"changed\":0,\"deleted\":0,\"corrected\":0,\"bytes\":5,"
                + "\"detail\":\"\",\"logPath\":null}";
            string[] answers =
            [
                head + "[" + good + "]}}",   // zur Kontrolle: gültig
                head + "[" + good + "," + good.Replace("\"Ok\"", "\"Irgendwas\"") + "]}}",
                head + "[" + good.Replace(",\"bytes\":5", "") + "]}}",
                head + "[" + good.Replace("\"new\":1", "\"new\":\"eins\"") + "]}}",
                head + "[" + good.Replace("\"logPath\":null", "\"logPath\":5") + "]}}",
                head + "[" + good.Replace("\"id\":\"t1\"", "\"id\":null") + "]}}",
                head + "[5]}}",
                head + "{}}}",
            ];
            string pipe = TestPipe();
            Task<string[]> served = ServeAsync(pipe, answers);

            RunResult? ok = await JobChannelClient.TryRunAsync(pipe, "Belege", RunReason.Manual, JobRunOptions.Default, wait: true, Ct);
            Assert.Equal(RunOutcome.Done, ok!.Outcome);
            Assert.Equal(new TargetResult("t1", "NAS", TargetOutcome.Ok, 1, 0, 0, 0, 5, "", null), Assert.Single(ok.Targets!));
            for (int i = 1; i < answers.Length; i++)
            {
                RunResult? r = await JobChannelClient.TryRunAsync(pipe, "Belege", RunReason.Manual, JobRunOptions.Default, wait: true, Ct);
                Assert.True(r != null && r.Outcome == RunOutcome.Failed && r.Targets == null, answers[i]);
            }
            await served.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        }

        /// <summary>
        /// Ein nachgestellter Infobereich: beantwortet nacheinander je eine Verbindung mit der nächsten Zeile aus <paramref name="answers"/> und
        /// liefert die Anfragen. Die nächste Instanz der Pipe steht schon, bevor die bisherige geschlossen wird.
        /// </summary>
        static async Task<string[]> ServeAsync(string pipe, string[] answers)
        {
            static NamedPipeServerStream Create(string name) => new(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            var requests = new string[answers.Length];
            NamedPipeServerStream? next = Create(pipe);
            for (int i = 0; i < answers.Length; i++)
            {
                using NamedPipeServerStream current = next!;
                await current.WaitForConnectionAsync(Ct);
                next = i + 1 < answers.Length ? Create(pipe) : null;
                using var reader = new StreamReader(current, new UTF8Encoding(false), false, 1024, leaveOpen: true);
                requests[i] = await reader.ReadLineAsync(Ct) ?? "";
                byte[] bytes = Encoding.UTF8.GetBytes(answers[i] + "\n");
                await current.WriteAsync(bytes, Ct);
                await current.FlushAsync(Ct);
                if (OperatingSystem.IsWindows()) current.WaitForPipeDrain();
            }
            return requests;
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
