using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

        sealed class FakeIpc : IEverythingIpc
        {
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
            Assert.Equal(new[] { "\"C:\\Archiv\\\" wfn:\"Neue Rechnung*.pdf\"", "\"C:\\Alte Akten\\\" wfn:\"Neue Rechnung*.pdf\"" },
                ipc.Queries.Select(q => q.Search));
            Assert.All(ipc.Queries, q => Assert.Equal(0u, q.Flags));                      // ohne Groß/Klein, kein regulärer Ausdruck
            Assert.All(ipc.Queries, q => Assert.Equal(EverythingClient.RequestFullPath, q.Request));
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

        public static TheoryData<string> Malformed => ["kurz", "zuViele", "versatzAusserhalb", "ohneNull", "ohnePfad", "zuLang", "mehrAlsVerlangt", "leer"];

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
        }

        /// <summary>
        /// Covers: nur, wenn Everything das Laufwerk erfasst und den Ordner selbst kennt (in Everything ausgeschlossen → nein); Netzpfade nie;
        /// das Laufwerk allein genügt für seine Wurzel.
        /// </summary>
        [Fact]
        public void Everything_Covers_DriveIndexedAndFolderKnown()
        {
            var ipc = new FakeIpc
            {
                Command = (cmd, param) => cmd == EverythingClient.IsNtfsDriveIndexed ? (param == 2 ? 1u : 0u) : 1u,
                Answer = (search, _, _) => search.Contains("wfn:\"Archiv\"", StringComparison.OrdinalIgnoreCase) ? List2(2, 0, @"C:\Alt\Archiv", @"C:\Archiv") : List2(0, 0),
            };
            var ev = new EverythingClient(ipc, Short);
            Assert.True(ev.Covers(@"C:\Archiv"));
            Assert.True(ev.Covers(@"c:\archiv\"));
            Assert.Contains(ipc.Queries, q => q.Search == "folder: \"C:\\\" wfn:\"Archiv\"");
            Assert.True(ev.Covers(@"C:\"));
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
    }
}
