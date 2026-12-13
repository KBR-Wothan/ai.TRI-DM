using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Ordner aufräumen als Auftrag am echten Dateisystem (Temp-Ordner, Ersatz-Papierkorb): Prüfung vor jeder Datei, nie ersetzt, eine
    /// Rückgängig-Aktion (Review Focus 2 und 3). In der Sprach-Sammlung, weil Meldungen verglichen werden.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class OrganizeJobTests
    {
        public OrganizeJobTests() => L.Init("de");

        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        /// <summary>Arbeitsordner „Ablage“, Journal, Ersatz-Papierkorb, Dateisystem mit Fehlerstellen.</summary>
        sealed class Env : IDisposable
        {
            public Env()
            {
                var win = TestPlatform.Windows();
                Fs = new FaultyFileSystem(win.Fs);
                Bin = new UndoPlannerTests.FakeBin(T.P("korb"));
                Shell = new StubShell(win.Shell) { RecycleFunc = Bin.Recycle, RestoreFunc = Bin.Restore, CanRestoreFunc = Bin.CanRestore };
                P = new TestPlatform(Fs, Shell);
                W = T.Dir("Ablage");
                J = new UndoJournal(T.P("einst"));
            }

            public TempTree T { get; } = new("aitri-organize-");
            public FaultyFileSystem Fs { get; }
            public StubShell Shell { get; }
            public UndoPlannerTests.FakeBin Bin { get; }
            public IPlatform P { get; }
            public string W { get; }
            public UndoJournal J { get; }

            /// <summary>Dateien im Arbeitsordner; Inhalt = Name.</summary>
            public void Files(params string[] names)
            {
                foreach (string n in names) T.File("Ablage/" + n, n);
            }

            public string Path(string rel) => T.P("Ablage/" + rel);

            /// <summary>Alles unter dem Arbeitsordner: relativer Pfad mit Schreibweise und Inhalt (Ordner „/“).</summary>
            public string[] State()
                => Directory.EnumerateFileSystemEntries(W, "*", SearchOption.AllDirectories)
                    .Select(p => (Rel: System.IO.Path.GetRelativePath(W, p).Replace('\\', '/'), Full: p))
                    .OrderBy(x => x.Rel, StringComparer.OrdinalIgnoreCase)
                    .Select(x => x.Rel + "=" + (Directory.Exists(x.Full) ? "/" : File.ReadAllText(x.Full))).ToArray();

            /// <summary>Vorschlag wie aus der Vorschau: Zeilen je Datei mit Ordner und Namen, geprüft mit dem, was im Ordner liegt.</summary>
            public async Task<IReadOnlyList<OrganizeRow>> Plan(params (string File, string Folder, string NewName)[] plan)
            {
                var rows = plan.Select(x =>
                {
                    FileEntry e = Fs.Stat(Path(x.File))!;
                    return new OrganizeRow(new OrganizeItem(x.File, e.Size, e.ModifiedUtc)) { Folder = x.Folder, NewName = x.NewName };
                }).ToList();
                ExistingNames existing = await ExistingNames.ReadAsync(Fs, W, rows.Select(r => r.Folder), Ct);
                FolderOrganizer.Check(rows, allowRename: true, Fs, existing);
                return rows;
            }

            public void Dispose() => T.Dispose();
        }

        static async Task<Job> Run(Job job, IJobPrompt? prompt = null)
        {
            var queue = new JobQueue(prompt ?? new ScriptedPrompt(), TimeSpan.FromMilliseconds(100));
            queue.Enqueue(job);
            await job.Completion.WaitAsync(Timeout, Ct);
            return job;
        }

        static void AllOk(IEnumerable<OrganizeRow> rows)
            => Assert.All(rows, r => Assert.True(r.State is OrganizeState.Ok or OrganizeState.Unchanged, r.Item.Name + ": " + r.State + " " + r.Message));

        /// <summary>Ordnerverzweigung (Junction) – geht ohne Administratorrechte.</summary>
        static void Junction(string link, string target)
        {
            var psi = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            Assert.True(p.ExitCode == 0 && Directory.Exists(link), "mklink /J fehlgeschlagen: " + output);
        }

        [Fact]
        public async Task OrganizeJob_MovesAndRenames_CreatesFolders()
        {
            using var e = new Env();
            e.Files("Rechnung R-1043.pdf", "scan01.pdf", "Urlaub 2024 001.jpg");
            e.T.Dir("Ablage/Fotos");
            var rows = await e.Plan(("Rechnung R-1043.pdf", "Rechnungen/2024", ""), ("scan01.pdf", "Verträge", "Mietvertrag Musterstraße 1.pdf"),
                ("Urlaub 2024 001.jpg", "Fotos", ""));
            AllOk(rows);

            var job = new OrganizeJob(e.P, e.W, rows, e.J);
            await Run(job);

            Assert.Equal(JobState.Done, job.State);
            Assert.Empty(job.Skipped);
            Assert.Equal(3, job.Moved);
            Assert.Equal(new[]
            {
                "Fotos=/", "Fotos/Urlaub 2024 001.jpg=Urlaub 2024 001.jpg", "Rechnungen=/", "Rechnungen/2024=/",
                "Rechnungen/2024/Rechnung R-1043.pdf=Rechnung R-1043.pdf", "Verträge=/", "Verträge/Mietvertrag Musterstraße 1.pdf=scan01.pdf",
            }, e.State());
            Assert.Equal((3, 3), (job.Progress.FilesDone, job.Progress.FilesTotal));
            Assert.DoesNotContain(e.Fs.Renames, r => r.Replace);                                                 // nie ersetzt
        }

        /// <summary>
        /// Offene Listen-Tabs folgen dem Aufräumen (Job.PathChanges aus Stand 4): je verschobener Datei alt → neu, eine übersprungene Zeile
        /// und neu angelegte Ordner fehlen; die flache Ansicht zeigt danach die neuen Orte, die Markierung bleibt.
        /// </summary>
        [Fact]
        public async Task OrganizeJob_PathChanges_ListTabFollows()
        {
            using var e = new Env();
            e.Files("a.pdf", "b.pdf", "c.pdf");
            var rows = await e.Plan(("a.pdf", "Neu", ""), ("b.pdf", "Neu/Tief", "b2.pdf"), ("c.pdf", "Neu", ""));
            AllOk(rows);
            File.AppendAllText(e.Path("c.pdf"), "geändert");                                                     // wird übersprungen

            var ws = new Workspace(e.P, e.W);
            try
            {
                await ws.Left.Active.NavigateAsync(e.W);
                PanelTab tab = ws.Left.Active;
                await tab.ShowListAsync(new Aitri.Testing.TestListSource("Flach: Ablage", e.W,
                    [Aitri.Testing.TestListSource.Entry(e.W, "a.pdf"), Aitri.Testing.TestListSource.Entry(e.W, "b.pdf"),
                     Aitri.Testing.TestListSource.Entry(e.W, "c.pdf")], ListKind.Flat));
                Assert.True(tab.View.TrySelectPath(e.Path("b.pdf")));
                tab.View.ToggleMark();
                var changes = new OwnChanges();
                changes.Changed += ws.ApplyPathChanges;

                var job = new OrganizeJob(e.P, e.W, rows, e.J);
                await Run(job);
                changes.ReportFinished(job);

                Assert.Equal(2, job.Moved);
                Assert.Equal(new[] { new PathChange(e.Path("a.pdf"), e.Path("Neu/a.pdf")), new PathChange(e.Path("b.pdf"), e.Path("Neu/Tief/b2.pdf")) },
                    job.PathChanges);
                Assert.Equal(new[] { e.Path("Neu/a.pdf"), e.Path("Neu/Tief/b2.pdf"), e.Path("c.pdf") }.Order(StringComparer.OrdinalIgnoreCase),
                    tab.View.Visible.Select(tab.PathOf).Order(StringComparer.OrdinalIgnoreCase));
                Assert.True(tab.View.Visible.Single(i => tab.PathOf(i) == e.Path("Neu/Tief/b2.pdf")).Marked);
            }
            finally
            {
                foreach (PanelTab t in ws.Left.Tabs.Concat(ws.Right.Tabs)) t.Dispose();
            }
        }

        /// <summary>Zweite Absicherung: ein Zielname mit unsichtbaren Zeichen, nachträglich in eine Ok-Zeile gesetzt, wird abgelehnt – nichts geändert.</summary>
        [Fact]
        public async Task OrganizeJob_InvisibleTargetName_Rejected()
        {
            using var e = new Env();
            e.Files("a.pdf");
            string[] before = e.State();
            foreach (string hidden in new[] { "Rechnung \u202Efdp.pdf", "a" + char.ConvertFromUtf32(0xE0041) + ".pdf", "a\u200B.pdf", "a\u00AD.pdf" })
            {
                var rows = await e.Plan(("a.pdf", "X", ""));
                Assert.Equal(OrganizeState.Ok, rows[0].State);
                rows[0].NewName = hidden;
                var ex = Assert.Throws<ArgumentException>(() => new OrganizeJob(e.P, e.W, rows, e.J));
                Assert.Contains(L.T("Der Name enthält unsichtbare Steuer- oder Formatzeichen."), ex.Message);
            }
            Assert.Equal(before, e.State());
        }

        /// <summary>Review I1: ein Quellname mit Formatzeichen (ohne Umbenennung) ist kein Grund, den Lauf zu verweigern; ein neuer Name mit U+202E bleibt abgelehnt, ohne rohen Namen in der Meldung.</summary>
        [Fact]
        public async Task OrganizeJob_SourceNameWithFormatChars_NoRename_Runs()
        {
            using var e = new Env();
            string rtl = "a\u200F.pdf", zwj = "Familie \uD83D\uDC68\u200D\uD83D\uDC69.jpg", soft = "b\u00AD\uFEFF.pdf";
            e.Files(rtl, zwj, soft);
            var rows = await e.Plan((rtl, "X", ""), (zwj, "X", ""), (soft, "X", ""));
            AllOk(rows);

            var job = new OrganizeJob(e.P, e.W, rows, e.J);   // wirft nicht
            await Run(job);

            Assert.Equal(JobState.Done, job.State);
            Assert.Empty(job.Skipped);
            Assert.Equal(3, job.Moved);
            Assert.True(File.Exists(e.Path("X/" + rtl)));

            // ein neuer Name mit Richtungszeichen bleibt abgelehnt; die Meldung zeigt den Namen bereinigt
            e.Files("c.pdf");
            var rows2 = await e.Plan(("c.pdf", "Y", ""));
            rows2[0].NewName = "c\u202E.pdf";
            var ex = Assert.Throws<ArgumentException>(() => new OrganizeJob(e.P, e.W, rows2, e.J));
            Assert.Contains(L.T("Der Name enthält unsichtbare Steuer- oder Formatzeichen."), ex.Message);
            Assert.DoesNotContain("\u202E", ex.Message, StringComparison.Ordinal);   // ordinal: kulturabhängig gilt U+202E als „leer“
        }

        [Fact]
        public async Task OrganizeJob_RejectsConflictRows()
        {
            using var e = new Env();
            e.Files("a.pdf", "b.pdf", "c.pdf");
            e.T.File("Ablage/Ziel/c.pdf", "schon da");
            string[] before = e.State();

            var duplicate = await e.Plan(("a.pdf", "X", "z.pdf"), ("b.pdf", "X", "z.pdf"));
            var exists = await e.Plan(("c.pdf", "Ziel", ""));
            var invalid = await e.Plan(("a.pdf", "../draußen", ""));
            Assert.Equal(OrganizeState.Duplicate, duplicate[0].State);
            Assert.Equal(OrganizeState.Exists, exists[0].State);
            Assert.Equal(OrganizeState.Invalid, invalid[0].State);
            foreach (var rows in new[] { duplicate, exists, invalid })
                Assert.Throws<ArgumentException>(() => new OrganizeJob(e.P, e.W, rows, e.J));

            // eine als Ok ausgegebene Zeile, deren Ordner danach auf einen Pfad außerhalb gesetzt wurde, ebenso ein Name mit Pfad
            var escaped = await e.Plan(("a.pdf", "X", ""));
            escaped[0].Folder = @"..\draußen";
            Assert.Throws<ArgumentException>(() => new OrganizeJob(e.P, e.W, escaped, e.J));
            var rooted = await e.Plan(("a.pdf", "X", ""));
            rooted[0].Folder = e.T.P("anderswo");
            Assert.Throws<ArgumentException>(() => new OrganizeJob(e.P, e.W, rooted, e.J));
            var pathName = await e.Plan(("a.pdf", "X", ""));
            pathName[0].NewName = @"..\a.pdf";
            Assert.Throws<ArgumentException>(() => new OrganizeJob(e.P, e.W, pathName, e.J));
            Assert.Throws<ArgumentException>(() => new OrganizeJob(e.P, "Ablage", escaped, e.J));         // Wurzel kein voller Pfad

            // eine abgewählte Zeile mit Konflikt hindert nicht (die Vorschau prüft nach jeder Änderung neu)
            duplicate[1].Selected = false;
            FolderOrganizer.Check(duplicate, allowRename: true, e.P.Fs, ExistingNames.Empty);
            Assert.Equal(OrganizeState.Ok, duplicate[0].State);
            duplicate[1].State = OrganizeState.Invalid;                                                        // abgewählt: egal, was sie hat
            _ = new OrganizeJob(e.P, e.W, duplicate, e.J);

            Assert.Equal(before, e.State());
            Assert.Empty(e.J.Recent());
        }

        [Fact]
        public async Task OrganizeJob_SkipsUnchangedAndDeselected()
        {
            using var e = new Env();
            e.Files("a.pdf", "b.pdf", "c.pdf");
            var rows = await e.Plan(("a.pdf", "", ""), ("b.pdf", "X", ""), ("c.pdf", "Y", ""));
            Assert.Equal(OrganizeState.Unchanged, rows[0].State);
            rows[2].Selected = false;

            var job = new OrganizeJob(e.P, e.W, rows, e.J);
            Assert.Equal(L.F("Ordner aufräumen ({0})", 1), job.Title);
            await Run(job);

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(new[] { "a.pdf=a.pdf", "c.pdf=c.pdf", "X=/", "X/b.pdf=b.pdf" }, e.State());     // kein Ordner Y
            Assert.Equal((1, 1), (job.Progress.FilesDone, job.Progress.FilesTotal));
        }

        /// <summary>Review Focus 2: eine Datei wurde seit dem Vorschlag geändert – übersprungen, die anderen laufen weiter.</summary>
        [Fact]
        public async Task OrganizeJob_SourceChanged_Skipped()
        {
            using var e = new Env();
            e.Files("a.pdf", "b.pdf", "c.pdf");
            var rows = await e.Plan(("a.pdf", "X", ""), ("b.pdf", "X", ""), ("c.pdf", "X", ""));
            File.WriteAllText(e.Path("a.pdf"), "länger als vorher");                                        // Größe anders
            File.SetLastWriteTimeUtc(e.Path("b.pdf"), File.GetLastWriteTimeUtc(e.Path("b.pdf")).AddMinutes(-5));   // nur die Zeit anders

            var job = new OrganizeJob(e.P, e.W, rows, e.J);
            await Run(job);

            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Equal(new[] { "a.pdf=länger als vorher", "b.pdf=b.pdf", "X=/", "X/c.pdf=c.pdf" }, e.State());
            Assert.Equal(new[] { ("a.pdf", L.T("Seit dem Vorschlag geändert")), ("b.pdf", L.T("Seit dem Vorschlag geändert")) },
                job.Skipped.Select(s => (s.Row.Item.Name, s.Reason)));
            Assert.Contains(job.Issues, i => i.Path == e.Path("a.pdf") && i.Message == L.T("Seit dem Vorschlag geändert"));
            Assert.Equal(1, job.Moved);
            Assert.Equal((3, 3), (job.Progress.FilesDone, job.Progress.FilesTotal));
        }

        [Fact]
        public async Task OrganizeJob_SourceGone_Skipped()
        {
            using var e = new Env();
            e.Files("a.pdf", "b.pdf");
            var rows = await e.Plan(("a.pdf", "X", ""), ("b.pdf", "X", ""));
            File.Delete(e.Path("a.pdf"));

            var job = new OrganizeJob(e.P, e.W, rows, e.J);
            await Run(job);

            Assert.Equal(JobState.DoneWithIssues, job.State);
            var (row, reason) = Assert.Single(job.Skipped);
            Assert.Equal(("a.pdf", L.T("Nicht (mehr) vorhanden")), (row.Item.Name, reason));
            Assert.Equal(new[] { "X=/", "X/b.pdf=b.pdf" }, e.State());
        }

        /// <summary>Review Focus 2: am Ziel liegt inzwischen eine Datei – übersprungen, nie ersetzt, ihr Inhalt bleibt.</summary>
        [Fact]
        public async Task OrganizeJob_TargetAppeared_SkippedNotOverwritten()
        {
            using var e = new Env();
            e.Files("a.pdf", "b.pdf", "c.pdf");
            var rows = await e.Plan(("a.pdf", "X", ""), ("b.pdf", "", "B neu.pdf"), ("c.pdf", "X", ""));
            AllOk(rows);
            e.T.File("Ablage/X/a.pdf", "fremd");
            e.T.File("Ablage/b neu.pdf", "auch fremd");                                                      // andere Schreibweise

            var job = new OrganizeJob(e.P, e.W, rows, e.J);
            await Run(job);

            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Equal(new[] { "a.pdf=a.pdf", "b neu.pdf=auch fremd", "b.pdf=b.pdf", "X=/", "X/a.pdf=fremd", "X/c.pdf=c.pdf" }, e.State());
            Assert.Equal(new[] { "a.pdf", "b.pdf" }, job.Skipped.Select(s => s.Row.Item.Name));
            Assert.All(job.Skipped, s => Assert.Equal(L.T("Am Ziel existiert bereits ein Element mit diesem Namen"), s.Reason));
            Assert.DoesNotContain(e.Fs.Renames, r => r.Replace);
        }

        /// <summary>Review Focus 2: wo ein Zielordner entstehen soll, liegt inzwischen eine Datei – alle Zeilen darunter übersprungen.</summary>
        [Fact]
        public async Task OrganizeJob_FolderIsFile_RowsBelowSkipped()
        {
            using var e = new Env();
            e.Files("a.pdf", "b.pdf", "c.pdf");
            var rows = await e.Plan(("a.pdf", "Rechnungen", ""), ("b.pdf", "Rechnungen/2024", ""), ("c.pdf", "Fotos", ""));
            AllOk(rows);
            e.T.File("Ablage/Rechnungen", "eine Datei");

            var job = new OrganizeJob(e.P, e.W, rows, e.J);
            await Run(job);

            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Equal(new[] { "a.pdf=a.pdf", "b.pdf=b.pdf", "Fotos=/", "Fotos/c.pdf=c.pdf", "Rechnungen=eine Datei" }, e.State());
            Assert.Equal(new[] { ("a.pdf", L.T("Dort liegt eine Datei.")), ("b.pdf", L.T("Dort liegt eine Datei.")) },
                job.Skipped.Select(s => (s.Row.Item.Name, s.Reason)));
        }

        /// <summary>Eine Verknüpfung auf dem Weg (erst nach dem Vorschlag entstanden): nie hinein oder hindurch verschieben.</summary>
        [Fact]
        public async Task OrganizeJob_LinkOnTheWay_Skipped()
        {
            using var e = new Env();
            e.Files("a.pdf", "b.pdf");
            string elsewhere = e.T.Dir("anderswo");
            var rows = await e.Plan(("a.pdf", "Link", ""), ("b.pdf", "Link/Unter", ""));
            AllOk(rows);
            Junction(e.Path("Link"), elsewhere);

            var job = new OrganizeJob(e.P, e.W, rows, e.J);
            await Run(job);

            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Empty(Directory.EnumerateFileSystemEntries(elsewhere));
            Assert.True(File.Exists(e.Path("a.pdf")) && File.Exists(e.Path("b.pdf")));
            Assert.All(job.Skipped, s => Assert.Equal(L.T("Dort liegt eine Verknüpfung."), s.Reason));
            Assert.Equal(2, job.Skipped.Count);
            Directory.Delete(e.Path("Link"));                                                                 // nur die Verzweigung
        }

        [Fact]
        public async Task OrganizeJob_ExistingFolder_NotRecordedAsCreated()
        {
            using var e = new Env();
            e.Files("a.pdf", "b.pdf");
            e.T.Dir("Ablage/Rechnungen");
            var rows = await e.Plan(("a.pdf", "Rechnungen", ""), ("b.pdf", "Rechnungen/2024", ""));

            await Run(new OrganizeJob(e.P, e.W, rows, e.J));

            UndoAction act = Assert.Single(e.J.Recent()).Action;
            Assert.Equal(new[] { (UndoStepKind.Created, e.Path("Rechnungen/2024")) },
                act.Steps.Where(s => s.Kind == UndoStepKind.Created).Select(s => (s.Kind, s.To)));
            Assert.Equal(2, act.Steps.Count(s => s.Kind == UndoStepKind.Moved));
        }

        /// <summary>Review Focus 3: Strg+Z holt alle Dateien unter ihrem alten Namen zurück und legt die neuen Ordner in den Papierkorb.</summary>
        [Fact]
        public async Task OrganizeJob_Undo_RestoresAll_FoldersRecycled()
        {
            using var e = new Env();
            e.Files("a.pdf", "b.pdf", "c.jpg");
            e.T.File("Ablage/Fotos/alt.jpg", "alt");
            string[] before = e.State();
            var rows = await e.Plan(("a.pdf", "Rechnungen/2024", "Rechnung 1.pdf"), ("b.pdf", "Rechnungen", ""), ("c.jpg", "Fotos", ""));
            await Run(new OrganizeJob(e.P, e.W, rows, e.J));
            Assert.NotEqual(before, e.State());

            UndoAction act = e.J.LatestOpen()!;
            UndoCheck check = UndoPlanner.Check(e.P, act);
            Assert.True(check.CanUndo, string.Join(" | ", check.Problems));
            Job undo = await Run(new UndoJob(e.P, e.J, act));

            Assert.Equal(JobState.Done, undo.State);
            Assert.Equal(before, e.State());
            Assert.Equal(new[] { e.Path("Rechnungen"), e.Path("Rechnungen/2024") }, e.Bin.Recycled.Order(StringComparer.OrdinalIgnoreCase));
            Assert.True(Assert.Single(e.J.Recent()).Undone);
        }

        /// <summary>Review Focus 3: Abbruch nach 2 von 5 Dateien – das Erledigte ist aufgezeichnet, Strg+Z holt genau das zurück.</summary>
        [Fact]
        public async Task OrganizeJob_PartialRun_UndoRestoresDoneOnes()
        {
            using var e = new Env();
            e.Files("1.pdf", "2.pdf", "3.pdf", "4.pdf", "5.pdf");
            string[] before = e.State();
            var rows = await e.Plan(("1.pdf", "X", ""), ("2.pdf", "X", ""), ("3.pdf", "X", ""), ("4.pdf", "X", ""), ("5.pdf", "X", ""));
            var job = new OrganizeJob(e.P, e.W, rows, e.J);
            var queue = new JobQueue(new ScriptedPrompt(), TimeSpan.FromMilliseconds(100));
            int renames = 0;
            e.Fs.BeforeCall = (method, _) =>
            {
                if (method == nameof(IFileSystem.Rename) && ++renames == 2) queue.Cancel(job);
            };
            queue.Enqueue(job);
            await job.Completion.WaitAsync(Timeout, Ct);
            e.Fs.BeforeCall = null;

            Assert.Equal(JobState.Cancelled, job.State);
            Assert.Equal(2, job.Moved);
            Assert.Equal(new[] { "3.pdf=3.pdf", "4.pdf=4.pdf", "5.pdf=5.pdf", "X=/", "X/1.pdf=1.pdf", "X/2.pdf=2.pdf" }, e.State());
            UndoAction act = Assert.Single(e.J.Recent()).Action;
            Assert.Equal(new[] { UndoStepKind.Created, UndoStepKind.Moved, UndoStepKind.Moved }, act.Steps.Select(s => s.Kind));

            Job undo = await Run(new UndoJob(e.P, e.J, act));

            Assert.Equal(JobState.Done, undo.State);
            Assert.Equal(before, e.State());
        }

        /// <summary>
        /// Review Focus 3: in einen neu angelegten Ordner hat der Nutzer seither eine eigene Datei gelegt. Die Vorprüfung nennt den Ordner;
        /// die Rücknahme ist alles oder nichts (UndoPlanner) – nichts wird angefasst, die fremde Datei bleibt, nichts wandert in den
        /// Papierkorb; die verschobenen Dateien bleiben, wo sie sind (nichts geht verloren).
        /// </summary>
        [Fact]
        public async Task OrganizeJob_Undo_ForeignFileInNewFolder_FolderKept()
        {
            using var e = new Env();
            e.Files("a.pdf", "b.pdf");
            string[] before = e.State();
            var rows = await e.Plan(("a.pdf", "Neu", ""), ("b.pdf", "Neu", ""));
            await Run(new OrganizeJob(e.P, e.W, rows, e.J));
            string foreign = e.T.File("Ablage/Neu/eigene.txt", "meins");
            string[] after = e.State();

            UndoAction act = e.J.LatestOpen()!;
            UndoCheck check = UndoPlanner.Check(e.P, act);
            Assert.False(check.CanUndo);
            Assert.Contains(check.Problems, p => p.EndsWith(": " + e.Path("Neu"), StringComparison.Ordinal));
            Job undo = await Run(new UndoJob(e.P, e.J, act));

            Assert.Equal(JobState.Failed, undo.State);
            Assert.Equal(after, e.State());
            Assert.Equal("meins", File.ReadAllText(foreign));
            Assert.Empty(e.Bin.Recycled);
            Assert.NotEqual(before, after);
            Assert.Contains("Neu/a.pdf=a.pdf", after);                                                        // nichts verloren
        }

        /// <summary>Ohne Papierkorb wird ein neuer Ordner nicht aufgezeichnet (Rücknahme löscht nie endgültig): die Dateien kommen zurück, der leere Ordner bleibt.</summary>
        [Fact]
        public async Task OrganizeJob_NoRecycleBin_FolderNotRecorded_UndoStillWorks()
        {
            using var e = new Env();
            e.Shell.CanRecycleFunc = _ => false;
            e.Files("a.pdf");
            var rows = await e.Plan(("a.pdf", "Neu", ""));
            await Run(new OrganizeJob(e.P, e.W, rows, e.J));

            UndoAction act = e.J.LatestOpen()!;
            Assert.Equal(UndoStepKind.Moved, Assert.Single(act.Steps).Kind);
            Job undo = await Run(new UndoJob(e.P, e.J, act));

            Assert.Equal(JobState.Done, undo.State);
            Assert.Equal(new[] { "a.pdf=a.pdf", "Neu=/" }, e.State());
        }

        [Fact]
        public async Task OrganizeJob_OneUndoAction_TitleWithCount()
        {
            using var e = new Env();
            e.Files("a.pdf", "b.pdf", "c.pdf");
            var rows = await e.Plan(("a.pdf", "X", ""), ("b.pdf", "Y/Z", ""), ("c.pdf", "", "C.pdf"));
            var job = new OrganizeJob(e.P, e.W, rows, e.J);
            Assert.Equal(L.F("Ordner aufräumen ({0})", 3), job.Title);
            await Run(job);

            var (act, undone) = Assert.Single(e.J.Recent());
            Assert.False(undone);
            Assert.Equal((L.F("Ordner aufräumen ({0})", 3), UndoRecorder.UserOrigin), (act.Title, act.Origin));
            Assert.Equal(new[] { UndoStepKind.Moved, UndoStepKind.Created, UndoStepKind.Created, UndoStepKind.Created, UndoStepKind.Moved, UndoStepKind.Moved }
                .Order(), act.Steps.Select(s => s.Kind).Order());
            // je Ordner das Anlegen vor dem ersten Verschieben hinein
            int created = act.Steps.ToList().FindIndex(s => s.Kind == UndoStepKind.Created && s.To == e.Path("Y/Z"));
            int moved = act.Steps.ToList().FindIndex(s => s.Kind == UndoStepKind.Moved && s.To == e.Path("Y/Z/b.pdf"));
            Assert.True(created >= 0 && created < moved);
            Assert.All(act.Steps, s => Assert.NotNull(s.Stamp));
        }

        /// <summary>Nur die Schreibweise ändern (a.pdf → A.pdf) geht auf einem Dateisystem ohne Groß-/Kleinschreibung – und zurück.</summary>
        [Fact]
        public async Task OrganizeJob_CaseOnlyRename_Works()
        {
            using var e = new Env();
            e.Files("rechnung.pdf");
            var rows = await e.Plan(("rechnung.pdf", "", "Rechnung.pdf"));
            AllOk(rows);
            Assert.Equal(OrganizeState.Ok, rows[0].State);

            var job = new OrganizeJob(e.P, e.W, rows, e.J);
            await Run(job);

            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(new[] { "Rechnung.pdf=rechnung.pdf" }, e.State());
            Job undo = await Run(new UndoJob(e.P, e.J, e.J.LatestOpen()!));
            Assert.Equal(JobState.Done, undo.State);
            Assert.Equal(new[] { "rechnung.pdf=rechnung.pdf" }, e.State());
        }

        /// <summary>Dateifehler gehen über die übliche Rückfrage: Wiederholen klappt, Überspringen nennt die Zeile, die anderen laufen weiter.</summary>
        [Fact]
        public async Task OrganizeJob_ErrorRetrySkip_UsesJobErrors()
        {
            using var e = new Env();
            e.Files("a.pdf", "b.pdf", "c.pdf");
            var rows = await e.Plan(("a.pdf", "X", ""), ("b.pdf", "X", ""), ("c.pdf", "X", ""));
            int start = e.Fs.Calls(nameof(IFileSystem.Rename));
            e.Fs.FailAt(nameof(IFileSystem.Rename), start + 1, FsError.InUse);                          // a: einmal, dann Wiederholen
            e.Fs.FailAt(nameof(IFileSystem.Rename), start + 3, FsError.AccessDenied);                    // b: Überspringen
            var prompt = new ScriptedPrompt().Error(ErrorAnswer.Retry, ErrorAnswer.Skip);

            var job = new OrganizeJob(e.P, e.W, rows, e.J);
            await Run(job, prompt);

            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Equal(new[] { (e.Path("a.pdf"), FsError.InUse), (e.Path("b.pdf"), FsError.AccessDenied) },
                prompt.Errors.Select(x => (x.Path, x.Error)));
            Assert.Equal(new[] { "b.pdf=b.pdf", "X=/", "X/a.pdf=a.pdf", "X/c.pdf=c.pdf" }, e.State());
            Assert.Equal("b.pdf", Assert.Single(job.Skipped).Row.Item.Name);
            Assert.Single(job.Issues, i => i.Path == e.Path("b.pdf"));
            Assert.Equal(2, job.Moved);

            // Abbrechen in der Rückfrage: der Auftrag endet, das Erledigte bleibt aufgezeichnet
            using var e2 = new Env();
            e2.Files("a.pdf", "b.pdf");
            var rows2 = await e2.Plan(("a.pdf", "X", ""), ("b.pdf", "X", ""));
            start = e2.Fs.Calls(nameof(IFileSystem.Rename));
            e2.Fs.FailAt(nameof(IFileSystem.Rename), start + 2, FsError.InUse);
            Job aborted = await Run(new OrganizeJob(e2.P, e2.W, rows2, e2.J), new ScriptedPrompt().Error(ErrorAnswer.Abort));
            Assert.Equal(JobState.Failed, aborted.State);
            Assert.Equal(2, Assert.Single(e2.J.Recent()).Action.Steps.Count);                                // Created + a
        }
    }
}
