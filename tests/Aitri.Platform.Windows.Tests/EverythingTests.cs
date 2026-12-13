using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Platform.Windows;
using Xunit;

namespace Aitri.Platform.Windows.Tests
{
    /// <summary>
    /// Die Everything-Anbindung über das IPC-Protokoll (<c>WM_COPYDATA</c> an das Fenster der laufenden Instanz). Die Logik (Anfrage bauen, Antwort
    /// lesen, kaputte Antworten, Zeitgrenze, Abbruch, Orte) prüft ein Ersatz für die Win32-Grenze; mit einem echten Everything nur, wenn es läuft.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class EverythingTests
    {
        static CancellationToken Ct => TestContext.Current.CancellationToken;
        static readonly TimeSpan Short = TimeSpan.FromMilliseconds(150);

        // ---- Ersatz für die Win32-Grenze ----

        sealed class FakeIpc : IEverythingIpc, IDisposable
        {
            public bool Disposed { get; private set; }
            public void Dispose() => Disposed = true;
            /// <summary>Antwortet erst nach dieser Zeit (auf einem anderen Thread); zählt, wie viele Suchen gleichzeitig offen sind.</summary>
            public TimeSpan? Latency { get; set; }
            int _open;
            public int MaxOpen;

            public bool Present { get; set; } = true;
            /// <summary>Antwort auf einen Befehl (Befehl, Wert) → Ergebnis; Vorgabe: Datenbank geladen, Laufwerke nicht erfasst.</summary>
            public Func<uint, uint, uint?> Command { get; set; } = (cmd, _) => cmd == EverythingClient.IsDbLoaded ? 1u : 0u;
            /// <summary>Antwort auf eine Suche (Suchtext, Beginn, Höchstzahl) → Bytes der Antwort.</summary>
            public Func<string, uint, uint, byte[]?> Answer { get; set; } = (_, _, _) => List2(0, 0);
            /// <summary>Antwortet nie (bis abgebrochen).</summary>
            public bool Hang { get; set; }
            public ConcurrentQueue<(string Search, uint Offset, uint Max, uint Flags, uint Request)> Queries { get; } = new();
            public ManualResetEventSlim Asked { get; } = new(false);

            public Task<uint?> SendCommandAsync(uint command, uint param, TimeSpan timeout, CancellationToken ct)
            {
                if (!Present) return Task.FromResult<uint?>(null);
                if (Hang) return Never<uint?>(ct);
                return Task.FromResult(Command(command, param));
            }

            public Task<byte[]?> QueryAsync(byte[] request, TimeSpan timeout, CancellationToken ct)
            {
                if (!Present) return Task.FromResult<byte[]?>(null);
                uint flags = BitConverter.ToUInt32(request, 8), offset = BitConverter.ToUInt32(request, 12), max = BitConverter.ToUInt32(request, 16),
                    req = BitConverter.ToUInt32(request, 20);
                string search = Encoding.Unicode.GetString(request, 28, request.Length - 28);
                Assert.EndsWith("\0", search);
                search = search[..^1];
                Queries.Enqueue((search, offset, max, flags, req));
                Asked.Set();
                if (Hang) return Never<byte[]?>(ct);
                if (Latency is { } wait)
                    return Task.Run(async () =>
                    {
                        int now = Interlocked.Increment(ref _open);
                        lock (Queries) MaxOpen = Math.Max(MaxOpen, now);
                        try
                        {
                            await Task.Delay(wait, CancellationToken.None);
                            return Answer(search, offset, max);
                        }
                        finally
                        {
                            Interlocked.Decrement(ref _open);
                        }
                    }, CancellationToken.None);
                return Task.FromResult(Answer(search, offset, max));
            }

            static Task<T> Never<T>(CancellationToken ct)
            {
                var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
                ct.Register(() => tcs.TrySetCanceled(ct));
                return tcs.Task;
            }
        }

        /// <summary>Eine Antwort wie EVERYTHING_IPC_LIST2 mit vollem Pfad je Eintrag.</summary>
        static byte[] List2(uint total, uint offset, params string[] paths) => List2(total, offset, EverythingClient.RequestFullPath, paths);

        static byte[] List2(uint total, uint offset, uint requestFlags, params string[] paths)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(total);
            w.Write((uint)paths.Length);
            w.Write(offset);
            w.Write(requestFlags);
            w.Write(1u);
            uint data = (uint)(20 + 8 * paths.Length);
            var blobs = new List<byte[]>();
            foreach (string p in paths)
            {
                byte[] text = Encoding.Unicode.GetBytes(p + "\0");
                var blob = new byte[4 + text.Length];
                BitConverter.GetBytes((uint)p.Length).CopyTo(blob, 0);
                text.CopyTo(blob, 4);
                w.Write(p.EndsWith('\\') ? EverythingClient.ItemFolder : 0u);
                w.Write(data);
                data += (uint)blob.Length;
                blobs.Add(blob);
            }
            foreach (byte[] b in blobs) w.Write(b);
            return ms.ToArray();
        }

