using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Testing;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Befehle in Listen-Tabs (Konzept 5.1) am echten Dateisystem (Temp-Ordner): jeder Befehl nimmt den Pfad des Eintrags, Befehle ohne
    /// Zielordner sind nicht verfügbar und sagen warum, „Gehe zu Ordner des Eintrags“, Verlassen der Liste, Strg+R führt die Quelle erneut
    /// aus. Der Papierkorb ist durch <see cref="StubShell"/> ersetzt (löscht im Test einfach). In der Sprach-Sammlung wegen Meldungsvergleichen.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class ListCommandsTests
    {
        public ListCommandsTests() => L.Init("de");   // Sprache selbst setzen: die Reihenfolge der Klassen in der Sammlung ist nicht fest

        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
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
            public required TestListSource Source;
            public PanelTab Left => Ws.Left.Active;
            public PanelTab Right => Ws.Right.Active;
            public JobQueue Queue => S.Queue!;
            public string A => T.P("Archiv/A/Rechnung.pdf");
            public string B => T.P("Archiv/B/Rechnung.pdf");
            public string Notiz => T.P("Archiv/B/C/Notiz.txt");
            public Task<bool> Run(string id) => R.ExecuteAsync(id, C);

            public async Task<Job[]> AllJobsDone()
            {
                var jobs = Queue.Jobs.ToArray();
                foreach (var j in jobs) await j.Completion.WaitAsync(Timeout, Ct);
                return jobs;
            }

            public void Dispose()
            {
                foreach (var tab in Ws.Left.Tabs.Concat(Ws.Right.Tabs)) tab.Dispose();
                T.Dispose();
            }
        }

        /// <summary>
        /// Links ein Suchergebnis über Archiv (A\Rechnung.pdf, B\Rechnung.pdf, B\C\Notiz.txt), rechts der leere Ordner Ziel; links aktiv,
        /// nichts markiert.
        /// </summary>
        static async Task<Env> Setup(ListKind kind = ListKind.Search)
        {
            var t = new TempTree("aitri-listcmd-");
            t.File("Archiv/A/Rechnung.pdf", "aaa");
            t.File("Archiv/B/Rechnung.pdf", "bb");
            t.File("Archiv/B/C/Notiz.txt", "n");
            t.Dir("Ziel");
            var win = TestPlatform.Windows();
            var shell = new StubShell(win.Shell)
            {
                RecycleFunc = ps =>
                {
                    foreach (string p in ps) File.Delete(p);
                    return Array.Empty<RecycleFailure>();
                },
            };
            var p = new TestPlatform(win.Fs, shell);
            var ws = new Workspace(p, t.P("Archiv"));
            await ws.Left.Active.NavigateAsync(t.P("Archiv"));
            await ws.Right.Active.NavigateAsync(t.P("Ziel"));
            var source = new TestListSource(kind == ListKind.Flat ? "Flach: Archiv" : "Suche: rech", t.P("Archiv"),
            [
                TestListSource.Entry(t.P("Archiv/A"), "Rechnung.pdf", size: 3),
                TestListSource.Entry(t.P("Archiv/B"), "Rechnung.pdf", size: 2),
                TestListSource.Entry(t.P("Archiv/B/C"), "Notiz.txt"),
            ], kind);
            await ws.Left.Active.ShowListAsync(source);
            var ui = new FakeUiHost();
            var s = new AppServices
            {
                Visits = new VisitStore(),
                Favorites = new Favorites(),
                Keys = KeyMap.FromTemplate("commander"),
                Queue = new JobQueue(new ScriptedPrompt(), TimeSpan.FromMilliseconds(100)),
            };
            var r = new CommandRegistry();
            CoreCommands.Register(r);
            FileCommands.Register(r);
            ViewCommands.Register(r);
            return new Env
            {
                T = t, Ws = ws, R = r, Ui = ui, S = s, Shell = shell, Source = source,
                C = new CommandContext { Ws = ws, Platform = p, Ui = ui, Services = s },
            };
        }

        static string GotoKey(Env e) => e.S.Keys.Effective("nav.gotoFolder")[0].Display(OperatingSystem.IsMacOS());

        // ---- Markierung über den Pfad ----

        [Fact]
        public async Task ListTab_SameNameTwoFolders_DeleteOnlyMarkedOne()
        {
            using var e = await Setup();
            Assert.True(e.Left.View.TrySelectPath(e.B));
            e.Left.View.ToggleMark();
            Assert.True(e.Left.View.TrySelectPath(e.A));   // Cursor auf dem gleichnamigen, nicht markierten

            e.Left.View.SetSort(SortKey.Name);
            e.Left.View.SetFilter("rech");
            Assert.Equal(2, e.Left.View.Visible.Count);
            Assert.Equal(new[] { e.B }, e.Left.View.Visible.Where(i => i.Marked).Select(e.Left.PathOf));

            Assert.True(await e.Run("file.delete"));
            var job = Assert.IsType<DeleteJob>(Assert.Single(await e.AllJobsDone()));
            Assert.Equal(new[] { e.B }, job.Paths);
            Assert.False(File.Exists(e.B));
            Assert.True(File.Exists(e.A));
        }

        // ---- jeder Befehl nimmt den Pfad des Eintrags ----

        [Theory]
        [InlineData("view.file")]
        [InlineData("edit.file")]
        [InlineData("file.copy")]
        [InlineData("file.move")]
        [InlineData("file.delete")]
        [InlineData("file.rename")]
        [InlineData("file.multiRename")]
        [InlineData("nav.copyPath")]
        [InlineData("cmdline.insertPath")]
        [InlineData("file.openDefault")]
        public async Task Commands_UsePathOfEntry(string id)
        {
            using var e = await Setup();
            e.Ui.CopyAnswer = _ => null;   // Kopieren/Verschieben: nur der Vorschlag zählt
            Assert.True(e.Left.View.TrySelectPath(e.B));

            Assert.True(await e.Run(id), id + ": " + e.R.WhyNot(id, e.C));

            string? got = id switch
            {
                "view.file" => Assert.Single(e.Ui.ViewerOpens) is var v ? v.Files[v.Index] : null,
                "edit.file" => Assert.Single(e.Shell.Edited),
                "file.copy" or "file.move" => Assert.Single(Assert.Single(e.Ui.CopyProposals).Sources),
                "file.delete" => Assert.Single(Assert.IsType<DeleteJob>(Assert.Single(await e.AllJobsDone())).Paths),
                "file.rename" => Assert.Single(e.Ui.RenamePaths),
                "file.multiRename" => Assert.Single(Assert.Single(e.Ui.MultiRenameAsks)).Path,
                "nav.copyPath" => Assert.Single(e.Ui.Copied),
                "cmdline.insertPath" => Assert.Single(e.Ui.CommandLineInserts)!.Trim().Trim('"'),
                "file.openDefault" => Assert.Single(e.Shell.Opened),
                _ => null,
            };
            Assert.Equal(e.B, got);
            if (id == "view.file")
            {
                // Blättern über die Dateien der Liste, jede mit ihrem Pfad
                Assert.Equal(new[] { e.A, e.B, e.Notiz }.Order(StringComparer.OrdinalIgnoreCase),
                    e.Ui.ViewerOpens[0].Files.Order(StringComparer.OrdinalIgnoreCase));
            }
            if (id is "file.copy" or "file.move") Assert.Equal(e.T.P("Ziel"), e.Ui.CopyProposals[0].TargetDir);
        }

        // ---- ohne Zielordner: nicht verfügbar, mit Grund ----

        [Theory]
        [InlineData(ListKind.Search, "Im Suchergebnis gibt es keinen Zielordner – mit {0} in den Ordner des Eintrags wechseln.")]
        [InlineData(ListKind.Flat, "In der flachen Ansicht gibt es keinen Zielordner – mit {0} in den Ordner des Eintrags wechseln.")]
        public async Task Mkdir_InListTab_Unavailable_WithReason(ListKind kind, string reason)
        {
            using var e = await Setup(kind);
            foreach (string id in new[] { "file.mkdir", "file.newFile" })
            {
                Assert.False(e.R.CanExecute(id, e.C), id);
                Assert.Equal(L.F(reason, GotoKey(e)), e.R.WhyNot(id, e.C));
                Assert.False(await e.Run(id));
            }
            Assert.Empty(e.Ui.NameAsks);
            Assert.Equal("Umschalt+Eingabe", GotoKey(e));   // die Taste von „Gehe zu Ordner des Eintrags“
        }

        [Fact]
        public async Task Copy_TargetIsListTab_Unavailable_WithReason()
        {
            using var e = await Setup();
            // links wieder ein Ordner, rechts eine Liste
            await e.Left.LeaveListAsync();
            await e.Right.ShowListAsync(new TestListSource("Suche: x", e.T.P("Ziel"), [TestListSource.Entry(e.T.P("Archiv/A"), "Rechnung.pdf")]));
            Assert.True(e.Left.View.TrySelect("A"));

            foreach (string id in new[] { "file.copy", "file.move" })
            {
                Assert.False(e.R.CanExecute(id, e.C), id);
                Assert.Equal(L.T("Das andere Panel zeigt eine Liste – dort zuerst einen Ordner öffnen."), e.R.WhyNot(id, e.C));
                Assert.Equal(L.T("Das andere Panel zeigt eine Liste – dort zuerst einen Ordner öffnen."), CommandSelection.NoTargetReason(e.C));
            }
            Assert.True(e.R.CanExecute("file.delete", e.C));   // braucht kein Ziel

            // aus der Liste in einen Ordner geht es
            e.Ws.Switch();
            Assert.Null(CommandSelection.NoTargetReason(e.C));
            Assert.True(e.R.CanExecute("file.copy", e.C));
        }

        // ---- Gehe zu Ordner des Eintrags ----

        [Fact]
        public async Task GotoFolder_OpensNewTab_CursorOnFile()
        {
            using var e = await Setup();
            PanelTab list = e.Left;
            Assert.True(list.View.TrySelectPath(e.B));
            CommandDef def = e.R.All.Single(d => d.Id == "nav.gotoFolder");
            Assert.True(def.KiDirect);
            Assert.False(def.ModifiesFiles);
            Assert.Equal("Navigation", def.Category);

            Assert.True(await e.Run("nav.gotoFolder"));

            Assert.Equal(2, e.Ws.Left.Tabs.Count);
            PanelTab opened = e.Left;
            Assert.NotSame(list, opened);
            Assert.False(opened.IsList);
            Assert.Equal(e.T.P("Archiv/B"), opened.Path);
            Assert.Equal(LoadState.Idle, opened.State);
            Assert.Equal("Rechnung.pdf", opened.View.Current!.Entry.Name);
            Assert.True(list.IsList);   // die Liste bleibt

            // im Ordner-Tab nicht verfügbar
            Assert.False(e.R.CanExecute("nav.gotoFolder", e.C));
            Assert.NotNull(e.R.WhyNot("nav.gotoFolder", e.C));
        }

        // ---- Verlassen der Liste ----

        [Fact]
        public async Task NavParent_InListTab_LeavesToBaseFolder_CursorOnContainingFolder()
        {
            using var e = await Setup();
            PanelTab tab = e.Left;
            Assert.True(tab.View.TrySelectPath(e.Notiz));
            Assert.False(e.R.CanExecute("nav.forward", e.C));
            Assert.NotNull(e.R.WhyNot("nav.forward", e.C));

            Assert.True(await e.Run("nav.parent"));
            await SettleAsync(tab);

            Assert.False(tab.IsList);
            Assert.Equal(e.T.P("Archiv"), tab.Path);
            Assert.True(tab.View.Visible[0].IsParent);
            Assert.Equal("B", tab.View.Current!.Entry.Name);   // oberster Eintrag unter Archiv, der die Notiz enthält
            Assert.Equal(SortKey.Name, tab.View.Sort);        // die Sortierung von vorher

            // Zurück wirkt in der Liste ebenso
            await tab.ShowListAsync(e.Source);
            Assert.True(tab.View.TrySelectPath(e.A));
            Assert.True(e.R.CanExecute("nav.back", e.C));
            Assert.True(await e.Run("nav.back"));
            await SettleAsync(tab);
            Assert.False(tab.IsList);
            Assert.Equal("A", tab.View.Current!.Entry.Name);

            // Navigation in einen Ordner verlässt die Liste im selben Tab
            await tab.ShowListAsync(e.Source);
            await tab.NavigateAsync(e.T.P("Ziel"));
            Assert.False(tab.IsList);
            Assert.Equal(e.T.P("Ziel"), tab.Path);
        }

        static async Task SettleAsync(PanelTab tab)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (tab.State is LoadState.Loading or LoadState.Slow)
            {
                if (sw.ElapsedMilliseconds > 10000) throw new TimeoutException("Tab lädt noch");
                await Task.Delay(5, Ct);
            }
        }

        // ---- Strg+R ----

        [Fact]
        public async Task Refresh_InListTab_RerunsSource()
        {
            using var e = await Setup();
            PanelTab tab = e.Left;
            Assert.Equal(1, e.Source.Runs);
            Assert.True(tab.View.TrySelectPath(e.Notiz));
            tab.View.ToggleMark();
            Assert.True(tab.View.TrySelectPath(e.B));
            // inzwischen hat ein anderes Programm A\Rechnung.pdf entfernt und B\neu.txt angelegt
            e.Source.Next = () =>
            [
                TestListSource.Entry(e.T.P("Archiv/B"), "Rechnung.pdf"),
                TestListSource.Entry(e.T.P("Archiv/B/C"), "Notiz.txt"),
                TestListSource.Entry(e.T.P("Archiv/B"), "neu.txt"),
            ];

            Assert.True(await e.Run("nav.refresh"));
            await SettleAsync(tab);

            Assert.Equal(2, e.Source.Runs);
            Assert.True(tab.IsList);
            Assert.Equal(new[] { e.B, e.T.P("Archiv/B/neu.txt"), e.Notiz }.Order(StringComparer.OrdinalIgnoreCase),
                tab.View.Visible.Select(tab.PathOf).Order(StringComparer.OrdinalIgnoreCase));
            Assert.Equal(new[] { e.Notiz }, tab.View.Visible.Where(i => i.Marked).Select(tab.PathOf));
            Assert.Equal(e.B, tab.PathOf(tab.View.Current!));
            Assert.False(tab.Partial);
        }

        // ---- Tasten ----

        [Fact]
        public void KeyMaps_GotoFolder_ShiftEnter_BothTemplates_NoConflict()
        {
            var shiftEnter = KeyChord.Parse("Shift+Enter");
            foreach (string template in KeyMapTemplates.Names)
            {
                var m = KeyMap.FromTemplate(template);
                Assert.Contains(shiftEnter, m.For("nav.gotoFolder"));
                Assert.Equal("nav.gotoFolder", m.Lookup(shiftEnter));
                Assert.Empty(m.Conflicts());
            }
        }

        // ==== Fix-Runde 1 ====

        /// <summary>
        /// M2: Sortieren nach „Ordner“ ist ein Befehl (nur in Listen, sonst mit Grund), ebenso nach Erstellungsdatum; beide mit Suchwörtern und
        /// Tasten in beiden Vorlagen, ohne Konflikt.
        /// </summary>
        [Fact]
        public async Task SortFolder_And_SortCreated_AreCommands()
        {
            using var e = await Setup();
            foreach (string id in new[] { "view.sortFolder", "view.sortCreated" })
            {
                CommandDef def = e.R.All.Single(d => d.Id == id);
                Assert.Equal("Ansicht", def.Category);
                Assert.True(def.KiDirect);
                Assert.False(def.ModifiesFiles);
                Assert.NotEmpty(def.Keywords);
                foreach (string template in KeyMapTemplates.Names)
                {
                    var m = KeyMap.FromTemplate(template);
                    Assert.NotEmpty(m.For(id));
                    Assert.Empty(m.Conflicts());
                }
            }

            e.Left.View.SetSort(SortKey.Name);
            Assert.True(await e.Run("view.sortFolder"));
            Assert.Equal(SortKey.Folder, e.Left.View.Sort);
            Assert.False(e.Left.View.Descending);
            Assert.True(await e.Run("view.sortFolder"));   // noch einmal: absteigend
            Assert.True(e.Left.View.Descending);
            Assert.True(await e.Run("view.sortCreated"));
            Assert.Equal(SortKey.Created, e.Left.View.Sort);

            // im Ordner-Tab gibt es keine Spalte „Ordner“
            e.Ws.Switch();
            Assert.False(e.R.CanExecute("view.sortFolder", e.C));
            Assert.Equal(L.T("Nach Ordner sortieren geht nur im Suchergebnis und in der flachen Ansicht."), e.R.WhyNot("view.sortFolder", e.C));
            Assert.True(await e.Run("view.sortCreated"));
            Assert.Equal(SortKey.Created, e.Right.View.Sort);
        }

        /// <summary>
        /// M6: Mehrere gleichnamige Einträge in einer Liste – die Rückfragen nennen den Ordner dazu (welche „Rechnung.pdf“ gemeint ist); ein
        /// eindeutiger Name bleibt kurz.
        /// </summary>
        [Fact]
        public async Task Delete_SameNamedEntries_ConfirmationNamesFolder()
        {
            using var e = await Setup();
            e.S.Settings.ConfirmRecycle = true;
            e.Ui.ConfirmDeleteResult = false;   // nur die Rückfrage
            e.Left.View.MarkAll();
            string a = FsPath.Combine("A", "Rechnung.pdf"), b = FsPath.Combine("B", "Rechnung.pdf");

            Assert.True(await e.Run("file.delete"));
            Assert.Equal(new[] { a, b, "Notiz.txt" }.Order(), Assert.Single(e.Ui.DeleteConfirms).Summary.Names.Order());

            Assert.True(await e.Run("file.deletePermanent"));   // gezählt im Hintergrund – die Namen ebenso
            Assert.Equal(new[] { a, b, "Notiz.txt" }.Order(), e.Ui.DeleteConfirms[1].Summary.Names.Order());
            Assert.Empty(e.Queue.Jobs);

            // die Anzeige eines einzelnen Eintrags (Rechtsklickmenü, Rückfrage der Befehlspalette)
            PanelTab tab = e.Left;
            Assert.Equal(b, CommandSelection.DisplayName(tab, tab.View.Visible.Single(i => tab.PathOf(i) == e.B)));
            Assert.Equal("Notiz.txt", CommandSelection.DisplayName(tab, tab.View.Visible.Single(i => tab.PathOf(i) == e.Notiz)));
            // im Ordner-Tab immer nur der Name
            await tab.LeaveListAsync();
            Assert.True(tab.View.TrySelect("A"));
            Assert.Equal("A", CommandSelection.DisplayName(tab, tab.View.Current!));
        }

        /// <summary>M9: Ohne Taste für „Gehe zu Ordner des Eintrags“ nennt der Grund den Befehl – im Englischen ohne deutsche Anführungszeichen.</summary>
        [Fact]
        public async Task Mkdir_NoGotoKey_ReasonNamesCommand_NoGermanQuotesInEnglish()
        {
            using var e = await Setup();
            e.S.Keys.Set("nav.gotoFolder", Array.Empty<KeyChord>());
            Assert.Equal(L.T("Im Suchergebnis gibt es keinen Zielordner – mit „Gehe zu Ordner des Eintrags“ in den Ordner des Eintrags wechseln."),
                e.R.WhyNot("file.mkdir", e.C));
            try
            {
                L.Init("en");
                string reason = e.R.WhyNot("file.mkdir", e.C)!;
                Assert.DoesNotContain("„", reason);
                Assert.DoesNotContain("“", reason.Replace("“Go to entry's folder”", ""));
                Assert.Contains("Go to entry's folder", reason);
            }
            finally
            {
                L.Init("de");
            }
        }
    }
}
