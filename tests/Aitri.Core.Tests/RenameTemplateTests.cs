using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Mehrfach-Umbenennen, Vorschau: Bausteine, Suchen/Ersetzen, Groß-/Kleinschreibung, Konflikte, von Hand gesetzte Namen – und das
    /// Speichern der Vorlagen. Die Vorschau liest nichts vom Datenträger (die Pfade gibt es nicht); geprüft werden die Namen mit den Regeln
    /// von Windows. In der Sprach-Sammlung, weil Meldungen verglichen werden.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class RenameTemplateTests
    {
        public RenameTemplateTests() => L.Init("de");   // Sprache selbst setzen: die Reihenfolge der Klassen in der Sammlung ist nicht fest

        static readonly IFileSystem Fs = TestPlatform.Windows().Fs;
        const string Dir = @"C:\Daten";

        static RenameItem F(string name, DateTime? modifiedUtc = null)
            => new(FsPath.Combine(Dir, name), new FileEntry { Name = name, Kind = EntryKind.File, ModifiedUtc = modifiedUtc ?? new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc) });

        static RenameItem D(string name) => new(FsPath.Combine(Dir, name), new FileEntry { Name = name, Kind = EntryKind.Directory });

        /// <summary>Im Ordner liegen die gewählten Einträge und <paramref name="others"/> (Vergleich wie unter Windows).</summary>
        static Func<string, bool> InFolder(IEnumerable<RenameItem> items, params string[] others)
        {
            var names = new HashSet<string>(items.Select(i => FsPath.Name(i.Path)).Concat(others), StringComparer.OrdinalIgnoreCase);
            return p => string.Equals(FsPath.Parent(p), Dir, StringComparison.OrdinalIgnoreCase) && names.Contains(FsPath.Name(p));
        }

        static IReadOnlyList<RenameRow> Build(RenameOptions o, IReadOnlyList<RenameItem> items, IReadOnlyDictionary<string, string>? overrides = null,
            params string[] others)
            => RenamePreview.Build(items, o, Fs, InFolder(items, others), overrides);

        static string New(RenameOptions o, RenameItem item) => Assert.Single(Build(o, [item])).NewName;

        static Dictionary<string, string> Manual(params (string Old, string New)[] m)
            => m.ToDictionary(x => FsPath.Combine(Dir, x.Old), x => x.New, StringComparer.OrdinalIgnoreCase);

        // ---------- Bausteine ----------

        [Fact]
        public void Template_N_E_C_D_T_Substrings()
        {
            RenameItem r = F("Rechnung.pdf");
            Assert.Equal("echn.pdf", New(new RenameOptions { NameTemplate = "[N2-5]" }, r));
            Assert.Equal("chnung.pdf", New(new RenameOptions { NameTemplate = "[N3-]" }, r));
            Assert.Equal("Rech.pdf", New(new RenameOptions { NameTemplate = "[N-4]" }, r));
            Assert.Equal("ng.pdf", New(new RenameOptions { NameTemplate = "[N7-20]" }, r));                       // Ende hinter dem Namen: bis zum Ende
            Assert.Equal("Rechnung_pdf.txt", New(new RenameOptions { NameTemplate = "[N]_[E]", ExtTemplate = "txt" }, r));
            Assert.Equal("Rechnung.pdf.bak", New(new RenameOptions { ExtTemplate = "[E].bak" }, r));
            Assert.Equal("Rechnung", New(new RenameOptions { ExtTemplate = "" }, r));                                 // leere Endung: kein Punkt

            // Zähler in der Reihenfolge der Auswahl: Start 7, Schritt 2, 3 Stellen
            var counter = new RenameOptions { NameTemplate = "Beleg [C]", CounterStart = 7, CounterStep = 2, CounterDigits = 3 };
            IReadOnlyList<RenameRow> rows = Build(counter, [F("x.pdf"), F("a.pdf"), F("m.jpg")]);
            Assert.Equal(new[] { "Beleg 007.pdf", "Beleg 009.pdf", "Beleg 011.jpg" }, rows.Select(x => x.NewName));
            Assert.All(rows, x => Assert.Equal(RenameState.Ok, x.State));
            Assert.Equal("1234", New(new RenameOptions { NameTemplate = "[C]", CounterStart = 1234, CounterDigits = 2, ExtTemplate = "" }, F("x")));

            // Datum und Zeit der Änderung, lokal, im eingestellten Format
            var utc = new DateTime(2025, 3, 12, 8, 4, 5, DateTimeKind.Utc);
            DateTime local = utc.ToLocalTime();
            string Fmt(string f) => local.ToString(f, CultureInfo.CurrentCulture);
            Assert.Equal(Fmt("yyyy-MM-dd") + " " + Fmt("HH-mm-ss") + " Scan.pdf",
                New(new RenameOptions { NameTemplate = "[D] [T] [N]" }, F("Scan.pdf", utc)));
            Assert.Equal(Fmt("dd.MM.yy") + "_" + Fmt("HH'h'mm") + ".pdf",
                New(new RenameOptions { NameTemplate = "[D]_[T]", DateFormat = "dd.MM.yy", TimeFormat = "HH'h'mm" }, F("Scan.pdf", utc)));

            // Ordner haben keine Endung; „.gitignore“ hat keine Endung
            Assert.Equal("Projekt.alt_neu", New(new RenameOptions { NameTemplate = "[N]_neu" }, D("Projekt.alt")));
            RenameRow folder = Assert.Single(Build(new RenameOptions(), [D("Projekt.alt")]));
            Assert.Equal(("Projekt.alt", RenameState.Unchanged), (folder.NewName, folder.State));
            Assert.Equal(".gitignore_x", New(new RenameOptions { NameTemplate = "[N]_x" }, F(".gitignore")));
            Assert.Equal("archiv.tar_1.gz", New(new RenameOptions { NameTemplate = "[N]_[C]" }, F("archiv.tar.gz")));
        }

        [Fact]
        public void Brackets_Escaped()
        {
            RenameItem r = F("Rechnung.pdf");
            Assert.Equal("[Rechnung].pdf", New(new RenameOptions { NameTemplate = "[[[N]]]" }, r));
            Assert.Equal("[N] [C] x]y.pdf", New(new RenameOptions { NameTemplate = "[[N]] [[C]] x]y" }, r));
            Assert.Equal("Rechnung.[pdf]", New(new RenameOptions { ExtTemplate = "[[[E]]]" }, r));

            // unbekannter Baustein oder fehlende Klammer: alle Zeilen ungültig, mit Meldung
            foreach (var (template, message) in new[]
            {
                ("[X]", L.F("Unbekannter Baustein: {0}", "[X]")),
                ("[N0-3]", L.F("Unbekannter Baustein: {0}", "[N0-3]")),
                ("[N-]", L.F("Unbekannter Baustein: {0}", "[N-]")),
                ("[n]", L.F("Unbekannter Baustein: {0}", "[n]")),
                ("a [N", L.F("Baustein ohne „]“: {0}", "[N")),
            })
            {
                IReadOnlyList<RenameRow> rows = Build(new RenameOptions { NameTemplate = template }, [r, F("b.txt")]);
                Assert.All(rows, x => Assert.Equal((RenameState.Invalid, message), (x.State, x.Message)));
                Assert.Equal(new[] { "Rechnung.pdf", "b.txt" }, rows.Select(x => x.NewName));
            }
        }

        // ---------- Suchen/Ersetzen ----------

        [Fact]
        public void SearchReplace_Plain_And_Regex_Groups()
        {
            RenameItem scan = F("Scan_2025_03.pdf");
            // Teilstring, alle Vorkommen, ohne Beachtung der Groß-/Kleinschreibung
            Assert.Equal("Scan 2025 03.pdf", New(new RenameOptions { Search = "_", Replace = " " }, scan));
            Assert.Equal("Beleg_2025_03.pdf", New(new RenameOptions { Search = "SCAN", Replace = "Beleg" }, scan));
            Assert.Equal("Scan_2025_03.pdf", New(new RenameOptions { Search = "SCAN", Replace = "Beleg", MatchCase = true }, scan));
            Assert.Equal("Scan_2025_03.pdf", New(new RenameOptions { Search = "", Replace = "x" }, scan));
            // über den ganzen Namen samt Endung: „.jpeg“ → „.jpg“; Ordner: der ganze Name
            Assert.Equal("x-Liste.x", New(new RenameOptions { Search = "pdf", Replace = "x" }, F("pdf-Liste.pdf")));
            Assert.Equal("Urlaub.jpg", New(new RenameOptions { Search = ".jpeg", Replace = ".jpg" }, F("Urlaub.JPEG")));
            Assert.Equal("Urlaub-2025", New(new RenameOptions { Search = ".", Replace = "-" }, D("Urlaub.2025")));

            // regulärer Ausdruck mit Gruppen, auch über die Endung
            Assert.Equal("Scan 03-2025.pdf", New(new RenameOptions { Search = @"_(\d{4})_(\d{2})\.", Replace = " $2-$1.", UseRegex = true }, scan));
            Assert.Equal("Beleg_2025_03.pdf", New(new RenameOptions { Search = "^scan", Replace = "Beleg", UseRegex = true }, scan));
            Assert.Equal("Scan_2025_03.pdf", New(new RenameOptions { Search = "^scan", Replace = "Beleg", UseRegex = true, MatchCase = true }, scan));
            Assert.Equal("Urlaub.jpg", New(new RenameOptions { Search = @"\.jpe?g$", Replace = ".jpg", UseRegex = true }, F("Urlaub.JPEG")));
            Assert.Equal("pdf_Scan_2025_03", New(new RenameOptions { Search = @"^(.*)\.(\w+)$", Replace = "$2_$1", UseRegex = true }, scan));

            // Reihenfolge: Vorlage → Suchen/Ersetzen → Groß-/Kleinschreibung
            Assert.Equal("a+.txt", New(new RenameOptions { NameTemplate = "[N]-[C]", Search = "-1", Replace = "+" }, F("a.txt")));
            Assert.Equal("ABC.TXT", New(new RenameOptions { Search = "A", Replace = "x", MatchCase = true, Case = CaseMode.Upper }, F("abc.txt")));
        }

        [Fact]
        public void InvalidRegex_AllRowsInvalid()
        {
            string regexError = Assert.ThrowsAny<ArgumentException>(() => new Regex("([a-z")).Message;
            string expected = L.F("Ungültiger regulärer Ausdruck: {0}", regexError);
            var o = new RenameOptions { Search = "([a-z", Replace = "x", UseRegex = true };
            IReadOnlyList<RenameRow> rows = Build(o, [F("a.txt"), F("b.txt"), D("Ordner")], Manual(("b.txt", "neu.txt")));

            Assert.Equal(3, rows.Count);
            Assert.All(rows, x => Assert.Equal((RenameState.Invalid, expected), (x.State, x.Message)));
            Assert.Equal(new[] { "a.txt", "neu.txt", "Ordner" }, rows.Select(x => x.NewName));

            // als Teilstring ist derselbe Text kein Problem
            Assert.Equal(RenameState.Unchanged, Assert.Single(Build(new RenameOptions { Search = "([a-z", Replace = "x" }, [F("a.txt")])).State);
        }

        /// <summary>Trefferzahl des Suchfelds (Muster aus Sprache): Zeilen der Regel, deren Name nach den Vorlagen einen Treffer enthält.</summary>
        [Fact]
        public void SearchHits_CountRowsOfTheRule()
        {
            RenameItem[] items = [F("Scan_2025.pdf"), F("scan_2024.PDF"), F("Notiz.txt"), D("Scans")];
            Assert.Equal((2, 4), RenamePreview.SearchHits(items, new RenameOptions { Search = ".pdf" }));
            Assert.Equal((1, 4), RenamePreview.SearchHits(items, new RenameOptions { Search = ".pdf", MatchCase = true }));
            Assert.Equal((3, 4), RenamePreview.SearchHits(items, new RenameOptions { Search = @"^scan", UseRegex = true }));
            // nach den Vorlagen: „[N]-x“ macht aus jedem Namen einen mit „-x“
            Assert.Equal((4, 4), RenamePreview.SearchHits(items, new RenameOptions { NameTemplate = "[N]-x", Search = "-X" }));
            // Zeilen von Hand zählen nicht mit
            Assert.Equal((1, 3), RenamePreview.SearchHits(items, new RenameOptions { Search = ".pdf" }, Manual(("Scan_2025.pdf", "egal.pdf"))));
            // kein Suchtext, fehlerhafte Vorlage oder ungültiger Ausdruck: keine Zahl
            Assert.Null(RenamePreview.SearchHits(items, new RenameOptions { Search = "" }));
            Assert.Null(RenamePreview.SearchHits(items, new RenameOptions { Search = "a", NameTemplate = "[X]" }));
            Assert.Null(RenamePreview.SearchHits(items, new RenameOptions { Search = "([a-z", UseRegex = true }));
        }

        // ---------- Groß-/Kleinschreibung ----------

        [Fact]
        public void Case_Modes()
        {
            RenameItem r = F("rechnung MÄRZ.PDF");
            Assert.Equal("RECHNUNG MÄRZ.PDF", New(new RenameOptions { Case = CaseMode.Upper }, r));
            Assert.Equal("rechnung märz.pdf", New(new RenameOptions { Case = CaseMode.Lower }, r));
            Assert.Equal("Rechnung märz.pdf", New(new RenameOptions { Case = CaseMode.FirstUpper }, r));        // Endung klein
            Assert.Equal("Rechnung.pdf", New(new RenameOptions { Case = CaseMode.FirstUpper }, F("rechnung.PDF")));
            // getrennt wird nach dem Ersetzen: aus der Endung „.jpeg“ wird per Ersetzen „.JPG“, dann klein
            Assert.Equal("Foto.jpg", New(new RenameOptions { Search = ".jpeg", Replace = ".JPG", Case = CaseMode.FirstUpper }, F("FOTO.jpeg")));
            Assert.Equal(".gitignore", New(new RenameOptions { Case = CaseMode.FirstUpper }, F(".GitIgnore")));   // keine Endung
            RenameRow keep = Assert.Single(Build(new RenameOptions { Case = CaseMode.Keep }, [r]));
            Assert.Equal(("rechnung MÄRZ.PDF", RenameState.Unchanged, (string?)null), (keep.NewName, keep.State, keep.Message));
            // Ordner: der ganze Name ist der Name
            Assert.Equal("Mein ordner.alt", New(new RenameOptions { Case = CaseMode.FirstUpper }, D("mein Ordner.ALT")));
        }

        // ---------- Konflikte ----------

        /// <summary>Ein leerer Name vor der Endung („.pdf“) oder ein ganz leerer Name ist ungültig – Dateien, die schon so heißen, bleiben gültig.</summary>
        [Fact]
        public void EmptyNamePart_Invalid()
        {
            string stemEmpty = L.T("Der Name vor der Endung ist leer");
            RenameItem r = F("Rechnung.pdf");
            foreach (RenameOptions o in new[]
            {
                new RenameOptions { NameTemplate = "[N5-2]" },
                new RenameOptions { NameTemplate = "[N20-]" },
                new RenameOptions { NameTemplate = "" },
                new RenameOptions { Search = "Rechnung", Replace = "" },
                new RenameOptions { Search = "^[^.]*", Replace = "", UseRegex = true },
            })
            {
                RenameRow row = Assert.Single(Build(o, [r]));
                Assert.Equal((".pdf", RenameState.Invalid, stemEmpty), (row.NewName, row.State, row.Message));
            }
            // ganz leer: die Meldung des Dateisystems
            RenameRow empty = Assert.Single(Build(new RenameOptions { NameTemplate = "[N20-]", ExtTemplate = "" }, [r]));
            Assert.Equal(("", RenameState.Invalid, Fs.ValidateName("")), (empty.NewName, empty.State, empty.Message));
            empty = Assert.Single(Build(new RenameOptions { NameTemplate = "[N20-]" }, [D("Ordner.alt")]));
            Assert.Equal(("", RenameState.Invalid, Fs.ValidateName("")), (empty.NewName, empty.State, empty.Message));
            // auch von Hand gesetzt
            Assert.Equal(RenameState.Invalid, Assert.Single(Build(new RenameOptions(), [r], Manual(("Rechnung.pdf", ".pdf")))).State);

            // schon vorher nur „Punkt + Name“ (keine Endung), vor dem letzten Punkt steht etwas, oder ein Ordner: gültig
            Assert.Equal(RenameState.Ok, Assert.Single(Build(new RenameOptions { NameTemplate = "[N]2" }, [F(".env")])).State);
            Assert.Equal(RenameState.Ok, Assert.Single(Build(new RenameOptions { NameTemplate = ".[N]" }, [r])).State);
            Assert.Equal(RenameState.Ok, Assert.Single(Build(new RenameOptions { NameTemplate = ".[N]" }, [D("Ordner")])).State);
        }

        [Fact]
        public void Duplicate_Detected()
        {
            var o = new RenameOptions { NameTemplate = "Beleg" };
            IReadOnlyList<RenameRow> rows = Build(o, [F("a.txt"), F("b.txt"), F("c.doc")]);
            string message = L.T("Gleicher neuer Name wie in einer anderen Zeile");
            Assert.Equal(new[] { "Beleg.txt", "Beleg.txt", "Beleg.doc" }, rows.Select(x => x.NewName));
            Assert.Equal((RenameState.Duplicate, message), (rows[0].State, rows[0].Message));
            Assert.Equal((RenameState.Duplicate, message), (rows[1].State, rows[1].Message));
            Assert.Equal((RenameState.Ok, (string?)null), (rows[2].State, rows[2].Message));

            // gleich bis auf Groß-/Kleinschreibung ist unter Windows derselbe Name
            rows = Build(new RenameOptions(), [F("a.txt"), F("b.txt")], Manual(("a.txt", "Neu.txt"), ("b.txt", "NEU.txt")));
            Assert.All(rows, x => Assert.Equal(RenameState.Duplicate, x.State));

            // eine Zeile behält ihren Namen, eine andere will ihn auch: beide Duplicate (nicht Exists)
            rows = Build(new RenameOptions(), [F("a.txt"), F("x.txt")], Manual(("a.txt", "x.txt")));
            Assert.Equal(new[] { RenameState.Duplicate, RenameState.Duplicate }, rows.Select(x => x.State));
        }

        [Fact]
        public void Exists_OnlyForOutsiders()
        {
            RenameItem a = F("a.txt"), b = F("b.txt");
            // im Ordner liegt noch c.txt (nicht ausgewählt)
            IReadOnlyList<RenameRow> rows = Build(new RenameOptions(), [a, b], Manual(("a.txt", "b.txt"), ("b.txt", "c.txt")), "c.txt");
            Assert.Equal((RenameState.Ok, (string?)null), (rows[0].State, rows[0].Message));             // b.txt wird im selben Lauf frei
            Assert.Equal((RenameState.Exists, L.F("„{0}“ gibt es hier schon.", "c.txt")), (rows[1].State, rows[1].Message));

            // Tausch und Ring: kein Konflikt
            rows = Build(new RenameOptions(), [a, b], Manual(("a.txt", "b.txt"), ("b.txt", "a.txt")), "c.txt");
            Assert.All(rows, x => Assert.Equal(RenameState.Ok, x.State));
            rows = Build(new RenameOptions(), [a, b, F("c.txt")], Manual(("a.txt", "b.txt"), ("b.txt", "c.txt"), ("c.txt", "a.txt")));
            Assert.All(rows, x => Assert.Equal(RenameState.Ok, x.State));

            // gefragt wird nach dem Zielpfad (Ordner der Zeile + neuer Name)
            var asked = new List<string>();
            RenamePreview.Build([a], new RenameOptions { NameTemplate = "neu" }, Fs, p => { asked.Add(p); return false; });
            Assert.Equal(new[] { FsPath.Combine(Dir, "neu.txt") }, asked);
        }

        [Fact]
        public void CaseOnly_IsOk()
        {
            // der Ordner meldet den Namen als vorhanden – es ist der Eintrag selbst
            RenameRow row = Assert.Single(Build(new RenameOptions(), [F("bericht.pdf")], Manual(("bericht.pdf", "Bericht.pdf"))));
            Assert.Equal(("Bericht.pdf", RenameState.Ok, (string?)null), (row.NewName, row.State, row.Message));
            row = Assert.Single(Build(new RenameOptions { Case = CaseMode.Upper }, [F("bericht.pdf")]));
            Assert.Equal(("BERICHT.PDF", RenameState.Ok), (row.NewName, row.State));
        }

        [Fact]
        public void Overrides_Win()
        {
            var o = new RenameOptions { NameTemplate = "q[C]", Search = "q", Replace = "y", Case = CaseMode.Upper };
            IReadOnlyList<RenameRow> rows = Build(o, [F("a.txt"), F("b.txt"), F("c.txt")], Manual(("b.txt", "Handname q.txt")));
            // von Hand gesetzt: genau so (keine Vorlage, kein Ersetzen, keine Schreibweise); der Zähler zählt die Zeile trotzdem
            Assert.Equal(new[] { "Y1.TXT", "Handname q.txt", "Y3.TXT" }, rows.Select(x => x.NewName));
            Assert.All(rows, x => Assert.Equal(RenameState.Ok, x.State));

            // auch ein von Hand gesetzter Name wird geprüft
            rows = Build(new RenameOptions(), [F("a.txt"), F("b.txt"), F("c.txt")],
                Manual(("a.txt", "a:b.txt"), ("b.txt", @"..\b.txt"), ("c.txt", "")));
            Assert.Equal((RenameState.Invalid, Fs.ValidateName("a:b.txt")), (rows[0].State, rows[0].Message));
            Assert.Equal(RenameState.Invalid, rows[1].State);
            Assert.NotNull(rows[1].Message);
            Assert.Equal(RenameState.Invalid, rows[2].State);
            Assert.NotNull(rows[2].Message);
        }

        // ---------- Vorlagen speichern ----------

        [Fact]
        public void Templates_RoundTrip()
        {
            using var t = new TempTree("aitri-test-");
            string dir = t.Dir("einst");
            var store = new RenameTemplateStore(new SettingsStore(new SettingsPlace(dir, false, true, null)));
            Assert.Empty(store.All());

            var rechnung = new RenameOptions
            {
                NameTemplate = "[D] Rechnung [C]", ExtTemplate = "[E]", CounterStart = 7, CounterStep = 2, CounterDigits = 3,
                Search = @"(\d+)", Replace = "#$1", UseRegex = true, MatchCase = true, Case = CaseMode.FirstUpper,
                DateFormat = "yyyyMMdd", TimeFormat = "HHmm",
            };
            store.Save("Rechnungen", rechnung);
            store.Save("Fotos", new RenameOptions { NameTemplate = "Foto [C]", Case = CaseMode.Lower });

            Assert.True(File.Exists(Path.Combine(dir, "rename-templates.json")));
            var again = new RenameTemplateStore(new SettingsStore(new SettingsPlace(dir, false, true, null)));
            IReadOnlyList<(string Name, RenameOptions Options)> all = again.All();
            Assert.Equal(new[] { "Fotos", "Rechnungen" }, all.Select(x => x.Name));                         // nach Namen sortiert
            Assert.Equivalent(rechnung, all[1].Options, strict: true);
            Assert.Equal(("Foto [C]", "[E]", CaseMode.Lower, 1), (all[0].Options.NameTemplate, all[0].Options.ExtTemplate, all[0].Options.Case, all[0].Options.CounterStart));

            // gleicher Name (auch anders geschrieben) ersetzt; Löschen entfernt; Unbekanntes löschen schadet nicht
            again.Save("fotos", new RenameOptions { NameTemplate = "Bild [C]" });
            Assert.Equal(new[] { ("fotos", "Bild [C]"), ("Rechnungen", "[D] Rechnung [C]") }, store.All().Select(x => (x.Name, x.Options.NameTemplate)));
            store.Delete("FOTOS");
            store.Delete("gibt es nicht");
            Assert.Equal(new[] { "Rechnungen" }, again.All().Select(x => x.Name));

            Assert.Throws<ArgumentException>(() => store.Save("  ", new RenameOptions()));
        }
    }
}