        static async Task<List<string>> All(IEverything ev, string pattern, params string[] scopes)
        {
            var list = new List<string>();
            await foreach (string p in ev.FindNamesAsync(pattern, scopes, Ct)) list.Add(p);
            return list;
        }

        // ---- Tests ----

        /// <summary>Läuft Everything nicht (kein Fenster), ist es nicht verfügbar – ohne Ausnahme; eine Namenssuche meldet „nicht verfügbar“ statt leer.</summary>
        [Fact]
        public async Task Everything_NotRunning_IsRunningFalse_NoException()
        {
            var ev = new EverythingClient(new FakeIpc { Present = false }, Short);
            Assert.False(ev.IsRunning());
            Assert.False(ev.Covers(@"C:\Archiv"));
            await Assert.ThrowsAsync<EverythingUnavailableException>(() => All(ev, "*.pdf", @"C:\Archiv"));

            // die echte Anbindung: ohne Everything false, nie eine Ausnahme
            var real = new EverythingClient();
            bool running = real.IsRunning();
            if (!running) Assert.False(real.Covers(@"C:\"));
        }

        /// <summary>Mit einem laufenden Everything: eine eben angelegte Datei wird über ihren Namen gefunden.</summary>
        [Fact]
        public async Task Everything_Running_FindsKnownFile()
        {
            var ev = new EverythingClient();
            if (!ev.IsRunning()) Assert.Skip("Everything läuft nicht");
            string dir = Path.Combine(Path.GetTempPath(), "aitri-everything-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                if (!ev.Covers(dir)) Assert.Skip("Everything erfasst den Ordner für Zwischendateien nicht");
                string file = Path.Combine(dir, "R-1043 Musterstadt.pdf");
                File.WriteAllText(file, "x");
                List<string> found = [];
                for (int i = 0; i < 50 && found.Count == 0; i++)
                {
                    found = await All(ev, "R-1043 *.pdf", dir);
                    if (found.Count == 0) await Task.Delay(100, Ct);
                }
                Assert.Equal(new[] { file }, found, StringComparer.OrdinalIgnoreCase);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        /// <summary>
        /// Nur Pfade unter den Orten kommen zurück (Everything vergleicht den Ort als Teil des Pfads: „C:\Archiv2“ passt auf „C:\Archiv“);
        /// Muster und Ort gehen in Anführungszeichen, auch mit Leerzeichen; je Ort eine Anfrage.
        /// </summary>
        [Fact]
        public async Task Everything_ScopesRespected()
        {
            var ipc = new FakeIpc
            {
                Answer = (search, _, _) => search.Contains(@"C:\Alte Akten\")
                    ? List2(2, 0, @"C:\Alte Akten\Neue Rechnung 1.pdf", @"C:\Andere\Alte Akten\Neue Rechnung 2.pdf")
                    : List2(3, 0, @"C:\Archiv\Neue Rechnung 3.pdf", @"C:\Archiv2\Neue Rechnung 4.pdf", @"C:\Archiv\Unter\Neue Rechnung 5.pdf"),
            };
            var ev = new EverythingClient(ipc, Short);
            List<string> found = await All(ev, "Neue Rechnung*.pdf", @"C:\Archiv", @"C:\Alte Akten\");
            Assert.Equal(new[] { @"C:\Archiv\Neue Rechnung 3.pdf", @"C:\Archiv\Unter\Neue Rechnung 5.pdf", @"C:\Alte Akten\Neue Rechnung 1.pdf" }, found);
            Assert.Equal(new[] { "path:\"C:\\Archiv\\\" wfn:\"Neue Rechnung*.pdf\"", "path:\"C:\\Alte Akten\\\" wfn:\"Neue Rechnung*.pdf\"" },
                ipc.Queries.Select(q => q.Search));
            Assert.All(ipc.Queries, q => Assert.Equal(0u, q.Flags));                      // ohne Groß/Klein, kein regulärer Ausdruck
            Assert.All(ipc.Queries, q => Assert.Equal(EverythingClient.RequestFullPath, q.Request));
        }

        /// <summary>
        /// Final-Review Minor 3: ein Antwortpfad, der nur dem Anfang nach unter dem Ort liegt („C:\Archiv\..\Windows\…“, „.“-Teile, „/“, doppelte
        /// Trenner), wird verworfen – nie ein Treffer außerhalb des Orts.
        /// </summary>
        [Fact]
        public async Task Everything_ReplyPathsLeavingScope_Rejected()
        {
            var ipc = new FakeIpc
            {
                Answer = (_, _, _) => List2(8, 0,
                    @"C:\Archiv\a.pdf",
                    @"C:\Archiv\..\Windows\b.pdf",
                    @"C:\Archiv\.\c.pdf",
                    @"C:\Archiv\Unter\..\..\Windows\d.pdf",
                    @"C:\Archiv/../Windows/e.pdf",
                    @"C:\Archiv\\f.pdf",
                    @"C:\Archiv\Unter\..",
                    @"C:\Archiv\Unter\g.pdf"),
            };
            var ev = new EverythingClient(ipc, Short);
            List<string> found = await All(ev, "*.pdf", @"C:\Archiv");
            Assert.Equal(new[] { @"C:\Archiv\a.pdf", @"C:\Archiv\Unter\g.pdf" }, found);
        }

        /// <summary>Ein Anführungszeichen kann in keinem Windows-Namen vorkommen: kein Treffer, ohne Everything zu fragen (die Suche bleibt wörtlich).</summary>
        [Fact]
        public async Task Everything_QuoteInPattern_NoHits_NotAsked()
        {
            var ipc = new FakeIpc();
            var ev = new EverythingClient(ipc, Short);
            Assert.Empty(await All(ev, "a\"b*", @"C:\Archiv"));
            Assert.Empty(ipc.Queries);
        }

        /// <summary>Abbrechen wirkt, während Everything rechnet, und zwischen zwei Teilen der Antwort.</summary>
        [Fact]
        public async Task Everything_Cancel_Stops()
        {
            var ipc = new FakeIpc { Hang = true };
            var ev = new EverythingClient(ipc, TimeSpan.FromSeconds(30));
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            Task run = Task.Run(async () =>
            {
                await foreach (string _ in ev.FindNamesAsync("*.pdf", [@"C:\Archiv"], cts.Token)) { }
            }, Ct);
            Assert.True(ipc.Asked.Wait(TimeSpan.FromSeconds(10), Ct));
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(10), Ct));

            // zwischen den Teilen: nach dem ersten Teil abgebrochen → keine weitere Anfrage
            var paged = new FakeIpc { Answer = (_, offset, _) => List2(4, offset, @"C:\Archiv\a" + offset + ".pdf", @"C:\Archiv\b" + offset + ".pdf") };
            var ev2 = new EverythingClient(paged, Short, pageSize: 2);
            using var cts2 = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var seen = new List<string>();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await foreach (string p in ev2.FindNamesAsync("*.pdf", [@"C:\Archiv"], cts2.Token))
                {
                    seen.Add(p);
                    cts2.Cancel();
                }
            });
            Assert.Single(seen);
            Assert.Single(paged.Queries);
        }

        public static TheoryData<string> Malformed =>
            ["kurz", "zuViele", "versatzAusserhalb", "ohneNull", "ohnePfad", "zuLang", "mehrAlsVerlangt", "leer", "wenigerAlsVerlangt", "gesamtZuKlein"];

        /// <summary>Eine kaputte Antwort heißt „nicht verfügbar“: die Namenssuche wirft (die Suche durchläuft dann selbst), Covers sagt nein.</summary>
        [Theory]
        [MemberData(nameof(Malformed))]
        public async Task Everything_AnswerMalformed_TreatedAsUnavailable(string kind)
        {
            byte[] good = List2(1, 0, @"C:\Archiv\R-1043.pdf");
            byte[] bad = kind switch
            {
                "kurz" => good[..12],
                "zuViele" => Patch(good, 4, 1000),                                     // numitems größer als die Antwort
                "versatzAusserhalb" => Patch(good, 24, (uint)good.Length + 10),         // data_offset hinter dem Ende
                "ohneNull" => Patch(good, 28, 500),                                     // Länge über das Ende hinaus
                "ohnePfad" => List2(1, 0, 0u, @"C:\Archiv\R-1043.pdf"),                 // voller Pfad nicht geliefert
                "zuLang" => good[..^2],                                                 // Nullzeichen fehlt
                "mehrAlsVerlangt" => List2(3, 0, @"C:\Archiv\a.pdf", @"C:\Archiv\b.pdf", @"C:\Archiv\c.pdf"),
                "wenigerAlsVerlangt" => List2(5, 0, @"C:\Archiv\a.pdf"),                // I2: 5 gefunden, 2 verlangt, nur 1 geliefert
                "gesamtZuKlein" => List2(0, 0, @"C:\Archiv\a.pdf"),                     // I2: mehr geliefert als gefunden
                _ => [],
            };
            var ipc = new FakeIpc
            {
                Command = (cmd, _) => 1u,
                Answer = (_, _, _) => bad,
            };
            var ev = new EverythingClient(ipc, Short, pageSize: 2);
            await Assert.ThrowsAsync<EverythingUnavailableException>(() => All(ev, "*.pdf", @"C:\Archiv"));
            Assert.False(ev.Covers(@"C:\Archiv"));
        }

        static byte[] Patch(byte[] b, int at, uint value)
        {
            byte[] c = (byte[])b.Clone();
            BitConverter.GetBytes(value).CopyTo(c, at);
            return c;
        }

        /// <summary>Antwortet Everything nicht innerhalb der Zeitgrenze (Vorgabe 2 s), ist es nicht verfügbar – nie ein Hängen.</summary>
        [Fact]
        public async Task Everything_NoAnswerWithinTimeLimit_NotAvailable()
        {
            Assert.Equal(TimeSpan.FromSeconds(2), EverythingClient.RequestTimeout);
            var ev = new EverythingClient(new FakeIpc { Hang = true }, Short);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Assert.False(ev.IsRunning());
            Assert.False(ev.Covers(@"C:\Archiv"));
            await Assert.ThrowsAsync<EverythingUnavailableException>(() => All(ev, "*.pdf", @"C:\Archiv"));
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), sw.Elapsed.ToString());
        }

