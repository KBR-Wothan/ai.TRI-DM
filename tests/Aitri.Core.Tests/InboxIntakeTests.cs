using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Belegeingang Schritt 2–3 (Konzept 5.2–5.4): vom Eingangsordner über Prüfung und Texterkennung in den Transferordner bzw. in den
    /// Fehlerordner – am echten Dateisystem (Temp-Ordner), PDF-Werkzeuge über <see cref="FakePdfTools"/>, Papierkorb über
    /// <see cref="StubShell"/> (nichts landet im echten Papierkorb), Uhr über <see cref="FakeClock"/>. In der Sprach-Sammlung, weil die Gründe
    /// wörtlich verglichen werden.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class InboxIntakeTests : IDisposable
    {
        readonly Env _e = new();

        public void Dispose() => _e.Dispose();

        /// <summary>Ein Testaufbau: Eingang, Job-Ordner, Werkzeuge, Uhr (10.12.2026 12:00 UTC, Zeitzone UTC), Papierkorb als Ordner.</summary>
        sealed class Env : IDisposable
        {
            public readonly TempTree T = new("aitri-inbox-");
            public readonly FakeClock Clock = new(new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc));
            public readonly FakePdfTools Pdf = new();
            public readonly FaultyFileSystem Fs;
            public readonly StubShell Shell;
            public readonly IPlatform P;
            public readonly InboxJob Job;
            readonly List<string> _recycled = new();
            bool _canRecycle = true;

            public Env()
            {
                L.Init("de");
                var win = TestPlatform.Windows();
                Fs = new FaultyFileSystem(win.Fs);
                Shell = new StubShell(win.Shell)
                {
                    CanRecycleFunc = _ => _canRecycle,
                    // „Papierkorb“: ein eigener Ordner im Temp-Baum
                    RecycleFunc = paths =>
                    {
                        foreach (string p in paths)
                        {
                            lock (_recycled) _recycled.Add(p);
                            File.Move(p, Path.Combine(Bin, Guid.NewGuid().ToString("N") + "-" + Path.GetFileName(p)));
                        }
                        return Array.Empty<RecycleFailure>();
                    },
                };
                P = new TestPlatform(Fs, Shell);
                T.Dir("Papierkorb");
                Job = new InboxJob { Name = "Belege Test", InputDir = T.Dir("Eingang"), ArchiveRoot = T.Dir("Archiv") };
            }

            public bool CanRecycle { set => _canRecycle = value; }
            public IReadOnlyList<string> Recycled { get { lock (_recycled) return _recycled.ToArray(); } }
            public string JobDir => T.P("Einstellungen/Jobs/Belege Test");
            public string Input => Job.InputDir;
            public string Transfer => Job.TransferPath();
            public string Error => Job.ErrorPath();
            public string Originals => Job.OriginalsPath();
            public string Bin => T.P("Papierkorb");
            public TransferStore Store => new(JobDir);
            public ProcessedList Processed => new(JobDir);

            /// <summary>Legt einen Scan im Eingang an (Vorgabe: Inhalt nach dem Namen, eine Minute alt).</summary>
            public string Scan(string name, byte[]? content = null, TimeSpan? age = null)
                => T.File("Eingang/" + name, content ?? Content(name), Clock.UtcNow - (age ?? TimeSpan.FromMinutes(1)));

            public async Task<IntakeResult> Run()
            {
                using var log = new RunLog(JobDir, Clock.UtcNow);   // Zeitzone UTC: Ortszeit = UTC
                return await new InboxIntake(P, Pdf, Clock, JobDir, log).RunAsync(Job, TestContext.Current.CancellationToken);
            }

            /// <summary>Alle Protokolle dieses Jobs hintereinander.</summary>
            public string LogText
            {
                get
                {
                    string dir = Path.Combine(JobDir, RunLog.FolderName);
                    return Directory.Exists(dir) ? string.Join("\n", Directory.GetFiles(dir).OrderBy(f => f, StringComparer.Ordinal).Select(f => File.ReadAllText(f))) : "";
                }
            }

            public void Dispose() => T.Dispose();
        }

        sealed class CrashException : Exception
        {
            public CrashException() : base("Absturz (Test)") { }
        }

        static byte[] Content(string name) => Encoding.UTF8.GetBytes("%PDF-1.7\n% " + name + "\n%%EOF\n");

        static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

        static string Sha(string path) => Sha(File.ReadAllBytes(path));

        /// <summary>Namen der Dateien direkt im Ordner (ohne Unterordner), sortiert; fehlt der Ordner: keine.</summary>
        static string[] Files(string dir)
            => Directory.Exists(dir) ? Directory.GetFiles(dir).Select(f => Path.GetFileName(f)!).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray() : [];

        static string[] Pdfs(string dir) => Files(dir).Where(n => n.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)).ToArray();

        static string[] Lines(string path) => File.ReadAllLines(path, Encoding.UTF8);

        // ---------- fertig geschrieben? (Review Focus 1) ----------

        [Fact]
        public async Task StillWriting_InUse_LeftInInput_NoError()
        {
            string scan = _e.Scan("Scan1.pdf");
            IntakeResult r;
            using (new FileStream(scan, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))   // der Scanner hält die Datei noch offen
                r = await _e.Run();

            Assert.Equal(new IntakeResult(0, 0, 1, 0, null), r);
            Assert.True(File.Exists(scan));
            Assert.Empty(_e.Pdf.Inspected);
            Assert.Empty(Files(_e.Error));
            Assert.Empty(Files(_e.Transfer));
            Assert.Contains("wartet", _e.LogText);

            // freigegeben: der nächste Lauf nimmt sie
            IntakeResult r2 = await _e.Run();
            Assert.Equal(1, r2.ToTransfer);
            Assert.Equal(["Scan1.pdf"], Pdfs(_e.Transfer));
        }

        [Fact]
        public async Task GrowingDuringWait_LeftForNextRun()
        {
            string scan = _e.Scan("Scan1.pdf", age: TimeSpan.FromSeconds(3));
            // während der Wartezeit schreibt der Scanner weiter
            _e.Clock.OnDelay = _ =>
            {
                File.AppendAllText(scan, "weitere Seite");
                File.SetLastWriteTimeUtc(scan, _e.Clock.UtcNow);
            };

            IntakeResult r = await _e.Run();

            Assert.Equal([TimeSpan.FromSeconds(7)], _e.Clock.Delays);
            Assert.Equal(new IntakeResult(0, 0, 1, 0, null), r);
            Assert.True(File.Exists(scan));
            Assert.Empty(_e.Pdf.Inspected);
            Assert.Empty(Files(_e.Error));
            Assert.Contains("wartet", _e.LogText);

            // ruhig geworden: der nächste Lauf verarbeitet sie (ohne erneut zu warten)
            _e.Clock.OnDelay = null;
            _e.Clock.Advance(TimeSpan.FromMinutes(1));
            IntakeResult r2 = await _e.Run();
            Assert.Equal(1, r2.ToTransfer);
            Assert.Single(_e.Clock.Delays);
            Assert.Empty(Files(_e.Input));
        }

        [Fact]
        public async Task Young_WaitsOnce_ThenProcessed()
        {
            _e.Scan("Alt.pdf");
            _e.Scan("Jung3.pdf", age: TimeSpan.FromSeconds(3));
            _e.Scan("Jung6.pdf", age: TimeSpan.FromSeconds(6));

            IntakeResult r = await _e.Run();

            // einmal gewartet, bis die jüngste 10 s alt ist
            Assert.Equal([TimeSpan.FromSeconds(7)], _e.Clock.Delays);
            Assert.Equal(new IntakeResult(3, 0, 0, 0, null), r);
            Assert.Equal(["Alt.pdf", "Jung3.pdf", "Jung6.pdf"], Pdfs(_e.Transfer));
            Assert.Empty(Files(_e.Input));
        }

        [Fact]
        public async Task ModifiedInFuture_WaitsAtMost10s_UnchangedThenProcessed()
        {
            // Uhr des Netzlaufwerks geht vor: höchstens 10 s warten; unverändert geblieben → fertig
            _e.Scan("Scan1.pdf", age: TimeSpan.FromMinutes(-5));

            IntakeResult r = await _e.Run();

            Assert.Equal([TimeSpan.FromSeconds(10)], _e.Clock.Delays);
            Assert.Equal(1, r.ToTransfer);
        }

        // ---------- Prüfung → Fehlerordner ----------

        [Theory]
        [InlineData(PdfVerdict.NotPdf, "Notiz.docx", "die Endung ist nicht .pdf", "kein PDF")]
        [InlineData(PdfVerdict.Damaged, "Scan1.pdf", "Seite 3 lässt sich nicht darstellen", "beschädigt: Seite 3 lässt sich nicht darstellen")]
        [InlineData(PdfVerdict.Password, "Scan1.pdf", "", "kennwortgeschützt")]
        [InlineData(PdfVerdict.ActiveContent, "Scan1.pdf", "JavaScript, eingebettete Datei rechnung.exe", "enthält aktive Inhalte: JavaScript, eingebettete Datei rechnung.exe")]
        [InlineData(PdfVerdict.TooLarge, "Scan1.pdf", "120,0 MB (höchstens 100,0 MB)", "zu groß für den Belegeingang")]
        public async Task Rejected_ToErrorFolder_TxtWithVerbatimReason(PdfVerdict verdict, string name, string detail, string reason)
        {
            byte[] data = Content(name);
            _e.Scan(name, data);
            _e.Pdf.Check(name, FakePdfTools.Rejected(verdict, detail));

            IntakeResult r = await _e.Run();

            Assert.Equal(new IntakeResult(0, 1, 0, 0, null), r);
            Assert.Empty(Files(_e.Input));
            Assert.Empty(Files(_e.Transfer));
            Assert.Empty(_e.Pdf.OcrSources);
            Assert.Equal([name, name + ".txt"], Files(_e.Error));
            Assert.Equal(data, File.ReadAllBytes(Path.Combine(_e.Error, name)));
            Assert.Equal(["Grund: " + reason, "Zeitpunkt: 10.12.2026 12:00", "Job: Belege Test"], Lines(Path.Combine(_e.Error, name + ".txt")));
            Assert.Null(_e.Processed.Find(Sha(data)));
            Assert.Empty(_e.Store.Read());
            Assert.Contains(reason, _e.LogText);
        }

        [Fact]
        public async Task ErrorNameTaken_Suffix2_TxtBeside_NothingOverwritten()
        {
            byte[] old = Encoding.UTF8.GetBytes("alt");
            _e.T.File("Eingang/Fehler/Notiz.docx", old);
            _e.T.File("Eingang/Fehler/Notiz.docx.txt", "Grund: alt");
            _e.T.File("Eingang/Fehler/Notiz (2).docx.txt", "verwaist");   // nur die Begründung belegt: der Name gilt als belegt
            _e.Scan("Notiz.docx");
            _e.Pdf.Check("Notiz.docx", FakePdfTools.Rejected(PdfVerdict.NotPdf, ""));

            await _e.Run();

            Assert.Equal(["Notiz (2).docx.txt", "Notiz (3).docx", "Notiz (3).docx.txt", "Notiz.docx", "Notiz.docx.txt"], Files(_e.Error));
            Assert.Equal(old, File.ReadAllBytes(Path.Combine(_e.Error, "Notiz.docx")));
            Assert.Equal("Grund: alt", File.ReadAllText(Path.Combine(_e.Error, "Notiz.docx.txt")));
            Assert.Equal("verwaist", File.ReadAllText(Path.Combine(_e.Error, "Notiz (2).docx.txt")));
            Assert.Equal("Grund: kein PDF", Lines(Path.Combine(_e.Error, "Notiz (3).docx.txt"))[0]);
        }

        [Fact]
        public async Task Duplicate_ToError_BereitsVerarbeitetAmAls()
        {
            byte[] data = Content("Scan1.pdf");
            _e.Scan("Scan1.pdf", data);
            await _e.Run();
            _e.Clock.Advance(TimeSpan.FromDays(1));

            _e.Scan("Scan1 Kopie.pdf", data);
            IntakeResult r = await _e.Run();

            Assert.Equal(new IntakeResult(0, 1, 0, 0, null), r);
            Assert.Equal(["Scan1.pdf"], Pdfs(_e.Transfer));
            Assert.Single(_e.Store.Read());
            Assert.Equal(["Scan1 Kopie.pdf", "Scan1 Kopie.pdf.txt"], Files(_e.Error));
            Assert.Equal("Grund: bereits verarbeitet am 10.12.2026 als Scan1.pdf", Lines(Path.Combine(_e.Error, "Scan1 Kopie.pdf.txt"))[0]);
            Assert.Single(_e.Pdf.OcrSources);
        }

        // ---------- Ok → Transfer ----------

        [Fact]
        public async Task Ok_ToTransfer_TextRecordEntryOriginal()
        {
            byte[] data = Content("Scan1.pdf");
            string scan = _e.Scan("Scan1.pdf", data);
            DateTime mtime = File.GetLastWriteTimeUtc(scan);

            IntakeResult r = await _e.Run();

            Assert.Equal(new IntakeResult(1, 0, 0, 0, null), r);
            string transfer = Path.Combine(_e.Transfer, "Scan1.pdf");
            Assert.Equal(["Scan1.pdf"], Files(_e.Transfer));   // keine Teildatei übrig
            Assert.Equal(data.Concat(FakePdfTools.OcrMarker).ToArray(), File.ReadAllBytes(transfer));
            // die Texterkennung schrieb in die Teildatei neben dem Ziel
            Assert.Equal(Path.Combine(_e.Transfer, ".Scan1.pdf.aitri-ocr"), Assert.Single(_e.Pdf.OcrTargets));
            string tsha = Sha(transfer);
            Assert.Equal("Text von Scan1.pdf", File.ReadAllText(Path.Combine(_e.JobDir, "Text", tsha + ".txt")));

            ProcessedRecord rec = Assert.IsType<ProcessedRecord>(_e.Processed.Find(Sha(data)));
            Assert.Equal(new ProcessedRecord(Sha(data), _e.Clock.UtcNow, "Scan1.pdf", "Scan1.pdf", null, true, tsha), rec);   // mit der SHA im Transfer (Minor 12)

            TransferEntry entry = Assert.Single(_e.Store.Read());
            Assert.Equal((transfer, tsha, Sha(data), "Scan1.pdf", TransferState.New, _e.Clock.UtcNow, Marks.None),
                (entry.File, entry.Sha, entry.SourceSha, entry.OriginalName, entry.State, entry.AddedUtc, entry.Marks));
            Assert.Null(entry.Proposal);
            Assert.Null(entry.Note);

            // Original unverändert in „Originale“ (Änderungszeit bleibt – nach ihr laufen die Tage)
            Assert.Empty(Files(_e.Input));
            string original = Path.Combine(_e.Originals, "Scan1.pdf");
            Assert.Equal(data, File.ReadAllBytes(original));
            Assert.Equal(mtime, File.GetLastWriteTimeUtc(original));
            Assert.Empty(_e.Recycled);
            Assert.Equal(OcrOptions.Default, _e.Pdf.LastOptions);
        }

        [Fact]
        public async Task Marks_RightsRemovedSignedBlankPages()
        {
            _e.Scan("Scan1.pdf");
            _e.Pdf.Check("Scan1.pdf", FakePdfTools.Ok(signed: true, rightsProtected: true))
                .Result("Scan1.pdf", new OcrResult("x", true, [2], [3], true, false));

            await _e.Run();

            Assert.Equal(Marks.RightsRemoved | Marks.Signed | Marks.BlankPages, Assert.Single(_e.Store.Read()).Marks);
        }

        [Fact]
        public async Task EInvoice_ToTransfer_MarkedEInvoice()
        {
            byte[] data = Content("Rechnung.pdf");
            _e.Scan("Rechnung.pdf", data);
            _e.Pdf.Check("Rechnung.pdf", FakePdfTools.Ok(eInvoiceXml: "factur-x.xml"))
                .Result("Rechnung.pdf", new OcrResult("Rechnung 4711", false, [], [], false, true));

            IntakeResult r = await _e.Run();

            Assert.Equal(1, r.ToTransfer);
            TransferEntry entry = Assert.Single(_e.Store.Read());
            Assert.Equal(Marks.EInvoice, entry.Marks);
            // Byte für Byte übernommen: gleiche SHA-256 wie das Original
            Assert.Equal(data, File.ReadAllBytes(Path.Combine(_e.Transfer, "Rechnung.pdf")));
            Assert.Equal(Sha(data), entry.Sha);
            Assert.Equal(Sha(data), entry.SourceSha);
        }

        [Fact]
        public async Task TransferNameTaken_Suffix2()
        {
            byte[] there = Encoding.UTF8.GetBytes("schon da");
            _e.T.File("Eingang/Transfer/Scan1.pdf", there);
            byte[] data = Content("Scan1.pdf");
            _e.Scan("Scan1.pdf", data);

            await _e.Run();

            Assert.Equal(["Scan1 (2).pdf", "Scan1.pdf"], Pdfs(_e.Transfer));
            Assert.Equal(there, File.ReadAllBytes(Path.Combine(_e.Transfer, "Scan1.pdf")));
            Assert.Equal("Scan1 (2).pdf", _e.Processed.Find(Sha(data))!.TransferName);
            TransferEntry entry = _e.Store.Read().Single(x => x.SourceSha == Sha(data));
            Assert.Equal((Path.Combine(_e.Transfer, "Scan1 (2).pdf"), "Scan1.pdf"), (entry.File, entry.OriginalName));
            // die schon vorhandene Datei bekommt einen eigenen Eintrag (von Hand hineingelegt)
            Assert.Equal(2, _e.Store.Read().Count);
        }

        [Fact]
        public async Task OriginalsNameTaken_Suffix2()
        {
            byte[] older = Encoding.UTF8.GetBytes("älterer Scan");
            _e.T.File("Eingang/Originale/Scan1.pdf", older, _e.Clock.UtcNow.AddDays(-1));
            _e.Scan("Scan1.pdf");

            await _e.Run();

            Assert.Equal(["Scan1 (2).pdf", "Scan1.pdf"], Files(_e.Originals));
            Assert.Equal(older, File.ReadAllBytes(Path.Combine(_e.Originals, "Scan1.pdf")));
        }

        [Fact]
        public async Task OriginalsOnOtherDrive_CopiedVerified_SourceRemoved_NoPartLeft()
        {
            _e.Fs.SameVolumeResult = false;   // „Originale“ und „Fehler“ auf einem anderen Laufwerk: kopieren, prüfen, Quelle löschen
            byte[] data = Content("Scan1.pdf");
            string scan = _e.Scan("Scan1.pdf", data);
            DateTime mtime = File.GetLastWriteTimeUtc(scan);
            _e.Scan("Notiz.docx");
            _e.Pdf.Check("Notiz.docx", FakePdfTools.Rejected(PdfVerdict.NotPdf, ""));

            IntakeResult r = await _e.Run();

            Assert.Equal(new IntakeResult(1, 1, 0, 0, null), r);
            Assert.Empty(Files(_e.Input));
            Assert.Equal(["Scan1.pdf"], Files(_e.Originals));
            Assert.Equal(data, File.ReadAllBytes(Path.Combine(_e.Originals, "Scan1.pdf")));
            Assert.Equal(mtime, File.GetLastWriteTimeUtc(Path.Combine(_e.Originals, "Scan1.pdf")));
            Assert.Equal(["Notiz.docx", "Notiz.docx.txt"], Files(_e.Error));
            Assert.Empty(TempTree.PartFiles(_e.T.Root));
            Assert.True(_e.Processed.Find(Sha(data))!.OriginalMoved);
        }

        [Theory]
        [InlineData("gelöscht, aber Fehler gemeldet")]
        [InlineData("Quelle schon weg")]
        [InlineData("Quelle bleibt")]
        [InlineData("Quelle nicht prüfbar")]
        public async Task OtherDrive_SourceDeleteFails_OnlyCopyNeverDeleted(string outcome)
        {
            // über Laufwerke: Kopie geprüft und umbenannt, dann scheitert das Löschen der Quelle – auf SMB auch dann, wenn es gelang
            _e.Fs.SameVolumeResult = false;
            byte[] data = Content("Scan1.pdf");
            string scan = _e.Scan("Scan1.pdf", data);
            string copy = Path.Combine(_e.Originals, "Scan1.pdf");
            bool deleteHit = false, statFails = false;
            _e.Fs.BeforeCall = (m, p) =>
            {
                if (!string.Equals(p, scan, StringComparison.OrdinalIgnoreCase)) return;
                if (m == nameof(IFileSystem.Stat) && statFails)
                {
                    statFails = false;
                    throw new FsException(FsError.NetworkUnreachable, p, "Netzwerkpfad nicht erreichbar");
                }
                if (m != nameof(IFileSystem.DeleteFile) || deleteHit) return;
                deleteHit = true;
                switch (outcome)
                {
                    case "gelöscht, aber Fehler gemeldet":
                        File.Delete(scan);
                        throw new FsException(FsError.NetworkUnreachable, p, "Netzwerkpfad nicht erreichbar");
                    case "Quelle schon weg":
                        File.Delete(scan);
                        throw new FsException(FsError.NotFound, p, "Nicht (mehr) vorhanden");
                    case "Quelle bleibt":
                        throw new FsException(FsError.InUse, p, "Wird gerade von einem anderen Programm verwendet");
                    default:
                        statFails = true;
                        throw new FsException(FsError.NetworkUnreachable, p, "Netzwerkpfad nicht erreichbar");
                }
            };

            IntakeResult r = await _e.Run();

            Assert.True(deleteHit);
            Assert.Empty(TempTree.PartFiles(_e.T.Root));
            Assert.Equal(["Scan1.pdf"], Pdfs(_e.Transfer));
            switch (outcome)
            {
                case "gelöscht, aber Fehler gemeldet":
                case "Quelle schon weg":
                    // die Quelle ist weg: verschoben – die Kopie ist jetzt das einzige Exemplar und bleibt
                    Assert.Equal(new IntakeResult(1, 0, 0, 0, null), r);
                    Assert.False(File.Exists(scan));
                    Assert.Equal(data, File.ReadAllBytes(copy));
                    Assert.True(_e.Processed.Find(Sha(data))!.OriginalMoved);
                    break;
                case "Quelle bleibt":
                    // die Quelle ist noch da: die eben angelegte Kopie kommt wieder weg, die Datei wartet
                    Assert.Equal(new IntakeResult(1, 0, 1, 0, null), r);
                    Assert.True(File.Exists(scan));
                    Assert.Empty(Files(_e.Originals));
                    _e.Fs.BeforeCall = null;
                    Assert.Equal(new IntakeResult(0, 0, 0, 0, null), await _e.Run());
                    Assert.Equal(["Scan1.pdf"], Files(_e.Originals));
                    Assert.False(File.Exists(scan));
                    break;
                default:
                    // nicht zu klären: beide Exemplare bleiben (lieber doppelt als verloren)
                    Assert.Equal(new IntakeResult(1, 0, 1, 0, null), r);
                    Assert.True(File.Exists(scan));
                    Assert.Equal(data, File.ReadAllBytes(copy));
                    Assert.Contains("beide", _e.LogText);
                    Assert.False(_e.Processed.Find(Sha(data))!.OriginalMoved);
                    break;
            }
        }

        [Fact]
        public async Task MoveToErrorFails_FileStays_NoTxt_NextRunRetries()
        {
            string scan = _e.Scan("Notiz.docx");
            _e.Pdf.Check("Notiz.docx", FakePdfTools.Rejected(PdfVerdict.NotPdf, ""));
            _e.Fs.FailAt(nameof(IFileSystem.Rename), 1, FsError.AccessDenied);

            IntakeResult r = await _e.Run();

            Assert.Equal(new IntakeResult(0, 0, 1, 0, null), r);
            Assert.True(File.Exists(scan));
            Assert.Empty(Files(_e.Error));

            IntakeResult r2 = await _e.Run();
            Assert.Equal(1, r2.ToError);
            Assert.Equal(["Notiz.docx", "Notiz.docx.txt"], Files(_e.Error));
        }

        // ---------- Abbruch zwischen den Schritten (Review Focus 2) ----------

        [Fact]
        public async Task CrashAfterTransfer_NextRun_FinishesOriginal_NoDuplicateError()
        {
            byte[] data = Content("Scan1.pdf");
            string scan = _e.Scan("Scan1.pdf", data);
            // Absturz beim Wegräumen des Originals – die Datei liegt schon im Transferordner
            _e.Fs.BeforeCall = (m, p) =>
            {
                if (m == nameof(IFileSystem.Rename) && string.Equals(p, scan, StringComparison.OrdinalIgnoreCase)) throw new CrashException();
            };
            await Assert.ThrowsAsync<CrashException>(() => _e.Run());

            Assert.True(File.Exists(scan));
            Assert.Equal(["Scan1.pdf"], Pdfs(_e.Transfer));
            Assert.False(_e.Processed.Find(Sha(data))!.OriginalMoved);

            _e.Fs.BeforeCall = null;
            IntakeResult r = await _e.Run();

            Assert.Equal(0, r.ToError);
            Assert.Empty(Files(_e.Error));
            Assert.Empty(Files(_e.Input));
            Assert.Equal(["Scan1.pdf"], Pdfs(_e.Transfer));
            Assert.Equal(["Scan1.pdf"], Files(_e.Originals));
            Assert.Single(_e.Store.Read());
            Assert.True(_e.Processed.Find(Sha(data))!.OriginalMoved);
            Assert.Single(_e.Pdf.OcrSources);   // nicht noch einmal erkannt
        }

        [Fact]
        public async Task CrashBeforeTransferRename_NextRun_ProcessesAgain_NoDuplicate()
        {
            byte[] data = Content("Scan1.pdf");
            string scan = _e.Scan("Scan1.pdf", data);
            // Absturz beim Umbenennen der Teildatei auf den Scan-Namen – Verarbeitet.json kennt die Datei schon
            _e.Fs.BeforeCall = (m, p) =>
            {
                if (m == nameof(IFileSystem.Rename) && p.EndsWith(".aitri-ocr", StringComparison.OrdinalIgnoreCase)) throw new CrashException();
            };
            await Assert.ThrowsAsync<CrashException>(() => _e.Run());

            Assert.True(File.Exists(scan));
            Assert.Empty(Pdfs(_e.Transfer));
            Assert.NotNull(_e.Processed.Find(Sha(data)));

            _e.Fs.BeforeCall = null;
            IntakeResult r = await _e.Run();

            Assert.Equal(new IntakeResult(1, 0, 0, 0, null), r);
            Assert.Empty(Files(_e.Error));
            Assert.Empty(Files(_e.Input));
            Assert.Equal(["Scan1.pdf"], Pdfs(_e.Transfer));
            TransferEntry entry = Assert.Single(_e.Store.Read());
            Assert.Equal(Path.Combine(_e.Transfer, "Scan1.pdf"), entry.File);
            Assert.True(_e.Processed.Find(Sha(data))!.OriginalMoved);
            // die liegen gebliebene Teildatei des Absturzes wird nie überschrieben: der zweite Versuch nimmt einen anderen Namen
            Assert.Equal(2, _e.Pdf.OcrTargets.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.True(File.Exists(_e.Pdf.OcrTargets[0]));
        }

        [Fact]
        public async Task OriginalMoveFails_TransferKept_OriginalWaits_NextRunFinishes()
        {
            byte[] data = Content("Scan1.pdf");
            string scan = _e.Scan("Scan1.pdf", data);
            _e.Fs.FailAt(nameof(IFileSystem.Rename), 2, FsError.InUse);   // 1. Teildatei → Scan-Name, 2. Original → „Originale“

            IntakeResult r = await _e.Run();

            // im Transfer angekommen, das Original wartet im Eingang
            Assert.Equal(new IntakeResult(1, 0, 1, 0, null), r);
            Assert.True(File.Exists(scan));
            Assert.Equal(["Scan1.pdf"], Pdfs(_e.Transfer));
            Assert.Single(_e.Store.Read());
            Assert.False(_e.Processed.Find(Sha(data))!.OriginalMoved);

            IntakeResult r2 = await _e.Run();

            Assert.Equal(new IntakeResult(0, 0, 0, 0, null), r2);
            Assert.Empty(Files(_e.Input));
            Assert.Equal(["Scan1.pdf"], Files(_e.Originals));
            Assert.Equal(["Scan1.pdf"], Pdfs(_e.Transfer));
            Assert.Single(_e.Store.Read());
            Assert.Empty(Files(_e.Error));
            Assert.True(_e.Processed.Find(Sha(data))!.OriginalMoved);
        }

        [Fact]
        public async Task CrashAfterOriginalMoved_RecordSettled_DuplicateStillRejected()
        {
            byte[] data = Content("Scan1.pdf");
            _e.Scan("Scan1.pdf", data);
            await _e.Run();
            // wie ein Absturz zwischen dem Wegräumen des Originals und dem Vermerk in Verarbeitet.json
            ProcessedRecord rec = _e.Processed.Find(Sha(data))!;
            _e.Processed.Upsert(rec with { OriginalMoved = false });

            await _e.Run();
            Assert.True(_e.Processed.Find(Sha(data))!.OriginalMoved);

            // derselbe Scan noch einmal: „bereits verarbeitet“, nicht still weggeräumt
            _e.Scan("Scan1.pdf", data);
            IntakeResult r = await _e.Run();
            Assert.Equal(1, r.ToError);
            Assert.Equal(["Scan1.pdf", "Scan1.pdf.txt"], Files(_e.Error));
        }

        [Fact]
        public async Task StaleRecord_TransferMissing_OriginalGone_Removed()
        {
            // abgebrochener Lauf ohne Datei im Transfer, und das Original ist nicht mehr im Eingang: der Vermerk wird entfernt
            byte[] data = Content("Scan1.pdf");
            _e.Processed.Upsert(new ProcessedRecord(Sha(data), _e.Clock.UtcNow, "Scan1.pdf", "Scan1.pdf", null, false));

            await _e.Run();
            Assert.Null(_e.Processed.Find(Sha(data)));

            // kommt der Scan wieder, ist er kein Duplikat
            _e.Scan("Scan1.pdf", data);
            IntakeResult r = await _e.Run();
            Assert.Equal(new IntakeResult(1, 0, 0, 0, null), r);
        }

        /// <summary>
        /// Minor 4 (Konzept 5.2 Nr. 4): Setzt der nächste Lauf einen abgebrochenen fort (Datei schon im Transfer, Eintrag fehlt), trägt der
        /// neue Eintrag „Rechteschutz entfernt“ wie beim ungestörten Lauf – abgeleitet aus der Prüfung (Rechteschutz, nicht signiert, keine
        /// E-Rechnung).
        /// </summary>
        [Fact]
        public async Task Resume_RightsProtected_KeepsRightsRemovedMark()
        {
            byte[] data = Content("Scan1.pdf");
            string scan = _e.Scan("Scan1.pdf", data);
            _e.Pdf.Check("Scan1.pdf", FakePdfTools.Ok(rightsProtected: true));
            _e.Pdf.Result("Scan1.pdf", new OcrResult("Text", true, [], [], RightsRemoved: true, LeftUnchanged: false));
            // Absturz beim Wegräumen des Originals; dazu fehlt der Eintrag (wie nach einem Absturz zwischen Umbenennen und Eintrag)
            _e.Fs.BeforeCall = (m, p) =>
            {
                if (m == nameof(IFileSystem.Rename) && string.Equals(p, scan, StringComparison.OrdinalIgnoreCase)) throw new CrashException();
            };
            await Assert.ThrowsAsync<CrashException>(() => _e.Run());
            Assert.True(Assert.Single(_e.Store.Read()).Marks.HasFlag(Marks.RightsRemoved));
            _e.Store.Update(list => list.Clear());
            _e.Fs.BeforeCall = null;

            await _e.Run();

            TransferEntry entry = Assert.Single(_e.Store.Read());
            Assert.Equal(Path.Combine(_e.Transfer, "Scan1.pdf"), entry.File);
            Assert.True(entry.Marks.HasFlag(Marks.RightsRemoved), entry.Marks.ToString());
            Assert.Single(_e.Pdf.OcrSources);   // fortgesetzt, nicht noch einmal erkannt
        }

        /// <summary>
        /// Minor 12: Ein abgebrochener Vermerk (Original noch im Eingang, Umbenennen in den Transfer scheiterte) gilt nur dann als im Transfer
        /// angekommen, wenn die Datei unter dem vermerkten Namen auch die vermerkte ist (SHA-256). Liegt dort inzwischen ein anderer Beleg gleichen
        /// Namens, wird der Scan neu verarbeitet – nicht als „fertig“ nach „Originale“ geräumt, wo er aus dem Ablauf fiele.
        /// </summary>
        [Fact]
        public async Task StaleRecord_OtherFileUnderTransferName_ProcessedAgain()
        {
            byte[] data = Content("Scan1.pdf");
            string scan = _e.Scan("Scan1.pdf", data);
            _e.Fs.FailAt(nameof(IFileSystem.Rename), 1, FsError.AccessDenied);   // Teildatei → Scan-Name scheitert, nach dem Vermerk
            IntakeResult first = await _e.Run();
            Assert.Equal(1, first.Waiting);
            Assert.True(File.Exists(scan));
            Assert.False(_e.Processed.Find(Sha(data))!.OriginalMoved);
            Assert.Empty(Pdfs(_e.Transfer));
            // ein anderer Beleg kommt unter demselben Namen in den Transfer (von Hand, oder ein bisheriger Eingang mit gleichem Scannernamen)
            byte[] otherData = Content("ein ganz anderer Beleg");
            string other = _e.T.File("Eingang/Transfer/Scan1.pdf", otherData);

            IntakeResult r = await _e.Run();

            Assert.Equal(1, r.ToTransfer);
            Assert.Equal(["Scan1 (2).pdf", "Scan1.pdf"], Pdfs(_e.Transfer));
            Assert.Equal(otherData, File.ReadAllBytes(other));
            Assert.Empty(Files(_e.Input));
            Assert.Equal(["Scan1.pdf"], Files(_e.Originals));
            TransferEntry mine = _e.Store.Read().Single(e => SameText(e.SourceSha, Sha(data)));
            Assert.Equal(Path.Combine(_e.Transfer, "Scan1 (2).pdf"), mine.File);
            Assert.Equal(2, _e.Pdf.OcrSources.Count);   // neu erkannt
        }

        static bool SameText(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        // ---------- Texterkennung ----------

        [Fact]
        public async Task OcrFails_ThirdTime_ErrorFolder()
        {
            byte[] data = Content("Scan1.pdf");
            string scan = _e.Scan("Scan1.pdf", data);
            _e.Pdf.OcrThrows("Scan1.pdf", new OcrException("Tesseract ist abgestürzt"));

            Assert.Equal(new IntakeResult(0, 0, 0, 1, null), await _e.Run());
            Assert.Equal(1, new OcrAttempts(_e.JobDir).Count(Sha(data)));
            Assert.Equal(new IntakeResult(0, 0, 0, 1, null), await _e.Run());
            Assert.True(File.Exists(scan));
            Assert.Empty(Files(_e.Error));
            Assert.Equal(2, new OcrAttempts(_e.JobDir).Count(Sha(data)));

            IntakeResult r3 = await _e.Run();

            Assert.Equal(new IntakeResult(0, 1, 0, 0, null), r3);
            Assert.Empty(Files(_e.Input));
            Assert.Empty(Files(_e.Transfer));
            Assert.Equal(["Scan1.pdf", "Scan1.pdf.txt"], Files(_e.Error));
            Assert.Equal("Grund: Texterkennung fehlgeschlagen: Tesseract ist abgestürzt", Lines(Path.Combine(_e.Error, "Scan1.pdf.txt"))[0]);
            Assert.Equal(0, new OcrAttempts(_e.JobDir).Count(Sha(data)));
            Assert.Null(_e.Processed.Find(Sha(data)));
        }

        [Fact]
        public async Task OcrFailsOnce_ThenSucceeds_AttemptsCleared()
        {
            byte[] data = Content("Scan1.pdf");
            _e.Scan("Scan1.pdf", data);
            _e.Pdf.OcrThrows("Scan1.pdf", new OcrException("Zeitgrenze"));
            await _e.Run();
            _e.Pdf.OcrThrows("Scan1.pdf", null);

            IntakeResult r = await _e.Run();

            Assert.Equal(1, r.ToTransfer);
            Assert.Equal(0, new OcrAttempts(_e.JobDir).Count(Sha(data)));
        }

        [Fact]
        public async Task TesseractMissing_FilesStay_NoAttemptCounted()
        {
            string a = _e.Scan("Scan1.pdf"), b = _e.Scan("Scan2.pdf");
            _e.Pdf.UnavailableMessage = "Tesseract fehlt.";

            IntakeResult r = await _e.Run();

            Assert.Equal(new IntakeResult(0, 0, 2, 0, "Tesseract fehlt."), r);
            Assert.True(File.Exists(a) && File.Exists(b));
            Assert.Equal(1, _e.Pdf.UnavailableCalls);   // einmal je Lauf
            Assert.Empty(_e.Pdf.Inspected);
            Assert.Empty(_e.Pdf.OcrSources);
            Assert.False(File.Exists(Path.Combine(_e.JobDir, OcrAttempts.FileName)));
            Assert.Empty(Files(_e.Error));
            Assert.Contains("Tesseract fehlt.", _e.LogText);
        }

        [Fact]
        public async Task EmptyInput_ToolsNotAsked()
        {
            Assert.Equal(new IntakeResult(0, 0, 0, 0, null), await _e.Run());
            Assert.Equal(0, _e.Pdf.UnavailableCalls);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task PdfToolCannotStart_FilesStay_NoAttemptCounted(bool duringInspection)
        {
            // so meldet IsolatedPdfTools ein Werkzeug, das nicht startet (AppLocker/WDAC), fehlt oder unvollständig ist (Aitri.Pdf.Tests)
            const string Why = "Das Programm zur Texterkennung (Tesseract) lässt sich nicht starten: von einer Richtlinie gesperrt";
            byte[] data = Content("Scan1.pdf");
            string scan = _e.Scan("Scan1.pdf", data), second = _e.Scan("Scan2.pdf");
            var e = new PdfToolsUnavailableException(scan, Why);
            if (duringInspection) _e.Pdf.InspectThrows("Scan1.pdf", e);
            else _e.Pdf.OcrThrows("Scan1.pdf", e);

            for (int i = 0; i < 4; i++)
                Assert.Equal(new IntakeResult(0, 0, 2, 0, Why), await _e.Run());

            // nach dem ersten Fehlschlag wird im Lauf nichts weiter versucht – die zweite Datei wartet ebenso
            Assert.True(File.Exists(scan) && File.Exists(second));
            Assert.DoesNotContain(_e.Pdf.Inspected, p => p.EndsWith("Scan2.pdf", StringComparison.Ordinal));
            Assert.Empty(Files(_e.Error));
            Assert.Empty(Files(_e.Transfer));   // auch keine Teildatei
            Assert.Equal(0, new OcrAttempts(_e.JobDir).Count(Sha(data)));
            Assert.False(File.Exists(Path.Combine(_e.JobDir, OcrAttempts.FileName)));
            Assert.Null(_e.Processed.Find(Sha(data)));
            Assert.Contains("lässt sich nicht starten", _e.LogText);

            // wieder verfügbar: beide werden verarbeitet
            _e.Pdf.InspectThrows("Scan1.pdf", null).OcrThrows("Scan1.pdf", null);
            Assert.Equal(new IntakeResult(2, 0, 0, 0, null), await _e.Run());
        }

        [Fact]
        public async Task FileUnreadable_Waits_NoAttempt_OthersContinue()
        {
            // eine Datei, die sich nicht lesen lässt (kein Werkzeugproblem): sie wartet, die anderen laufen weiter
            string scan = _e.Scan("Scan1.pdf");
            _e.Scan("Scan2.pdf");
            _e.Pdf.InspectThrows("Scan1.pdf", new FsException(FsError.AccessDenied, scan, "Zugriff verweigert"));

            IntakeResult r = await _e.Run();

            Assert.Equal(new IntakeResult(1, 0, 1, 0, null), r);
            Assert.True(File.Exists(scan));
            Assert.Empty(Files(_e.Error));
        }

        [Fact]
        public async Task IsInUseAccessDenied_Waits_NoErrorNoAttempt()
        {
            // IsInUse meldet einen anderen Fehler als eine Freigabeverletzung (Zugriff verweigert): noch nicht bereit, nie Fehlerordner
            string scan = _e.Scan("Scan1.pdf");
            _e.Fs.FailAt(nameof(IFileSystem.IsInUse), 1, FsError.AccessDenied, persistent: true);

            for (int i = 0; i < 3; i++)
                Assert.Equal(new IntakeResult(0, 0, 1, 0, null), await _e.Run());

            Assert.True(File.Exists(scan));
            Assert.Empty(_e.Pdf.Inspected);
            Assert.False(Directory.Exists(_e.Error));
            Assert.False(File.Exists(Path.Combine(_e.JobDir, OcrAttempts.FileName)));
            Assert.Contains("wartet", _e.LogText);
        }

        // ---------- Originale ----------

        [Fact]
        public async Task KeepOriginalsOff_Recycled()
        {
            _e.Job.KeepOriginals = false;
            byte[] data = Content("Scan1.pdf");
            string scan = _e.Scan("Scan1.pdf", data);

            await _e.Run();

            Assert.Equal([scan], _e.Recycled);
            Assert.Empty(Files(_e.Input));
            Assert.Empty(Files(_e.Originals));
            Assert.True(_e.Processed.Find(Sha(data))!.OriginalMoved);
            Assert.Null(Assert.Single(_e.Store.Read()).Note);
        }

        [Fact]
        public async Task NoRecycleBin_KeptInOriginals_Noted()
        {
            _e.Job.KeepOriginals = false;
            _e.CanRecycle = false;
            byte[] data = Content("Scan1.pdf");
            _e.Scan("Scan1.pdf", data);

            await _e.Run();

            Assert.Empty(_e.Shell.RecycleCalls);
            Assert.Equal(["Scan1.pdf"], Files(_e.Originals));
            Assert.Equal(data, File.ReadAllBytes(Path.Combine(_e.Originals, "Scan1.pdf")));
            Assert.Contains("Papierkorb", Assert.Single(_e.Store.Read()).Note);
            Assert.True(_e.Processed.Find(Sha(data))!.OriginalMoved);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task OriginalKeptDaysInOriginals_NotByModifiedTime(bool canRecycle)
        {
            // eine gespeicherte Rechnung aus einer E-Mail: Änderungszeit 60 Tage alt – sie bleibt trotzdem 30 Tage in „Originale“
            _e.CanRecycle = canRecycle;
            _e.Scan("Rechnung.pdf", age: TimeSpan.FromDays(60));

            await _e.Run();
            string original = Path.Combine(_e.Originals, "Rechnung.pdf");
            Assert.True(File.Exists(original));
            Assert.Empty(_e.Shell.RecycleCalls);
            Assert.Empty(JobStatus.Load(_e.JobDir).OriginalsToDelete);

            _e.Clock.Advance(TimeSpan.FromDays(29));
            await _e.Run();
            Assert.True(File.Exists(original));
            Assert.Empty(_e.Shell.RecycleCalls);
            Assert.Empty(JobStatus.Load(_e.JobDir).OriginalsToDelete);

            _e.Clock.Advance(TimeSpan.FromDays(2));   // 31 Tage in „Originale“
            await _e.Run();
            if (canRecycle)
            {
                Assert.Equal([original], _e.Recycled);
                Assert.False(File.Exists(original));
            }
            else
            {
                Assert.True(File.Exists(original));
                Assert.Equal([original], JobStatus.Load(_e.JobDir).OriginalsToDelete);
            }
        }

        /// <summary>
        /// I1: Ablaufen lassen nur, was der Eingang selbst nach „Originale“ gebracht und vermerkt hat (Originale.json). Was schon dort lag oder
        /// von Hand hineingelegt wurde, bleibt – nie in den Papierkorb, nie vorgemerkt, nie vermerkt –, auch nach über einem Jahr. Ein vermerktes
        /// Original läuft nach seiner Liegezeit ab: in den Papierkorb bzw. ohne Papierkorb nur vorgemerkt (nie endgültig gelöscht); von Hand
        /// entfernt, entfällt die Vormerkung.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task OnlyRecordedOriginalsExpire_ForeignFilesStay(bool canRecycle)
        {
            _e.CanRecycle = canRecycle;
            string foreign = _e.T.File("Eingang/Originale/Fremd.pdf", Content("Fremd.pdf"), _e.Clock.UtcNow.AddDays(-400));
            _e.Scan("Scan1.pdf");
            await _e.Run();
            string original = Path.Combine(_e.Originals, "Scan1.pdf");
            Assert.True(File.Exists(original));

            _e.Clock.Advance(TimeSpan.FromDays(2));
            string later = _e.T.File("Eingang/Originale/Später.pdf", Content("Später.pdf"), _e.Clock.UtcNow);
            _e.Clock.Advance(TimeSpan.FromDays(400));
            await _e.Run();
            await _e.Run();   // ein zweiter Lauf trägt nichts doppelt ein

            Assert.True(File.Exists(foreign));
            Assert.True(File.Exists(later));
            Dictionary<string, DateTime> since = new OriginalsSince(_e.JobDir, StringComparer.OrdinalIgnoreCase).Read();
            Assert.DoesNotContain(foreign, since.Keys);
            Assert.DoesNotContain(later, since.Keys);
            if (canRecycle)
            {
                Assert.Equal([original], _e.Recycled);
                Assert.False(File.Exists(original));
                Assert.Empty(JobStatus.Load(_e.JobDir).OriginalsToDelete);
            }
            else
            {
                Assert.Empty(_e.Shell.RecycleCalls);
                Assert.True(File.Exists(original));   // nie endgültig gelöscht – nur zur Rückfrage vorgemerkt
                Assert.Equal([original], JobStatus.Load(_e.JobDir).OriginalsToDelete);

                // von Hand entfernt: der Vermerk entfällt
                File.Delete(original);
                await _e.Run();
                Assert.Empty(JobStatus.Load(_e.JobDir).OriginalsToDelete);
            }
        }

        // ---------- was nie als Eingang gilt ----------

        [Fact]
        public async Task ConfiguredSubfolders_NeverRead()
        {
            DateTime recent = _e.Clock.UtcNow.AddDays(-1);
            string[] kept =
            [
                _e.T.File("Eingang/Transfer/T.pdf", Content("T.pdf"), recent),
                _e.T.File("Eingang/Fehler/F.pdf", Content("F.pdf"), recent),
                _e.T.File("Eingang/Originale/O.pdf", Content("O.pdf"), recent),
                _e.T.File("Eingang/Privat/P.pdf", Content("P.pdf"), recent),
            ];
            // eigene Ordner außerhalb des Eingangs: auch dort wird nichts als Eingang gelesen
            _e.Job.ErrorDir = _e.T.Dir("Woanders/Fehler");
            string own = _e.T.File("Woanders/Fehler/W.pdf", Content("W.pdf"), recent);

            IntakeResult r = await _e.Run();

            Assert.Equal(new IntakeResult(0, 0, 0, 0, null), r);
            Assert.Empty(_e.Pdf.Inspected);
            Assert.All(kept.Append(own), p => Assert.True(File.Exists(p), p));
            Assert.Equal(["F.pdf"], Files(_e.T.P("Eingang/Fehler")));
        }

        [Theory]
        [InlineData("Fehler = Eingang")]
        [InlineData("Originale = Eingang")]
        [InlineData("Transfer = Eingang")]
        [InlineData("Eingang im Transfer")]
        [InlineData("Eingang in Originale")]
        [InlineData("Transfer = Fehler")]
        [InlineData("Originale = Fehler")]
        [InlineData("bisheriger Eingang = Transfer")]
        [InlineData("bisheriger Transfer = Fehler")]
        public async Task ConflictingFolders_RunAborted_NothingTouched(string conflict)
        {
            string parent = _e.T.Dir("Ablage"), input = _e.T.Dir("Ablage/Scan");
            _e.Job.InputDir = input;
            switch (conflict)
            {
                case "Fehler = Eingang": _e.Job.ErrorDir = input; break;
                case "Originale = Eingang": _e.Job.OriginalsDir = input + Path.DirectorySeparatorChar; break;   // auch anders geschrieben
                case "Transfer = Eingang": _e.Job.TransferDir = input.ToUpperInvariant(); break;
                case "Eingang im Transfer": _e.Job.TransferDir = parent; break;
                case "Eingang in Originale": _e.Job.OriginalsDir = parent; break;
                case "Transfer = Fehler": _e.Job.ErrorDir = _e.Job.TransferPath(); break;
                case "Originale = Fehler": _e.Job.OriginalsDir = _e.T.Dir("Gemeinsam"); _e.Job.ErrorDir = _e.T.Dir("Gemeinsam"); break;
                case "bisheriger Eingang = Transfer": _e.Job.Legacy.Input = _e.Job.TransferPath(); break;
                case "bisheriger Transfer = Fehler": _e.Job.Legacy.Transfer = _e.Job.ErrorPath(); break;
            }
            string scan = _e.T.File("Ablage/Scan/Scan1.pdf", Content("Scan1.pdf"), _e.Clock.UtcNow.AddMinutes(-1));
            string other = _e.T.File("Ablage/Alt.pdf", Content("Alt.pdf"), _e.Clock.UtcNow.AddDays(-400));
            string[] before = TempTree.Snapshot(_e.T.Root);

            IntakeResult r = await _e.Run();

            Assert.Equal((0, 0, 0, 0, (string?)null), (r.ToTransfer, r.ToError, r.Waiting, r.OcrFailed, r.OcrUnavailable));
            Assert.NotNull(r.Aborted);
            Assert.Contains("Ordner", r.Aborted);
            Assert.Contains(r.Aborted!, _e.LogText);
            Assert.True(File.Exists(scan) && File.Exists(other));
            Assert.Empty(_e.Pdf.Inspected);
            Assert.Equal(0, _e.Pdf.UnavailableCalls);
            Assert.Empty(_e.Shell.RecycleCalls);
            // nichts angefasst: keine Dateien bewegt oder angelegt, keine Listen geschrieben – im Job-Ordner nur das Protokoll
            Assert.Equal(before, TempTree.Snapshot(_e.T.Root).Where(p => !p.StartsWith("Einstellungen", StringComparison.Ordinal)));
            Assert.Equal([RunLog.FolderName], Directory.GetFileSystemEntries(_e.JobDir).Select(p => Path.GetFileName(p)));
        }

        [Fact]
        public async Task DefaultSubfoldersInsideInput_NoConflict()
        {
            // die Vorgaben (Transfer, Fehler, Originale als Unterordner des Eingangs) und eigene Ordner daneben sind in Ordnung
            _e.Scan("Scan1.pdf");
            Assert.Equal(new IntakeResult(1, 0, 0, 0, null), await _e.Run());
            _e.Job.TransferDir = _e.T.Dir("Woanders/Transfer");
            _e.Job.OriginalsDir = _e.T.Dir("Eingang/Unter/Originale");
            _e.Scan("Scan2.pdf");
            Assert.Null((await _e.Run()).Aborted);
        }

        [Fact]
        public async Task UndoHelperFolderAndPartFiles_Ignored()
        {
            string[] kept =
            [
                _e.T.File("Eingang/.aitri-undo-1a2b3c4d/Scan9.pdf", Content("Scan9.pdf")),
                _e.Scan(".Scan2.pdf.1a2b3c4d.aitri-part"),
                _e.Scan(".Scan3.pdf.1a2b3c4d.aitri-ren"),
                _e.Scan(".Scan4.pdf.aitri-ocr"),
                _e.Scan(".Scan5.pdf.1A2B3C4D-2.AITRI-PART"),
                _e.Scan("desktop.ini"),
            ];
            File.SetAttributes(kept[^1], FileAttributes.Hidden | FileAttributes.System);   // Ordnereinstellungen von Windows

            IntakeResult r = await _e.Run();

            Assert.Equal(new IntakeResult(0, 0, 0, 0, null), r);
            Assert.Empty(_e.Pdf.Inspected);
            Assert.All(kept, p => Assert.True(File.Exists(p), p));
            Assert.False(Directory.Exists(_e.Error));
            Assert.Equal(0, _e.Pdf.UnavailableCalls);
        }

        // ---------- Abgleich des Transferordners ----------

        [Fact]
        public async Task HandPlacedFile_NewEntry()
        {
            byte[] hand = Encoding.UTF8.GetBytes("%PDF von Hand");
            string path = _e.T.File("Eingang/Transfer/Hand.pdf", hand);
            _e.T.File("Eingang/Transfer/Notiz.txt", "kein PDF – bleibt unbeachtet");
            _e.T.File("Eingang/Transfer/Unter/Tief.pdf", "Unterordner – unbeachtet");

            await _e.Run();

            TransferEntry e = Assert.Single(_e.Store.Read());
            Assert.Equal((path, Sha(hand), "", "Hand.pdf", TransferState.New, _e.Clock.UtcNow), (e.File, e.Sha, e.SourceSha, e.OriginalName, e.State, e.AddedUtc));

            // dort umbenannt: alter Eintrag weg, neuer Eintrag
            string renamed = Path.Combine(_e.Transfer, "Umbenannt.pdf");
            File.Move(path, renamed);
            await _e.Run();
            e = Assert.Single(_e.Store.Read());
            Assert.Equal((renamed, Sha(hand), TransferState.New), (e.File, e.Sha, e.State));

            // Inhalt ersetzt (gleicher Name, andere SHA): neuer Eintrag statt des alten Vorschlags
            _e.Store.Update(list =>
            {
                list[0].State = TransferState.Proposed;
                list[0].Proposal = new Proposal { Name = "Alt - Vorschlag - 261210.pdf" };
            });
            byte[] other = Encoding.UTF8.GetBytes("%PDF anderer Inhalt");
            File.WriteAllBytes(renamed, other);
            await _e.Run();
            e = Assert.Single(_e.Store.Read());
            Assert.Equal((renamed, Sha(other), TransferState.New), (e.File, e.Sha, e.State));
            Assert.Null(e.Proposal);

            // unveränderte Datei: Eintrag bleibt, wie er ist
            _e.Store.Update(list => list[0].State = TransferState.Proposed);
            await _e.Run();
            Assert.Equal(TransferState.Proposed, Assert.Single(_e.Store.Read()).State);
        }

        [Fact]
        public async Task EntryWithoutFile_Removed_ExceptFiledAndFiling()
        {
            DateTime t = _e.Clock.UtcNow;
            _e.Store.Update(list =>
            {
                foreach (TransferState s in Enum.GetValues<TransferState>())
                    list.Add(new TransferEntry { File = Path.Combine(_e.Transfer, s + ".pdf"), Sha = "ab", State = s, AddedUtc = t });
                // Eintrag in einem Ordner, der nicht (mehr) eingestellt ist: ohne Datei entfernt
                list.Add(new TransferEntry { File = _e.T.P("Weg/Alt.pdf"), Sha = "cd", State = TransferState.Proposed, AddedUtc = t });
            });

            await _e.Run();

            Assert.Equal([TransferState.Filing, TransferState.Filed], _e.Store.Read().Select(x => x.State).OrderBy(s => s).ToArray());
        }

        [Fact]
        public async Task TransferFolderUnreadable_EntriesKept()
        {
            _e.Store.Update(list => list.Add(new TransferEntry { File = Path.Combine(_e.Transfer, "Scan1.pdf"), Sha = "ab", State = TransferState.Proposed }));
            _e.Fs.BeforeCall = (m, p) =>
            {
                if (m == nameof(IFileSystem.Enumerate) && string.Equals(p, _e.Transfer, StringComparison.OrdinalIgnoreCase))
                    throw new FsException(FsError.NetworkUnreachable, p, "Netzwerkpfad nicht erreichbar");
            };

            await _e.Run();

            Assert.Single(_e.Store.Read());
        }

        // ---------- bisherige Ordner ----------

        [Fact]
        public async Task LegacyInput_ProcessedThenDropped()
        {
            string old = _e.T.Dir("AlterEingang");
            DateTime t = _e.Clock.UtcNow.AddMinutes(-1);
            string a = _e.T.File("AlterEingang/A.pdf", Content("A.pdf"), t), b = _e.T.File("AlterEingang/B.pdf", Content("B.pdf"), t);
            _e.Job.Legacy.Input = old;

            IntakeResult r;
            using (new FileStream(b, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
                r = await _e.Run();

            Assert.Equal(new IntakeResult(1, 0, 1, 0, null), r);
            Assert.False(File.Exists(a));
            Assert.Equal(["A.pdf"], Pdfs(_e.Transfer));   // in den jetzigen Transferordner
            Assert.Equal(old, _e.Job.Legacy.Input);        // noch nicht leer

            r = await _e.Run();

            Assert.Equal(1, r.ToTransfer);
            Assert.Equal(["A.pdf", "B.pdf"], Pdfs(_e.Transfer));
            Assert.Null(_e.Job.Legacy.Input);
        }

        [Fact]
        public async Task LegacyTransferErrorOriginals_DroppedWhenEmpty()
        {
            DateTime recent = _e.Clock.UtcNow.AddDays(-1);
            _e.Job.Legacy.Transfer = _e.T.Dir("Alt/Transfer");
            _e.Job.Legacy.Error = _e.T.Dir("Alt/Fehler");
            _e.Job.Legacy.Originals = _e.T.Dir("Alt/Originale");
            string t = _e.T.File("Alt/Transfer/T.pdf", Content("T.pdf"), recent);
            string f = _e.T.File("Alt/Fehler/F.pdf", Content("F.pdf"), recent);
            string o = _e.T.File("Alt/Originale/O.pdf", Content("O.pdf"), _e.Clock.UtcNow.AddDays(-40));
            new OriginalsSince(_e.JobDir, StringComparer.OrdinalIgnoreCase).Mark(o, _e.Clock.UtcNow);   // vom Eingang dorthin gebracht: zählt ab jetzt

            await _e.Run();

            // der bisherige Transferordner wird mit abgeglichen; alle drei sind noch nicht leer
            Assert.Equal(t, Assert.Single(_e.Store.Read()).File);
            Assert.True(File.Exists(o));
            Assert.Equal((_e.T.P("Alt/Transfer"), _e.T.P("Alt/Fehler"), _e.T.P("Alt/Originale")),
                (_e.Job.Legacy.Transfer, _e.Job.Legacy.Error, _e.Job.Legacy.Originals));

            File.Delete(t);
            File.Delete(f);
            _e.Clock.Advance(TimeSpan.FromDays(31));   // das Original ist abgelaufen → Papierkorb
            await _e.Run();

            Assert.Equal([o], _e.Recycled);
            Assert.Empty(_e.Store.Read());
            Assert.Equal(((string?)null, (string?)null, (string?)null), (_e.Job.Legacy.Transfer, _e.Job.Legacy.Error, _e.Job.Legacy.Originals));
        }

        // ---------- Abbruch ----------

        [Fact]
        public async Task Cancelled_Throws_FileStays()
        {
            string scan = _e.Scan("Scan1.pdf");
            using var cts = new System.Threading.CancellationTokenSource();
            cts.Cancel();
            using var log = new RunLog(_e.JobDir, _e.Clock.UtcNow);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => new InboxIntake(_e.P, _e.Pdf, _e.Clock, _e.JobDir, log).RunAsync(_e.Job, cts.Token));

            Assert.True(File.Exists(scan));
        }
    }
}
