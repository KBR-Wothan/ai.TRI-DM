using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Platform.Windows;
using Xunit;

namespace Aitri.Pdf.Tests
{
    /// <summary>
    /// Die Seite von ai.TRI (<see cref="IsolatedPdfTools"/>): Endung und Größe ohne Hilfsprozess, Lesen über das Dateisystem von ai.TRI,
    /// Prüfung im Hilfsprozess aitri-pdftool (aus dem Ausgabeordner der Tests, das Testprojekt baut ihn über die Projektreferenz mit) bzw.
    /// in einem nachgebauten Prozess für Absturz, Grenzen und unpassende Antworten.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class IsolatedPdfToolsTests : IDisposable
    {
        const long MaxBytes = 100L << 20;
        const string Crashed = "Prüfung abgebrochen: das Prüfprogramm hat keine gültige Antwort gegeben";

        readonly string _dir = Path.Combine(Path.GetTempPath(), "aitri-pdftest-" + Guid.NewGuid().ToString("N"));

        public IsolatedPdfToolsTests() => Directory.CreateDirectory(_dir);

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        static CancellationToken Ct => TestContext.Current.CancellationToken;

        /// <summary>
        /// Minor 11: Was ai.TRI aus dem Arbeitsordner eines Hilfsprozesses liest (die Ziel-PDF, die Texte von Tesseract), darf keine Verknüpfung
        /// sein – sonst brächte ein übernommener Hilfsprozess ai.TRI dazu, eine Datei des Nutzers in den Transfer oder in den Text für die KI zu
        /// kopieren. Eine symbolische Verknüpfung wird abgewiesen (nicht gelesen), eine gewöhnliche Datei gelesen. Wo sich keine symbolische
        /// Verknüpfung anlegen lässt (ohne Entwicklermodus oder Recht), wird der Test übersprungen.
        /// </summary>
        [Fact]
        public void WorkFolderReads_RejectSymbolicLinks()
        {
            string work = Directory.CreateDirectory(Path.Combine(_dir, "arbeit")).FullName;
            string secret = Path.Combine(_dir, "Kontoauszug.txt");
            File.WriteAllText(secret, "IBAN DE02 1203 0000 0000 2020 51");
            string link = Path.Combine(work, PdfToolProtocol.TargetName);
            try
            {
                File.CreateSymbolicLink(link, secret);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Assert.Skip("Symbolische Verknüpfungen lassen sich hier nicht anlegen (Entwicklermodus oder Recht fehlt): " + e.Message);
            }
            Assert.Equal("IBAN DE02 1203 0000 0000 2020 51", File.ReadAllText(link));   // die Verknüpfung zeigt wirklich auf die Datei

            Assert.ThrowsAny<IOException>(() => IsolatedPdfTools.OpenWorkFile(link).Dispose());
            Assert.Null(IsolatedPdfTools.ReadSmallText(link, 1000));

            string plain = Path.Combine(work, "seite.txt");
            File.WriteAllText(plain, "Rechnung");
            Assert.Equal("Rechnung", IsolatedPdfTools.ReadSmallText(plain, 1000));
            using (FileStream s = IsolatedPdfTools.OpenWorkFile(plain)) Assert.Equal(8, s.Length);
        }

        string Write(string name, byte[] content)
        {
            string path = Path.Combine(_dir, name);
            File.WriteAllBytes(path, content);
            return path;
        }

        static IsolatedPdfTools Real(TimeSpan? timeLimit = null, Action<int>? started = null, IFileSystem? fs = null, long? memory = null)
            => new(new WinProcessLauncher(), fs ?? new WinFileSystem(), IsolatedPdfTools.ProgramIn(AppContext.BaseDirectory), "")
            {
                InspectTimeLimit = timeLimit ?? IsolatedPdfTools.DefaultInspectTimeLimit,
                Started = started,
                MemoryLimit = memory ?? IsolatedPdfTools.DefaultMemoryLimit,
            };

        static IsolatedPdfTools Faked(FakeLauncher launcher, IFileSystem fs, TimeSpan? timeLimit = null)
            => new(launcher, fs, "aitri-pdftool.exe", "") { InspectTimeLimit = timeLimit ?? IsolatedPdfTools.DefaultInspectTimeLimit };

        /// <summary>Eine gültige Antwort „angenommen, 1 Seite“.</summary>
        static byte[] OkAnswer()
            => PdfToolProtocol.InspectAnswer(new PdfInspection(PdfReason.None, 1, false, false, true, null, 0, "", [], 0));

        /// <summary>Der Hilfsprozess ist beendet – es bleibt keiner übrig.</summary>
        static void AssertGone(int pid)
        {
            Assert.NotEqual(0, pid);
            Process p;
            try { p = Process.GetProcessById(pid); }
            catch (ArgumentException) { return; }   // gibt es nicht mehr
            using (p)
            {
                // dieselbe Nummer kann inzwischen ein anderer Prozess haben
                if (p.HasExited || p.ProcessName != IsolatedPdfTools.ProgramName) return;
                Assert.Fail($"Hilfsprozess {pid} läuft noch");
            }
        }

        // ---------- ohne Hilfsprozess ----------

        [Fact]
        public async Task TooManyBytes_TooLarge_NotOpened()
        {
            var fs = new MemoryFs();
            string path = Path.Combine("C:" + Path.DirectorySeparatorChar, "Eingang", "gross.pdf");
            fs.Add(path, MaxBytes + 1);   // nur eine Größe: Lesen wäre ein Fehler
            var launcher = new FakeLauncher(() => throw new InvalidOperationException("kein Hilfsprozess"));

            PdfCheck c = await Faked(launcher, fs).InspectAsync(path, MaxBytes, 200, Ct);

            Assert.Equal(PdfVerdict.TooLarge, c.Verdict);
            string size = Format.Size(MaxBytes + 1, CultureInfo.CurrentCulture), max = Format.Size(MaxBytes, CultureInfo.CurrentCulture);
            Assert.Equal($"{size} (höchstens {max})", c.Detail);
            Assert.Equal(0, fs.Reads);
            Assert.Empty(launcher.Starts);
        }

        [Fact]
        public async Task WrongExtension_NotPdf_NotRead()
        {
            var fs = new MemoryFs();
            string path = Path.Combine("C:" + Path.DirectorySeparatorChar, "Eingang", "rechnung.txt");
            fs.Add(path, TestPdfs.Text(1));
            var launcher = new FakeLauncher(() => throw new InvalidOperationException("kein Hilfsprozess"));

            PdfCheck c = await Faked(launcher, fs).InspectAsync(path, MaxBytes, 200, Ct);

            Assert.Equal(new PdfCheck(PdfVerdict.NotPdf, "die Endung ist nicht .pdf", 0, false, false, false, null), c);
            Assert.Equal(0, fs.Reads);
            Assert.Empty(launcher.Starts);
            // Endung ohne Beachtung der Groß-/Kleinschreibung
            fs.Add(path + ".PDF", TestPdfs.Text(1));
            var ok = new FakeLauncher(() => new FakeProcess(OkAnswer()));
            Assert.Equal(PdfVerdict.Ok, (await Faked(ok, fs).InspectAsync(path + ".PDF", MaxBytes, 200, Ct)).Verdict);
        }

        [Fact]
        public async Task Missing_FsException_NoHelper()
        {
            var launcher = new FakeLauncher(() => throw new InvalidOperationException("kein Hilfsprozess"));
            string path = Path.Combine(_dir, "fehlt.pdf");

            var e = await Assert.ThrowsAsync<FsException>(() => Faked(launcher, new WinFileSystem()).InspectAsync(path, MaxBytes, 200, Ct));

            Assert.Equal(FsError.NotFound, e.Error);
            Assert.Equal(path, e.Path);
            Assert.Empty(launcher.Starts);
        }

        // ---------- der Auftrag ----------

        [Fact]
        public async Task Isolated_RequestCarriesBytes_NoPath()
        {
            var fs = new MemoryFs();
            string path = Path.Combine("C:" + Path.DirectorySeparatorChar, "Belege", "Eingang", "scan-0815.pdf");
            byte[] pdf = TestPdfs.Scan(1);
            fs.Add(path, pdf);
            var launcher = new FakeLauncher(() => new FakeProcess(OkAnswer()));

            PdfCheck c = await Faked(launcher, fs).InspectAsync(path, MaxBytes, 200, Ct);

            Assert.Equal(PdfVerdict.Ok, c.Verdict);
            var (program, arguments, limits) = Assert.Single(launcher.Starts);
            Assert.Equal("aitri-pdftool.exe", program);
            Assert.Empty(arguments);
            // abgeschottet, Zeitgrenze im Launcher, ohne Arbeitsordner (die PDF kommt als Bytes)
            Assert.Equal(new ProcessLimits(IsolatedPdfTools.DefaultMemoryLimit, IsolatedPdfTools.DefaultInspectTimeLimit, Sandboxed: true, WorkDir: null, LowPriority: true),
                limits);
            byte[] request = Assert.Single(launcher.Processes).Received.ToArray();
            Assert.True(Contains(request, pdf), "die Bytes der PDF stehen im Auftrag");
            foreach (string s in new[] { path, "scan-0815", "Eingang" })
            {
                Assert.False(Contains(request, Encoding.UTF8.GetBytes(s)), $"„{s}“ (UTF-8) im Auftrag");
                Assert.False(Contains(request, Encoding.Unicode.GetBytes(s)), $"„{s}“ (UTF-16) im Auftrag");
            }
            Assert.Equal(1, fs.Reads);
        }

        static bool Contains(byte[] haystack, byte[] needle) => haystack.AsSpan().IndexOf(needle) >= 0;

        [Fact]
        public async Task Isolated_LongPathOnFakeFs_ReadByCaller()
        {
            // ein Pfad weit über 260 Zeichen, den es nur im Dateisystem von ai.TRI gibt: der Hilfsprozess könnte ihn nicht öffnen
            var fs = new MemoryFs();
            string path = Path.Combine([("C:" + Path.DirectorySeparatorChar), .. Enumerable.Repeat("Unterordner mit einem langen Namen", 12), "beleg.pdf"]);
            Assert.True(path.Length > 400);
            fs.Add(path, TestPdfs.Text(2));
            int pid = 0;

            PdfCheck c = await Real(started: p => pid = p, fs: fs).InspectAsync(path, MaxBytes, 200, Ct);

            Assert.Equal(new PdfCheck(PdfVerdict.Ok, "", 2, false, false, true, null), c);
            Assert.Equal(1, fs.Reads);
            AssertGone(pid);
        }

        // ---------- derselbe Befund wie im eigenen Prozess ----------

        public static IEnumerable<object[]> CaseNames => TestPdfs.Cases.Keys.Select(k => new object[] { k });

        [Theory]
        [MemberData(nameof(CaseNames))]
        public async Task Isolated_SameVerdictsAsInProcess(string name)
        {
            (Func<byte[]> build, int maxPages) = TestPdfs.Cases[name];
            byte[] pdf = build();
            string path = Write(name + ".pdf", pdf);

            PdfCheck inside = PdfInspector.Inspect(pdf, maxPages, Ct).ToCheck(maxPages);
            PdfCheck outside = await Real().InspectAsync(path, MaxBytes, maxPages, Ct);

            Assert.Equal(inside, outside);
        }

        // ---------- Absturz, Grenzen, Abbruch ----------

        /// <summary>
        /// Absturz, Speichergrenze und Zeitgrenze: je im nachgebauten Prozess und im echten Hilfsprozess mit einer Datei, die ihn dahin bringt
        /// (100.000 geschachtelte Listen → Stapelüberlauf in PDFsharp; 800.000 Objekte bei 256 MB; 200 aufwendige Seiten bei 1 s). Die Datei
        /// gilt als beschädigt, es bleibt kein Prozess übrig, und der nächste Hilfsprozess prüft wie gewohnt.
        /// </summary>
        [Theory]
        [InlineData("absturz", false)]
        [InlineData("speicher", false)]
        [InlineData("zeit", false)]
        [InlineData("absturz", true)]
        [InlineData("speicher", true)]
        [InlineData("zeit", true)]
        public async Task Isolated_CrashMemoryOrTimeout_Damaged(string kind, bool real)
        {
            long memory = real ? 256L << 20 : IsolatedPdfTools.DefaultMemoryLimit;
            TimeSpan timeLimit = kind != "zeit" ? IsolatedPdfTools.DefaultInspectTimeLimit : real ? TimeSpan.FromSeconds(1) : TimeSpan.FromMilliseconds(300);
            string expected = kind switch
            {
                "absturz" => Crashed,
                "speicher" => $"Prüfung abgebrochen: braucht zu viel Speicher (über {Format.Size(memory, CultureInfo.CurrentCulture)})",
                _ => "Prüfung abgebrochen: dauert zu lange (über 1 s)",
            };
            var sw = Stopwatch.StartNew();
            PdfCheck c;
            if (real)
            {
                string path = Write(kind + ".pdf", kind switch
                {
                    "absturz" => TestPdfs.DeepNesting(100_000),
                    "speicher" => TestPdfs.ManyObjects(800_000),
                    _ => TestPdfs.Heavy(200, 60_000),
                });
                int pid = 0;
                c = await Real(timeLimit, p => pid = p, memory: memory).InspectAsync(path, MaxBytes, 200, Ct);
                AssertGone(pid);
                Assert.Equal(PdfVerdict.Ok, (await Real().InspectAsync(Write("danach.pdf", TestPdfs.Text(1)), MaxBytes, 200, Ct)).Verdict);
            }
            else
            {
                var fs = new MemoryFs();
                string path = Path.Combine("C:" + Path.DirectorySeparatorChar, "Eingang", "scan.pdf");
                fs.Add(path, TestPdfs.Text(1));
                var launcher = new FakeLauncher(() => kind switch
                {
                    "absturz" => new FakeProcess([]),
                    "speicher" => new FakeProcess([], memoryLimitHit: true),
                    _ => new FakeProcess(null),   // hängt, bis die Zeitgrenze ihn beendet
                });
                c = await Faked(launcher, fs, timeLimit).InspectAsync(path, MaxBytes, 200, Ct);
                Assert.Equal(kind == "zeit", Assert.Single(launcher.Processes).Killed);
            }

            Assert.Equal(new PdfCheck(PdfVerdict.Damaged, expected, 0, false, false, false, null), c);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30), $"{sw.Elapsed.TotalSeconds:F1} s");
        }

        [Fact]
        public async Task Isolated_Scan200Pages_WellWithinTimeLimit()
        {
            // 200 Scanseiten (A4, 300 dpi): PDFium lädt die Datei einmal und stellt alle Seiten nacheinander dar
            string path = Write("scan200.pdf", TestPdfs.ScanSharedImage(200));
            var sw = Stopwatch.StartNew();

            PdfCheck c = await Real().InspectAsync(path, MaxBytes, 200, Ct);

            sw.Stop();
            TestContext.Current.TestOutputHelper?.WriteLine($"200 Seiten in {sw.ElapsedMilliseconds} ms");
            Assert.Equal(new PdfCheck(PdfVerdict.Ok, "", 200, false, false, false, null), c);
            Assert.True(sw.Elapsed < IsolatedPdfTools.DefaultInspectTimeLimit / 3, $"{sw.Elapsed.TotalSeconds:F1} s");
        }

        [Fact]
        public async Task Isolated_Cancel_KillsProcess()
        {
            string path = Write("aufwendig.pdf", TestPdfs.Heavy(200, 60_000));
            var started = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var cts = new CancellationTokenSource();
            Task<PdfCheck> inspect = Real(started: p => started.TrySetResult(p)).InspectAsync(path, MaxBytes, 200, cts.Token);
            int pid = await started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            await Task.Delay(500, Ct);   // der Hilfsprozess arbeitet schon an der Datei
            var sw = Stopwatch.StartNew();

            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => inspect);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"{sw.Elapsed.TotalSeconds:F1} s");
            AssertGone(pid);
        }

        [Fact]
        public async Task Isolated_ProgramMissing_UnavailableException()
        {
            // eine Unterart von FsException: für den Belegeingang „Werkzeug nicht verfügbar“ – die Datei bleibt, kein Fehlversuch
            var tools = new IsolatedPdfTools(new WinProcessLauncher(), new WinFileSystem(), Path.Combine(_dir, "aitri-pdftool.exe"), "");
            string path = Write("scan.pdf", TestPdfs.Scan(1));

            var e = await Assert.ThrowsAsync<PdfToolsUnavailableException>(() => tools.InspectAsync(path, MaxBytes, 200, Ct));

            Assert.Equal(FsError.Other, e.Error);
            Assert.Equal(path, e.Path);
            Assert.StartsWith("Das Programm zur PDF-Prüfung (aitri-pdftool) lässt sich nicht starten:", e.Message);
        }

        [Fact]
        public async Task Isolated_ToolIncomplete_UnavailableException()
        {
            // der Hilfsprozess meldet, dass ihm eine Bibliothek fehlt: die Datei ist nicht schuld, sie bleibt liegen
            var fs = new MemoryFs();
            string path = Path.Combine("C:" + Path.DirectorySeparatorChar, "Eingang", "scan.pdf");
            fs.Add(path, TestPdfs.Text(1));
            var launcher = new FakeLauncher(() => new FakeProcess(PdfToolProtocol.UnavailableAnswer(PdfToolProtocol.Inspect, "pdfium")));

            var e = await Assert.ThrowsAsync<PdfToolsUnavailableException>(() => Faked(launcher, fs).InspectAsync(path, MaxBytes, 200, Ct));

            Assert.Equal("Das Programm zur PDF-Prüfung (aitri-pdftool) ist unvollständig: pdfium fehlt.", e.Message);
        }

        [Fact]
        public async Task Isolated_TruncatedAnswer_Damaged()
        {
            var fs = new MemoryFs();
            string path = Path.Combine("C:" + Path.DirectorySeparatorChar, "Eingang", "scan.pdf");
            fs.Add(path, TestPdfs.Text(1));
            byte[] full = OkAnswer();

            foreach (int cut in new[] { 0, 1, 5, full.Length / 2, full.Length - 1 })
            {
                var launcher = new FakeLauncher(() => new FakeProcess(full[..cut]));
                PdfCheck c = await Faked(launcher, fs).InspectAsync(path, MaxBytes, 200, Ct);
                Assert.Equal(new PdfCheck(PdfVerdict.Damaged, Crashed, 0, false, false, false, null), c);
            }
            // vollständig: angenommen
            var whole = new FakeLauncher(() => new FakeProcess(full));
            Assert.Equal(PdfVerdict.Ok, (await Faked(whole, fs).InspectAsync(path, MaxBytes, 200, Ct)).Verdict);
        }

        // ---------- Protokoll ----------

        [Fact]
        public void Protocol_RoundTrip_IncompleteOrUnfittingRejected()
        {
            var inspection = new PdfInspection(PdfReason.ActiveContent, 3, true, true, false, null, 0, "",
                [new(PdfActiveKind.JavaScript), new(PdfActiveKind.Media, "RichMedia"), new(PdfActiveKind.Unchecked, "/JS"),
                    new(PdfActiveKind.EmbeddedFile, "Grüße 😀.xml", PdfInvoiceRejection.NotReadable)], 1);
            byte[] full = PdfToolProtocol.InspectAnswer(inspection);

            PdfInspection back = PdfToolProtocol.ReadInspectAnswer(full);
            Assert.Equal(inspection.ToCheck(200), back.ToCheck(200));
            Assert.Equal(inspection.Active, back.Active);

            // abgeschnitten (Absturz beim Schreiben): nie gültig
            for (int cut = 0; cut < full.Length; cut++)
                Assert.Throws<InvalidDataException>(() => PdfToolProtocol.ReadInspectAnswer(full[..cut]));
            // Widersprüche: aktive Inhalte ohne Eintrag, nicht darstellbare Seite ohne Nummer, Rechnung trotz Ablehnung, Text ohne Annahme
            foreach (PdfInspection bad in new[]
            {
                inspection with { Active = [] },
                new PdfInspection(PdfReason.PageNotRenderable, 3, false, false, false, null, 0, "", [], 0),
                new PdfInspection(PdfReason.PageNotRenderable, 3, false, false, false, null, 4, "", [], 0),
                new PdfInspection(PdfReason.TooManyPages, 300, false, false, false, "factur-x.xml", 0, "", [], 0),
                new PdfInspection(PdfReason.OpenFailed, 0, false, false, true, null, 0, "kaputt", [], 0),
                new PdfInspection(PdfReason.None, 0, false, false, false, null, 0, "", [], 0),
                inspection with { Active = [new(PdfActiveKind.Media)] },
                inspection with { Active = [new(PdfActiveKind.JavaScript, "x")] },
                inspection with { Active = [new(PdfActiveKind.Unchecked, "/JS", PdfInvoiceRejection.TooLarge)] },
            })
            {
                Assert.Throws<InvalidDataException>(() => PdfToolProtocol.ReadInspectAnswer(PdfToolProtocol.InspectAnswer(bad)));
            }
            // unbekannter Grund
            byte[] unknown = (byte[])full.Clone();
            unknown[7] = 99;
            Assert.Throws<InvalidDataException>(() => PdfToolProtocol.ReadInspectAnswer(unknown));
        }

        [Fact]
        public void Protocol_RequestRoundTrip()
        {
            byte[] pdf = TestPdfs.Text(1);
            var request = new MemoryStream();
            foreach (ReadOnlyMemory<byte> part in PdfToolProtocol.InspectRequest(pdf, 7)) request.Write(part.Span);
            request.Position = 0;

            PdfToolProtocol.Request back = PdfToolProtocol.ReadRequest(request);

            Assert.Equal(PdfToolProtocol.Inspect, back.Command);
            Assert.Equal(7, back.MaxPages);
            Assert.Equal(pdf, back.Pdf);
            byte[] all = request.ToArray();
            Assert.Throws<EndOfStreamException>(() => PdfToolProtocol.ReadRequest(new MemoryStream(all[..^1])));
        }
    }
}