        /// <summary>Große Antworten kommen in Teilen (Beginn und Höchstzahl je Anfrage), bis alle da sind.</summary>
        [Fact]
        public async Task Everything_Paging_AllResults()
        {
            var ipc = new FakeIpc
            {
                Answer = (_, offset, max) => List2(5, offset,
                    Enumerable.Range((int)offset, (int)Math.Min(max, 5 - offset)).Select(i => @"C:\Archiv\D" + i + ".pdf").ToArray()),
            };
            var ev = new EverythingClient(ipc, Short, pageSize: 2);
            Assert.Equal(Enumerable.Range(0, 5).Select(i => @"C:\Archiv\D" + i + ".pdf"), await All(ev, "*.pdf", @"C:\Archiv"));
            Assert.Equal(new[] { 0u, 2u, 4u }, ipc.Queries.Select(q => q.Offset));
            Assert.All(ipc.Queries, q => Assert.Equal(2u, q.Max));

            // I2: ändert sich die Gesamtzahl zwischen den Teilen (Everything hat neue Dateien), stimmen die Versätze nicht mehr: nicht verfügbar
            var moving = new FakeIpc
            {
                Answer = (_, offset, max) =>
                {
                    uint total = offset == 0 ? 5u : 6u;
                    return List2(total, offset,
                        Enumerable.Range((int)offset, (int)Math.Min(max, total - offset)).Select(i => @"C:\Archiv\D" + i + ".pdf").ToArray());
                },
            };
            var ev2 = new EverythingClient(moving, Short, pageSize: 2);
            await Assert.ThrowsAsync<EverythingUnavailableException>(() => All(ev2, "*.pdf", @"C:\Archiv"));
            Assert.False(new EverythingClient(new FakeIpc
            {
                Command = (_, _) => 1u,
                Answer = (_, offset, max) => List2(offset == 0 ? 3u : 4u, offset,
                    Enumerable.Range((int)offset, (int)Math.Min(max, (offset == 0 ? 3u : 4u) - offset)).Select(i => @"C:\Alt\Archiv" + i).ToArray()),
            }, Short, pageSize: 2).Covers(@"C:\Archiv"));
        }

