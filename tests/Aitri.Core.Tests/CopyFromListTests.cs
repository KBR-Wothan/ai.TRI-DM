using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Kopieren und Verschieben aus Listen-Tabs (Konzept 5.1) am echten Dateisystem (Temp-Ordner): standardmäßig flach – alle markierten
    /// Dateien direkt in den Zielordner, gleiche Namen über die übliche Konfliktfrage; mit „Ordnerstruktur beibehalten“ kommt jede Datei mit
    /// ihrem Ordner relativ zum Ausgangsordner an, fehlende Ordner werden angelegt und gehören zur selben Rückgängig-Aktion. Der Papierkorb
    /// ist durch <see cref="StubShell"/> ersetzt (löscht im Test). In der Sprach-Sammlung wegen Meldungsvergleichen.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class CopyFromListTests
    {
        public CopyFromListTests() => L.Init("de");   // Sprache selbst setzen: die Reihenfolge der Klassen in der Sammlung ist nicht fest

        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        sealed class Env : IDisposable
        {
            public required TempTree T;
            public required Workspace Ws;
            public required CommandRegistry R;
            public required CommandContext C;
            public required FakeUiHost Ui;
            public required AppServices S;
            public required StubShell Shell;
            public required IPlatform P;
            public required FaultyFileSystem Fs;
            public required UndoJournal J;
            public PanelTab Left => Ws.Left.Active;
            public JobQueue Queue => S.Queue!;
            public string Ziel => T.P("Ziel");
            public Task<bool> Run(string id) => R.ExecuteAsync(id, C);

            public async Task<Job[]> AllJobsDone()
            {
                var jobs = Queue.Jobs.ToArray();
                foreach (var j in jobs) await j.Completion.WaitAsync(Timeout, Ct);
                return jobs;
            }

            /// <summary>Nimmt die jüngste Aktion zurück (über die Warteschlange) und wartet darauf.</summary>
            public async Task<Job> Undo()
            {
                var job = new UndoJob(P, J, J.LatestOpen()!);
                Queue.Enqueue(job);
                await job.Completion.WaitAsync(Timeout, Ct);
                return job;
            }

            public void Dispose()
            {
                foreach (var tab in Ws.Left.Tabs.Concat(Ws.Right.Tabs)) tab.Dispose();
                T.Dispose();
            }
        }

        /// <summary>
        /// Links die flache Ansicht über Archiv (Dateien nach <paramref name="files"/>, Standard: A\x.pdf, B\C\y.pdf, eins.txt), alles markiert;
        /// rechts der Ordner Ziel. Eigene Änderungen fertiger Aufträge führen die Listen nach (wie in der Oberfläche).
        /// </summary>
        static async Task<Env> Setup(ScriptedPrompt? prompt = null, bool? sameVolume = null, Func<string, bool>? canRecycle = null,
            Action<TempTree>? files = null)
        {
            var t = new TempTree("aitri-listcopy-");
            if (files != null) files(t);
            else
            {
                t.File("Archiv/A/x.pdf", "xx");
                t.File("Archiv/B/C/y.pdf", "yyy");
                t.File("Archiv/eins.txt", "1");
            }
            t.Dir("Ziel");
            var win = TestPlatform.Windows();
            var fs = new FaultyFileSystem(win.Fs) { SameVolumeResult = sameVolume };
            var shell = new StubShell(win.Shell)
            {
                RecycleFunc = ps =>
                {
                    foreach (string p in ps)
                    {
                        if (File.Exists(p)) File.Delete(p);
                        else if (Directory.Exists(p)) Directory.Delete(p, recursive: true);
                    }
                    return Array.Empty<RecycleFailure>();
                },
            };
            if (canRecycle != null) shell.CanRecycleFunc = canRecycle;
            var platform = new TestPlatform(fs, shell);
            var ws = new Workspace(platform, t.P("Archiv"));
            await ws.Left.Active.NavigateAsync(t.P("Archiv"));
            await ws.Right.Active.NavigateAsync(t.P("Ziel"));
            await ws.Left.Active.ShowListAsync(new FlatSource(fs, t.P("Archiv"), new WalkRules(true, Array.Empty<string>()))).WaitAsync(Timeout, Ct);
            ws.Left.Active.View.MarkAll();
            var journal = new UndoJournal(t.P("einst"));
            var ui = new FakeUiHost();
            var s = new AppServices
            {
                Visits = new VisitStore(),
                Favorites = new Favorites(),
                Keys = KeyMap.FromTemplate("commander"),
                Queue = new JobQueue(prompt ?? new ScriptedPrompt(), TimeSpan.FromMilliseconds(100)),
                Undo = journal,
            };
            s.Changes.Changed += ws.ApplyPathChanges;
            s.Queue.Changed += s.Changes.ReportFinished;
            var r = new CommandRegistry();
            CoreCommands.Register(r);
            FileCommands.Register(r);
            return new Env
            {
                T = t, Ws = ws, R = r, Ui = ui, S = s, Shell = shell, P = platform, Fs = fs, J = journal,
                C = new CommandContext { Ws = ws, Platform = platform, Ui = ui, Services = s },
            };
        }

        /// <summary>Was unter <paramref name="dir"/> liegt (Dateien mit Inhalt, Ordner mit „/“), relativ, sortiert.</summary>
        static string[] Tree(string dir)
            => Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(dir, p).Replace('\\', '/') + (Directory.Exists(p) ? "/" : ":" + File.ReadAllText(p)))
                .Order(StringComparer.Ordinal).ToArray();

        /// <summary>Schritte als „Art Nach“, relativ zur Temp-Wurzel, in ihrer Reihenfolge.</summary>
        static string[] Steps(UndoAction a, TempTree t)
            => a.Steps.Select(s => s.Kind + " " + Path.GetRelativePath(t.Root, s.To).Replace('\\', '/')).ToArray();

        static readonly string[] Original = { "A/", "A/x.pdf:xx", "B/", "B/C/", "B/C/y.pdf:yyy", "eins.txt:1" };

        // ---- flach ----

        /// <summary>
        /// Schalter aus (der Dialog liefert keine Unterordner): alle markierten Dateien direkt in den Zielordner. Der Vorschlag kommt aus der
        /// Liste – je Quelle ihr Ordner relativ zum Ausgangsordner (F24).
        /// </summary>
        [Fact]
        public async Task CopyFromList_Flat_AllInTarget()
        {
            using var e = await Setup();
            e.Ui.CopyAnswer = p => p with { TargetSubdirs = null };   // wie der Dialog mit ausgeschaltetem Schalter

            Assert.True(await e.Run("file.copy"));

            CopyRequest proposal = Assert.Single(e.Ui.CopyProposals);
            Assert.True(proposal.FromList);
            Assert.NotNull(proposal.TargetSubdirs);
            var subdirOf = proposal.Sources.Zip(proposal.TargetSubdirs!).ToDictionary(x => x.First, x => x.Second, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [e.T.P("Archiv/A/x.pdf")] = "A",
                [e.T.P("Archiv/B/C/y.pdf")] = Path.Combine("B", "C"),
                [e.T.P("Archiv/eins.txt")] = "",
            }, subdirOf);

            var job = Assert.IsType<CopyJob>(Assert.Single(await e.AllJobsDone()));
            Assert.Equal(JobState.Done, job.State);
            Assert.Null(job.Request.TargetSubdirs);
            Assert.Equal(new[] { "eins.txt:1", "x.pdf:xx", "y.pdf:yyy" }, Tree(e.Ziel));
            Assert.Equal(Original, Tree(e.T.P("Archiv")));
        }

        /// <summary>Flach: zwei „Rechnung.pdf“ aus verschiedenen Ordnern – die zweite läuft in die übliche Konfliktfrage, „Umbenennen“ ergibt „Rechnung (2).pdf“.</summary>
        [Fact]
        public async Task CopyFromList_SameNames_ConflictAskedPerFile()
        {
            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.Rename);
            using var e = await Setup(prompt, files: t =>
            {
                t.File("Archiv/A/Rechnung.pdf", "aaa");
                t.File("Archiv/B/Rechnung.pdf", "bb");
            });
            e.Ui.CopyAnswer = p => p with { TargetSubdirs = null };

            Assert.True(await e.Run("file.copy"));

            var job = Assert.Single(await e.AllJobsDone());
            Assert.Equal(JobState.Done, job.State);
            ConflictInfo asked = Assert.Single(prompt.Conflicts);
            Assert.Equal(e.T.P("Archiv/B/Rechnung.pdf"), asked.SourcePath);
            Assert.Equal(e.T.P("Ziel/Rechnung.pdf"), asked.TargetPath);
            Assert.Equal(new[] { "Rechnung (2).pdf:bb", "Rechnung.pdf:aaa" }, Tree(e.Ziel));
        }

        // ---- Ordnerstruktur beibehalten ----

        /// <summary>
        /// Mit Schalter: A\x.pdf und B\C\y.pdf kommen als Ziel\A\x.pdf und Ziel\B\C\y.pdf an, eins.txt direkt ins Ziel. Eine Rückgängig-Aktion:
        /// je neu angelegter oberster Ordner ein Schritt „Created“, die Datei direkt im Ziel „Copied“; die Rücknahme entfernt Dateien und
        /// angelegte Ordner.
        /// </summary>
        [Fact]
        public async Task CopyFromList_KeepStructure_CreatesFolders_OneUndoAction()
        {
            using var e = await Setup();   // der Dialog gibt den Vorschlag samt Unterordnern zurück: Schalter an

            Assert.True(await e.Run("file.copy"));

            var job = Assert.IsType<CopyJob>(Assert.Single(await e.AllJobsDone()));
            Assert.Equal(JobState.Done, job.State);
            Assert.NotNull(job.Request.TargetSubdirs);
            Assert.Equal(Original, Tree(e.Ziel));
            var (act, undone) = Assert.Single(e.J.Recent());
            Assert.False(undone);
            Assert.Equal(job.Title, act.Title);
            Assert.Equal(new[] { "Copied Ziel/A/x.pdf", "Copied Ziel/B/C/y.pdf", "Copied Ziel/eins.txt", "Created Ziel/A", "Created Ziel/B" }, Steps(act, e.T).Order(StringComparer.Ordinal));
            Assert.Equal(UndoStepKind.Copied, act.Steps[^1].Kind);   // die angelegten Ordner zuerst (die Rücknahme geht rückwärts)

            Job undo = await e.Undo();
            Assert.Equal(JobState.Done, undo.State);
            Assert.Empty(Tree(e.Ziel));
            Assert.Equal(Original, Tree(e.T.P("Archiv")));
            Assert.True(Assert.Single(e.J.Recent()).Undone);
        }

        /// <summary>
        /// Einen Unterordner gibt es am Ziel schon (Ziel\A mit eigener Datei): hineinkopiert, nicht als angelegt aufgezeichnet – die Rücknahme
        /// nimmt nur die kopierte Datei, Ziel\A und seine Datei bleiben; der neue Ordner Ziel\B geht ganz.
        /// </summary>
        [Fact]
        public async Task KeepStructure_ExistingFolder_Merged_NotRecordedAsCreated()
        {
            using var e = await Setup();
            e.T.File("Ziel/A/vorher.txt", "v");

            Assert.True(await e.Run("file.copy"));

            Assert.Equal(JobState.Done, Assert.Single(await e.AllJobsDone()).State);
            Assert.Equal(new[] { "A/", "A/vorher.txt:v", "A/x.pdf:xx", "B/", "B/C/", "B/C/y.pdf:yyy", "eins.txt:1" }, Tree(e.Ziel));
            UndoAction act = Assert.Single(e.J.Recent()).Action;
            Assert.Equal(new[] { "Copied Ziel/A/x.pdf", "Copied Ziel/B/C/y.pdf", "Copied Ziel/eins.txt", "Created Ziel/B" }, Steps(act, e.T).Order(StringComparer.Ordinal));

            Assert.Equal(JobState.Done, (await e.Undo()).State);
            Assert.Equal(new[] { "A/", "A/vorher.txt:v" }, Tree(e.Ziel));
        }

        /// <summary>
        /// Gab es schon den Zielordner selbst nicht, ist er der oberste angelegte Ordner: ein einziger Schritt „Created“ für ihn (die
        /// Unterordner darin bekommen keinen eigenen), dazu je oberstem kopiertem Eintrag darin ein Schritt „Copied“.
        /// </summary>
        [Fact]
        public async Task KeepStructure_NewTargetFolder_OneCreatedStep_PlusTopEntries()
        {
            using var e = await Setup();
            e.Ui.CopyAnswer = p => p with { TargetDir = e.T.P("Neu/Tief") };

            Assert.True(await e.Run("file.copy"));

            Assert.Equal(JobState.Done, Assert.Single(await e.AllJobsDone()).State);
            Assert.Equal(Original, Tree(e.T.P("Neu/Tief")));
            // der Ordner steht für alles darin; seine obersten Einträge stehen zusätzlich da (Rücknahme einzeln, Fremdes darin bleibt)
            Assert.Equal(new[] { "Created Neu", "Copied Neu/Tief/eins.txt", "Copied Neu/Tief/A/x.pdf", "Copied Neu/Tief/B/C/y.pdf" },
                Steps(Assert.Single(e.J.Recent()).Action, e.T));

            Assert.Equal(JobState.Done, (await e.Undo()).State);
            Assert.False(Directory.Exists(e.T.P("Neu")));
        }

        /// <summary>
        /// Verschieben mit Ordnerstruktur, auf demselben Laufwerk (Umbenennen) und über Laufwerke (kopieren, prüfen, Quelle löschen): die Dateien
        /// liegen danach unter ihrem Ordner im Ziel, die Quellordner bleiben (nur Dateien wurden verschoben). Eine Rückgängig-Aktion – zuerst die
        /// angelegten Ordner, dann die verschobenen Dateien –, die Rücknahme bringt alles an seinen Platz zurück und entfernt die angelegten Ordner.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task MoveFromList_KeepStructure_SameVolumeAndAcrossVolumes(bool sameVolume)
        {
            using var e = await Setup(sameVolume: sameVolume);

            Assert.True(await e.Run("file.move"));

            var job = Assert.IsType<MoveJob>(Assert.Single(await e.AllJobsDone()));
            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(Original, Tree(e.Ziel));
            Assert.Equal(new[] { "A/", "B/", "B/C/" }, Tree(e.T.P("Archiv")));
            UndoAction act = Assert.Single(e.J.Recent()).Action;
            string[] steps = Steps(act, e.T);
            Assert.Equal(new[] { "Created Ziel/A", "Created Ziel/B" }, steps.Take(2).Order(StringComparer.Ordinal));
            Assert.Equal(new[] { "Moved Ziel/A/x.pdf", "Moved Ziel/B/C/y.pdf", "Moved Ziel/eins.txt" }, steps.Skip(2).Order(StringComparer.Ordinal));
            Assert.Equal(e.T.P("Archiv/B/C/y.pdf"), act.Steps.Single(s => s.To == e.T.P("Ziel/B/C/y.pdf")).From);

            Job undo = await e.Undo();
            Assert.Equal(JobState.Done, undo.State);
            Assert.Empty(undo.Issues);
            Assert.Equal(Original, Tree(e.T.P("Archiv")));
            Assert.Empty(Tree(e.Ziel));
            Assert.True(Assert.Single(e.J.Recent()).Undone);
        }

        /// <summary>
        /// Verschieben mit Ordnerstruktur meldet jeden neuen Ort (alter Pfad → Pfad im Unterordner des Ziels): der Listen-Tab, aus dem
        /// verschoben wurde, führt seine Einträge dorthin nach – auch nach der Rücknahme wieder zurück.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task MoveFromList_KeepStructure_PathChanges_ListTabFollows(bool sameVolume)
        {
            using var e = await Setup(sameVolume: sameVolume);

            Assert.True(await e.Run("file.move"));

            var job = Assert.IsType<MoveJob>(Assert.Single(await e.AllJobsDone()));
            Assert.Equal(JobState.Done, job.State);
            string[] moved = { "A/x.pdf", "B/C/y.pdf", "eins.txt" };
            foreach (string m in moved) Assert.Contains(new PathChange(e.T.P("Archiv/" + m), e.T.P("Ziel/" + m)), job.PathChanges);
            Assert.Equal(moved.Select(m => e.T.P("Ziel/" + m)).Order(StringComparer.OrdinalIgnoreCase),
                e.Left.View.Visible.Select(e.Left.PathOf).Order(StringComparer.OrdinalIgnoreCase));
            Assert.All(e.Left.View.Visible, i => Assert.True(i.Marked));

            Assert.Equal(JobState.Done, (await e.Undo()).State);
            Assert.Equal(moved.Select(m => e.T.P("Archiv/" + m)).Order(StringComparer.OrdinalIgnoreCase),
                e.Left.View.Visible.Select(e.Left.PathOf).Order(StringComparer.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Ziel ohne Papierkorb: ein angelegter Ordner ließe sich bei der Rücknahme nur endgültig löschen und blockierte so die ganze Aktion
        /// (alles oder nichts). Beim Verschieben wird er darum nicht aufgezeichnet – die verschobenen Dateien kommen trotzdem zurück, die leeren
        /// Ordner bleiben stehen.
        /// </summary>
        [Fact]
        public async Task MoveFromList_KeepStructure_NoRecycleBin_MoveStaysUndoable()
        {
            using var e = await Setup(canRecycle: _ => false);

            Assert.True(await e.Run("file.move"));

            Assert.Equal(JobState.Done, Assert.Single(await e.AllJobsDone()).State);
            UndoAction act = Assert.Single(e.J.Recent()).Action;
            Assert.All(act.Steps, s => Assert.Equal(UndoStepKind.Moved, s.Kind));
            Assert.Equal(3, act.Steps.Count);

            Assert.Equal(JobState.Done, (await e.Undo()).State);
            Assert.Equal(Original, Tree(e.T.P("Archiv")));
            Assert.Equal(new[] { "A/", "B/", "B/C/" }, Tree(e.Ziel));
        }

        // ---- Prüfung der Unterordner ----

        /// <summary>
        /// Ein Unterordner, der aus dem Ziel hinausführt („..“), eine Wurzel, „.“, ein leerer Teil oder ein ungültiger Name bricht ab – schon die
        /// Prüfung im Befehl, und auch der Auftrag selbst fasst dann nichts an. Ebenso, wenn nicht jede Quelle genau einen Unterordner hat.
        /// </summary>
        [Fact]
        public async Task TargetSubdir_WithDotDot_Rejected()
        {
            using var e = await Setup();
            string x = e.T.P("Archiv/A/x.pdf");
            CopyRequest Req(params string[] subdirs) => new([x], e.Ziel, new CopyDefaults(), Move: false, StartNow: false, TargetSubdirs: subdirs, FromList: true);
            IFileSystem fs = e.P.Fs;
            static string NotAllowed(string sub) => L.F("Der Unterordner „{0}“ ist als Ziel nicht zulässig (nur Ordnernamen unter dem Zielordner).", sub);

            Assert.Null(OpChecks.Validate(Req("A"), fs));
            Assert.Null(OpChecks.Validate(Req(""), fs));
            Assert.Null(OpChecks.Validate(Req(Path.Combine("B", "C")), fs));
            string outside = NotAllowed("..");
            Assert.Equal(outside, OpChecks.Validate(Req(".."), fs));
            string sep = Path.DirectorySeparatorChar.ToString();
            foreach (string bad in new[] { Path.Combine("..", "x"), Path.Combine("A", "..", ".."), Path.Combine("A", "."), ".", e.T.P("anderswo"), sep + "x",
                         "C:x", "A" + sep + sep + "B", "A" + sep })
                Assert.Equal(NotAllowed(bad), OpChecks.Validate(Req(bad), fs));
            // ungültige Namen nach der Prüfung des Dateisystems ("a:b" wäre schon ein Laufwerk: oben)
            Assert.Equal(L.F("Der Unterordner „{0}“ ist ungültig: {1}", "a*b", fs.ValidateName("a*b")!), OpChecks.Validate(Req("a*b"), fs));
            Assert.Equal(L.F("Der Unterordner „{0}“ ist ungültig: {1}", Path.Combine("A", "CON"), fs.ValidateName("CON")!),
                OpChecks.Validate(Req(Path.Combine("A", "CON")), fs));
            Assert.Equal(L.T("Zu jeder Quelle gehört genau ein Unterordner am Ziel."), OpChecks.Validate(Req("A", "B"), fs));
            // auch beim Verschieben
            Assert.Equal(outside, OpChecks.Validate(Req("..") with { Move = true }, fs));

            // der Befehl: Meldung, kein Auftrag
            e.Ui.CopyAnswer = p => p with { TargetSubdirs = p.TargetSubdirs!.Select(_ => "..").ToList() };
            Assert.True(await e.Run("file.copy"));
            Assert.Equal((outside, true), Assert.Single(e.Ui.Notes));
            Assert.Empty(e.Queue.Jobs);

            // der Auftrag selbst (z. B. von woanders erzeugt): bricht ab, ohne etwas anzufassen
            foreach (bool move in new[] { false, true })
            {
                CopyRequest r = Req("..") with { Move = move };
                Job job = move ? new MoveJob(e.P, r, e.J) : new CopyJob(e.P, r, e.J);
                e.Queue.Enqueue(job);
                await job.Completion.WaitAsync(Timeout, Ct);
                Assert.Equal(JobState.Failed, job.State);
                Assert.Equal(outside, Assert.Single(job.Issues).Message);
            }
            Assert.Empty(Tree(e.Ziel));
            Assert.Equal(Original, Tree(e.T.P("Archiv")));
            Assert.Empty(Directory.EnumerateFileSystemEntries(e.T.Root).Where(p => Path.GetFileName(p) is not ("Archiv" or "Ziel" or "einst")));
            Assert.Empty(e.J.Recent());
        }

        /// <summary>
        /// Aus einem Ordner-Tab bleibt alles wie bisher: kein Schalter (FromList false), keine Unterordner – auch wenn ein Dialog sie
        /// zurückgäbe, hat der Vorschlag keine –, und die Einträge landen direkt im Ziel (ein Ordner samt Inhalt wie gewohnt).
        /// </summary>
        [Fact]
        public async Task CopyFromFolderTab_Unchanged()
        {
            using var e = await Setup();
            await e.Left.LeaveListAsync().WaitAsync(Timeout, Ct);
            Assert.False(e.Left.IsList);
            Assert.True(e.Left.View.TrySelect("B"));
            e.Left.View.ToggleMark();
            Assert.True(e.Left.View.TrySelect("eins.txt"));
            e.Left.View.ToggleMark();

            Assert.True(await e.Run("file.copy"));

            CopyRequest proposal = Assert.Single(e.Ui.CopyProposals);
            Assert.False(proposal.FromList);
            Assert.Null(proposal.TargetSubdirs);
            Assert.Equal(new[] { e.T.P("Archiv/B"), e.T.P("Archiv/eins.txt") }, proposal.Sources.Order(StringComparer.OrdinalIgnoreCase));
            Assert.Equal(e.Ziel, proposal.TargetFor(0));
            Assert.Equal(e.Ziel, proposal.TargetFor(1));
            var job = Assert.IsType<CopyJob>(Assert.Single(await e.AllJobsDone()));
            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(new[] { "B/", "B/C/", "B/C/y.pdf:yyy", "eins.txt:1" }, Tree(e.Ziel));
            Assert.Equal(new[] { "Copied Ziel/B", "Copied Ziel/eins.txt" }, Steps(Assert.Single(e.J.Recent()).Action, e.T).Order(StringComparer.Ordinal));
        }

        /// <summary>
        /// <see cref="CopyRequest.TargetFor"/>: ohne Unterordner das Ziel selbst, sonst der Unterordner darunter ("" = direkt im Ziel).
        /// </summary>
        [Fact]
        public void CopyRequest_TargetFor()
        {
            string ziel = Path.Combine(Path.GetTempPath(), "Ziel");
            var flat = new CopyRequest(["a", "b"], ziel, new CopyDefaults(), Move: false, StartNow: false);
            Assert.Equal(ziel, flat.TargetFor(1));
            var keep = flat with { TargetSubdirs = ["", Path.Combine("B", "C")], FromList = true };
            Assert.Equal(ziel, keep.TargetFor(0));
            Assert.Equal(Path.Combine(ziel, "B", "C"), keep.TargetFor(1));
            Assert.Equal(Path.Combine(ziel, "B", "C"), (keep with { TargetDir = ziel + Path.DirectorySeparatorChar }).TargetFor(1));
        }

        // ==== Fix-Runde 1 ====

        /// <summary><see cref="CopyRequest.Without"/>: Quellen samt ihren Unterordnern fallen gemeinsam weg, alles andere bleibt.</summary>
        [Fact]
        public void CopyRequest_Without_KeepsSubdirsInStep()
        {
            string ziel = Path.Combine(Path.GetTempPath(), "Ziel");
            var r = new CopyRequest(["a", "b", "c"], ziel, new CopyDefaults(), Move: true, StartNow: false, TargetSubdirs: ["A", "B", "C"], FromList: true)
            {
                ListBaseDir = Path.GetTempPath(),
            };
            CopyRequest rest = r.Without([0, 2]);
            Assert.Equal(new[] { "b" }, rest.Sources);
            Assert.Equal(new[] { "B" }, rest.TargetSubdirs);
            Assert.Equal((ziel, true, true, Path.GetTempPath()), (rest.TargetDir, rest.Move, rest.FromList, rest.ListBaseDir));
            Assert.Same(r.Options, rest.Options);
            var flat = r with { TargetSubdirs = null };
            Assert.Null(flat.Without([1]).TargetSubdirs);
            Assert.Equal(new[] { "a", "c" }, flat.Without([1]).Sources);
        }

        /// <summary>
        /// (a) Verschieben aus einer Liste nach Archiv\A: x.pdf liegt schon dort – es wird ausgelassen (nichts zu tun), die anderen werden
        /// verschoben, die Meldung nennt die Zahl der ausgelassenen.
        /// </summary>
        [Fact]
        public async Task MoveFromList_OneAlreadyInTarget_RestMoved_OneReported()
        {
            using var e = await Setup();
            e.Ui.CopyAnswer = p => p with { TargetDir = e.T.P("Archiv/A"), TargetSubdirs = null };

            Assert.True(await e.Run("file.move"));

            var job = Assert.IsType<MoveJob>(Assert.Single(await e.AllJobsDone()));
            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(new[] { e.T.P("Archiv/B/C/y.pdf"), e.T.P("Archiv/eins.txt") }, job.Request.Sources.Order(StringComparer.OrdinalIgnoreCase));
            Assert.Equal(new[] { "A/", "A/eins.txt:1", "A/x.pdf:xx", "A/y.pdf:yyy", "B/", "B/C/" }, Tree(e.T.P("Archiv")));
            Assert.Equal((L.T("1 Eintrag lag schon in seinem Zielordner und wurde ausgelassen."), false), Assert.Single(e.Ui.Notes));
        }

        /// <summary>(a) Kopieren aus einer Liste nach Archiv\B\C: y.pdf liegt schon dort – kein „y (2).pdf“, die anderen werden kopiert.</summary>
        [Fact]
        public async Task CopyFromList_OneAlreadyInTarget_NoDuplicate()
        {
            using var e = await Setup();
            e.Ui.CopyAnswer = p => p with { TargetDir = e.T.P("Archiv/B/C"), TargetSubdirs = null };

            Assert.True(await e.Run("file.copy"));

            var job = Assert.IsType<CopyJob>(Assert.Single(await e.AllJobsDone()));
            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(new[] { "eins.txt:1", "x.pdf:xx", "y.pdf:yyy" }, Tree(e.T.P("Archiv/B/C")));
            Assert.Equal((L.T("1 Eintrag lag schon in seinem Zielordner und wurde ausgelassen."), false), Assert.Single(e.Ui.Notes));
            Assert.Equal(new[] { "Copied Archiv/B/C/eins.txt", "Copied Archiv/B/C/x.pdf" }, Steps(Assert.Single(e.J.Recent()).Action, e.T).Order(StringComparer.Ordinal));
        }

        /// <summary>
        /// (a) Liegen alle Einträge schon in ihrem Ziel (Ordnerstruktur zurück in den Ausgangsordner), gibt es nichts zu tun: die Meldung
        /// „Quelle und Ziel sind derselbe Ordner“ nennt den ersten Eintrag und die Zahl der übrigen bzw. den einen – kein Auftrag. Für
        /// Kopieren wie für Verschieben.
        /// </summary>
        [Theory]
        [InlineData("file.copy")]
        [InlineData("file.move")]
        public async Task List_AllAlreadyInTarget_SameFolderMessage_NamesEntry(string id)
        {
            using var e = await Setup();
            e.Ui.CopyAnswer = p => p with { TargetDir = e.T.P("Archiv") };   // mit Ordnerstruktur: jede Datei in ihren eigenen Ordner

            Assert.True(await e.Run(id));

            string first = FsPath.Name(e.Ui.CopyProposals[0].Sources[0]);
            Assert.Equal((L.F("Quelle und Ziel sind derselbe Ordner: {0} und {1} weitere", first, 2), true), Assert.Single(e.Ui.Notes));
            Assert.Empty(e.Queue.Jobs);

            // nur ein Eintrag, flach in seinen eigenen Ordner
            e.Ui.Notes.Clear();
            e.Left.View.UnmarkAll();
            Assert.True(e.Left.View.TrySelectPath(e.T.P("Archiv/A/x.pdf")));
            e.Ui.CopyAnswer = p => p with { TargetDir = e.T.P("Archiv/A"), TargetSubdirs = null };
            Assert.True(await e.Run(id));
            Assert.Equal((L.F("Quelle und Ziel sind derselbe Ordner: {0}", "x.pdf"), true), Assert.Single(e.Ui.Notes));
            Assert.Empty(e.Queue.Jobs);
            Assert.Equal(Original, Tree(e.T.P("Archiv")));
        }

        /// <summary>
        /// Aus einem Ordner-Tab bleibt es beim Bisherigen: Kopieren in den eigenen Ordner legt „Name (2)“ an, Verschieben dorthin meldet
        /// „Quelle und Ziel sind derselbe Ordner.“ ohne Namen.
        /// </summary>
        [Fact]
        public async Task FolderTab_IntoOwnFolder_Unchanged()
        {
            using var e = await Setup(new ScriptedPrompt().Conflict(ConflictChoice.Rename));
            await e.Left.LeaveListAsync().WaitAsync(Timeout, Ct);
            Assert.True(e.Left.View.TrySelect("eins.txt"));
            e.Ui.CopyAnswer = p => p with { TargetDir = e.T.P("Archiv") };

            Assert.True(await e.Run("file.copy"));
            Assert.Equal(JobState.Done, Assert.Single(await e.AllJobsDone()).State);
            Assert.Equal("1", File.ReadAllText(e.T.P("Archiv/eins (2).txt")));
            Assert.Empty(e.Ui.Notes);

            Assert.True(await e.Run("file.move"));
            Assert.Equal((L.T("Quelle und Ziel sind derselbe Ordner."), true), Assert.Single(e.Ui.Notes));
            Assert.Single(e.Queue.Jobs);
        }

        /// <summary>
        /// M1: Ziel\B wird angelegt, Ziel\B\C scheitert. Ob übersprungen, nach „Wiederholen“ doch angelegt oder der Auftrag mit „Abbrechen“
        /// beendet – Ziel\B gehört zur Rückgängig-Aktion (als oberster angelegter Ordner), die Rücknahme lässt keinen leeren Ordner zurück.
        /// </summary>
        [Theory]
        [InlineData(ErrorAnswer.Skip)]
        [InlineData(ErrorAnswer.Retry)]
        [InlineData(ErrorAnswer.Abort)]
        public async Task KeepStructure_DeeperFolderFails_CreatedParentStaysInUndo(ErrorAnswer answer)
        {
            bool retry = answer == ErrorAnswer.Retry;
            using var e = await Setup(new ScriptedPrompt().Error(answer));
            int failures = 0;
            string deep = e.T.P("Ziel/B/C");
            e.Fs.BeforeCall = (m, path) =>
            {
                if (m == nameof(IFileSystem.CreateDirectory) && string.Equals(path, deep, StringComparison.OrdinalIgnoreCase) && (!retry || failures++ == 0))
                    throw new FsException(FsError.AccessDenied, path, "verweigert");
            };

            Assert.True(await e.Run("file.copy"));

            Job job = Assert.Single(await e.AllJobsDone());
            Assert.Equal(answer switch { ErrorAnswer.Retry => JobState.Done, ErrorAnswer.Abort => JobState.Failed, _ => JobState.DoneWithIssues }, job.State);
            Assert.Equal(retry ? Original : new[] { "A/", "A/x.pdf:xx", "B/", "eins.txt:1" }, Tree(e.Ziel));
            UndoAction act = Assert.Single(e.J.Recent()).Action;
            string[] expectedSteps = retry
                ? ["Copied Ziel/A/x.pdf", "Copied Ziel/B/C/y.pdf", "Copied Ziel/eins.txt", "Created Ziel/A", "Created Ziel/B"]
                : ["Copied Ziel/A/x.pdf", "Copied Ziel/eins.txt", "Created Ziel/A", "Created Ziel/B"];      // ohne Wiederholen fehlt y.pdf
            Assert.Equal(expectedSteps, Steps(act, e.T).Order(StringComparer.Ordinal));

            e.Fs.BeforeCall = null;
            Assert.Equal(JobState.Done, (await e.Undo()).State);
            Assert.Empty(Tree(e.Ziel));
        }

        /// <summary>
        /// M3: mit Ordnerstruktur in einen vorhandenen Unterordner, der schon eine gleichnamige Datei hat – die übliche Konfliktfrage, nichts
        /// wird überschrieben (hier: Überspringen); beim Verschieben bleibt die Quelle.
        /// </summary>
        [Theory]
        [InlineData("file.copy")]
        [InlineData("file.move")]
        public async Task KeepStructure_ExistingSameNameInSubfolder_Asked_NothingOverwritten(string id)
        {
            var prompt = new ScriptedPrompt().Conflict(ConflictChoice.Skip);
            using var e = await Setup(prompt);
            e.T.File("Ziel/A/x.pdf", "alt");

            Assert.True(await e.Run(id));

            Assert.NotEqual(JobState.Failed, Assert.Single(await e.AllJobsDone()).State);
            ConflictInfo asked = Assert.Single(prompt.Conflicts);
            Assert.Equal((e.T.P("Archiv/A/x.pdf"), e.T.P("Ziel/A/x.pdf")), (asked.SourcePath, asked.TargetPath));
            Assert.Equal(new[] { "A/", "A/x.pdf:alt", "B/", "B/C/", "B/C/y.pdf:yyy", "eins.txt:1" }, Tree(e.Ziel));
            Assert.Equal("xx", File.ReadAllText(e.T.P("Archiv/A/x.pdf")));
        }
    }
}
