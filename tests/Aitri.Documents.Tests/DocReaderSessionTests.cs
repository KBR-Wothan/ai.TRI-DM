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
    /// Text für den Index (Stand 4): <see cref="DocumentReader.ReadIndexTextAsync(Stream, string, CancellationToken)"/> liefert den Text je
    /// Seite, <see cref="DocReaderSession"/> liest viele Dateien in einem Leseprozess (Protokoll v3: Antworten mit Längenrahmen). Dieselbe
    /// Testklasse wie die übrigen Lesetests, also nie parallel zu den Speichermessungen.
    /// </summary>
    public sealed partial class DocumentReaderTests
    {
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        static string MemoryReason => $"Das Lesen braucht zu viel Speicher (über {Format.Size(IsolatedDocumentReader.DefaultMemoryLimit, CultureInfo.CurrentCulture)}).";

        const string Corrupt = "Die Datei ist beschädigt oder hat nicht das Format, das ihre Endung erwarten lässt.";

        DocReaderSession Session(IProcessLauncher? launcher = null) => new(launcher ?? new WinProcessLauncher(), _fs, Program);

        /// <summary>Wie der Leseprozess nach dem Laden durch ai.TRI: Text für den Index im Prozess.</summary>
        async Task<IndexText> ReadIndex(string path, int maxPages = IndexLimits.MaxPages, int maxChars = IndexLimits.MaxChars)
        {
            byte[] content = IsolatedDocumentReader.Load(_fs, path, maxChars, Ct);
            return await _reader.ReadIndexTextAsync(new MemoryStream(content), path, maxPages, maxChars, Ct);
        }

        static byte[] TextPdf(int pages, Func<int, string> text)
        {
            var b = new PdfDocumentBuilder();
            var font = b.AddStandard14Font(Standard14Font.Helvetica);
            for (int i = 1; i <= pages; i++) b.AddPage(PageSize.A4).AddText(text(i), 12, new PdfPoint(40, 780), font);
            return b.Build();
        }

        static string Invoice(int page) => $"Seite {page}: Rechnung der Muster GmbH vom 3. Mai 2026 ueber {page}00 Euro";

        string Docx(string name, params string[] paragraphs)
        {
            string path = P(name);
            using (var doc = WordprocessingDocument.Create(path, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
                doc.AddMainDocumentPart().Document = new W.Document(new W.Body(paragraphs.Select(p => new W.Paragraph(new W.Run(new W.Text(p))))));
            return path;
        }

        string Txt(string name, string text) => Write(name, Encoding.UTF8.GetBytes(text));

        static async Task SendAsync(ILimitedProcess p, DocReaderProtocol.Request request)
        {
            foreach (ReadOnlyMemory<byte> part in DocReaderProtocol.WriteRequest(request)) await p.Input.WriteAsync(part, Ct);
            await p.Input.FlushAsync(Ct);
        }

        // ---------- Protokoll v3 ----------

        /// <summary>Zwei Anfragen (Inhalt für die KI, Text für den Index) an einen Leseprozess: zwei Antworten in Rahmen, dann Exit 0.</summary>
        [Fact]
        public async Task Protocol_V3_TwoRequestsOneProcess_TwoAnswers()
        {
            string root = P("temp");
            Directory.CreateDirectory(root);
            var launcher = new RecordingLauncher(new WinProcessLauncher(root));
            string work = ((IProcessLauncher)launcher).CreateWorkDir();
            try
            {
                using ILimitedProcess p = ((IProcessLauncher)launcher).Start(Program, [],
                    new ProcessLimits(IsolatedDocumentReader.DefaultMemoryLimit, TimeSpan.FromSeconds(60), WorkDir: work));

                await SendAsync(p, new DocReaderProtocol.Request(Encoding.UTF8.GetBytes("Grüße aus Köln"), "notiz.txt", 5, 1000, false, L.Current));
                await SendAsync(p, new DocReaderProtocol.Request(TextPdf(2, Invoice), "rechnung.pdf", IndexLimits.MaxPages, IndexLimits.MaxChars, false,
                    L.Current, DocReaderProtocol.RequestKind.IndexText));
                byte[] first = await DocReaderProtocol.ReadFrameAsync(p.Output, DocReaderProtocol.MaxAnswerBytes(1000)).WaitAsync(TimeSpan.FromSeconds(30), Ct);
                byte[] second = await DocReaderProtocol.ReadFrameAsync(p.Output, DocReaderProtocol.MaxIndexAnswerBytes).WaitAsync(TimeSpan.FromSeconds(30), Ct);
                p.Input.Dispose();
                int exit = await p.WaitForExitAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);

                Assert.Equal("Grüße aus Köln", DocReaderProtocol.ReadAnswer(first, "notiz.txt", 1000).Text);
                IndexText index = DocReaderProtocol.ReadIndexAnswer(second);
                Assert.Equal(TextState.Indexed, index.State);
                Assert.True(index.Paged);
                Assert.Equal(2, index.Pages.Count);
                Assert.Contains("Seite 1: Rechnung der Muster GmbH", index.Pages[0]);
                Assert.Contains("Seite 2: Rechnung der Muster GmbH", index.Pages[1]);
                Assert.Equal(0, exit);
                Assert.Single(launcher.Starts);
            }
            finally
            {
                WorkDirs.Delete(work);
            }
        }

        [Fact]
        public async Task Protocol_FramedAnswer_Truncated_Invalid()
        {
            var text = new IndexText(["Seite eins", "", "Grüße 😀"], true, true, TextState.Indexed, null);
            byte[] body = DocReaderProtocol.IndexAnswer(text);
            var framed = new MemoryStream();
            await DocReaderProtocol.WriteFrameAsync(framed, body);
            byte[] frame = framed.ToArray();

            // vollständig: genau ein Rahmen, die Antwort kommt unverändert zurück
            var s = new MemoryStream(frame);
            IndexText back = DocReaderProtocol.ReadIndexAnswer(await DocReaderProtocol.ReadFrameAsync(s, DocReaderProtocol.MaxIndexAnswerBytes));
            Assert.Equal(frame.Length, s.Position);
            Assert.Equal(text.Pages, back.Pages);
            Assert.True(back.Paged);
            Assert.True(back.Truncated);
            Assert.Equal(TextState.Indexed, back.State);
            Assert.Null(back.Reason);
            IndexText failed = DocReaderProtocol.ReadIndexAnswer(DocReaderProtocol.IndexAnswer(
                new IndexText([], false, false, TextState.Protected, "Die PDF ist kennwortgeschützt.")));
            Assert.Equal(TextState.Protected, failed.State);
            Assert.Equal("Die PDF ist kennwortgeschützt.", failed.Reason);
            Assert.Empty(failed.Pages);

            // abgeschnitten (Absturz beim Schreiben), auch ganz leer: keine gültige Antwort
            for (int cut = 0; cut < frame.Length; cut++)
                await Assert.ThrowsAsync<InvalidDataException>(() => DocReaderProtocol.ReadFrameAsync(new MemoryStream(frame[..cut]), DocReaderProtocol.MaxIndexAnswerBytes));
            for (int cut = 0; cut < body.Length; cut++)
                Assert.Throws<InvalidDataException>(() => DocReaderProtocol.ReadIndexAnswer(body[..cut]));
            // Länge über der Grenze, 0 oder negativ
            await Assert.ThrowsAsync<InvalidDataException>(() => DocReaderProtocol.ReadFrameAsync(new MemoryStream(frame), body.Length - 1));
            foreach (int length in new[] { 0, -1 })
            {
                byte[] bad = [.. BitConverter.GetBytes(length), .. body];
                await Assert.ThrowsAsync<InvalidDataException>(() => DocReaderProtocol.ReadFrameAsync(new MemoryStream(bad), DocReaderProtocol.MaxIndexAnswerBytes));
            }
            // mehr Seiten oder Zeichen als erlaubt
            Assert.Throws<InvalidDataException>(() => DocReaderProtocol.ReadIndexAnswer(DocReaderProtocol.IndexAnswer(
                new IndexText(Enumerable.Repeat("", IndexLimits.MaxPages + 1).ToArray(), true, true, TextState.Indexed, null))));
            Assert.Throws<InvalidDataException>(() => DocReaderProtocol.ReadIndexAnswer(DocReaderProtocol.IndexAnswer(
                new IndexText([new string('a', IndexLimits.MaxChars), "b"], true, true, TextState.Indexed, null))));
            // die Antwort für die KI ist keine für den Index und umgekehrt
            Assert.Throws<InvalidDataException>(() => DocReaderProtocol.ReadIndexAnswer(DocReaderProtocol.Success(new DocumentContent("x", [], 1, false))));
            Assert.Throws<InvalidDataException>(() => DocReaderProtocol.ReadAnswer(body, "x.pdf", 100));
        }

        /// <summary>
        /// F33: eine Anfrage v3, dann Ende der Eingabe (wie <see cref="IsolatedDocumentReader"/>): genau ein Rahmen mit der Antwort, danach
        /// nichts mehr, Exit 0. Und über <see cref="IsolatedDocumentReader"/> geht genau eine Anfrage „Inhalt“ in den Prozess.
        /// </summary>
        [Fact]
        public async Task Isolated_SingleRequest_StillWorks()
        {
            string root = P("temp");
            Directory.CreateDirectory(root);
            var launcher = new WinProcessLauncher(root);
            string work = launcher.CreateWorkDir();
            try
            {
                using ILimitedProcess p = launcher.Start(Program, [], new ProcessLimits(IsolatedDocumentReader.DefaultMemoryLimit, TimeSpan.FromSeconds(60), WorkDir: work));
                await SendAsync(p, new DocReaderProtocol.Request(Encoding.UTF8.GetBytes("Grüße aus Köln"), "notiz.txt", 5, 1000, false, L.Current));
                p.Input.Dispose();

                byte[] body = await DocReaderProtocol.ReadFrameAsync(p.Output, DocReaderProtocol.MaxAnswerBytes(1000)).WaitAsync(TimeSpan.FromSeconds(30), Ct);
                int rest = await p.Output.ReadAsync(new byte[1], Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(30), Ct);
                int exit = await p.WaitForExitAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);

                Assert.Equal("Grüße aus Köln", DocReaderProtocol.ReadAnswer(body, "notiz.txt", 1000).Text);
                Assert.Equal(0, rest);
                Assert.Equal(0, exit);
            }
            finally
            {
                WorkDirs.Delete(work);
            }

            var recording = new RecordingLauncher(new WinProcessLauncher(root));
            int pid = 0;
            Assert.Equal("Rechnung 4711", (await ReadIsolated(Isolated(started: id => pid = id, launcher: recording), Txt("brief.txt", "Rechnung 4711"))).Text);
            var input = new MemoryStream(Assert.Single(recording.Starts).Input.ToArray());
            Assert.Equal(DocReaderProtocol.RequestKind.Content, DocReaderProtocol.ReadRequest(input).Kind);
            Assert.Null(DocReaderProtocol.TryReadRequest(input));   // genau eine Anfrage
            AssertGone(pid);
        }

        // ---------- Sitzung ----------

        /// <summary>Drei Dateien (PDF, docx, Text) nacheinander: ein Leseprozess, abgeschottet, ohne Zeitgrenze im Launcher (je Anfrage in der Sitzung).</summary>
        [Fact]
        public async Task Session_ThreeFiles_OneProcess()
        {
            string pdf = Write("rechnung.pdf", TextPdf(2, Invoice));
            string docx = Docx("brief.docx", "Kündigung des Vertrags 4711", "Mit freundlichen Grüßen");
            string txt = Txt("notiz.txt", "Grüße aus Köln");
            string root = P("temp");
            Directory.CreateDirectory(root);
            var launcher = new RecordingLauncher(new WinProcessLauncher(root));
            DocReaderSession session = Session(launcher);

            IndexText a = await session.ReadAsync(pdf, Ct);
            IndexText b = await session.ReadAsync(docx, Ct);
            IndexText c = await session.ReadAsync(txt, Ct);

            Assert.Equal(TextState.Indexed, a.State);
            Assert.True(a.Paged);
            Assert.Equal(2, a.Pages.Count);
            Assert.Contains("Seite 2: Rechnung der Muster GmbH", a.Pages[1]);
            Assert.Equal(TextState.Indexed, b.State);
            Assert.False(b.Paged);
            Assert.Contains("Mit freundlichen Grüßen", Assert.Single(b.Pages));
            Assert.Equal("Grüße aus Köln", Assert.Single(c.Pages));
            Assert.Equal(1, session.ProcessStarts);
            RecordingLauncher.Start start = Assert.Single(launcher.Starts);
            Assert.Equal(Program, start.Program);
            Assert.Equal(root, Path.GetDirectoryName(start.Limits.WorkDir));
            // ohne Zeitgrenze im Launcher; Priorität nach der Sitzung (Vorgabe normal – wer niedrig will, sagt es: F7)
            Assert.Equal(new ProcessLimits(IsolatedDocumentReader.DefaultMemoryLimit, null, Sandboxed: true, WorkDir: start.Limits.WorkDir, LowPriority: false),
                start.Limits);
            var input = new MemoryStream(start.Input.ToArray());
            var names = new List<string>();
            while (DocReaderProtocol.TryReadRequest(input) is { } r)
            {
                Assert.Equal(DocReaderProtocol.RequestKind.IndexText, r.Kind);
                names.Add(r.Name);
            }
            Assert.Equal(new[] { "rechnung.pdf", "brief.docx", "notiz.txt" }, names);

            await session.DisposeAsync();

            AssertGone(start.Id);
            Assert.Empty(Directory.EnumerateFileSystemEntries(root));
            AssertReadAndClosed();
        }

        [Fact]
        public async Task Session_Restart_After200Files()
        {
            string first = Docx("brief.docx", "Kündigung des Vertrags 4711");
            var files = Enumerable.Range(0, IndexLimits.FilesPerProcess + 1).Select(i =>
            {
                string path = P($"brief-{i:D3}.docx");
                File.Copy(first, path);
                return path;
            }).ToList();
            await using DocReaderSession session = Session();

            for (int i = 0; i < files.Count; i++)
            {
                IndexText t = await session.ReadAsync(files[i], Ct);
                Assert.Equal(TextState.Indexed, t.State);
                if (i == IndexLimits.FilesPerProcess - 1) Assert.Equal(1, session.ProcessStarts);
            }

            Assert.Equal(2, session.ProcessStarts);
        }

        /// <summary>
        /// Nach jeder Antwort ohne Text (hier: beschädigt) und nach einem Absturz (Stapelüberlauf in PdfPig) startet die nächste Datei einen
        /// neuen Leseprozess und wird normal gelesen.
        /// </summary>
        [Fact]
        public async Task Session_RestartAfterFailure()
        {
            string broken = Write("kaputt.pdf", Enumerable.Range(0, 4000).Select(i => (byte)(i * 7919 % 251)).ToArray());
            string good = Write("gut.pdf", TextPdf(1, Invoice));
            string crash = Write("sprungziele.pdf", TestPdfs.DestsCycle());
            await using DocReaderSession session = Session();

            IndexText bad = await session.ReadAsync(broken, Ct);
            IndexText ok = await session.ReadAsync(good, Ct);

            Assert.Equal(TextState.Unreadable, bad.State);
            Assert.Equal(Corrupt, bad.Reason);
            Assert.Empty(bad.Pages);
            Assert.Equal(TextState.Indexed, ok.State);
            Assert.Contains("Seite 1: Rechnung", Assert.Single(ok.Pages));
            Assert.Equal(2, session.ProcessStarts);

            IndexText crashed = await session.ReadAsync(crash, Ct);
            Assert.Equal(TextState.Unreadable, crashed.State);
            Assert.Equal(Unreadable, crashed.Reason);
            Assert.Equal(TextState.Indexed, (await session.ReadAsync(good, Ct)).State);
            Assert.Equal(3, session.ProcessStarts);
        }

        /// <summary>
        /// Die Zeitgrenze gilt je Datei, nicht je Prozess: fünf Dateien mit je 1 s Arbeit bei 2 s Grenze werden alle gelesen (ein Prozess);
        /// eine hängende endet nach 2 s mit „dauert zu lange“, die nächste wird wieder gelesen (neuer Prozess).
        /// </summary>
        [Fact]
        public async Task Session_TimeLimitPerFile_NotPerProcess()
        {
            string root = P("temp");
            Directory.CreateDirectory(root);
            var launcher = new FakeDocReaderLauncher(root);
            var session = new DocReaderSession(launcher, _fs, Program) { TimeLimit = TimeSpan.FromSeconds(2), LowPriority = true };
            var sw = Stopwatch.StartNew();

            for (int i = 0; i < 5; i++)
                Assert.Equal(TextState.Indexed, (await session.ReadAsync(Txt($"datei-{i}.txt", "warte:1000"), Ct)).State);

            Assert.True(sw.Elapsed >= TimeSpan.FromSeconds(5), $"{sw.Elapsed.TotalSeconds:F1} s");
            Assert.Equal(1, session.ProcessStarts);

            sw.Restart();
            IndexText hanging = await session.ReadAsync(Txt("haengt.txt", "haengt"), Ct);
            sw.Stop();
            Assert.Equal(TextState.Unreadable, hanging.State);
            Assert.Equal("Das Lesen dauert zu lange (über 2 s).", hanging.Reason);
            Assert.InRange(sw.Elapsed, TimeSpan.FromSeconds(1.9), TimeSpan.FromSeconds(10));

            IndexText next = await session.ReadAsync(Txt("danach.txt", "warte:10"), Ct);
            Assert.Equal(TextState.Indexed, next.State);
            Assert.Equal("warte:10", Assert.Single(next.Pages));
            Assert.Equal(2, session.ProcessStarts);
            // je Prozess: abgeschottet, niedrige Priorität wie bestellt, keine Zeitgrenze im Launcher
            Assert.All(launcher.Starts, l => Assert.Equal(
                new ProcessLimits(IsolatedDocumentReader.DefaultMemoryLimit, null, Sandboxed: true, WorkDir: l.WorkDir, LowPriority: true), l));

            await session.DisposeAsync();
            Assert.False(launcher.AnyRunning);
            Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        }

        /// <summary>Speichergrenze in einem frischen Prozess: <see cref="TextState.TooLarge"/>, die nächste Datei liest ein neuer Prozess.</summary>
        [Fact]
        public async Task Session_MemoryLimit_TooLarge_ThenRestart()
        {
            // 265 KB: 3.000 Seitenknoten im Kreis – PdfPig legt den Baum ohne Ende an
            string bomb = Write("kreis.pdf", TestPdfs.PageTreeCycle(3000));
            string txt = Txt("notiz.txt", "Grüße aus Köln");
            await using DocReaderSession session = Session();

            IndexText big = await session.ReadAsync(bomb, Ct);

            Assert.Equal(TextState.TooLarge, big.State);
            Assert.Equal(MemoryReason, big.Reason);
            Assert.Equal(1, session.ProcessStarts);
            Assert.Equal(TextState.Indexed, (await session.ReadAsync(txt, Ct)).State);
            Assert.Equal(2, session.ProcessStarts);
        }

        /// <summary>
        /// F8: die Speichergrenze gilt je Prozess. Erreicht ein Prozess sie, der schon Dateien gelesen hat, liest ein frischer Prozess die
        /// Datei noch einmal; nur im frischen Prozess heißt es „zu groß“.
        /// </summary>
        [Fact]
        public async Task Session_MemoryLimitAfterEarlierFiles_RetriedFresh()
        {
            string root = P("temp");
            Directory.CreateDirectory(root);
            var launcher = new FakeDocReaderLauncher(root) { MemoryUnits = 100 };
            await using var session = new DocReaderSession(launcher, _fs, Program);

            Assert.Equal(TextState.Indexed, (await session.ReadAsync(Txt("a.txt", "speicher:60"), Ct)).State);
            IndexText second = await session.ReadAsync(Txt("b.txt", "speicher:60"), Ct);

            Assert.Equal(TextState.Indexed, second.State);   // im ersten Prozess 120 > 100, im frischen 60
            Assert.Equal("speicher:60", Assert.Single(second.Pages));
            Assert.Equal(2, session.ProcessStarts);

            IndexText huge = await session.ReadAsync(Txt("c.txt", "speicher:150"), Ct);
            Assert.Equal(TextState.TooLarge, huge.State);   // auch im frischen Prozess zu viel
            Assert.Equal(MemoryReason, huge.Reason);
            Assert.Equal(3, session.ProcessStarts);
            Assert.Equal(TextState.Indexed, (await session.ReadAsync(Txt("d.txt", "speicher:10"), Ct)).State);
            Assert.Equal(4, session.ProcessStarts);
        }

        /// <summary>Ein Abbruch beendet den Leseprozess sofort; die nächste Datei liest ein neuer.</summary>
        [Fact]
        public async Task Session_Cancel_EndsProcess()
        {
            string root = P("temp");
            Directory.CreateDirectory(root);
            var launcher = new FakeDocReaderLauncher(root);
            await using var session = new DocReaderSession(launcher, _fs, Program);
            using var cts = new CancellationTokenSource();
            Task<IndexText> read = session.ReadAsync(Txt("haengt.txt", "haengt"), cts.Token);
            for (int i = 0; i < 100 && launcher.Starts.Count == 0; i++) await Task.Delay(50, Ct);
            await Task.Delay(200, Ct);   // der Prozess arbeitet schon an der Datei
            var sw = Stopwatch.StartNew();

            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"{sw.Elapsed.TotalSeconds:F1} s");
            Assert.Single(launcher.Starts);
            Assert.False(launcher.AnyRunning);
            Assert.Equal(TextState.Indexed, (await session.ReadAsync(Txt("danach.txt", "warte:10"), Ct)).State);
            Assert.Equal(2, session.ProcessStarts);
        }

        /// <summary>
        /// M1: meldet der Leser selbst noch „zu große Datenmengen“ (sein OutOfMemory), bevor die Speichergrenze ihn beendet, zählt die
        /// Speichergrenze – wie bei <see cref="IsolatedDocumentReader"/>: in einem gebrauchten Prozess ein frischer Versuch (F8), im frischen
        /// Prozess „braucht zu viel Speicher“.
        /// </summary>
        [Fact]
        public async Task Session_ReaderTooLargeAnswerAtMemoryLimit_RetriedFresh()
        {
            string root = P("temp");
            Directory.CreateDirectory(root);
            var launcher = new FakeDocReaderLauncher(root) { MemoryUnits = 100 };
            await using var session = new DocReaderSession(launcher, _fs, Program);

            Assert.Equal(TextState.Indexed, (await session.ReadAsync(Txt("a.txt", "speicher:60"), Ct)).State);
            IndexText second = await session.ReadAsync(Txt("b.txt", "speicher-antwort:60"), Ct);

            Assert.Equal(TextState.Indexed, second.State);   // im ersten Prozess 120 > 100, im frischen 60
            Assert.Equal(2, session.ProcessStarts);

            IndexText huge = await session.ReadAsync(Txt("c.txt", "speicher-antwort:150"), Ct);
            Assert.Equal(TextState.TooLarge, huge.State);
            Assert.Equal(MemoryReason, huge.Reason);
            Assert.Equal(3, session.ProcessStarts);
        }

        /// <summary>
        /// M2: ist der Leseprozess zwischen zwei Anfragen gestorben (die Anfrage lässt sich nicht schreiben), liest ein frischer Prozess die
        /// nächste Datei – sie wird nicht als „unlesbar“ abgestempelt.
        /// </summary>
        [Fact]
        public async Task Session_ProcessDiedBetweenRequests_NextFileRetriedFresh()
        {
            string root = P("temp");
            Directory.CreateDirectory(root);
            var launcher = new FakeDocReaderLauncher(root);
            await using var session = new DocReaderSession(launcher, _fs, Program);

            Assert.Equal(TextState.Indexed, (await session.ReadAsync(Txt("a.txt", "stirbt"), Ct)).State);
            IndexText next = await session.ReadAsync(Txt("b.txt", "warte:10"), Ct);

            Assert.Equal(TextState.Indexed, next.State);
            Assert.Equal("warte:10", Assert.Single(next.Pages));
            Assert.Equal(2, session.ProcessStarts);
        }

        /// <summary>
        /// M2: eine unerwartete Ausnahme mitten im Austausch geht an den Aufrufer, der Leseprozess wird dabei beendet – nie bleibt einer mitten in
        /// einer Antwort stehen; die nächste Datei liest ein neuer.
        /// </summary>
        [Fact]
        public async Task Session_UnexpectedError_ProcessStopped()
        {
            string root = P("temp");
            Directory.CreateDirectory(root);
            var launcher = new FakeDocReaderLauncher(root);
            await using var session = new DocReaderSession(launcher, _fs, Program);

            await Assert.ThrowsAsync<InvalidOperationException>(() => session.ReadAsync(Txt("gift.txt", "gift"), Ct));

            Assert.False(launcher.AnyRunning);
            Assert.Equal(TextState.Indexed, (await session.ReadAsync(Txt("danach.txt", "warte:10"), Ct)).State);
            Assert.Equal(2, session.ProcessStarts);
            Assert.Single(Directory.EnumerateDirectories(root));   // nur noch der des zweiten Prozesses: der des ersten ist weg
        }

        /// <summary>
        /// M3: Anfragen einer Sitzung warten in einer Schlange; die Datei wird erst gelesen, wenn ihre Anfrage dran ist – wartende Aufrufer
        /// halten keine ganze Datei im Speicher.
        /// </summary>
        [Fact]
        public async Task Session_QueuedRequest_FileLoadedOnlyWhenItsTurnComes()
        {
            string root = P("temp");
            Directory.CreateDirectory(root);
            var launcher = new FakeDocReaderLauncher(root);
            await using var session = new DocReaderSession(launcher, _fs, Program);
            string first = Txt("a.txt", "warte:1500"), second = Txt("b.txt", "warte:10");

            Task<IndexText> a = session.ReadAsync(first, Ct);
            for (int i = 0; i < 100 && launcher.Starts.Count == 0; i++) await Task.Delay(50, Ct);
            Task<IndexText> b = session.ReadAsync(second, Ct);
            await Task.Delay(500, Ct);

            Assert.Equal(1, _fs.Opened);   // b wartet, ohne seine Datei schon gelesen zu haben
            Assert.False(b.IsCompleted);
            Assert.Equal(TextState.Indexed, (await a).State);
            Assert.Equal(TextState.Indexed, (await b).State);
            Assert.Equal(2, _fs.Opened);
            Assert.Equal(1, session.ProcessStarts);
        }

        // ---------- Text für den Index ----------

        /// <summary>
        /// M6 (Konzept 5.2: „mehr wird abgeschnitten und als ‚gekürzt' vermerkt“): ist das Budget der ganzen Datei (Schriften, Objektströme …)
        /// nach einigen Seiten aufgebraucht, bleiben die gelesenen Seiten, als gekürzt vermerkt. Reicht es nicht einmal für Text: zu groß.
        /// </summary>
        [Fact]
        public async Task IndexText_Pdf_DocumentBudgetExhausted_PagesKeptTruncated()
        {
            string merged = Write("zusammengefuegt.pdf", TestPdfs.OtherBudgetPerPage(12, 10 << 20));
            string huge = Write("riesig.pdf", TestPdfs.OtherBudgetPerPage(2, 70 << 20));

            IndexText t = await ReadIndex(merged);
            IndexText h = await ReadIndex(huge);

            Assert.Equal(TextState.Indexed, t.State);
            Assert.True(t.Truncated);
            Assert.Null(t.Reason);
            Assert.InRange(t.Pages.Count, 1, 11);
            for (int i = 0; i < t.Pages.Count; i++) Assert.Contains($"Seite {i + 1}: Rechnung der Muster GmbH", t.Pages[i]);
            Assert.Equal(TextState.TooLarge, h.State);
            Assert.Empty(h.Pages);
        }

        [Fact]
        public async Task IndexText_Pdf_PagesSeparate()
        {
            string path = Write("rechnung.pdf", TextPdf(3, Invoice));

            IndexText t = await ReadIndex(path);

            Assert.Equal(TextState.Indexed, t.State);
            Assert.True(t.Paged);
            Assert.False(t.Truncated);
            Assert.Null(t.Reason);
            Assert.Equal(3, t.Pages.Count);
            for (int i = 0; i < 3; i++)
            {
                Assert.Contains($"Seite {i + 1}: Rechnung der Muster GmbH", t.Pages[i]);
                Assert.Single(t.Pages, p => p.Contains($"Seite {i + 1}:", StringComparison.Ordinal));
            }
            AssertReadAndClosed();
        }

        [Fact]
        public async Task IndexText_Pdf_Over2000Pages_Truncated()
        {
            string path = Write("lang.pdf", TextPdf(IndexLimits.MaxPages + 1, Invoice));

            IndexText t = await ReadIndex(path);

            Assert.Equal(TextState.Indexed, t.State);
            Assert.True(t.Truncated);
            Assert.Equal(IndexLimits.MaxPages, t.Pages.Count);
            Assert.Contains("Seite 2000: Rechnung", t.Pages[^1]);
        }

        /// <summary>Die Zeichengrenze gilt über alle Seiten: die Seite, die sie überschreitet, wird gekürzt, danach kommt keine mehr.</summary>
        [Fact]
        public async Task IndexText_Pdf_CharLimitAcrossPages_Truncated()
        {
            string path = Write("rechnung.pdf", TextPdf(3, Invoice));
            int one = (await ReadIndex(path)).Pages[0].Length;

            IndexText t = await ReadIndex(path, maxChars: one + 10);

            Assert.True(t.Truncated);
            Assert.Equal(2, t.Pages.Count);
            Assert.Equal(one + 10, t.Pages.Sum(p => p.Length));
            Assert.StartsWith("Seite 2:", t.Pages[1]);
        }

        /// <summary>Über 5 Mio. Zeichen (docx, über den Leseprozess): gekürzt auf genau 5 Mio., als gekürzt vermerkt.</summary>
        [Fact]
        public async Task IndexText_Over5MioChars_Truncated()
        {
            string path = Docx("lang.docx", Enumerable.Range(0, 6).Select(i => new string((char)('a' + i), 1_000_000)).ToArray());
            await using DocReaderSession session = Session();

            IndexText t = await session.ReadAsync(path, Ct);

            Assert.Equal(TextState.Indexed, t.State);
            Assert.True(t.Truncated);
            Assert.False(t.Paged);
            string page = Assert.Single(t.Pages);
            Assert.Equal(IndexLimits.MaxChars, page.Length);
            Assert.StartsWith("aaa", page);
        }

        [Fact]
        public async Task IndexText_Scan_NoTextLayer()
        {
            byte[] scan = Png(400, 560, (canvas, w, h) => canvas.DrawRect(0, 0, w, h / 4f, Black));
            var b = new PdfDocumentBuilder();
            for (int i = 0; i < 3; i++) b.AddPage(PageSize.A4).AddPng(scan, new PdfRectangle(0, 0, 595, 842));
            string path = Write("scan.pdf", b.Build());

            IndexText t = await ReadIndex(path);

            Assert.Equal(TextState.NoTextLayer, t.State);
            Assert.True(t.Paged);
            Assert.Equal(3, t.Pages.Count);
            Assert.All(t.Pages, p => Assert.True(string.IsNullOrWhiteSpace(p)));
        }

        /// <summary>
        /// Kennwortschutz: die PDF (RC4) und ein verschlüsseltes Office-Paket (OLE-Verbunddokument mit „EncryptedPackage“ statt Zip) →
        /// <see cref="TextState.Protected"/>. Ein OLE-Dokument ohne verschlüsseltes Paket (z. B. ein altes .doc mit falscher Endung) ist
        /// beschädigt.
        /// </summary>
        [Fact]
        public async Task IndexText_Encrypted_Protected()
        {
            IndexText pdf = await ReadIndex(Write("geheim.pdf", TestPdfs.Encrypted("geheim")));
            Assert.Equal(TextState.Protected, pdf.State);
            Assert.Equal("Die PDF ist kennwortgeschützt.", pdf.Reason);
            Assert.Empty(pdf.Pages);

            IndexText docx = await ReadIndex(Write("geheim.docx", OleFile("EncryptionInfo", "EncryptedPackage")));
            Assert.Equal(TextState.Protected, docx.State);
            Assert.Equal("Das Dokument ist kennwortgeschützt.", docx.Reason);

            IndexText doc = await ReadIndex(Write("alt.docx", OleFile("WordDocument")));
            Assert.Equal(TextState.Unreadable, doc.State);
            Assert.Equal(Corrupt, doc.Reason);
        }

        /// <summary>Ein OLE-Verbunddokument im Kleinen: Kennung, dann Verzeichniseinträge mit den Namen (UTF-16) – für die Erkennung genug.</summary>
        static byte[] OleFile(params string[] streams)
        {
            var data = new List<byte>(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 });
            data.AddRange(new byte[504]);
            foreach (string name in streams)
            {
                byte[] entry = new byte[128];
                Encoding.Unicode.GetBytes(name).CopyTo(entry, 0);
                data.AddRange(entry);
            }
            return [.. data];
        }

        [Fact]
        public async Task IndexText_Docx_OnePageNotPaged()
        {
            string path = Docx("brief.docx", "Kündigung des Vertrags 4711", "Mit freundlichen Grüßen");

            IndexText t = await ReadIndex(path);

            Assert.Equal(TextState.Indexed, t.State);
            Assert.False(t.Paged);
            Assert.False(t.Truncated);
            Assert.Null(t.Reason);
            string page = Assert.Single(t.Pages);
            Assert.Contains("Kündigung des Vertrags 4711", page);
            Assert.Contains("Mit freundlichen Grüßen", page);
            AssertReadAndClosed();
        }

        /// <summary>
        /// Was sich ohne Leseprozess sagen lässt, sagt die Sitzung ohne ihn: Datei fehlt, gesperrt, größer als die Grenze, Typ ohne Text für
        /// den Index – als Zustand mit Grund, nie als Ausnahme.
        /// </summary>
        [Fact]
        public async Task IndexText_MissingFile_UnreadableWithoutProcess()
        {
            var launcher = new RecordingLauncher(new WinProcessLauncher());
            await using DocReaderSession session = Session(launcher);
            string locked = Txt("gesperrt.txt", "Inhalt");
            string big = P("riesig.pdf");
            using (FileStream f = File.Create(big)) f.SetLength(DocumentReader.MaxFileBytes + 1);
            string xlsx = Write("liste.xlsx", new byte[10]);

            IndexText missing = await session.ReadAsync(P("fehlt.pdf"), Ct);
            IndexText inUse;
            string inUseMessage;
            using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                inUseMessage = (await Assert.ThrowsAsync<FsException>(() => Read(locked))).Message;
                inUse = await session.ReadAsync(locked, Ct);
            }
            IndexText tooLarge = await session.ReadAsync(big, Ct);
            IndexText unsupported = await session.ReadAsync(xlsx, Ct);

            Assert.Equal(TextState.Unreadable, missing.State);
            Assert.Equal("Nicht (mehr) vorhanden", missing.Reason);
            Assert.Empty(missing.Pages);
            Assert.Equal(TextState.Unreadable, inUse.State);
            Assert.Equal(inUseMessage, inUse.Reason);
            Assert.Equal(TextState.TooLarge, tooLarge.State);
            Assert.Equal($"Datei zu groß zum Lesen (über {Format.Size(DocumentReader.MaxFileBytes, CultureInfo.CurrentCulture)})", tooLarge.Reason);
            Assert.Equal(TextState.Unsupported, unsupported.State);
            Assert.Equal("Dateityp „.xlsx“ wird zum Lesen des Inhalts nicht unterstützt.", unsupported.Reason);
            Assert.Equal(0, session.ProcessStarts);
            Assert.Empty(launcher.Starts);
        }

        /// <summary>F31: Textdateien (txt, md, csv) sind eine „Seite“ ohne Nummer, die Kodierung wird erkannt wie beim Lesen für die KI.</summary>
        [Fact]
        public async Task IndexText_Txt_OnePageNotPaged_EncodingDetected()
        {
            const string text = "Grüße aus Köln – Straße, Maß und Fuß";
            string utf8 = Write("utf8.txt", new UTF8Encoding(false).GetBytes(text));
            string utf8Bom = Write("utf8bom.md", [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text)]);
            string utf16 = Write("utf16.csv", [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)]);
            string ansi = Write("ansi.txt", EncodingDetector.Windows1252.GetBytes("Grüße aus Köln, Straße"));

            foreach ((string path, string expected) in new[] { (utf8, text), (utf8Bom, text), (utf16, text), (ansi, "Grüße aus Köln, Straße") })
            {
                IndexText t = await ReadIndex(path);
                Assert.Equal(TextState.Indexed, t.State);
                Assert.False(t.Paged);
                Assert.False(t.Truncated);
                Assert.Equal(expected, Assert.Single(t.Pages));
            }
            AssertReadAndClosed();
        }

        [Fact]
        public async Task IndexText_Txt_Over5MioChars_Truncated()
        {
            string over = Txt("lang.txt", new string('a', IndexLimits.MaxChars) + "ende");
            string exact = Txt("genau.txt", new string('b', IndexLimits.MaxChars));

            IndexText t = await ReadIndex(over);
            IndexText e = await ReadIndex(exact);

            Assert.True(t.Truncated);
            Assert.Equal(new string('a', IndexLimits.MaxChars), Assert.Single(t.Pages));
            Assert.False(e.Truncated);
            Assert.Equal(IndexLimits.MaxChars, Assert.Single(e.Pages).Length);
        }

        /// <summary>
        /// F4: Index und Suche ohne Index vergleichen nur Groß/Klein (ordinal) – der Text kommt deshalb in Normalform C (ein zerlegter Umlaut
        /// wird zusammengesetzt) und ohne weiche Trennstriche (U+00AD, häufig in PDF).
        /// </summary>
        [Fact]
        public async Task IndexText_DecomposedUmlautComposed_SoftHyphenRemoved()
        {
            const string raw = "Gru\u0308\u00DFe aus Ko\u0308ln, Rech\u00ADnung 4711";
            const string clean = "Grüße aus Köln, Rechnung 4711";

            IndexText txt = await ReadIndex(Txt("notiz.txt", raw));
            IndexText docx = await ReadIndex(Docx("brief.docx", raw));

            Assert.Equal(clean, Assert.Single(txt.Pages));
            Assert.Equal(clean, Assert.Single(docx.Pages));
            Assert.True(clean.IsNormalized(NormalizationForm.FormC));
        }
    }
}