        /// <summary>M1: zwei Suchen zugleich (zwei Such-Tabs) brechen einander nicht ab – Everything bekommt die Anfragen nacheinander.</summary>
        [Fact]
        public async Task Everything_ConcurrentSearches_Serialized_BothComplete()
        {
            var ipc = new FakeIpc
            {
                Latency = TimeSpan.FromMilliseconds(40),
                Answer = (search, offset, max) =>
                {
                    string dir = search.Contains("Erster") ? @"C:\Erster\" : @"C:\Zweiter\";
                    return List2(5, offset, Enumerable.Range((int)offset, (int)Math.Min(max, 5 - offset)).Select(i => dir + "D" + i + ".pdf").ToArray());
                },
            };
            var ev = new EverythingClient(ipc, TimeSpan.FromSeconds(2), pageSize: 2);
            Task<List<string>> first = Task.Run(() => All(ev, "*.pdf", @"C:\Erster"), Ct);
            Task<List<string>> second = Task.Run(() => All(ev, "*.pdf", @"C:\Zweiter"), Ct);
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.Equal(5, first.Result.Count);
            Assert.Equal(5, second.Result.Count);
            Assert.Equal(1, ipc.MaxOpen);
        }

        /// <summary>
        /// Covers: nur, wenn Everything das Laufwerk erfasst und den Ordner selbst kennt (in Everything ausgeschlossen → nein); Netzpfade nie.
        /// Der Pfad steht als <c>path:</c> in der Anfrage (I1: unabhängig von Everythings Einstellung „Pfad abgleichen“); die Wurzel eines
        /// Laufwerks gilt nur, wenn Everything darunter tatsächlich etwas kennt.
        /// </summary>
        [Fact]
        public void Everything_Covers_DriveIndexedAndFolderKnown()
        {
            var ipc = new FakeIpc
            {
                Command = (cmd, param) => cmd == EverythingClient.IsNtfsDriveIndexed ? (param is 2 or 4 ? 1u : 0u) : 1u,
                Answer = (search, _, _) => search switch
                {
                    "path:\"C:\\\"" => List2(7, 0),                                     // Probe der Wurzel: nur die Zahl, keine Einträge
                    _ when search.Contains("wfn:\"Archiv\"", StringComparison.OrdinalIgnoreCase) => List2(2, 0, @"C:\Alt\Archiv", @"C:\Archiv"),
                    _ => List2(0, 0),
                },
            };
            var ev = new EverythingClient(ipc, Short);
            Assert.True(ev.Covers(@"C:\Archiv"));
            Assert.True(ev.Covers(@"c:\archiv\"));
            Assert.Contains(ipc.Queries, q => q.Search == "folder: path:\"C:\\\" wfn:\"Archiv\"");
            Assert.True(ev.Covers(@"C:\"));
            Assert.Contains(ipc.Queries, q => q.Search == "path:\"C:\\\"" && q.Max == 0);
            Assert.False(ev.Covers(@"E:\"));                                           // Laufwerk gemeldet, aber Everything findet dort nichts
            Assert.False(ev.Covers(@"C:\Ausgeschlossen"));                             // Everything kennt den Ordner nicht
            Assert.False(ev.Covers(@"D:\Archiv"));                                     // Laufwerk nicht erfasst
            int before = ipc.Queries.Count;
            Assert.False(ev.Covers(@"\\server\freigabe\Archiv"));
            Assert.False(ev.Covers(@"Archiv"));
            Assert.Equal(before, ipc.Queries.Count);
        }

        /// <summary>Die echte Win32-Seite fragt auf ihrem eigenen Thread (nie auf dem des Aufrufers, also nie auf dem UI-Thread).</summary>
        [Fact]
        public async Task WinIpc_RunsOnOwnThread()
        {
            using var ipc = new WinEverythingIpc();
            uint? version = await ipc.SendCommandAsync(EverythingClient.GetMajorVersion, 0, TimeSpan.FromSeconds(2), Ct);
            Assert.NotEqual(0, ipc.ThreadId);
            Assert.NotEqual(Environment.CurrentManagedThreadId, ipc.ThreadId);
            if (version == null)
                Assert.Null(await ipc.QueryAsync(EverythingClient.BuildQuery("*.pdf", 0, 1), TimeSpan.FromSeconds(2), Ct));
        }

        /// <summary>M5: startet der Thread der Anbindung zu langsam, zählt das Warten gegen die Zeitgrenze der Anfrage – nie länger.</summary>
        [Fact]
        public async Task WinIpc_SlowStart_WithinRequestLimit()
        {
            using var release = new ManualResetEventSlim(false);
            using var ipc = new WinEverythingIpc { BeforeWindow = () => release.Wait(TimeSpan.FromSeconds(10)) };
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                Assert.Null(await ipc.SendCommandAsync(EverythingClient.IsDbLoaded, 0, TimeSpan.FromMilliseconds(200), Ct));
                Assert.Null(await ipc.QueryAsync(EverythingClient.BuildQuery("*.pdf", 0, 1), TimeSpan.FromMilliseconds(200), Ct));
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), sw.Elapsed.ToString());
            }
            finally
            {
                release.Set();
            }
        }

        /// <summary>M7: Dispose beendet den Thread der Anbindung; danach kommt nichts mehr an (kein Hängen).</summary>
        [Fact]
        public async Task WinIpc_Dispose_EndsThread()
        {
            var ipc = new WinEverythingIpc();
            await ipc.SendCommandAsync(EverythingClient.GetMajorVersion, 0, TimeSpan.FromSeconds(2), Ct);
            Thread thread = Assert.IsType<Thread>(ipc.IpcThread);
            ipc.Dispose();
            Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
            Assert.Null(await ipc.SendCommandAsync(EverythingClient.GetMajorVersion, 0, TimeSpan.FromSeconds(2), Ct));

            var fake = new FakeIpc();
            new EverythingClient(fake, Short).Dispose();
            Assert.True(fake.Disposed);

            string dir = Path.Combine(Path.GetTempPath(), "aitri-everything-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var platform = new WindowsPlatform(dir);
                var client = Assert.IsType<EverythingClient>(platform.Everything);
                client.IsRunning();
                Thread t = Assert.IsType<Thread>(Assert.IsType<WinEverythingIpc>(client.Ipc).IpcThread);
                platform.Dispose();
                Assert.True(t.Join(TimeSpan.FromSeconds(5)));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        // ---- I3: die echte Win32-Seite gegen ein Everything-Fenster im Testprozess ----

        static bool RealEverythingRunning() => FakeEverythingWindow.Find() != IntPtr.Zero;

        /// <summary>Anfrage und Antwort über echte Fensternachrichten: Aufbau der Anfrage, Antwort gleich im Aufruf und später.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task WinIpc_FakeServer_RoundTrip(bool later)
        {
            if (RealEverythingRunning()) Assert.Skip("Ein echtes Everything läuft");
            using var server = new FakeEverythingWindow
            {
                Reply = q => [(q.Id, List2(2, 0, @"C:\Archiv\R-1043.pdf", @"C:\Archiv\Neue Rechnung.pdf"), later)],
            };
            using var client = new EverythingClient(new WinEverythingIpc(), TimeSpan.FromSeconds(2));
            Assert.True(client.IsRunning());
            List<string> found = await All(client, "*.pdf", @"C:\Archiv");
            Assert.Equal(new[] { @"C:\Archiv\R-1043.pdf", @"C:\Archiv\Neue Rechnung.pdf" }, found);
            FakeEverythingWindow.Query q = Assert.Single(server.Received);
            string search = "path:\"C:\\Archiv\\\" wfn:\"*.pdf\"";
            Assert.Equal(search, q.Search);
            Assert.Equal(28 + (search.Length + 1) * 2, q.Bytes);
            Assert.NotEqual(0u, q.ReplyHwnd);
            Assert.NotEqual(0u, q.Id);
            Assert.Equal(EverythingClient.RequestFullPath, q.Request);
            Assert.Equal(0u, q.Offset);
        }

        /// <summary>M3/I3: eine Antwort mit fremder Kennung zählt nicht – die Anfrage läuft in die Zeitgrenze: nicht verfügbar.</summary>
        [Fact]
        public async Task WinIpc_FakeServer_WrongId_Unavailable()
        {
            if (RealEverythingRunning()) Assert.Skip("Ein echtes Everything läuft");
            using var server = new FakeEverythingWindow
            {
                Reply = q => [(unchecked(q.Id + 1), List2(1, 0, @"C:\Archiv\Falsch.pdf"), false)],
            };
            using var client = new EverythingClient(new WinEverythingIpc(), TimeSpan.FromMilliseconds(300));
            await Assert.ThrowsAsync<EverythingUnavailableException>(() => All(client, "*.pdf", @"C:\Archiv"));
        }

        /// <summary>
        /// I3/M3: eine verspätete Antwort auf eine frühere (abgelaufene) Anfrage wird verworfen, die laufende bekommt ihre eigene; die Kennungen
        /// sind zufällig, nicht fortlaufend.
        /// </summary>
        [Fact]
        public async Task WinIpc_FakeServer_StaleReplyDiscarded()
        {
            if (RealEverythingRunning()) Assert.Skip("Ein echtes Everything läuft");
            uint first = 0;
            using var server = new FakeEverythingWindow
            {
                Reply = q =>
                {
                    if (first == 0)
                    {
                        first = q.Id;   // die erste Anfrage bleibt unbeantwortet
                        return [];
                    }
                    return [(first, List2(1, 0, @"C:\Archiv\Alt.pdf"), false), (q.Id, List2(1, 0, @"C:\Archiv\Neu.pdf"), false)];
                },
            };
            using var client = new EverythingClient(new WinEverythingIpc(), TimeSpan.FromMilliseconds(300));
            await Assert.ThrowsAsync<EverythingUnavailableException>(() => All(client, "*.pdf", @"C:\Archiv"));
            Assert.Equal(new[] { @"C:\Archiv\Neu.pdf" }, await All(client, "*.pdf", @"C:\Archiv"));
            uint[] ids = server.Received.Select(r => r.Id).ToArray();
            Assert.Equal(2, ids.Length);
            Assert.NotEqual(ids[0] + 1, ids[1]);
        }

        /// <summary>
        /// Ein Everything im Testprozess: ein unsichtbares Fenster der Klasse <c>EVERYTHING_TASKBAR_NOTIFICATION</c> auf eigenem Thread, das Befehle
        /// mit 1 beantwortet und Suchen (<c>WM_COPYDATA</c>, QUERY2W) liest und wie Everything per <c>WM_COPYDATA</c> an das Antwortfenster
        /// zurückschickt – sofort im Aufruf oder später (nach dem Aufruf, über die Nachrichtenschleife).
        /// </summary>
        sealed class FakeEverythingWindow : IDisposable
        {
            public sealed record Query(uint ReplyHwnd, uint Id, uint Flags, uint Offset, uint Max, uint Request, string Search, int Bytes);

            const string ClassName = "EVERYTHING_TASKBAR_NOTIFICATION";
            const uint WM_DESTROY = 0x0002, WM_CLOSE = 0x0010, WM_COPYDATA = 0x004A, WM_USER = 0x0400, WM_LATER = 0x8000 + 7;

            /// <summary>Je Suche: die Antworten (Kennung, Bytes, später?).</summary>
            public required Func<Query, IEnumerable<(uint Id, byte[] Data, bool Later)>> Reply { get; init; }
            public ConcurrentQueue<Query> Received { get; } = new();

            readonly WndProc _proc;
            readonly Thread _thread;
            readonly ManualResetEventSlim _ready = new(false);
            readonly ConcurrentQueue<(IntPtr To, uint Id, byte[] Data)> _later = new();
            IntPtr _hwnd;

            public FakeEverythingWindow()
            {
                _proc = Proc;
                _thread = new Thread(Loop) { IsBackground = true, Name = "fake-everything" };
                _thread.Start();
                Assert.True(_ready.Wait(TimeSpan.FromSeconds(5)));
                Assert.NotEqual(IntPtr.Zero, _hwnd);
            }

            public static IntPtr Find() => FindWindowW(ClassName, null);

            void Loop()
            {
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                    hInstance = GetModuleHandleW(null),
                    lpszClassName = ClassName,
                };
                if (RegisterClassExW(ref wc) == 0)   // je Fenster neu (am Ende wieder abgemeldet)
                {
                    _ready.Set();
                    return;
                }
                _hwnd = CreateWindowExW(0, ClassName, "", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
                _ready.Set();
                while (GetMessageW(out MSG m, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref m);
                    DispatchMessageW(ref m);
                }
                UnregisterClassW(ClassName, wc.hInstance);
            }

            IntPtr Proc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
            {
                try
                {
                    switch (msg)
                    {
                        case WM_USER:
                            return 1;
                        case WM_COPYDATA:
                            var cds = Marshal.PtrToStructure<COPYDATASTRUCT>(lParam);
                            if ((long)cds.dwData != 18) return IntPtr.Zero;
                            var b = new byte[cds.cbData];
                            Marshal.Copy(cds.lpData, b, 0, b.Length);
                            string search = Encoding.Unicode.GetString(b, 28, b.Length - 30);
                            var q = new Query(BitConverter.ToUInt32(b, 0), BitConverter.ToUInt32(b, 4), BitConverter.ToUInt32(b, 8), BitConverter.ToUInt32(b, 12),
                                BitConverter.ToUInt32(b, 16), BitConverter.ToUInt32(b, 20), search, b.Length);
                            Received.Enqueue(q);
                            var to = (IntPtr)(long)q.ReplyHwnd;
                            foreach ((uint id, byte[] data, bool later) in Reply(q))
                            {
                                if (later)
                                {
                                    _later.Enqueue((to, id, data));
                                    PostMessageW(hwnd, WM_LATER, IntPtr.Zero, IntPtr.Zero);
                                }
                                else Send(to, id, data);
                            }
                            return 1;
                        case WM_LATER:
                            while (_later.TryDequeue(out var r)) Send(r.To, r.Id, r.Data);
                            return IntPtr.Zero;
                        case WM_CLOSE:
                            DestroyWindow(hwnd);
                            return IntPtr.Zero;
                        case WM_DESTROY:
                            PostQuitMessage(0);
                            return IntPtr.Zero;
                    }
                }
                catch (Exception)
                {
                    return IntPtr.Zero;   // nie eine Ausnahme in die Nachrichtenschleife
                }
                return DefWindowProcW(hwnd, msg, wParam, lParam);
            }

            void Send(IntPtr to, uint id, byte[] data)
            {
                GCHandle pin = GCHandle.Alloc(data, GCHandleType.Pinned);
                try
                {
                    var cds = new COPYDATASTRUCT { dwData = (IntPtr)id, cbData = (uint)data.Length, lpData = pin.AddrOfPinnedObject() };
                    SendMessageTimeoutW(to, WM_COPYDATA, _hwnd, ref cds, 2, 2000, out _);
                }
                finally
                {
                    pin.Free();
                }
            }

            public void Dispose()
            {
                PostMessageW(_hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                Assert.True(_thread.Join(TimeSpan.FromSeconds(5)));
            }

            delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

            [StructLayout(LayoutKind.Sequential)]
            struct COPYDATASTRUCT
            {
                public IntPtr dwData;
                public uint cbData;
                public IntPtr lpData;
            }

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            struct WNDCLASSEXW
            {
                public uint cbSize;
                public uint style;
                public IntPtr lpfnWndProc;
                public int cbClsExtra;
                public int cbWndExtra;
                public IntPtr hInstance;
                public IntPtr hIcon;
                public IntPtr hCursor;
                public IntPtr hbrBackground;
                public string? lpszMenuName;
                public string lpszClassName;
                public IntPtr hIconSm;
            }

            [StructLayout(LayoutKind.Sequential)]
            struct MSG
            {
                public IntPtr hwnd;
                public uint message;
                public IntPtr wParam;
                public IntPtr lParam;
                public uint time;
                public int ptX;
                public int ptY;
                public uint lPrivate;
            }

            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
            static extern IntPtr FindWindowW(string lpClassName, string? lpWindowName);
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
            static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
            static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int w, int h,
                IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
            [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            static extern bool UnregisterClassW(string className, IntPtr instance);
            [DllImport("user32.dll", ExactSpelling = true)]
            static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, ref COPYDATASTRUCT lParam, uint flags, uint timeout, out IntPtr result);
            [DllImport("user32.dll", ExactSpelling = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
            [DllImport("user32.dll", ExactSpelling = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            static extern bool DestroyWindow(IntPtr hWnd);
            [DllImport("user32.dll", ExactSpelling = true)]
            static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
            [DllImport("user32.dll", ExactSpelling = true)]
            static extern int GetMessageW(out MSG msg, IntPtr hWnd, uint min, uint max);
            [DllImport("user32.dll", ExactSpelling = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            static extern bool TranslateMessage(ref MSG msg);
            [DllImport("user32.dll", ExactSpelling = true)]
            static extern IntPtr DispatchMessageW(ref MSG msg);
            [DllImport("user32.dll", ExactSpelling = true)]
            static extern void PostQuitMessage(int exitCode);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
            static extern IntPtr GetModuleHandleW(string? moduleName);
        }
    }
}
