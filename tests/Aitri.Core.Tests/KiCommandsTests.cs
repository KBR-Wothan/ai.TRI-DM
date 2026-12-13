using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Testing;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Befehle der KI-Werkzeuge von Stand 4.1 (<see cref="KiCommands"/>): Zusammenfassen, Ordner aufräumen, Letzten Fehler erklären. Verfügbar
    /// nur mit eingerichteter Funktion (<see cref="AppServices.KiAvailable"/>), sonst mit dem Grund „nicht eingerichtet“ (Grundregel 1); Ziele
    /// aus der Ansicht bzw. der Warteschlange, nie aus dem Dateisystem. Ersatz-Dateisystem, nie eine KI-Anfrage. In der Sprach-Sammlung, weil
    /// Texte verglichen werden.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public sealed class KiCommandsTests
    {
        public KiCommandsTests() => L.Init("de");   // Sprache selbst setzen: die Reihenfolge der Klassen in der Sammlung ist nicht fest

        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
        static CancellationToken Ct => TestContext.Current.CancellationToken;
        static readonly string Root = Path.Combine(Path.GetTempPath(), "aitri-fake-kicmd");
        static string P(params string[] parts) => parts.Aggregate(Root, FsPath.Combine);
        static FileEntry F(string n) => FakeFileSystem.File(n);
        static FileEntry D(string n) => FakeFileSystem.Dir(n);

        static readonly string[] Ids = { "ki.summarize", "ki.organize", "ki.explainError" };

        sealed class Env
        {
            public required Workspace Ws;
            public required CommandRegistry R;
            public required CommandContext C;
            public required FakeUiHost Ui;
            public required AppServices S;
            public PanelTab Left => Ws.Left.Active;
            public DirectoryView View => Left.View;
            public JobQueue Queue => S.Queue!;

            public void Mark(params string[] names)
            {
                foreach (string n in names)
                {
                    Assert.True(View.TrySelect(n), n);
                    View.ToggleMark();
                }
            }

            public string[] OrganizeNames() => KiCommands.OrganizeItems(View).Select(i => i.Entry.Name).ToArray();
        }

        /// <summary>
        /// Links „Ablage“ (Ordner „Archiv“, drei Dateien), darunter „Einzeln“ (eine Datei) und „Leer“; links aktiv in „Ablage“. KI für alle
        /// Funktionen eingerichtet, außer <paramref name="available"/> sagt etwas anderes.
        /// </summary>
        static async Task<Env> Setup(Func<KiFeature, bool>? available = null, bool ki = true)
        {
            var fs = new FakeFileSystem()
                .AddDir(P("Ablage"), D("Archiv"), F("Rechnung R-1043.pdf"), F("Mietvertrag Musterstraße 1.pdf"), F("Urlaub 2024 001.jpg"))
                .AddDir(P("Ablage", "Archiv"))
                .AddDir(P("Einzeln"), F("Rechnung R-1043.pdf"))
                .AddDir(P("Leer"))
                .AddDir(P("R"));
            var p = new FakePlatform(fs);
            var ws = new Workspace(p, P("Ablage"));
            await ws.Left.Active.NavigateAsync(P("Ablage"));
            await ws.Right.Active.NavigateAsync(P("R"));
            var ui = new FakeUiHost();
            var s = new AppServices
            {
                Visits = new VisitStore(),
                Favorites = new Favorites(),
                Keys = KeyMap.FromTemplate("commander"),
                Queue = new JobQueue(new ScriptedPrompt(), TimeSpan.FromMilliseconds(100)),
                KiAvailable = ki ? available ?? (_ => true) : null,
            };
            var r = new CommandRegistry();
            KiCommands.Register(r);
            return new Env { Ws = ws, R = r, Ui = ui, S = s, C = new CommandContext { Ws = ws, Platform = p, Ui = ui, Services = s } };
        }

        /// <summary>Auftrag mit <paramref name="issues"/> Problemen; <paramref name="fail"/>: scheitert (Failed mit einem Problem).</summary>
        sealed class IssueJob(string title, int issues, bool fail) : Job
        {
            public override string Title => title;

            protected internal override Task RunAsync(JobContext ctx)
            {
                for (int i = 0; i < issues; i++) AddIssue(new JobIssue(P("Ablage", "x" + i), "Zugriff verweigert"));
                if (fail) throw new IOException("kaputt");
                return Task.CompletedTask;
            }
        }

        static IssueJob Job(string title, int issues = 0, bool fail = false) => new(title, issues, fail);

        static async Task Run(Env e, params Job[] jobs)
        {
            foreach (Job j in jobs) e.Queue.Enqueue(j);
            foreach (Job j in jobs) await j.Completion.WaitAsync(Timeout, Ct);
        }

        [Fact]
        public async Task KiCommands_NotConfigured_NotExecutable_WhyNotSaysNotConfigured()
        {
            string notConfigured = new KiBlockedException(KiGateResult.NotConfigured).Message;
            foreach (Env e in new[] { await Setup(ki: false), await Setup(_ => false) })
            {
                // sonst wäre alles da: Datei unter dem Cursor, drei Dateien, ein Auftrag mit Problemen
                Assert.True(e.View.TrySelect("Rechnung R-1043.pdf"));
                await Run(e, Job("Kopieren", issues: 1));
                foreach (string id in Ids)
                {
                    Assert.False(e.R.CanExecute(id, e.C), id);
                    Assert.Equal(notConfigured, e.R.WhyNot(id, e.C));
                    Assert.False(await e.R.ExecuteAsync(id, e.C));
                }
                Assert.Equal(0, e.Ui.Count(nameof(IUiHost.RunKiToolAsync)));
            }

            // je Funktion: nur die eingerichtete ist verfügbar
            var only = await Setup(f => f == KiFeature.Organize);
            Assert.True(only.R.CanExecute("ki.organize", only.C));
            Assert.True(only.View.TrySelect("Rechnung R-1043.pdf"));
            Assert.False(only.R.CanExecute("ki.summarize", only.C));
        }

        [Fact]
        public async Task KiSummarize_NeedsEntryUnderCursor()
        {
            var e = await Setup();
            Assert.True(e.View.Current!.IsParent);   // „..“ steht zuerst
            Assert.False(e.R.CanExecute("ki.summarize", e.C));
            Assert.Equal(CommandRegistry.NoEntry("Zusammenfassen (KI)"), e.R.WhyNot("ki.summarize", e.C));

            Assert.True(e.View.TrySelect("Rechnung R-1043.pdf"));
            Assert.True(e.R.CanExecute("ki.summarize", e.C));
            Assert.True(e.View.TrySelect("Archiv"));
            Assert.True(e.R.CanExecute("ki.summarize", e.C));
            Assert.Null(e.R.WhyNot("ki.summarize", e.C));

            // leerer Ordner: nichts unter dem Cursor
            await e.Left.NavigateAsync(P("Leer"));
            Assert.False(e.R.CanExecute("ki.summarize", e.C));
        }

        [Fact]
        public async Task KiOrganize_MarkedFilesOrAllFiles_FoldersExcluded()
        {
            var e = await Setup();
            // nichts markiert: alle Dateien direkt im Ordner, ohne „..“ und Ordner
            Assert.Equal(new[] { "Mietvertrag Musterstraße 1.pdf", "Rechnung R-1043.pdf", "Urlaub 2024 001.jpg" }, e.OrganizeNames().OrderBy(n => n, StringComparer.Ordinal));
            Assert.True(e.R.CanExecute("ki.organize", e.C));

            // zwei markiert: nur sie
            e.Mark("Rechnung R-1043.pdf", "Urlaub 2024 001.jpg");
            Assert.Equal(new[] { "Rechnung R-1043.pdf", "Urlaub 2024 001.jpg" }, e.OrganizeNames().OrderBy(n => n, StringComparer.Ordinal));

            // ein markierter Ordner zählt nicht
            e.Mark("Archiv");
            Assert.Equal(new[] { "Rechnung R-1043.pdf", "Urlaub 2024 001.jpg" }, e.OrganizeNames().OrderBy(n => n, StringComparer.Ordinal));
            Assert.True(e.R.CanExecute("ki.organize", e.C));
        }

        [Fact]
        public async Task KiOrganize_LessThanTwoFiles_NotExecutable_WithReason()
        {
            const string TooFew = "Ordner aufräumen braucht mindestens zwei Dateien.";
            var e = await Setup();
            // nur ein Ordner markiert: es gilt die Markierung – keine Datei
            e.Mark("Archiv");
            Assert.Empty(e.OrganizeNames());
            Assert.False(e.R.CanExecute("ki.organize", e.C));
            Assert.Equal(TooFew, e.R.WhyNot("ki.organize", e.C));

            // eine Datei markiert
            e.View.UnmarkAll();
            e.Mark("Rechnung R-1043.pdf");
            Assert.Equal(TooFew, e.R.WhyNot("ki.organize", e.C));

            // Ordner mit nur einer Datei, leerer Ordner
            await e.Left.NavigateAsync(P("Einzeln"));
            Assert.Single(e.OrganizeNames());
            Assert.Equal(TooFew, e.R.WhyNot("ki.organize", e.C));
            await e.Left.NavigateAsync(P("Leer"));
            Assert.Empty(e.OrganizeNames());
            Assert.False(await e.R.ExecuteAsync("ki.organize", e.C));
            Assert.Equal(0, e.Ui.Count(nameof(IUiHost.RunKiToolAsync)));
        }

        [Fact]
        public async Task KiExplain_NoJobWithIssues_NotExecutable()
        {
            const string NoJob = "Kein Auftrag mit Fehlern in der Warteschlange.";
            var e = await Setup();
            Assert.Null(KiCommands.LastJobWithIssues(e.S));
            Assert.False(e.R.CanExecute("ki.explainError", e.C));
            Assert.Equal(NoJob, e.R.WhyNot("ki.explainError", e.C));

            // fertig ohne Probleme und abgebrochen zählen nicht
            var cancelled = new TestJob("Abbrechen", async ctx => await Task.Delay(Timeout, ctx.Token));
            await Run(e, Job("Kopieren"));
            e.Queue.StartNow(cancelled);
            e.Queue.Cancel(cancelled);
            await cancelled.Completion.WaitAsync(Timeout, Ct);
            Assert.Null(KiCommands.LastJobWithIssues(e.S));
            Assert.Equal(NoJob, e.R.WhyNot("ki.explainError", e.C));

            // ohne Warteschlange
            e.S.Queue = null;
            Assert.Null(KiCommands.LastJobWithIssues(e.S));
            Assert.False(e.R.CanExecute("ki.explainError", e.C));
        }

        [Fact]
        public async Task KiExplain_LastJobWithIssues_PicksNewest()
        {
            var e = await Setup();
            var older = Job("Kopieren", issues: 2);
            var failed = Job("Verschieben", fail: true);
            var clean = Job("Löschen");
            await Run(e, older, failed, clean);
            Assert.Equal(JobState.DoneWithIssues, older.State);
            Assert.Equal(JobState.Failed, failed.State);

            Assert.Same(failed, KiCommands.LastJobWithIssues(e.S));
            Assert.True(e.R.CanExecute("ki.explainError", e.C));

            var newest = Job("Kopieren", issues: 1);
            await Run(e, newest);
            Assert.Same(newest, KiCommands.LastJobWithIssues(e.S));
        }

        /// <summary>
        /// Stand 4 (Listen-Tabs): in einer flachen Ansicht bzw. einem Suchergebnis mit zwei gleichnamigen Dateien aus verschiedenen Ordnern
        /// geht „Ordner aufräumen“ nicht (kein Ordner, Grund wie bei den anderen Ordner-Befehlen); „Zusammenfassen“ geht, und der Pfad der
        /// Zeile ist ihr eigener, nie Ordner des Tabs + Name.
        /// </summary>
        [Fact]
        public async Task KiCommands_ListTab_OrganizeUnavailable_SummarizeUsesRowPath()
        {
            var e = await Setup();
            string inA = P("Ablage", "Rechnung R-1043.pdf"), inB = P("Einzeln", "Rechnung R-1043.pdf");
            foreach (ListKind kind in new[] { ListKind.Flat, ListKind.Search })
            {
                await e.Left.ShowListAsync(new TestListSource("Liste", P("Ablage"),
                    [TestListSource.Entry(P("Ablage"), "Rechnung R-1043.pdf"), TestListSource.Entry(P("Einzeln"), "Rechnung R-1043.pdf"),
                     TestListSource.Entry(P("Ablage"), "Urlaub 2024 001.jpg")], kind));
                Assert.True(e.Left.IsList);
                Assert.True(KiCommands.OrganizeItems(e.View).Count >= 2);

                Assert.False(e.R.CanExecute("ki.organize", e.C));
                string? why = e.R.WhyNot("ki.organize", e.C);
                Assert.Equal(CommandSelection.NoFolderReason(e.C), why);
                Assert.StartsWith(kind == ListKind.Flat ? "In der flachen Ansicht gibt es keinen Zielordner" : "Im Suchergebnis gibt es keinen Zielordner", why);
                Assert.False(await e.R.ExecuteAsync("ki.organize", e.C));

                // die Zeile aus dem anderen Ordner: ihr eigener Pfad
                Assert.True(e.View.TrySelectPath(inB));
                Assert.True(e.R.CanExecute("ki.summarize", e.C));
                Assert.Equal(inB, CommandSelection.CurrentPath(e.C));
                Assert.True(e.View.TrySelectPath(inA));
                Assert.Equal(inA, CommandSelection.CurrentPath(e.C));
            }
            Assert.Equal(0, e.Ui.Count(nameof(IUiHost.RunKiToolAsync)));
        }

        [Fact]
        public async Task KiCommands_Run_CallsUiWithTool()
        {
            var e = await Setup();
            await Run(e, Job("Kopieren", issues: 1));
            Assert.True(e.View.TrySelect("Rechnung R-1043.pdf"));
            Assert.True(await e.R.ExecuteAsync("ki.summarize", e.C));
            Assert.True(await e.R.ExecuteAsync("ki.organize", e.C));
            Assert.True(await e.R.ExecuteAsync("ki.explainError", e.C));
            Assert.Equal(new[] { KiTool.Summarize, KiTool.Organize, KiTool.ExplainError }, e.Ui.KiTools);

            // Kategorie, Palette, Suchwörter; nur „Ordner aufräumen“ ändert Dateien, keiner ist KiDirect
            var defs = e.R.All.Where(d => Ids.Contains(d.Id)).ToList();
            Assert.Equal(3, defs.Count);
            Assert.All(defs, d => Assert.Equal(KiCommands.Cat, d.Category));
            Assert.All(defs, d => Assert.True(d.InPalette && !d.KiDirect && d.Keywords.Length > 0, d.Id));
            Assert.Equal(new[] { "ki.organize" }, defs.Where(d => d.ModifiesFiles).Select(d => d.Id));
        }

        /// <summary>Stand 5: ein Datei-Link im Ordner gehört nicht zu den Aufräum-Zielen (der Auftrag überspringt Links ohnehin).</summary>
        [Fact]
        public async Task KiOrganize_LinksExcluded()
        {
            var fs = new FakeFileSystem()
                .AddDir(P("Ablage"), F("Rechnung R-1043.pdf"), new FileEntry { Name = "Verknüpfung.pdf", Kind = EntryKind.File, IsLink = true }, F("Urlaub 2024 001.jpg"))
                .AddDir(P("R"));
            var ws = new Workspace(new FakePlatform(fs), P("Ablage"));
            await ws.Left.Active.NavigateAsync(P("Ablage"));
            string[] names = KiCommands.OrganizeItems(ws.Left.Active.View).Select(i => i.Entry.Name).ToArray();
            Assert.Equal(new[] { "Rechnung R-1043.pdf", "Urlaub 2024 001.jpg" }, names);
        }
    }
}
