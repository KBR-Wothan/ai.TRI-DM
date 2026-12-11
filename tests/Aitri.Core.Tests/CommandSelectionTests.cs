using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Worauf Auswahlbefehle wirken (<see cref="CommandSelection"/>): sonst die Markierten bzw. die Cursorzeile, mit
    /// <see cref="CommandContext.CurrentOnly"/> (Rechtsklick auf eine nicht markierte Zeile) nur die Cursorzeile – für die Prüfung der
    /// Verfügbarkeit genauso wie für die Ausführung (R1). In der Sprach-Sammlung wegen Textvergleichen.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class CommandSelectionTests
    {
        public CommandSelectionTests() => L.Init("de");   // Sprache selbst setzen: die Reihenfolge der Klassen in der Sammlung ist nicht fest

        static readonly string Root = Path.Combine(Path.GetTempPath(), "aitri-fake-sel");
        static string P(params string[] parts) => parts.Aggregate(Root, FsPath.Combine);

        sealed class Env
        {
            public required Workspace Ws;
            public required CommandRegistry R;
            public required FakeUiHost Ui;
            public required AppServices S;
            public required FakePlatform Platform;
            public PanelTab Left => Ws.Left.Active;

            public CommandContext Context(bool currentOnly = false)
                => new() { Ws = Ws, Platform = Platform, Ui = Ui, Services = S, CurrentOnly = currentOnly };

            public void Mark(params string[] names)
            {
                foreach (string n in names)
                {
                    Assert.True(Left.View.TrySelect(n), n);
                    Left.View.ToggleMark();
                }
            }

            public void Cursor(string name) => Assert.True(Left.View.TrySelect(name), name);
        }

        /// <summary>Links P("L") mit „sub“, „a.txt“, „b.txt“, „c.txt“ (mit ".."), rechts P("R"); beide geladen, links aktiv.</summary>
        static async Task<Env> Setup()
        {
            var fs = new FakeFileSystem()
                .AddDir(P("L"), FakeFileSystem.Dir("sub"), FakeFileSystem.File("a.txt"), FakeFileSystem.File("b.txt"), FakeFileSystem.File("c.txt"))
                .AddDir(P("L", "sub"))
                .AddDir(P("R"));
            var p = new FakePlatform(fs);
            var ws = new Workspace(p, P("L"));
            await ws.Left.Active.NavigateAsync(P("L"));
            await ws.Right.Active.NavigateAsync(P("R"));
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
            return new Env { Ws = ws, R = r, Ui = new FakeUiHost(), S = s, Platform = p };
        }

        static string[] Names(System.Collections.Generic.IReadOnlyList<FileItem> items) => items.Select(i => i.Entry.Name).ToArray();

        [Fact]
        public async Task Selection_CurrentOnly_IgnoresMarks()
        {
            var e = await Setup();
            e.Mark("a.txt", "c.txt");
            e.Cursor("b.txt");
            Assert.Equal(new[] { "b.txt" }, Names(CommandSelection.Items(e.Context(currentOnly: true))));

            // auf "..": nichts (auch nicht die Markierten)
            e.Left.View.Cursor = 0;
            Assert.True(e.Left.View.Current!.IsParent);
            Assert.Empty(CommandSelection.Items(e.Context(currentOnly: true)));
            // Markierung unverändert
            Assert.Equal(new[] { "a.txt", "c.txt" }, e.Left.View.Visible.Where(i => i.Marked).Select(i => i.Entry.Name));
        }

        [Fact]
        public async Task Selection_Default_MarkedOrCurrent()
        {
            var e = await Setup();
            e.Cursor("b.txt");
            Assert.Equal(new[] { "b.txt" }, Names(CommandSelection.Items(e.Context())));
            e.Mark("a.txt", "c.txt");
            e.Cursor("b.txt");
            Assert.Equal(new[] { "a.txt", "c.txt" }, Names(CommandSelection.Items(e.Context())));
        }

        /// <summary>
        /// R1: Verfügbarkeit und Grund benutzen dieselbe Auswahl wie die Ausführung. Mit Markierten und dem Cursor auf "..": ohne CurrentOnly
        /// verfügbar (die Markierten), mit CurrentOnly nicht – Grund „nichts ausgewählt“.
        /// </summary>
        [Fact]
        public async Task CurrentOnly_Availability_UsesSameSelection()
        {
            var e = await Setup();
            e.Mark("a.txt");
            e.Left.View.Cursor = 0;
            Assert.True(e.Left.View.Current!.IsParent);
            foreach (string id in new[] { "file.copy", "file.move", "file.delete", "file.deletePermanent" })
            {
                Assert.True(e.R.CanExecute(id, e.Context()), id);
                Assert.False(e.R.CanExecute(id, e.Context(currentOnly: true)), id);
                Assert.Contains("nichts ausgewählt", e.R.WhyNot(id, e.Context(currentOnly: true)));
            }
        }

        /// <summary>Endgültig löschen mit CurrentOnly: die Rückfrage nennt nur die Cursorzeile, die Markierung bleibt.</summary>
        [Fact]
        public async Task CurrentOnly_DeletePermanent_AsksOnlyForCursorRow()
        {
            var e = await Setup();
            e.Mark("a.txt", "c.txt");
            e.Cursor("b.txt");
            e.Ui.ConfirmDeleteResult = false;
            Assert.True(await e.R.ExecuteAsync("file.deletePermanent", e.Context(currentOnly: true)));
            var (summary, permanent, _) = Assert.Single(e.Ui.DeleteConfirms);
            Assert.True(permanent);
            Assert.Equal(new[] { "b.txt" }, summary.Names);
            Assert.Equal(new[] { "a.txt", "c.txt" }, e.Left.View.Visible.Where(i => i.Marked).Select(i => i.Entry.Name));
        }

        /// <summary>„Pfad kopieren“ mit CurrentOnly: nur der Pfad der Cursorzeile.</summary>
        [Fact]
        public async Task CurrentOnly_CopyPath_OnlyCursorRow()
        {
            var e = await Setup();
            e.Mark("a.txt", "c.txt");
            e.Cursor("b.txt");
            Assert.True(await e.R.ExecuteAsync("nav.copyPath", e.Context(currentOnly: true)));
            Assert.Equal(P("L", "b.txt"), Assert.Single(e.Ui.Copied));
            Assert.True(await e.R.ExecuteAsync("nav.copyPath", e.Context()));
            Assert.Equal(new[] { P("L", "a.txt"), P("L", "c.txt") }, e.Ui.Copied[1].Split(Environment.NewLine));
        }

        // ---- Tabs ----

        /// <summary>Wartet, bis kein Tab mehr lädt (neue Tabs laden im Hintergrund).</summary>
        static async Task Settle(Env e)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (e.Ws.Left.Tabs.Concat(e.Ws.Right.Tabs).Any(t => t.State is LoadState.Loading or LoadState.Slow))
            {
                if (sw.ElapsedMilliseconds > 10000) throw new TimeoutException("Tabs laden noch");
                await Task.Delay(5, TestContext.Current.CancellationToken);
            }
        }

        [Fact]
        public async Task TabDuplicate_SamePathNewTab()
        {
            var e = await Setup();
            await e.Ws.Left.Active.NavigateAsync(P("L", "sub"));
            e.Ws.Left.NewTab(P("R"));
            await Settle(e);
            e.Ws.Left.ActiveIndex = 0;
            e.Left.View.ShowHidden = true;
            e.Left.View.SetSort(SortKey.Size, descending: true);

            Assert.True(await e.R.ExecuteAsync("tab.duplicate", e.Context()));
            await Settle(e);
            Assert.Equal(3, e.Ws.Left.Tabs.Count);
            Assert.Equal(1, e.Ws.Left.ActiveIndex);                        // gleich hinter dem Original, und aktiv
            PanelTab copy = e.Ws.Left.Tabs[1];
            Assert.NotSame(e.Ws.Left.Tabs[0], copy);
            Assert.Equal(P("L", "sub"), copy.Path);
            Assert.True(copy.View.ShowHidden);
            Assert.Equal((SortKey.Size, true), (copy.View.Sort, copy.View.Descending));
            Assert.Equal(P("R"), e.Ws.Left.Tabs[2].Path);
            Assert.Single(e.Ws.Right.Tabs);                                // die andere Seite bleibt
        }

        /// <summary>M9: Duplizieren ist kein Besuch – der Besuchsverlauf (Schnellsprung) zählt den Ordner nicht noch einmal.</summary>
        [Fact]
        public async Task TabDuplicate_CountsNoVisit()
        {
            var e = await Setup();
            VisitWiring.Attach(e.Ws, e.S.Visits, () => DateTime.UtcNow);
            await e.Ws.Left.Active.NavigateAsync(P("L", "sub"));
            int before = e.S.Visits.All.Single(v => v.Path == FsPath.Normalize(P("L", "sub"))).Count;

            Assert.True(await e.R.ExecuteAsync("tab.duplicate", e.Context()));
            await Settle(e);
            Assert.Equal(2, e.Ws.Left.Tabs.Count);
            Assert.Equal(P("L", "sub"), e.Ws.Left.Active.Path);
            Assert.Equal(before, e.S.Visits.All.Single(v => v.Path == FsPath.Normalize(P("L", "sub"))).Count);

            // die Kopie zählt danach wie jeder Tab
            await e.Ws.Left.Active.NavigateAsync(P("L"));
            await e.Ws.Left.Active.NavigateAsync(P("L", "sub"));
            Assert.Equal(before + 1, e.S.Visits.All.Single(v => v.Path == FsPath.Normalize(P("L", "sub"))).Count);
        }

        [Fact]
        public async Task TabCloseOthers_KeepsActive()
        {
            var e = await Setup();
            Assert.False(e.R.CanExecute("tab.closeOthers", e.Context()));   // nur ein Tab
            Assert.Equal("Es ist nur ein Tab offen.", e.R.WhyNot("tab.closeOthers", e.Context()));
            e.Ws.Left.NewTab(P("R"));
            e.Ws.Left.NewTab(P("L", "sub"));
            await Settle(e);
            e.Ws.Left.ActiveIndex = 1;
            PanelTab keep = e.Ws.Left.Active;

            Assert.True(await e.R.ExecuteAsync("tab.closeOthers", e.Context()));
            Assert.Same(keep, Assert.Single(e.Ws.Left.Tabs));
            Assert.Equal(0, e.Ws.Left.ActiveIndex);
            Assert.Equal(P("R"), e.Left.Path);
        }

        /// <summary>Die neuen Tab-Befehle haben keine Taste (nur Befehlspalette und Rechtsklickmenü).</summary>
        [Fact]
        public void TabDuplicateCloseOthers_InPalette_WithoutKeys()
        {
            var r = new CommandRegistry();
            CoreCommands.Register(r);
            foreach (string id in new[] { "tab.duplicate", "tab.closeOthers" })
            {
                Assert.True(r.All.Single(d => d.Id == id).InPalette, id);
                foreach (string t in KeyMapTemplates.Names) Assert.Empty(KeyMap.FromTemplate(t).For(id));
            }
        }
    }
}
