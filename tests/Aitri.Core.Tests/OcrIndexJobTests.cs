using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// „Text erkennen“ nur in den Index (Task 10): der Auftrag <see cref="OcrIndexJob"/> (Prüfsumme, Speicher der erkannten Texte, Datei nie
    /// angefasst, Anhalten und Abbruch, fehlende Werkzeuge) und der Befehl <c>search.recognize</c> (nur Scans in einem Suchort, F13; nur im
    /// Fenster, das den Index pflegt, F20; Werkzeugprüfung nie auf dem UI-Thread, F15). Am echten Dateisystem (Temp-Ordner); die PDF-Werkzeuge
    /// sind <see cref="FakePdfTools"/>. In der Sprach-Sammlung wegen der Textvergleiche.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public sealed class OcrIndexJobTests : IDisposable
    {
        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
        static CancellationToken Ct => TestContext.Current.CancellationToken;
        static readonly DateTime March = new(2026, 3, 1, 8, 0, 0, DateTimeKind.Utc);

        readonly TempTree _t = new("aitri-ocrjob-");
        readonly IPlatform _platform = TestPlatform.Windows();
        readonly FakePdfTools _pdf = new();
        readonly ScriptedPrompt _prompt = new();
        readonly OcrStore _store;

        public OcrIndexJobTests()
        {
            L.Init("de");
            _store = new OcrStore(_t.P("Index/Ocr"));
        }

        public void Dispose()
        {
            _t.Dispose();
            L.Init("de");
        }

        static string Sha(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

        string Scan(string rel, string content)
        {
            string p = _t.File(rel, content, March);
            File.SetLastWriteTimeUtc(p, March);
            return p;
        }

        OcrIndexJob NewJob(params string[] files) => new(_platform.Fs, _pdf, _store, files, OcrOptions.Default);

        async Task<Job> Run(Job job, JobQueue? queue = null)
        {
            queue ??= new JobQueue(_prompt, TimeSpan.FromMilliseconds(100));
            queue.Enqueue(job);
            await job.Completion.WaitAsync(Timeout, Ct);
            return job;
        }

        static async Task Until(Func<bool> cond, string what)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!cond())
            {
                if (sw.Elapsed > Timeout) throw new TimeoutException("Nicht erreicht: " + what);
                await Task.Delay(5, Ct);
            }
        }

        // ---------- Auftrag ----------

        [Fact]
        public async Task OcrJob_WritesStoreBySha_FileUnchanged()
        {
            string scan = Scan("Archiv/Scan.pdf", "scan-inhalt");
            _pdf.Pages("Scan.pdf", "Seite eins in Musterstadt", "Seite zwei");
            byte[] bytes = File.ReadAllBytes(scan);

            var job = (OcrIndexJob)await Run(NewJob(scan));

            Assert.Equal(JobState.Done, job.State);
            Assert.Empty(job.Issues);
            Assert.Equal(1, job.Recognized);
            Assert.Equal(new[] { "Seite eins in Musterstadt", "Seite zwei" }, _store.TryRead(Sha(bytes)));
            Assert.Equal(new[] { Sha(bytes) }, _store.AllShas());
            // die Datei des Nutzers: gleiche Bytes, gleiche Zeit, nichts daneben
            Assert.Equal(bytes, File.ReadAllBytes(scan));
            Assert.Equal(March, File.GetLastWriteTimeUtc(scan));
            Assert.Equal(new[] { scan }, Directory.EnumerateFileSystemEntries(_t.P("Archiv")).ToArray());
            Assert.Empty(_pdf.OcrSources);                          // MakeSearchable wurde nie benutzt
            Assert.Equal(OcrOptions.Default, _pdf.LastOptions);     // Vorgaben: SkipIfText an
            Assert.Equal(1, job.Progress.FilesDone);
            Assert.Equal(1, job.Progress.FilesTotal);
        }

        [Fact]
        public void OcrJob_Title_CountsFiles()
        {
            Assert.Equal("Text erkennen (2 Dateien)", NewJob("a.pdf", "b.pdf").Title);
            L.Init("en");
            Assert.Equal("Recognize text (2 files)", NewJob("a.pdf", "b.pdf").Title);
        }

        /// <summary>Steht die Prüfsumme schon im Speicher – auch unter einem anderen Namen –, wird nicht noch einmal erkannt.</summary>
        [Fact]
        public async Task OcrJob_KnownSha_Skipped()
        {
            string a = Scan("Archiv/Scan.pdf", "scan-inhalt");
            string b = Scan("Archiv/Kopie von Scan.pdf", "scan-inhalt");
            _store.Write(Sha(File.ReadAllBytes(a)), ["schon erkannt"]);

            var job = (OcrIndexJob)await Run(NewJob(a, b));

            Assert.Equal(JobState.Done, job.State);
            Assert.Empty(_pdf.Recognized);
            Assert.Equal(2, job.Skipped);
            Assert.Equal(0, job.Recognized);
            Assert.Equal(new[] { "schon erkannt" }, _store.TryRead(Sha(File.ReadAllBytes(a))));
            Assert.Equal(2, job.Progress.FilesDone);
        }

        /// <summary>Zwei Kopien desselben Scans in einem Auftrag: einmal erkannt, die zweite findet den Text schon.</summary>
        [Fact]
        public async Task OcrJob_TwoCopies_RecognizedOnce()
        {
            string a = Scan("Archiv/A/Scan.pdf", "scan-inhalt");
            string b = Scan("Archiv/B/Scan.pdf", "scan-inhalt");

            var job = (OcrIndexJob)await Run(NewJob(a, b));

            Assert.Equal(new[] { a }, _pdf.Recognized);
            Assert.Equal(1, job.Recognized);
            Assert.Equal(1, job.Skipped);
        }

        [Fact]
        public async Task OcrJob_PauseCancel()
        {
            string[] files = Enumerable.Range(1, 3).Select(i => Scan($"Archiv/Scan{i}.pdf", "scan-inhalt " + i)).ToArray();
            var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _pdf.RecognizeGate = (path, ct) => path == files[0] ? first.Task.WaitAsync(ct) : Task.CompletedTask;
            var queue = new JobQueue(_prompt, TimeSpan.FromMilliseconds(100));
            OcrIndexJob job = NewJob(files);
            queue.Enqueue(job);
            await Until(() => _pdf.Recognized.Count == 1, "erste Datei in Arbeit");

            // anhalten, während die erste noch erkannt wird: sie wird fertig, danach steht der Auftrag
            queue.Pause(job);
            first.SetResult();
            await Until(() => _store.AllShas().Count == 1, "erste Datei fertig");
            await Until(() => job.Progress.FilesDone == 1, "erste Datei gezählt");
            Assert.Equal(JobState.Paused, job.State);
            Assert.Equal(1, _pdf.Recognized.Count);
            Assert.Equal(1, _store.AllShas().Count);
            await Task.Delay(100, Ct);
            Assert.Equal(1, _pdf.Recognized.Count);                 // hält wirklich

            // fortsetzen: der Rest läuft; ein zweiter Auftrag wird mitten in der Erkennung abgebrochen, Gemachtes bleibt
            queue.Resume(job);
            await job.Completion.WaitAsync(Timeout, Ct);
            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(3, _store.AllShas().Count);

            string more = Scan("Archiv/Weitere.pdf", "noch ein scan");
            OcrIndexJob second = NewJob(more, Scan("Archiv/Weitere2.pdf", "noch ein scan 2"));
            _pdf.RecognizeGate = (_, ct) => Task.Delay(Timeout, ct);   // die erste der zweiten Datei hängt, bis abgebrochen wird
            queue.Enqueue(second);
            await Until(() => _pdf.Recognized.Contains(more), "zweiter Auftrag in Arbeit");
            queue.Cancel(second);
            await second.Completion.WaitAsync(Timeout, Ct);
            Assert.Equal(JobState.Cancelled, second.State);
            Assert.Equal(3, _store.AllShas().Count);
        }

        /// <summary>Abbruch mitten in der Erkennung einer Datei: nichts gespeichert, Zustand „abgebrochen“.</summary>
        [Fact]
        public async Task OcrJob_CancelDuringRecognition_NothingStored()
        {
            string scan = Scan("Archiv/Scan.pdf", "scan-inhalt");
            _pdf.RecognizeGate = (_, ct) => Task.Delay(Timeout, ct);
            var queue = new JobQueue(_prompt, TimeSpan.FromMilliseconds(100));
            OcrIndexJob job = NewJob(scan);
            queue.Enqueue(job);
            await Until(() => _pdf.Recognized.Count == 1, "in Arbeit");

            queue.Cancel(job);
            await job.Completion.WaitAsync(Timeout, Ct);

            Assert.Equal(JobState.Cancelled, job.State);
            Assert.Empty(_store.AllShas());
        }

        /// <summary>Die Werkzeuge fehlen beim Start des Auftrags (der Zwischenspeicher der Oberfläche war veraltet): nichts erkannt, Grund in den Hinweisen.</summary>
        [Fact]
        public async Task OcrJob_ToolsMissingAtStart_FailedWithReason()
        {
            string scan = Scan("Archiv/Scan.pdf", "scan-inhalt");
            _pdf.UnavailableMessage = "Das Programm zur Texterkennung (Tesseract) fehlt.";

            Job job = await Run(NewJob(scan));

            Assert.Equal(JobState.Failed, job.State);
            Assert.Equal(new JobIssue(scan, "Das Programm zur Texterkennung (Tesseract) fehlt."), Assert.Single(job.Issues));
            Assert.Empty(_pdf.Recognized);
            Assert.Empty(_store.AllShas());
        }

        /// <summary>Die Werkzeuge fallen mitten im Lauf aus: der Auftrag endet, die Datei ist nicht schuld, Erledigtes bleibt.</summary>
        [Fact]
        public async Task OcrJob_ToolsFailMidRun_FailedKeepsDone()
        {
            string a = Scan("Archiv/A.pdf", "eins"), b = Scan("Archiv/B.pdf", "zwei"), c = Scan("Archiv/C.pdf", "drei");
            _pdf.RecognizeThrows("B.pdf", new PdfToolsUnavailableException(b, "Tesseract lässt sich nicht starten"));

            Job job = await Run(NewJob(a, b, c));

            Assert.Equal(JobState.Failed, job.State);
            Assert.Equal(new[] { a, b }, _pdf.Recognized);
            Assert.Equal(1, _store.AllShas().Count);
            Assert.Equal(b, Assert.Single(job.Issues).Path);
        }

        /// <summary>Eine Datei, die nicht erkannt werden kann, ist ein Hinweis; die übrigen laufen weiter.</summary>
        [Fact]
        public async Task OcrJob_FileFails_IssueAndContinues()
        {
            string a = Scan("Archiv/A.pdf", "eins"), b = Scan("Archiv/B.pdf", "zwei");
            string missing = _t.P("Archiv/Weg.pdf");
            _pdf.RecognizeThrows("A.pdf", new OcrException("Texterkennung abgebrochen: zu lange"));

            Job job = await Run(NewJob(a, missing, b));

            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Equal(new[] { new JobIssue(a, "Texterkennung abgebrochen: zu lange"), new JobIssue(missing, "Nicht (mehr) vorhanden") }, job.Issues);
            Assert.Equal(new[] { Sha(File.ReadAllBytes(b)) }, _store.AllShas());
            Assert.Equal(3, job.Progress.FilesDone);
        }

        /// <summary>Ändert sich die Datei während der Erkennung, gehörte der Text unter eine andere Prüfsumme: nicht gemerkt.</summary>
        [Fact]
        public async Task OcrJob_FileChangesWhileRecognizing_NotStored()
        {
            string scan = Scan("Archiv/Scan.pdf", "scan-inhalt");
            _pdf.AfterRecognize = path => File.SetLastWriteTimeUtc(path, March.AddMinutes(5));

            Job job = await Run(NewJob(scan));

            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Empty(_store.AllShas());
            Assert.Equal(scan, Assert.Single(job.Issues).Path);
        }

        /// <summary>Kein Text erkannt (leere Seite): kein Eintrag – ein Eintrag hielte die Datei für erledigt –, aber ein Hinweis.</summary>
        [Fact]
        public async Task OcrJob_NoTextFound_IssueNoEntry()
        {
            string scan = Scan("Archiv/Leer.pdf", "leer");
            _pdf.Pages("Leer.pdf", "", "  ");

            Job job = await Run(NewJob(scan));

            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Equal("Es wurde kein Text erkannt.", Assert.Single(job.Issues).Message);
            Assert.Empty(_store.AllShas());
        }

        // ---------- Befehl ----------

        sealed class Control : IIndexControl
        {
            public IndexPlace? Place { get; init; }
            public ISearchIndex? Index => null;
            public bool Ready { get; init; } = true;
            public bool IsWriter { get; init; } = true;
            public string? Failure { get; init; }
            public IndexProgress Progress => IndexProgress.Idle;
            public event Action? Changed { add { } remove { } }
            public Task UpdateNowAsync() => Task.CompletedTask;
            public void Pause() { }
            public void Resume() { }
            public Task AddLocationAsync(SearchLocation l) => Task.CompletedTask;
            public Task RemoveLocationAsync(string path) => Task.CompletedTask;
            public Task DeleteIndexAsync(string? location) => Task.CompletedTask;
        }

        sealed class Env : IAsyncDisposable
        {
            public required Workspace Ws;
            public required CommandRegistry R;
            public required CommandContext C;
            public required FakeUiHost Ui;
            public required AppServices S;
            public required SearchSource Source;

            public async ValueTask DisposeAsync()
            {
                foreach (PanelTab tab in Ws.Left.Tabs.Concat(Ws.Right.Tabs)) tab.Dispose();
                if (S.Readers is { } pool) await pool.DisposeAsync();
            }
        }

        /// <summary>
        /// Ein Suchergebnis im linken Panel; die Scans <c>Archiv/A/Scan.pdf</c> (im Suchort) und <c>Andere/Scan.pdf</c> (in keinem) sind als „ohne
        /// Textebene“ vermerkt. <paramref name="location"/>: der Suchort in den Einstellungen.
        /// </summary>
        async Task<Env> Setup(Control? control = null, bool tools = true, bool location = true)
        {
            Scan("Archiv/A/Scan.pdf", "scan-a");
            Scan("Archiv/A/Notiz.txt", "notiz");
            Scan("Andere/Scan.pdf", "scan-b");
            IPlatform p = _platform;
            var ws = new Workspace(p, _t.P("Archiv"));
            await ws.Left.Active.NavigateAsync(_t.P("Archiv"));
            await ws.Right.Active.NavigateAsync(_t.P("Archiv"));
            var settings = new AppSettings();
            if (location) settings.Search = new SearchSettings { Locations = [new SearchLocation { Path = _t.P("Archiv") }] };
            var s = new AppServices
            {
                Visits = new VisitStore(),
                Favorites = new Favorites(),
                Keys = KeyMap.FromTemplate("commander"),
                Settings = settings,
                Readers = new ReaderPool(_ => new EmptyReader()),
                Searches = new RecentSearches(),
                Queue = new JobQueue(_prompt, TimeSpan.FromMilliseconds(100)),
                Pdf = _pdf,
                IndexControl = control ?? new Control { Place = new IndexPlace(_t.P("Index"), false) },
            };
            if (tools)
            {
                s.PdfStatus = new PdfToolsStatus(_pdf);
                await s.PdfStatus.RefreshAsync();
            }
            s.Search = new SearchEngine(p.Fs, () => s.Index, s.Readers, p.Everything, () => settings.Search ?? new SearchSettings());
            var ui = new FakeUiHost { SearchAnswer = q => q with { Text = "Rechnung" } };
            var r = new CommandRegistry();
            CoreCommands.Register(r);
            FileCommands.Register(r);
            ViewCommands.Register(r);
            SearchCommands.Register(r);
            var c = new CommandContext { Ws = ws, Platform = p, Ui = ui, Services = s };
            await r.ExecuteAsync("search.open", c);
            PanelTab tab = ws.Left.Active;
            var source = Assert.IsType<SearchSource>(tab.List);
            await Until(() => tab.State == LoadState.Idle && !source.Running, "Suche fertig");
            source.Gaps.Clear();
            source.Gaps.Add(GapReason.NoTextLayer, _t.P("Archiv/A/Scan.pdf"));
            source.Gaps.Add(GapReason.NoTextLayer, _t.P("Andere/Scan.pdf"));
            return new Env { Ws = ws, R = r, Ui = ui, S = s, Source = source, C = c };
        }

        sealed class EmptyReader : IIndexTextReader
        {
            public Task<IndexText> ReadAsync(string path, CancellationToken ct)
                => Task.FromResult(new IndexText([], false, false, TextState.Unreadable, "nicht lesbar"));
        }

        [Fact]
        public void RecognizeCommand_PaletteEntry_NoKeyInEitherTemplate()
        {
            var r = new CommandRegistry();
            SearchCommands.Register(r);
            CommandDef d = Assert.Single(r.All, x => x.Id == "search.recognize");
            Assert.Equal("Text erkennen (Scans im Suchergebnis)", d.Name);
            Assert.True(d.InPalette);
            Assert.NotEmpty(d.Keywords);
            Assert.Empty(KeyMap.FromTemplate(KeyMapTemplates.Commander).For("search.recognize"));
            Assert.Empty(KeyMap.FromTemplate(KeyMapTemplates.Mac).For("search.recognize"));
        }

        /// <summary>F13: angeboten wird nur, was in einem Suchort liegt; die übrigen bleiben aus, und der Befehl sagt es.</summary>
        [Fact]
        public async Task RecognizeCommand_OnlyScansInsideSearchLocation()
        {
            await using Env e = await Setup();
            Assert.True(e.R.CanExecute("search.recognize", e.C));
            Assert.Null(e.R.WhyNot("search.recognize", e.C));

            Assert.True(await e.R.ExecuteAsync("search.recognize", e.C));

            OcrIndexJob job = Assert.IsType<OcrIndexJob>(Assert.Single(e.S.Queue!.Jobs));
            Assert.Equal(new[] { _t.P("Archiv/A/Scan.pdf") }, job.Files);
            Assert.Equal("Text erkennen: 1 Dateien eingereiht, 1 liegen in keinem Suchort und bleiben aus.", Assert.Single(e.Ui.Notes).Message);
            await job.Completion.WaitAsync(Timeout, Ct);
            // der Text liegt im Speicher des Index – bei einem Index, den es gibt (Place des Fensters), nicht bei der Datei
            Assert.Equal(new[] { Sha("scan-a"u8.ToArray()) }, new OcrStore(_t.P("Index/Ocr")).AllShas());
        }

        [Fact]
        public async Task RecognizeCommand_NoSearchLocation_ReasonNamesIt()
        {
            await using Env e = await Setup(location: false);
            Assert.False(e.R.CanExecute("search.recognize", e.C));
            Assert.Equal("Die Scans liegen in keinem Suchort – zuerst einen Index anlegen.", e.R.WhyNot("search.recognize", e.C));
            Assert.False(await e.R.ExecuteAsync("search.recognize", e.C));
            Assert.Empty(e.S.Queue!.Jobs);
        }

        [Fact]
        public async Task RecognizeCommand_ScanInExcludedFolder_NotOffered()
        {
            await using Env e = await Setup();
            e.S.Settings.Search!.Locations[0].Excluded = [_t.P("Archiv/A")];
            Assert.Equal("Die Scans liegen in keinem Suchort – zuerst einen Index anlegen.", e.R.WhyNot("search.recognize", e.C));
        }

        /// <summary>F20: nur das Fenster, das den Index pflegt; sonst der Grund des Index.</summary>
        [Fact]
        public async Task RecognizeCommand_ReaderWindow_WriterReason()
        {
            await using Env e = await Setup(new Control { Place = new IndexPlace(_t.P("Index"), false), IsWriter = false });
            Assert.False(e.R.CanExecute("search.recognize", e.C));
            Assert.Equal("Der Index wird von einem anderen ai.TRI-Fenster gepflegt.", e.R.WhyNot("search.recognize", e.C));
            Assert.Empty(e.S.Queue!.Jobs);
        }

        [Fact]
        public async Task RecognizeCommand_IndexFailed_ItsReason()
        {
            await using Env e = await Setup(new Control { Failure = "Der Index ist beschädigt." });
            Assert.Equal("Der Index ist beschädigt.", e.R.WhyNot("search.recognize", e.C));
        }

        [Fact]
        public async Task RecognizeCommand_OnlyInSearchResultWithScans()
        {
            await using Env e = await Setup();
            e.Source.Gaps.Clear();
            Assert.Equal("Das Suchergebnis hat keine Scans ohne Textebene.", e.R.WhyNot("search.recognize", e.C));
            e.Ws.Left.ActiveIndex = 0;   // der Ordner-Tab
            Assert.Equal("Text erkennen gibt es nur in einem Suchergebnis.", e.R.WhyNot("search.recognize", e.C));
        }

        /// <summary>Die Werkzeuge fehlen: nicht verfügbar mit der Meldung des Werkzeugs (aus dem Zwischenspeicher).</summary>
        [Fact]
        public async Task OcrJob_ToolsMissing_CommandUnavailableWithReason()
        {
            _pdf.UnavailableMessage = "Das Programm zur Texterkennung (Tesseract) fehlt.";
            await using Env e = await Setup();

            Assert.False(e.R.CanExecute("search.recognize", e.C));
            Assert.Equal("Das Programm zur Texterkennung (Tesseract) fehlt.", e.R.WhyNot("search.recognize", e.C));
            Assert.False(await e.R.ExecuteAsync("search.recognize", e.C));
            Assert.Empty(e.S.Queue!.Jobs);
        }

        /// <summary>F15: Verfügbarkeit und Grund fragen nie die Werkzeuge selbst (das ist Dateizugriff) – nur den Zwischenspeicher.</summary>
        [Fact]
        public async Task RecognizeCommand_CanExecuteAndWhyNot_NeverAskTools()
        {
            await using Env e = await Setup();
            int asked = _pdf.UnavailableCalls;                 // das eine Mal im Hintergrund beim Start
            Assert.Equal(1, asked);

            for (int i = 0; i < 5; i++)
            {
                e.R.CanExecute("search.recognize", e.C);
                e.R.WhyNot("search.recognize", e.C);
            }

            Assert.Equal(asked, _pdf.UnavailableCalls);
        }

        /// <summary>Solange die Prüfung der Werkzeuge noch läuft (oder es keinen Zwischenspeicher gibt): nicht verfügbar, mit Grund.</summary>
        [Fact]
        public async Task RecognizeCommand_ToolsNotCheckedYet_ReasonSaysSo()
        {
            await using Env e = await Setup(tools: false);
            Assert.Equal("In diesem Fenster gibt es keine Texterkennung.", e.R.WhyNot("search.recognize", e.C));
            e.S.PdfStatus = new PdfToolsStatus(_pdf);
            Assert.False(e.R.CanExecute("search.recognize", e.C));
            Assert.Equal("Die Werkzeuge der Texterkennung werden noch geprüft.", e.R.WhyNot("search.recognize", e.C));
            Assert.Equal(0, _pdf.UnavailableCalls);
        }

        [Fact]
        public async Task PdfToolsStatus_Refresh_RaisesChangedOnlyOnChange()
        {
            var status = new PdfToolsStatus(_pdf);
            int changes = 0;
            status.Changed += () => Interlocked.Increment(ref changes);
            Assert.False(status.Known);

            await status.RefreshAsync();
            Assert.True(status.Known);
            Assert.Null(status.Reason);
            Assert.Equal(1, changes);

            await status.RefreshAsync();
            Assert.Equal(1, changes);                            // gleiche Antwort: keine Meldung

            _pdf.UnavailableMessage = "fehlt";
            await status.RefreshAsync();
            Assert.Equal("fehlt", status.Reason);
            Assert.Equal(2, changes);
        }
    }
}
