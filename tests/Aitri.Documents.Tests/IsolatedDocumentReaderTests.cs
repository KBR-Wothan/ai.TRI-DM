using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Platform.Windows;
using DocumentFormat.OpenXml.Packaging;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace Aitri.Documents.Tests
{
    /// <summary>
    /// Lesen in einem eigenen Prozess: <see cref="IsolatedDocumentReader"/> mit aitri-docreader.exe aus dem Ausgabeordner der Tests (das
    /// Testprojekt baut ihn über die Projektreferenz mit). Dieselbe Testklasse wie die übrigen Lesetests, also nie parallel zu den
    /// Speichermessungen.
    /// </summary>
    public sealed partial class DocumentReaderTests
    {
        const string Unreadable = "Die Datei lässt sich nicht lesen: zu groß, zu aufwendig oder beschädigt.";

        static IsolatedDocumentReader Isolated(TimeSpan? timeLimit = null, Action<int>? started = null)
            => new(new WinProcessLauncher(), IsolatedDocumentReader.ProgramIn(AppContext.BaseDirectory))
            {
                TimeLimit = timeLimit ?? IsolatedDocumentReader.DefaultTimeLimit,
                Started = started,
            };

        static Task<DocumentContent> ReadIsolated(IsolatedDocumentReader reader, string path, int maxPages = 5, bool images = true,
            CancellationToken? ct = null)
            => reader.ReadAsync(path, maxPages, IDocumentReader.DefaultMaxChars, images, ct ?? TestContext.Current.CancellationToken);

        /// <summary>Der Leseprozess ist beendet – es bleibt keiner übrig.</summary>
        static void AssertGone(int pid)
        {
            Assert.NotEqual(0, pid);
            Process p;
            try { p = Process.GetProcessById(pid); }
            catch (ArgumentException) { return; }   // gibt es nicht mehr
            using (p)
            {
                // dieselbe Nummer kann inzwischen ein anderer Prozess haben
                if (p.HasExited || p.ProcessName != IsolatedDocumentReader.ProgramName) return;
                Assert.Fail($"Leseprozess {pid} läuft noch");
            }
        }

        [Fact]
        public async Task Isolated_StackOverflowPdf_ClearError_ProcessLives()
        {
            // 400 Byte: ein Namensbaum, der sich selbst enthält – PdfPig läuft in einen Stapelüberlauf, der jeden Prozess beendet
            string path = Write("sprungziele.pdf", TestPdfs.DestsCycle());
            int pid = 0;

            var e = await Assert.ThrowsAsync<FsException>(() => ReadIsolated(Isolated(started: p => pid = p), path));

            Assert.Equal(FsError.Other, e.Error);
            Assert.Equal(path, e.Path);
            Assert.Equal(Unreadable, e.Message);
            AssertGone(pid);
            // dieser Prozess lebt, der nächste Leseprozess liest wie gewohnt
            string txt = Write("danach.txt", Encoding.UTF8.GetBytes("Grüße aus Köln"));
            Assert.Equal("Grüße aus Köln", (await ReadIsolated(Isolated(), txt)).Text);
        }

        [Fact]
        public async Task Isolated_MemoryBomb_StoppedAtLimit()
        {
            // 265 KB: 3.000 Seitenknoten im Kreis – PdfPig legt den Baum ohne Ende an (im eigenen Prozess über 3 GB in Sekunden)
            string path = Write("kreis.pdf", TestPdfs.PageTreeCycle(3000));
            int pid = 0;
            var sw = Stopwatch.StartNew();

            var e = await Assert.ThrowsAsync<FsException>(() => ReadIsolated(Isolated(started: p => pid = p), path));

            sw.Stop();
            TestContext.Current.TestOutputHelper?.WriteLine($"Speichergrenze nach {sw.ElapsedMilliseconds} ms");
            string limit = Format.Size(IsolatedDocumentReader.DefaultMemoryLimit, CultureInfo.CurrentCulture);
            Assert.Equal($"Die Datei lässt sich nicht lesen: das Lesen braucht zu viel Speicher (über {limit}).", e.Message);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30), $"{sw.Elapsed.TotalSeconds:F1} s");
            AssertGone(pid);
        }

        [Fact]
        public async Task Isolated_TimeLimit_StopsLongWork()
        {
            // fünf Seiten mit je 1,9 MB Pfaden (unter dem Budget einer Seite, aber Sekunden je Seite): Zeitgrenze hier 1 s
            string path = Write("aufwendig.pdf", TestPdfs.HeavyPages(5, 1_900_000));
            int pid = 0;
            var sw = Stopwatch.StartNew();

            var e = await Assert.ThrowsAsync<FsException>(() => ReadIsolated(Isolated(TimeSpan.FromSeconds(1), p => pid = p), path));

            sw.Stop();
            Assert.Equal("Die Datei lässt sich nicht lesen: das Lesen dauert zu lange (über 1 s).", e.Message);
            Assert.InRange(sw.Elapsed, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10));
            AssertGone(pid);
        }

        [Fact]
        public async Task Isolated_Cancel_EndsProcess()
        {
            string path = Write("aufwendig.pdf", TestPdfs.HeavyPages(5, 1_900_000));
            var started = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var cts = new CancellationTokenSource();
            Task<DocumentContent> read = ReadIsolated(Isolated(started: p => started.TrySetResult(p)), path, ct: cts.Token);
            int pid = await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await Task.Delay(500, TestContext.Current.CancellationToken);   // der Leseprozess arbeitet schon an der Datei
            var sw = Stopwatch.StartNew();

            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"{sw.Elapsed.TotalSeconds:F1} s");
            AssertGone(pid);
        }

        [Fact]
        public async Task Isolated_SameResultAsInProcess()
        {
            var builder = new PdfDocumentBuilder();
            var font = builder.AddStandard14Font(Standard14Font.Helvetica);
            for (int i = 1; i <= 3; i++)
                builder.AddPage(PageSize.A4).AddText($"Seite {i}: Rechnung der Muster GmbH vom 3. Mai 2026 ueber {i}00 Euro", 12, new PdfPoint(40, 780), font);
            string text = Write("text.pdf", builder.Build());

            var scanBuilder = new PdfDocumentBuilder();
            byte[] scan = Png(400, 560, (canvas, w, h) => canvas.DrawRect(0, 0, w, h / 4f, Black));
            for (int i = 0; i < 3; i++) scanBuilder.AddPage(PageSize.A4).AddPng(scan, new PdfRectangle(0, 0, 595, 842));
            string scanned = Write("scan.pdf", scanBuilder.Build());

            string docx = P("brief.docx");
            using (var doc = WordprocessingDocument.Create(docx, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
            {
                MainDocumentPart main = doc.AddMainDocumentPart();
                main.Document = new W.Document(new W.Body(
                    new W.Paragraph(new W.Run(new W.Text("Kündigung des Vertrags 4711"))),
                    new W.Paragraph(new W.Run(new W.Text("Mit freundlichen Grüßen")))));
            }
            string txt = Write("notiz.txt", Encoding.UTF8.GetBytes("Grüße aus Köln – Straße, Maß und Fuß"));
            string png = Write("breit.png", Png(4000, 1000, (c, w, h) => c.DrawRect(0, 0, w / 2f, h, Black)));
            string jpg = Write("foto.jpg", Jpeg(Bitmap(1000, 3000, (c, w, h) => c.DrawRect(0, 0, w, h / 2f, Black))));

            foreach (string path in new[] { text, scanned, docx, txt, png, jpg })
            {
                foreach (bool images in new[] { true, false })
                {
                    DocumentContent inside = await Read(path, maxPages: 2, images: images);
                    DocumentContent outside = await ReadIsolated(Isolated(), path, maxPages: 2, images: images);

                    string what = $"{Path.GetFileName(path)}, Bilder {images}";
                    Assert.True(inside.Text == outside.Text, what);
                    Assert.True(inside.PagesTotal == outside.PagesTotal, what);
                    Assert.True(inside.TextLayerMissing == outside.TextLayerMissing, what);
                    Assert.True(inside.PageImages.Count == outside.PageImages.Count, what);
                    for (int i = 0; i < inside.PageImages.Count; i++) Assert.True(inside.PageImages[i].SequenceEqual(outside.PageImages[i]), what);
                }
            }
            // wirklich gelesen (nicht zweimal leer)
            Assert.Contains("Seite 2: Rechnung der Muster GmbH", (await ReadIsolated(Isolated(), text)).Text);
            Assert.Equal(2, (await ReadIsolated(Isolated(), scanned)).PageImages.Count);
        }

        [Fact]
        public async Task Isolated_ErrorsAsInProcess()
        {
            var cases = new List<string>
            {
                Write("kennwort.pdf", TestPdfs.Encrypted("geheim")),
                Write("kaputt.pdf", Enumerable.Range(0, 4000).Select(i => (byte)(i * 7919 % 251)).ToArray()),
                Write("kaputt.docx", Encoding.ASCII.GetBytes("kein Zip")),
                P("fehlt.pdf"),
            };
            foreach (string path in cases)
            {
                FsException inside = await Assert.ThrowsAsync<FsException>(() => Read(path));
                FsException outside = await Assert.ThrowsAsync<FsException>(() => ReadIsolated(Isolated(), path));
                Assert.Equal(inside.Error, outside.Error);
                Assert.Equal(inside.Message, outside.Message);
                Assert.Equal(path, outside.Path);
            }

            // gesperrt (vom Leseprozess aus): wie im Dateisystem
            string locked = Write("gesperrt.txt", Encoding.UTF8.GetBytes("Inhalt"));
            using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.Equal(FsError.InUse, (await Assert.ThrowsAsync<FsException>(() => ReadIsolated(Isolated(), locked))).Error);

            // unbekannter Typ und Bild ohne Wunsch nach Bildern: ohne Leseprozess, wie im Prozess
            int pid = 0;
            string zip = Write("archiv.zip", new byte[10]);
            Assert.Equal((await Assert.ThrowsAsync<FsException>(() => Read(zip))).Message,
                (await Assert.ThrowsAsync<FsException>(() => ReadIsolated(Isolated(started: p => pid = p), zip))).Message);
            DocumentContent image = await ReadIsolated(Isolated(started: p => pid = p), P("gibt-es-nicht.png"), images: false);
            Assert.True(image.TextLayerMissing);
            Assert.Empty(image.PageImages);
            Assert.Equal(0, pid);
        }

        [Fact]
        public async Task Isolated_ProgramMissing_ClearError()
        {
            var reader = new IsolatedDocumentReader(new WinProcessLauncher(), Path.Combine(_dir, "aitri-docreader.exe"));
            string path = Write("notiz.txt", Encoding.UTF8.GetBytes("Inhalt"));

            var e = await Assert.ThrowsAsync<FsException>(() => ReadIsolated(reader, path));

            Assert.Equal(FsError.Other, e.Error);
            Assert.StartsWith("Das Programm zum Lesen von Dokumenten (aitri-docreader) lässt sich nicht starten:", e.Message);
        }

        [Fact]
        public void Protocol_AnswerRoundTrip_IncompleteRejected()
        {
            var content = new DocumentContent("Grüße 😀", [new byte[] { 1, 2, 3 }], 7, true);
            DocumentContent back = DocReaderProtocol.ReadAnswer(DocReaderProtocol.Success(content), "x.pdf", 100);
            Assert.Equal(content.Text, back.Text);
            Assert.Equal(7, back.PagesTotal);
            Assert.True(back.TextLayerMissing);
            Assert.Equal(new byte[] { 1, 2, 3 }, Assert.Single(back.PageImages));

            var e = Assert.Throws<FsException>(() => DocReaderProtocol.ReadAnswer(DocReaderProtocol.Failure(FsError.InUse, "gesperrt"), "x.pdf", 100));
            Assert.Equal(FsError.InUse, e.Error);
            Assert.Equal("gesperrt", e.Message);
            Assert.Equal("x.pdf", e.Path);

            // abgeschnitten (Absturz beim Schreiben), mehr Text als verlangt, leer: keine gültige Antwort
            byte[] full = DocReaderProtocol.Success(content);
            for (int cut = 0; cut < full.Length; cut++)
                Assert.Throws<InvalidDataException>(() => DocReaderProtocol.ReadAnswer(full[..cut], "x.pdf", 100));
            Assert.Throws<InvalidDataException>(() => DocReaderProtocol.ReadAnswer(full, "x.pdf", 3));
        }
    }
}
