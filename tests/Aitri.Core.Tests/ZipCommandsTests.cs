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
    /// zip-Archive wie Ordner (Konzept 5.1) über die Befehle am echten Dateisystem: öffnen mit Enter bzw. Strg+Bild↓, hinein und hinaus
    /// (Cursor auf dem Archiv), innere zips mit Größengrenze, nur lesend (ändernde Befehle nennen das Packen, Kopieren in ein zip ebenso),
    /// Namenssuche, Ansehen über den Temp-Ordner, flache Ansicht (Eigenschaften im zip: <see cref="ShellCommandsTests"/>). In der Sprach-Sammlung wegen Meldungsvergleichen.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public sealed class ZipCommandsTests
    {
        public ZipCommandsTests() => L.Init("de");

        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        /// <summary>Der Wert, wenn er nicht null ist (sonst scheitert der Test).</summary>
        static T Some<T>(T? value) where T : class
        {
            Assert.NotNull(value);
            return value;
        }

        sealed class Env : IDisposable
        {
            public required TempTree T;
            public required Workspace Ws;
            public required CommandRegistry R;
            public required CommandContext C;
            public required FakeUiHost Ui;
            public required AppServices S;
            public PanelTab Left => Ws.Left.Active;
            public string Zip => T.P("Akten/Archiv.zip");
            public Task<bool> Run(string id) => R.ExecuteAsync(id, C);
            public string? WhyNot(string id) => R.WhyNot(id, C);

            public void Select(string name) => Assert.True(Ws.Active.Active.View.TrySelect(name), name);

            /// <summary>Öffnet Archiv.zip im linken Tab (Enter auf dem Archiv).</summary>
            public Task OpenZip() => OpenZipIn(Left);

            /// <summary>Öffnet Archiv.zip im aktiven Tab <paramref name="tab"/> (Enter auf dem Archiv).</summary>
            public async Task OpenZipIn(PanelTab tab)
            {
                Assert.Same(tab, Ws.Active.Active);
                Select("Archiv.zip");
                Assert.True(await Run("nav.open"));
                Assert.IsType<ZipSource>(tab.List);
                Assert.Equal(LoadState.Idle, tab.State);
            }

            public void Dispose()
            {
                foreach (var tab in Ws.Left.Tabs.Concat(Ws.Right.Tabs)) tab.Dispose();
                S.ZipTemp?.Dispose();
                T.Dispose();
            }
        }

        static byte[] ZipBytes(params (string Name, string? Content)[] entries)
        {
            using MemoryStream ms = ZipFixtures.Make(entries);
            return ms.ToArray();
        }

        /// <summary>
        /// Links Akten mit Archiv.zip (Rechnungen\R-1043.pdf, Rechnungen\2025\R-1100.pdf, Notiz.txt, Innen.zip, Gross.zip), Brief.docx (ein zip)
        /// und Notiz.txt; rechts der leere Ordner Ziel. Grenze für innere zips: 1 KB.
        /// </summary>
        static async Task<Env> Setup()
        {
            var t = new TempTree("aitri-zipcmd-");
            byte[] inner = ZipBytes(("Innen.txt", "innen"));
            var bigZip = new MemoryStream();
            using (var za = new System.IO.Compression.ZipArchive(bigZip, System.IO.Compression.ZipArchiveMode.Create, true))
            {
                var e = za.CreateEntry("Daten.bin", System.IO.Compression.CompressionLevel.NoCompression);
                using Stream w = e.Open();
                w.Write(TempTree.Random(4096, 7));   // ungepackt größer als die Grenze
            }
            t.File("Akten/Archiv.zip", Compose(
                ("Rechnungen/R-1043.pdf", "%PDF-1.4 Rechnung"u8.ToArray()),
                ("Rechnungen/2025/R-1100.pdf", "%PDF-1.4 kurz"u8.ToArray()),
                ("Notiz.txt", "Hallo aus dem zip"u8.ToArray()),
                ("Innen.zip", inner),
                ("Gross.zip", bigZip.ToArray())));
            t.File("Akten/Brief.docx", ZipBytes(("[Content_Types].xml", "<Types/>"), ("word/document.xml", "<w:document/>")));
            t.File("Akten/Notiz.txt", "kein Archiv, nur Text");
            t.Dir("Ziel");
            var p = TestPlatform.Windows();
            var ws = new Workspace(p, t.P("Akten"));
            await ws.Left.Active.NavigateAsync(t.P("Akten"));
            await ws.Right.Active.NavigateAsync(t.P("Ziel"));
            var ui = new FakeUiHost();
            var s = new AppServices
            {
                Visits = new VisitStore(),
                Favorites = new Favorites(),
                Keys = KeyMap.FromTemplate("commander"),
                Queue = new JobQueue(new ScriptedPrompt(), TimeSpan.FromMilliseconds(100)),
                ZipTemp = new ZipTemp(t.Dir("tmp"), nestedLimit: 1024),
                KiAvailable = _ => true,   // KI eingerichtet (es wird nie etwas gesendet)
            };
            var r = new CommandRegistry();
            CoreCommands.Register(r);
            FileCommands.Register(r);
            ViewCommands.Register(r);
            SearchCommands.Register(r);
            KiCommands.Register(r);
            CheckCommands.Register(r);
            return new Env { T = t, Ws = ws, R = r, Ui = ui, S = s, C = new CommandContext { Ws = ws, Platform = p, Ui = ui, Services = s } };
        }

        /// <summary>Ein zip aus Bytes (die Einträge ungepackt, damit das innere zip so groß ist wie es ist).</summary>
        static byte[] Compose(params (string Name, byte[] Data)[] entries)
        {
            var ms = new MemoryStream();
            using (var za = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
            {
                foreach (var (name, data) in entries)
                {
                    var e = za.CreateEntry(name, System.IO.Compression.CompressionLevel.NoCompression);
                    using Stream w = e.Open();
                    w.Write(data);
                }
            }
            return ms.ToArray();
        }

        static string[] Shown(PanelTab tab) => tab.View.Visible.Select(i => i.Entry.Name).ToArray();

        [Fact]
        public async Task OpenZip_EnterOnZip_ListTab_PathShowsInner()
        {
            using Env e = await Setup();
            await e.OpenZip();
            Assert.Equal(e.Zip, e.Left.Path);                 // Pfadleiste: …\Archiv.zip
            Assert.Equal(e.T.P("Akten"), e.Left.FolderPath);
            Assert.Equal(new[] { "Rechnungen", "Gross.zip", "Innen.zip", "Notiz.txt" }, Shown(e.Left));   // Ordner zuerst, nach Name
            Assert.Equal(SortKey.Name, e.Left.View.Sort);
            Assert.Empty(e.Ui.Notes);

            e.Select("Rechnungen");
            Assert.True(await e.Run("nav.open"));
            Assert.Equal(Path.Combine(e.Zip, "Rechnungen"), e.Left.Path);   // …\Archiv.zip\Rechnungen
            Assert.Equal(new[] { "2025", "R-1043.pdf" }, Shown(e.Left));
            Assert.Equal("Rechnungen", e.Left.List?.Title);

            // ein neuer Tab aus dem zip öffnet den Ordner, in dem das Archiv liegt
            Assert.True(await e.Run("tab.new"));
            Assert.Equal(e.T.P("Akten"), e.Ws.Left.Active.Path);
        }

        [Fact]
        public async Task OpenArchive_CtrlPageDown_OnDocx_ListsParts()
        {
            using Env e = await Setup();
            Assert.Equal("nav.openArchive", e.S.Keys.Lookup(KeyChord.Parse("Ctrl+PageDown")));
            Assert.Equal("nav.openArchive", KeyMap.FromTemplate("mac").Lookup(KeyChord.Parse("Meta+Alt+Down")));
            e.Select("Brief.docx");
            Assert.True(await e.Run("nav.openArchive"));
            Assert.IsType<ZipSource>(e.Left.List);
            Assert.Equal(new[] { "word", "[Content_Types].xml" }, Shown(e.Left));
            Assert.Equal(e.T.P("Akten/Brief.docx"), e.Left.Path);
            Assert.Empty(e.Ui.Notes);

            // auf einem Ordner nicht verfügbar, mit Grund
            e.Select("word");
            Assert.Equal("Als Archiv öffnen geht nur mit einer Datei.", e.WhyNot("nav.openArchive"));
        }

        [Fact]
        public async Task OpenArchive_NotZip_Message()
        {
            using Env e = await Setup();
            e.Select("Notiz.txt");
            Assert.True(await e.Run("nav.openArchive"));
            Assert.Equal(("Keine zip-Datei: Notiz.txt", true), Assert.Single(e.Ui.Notes));
            Assert.False(e.Left.IsList);   // der Ordner bleibt
            Assert.Equal(e.T.P("Akten"), e.Left.Path);
        }

        [Fact]
        public async Task NavParent_AtZipRoot_LeavesCursorOnZip()
        {
            using Env e = await Setup();
            await e.OpenZip();
            e.Select("Rechnungen");
            await e.Run("nav.open");
            e.Select("2025");
            await e.Run("nav.open");
            Assert.Equal(Path.Combine(e.Zip, "Rechnungen", "2025"), e.Left.Path);

            Assert.True(await e.Run("nav.parent"));
            Assert.Equal(Path.Combine(e.Zip, "Rechnungen"), e.Left.Path);
            Assert.Equal("2025", e.Left.View.Current?.Entry.Name);   // der Cursor auf dem Ordner, aus dem man kommt
            Assert.True(await e.Run("nav.back"));                    // Zurück wie Hoch
            Assert.Equal(e.Zip, e.Left.Path);
            Assert.Equal("Rechnungen", e.Left.View.Current?.Entry.Name);

            Assert.True(await e.Run("nav.parent"));                  // an der Wurzel: hinaus
            Assert.False(e.Left.IsList);
            Assert.Equal(e.T.P("Akten"), e.Left.Path);
            Assert.Equal("Archiv.zip", e.Left.View.Current?.Entry.Name);
        }

        [Fact]
        public async Task Nested_Under512MB_Opens_Over_Refused()
        {
            using Env e = await Setup();
            await e.OpenZip();
            e.Select("Innen.zip");
            Assert.True(await e.Run("nav.open"));
            ZipSource inner = Assert.IsType<ZipSource>(e.Left.List);
            Assert.NotNull(inner.Outer);
            Assert.Equal(Path.Combine(e.Zip, "Innen.zip"), e.Left.Path);
            Assert.Equal(new[] { "Innen.txt" }, Shown(e.Left));
            Assert.Equal(e.T.P("Akten"), e.Left.FolderPath);
            string copy = inner.ZipFile;
            Assert.True(File.Exists(copy));
            Assert.StartsWith(e.T.P("tmp"), copy);

            // hoch an der Wurzel des inneren: zurück ins äußere, der Cursor auf dem inneren zip; die Kopie wird gelöscht
            Assert.True(await e.Run("nav.parent"));
            Assert.Equal(e.Zip, e.Left.Path);
            Assert.Null(((ZipSource?)e.Left.List)?.Outer);
            Assert.Equal("Innen.zip", e.Left.View.Current?.Entry.Name);
            await WaitUntil(() => !File.Exists(copy));

            e.Select("Gross.zip");
            Assert.True(await e.Run("nav.open"));
            Assert.Equal(("Das innere zip ist größer als 512 MB – erst entpacken.", true), Assert.Single(e.Ui.Notes));
            Assert.Equal(e.Zip, e.Left.Path);
        }

        [Theory]
        [InlineData("file.move")]
        [InlineData("file.delete")]
        [InlineData("file.deletePermanent")]
        [InlineData("file.rename")]
        [InlineData("file.multiRename")]
        [InlineData("file.mkdir")]
        [InlineData("file.newFile")]
        [InlineData("edit.file")]
        [InlineData("clip.cut")]
        [InlineData("clip.paste")]
        public async Task ModifyingCommands_InZip_UnavailableWithReason(string id)
        {
            using Env e = await Setup();
            await e.OpenZip();
            e.Select("Notiz.txt");
            Assert.False(e.R.CanExecute(id, e.C));
            Assert.Equal("zip-Archive lassen sich nicht ändern – neu packen (Alt+F5).", e.WhyNot(id));
            Assert.False(await e.Run(id));
            Assert.Empty(Some(e.S.Queue).Jobs);
        }

        /// <summary>Strg+C im zip: geht nicht (die Einträge haben keine Pfade auf dem Datenträger), der Grund nennt Entpacken mit seiner Taste.</summary>
        [Fact]
        public async Task ClipCopy_InZip_UnavailableWithUnpackReason()
        {
            using Env e = await Setup();
            e.Select("Notiz.txt");
            Assert.True(e.R.CanExecute("clip.copy", e.C));   // im Ordner davor geht es
            await e.OpenZip();
            e.Select("Notiz.txt");
            Assert.False(e.R.CanExecute("clip.copy", e.C));
            Assert.Equal("Aus einem zip wird durch Entpacken kopiert (Alt+F9).", e.WhyNot("clip.copy"));
            Assert.False(await e.Run("clip.copy"));
            Assert.Null(e.Ui.FileClip);
        }

        /// <summary>„Prüfen“ und „Ordner prüfen“ im zip: gehen nicht, mit dem Grund, dass erst entpackt werden muss.</summary>
        [Fact]
        public async Task Check_InZip_UnavailableWithReason()
        {
            using Env e = await Setup();
            await e.OpenZip();
            e.Select("Notiz.txt");
            foreach (string id in new[] { "check.audit", "check.auditFolder" })
            {
                Assert.False(e.R.CanExecute(id, e.C), id);
                Assert.Equal("Einträge eines zip lassen sich erst nach dem Entpacken prüfen.", e.WhyNot(id));
                Assert.False(await e.Run(id));
            }
            Assert.DoesNotContain(e.Ui.Calls, x => x.StartsWith(nameof(IUiHost.OpenCheckAsync), StringComparison.Ordinal));
        }

        /// <summary>
        /// Suchfeld im zip: nur nach Namen (mit „Inhalt“ ein Hinweis), das Ergebnis als neuer Tab mit einer Namenssuche im zip; eine zweite
        /// Suche aus dem Ergebnis ersetzt die erste im selben Tab.
        /// </summary>
        [Fact]
        public async Task SearchBox_InZip_NameOnly_SecondSearchReplacesFirst()
        {
            using Env e = await Setup();
            await e.OpenZip();
            PanelTab zipTab = e.Left;
            Assert.True(e.R.CanExecute("search.box", e.C));   // ohne Suche des Fensters: im zip trotzdem
            Assert.False(SearchCommands.QuickSearch(e.C, "  ", content: false));   // leer: nichts gesucht

            Assert.True(SearchCommands.QuickSearch(e.C, "*.pdf", content: true));
            Assert.Equal(("Im zip wird nur nach Namen gesucht.", false), Assert.Single(e.Ui.Notes));
            PanelTab result = e.Ws.Left.Active;
            Assert.NotSame(zipTab, result);
            await WaitUntil(() => result.State == LoadState.Idle && result.List is ZipSource { NameFilter: not null });
            ZipSource first = Assert.IsType<ZipSource>(result.List);
            Assert.Equal("*.pdf", first.NameFilter);
            Assert.Equal(new[] { "R-1043.pdf", "R-1100.pdf" }, Shown(result).OrderBy(n => n, StringComparer.Ordinal));
            Assert.IsType<ZipSource>(zipTab.List);   // das zip bleibt in seinem Tab
            Assert.Equal(e.Zip, zipTab.Path);
            int tabs = e.Ws.Left.Tabs.Count;

            // zweite Suche aus dem Ergebnis: derselbe Tab, die neue Namenssuche statt der alten
            Assert.True(SearchCommands.QuickSearch(e.C, "Notiz*", content: false));
            Assert.Same(result, e.Ws.Left.Active);
            Assert.Equal(tabs, e.Ws.Left.Tabs.Count);
            await WaitUntil(() => result.State == LoadState.Idle && result.List is ZipSource { NameFilter: "Notiz*" });
            Assert.Equal(new[] { "Notiz.txt" }, Shown(result));
            Assert.Single(e.Ui.Notes);   // ohne „Inhalt“ kein weiterer Hinweis
        }

        /// <summary>
        /// Ein Favoritenreiter, der ein zip zeigt (auch einen Ordner darin), wird mit dem Ordner gespeichert, in dem das zip liegt – offen wie
        /// geschlossen; nie mit dem Pfad im Archiv, den es nach einem Neustart nicht gibt.
        /// </summary>
        [Fact]
        public async Task FavoriteTab_ShowingZip_SavedWithContainingFolder()
        {
            using Env e = await Setup();
            PanelSide side = e.Ws.Left;
            side.ToggleFavorite(0);
            Assert.True(e.Left.IsFavorite);
            await e.OpenZip();
            e.Select("Rechnungen");
            Assert.True(await e.Run("nav.open"));
            Assert.Equal(Path.Combine(e.Zip, "Rechnungen"), e.Left.Path);

            List<TabState> saved = TabState.FromSide(side, out _);
            Assert.Equal(e.T.P("Akten"), Assert.Single(saved, t => t.Favorite).Path);

            // geschlossen: bleibt als Favorit erhalten, ebenfalls mit dem Ordner des zip
            PanelTab zipTab = e.Left;
            await side.NewTab(e.T.P("Ziel")).NavigateAsync(e.T.P("Ziel"));
            side.CloseTab(side.Tabs.IndexOf(zipTab));
            TabState closed = Assert.Single(side.ClosedFavorites);
            Assert.Equal(e.T.P("Akten"), closed.Path);
            Assert.True(closed.Favorite);
            Assert.Equal(SortKey.Name, closed.Sort);
            saved = TabState.FromSide(side, out _);
            Assert.Equal(e.T.P("Akten"), Assert.Single(saved, t => t.Favorite).Path);
        }

        [Fact]
        public async Task CopyIntoZipTab_UnavailableWithReason()
        {
            using Env e = await Setup();
            // rechts das zip (mit Enter geöffnet), links der Ordner: Kopieren und Verschieben hinein gehen nicht
            e.Ws.ActiveSide = Side.Right;
            await e.Ws.Right.Active.NavigateAsync(e.T.P("Akten"));
            await e.OpenZipIn(e.Ws.Right.Active);
            e.Ws.ActiveSide = Side.Left;
            e.Select("Notiz.txt");
            foreach (string id in new[] { "file.copy", "file.move" })
            {
                Assert.False(e.R.CanExecute(id, e.C), id);
                Assert.Equal("zip-Archive lassen sich nicht ändern – neu packen (Alt+F5).", e.WhyNot(id));
            }
            // was nur das aktive Panel betrifft, geht weiter
            Assert.True(e.R.CanExecute("file.delete", e.C));
            Assert.True(e.R.CanExecute("file.rename", e.C));
        }

        /// <summary>
        /// Kopieren und Verschieben aus einem zip: Kopieren ist Entpacken (verfügbar, sobald das andere Panel einen Ordner zeigt), Verschieben
        /// änderte das zip.
        /// </summary>
        [Fact]
        public async Task CopyFromZipTab_IsUnpack_MoveUnavailable()
        {
            using Env e = await Setup();
            await e.OpenZip();
            e.Select("Notiz.txt");
            Assert.True(e.R.CanExecute("file.copy", e.C));
            Assert.Null(e.WhyNot("file.copy"));
            Assert.False(e.R.CanExecute("file.move", e.C));
            Assert.Equal("zip-Archive lassen sich nicht ändern – neu packen (Alt+F5).", e.WhyNot("file.move"));
            Assert.Equal("Dateien im zip lassen sich nur ansehen – zum Öffnen erst entpacken.", e.WhyNot("file.openDefault"));
        }

        [Fact]
        public async Task Search_InZip_NameOnly()
        {
            using Env e = await Setup();
            Assert.Null(e.S.Search);
            await e.OpenZip();
            PanelTab zipTab = e.Left;
            e.Ui.NameResult = "*.pdf";
            Assert.True(e.R.CanExecute("search.open", e.C));   // ohne Suche des Fensters: im zip trotzdem
            Assert.True(await e.Run("search.open"));

            Assert.Equal(0, e.Ui.Count(nameof(IUiHost.AskSearchAsync)));
            Assert.Equal("Im zip suchen", Assert.Single(e.Ui.NameAsks).Title);
            Assert.Equal("Im zip wird nur nach Namen gesucht.", Assert.Single(e.Ui.NameHints));
            Assert.NotNull(e.Ui.NameValidator?.Invoke(" "));    // leer geht nicht
            PanelTab result = e.Ws.Left.Active;
            Assert.NotSame(zipTab, result);                     // neuer Tab, das zip bleibt in seinem
            ZipSource search = Assert.IsType<ZipSource>(result.List);
            Assert.Equal("*.pdf", search.NameFilter);
            Assert.Equal("Suche: *.pdf", search.Title);
            Assert.Equal(new[] { "R-1043.pdf", "R-1100.pdf" }, Shown(result).OrderBy(n => n, StringComparer.Ordinal));
            Assert.IsType<ZipSource>(zipTab.List);
            Assert.Equal(e.Zip, zipTab.Path);
        }

        /// <summary>F3 (und Enter auf einer Datei) im zip: entpackt in den Temp-Ordner, eingebauter Betrachter mit dem Pfad im Archiv; zu = gelöscht.</summary>
        [Fact]
        public async Task View_InZip_ExtractsToTemp_ClosedReleases()
        {
            using Env e = await Setup();
            await e.OpenZip();
            e.Select("Notiz.txt");
            Assert.True(await e.Run("nav.open"));   // Enter auf einer Datei = Ansehen
            var (files, index) = Assert.Single(e.Ui.ViewerOpens);
            string copy = Assert.Single(files);
            Assert.Equal(0, index);
            Assert.Equal("Hallo aus dem zip", File.ReadAllText(copy));
            ViewerOptions options = Some(Assert.Single(e.Ui.ViewerOptionsSeen));
            Assert.Equal(Path.Combine(e.Zip, "Notiz.txt"), options.Shown);
            Assert.Empty(Some(e.S.Queue).Jobs);

            Assert.NotNull(options.Closed);
            options.Closed();   // Betrachter geschlossen
            await WaitUntil(() => !File.Exists(copy));

            // F3 ebenso
            Assert.True(await e.Run("view.file"));
            Assert.Equal(2, e.Ui.ViewerOpens.Count);
        }

        [Fact]
        public async Task View_EncryptedEntry_Message()
        {
            using Env e = await Setup();
            using MemoryStream raw = ZipFixtures.Raw(ZipFixtures.Named("geheim.txt", ZipFixtures.Cp437, flags: 1));
            e.T.File("Akten/Geheim.zip", raw.ToArray());
            await e.Left.RefreshAsync();
            e.Select("Geheim.zip");
            await e.Run("nav.open");
            e.Select("geheim.txt");
            Assert.True(e.Left.View.Current?.Encrypted);
            Assert.True(await e.Run("view.file"));
            Assert.Equal(("geheim.txt: verschlüsselt – mit einem anderen Programm entpacken", true), Assert.Single(e.Ui.Notes));
            Assert.Empty(e.Ui.ViewerOpens);
        }

        [Fact]
        public async Task Flat_InZip_Toggles_CursorOnContainingFolder()
        {
            using Env e = await Setup();
            await e.OpenZip();
            Assert.True(await e.Run("view.flat"));
            ZipSource flat = Assert.IsType<ZipSource>(e.Left.List);
            Assert.True(flat.IsFlat);
            Assert.Contains("R-1100.pdf", Shown(e.Left));
            Assert.Equal(SortKey.Folder, e.Left.View.Sort);
            Assert.True(e.R.CanExecute("nav.gotoFolder", e.C));
            Assert.True(e.Left.View.TrySelectPath(Path.Combine(e.Zip, "Rechnungen", "2025", "R-1100.pdf")));

            Assert.True(await e.Run("view.flat"));   // zurück: der Cursor auf dem Ordner, der die Datei enthält
            Assert.False(((ZipSource?)e.Left.List)?.IsFlat);
            Assert.Equal("Rechnungen", e.Left.View.Current?.Entry.Name);
            Assert.False(e.R.CanExecute("nav.gotoFolder", e.C));     // in der Ordneransicht steht alles schon in seinem Ordner

            // „Gehe zu Ordner des Eintrags“ aus der flachen Ansicht: sein Ordner im Archiv
            await e.Run("view.flat");
            Assert.True(e.Left.View.TrySelectPath(Path.Combine(e.Zip, "Rechnungen", "2025", "R-1100.pdf")));
            Assert.True(await e.Run("nav.gotoFolder"));
            Assert.Equal(Path.Combine(e.Zip, "Rechnungen", "2025"), e.Left.Path);
            Assert.Equal("R-1100.pdf", e.Left.View.Current?.Entry.Name);
        }

        /// <summary>
        /// Die KI-Werkzeuge gehen im zip nicht (seine Pfade sind virtuell – mit „..“ im Namen führten sie sonst zu Dateien neben dem Archiv) und
        /// sagen warum; im Ordner davor gehen sie.
        /// </summary>
        [Fact]
        public async Task Ki_InZip_UnavailableWithReason()
        {
            using Env e = await Setup();
            e.Select("Notiz.txt");
            Assert.True(e.R.CanExecute("ki.summarize", e.C));
            await e.OpenZip();
            e.Select("Notiz.txt");
            foreach (string id in new[] { "ki.summarize", "ki.organize", "ki.explainError" })
            {
                Assert.False(e.R.CanExecute(id, e.C), id);
                Assert.Equal("Im zip arbeitet die KI nicht – erst entpacken.", e.WhyNot(id));
            }
            Assert.False(await e.Run("ki.summarize"));
            Assert.Empty(e.Ui.KiTools);
        }

        static async Task WaitUntil(Func<bool> condition)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!condition())
            {
                Assert.True(sw.Elapsed < Timeout, "Bedingung trat nicht ein");
                await Task.Delay(20, Ct);
            }
        }
    }
}
