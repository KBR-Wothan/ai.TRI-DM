using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Vergleichsansicht ohne Oberfläche (Task 12): Export als Text/CSV (Pfade relativ, Formeln neutralisiert, UTF-8 mit BOM nur beim Speichern,
    /// F41), Prüfung des Speicherorts (nur Text, F16), was die Ansicht zeigt (<see cref="CompareList"/>: Filter „nur Unterschiede“, je Zustand,
    /// aufklappbare Ordner, Zähler, ehrliche Kopfzeile) und der Befehl <c>compare.folders</c> (Tasten, nur mit zwei Ordner-Tabs).
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class CompareExportTests : IDisposable
    {
        static readonly DateTime T0 = new(2026, 3, 2, 10, 0, 0, DateTimeKind.Utc);
        readonly TempTree _t = new("aitri-compareexp-");

        public CompareExportTests() => L.Init("de");

        public void Dispose()
        {
            _t.Dispose();
            L.Init("de");
        }

        static string P(params string[] parts) => string.Join(FsPath.Separator, parts);

        static FileEntry F(string name, long size, DateTime? mod = null)
            => new() { Name = name, Kind = EntryKind.File, Size = size, ModifiedUtc = mod ?? T0 };

        static FileEntry D(string name) => new() { Name = name, Kind = EntryKind.Directory, ModifiedUtc = T0 };

        static CompareRow Row(CompareState s, string? l, string? r, bool folder = false, string? note = null, params CompareRow[] children)
            => new(s, l, r, l == null ? null : folder ? D(FsPath.Name(l)) : F(FsPath.Name(l), 10),
                r == null ? null : folder ? D(FsPath.Name(r)) : F(FsPath.Name(r), 12, T0.AddHours(-3)), folder, note, children);

        static string Local(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        // ---- Export ----

        [Fact]
        public void Export_Csv_RelativePaths_FormulaNeutralized_Bom()
        {
            var rows = new List<CompareRow>
            {
                Row(CompareState.LeftNewer, "=SUMME(1).pdf", "=SUMME(1).pdf"),
                Row(CompareState.LeftOnly, P("Steuer"), null, folder: true, children: Row(CompareState.LeftOnly, P("Steuer", "2023.docx"), null)),
                Row(CompareState.RightOnly, null, P("Fotos", "IMG_0042.jpg"), note: "Duplikat von a;b"),
            };
            string csv = CompareExport.ToCsv(rows);
            Assert.False(csv.StartsWith('\uFEFF'));   // F41: der Inhalt ohne BOM
            string[] lines = csv.Split("\r\n");
            Assert.Equal("Links;Zustand;Rechts;Größe links;Geändert links;Größe rechts;Geändert rechts;Hinweis", lines[0]);
            Assert.Equal("'=SUMME(1).pdf;links neuer (◀);'=SUMME(1).pdf;10;" + Local(T0) + ";12;" + Local(T0.AddHours(-3)) + ";", lines[1]);
            Assert.Equal("Steuer;nur links (←);;;" + Local(T0) + ";;;", lines[2]);
            Assert.Equal(P("Steuer", "2023.docx") + ";nur links (←);;10;" + Local(T0) + ";;;", lines[3]);
            Assert.Equal(";nur rechts (→);" + P("Fotos", "IMG_0042.jpg") + ";;;12;" + Local(T0.AddHours(-3)) + ";\"Duplikat von a;b\"", lines[4]);
            Assert.Equal("", lines[5]);
            Assert.DoesNotContain(_t.P(""), csv, StringComparison.OrdinalIgnoreCase);

            // gespeichert: UTF-8 mit BOM (EF BB BF), dann genau der Inhalt
            var ms = new MemoryStream();
            CompareExport.WriteCsv(ms, rows);
            byte[] bytes = ms.ToArray();
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
            Assert.Equal(csv, Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));
        }

        [Fact]
        public void Export_Text_Columns()
        {
            var rows = new List<CompareRow>
            {
                Row(CompareState.Moved, P("Verträge", "Telekom", "Vertrag.pdf"), P("2024", "Telekom Vertrag.pdf")),
                Row(CompareState.Unreadable, P("Gesperrt"), null, folder: true, note: "Links nicht lesbar: Zugriff\tverweigert"),
            };
            string[] lines = CompareExport.ToText(rows).Split(Environment.NewLine);
            Assert.Equal("Links\tZustand\tRechts\tGröße links\tGeändert links\tGröße rechts\tGeändert rechts\tHinweis", lines[0]);
            Assert.Equal(P("Verträge", "Telekom", "Vertrag.pdf") + "\tverschoben/umbenannt (⇄)\t" + P("2024", "Telekom Vertrag.pdf") + "\t10\t" + Local(T0)
                + "\t12\t" + Local(T0.AddHours(-3)) + "\t", lines[1]);
            // ein Tabulator im Hinweis zerreißt die Spalten nicht
            Assert.Equal("Gesperrt\tnicht lesbar (⚠)\t\t\t" + Local(T0) + "\t\t\tLinks nicht lesbar: Zugriff verweigert", lines[2]);
            Assert.Equal(3, lines.Count(l => l.Length > 0));
            L.Init("en");
            Assert.StartsWith("Left\tState\tRight\t", CompareExport.ToText(rows));
            Assert.StartsWith("Links;Zustand;Rechts;", CompareExport.ToCsv(rows));   // der CSV-Kopf ist technisch, fest
        }

        [Fact]
        public void Export_Symbols_AllStates()
        {
            Assert.Equal("= ◀ ▶ ≠ ← → ⇄ ⇉ ◇ ⚠", string.Join(" ", Enum.GetValues<CompareState>().Select(CompareExport.Symbol)));
            Assert.All(Enum.GetValues<CompareState>(), s => Assert.False(string.IsNullOrWhiteSpace(CompareExport.StateText(s))));
        }

        [Fact]
        public void Export_ProposedName_AndTargetSyntaxOnly()
        {
            Assert.Equal("Vergleich-20260302-0907.csv", CompareExport.ProposedFileName(new DateTime(2026, 3, 2, 9, 7, 59)));
            Assert.Null(CompareExport.TargetWhyNot(_t.P("gibt-es-nicht/Vergleich.csv")));   // nur Text: der Ordner muss (noch) nicht da sein
            Assert.NotNull(CompareExport.TargetWhyNot(""));
            Assert.NotNull(CompareExport.TargetWhyNot("Vergleich.csv"));
            Assert.NotNull(CompareExport.TargetWhyNot(_t.P("a") + FsPath.Separator));
            Assert.NotNull(CompareExport.TargetWhyNot(_t.P("Ver|gleich.csv")));
        }

        // ---- Ansicht ohne Oberfläche ----

        static CompareList List(params CompareRow[] rows)
        {
            var l = new CompareList(@"C:\Links", @"D:\Rechts", new CompareOptions(true, true, false, false, []));
            l.Add(rows);
            return l;
        }

        [Fact]
        public void List_OnlyDifferencesDefault_ToggleShowsEqual_FilterPerState()
        {
            CompareList l = List(Row(CompareState.Equal, "a.txt", "a.txt"), Row(CompareState.LeftNewer, "b.txt", "b.txt"),
                Row(CompareState.RightOnly, null, "c.txt"));
            Assert.True(l.OnlyDifferences);
            Assert.Equal(new[] { "b.txt", "c.txt" }, l.Lines.Select(x => x.Row.Left ?? x.Row.Right));
            l.OnlyDifferences = false;
            Assert.Equal(3, l.Lines.Count);
            l.SetShown(CompareState.RightOnly, false);
            Assert.Equal(new[] { "a.txt", "b.txt" }, l.Lines.Select(x => x.Row.Left ?? x.Row.Right));
            Assert.False(l.IsShown(CompareState.RightOnly));
            Assert.Equal(new[] { "a.txt", "b.txt" }, l.Filtered().Select(r => r.Left));
            Assert.Equal(1, l.CountOf(CompareState.Equal));
            Assert.Equal(2, l.Differences);
        }

        [Fact]
        public void List_FolderRowExpands_ChildrenFilteredAndCounted()
        {
            CompareRow folder = Row(CompareState.LeftOnly, "Steuer", null, folder: true, children:
                [Row(CompareState.LeftOnly, P("Steuer", "2023.docx"), null), Row(CompareState.LeftOnly, P("Steuer", "2024.docx"), null)]);
            CompareRow moved = Row(CompareState.FolderMoved, "Alt", "Neu", folder: true, children:
                [Row(CompareState.Equal, P("Alt", "x.pdf"), P("Neu", "x.pdf")), Row(CompareState.LeftNewer, P("Alt", "y.pdf"), P("Neu", "y.pdf"))]);
            CompareList l = List(folder, moved);
            CompareLine first = l.Lines[0];
            Assert.True(first.HasChildren);
            Assert.False(first.Expanded);
            Assert.Equal(2, l.Lines.Count);
            Assert.True(l.SetExpanded(folder, true));
            Assert.Equal(new[] { 0, 1, 1, 0 }, l.Lines.Select(x => x.Depth));
            Assert.True(l.SetExpanded(moved, true));
            // „gleich“ unter dem umbenannten Ordner bleibt ausgeblendet
            Assert.Equal(new[] { "Steuer", P("Steuer", "2023.docx"), P("Steuer", "2024.docx"), "Alt", P("Alt", "y.pdf") },
                l.Lines.Select(x => x.Row.Left));
            // die zusammenfassende Ordnerzeile zählt nicht doppelt, die Ordnerzeile „umbenannt“ schon
            Assert.Equal(2, l.CountOf(CompareState.LeftOnly));
            Assert.Equal(1, l.CountOf(CompareState.FolderMoved));
            Assert.Equal(1, l.CountOf(CompareState.Equal));
            // Export: auch zugeklappte Kindzeilen, aber nur sichtbare
            Assert.True(l.SetExpanded(folder, false));
            IReadOnlyList<CompareRow> filtered = l.Filtered();
            Assert.Equal(new[] { "Steuer", P("Steuer", "2023.docx"), P("Steuer", "2024.docx"), "Alt", P("Alt", "y.pdf") },
                CompareExport.Flatten(filtered).Select(r => r.Left));
            // ohne sichtbare Kindzeilen ist die Zeile nicht aufklappbar
            l.SetShown(CompareState.LeftOnly, false);
            Assert.DoesNotContain(l.Lines, x => ReferenceEquals(x.Row, folder));
        }

        [Fact]
        public void List_Header_HonestAboutIncomplete()
        {
            CultureInfo de = CultureInfo.GetCultureInfo("de-DE");
            CompareList l = List(Row(CompareState.Equal, "a.txt", "a.txt"));
            l.Entries = 1234;
            Assert.Equal(@"Vergleich C:\Links ↔ D:\Rechts (Unterordner, Verschobene erkennen)", l.Title);
            Assert.StartsWith("vergleicht … (1.234 Einträge gelesen)", l.Status(de));
            l.SetDetecting();
            Assert.StartsWith("sucht Verschobene …", l.Status(de));
            l.Finish(CompareRunState.Done, [Row(CompareState.Equal, "a.txt", "a.txt")]);
            Assert.Equal("1 gleich · 0 Unterschiede · keine Unterschiede", l.Status(de));
            Assert.False(l.Incomplete);

            // nicht lesbar: nie „keine Unterschiede“, sondern unvollständig
            CompareList u = List(Row(CompareState.Equal, "a.txt", "a.txt"));
            u.Finish(CompareRunState.Done, [Row(CompareState.Equal, "a.txt", "a.txt"),
                Row(CompareState.Unreadable, null, "", folder: true, note: "Rechts nicht erreichbar (keine Antwort seit 10 s) – Vergleich unvollständig")]);
            Assert.True(u.Incomplete);
            string s = u.Status(de);
            Assert.Contains("1 nicht lesbar", s);
            Assert.Contains("unvollständig", s);
            Assert.DoesNotContain("keine Unterschiede", s);

            // abgebrochen: die gelieferten Zeilen bleiben, unvollständig
            CompareList c = List(Row(CompareState.LeftOnly, "b.txt", null));
            c.Finish(CompareRunState.Cancelled);
            Assert.Single(c.Rows);
            Assert.Contains("abgebrochen – Vergleich unvollständig", c.Status(de));
            Assert.True(c.Incomplete);

            CompareList f = List();
            f.Finish(CompareRunState.Failed, failure: "kaputt");
            Assert.Contains("gescheitert: kaputt – Vergleich unvollständig", f.Status(de));
            Assert.DoesNotContain("keine Unterschiede", f.Status(de));
        }

        [Fact]
        public void List_Finish_SortsAndReplacesStreamed()
        {
            CompareRow b = Row(CompareState.LeftOnly, "b.txt", null), a = Row(CompareState.RightOnly, null, "A.txt");
            CompareList l = List(b);
            l.Finish(CompareRunState.Done, [b, a]);
            Assert.Equal(new[] { "A.txt", "b.txt" }, l.Rows.Select(r => r.Left ?? r.Right));
            Assert.Equal(1, l.CountOf(CompareState.LeftOnly));   // nicht doppelt gezählt
        }

        // ---- Befehl ----

        static CommandRegistry Registry()
        {
            var r = new CommandRegistry();
            CoreCommands.Register(r);
            ViewCommands.Register(r);
            CompareCommands.Register(r);
            return r;
        }

        async Task<(CommandContext C, FakeUiHost Ui, Workspace Ws)> Setup()
        {
            _t.File("Links/a.txt", "a");
            _t.File("Rechts/a.txt", "b");
            IPlatform p = TestPlatform.Windows();
            var ws = new Workspace(p, _t.P("Links"));
            await ws.Left.Active.NavigateAsync(_t.P("Links"));
            await ws.Right.Active.NavigateAsync(_t.P("Rechts"));
            var settings = new AppSettings();
            var s = new AppServices
            {
                Visits = new VisitStore(),
                Favorites = new Favorites(),
                Keys = KeyMap.FromTemplate("commander"),
                Settings = settings,
            };
            var ui = new FakeUiHost();
            return (new CommandContext { Ws = ws, Platform = p, Ui = ui, Services = s }, ui, ws);
        }

        [Fact]
        public void CompareCommand_Keys_BothTemplates_NoConflict()
        {
            CommandDef d = Assert.Single(Registry().All, x => x.Id == "compare.folders");
            Assert.Equal("Ordner vergleichen", d.Name);
            Assert.Equal("vergleich unterschiede abgleich synchron differenz", d.Keywords);
            Assert.True(d.InPalette);
            Assert.False(d.ModifiesFiles);
            Assert.Equal(new[] { KeyChord.Parse("Shift+F2") }, KeyMap.FromTemplate(KeyMapTemplates.Commander).For("compare.folders"));
            Assert.Equal(new[] { KeyChord.Parse("Meta+Shift+K") }, KeyMap.FromTemplate(KeyMapTemplates.Mac).For("compare.folders"));
            Assert.Empty(KeyMap.FromTemplate(KeyMapTemplates.Commander).Conflicts());
            Assert.Empty(KeyMap.FromTemplate(KeyMapTemplates.Mac).Conflicts());
        }

        [Fact]
        public async Task CompareCommand_AsksOptions_ThenShowsView()
        {
            var (c, ui, ws) = await Setup();
            CommandRegistry r = Registry();
            var o = new CompareOptions(true, false, true, false, ["*.tmp"]);
            ui.CompareAnswer = _ => o;
            Assert.True(await r.ExecuteAsync("compare.folders", c));
            Assert.Same(c.Services.Settings.Compare, Assert.Single(ui.CompareProposals));
            var shown = Assert.Single(ui.ComparesShown);
            Assert.Equal(_t.P("Links"), shown.Left, ignoreCase: true);
            Assert.Equal(_t.P("Rechts"), shown.Right, ignoreCase: true);
            Assert.Same(o, shown.Options);

            // abgebrochen: keine Ansicht
            ui.CompareAnswer = _ => null;
            await r.ExecuteAsync("compare.folders", c);
            Assert.Single(ui.ComparesShown);
            foreach (PanelTab t in ws.Left.Tabs.Concat(ws.Right.Tabs)) t.Dispose();
        }

        [Fact]
        public async Task Compare_ListTabActive_UnavailableWithReason()
        {
            var (c, ui, ws) = await Setup();
            CommandRegistry r = Registry();
            Assert.Null(CompareCommands.WhyNot(c));
            // die flache Ansicht ist ein Listen-Tab
            await ws.Right.Active.ShowListAsync(new FlatSource(c.Platform.Fs, _t.P("Rechts"), new WalkRules(true, Array.Empty<string>())));
            Assert.Equal("Vergleichen geht nur mit zwei Ordnern.", CompareCommands.WhyNot(c));
            Assert.False(await r.ExecuteAsync("compare.folders", c));
            Assert.Empty(ui.CompareProposals);
            foreach (PanelTab t in ws.Left.Tabs.Concat(ws.Right.Tabs)) t.Dispose();
        }

        // ---- Kleinigkeiten aus der Prüfung (M1–M3) ----

        /// <summary>
        /// Final-Review Minor 1: die Zustandsspalte beginnt nie mit = + - @ (Tabellenprogramme läsen „= gleich“ als Formel: #NAME?); das
        /// Symbol steht dahinter. Namen bleiben neutralisiert.
        /// </summary>
        [Fact]
        public void Export_Csv_StateColumn_NoFormula_EqualRow()
        {
            var rows = new List<CompareRow> { Row(CompareState.Equal, "a.txt", "a.txt"), Row(CompareState.Equal, "=b.txt", "=b.txt") };
            string[] lines = CompareExport.ToCsv(rows).Split("\r\n");
            Assert.StartsWith("a.txt;gleich (=);a.txt;", lines[1]);
            Assert.StartsWith("'=b.txt;gleich (=);'=b.txt;", lines[2]);
            foreach (CompareState st in Enum.GetValues<CompareState>())
            {
                string field = CompareExport.ToCsv([Row(st, "a.txt", "a.txt")]).Split("\r\n")[1].Split(';')[1];
                Assert.DoesNotContain(field[0], "=+-@'");
            }
        }

        /// <summary>Final-Review Minor 1: Strg+C (zum Einfügen in eine Tabelle) neutralisiert Formeln wie die CSV – Namen und Zustand.</summary>
        [Fact]
        public void Export_Text_FormulaNeutralized()
        {
            var rows = new List<CompareRow>
            {
                Row(CompareState.Equal, "-Entwurf.pdf", "+Plan.pdf"),
                Row(CompareState.LeftOnly, "=SUMME(1).pdf", null),
                Row(CompareState.RightOnly, null, "@Notiz.txt", note: "=Hinweis"),
            };
            string[] lines = CompareExport.ToText(rows).Split(Environment.NewLine);
            Assert.StartsWith("'-Entwurf.pdf\tgleich (=)\t'+Plan.pdf\t", lines[1]);
            Assert.StartsWith("'=SUMME(1).pdf\tnur links (←)\t\t", lines[2]);
            Assert.StartsWith("\tnur rechts (→)\t'@Notiz.txt\t", lines[3]);
            Assert.EndsWith("\t'=Hinweis", lines[3]);
        }

        /// <summary>Review M2: die Teildatei steht vollständig auf dem Datenträger, bevor sie die alte Datei ersetzt (dauerhaftes Umbenennen).</summary>
        [Fact]
        public void Export_SaveCsv_DurableReplace()
        {
            string path = _t.File("ablage/Vergleich.csv", "alte Fassung");
            var rows = new List<CompareRow> { Row(CompareState.LeftOnly, "a.txt", null) };
            var fs = new FaultyFileSystem(TestPlatform.Windows().Fs);
            CompareExport.SaveCsv(fs, path, rows, replace: true);
            var rename = Assert.Single(fs.Renames);
            Assert.Equal(path, rename.To);
            Assert.True(rename.Replace);
            Assert.True(rename.Durable);
            Assert.StartsWith(CompareExport.CsvHeader, File.ReadAllText(path).TrimStart('\uFEFF'));
        }

        [Fact]
        public void Export_SaveCsv_FailedWrite_OldFileKept_NoPartLeft()
        {
            string dir = _t.Dir("ablage");
            string path = _t.File("ablage/Vergleich.csv", "alte Fassung");
            var rows = new List<CompareRow> { Row(CompareState.LeftOnly, "a.txt", null) };
            var faulty = new FaultyFileSystem(TestPlatform.Windows().Fs).FailAt(nameof(IFileSystem.Rename), 1, FsError.Other);
            Assert.Throws<FsException>(() => CompareExport.SaveCsv(faulty, path, rows, replace: true));
            Assert.Equal("alte Fassung", File.ReadAllText(path));
            Assert.Equal(new[] { path }, Directory.GetFiles(dir));   // keine Teildatei liegt herum

            // gelingt es: ersetzt (mit BOM), ohne Teildatei
            CompareExport.SaveCsv(TestPlatform.Windows().Fs, path, rows, replace: true);
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, File.ReadAllBytes(path).Take(3).ToArray());
            Assert.StartsWith(CompareExport.CsvHeader, File.ReadAllText(path).TrimStart('\uFEFF'));
            Assert.Equal(new[] { path }, Directory.GetFiles(dir));

            // ohne Erlaubnis zum Ersetzen: nie überschrieben
            File.WriteAllText(path, "inzwischen entstanden");
            Assert.Throws<FsException>(() => CompareExport.SaveCsv(TestPlatform.Windows().Fs, path, rows, replace: false));
            Assert.Equal("inzwischen entstanden", File.ReadAllText(path));
            Assert.Equal(new[] { path }, Directory.GetFiles(dir));
        }

        [Fact]
        public void List_Finish_Presorted_100k_SortsInBackgroundHelper()
        {
            var rows = Enumerable.Range(0, 100_000).Reverse()
                .Select(i => Row(CompareState.LeftOnly, "d" + i.ToString("D6", CultureInfo.InvariantCulture) + ".txt", null)).ToList();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            IReadOnlyList<CompareRow> sorted = CompareList.Sort(rows);
            var list = new CompareList(@"C:\L", @"C:\R", new CompareOptions(true, true, false, false, []));
            list.Finish(CompareRunState.Done, sorted, sorted: true);
            Assert.Equal(100_000, list.Lines.Count);
            list.SetShown(CompareState.LeftOnly, false);
            Assert.Empty(list.Lines);
            watch.Stop();
            Assert.Equal("d000000.txt", list.Rows[0].Left);
            Assert.Equal("d099999.txt", list.Rows[^1].Left);
            Assert.True(watch.ElapsedMilliseconds < 2000, watch.ElapsedMilliseconds + " ms");
        }
    }
}
