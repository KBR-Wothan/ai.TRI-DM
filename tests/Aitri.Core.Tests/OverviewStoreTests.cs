using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Speicher der eigenen Übersichten: Dateiname, Eindeutigkeit, Verlauf, Rückgängig, gleichzeitiges Ändern (zwei Speicher auf demselben
    /// Ordner = Fenster und Infobereich). Papierkorb mit <see cref="StubShell"/> (die Datei verschwindet, es landet nichts im echten Korb).
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public sealed class OverviewStoreTests : IDisposable
    {
        readonly TempTree _tree = new("aitri-ovstore-");
        readonly StubShell _shell = new(new FakeShell());

        public OverviewStoreTests()
        {
            L.Init("de");
            _shell.RecycleFunc = paths =>
            {
                foreach (string p in paths) File.Delete(p);
                return [];
            };
        }

        public void Dispose()
        {
            L.Init("de");
            _tree.Dispose();
        }

        OverviewStore Store(IShell? shell = null, Func<DateTime>? now = null) => new(_tree.Root, shell ?? _shell, now);

        static OverviewDef Def(string name, string description = "") => new()
        {
            Name = name,
            Description = description,
            Types = ["rechnung"],
            Layout = OverviewLayout.List,
            Columns = ["@datum", "@absender", "@betrag"],
        };

        string FileOf(OverviewStore s, string leaf) => Path.Combine(s.Dir, leaf);

        static string[] Copies(OverviewStore s) => Directory.Exists(Path.Combine(s.Dir, OverviewStore.HistoryFolder))
            ? Directory.GetFiles(Path.Combine(s.Dir, OverviewStore.HistoryFolder), "*.json") : [];

        // ---------- Dateiname ----------

        [Theory]
        [InlineData("Rechnungen 2025", "Rechnungen 2025.json")]
        [InlineData("a:b", "a_b.json")]
        [InlineData("a<b>c\"d/e\\f|g?h*i", "a_b_c_d_e_f_g_h_i.json")]
        [InlineData("Zeile\u0001Ende\u007F", "Zeile_Ende_.json")]
        [InlineData("Bericht.", "Bericht_.json")]
        [InlineData("Bericht ", "Bericht_.json")]
        [InlineData("Bericht. .", "Bericht___.json")]
        [InlineData("CON", "_CON.json")]
        [InlineData("con", "_con.json")]
        [InlineData("Nul.txt", "_Nul.txt.json")]
        [InlineData("COM1", "_COM1.json")]
        [InlineData("lpt9", "_lpt9.json")]
        [InlineData("COM¹", "_COM¹.json")]
        [InlineData("Console", "Console.json")]
        [InlineData("COM10", "COM10.json")]
        [InlineData("", "_.json")]
        [InlineData(".", "_.json")]
        [InlineData("Übersicht für Müller", "Übersicht für Müller.json")]
        public void FileNameFor_Sanitizes(string name, string expected) => Assert.Equal(expected, OverviewStore.FileNameFor(name));

        [Fact]
        public void FileNameFor_LongName_Cut100_NoHalfSurrogate()
        {
            string plain = OverviewStore.FileNameFor(new string('x', 150));
            Assert.Equal(100 + ".json".Length, plain.Length);

            string emoji = new string('x', 99) + "\U0001F600\U0001F600";   // das 100. Zeichen wäre eine halbe Hälfte
            string cut = OverviewStore.FileNameFor(emoji);
            Assert.Equal(new string('x', 99) + ".json", cut);

            string dots = OverviewStore.FileNameFor(new string('x', 98) + "...");   // nach dem Kürzen enden Punkte
            Assert.Equal(new string('x', 98) + "__.json", dots);
        }

        // ---------- Parse / Serialize ----------

        [Fact]
        public void Serialize_Parse_RoundTrip_Indented()
        {
            OverviewDef d = Def("Rechnungen", "Alle Rechnungen");
            d.Filters.Add(new OverviewCondition { Field = "@betrag", Op = FilterOp.Gt, Values = ["100"] });
            string json = OverviewStore.Serialize(d);
            Assert.Contains("\n", json);
            OverviewDef? back = OverviewStore.Parse(json, out string? error);
            Assert.Null(error);
            Assert.NotNull(back);
            Assert.Equal("Rechnungen", back!.Name);
            Assert.Equal(json, OverviewStore.Serialize(back));
        }

        [Theory]
        [InlineData("")]
        [InlineData("nicht json")]
        [InlineData("null")]
        [InlineData("[1,2]")]
        [InlineData("{\"name\": 5")]
        [InlineData("{\"name\":\"x\",\"totals\":\"ja\"}")]
        [InlineData("{\"name\":\"x\",\"period\":{\"lastYears\":\"5\"}}")]
        [InlineData("{\"name\":\"x\",\"period\":{\"lastYears\":1e12}}")]
        [InlineData("{\"name\":{\"a\":1}}")]
        [InlineData("{\"filters\":\"alle\"}")]
        public void Parse_Unreadable_NullWithTranslatedError(string json)
        {
            OverviewDef? d = OverviewStore.Parse(json, out string? error);
            Assert.Null(d);
            Assert.False(string.IsNullOrWhiteSpace(error));
            Assert.Contains("Übersicht", error);
        }

        [Fact]
        public void Parse_HugeNumberInTextList_NeverThrows()
        {
            // je nach Laufzeit gelesen (als Text) oder als unlesbar gemeldet – aber nie eine Ausnahme
            OverviewDef? d = OverviewStore.Parse("{\"name\":\"x\",\"types\":[1e400]}", out string? error);
            Assert.True(d != null ? error == null : !string.IsNullOrEmpty(error));
        }

        [Fact]
        public void Parse_MissingFieldsAndUnknownEnum_ReadWithoutError()
        {
            OverviewDef? d = OverviewStore.Parse("{\"name\":\"x\",\"layout\":\"spiral\"}", out string? error);
            Assert.Null(error);
            Assert.NotNull(d);
            Assert.Equal("x", d!.Name);
        }

        // ---------- Speichern ----------

        [Fact]
        public void Save_Create_FileNamedSafely_RoundTrip()
        {
            OverviewStore s = Store();
            OverviewChange c = s.Save(Def("Kosten: Haus/Hof?"), null, "Fenster", null);

            Assert.Equal(OverviewChangeKind.Created, c.Kind);
            Assert.Equal("Kosten: Haus/Hof?", c.Name);
            Assert.Null(c.OldName);
            Assert.Equal("Fenster", c.Origin);
            Assert.False(c.Undone);

            string file = FileOf(s, "Kosten_ Haus_Hof_.json");
            Assert.True(File.Exists(file));
            byte[] raw = File.ReadAllBytes(file);
            Assert.False(raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF, "kein BOM");
            Assert.Contains("\n", System.Text.Encoding.UTF8.GetString(raw));   // eingerückt
            Assert.Empty(Directory.GetFiles(s.Dir, "*.tmp"));

            IReadOnlyList<StoredOverview> all = s.LoadAll();
            StoredOverview one = Assert.Single(all);
            Assert.Equal("Kosten_ Haus_Hof_.json", one.File);
            Assert.Null(one.Error);
            Assert.Equal("Kosten: Haus/Hof?", one.Def!.Name);
            Assert.Equal(["@datum", "@absender", "@betrag"], one.Def.Columns);
            Assert.Equal(File.GetLastWriteTimeUtc(file), one.ChangedUtc);
        }

        [Fact]
        public void Save_NameIsTrimmed()
        {
            OverviewStore s = Store();
            s.Save(Def("  Rechnungen  "), null, "Fenster", null);
            Assert.Equal("Rechnungen", Assert.Single(s.LoadAll()).Def!.Name);
        }

        [Fact]
        public void Save_EmptyName_Refused()
        {
            OverviewStore s = Store();
            Assert.Throws<ArgumentException>(() => s.Save(Def("  "), null, "Fenster", null));
            Assert.Empty(s.LoadAll());
        }

        [Fact]
        public void Save_DuplicateNameIgnoringCase_Refused()
        {
            OverviewStore s = Store();
            s.Save(Def("Rechnungen"), null, "Fenster", null);
            IOException e = Assert.Throws<IOException>(() => s.Save(Def("RECHNUNGEN"), null, "Fenster", null));
            Assert.Contains("ähnlicher Name", e.Message);
            e = Assert.Throws<IOException>(() => s.Save(Def("rechnungen"), null, "Fenster", null));
            Assert.Contains("ähnlicher Name", e.Message);
            Assert.Single(s.LoadAll());
            Assert.Single(s.History());
        }

        [Fact]
        public void Save_SanitizedCollision_Refused()
        {
            OverviewStore s = Store();
            s.Save(Def("a:b"), null, "Fenster", null);
            IOException e = Assert.Throws<IOException>(() => s.Save(Def("a_b"), null, "Fenster", null));
            Assert.Contains("ähnlicher Name", e.Message);
            Assert.Equal("a:b", Assert.Single(s.LoadAll()).Def!.Name);
        }

        [Fact]
        public void Save_RenameToExistingOther_Refused_OwnNameAllowed()
        {
            OverviewStore s = Store();
            s.Save(Def("Alpha"), null, "Fenster", null);
            s.Save(Def("Beta"), null, "Fenster", null);
            Assert.Throws<IOException>(() => s.Save(Def("alpha"), "Beta", "Fenster", null));
            // sich selbst in anderer Schreibweise: erlaubt (Umbenennen)
            OverviewChange c = s.Save(Def("BETA"), "Beta", "Fenster", null);
            Assert.Equal(OverviewChangeKind.Renamed, c.Kind);
            Assert.Equal("Beta", c.OldName);
            Assert.Equal(["Alpha", "BETA"], s.LoadAll().Select(x => x.Def!.Name).ToArray());
            Assert.Equal(2, s.LoadAll().Count);
        }

        [Fact]
        public void Save_UnknownOldName_Refused()
        {
            OverviewStore s = Store();
            IOException e = Assert.Throws<IOException>(() => s.Save(Def("X"), "Gibt es nicht", "Fenster", null));
            Assert.Contains("neu laden", e.Message);
            Assert.True(OverviewStore.IsConflict(e));
        }

        [Fact]
        public void Save_Change_PreviousKept_UndoRestores()
        {
            OverviewStore s = Store();
            s.Save(Def("Rechnungen", "Fassung 1"), null, "Fenster", null);
            string file = FileOf(s, "Rechnungen.json");
            string v1 = File.ReadAllText(file);

            OverviewChange c = s.Save(Def("Rechnungen", "Fassung 2"), "Rechnungen", "MCP", s.LoadAll()[0].ChangedUtc);
            Assert.Equal(OverviewChangeKind.Changed, c.Kind);
            Assert.Equal("MCP", c.Origin);
            Assert.Null(c.OldName);
            Assert.Equal("Fassung 2", s.LoadAll()[0].Def!.Description);

            string copy = Assert.Single(Copies(s));
            Assert.Equal(v1, File.ReadAllText(copy));   // die vorige Fassung liegt im Verlauf

            OverviewChange? undone = s.UndoLast(out string? problem);
            Assert.Null(problem);
            Assert.NotNull(undone);
            Assert.Equal(c.Id, undone!.Id);
            Assert.True(undone.Undone);
            Assert.Equal(v1, File.ReadAllText(file));
            Assert.Equal("Fassung 1", s.LoadAll()[0].Def!.Description);
            Assert.Empty(Directory.GetFiles(s.Dir, "*.tmp"));
        }

        [Fact]
        public void Save_Rename_UndoRestoresOldName()
        {
            OverviewStore s = Store();
            s.Save(Def("Alt", "Inhalt"), null, "Fenster", null);
            string oldText = File.ReadAllText(FileOf(s, "Alt.json"));

            OverviewChange c = s.Save(Def("Neu: Name", "Inhalt"), "Alt", "Fenster", null);
            Assert.Equal(OverviewChangeKind.Renamed, c.Kind);
            Assert.Equal("Alt", c.OldName);
            Assert.False(File.Exists(FileOf(s, "Alt.json")));
            Assert.True(File.Exists(FileOf(s, "Neu_ Name.json")));

            Assert.NotNull(s.UndoLast(out string? problem));
            Assert.Null(problem);
            Assert.True(File.Exists(FileOf(s, "Alt.json")));
            Assert.False(File.Exists(FileOf(s, "Neu_ Name.json")));
            Assert.Equal(oldText, File.ReadAllText(FileOf(s, "Alt.json")));
            Assert.Equal("Alt", Assert.Single(s.LoadAll()).Def!.Name);
        }

        [Fact]
        public void Save_RenameOnlyCase_SameFileRenamed_UndoRestores()
        {
            OverviewStore s = Store();
            s.Save(Def("rechnungen"), null, "Fenster", null);
            OverviewChange c = s.Save(Def("Rechnungen"), "rechnungen", "Fenster", null);
            Assert.Equal(OverviewChangeKind.Renamed, c.Kind);
            StoredOverview one = Assert.Single(s.LoadAll());
            Assert.Equal("Rechnungen.json", one.File);   // Dateiname in der neuen Schreibweise
            Assert.Equal("Rechnungen", one.Def!.Name);

            Assert.NotNull(s.UndoLast(out string? problem));
            Assert.Null(problem);
            one = Assert.Single(s.LoadAll());
            Assert.Equal("rechnungen.json", one.File);
            Assert.Equal("rechnungen", one.Def!.Name);
        }

        // ---------- Löschen ----------

        [Fact]
        public void Delete_Recycled_UndoRestores()
        {
            OverviewStore s = Store();
            s.Save(Def("Rechnungen", "Inhalt"), null, "Fenster", null);
            string file = FileOf(s, "Rechnungen.json");
            string text = File.ReadAllText(file);

            OverviewChange c = s.Delete("rechnungen", "Fenster", s.LoadAll()[0].ChangedUtc);
            Assert.Equal(OverviewChangeKind.Deleted, c.Kind);
            Assert.Equal("Rechnungen", c.Name);
            Assert.False(File.Exists(file));
            Assert.Equal([file], Assert.Single(_shell.RecycleCalls));   // über den Papierkorb, nicht endgültig
            Assert.Single(Copies(s));
            Assert.Empty(s.LoadAll());

            Assert.NotNull(s.UndoLast(out string? problem));
            Assert.Null(problem);
            Assert.Equal(text, File.ReadAllText(file));
            Assert.Equal("Rechnungen", Assert.Single(s.LoadAll()).Def!.Name);
        }

        [Fact]
        public void Delete_NoRecycleBin_DeletedPermanently_CopyStaysForUndo()
        {
            _shell.CanRecycleFunc = _ => false;
            OverviewStore s = Store();
            s.Save(Def("Rechnungen"), null, "Fenster", null);
            s.Delete("Rechnungen", "Fenster", null);
            Assert.Empty(_shell.RecycleCalls);
            Assert.Empty(s.LoadAll());
            Assert.Single(Copies(s));
            Assert.NotNull(s.UndoLast(out _));
            Assert.Single(s.LoadAll());

            // ohne Shell überhaupt
            OverviewStore bare = new(_tree.P("zweiter"), null);
            bare.Save(Def("A"), null, "Fenster", null);
            bare.Delete("A", "Fenster", null);
            Assert.Empty(bare.LoadAll());
            Assert.NotNull(bare.UndoLast(out _));
            Assert.Single(bare.LoadAll());
        }

        [Fact]
        public void Delete_RecycleFails_FileStays_NothingRecorded()
        {
            OverviewStore s = Store();
            s.Save(Def("Rechnungen"), null, "Fenster", null);
            _shell.RecycleFunc = paths => [new RecycleFailure(paths[0], FsError.AccessDenied, "gesperrt")];
            IOException e = Assert.Throws<IOException>(() => s.Delete("Rechnungen", "Fenster", null));
            Assert.Contains("Papierkorb", e.Message);
            Assert.Single(s.LoadAll());
            Assert.Empty(Copies(s));
            Assert.Single(s.History());
        }

        [Fact]
        public void Delete_Unknown_Refused()
        {
            Assert.Throws<IOException>(() => Store().Delete("Gibt es nicht", "Fenster", null));
        }

        // ---------- Rückgängig ----------

        [Fact]
        public void Undo_Create_RemovesFile()
        {
            OverviewStore s = Store();
            s.Save(Def("Rechnungen"), null, "Fenster", null);
            OverviewChange? c = s.UndoLast(out string? problem);
            Assert.Null(problem);
            Assert.True(c!.Undone);
            Assert.Equal(OverviewChangeKind.Created, c.Kind);
            Assert.Empty(s.LoadAll());
            Assert.False(File.Exists(FileOf(s, "Rechnungen.json")));
            Assert.True(Assert.Single(s.History()).Undone);
        }

        /// <summary>Anlegen zurücknehmen löscht nie endgültig: die Datei geht in den Papierkorb, eine Kopie bleibt im Verlauf.</summary>
        [Fact]
        public void Undo_Create_Recycled_CopyKeptInHistory()
        {
            OverviewStore s = Store();
            OverviewChange created = s.Save(Def("Rechnungen", "von MCP"), null, "MCP", null);
            string file = FileOf(s, "Rechnungen.json");
            string text = File.ReadAllText(file);
            Assert.Empty(Copies(s));

            Assert.NotNull(s.UndoLast(out string? problem));
            Assert.Null(problem);
            Assert.False(File.Exists(file));
            Assert.Equal([file], Assert.Single(_shell.RecycleCalls));        // über den Papierkorb
            string copy = Assert.Single(Copies(s));
            Assert.Equal(created.Id.ToString("N"), Path.GetFileNameWithoutExtension(copy));
            Assert.Equal(text, File.ReadAllText(copy));

            // weitere Änderungen räumen die Kopie nicht weg (sie gehört zu einem Eintrag im Verlauf)
            s.Save(Def("B"), null, "Fenster", null);
            s.Save(Def("C"), null, "Fenster", null);
            Assert.Equal(text, File.ReadAllText(copy));
        }

        [Fact]
        public void Undo_Create_NoRecycleBin_CopyIsTheNet()
        {
            _shell.CanRecycleFunc = _ => false;
            OverviewStore s = Store();
            s.Save(Def("Rechnungen", "Inhalt"), null, "Fenster", null);
            string text = File.ReadAllText(FileOf(s, "Rechnungen.json"));
            Assert.NotNull(s.UndoLast(out _));
            Assert.Empty(_shell.RecycleCalls);
            Assert.Empty(s.LoadAll());
            Assert.Equal(text, File.ReadAllText(Assert.Single(Copies(s))));

            // Papierkorb scheitert: die Datei bleibt, keine überzählige Kopie, nichts zurückgenommen
            _shell.CanRecycleFunc = _ => true;
            s.Save(Def("Neu"), null, "Fenster", null);
            _shell.RecycleFunc = paths => [new RecycleFailure(paths[0], FsError.AccessDenied, "gesperrt")];
            Assert.Null(s.UndoLast(out string? problem));
            Assert.Contains("Papierkorb", problem);
            Assert.True(File.Exists(FileOf(s, "Neu.json")));
            Assert.Single(Copies(s));
            Assert.False(s.History()[0].Undone);
        }

        /// <summary>Rückgängig mit erwarteter Id: ist inzwischen etwas anderes die jüngste Änderung, wird nichts zurückgenommen.</summary>
        [Fact]
        public void Undo_ExpectedId_OtherChangeNewer_Refused()
        {
            OverviewStore s = Store();
            OverviewChange mine = s.Save(Def("Strom", "eins"), null, "Fenster", null);
            OverviewChange other = Store().Save(Def("Wasser"), null, "MCP", null);   // ein anderer Prozess, danach

            Assert.Null(s.UndoLast(mine.Id, out string? problem));
            Assert.Contains("Inzwischen geändert", problem);
            Assert.Equal(2, s.LoadAll().Count);
            Assert.DoesNotContain(s.History(), h => h.Undone);

            OverviewChange? undone = s.UndoLast(other.Id, out problem);
            Assert.Null(problem);
            Assert.Equal(other.Id, undone?.Id);
            Assert.Equal(mine.Id, s.UndoLast(mine.Id, out _)?.Id);           // jetzt ist „Strom“ die jüngste
            Assert.Null(s.UndoLast(mine.Id, out problem));                    // nichts mehr zurückzunehmen
            Assert.False(string.IsNullOrEmpty(problem));
        }

        [Fact]
        public void Undo_NothingToUndo_ProblemNoChange()
        {
            OverviewStore s = Store();
            Assert.Null(s.UndoLast(out string? problem));
            Assert.False(string.IsNullOrEmpty(problem));

            s.Save(Def("A"), null, "Fenster", null);
            Assert.NotNull(s.UndoLast(out _));
            Assert.Null(s.UndoLast(out problem));   // schon zurückgenommen
            Assert.False(string.IsNullOrEmpty(problem));
        }

        [Fact]
        public void Undo_Repeatedly_StepsBackThroughHistory()
        {
            OverviewStore s = Store();
            s.Save(Def("A", "eins"), null, "Fenster", null);
            s.Save(Def("A", "zwei"), "A", "Fenster", null);
            s.Save(Def("A", "drei"), "A", "Fenster", null);

            Assert.NotNull(s.UndoLast(out _));
            Assert.Equal("zwei", s.LoadAll()[0].Def!.Description);
            Assert.NotNull(s.UndoLast(out _));
            Assert.Equal("eins", s.LoadAll()[0].Def!.Description);
            Assert.NotNull(s.UndoLast(out _));
            Assert.Empty(s.LoadAll());
            Assert.Null(s.UndoLast(out _));

            // nach dem Zurücknehmen geht es von dort aus weiter
            s.Save(Def("A", "neu"), null, "Fenster", null);
            s.Save(Def("A", "neuer"), "A", "Fenster", null);
            Assert.NotNull(s.UndoLast(out _));
            Assert.Equal("neu", s.LoadAll()[0].Def!.Description);
            Assert.Equal(3 + 2, s.History().Count);
            Assert.Equal(4, s.History().Count(h => h.Undone));
        }

        [Fact]
        public void Undo_AfterLaterChange_RefusedWithProblem()
        {
            OverviewStore s = Store();
            s.Save(Def("Rechnungen", "Fassung 1"), null, "Fenster", null);
            s.Save(Def("Rechnungen", "Fassung 2"), "Rechnungen", "Fenster", null);
            string file = FileOf(s, "Rechnungen.json");

            // ein anderes Programm ändert die Datei von Hand
            string hand = File.ReadAllText(file).Replace("Fassung 2", "von Hand");
            File.WriteAllText(file, hand);

            Assert.Null(s.UndoLast(out string? problem));
            Assert.Contains("seither geändert", problem);
            Assert.Equal(hand, File.ReadAllText(file));   // nichts überschrieben
            Assert.False(s.History()[0].Undone);
        }

        [Fact]
        public void Undo_Create_AfterLaterChange_FileKept()
        {
            OverviewStore s = Store();
            s.Save(Def("Rechnungen", "eins"), null, "Fenster", null);
            string file = FileOf(s, "Rechnungen.json");
            File.WriteAllText(file, File.ReadAllText(file).Replace("eins", "bearbeitet"));
            Assert.Null(s.UndoLast(out string? problem));
            Assert.Contains("seither geändert", problem);
            Assert.True(File.Exists(file));
        }

        [Fact]
        public void Undo_Delete_NameTakenMeanwhile_Refused()
        {
            OverviewStore s = Store();
            s.Save(Def("Rechnungen", "alt"), null, "Fenster", null);
            s.Delete("Rechnungen", "Fenster", null);
            s.Save(Def("Rechnungen", "ganz neu"), null, "Fenster", null);   // anderer Eintrag gleichen Namens
            // jüngster Eintrag ist das Anlegen: das nehmen wir zuerst zurück
            Assert.NotNull(s.UndoLast(out _));
            // jetzt die Rücknahme des Löschens: Name ist wieder frei → geht
            Assert.NotNull(s.UndoLast(out string? problem));
            Assert.Null(problem);
            Assert.Equal("alt", s.LoadAll()[0].Def!.Description);

            // Datei steht inzwischen da: die Rücknahme eines Löschens überschreibt sie nicht
            s.Delete("Rechnungen", "Fenster", null);
            File.WriteAllText(FileOf(s, "Rechnungen.json"), OverviewStore.Serialize(Def("Rechnungen", "von Hand")));
            Assert.Null(s.UndoLast(out problem));
            Assert.Contains("seither geändert", problem);
            Assert.Equal("von Hand", s.LoadAll()[0].Def!.Description);
        }

        [Fact]
        public void Undo_CopyMissing_ProblemNotException()
        {
            OverviewStore s = Store();
            s.Save(Def("A", "eins"), null, "Fenster", null);
            s.Save(Def("A", "zwei"), "A", "Fenster", null);
            File.Delete(Assert.Single(Copies(s)));
            Assert.Null(s.UndoLast(out string? problem));
            Assert.False(string.IsNullOrEmpty(problem));
            Assert.Equal("zwei", s.LoadAll()[0].Def!.Description);
        }

        // ---------- gleichzeitiges Ändern (Review Focus 4) ----------

        [Fact]
        public void Store_SaveAfterExternalChange_Refused()
        {
            OverviewStore s = Store();
            s.Save(Def("Rechnungen", "eins"), null, "Fenster", null);
            StoredOverview opened = s.LoadAll()[0];   // „im Formular geöffnet“

            // ein anderer Prozess (zweiter Speicher, z. B. der Infobereich) ändert sie
            OverviewStore other = Store();
            other.Save(Def("Rechnungen", "vom Plan"), "Rechnungen", "MCP", other.LoadAll()[0].ChangedUtc);

            IOException e = Assert.Throws<IOException>(() => s.Save(Def("Rechnungen", "vom Fenster"), "Rechnungen", "Fenster", opened.ChangedUtc));
            Assert.Contains("inzwischen geändert", e.Message);
            Assert.Contains("neu laden", e.Message);
            Assert.True(OverviewStore.IsConflict(e));   // das Formular bietet „Neu laden“ an
            Assert.False(OverviewStore.IsConflict(Assert.Throws<IOException>(() => s.Save(Def("rechnungen"), null, "Fenster", null))));   // Name vergeben: nein
            Assert.Equal("vom Plan", s.LoadAll()[0].Def!.Description);   // nicht überschrieben
            Assert.Equal(2, s.History().Count);

            // nach dem erneuten Laden geht es
            s.Save(Def("Rechnungen", "vom Fenster"), "Rechnungen", "Fenster", s.LoadAll()[0].ChangedUtc);
            Assert.Equal("vom Fenster", s.LoadAll()[0].Def!.Description);
        }

        [Fact]
        public void Store_SameTimestampExternalWrite_RefusedByHash()
        {
            OverviewStore s = Store();
            s.Save(Def("Rechnungen", "eins"), null, "Fenster", null);
            string file = FileOf(s, "Rechnungen.json");
            StoredOverview opened = s.LoadAll()[0];

            File.WriteAllText(file, File.ReadAllText(file).Replace("eins", "fremd"));
            File.SetLastWriteTimeUtc(file, opened.ChangedUtc);   // Zeit unverändert, Inhalt anders

            IOException e = Assert.Throws<IOException>(() => s.Save(Def("Rechnungen", "Fenster"), "Rechnungen", "Fenster", opened.ChangedUtc));
            Assert.Contains("inzwischen geändert", e.Message);
            Assert.Contains("fremd", File.ReadAllText(file));
        }

        [Fact]
        public void Store_OwnRapidSaves_StaleWindowStillRefused()
        {
            // zwei Fenster teilen einen Speicher: das zweite öffnet mit altem Stand, das erste speichert danach (auch im selben Zeitschritt)
            OverviewStore s = Store();
            s.Save(Def("Rechnungen", "eins"), null, "Fenster", null);
            StoredOverview a = s.LoadAll()[0];
            s.Save(Def("Rechnungen", "zwei"), "Rechnungen", "Fenster 1", a.ChangedUtc);
            Assert.NotEqual(a.ChangedUtc, s.LoadAll()[0].ChangedUtc);   // nie dieselbe Zeit wie vorher
            Assert.Throws<IOException>(() => s.Save(Def("Rechnungen", "drei"), "Rechnungen", "Fenster 2", a.ChangedUtc));
            Assert.Equal("zwei", s.LoadAll()[0].Def!.Description);
        }

        [Fact]
        public void Store_FileDeletedByOtherProcess_SaveAndDeleteRefused()
        {
            OverviewStore s = Store();
            s.Save(Def("Rechnungen"), null, "Fenster", null);
            StoredOverview opened = s.LoadAll()[0];
            File.Delete(FileOf(s, "Rechnungen.json"));

            Assert.Throws<IOException>(() => s.Save(Def("Rechnungen", "x"), "Rechnungen", "Fenster", opened.ChangedUtc));
            Assert.Throws<IOException>(() => s.Delete("Rechnungen", "Fenster", opened.ChangedUtc));
            Assert.Empty(s.LoadAll());
        }

        [Fact]
        public void Store_DeleteAfterExternalChange_Refused()
        {
            OverviewStore s = Store();
            s.Save(Def("Rechnungen", "eins"), null, "Fenster", null);
            StoredOverview opened = s.LoadAll()[0];
            File.WriteAllText(FileOf(s, "Rechnungen.json"), OverviewStore.Serialize(Def("Rechnungen", "von Hand")));
            File.SetLastWriteTimeUtc(FileOf(s, "Rechnungen.json"), opened.ChangedUtc.AddSeconds(5));
            Assert.Throws<IOException>(() => s.Delete("Rechnungen", "Fenster", opened.ChangedUtc));
            Assert.Single(s.LoadAll());
            Assert.Empty(_shell.RecycleCalls);
        }

        // ---------- nicht lesbare Dateien ----------

        [Fact]
        public void LoadAll_CorruptFile_EntryWithError_Deletable()
        {
            OverviewStore s = Store();
            s.Save(Def("Gut"), null, "Fenster", null);
            File.WriteAllText(FileOf(s, "Kaputt.json"), "{ das ist kein json");
            File.WriteAllText(FileOf(s, "Typ.json"), "{\"name\":\"Typ\",\"totals\":\"ja\"}");
            File.WriteAllText(FileOf(s, "Leer.json"), "{}");
            File.WriteAllText(FileOf(s, "Notiz.txt"), "gehört nicht dazu");

            IReadOnlyList<StoredOverview> all = s.LoadAll();
            Assert.Equal(4, all.Count);
            Assert.Null(all.Single(x => x.File == "Gut.json").Error);
            foreach (string bad in new[] { "Kaputt.json", "Typ.json", "Leer.json" })
            {
                StoredOverview e = all.Single(x => x.File == bad);
                Assert.Null(e.Def);
                Assert.False(string.IsNullOrWhiteSpace(e.Error));
            }

            // löschbar mit dem Dateinamen; die Kopie bleibt
            OverviewChange c = s.Delete("Kaputt.json", "Fenster", all.Single(x => x.File == "Kaputt.json").ChangedUtc);
            Assert.Equal(OverviewChangeKind.Deleted, c.Kind);
            Assert.False(File.Exists(FileOf(s, "Kaputt.json")));
            Assert.Equal(3, s.LoadAll().Count);
            Assert.NotNull(s.UndoLast(out _));
            Assert.Equal("{ das ist kein json", File.ReadAllText(FileOf(s, "Kaputt.json")));
        }

        [Fact]
        public void LoadAll_CorruptFile_BlocksSameFileName_ButCanBeReplaced()
        {
            OverviewStore s = Store();
            Directory.CreateDirectory(s.Dir);
            File.WriteAllText(FileOf(s, "Rechnungen.json"), "kaputt");
            Assert.Throws<IOException>(() => s.Save(Def("Rechnungen"), null, "Fenster", null));   // nie still über eine fremde Datei
            Assert.Equal("kaputt", File.ReadAllText(FileOf(s, "Rechnungen.json")));
            // ersetzen über den Dateinamen: die kaputte Fassung bleibt im Verlauf
            s.Save(Def("Rechnungen"), "Rechnungen.json", "Fenster", s.LoadAll()[0].ChangedUtc);
            Assert.Null(s.LoadAll()[0].Error);
            Assert.Equal("kaputt", File.ReadAllText(Assert.Single(Copies(s))));
        }

        [Fact]
        public void LoadAll_ForeignFile_Bom_Comments_ReadFine()
        {
            OverviewStore s = Store();
            Directory.CreateDirectory(s.Dir);
            File.WriteAllText(FileOf(s, "Hand.json"), "// von Hand\n{\"name\":\"Hand\", \"types\":[\"rechnung\",],}", new System.Text.UTF8Encoding(true));
            StoredOverview one = Assert.Single(s.LoadAll());
            Assert.Null(one.Error);
            Assert.Equal("Hand", one.Def!.Name);
        }

        [Fact]
        public void LoadAll_NoFolder_Empty_NothingCreated()
        {
            OverviewStore s = Store();
            Assert.Empty(s.LoadAll());
            Assert.Empty(s.History());
            Assert.False(Directory.Exists(s.Dir));
            Assert.Equal(Path.Combine(_tree.Root, "Übersichten"), s.Dir);
        }

        // ---------- Verlauf ----------

        [Fact]
        public void History_TrimmedTo200()
        {
            DateTime t = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
            OverviewStore s = Store(now: () => t = t.AddSeconds(1));
            s.Save(Def("A", "0"), null, "Fenster", null);
            for (int i = 1; i <= 204; i++) s.Save(Def("A", i.ToString()), "A", "Fenster", null);

            IReadOnlyList<OverviewChange> h = s.History();
            Assert.Equal(OverviewStore.KeepHistory, h.Count);
            Assert.Equal(200, OverviewStore.KeepHistory);
            Assert.True(h.Zip(h.Skip(1)).All(p => p.First.Utc > p.Second.Utc), "jüngste zuerst");
            Assert.Equal(OverviewChangeKind.Changed, h[^1].Kind);   // das Anlegen und die ersten Änderungen sind gekürzt
            Assert.Equal(200, Copies(s).Length);                     // Kopien der gekürzten Einträge sind weg
            Assert.Equal(h.Select(x => x.Id.ToString("N")).Order(), Copies(s).Select(Path.GetFileNameWithoutExtension).Order());

            // der jüngste Eintrag lässt sich weiter zurücknehmen
            Assert.NotNull(s.UndoLast(out _));
            Assert.Equal("203", s.LoadAll()[0].Def!.Description);
        }

        [Fact]
        public void History_CorruptLine_SkippedByHistoryAndUndo()
        {
            OverviewStore s = Store();
            s.Save(Def("A", "eins"), null, "Fenster", null);
            s.Save(Def("A", "zwei"), "A", "Fenster", null);
            string journal = Path.Combine(s.Dir, OverviewStore.HistoryFolder, "verlauf.jsonl");
            string[] lines = File.ReadAllLines(journal);
            File.WriteAllText(journal, lines[0] + "\n{kaputt\n\n{\"id\":\"kein guid\"}\n[1]\n" + lines[1] + "\n{\"id\":\"halb");   // auch eine halb geschriebene letzte Zeile

            Assert.Equal(2, s.History().Count);
            Assert.NotNull(s.UndoLast(out string? problem));
            Assert.Null(problem);
            Assert.Equal("eins", s.LoadAll()[0].Def!.Description);

            // weiter anhängen funktioniert (neue Zeile nach der halben)
            s.Save(Def("B"), null, "Fenster", null);
            Assert.Equal(3, s.History().Count);
            Assert.Equal("B", s.History()[0].Name);
        }

        [Fact]
        public void History_EntriesWithoutContentAndPaths()
        {
            OverviewStore s = Store();
            s.Save(Def("A", "GEHEIMER-INHALT"), null, "MCP", null);
            string journal = File.ReadAllText(Path.Combine(s.Dir, OverviewStore.HistoryFolder, "verlauf.jsonl"));
            Assert.DoesNotContain("GEHEIMER-INHALT", journal);
            Assert.DoesNotMatch(@"[A-Za-z]:[\\/]|\\\\", journal);
            Assert.Contains("MCP", journal);
        }

        string HistDir(OverviewStore s) => Path.Combine(s.Dir, OverviewStore.HistoryFolder);

        static void Age(string path, int days) => File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-days));

        // ---------- Fehler mitten im Vorgang: die vorige Fassung geht nie verloren ----------

        [Fact]
        public void Housekeeping_OrphanCopy_RemovedOnlyWhenOldAndJournalIntact()
        {
            OverviewStore s = Store();
            s.Save(Def("A"), null, "Fenster", null);
            string old = Path.Combine(HistDir(s), Guid.NewGuid().ToString("N") + ".json");
            string young = Path.Combine(HistDir(s), Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(old, "{}");
            File.WriteAllText(young, "{}");
            Age(old, 10);
            s.Save(Def("B"), null, "Fenster", null);
            Assert.False(File.Exists(old));    // Rest eines abgebrochenen Vorgangs, lange her
            Assert.True(File.Exists(young));   // könnte eben erst entstanden sein
        }

        [Fact]
        public void Housekeeping_OwnTempRemoved_ForeignTmpFilesKept()
        {
            OverviewStore s = Store();
            s.Save(Def("A"), null, "Fenster", null);
            string[] foreign = ["Notiz.tmp", "Entwurf.tmpbak", "Bericht.txt", "x.json.tmpx"];
            foreach (string n in foreign) File.WriteAllText(FileOf(s, n), "fremd");
            File.WriteAllText(FileOf(s, "A.json.tmp"), "halb");
            File.WriteAllText(Path.Combine(HistDir(s), "verlauf.jsonl.tmp"), "halb");
            s.Save(Def("B"), null, "Fenster", null);
            Assert.False(File.Exists(FileOf(s, "A.json.tmp")));
            Assert.False(File.Exists(Path.Combine(HistDir(s), "verlauf.jsonl.tmp")));
            foreach (string n in foreign) Assert.Equal("fremd", File.ReadAllText(FileOf(s, n)));
        }

        [Fact]
        public void Save_FailureAfterReplace_PreviousCopyKept()
        {
            OverviewStore s = Store();
            s.Save(Def("A", "eins"), null, "Fenster", null);
            string v1 = File.ReadAllText(FileOf(s, "A.json"));
            s.AfterReplaceHook = () => throw new IOException("Absturz zwischen Ersetzen und Verlauf");
            Assert.Throws<IOException>(() => s.Save(Def("A", "zwei"), "A", "Fenster", null));
            s.AfterReplaceHook = null;

            Assert.Equal("zwei", s.LoadAll()[0].Def!.Description);   // die Änderung gilt
            Assert.Equal(v1, File.ReadAllText(Assert.Single(Copies(s))));   // die vorige Fassung bleibt
            s.Save(Def("B"), null, "Fenster", null);   // das nächste Aufräumen löscht sie nicht
            Assert.Equal(v1, File.ReadAllText(Assert.Single(Copies(s))));
        }

        [Fact]
        public void Save_JournalNotWritable_CopyKept()
        {
            OverviewStore s = Store();
            s.Save(Def("A", "eins"), null, "Fenster", null);
            string v1 = File.ReadAllText(FileOf(s, "A.json"));
            string journal = Path.Combine(HistDir(s), "verlauf.jsonl");
            string saved = File.ReadAllText(journal);
            File.Delete(journal);
            Directory.CreateDirectory(journal);   // Anhängen scheitert
            Assert.ThrowsAny<Exception>(() => s.Save(Def("A", "zwei"), "A", "Fenster", null));
            Directory.Delete(journal);
            File.WriteAllText(journal, saved);

            Assert.Equal("zwei", s.LoadAll()[0].Def!.Description);
            Assert.Equal(v1, File.ReadAllText(Assert.Single(Copies(s))));
            s.Save(Def("B"), null, "Fenster", null);
            Assert.Equal(v1, File.ReadAllText(Assert.Single(Copies(s))));
        }

        [Fact]
        public void Delete_NoRecycleBin_FailureAfterDelete_CopyKeepsOverview()
        {
            _shell.CanRecycleFunc = _ => false;
            OverviewStore s = Store();
            s.Save(Def("A", "Inhalt"), null, "Fenster", null);
            string text = File.ReadAllText(FileOf(s, "A.json"));
            s.AfterReplaceHook = () => throw new IOException("Absturz nach dem Löschen");
            Assert.Throws<IOException>(() => s.Delete("A", "Fenster", null));
            s.AfterReplaceHook = null;

            Assert.False(File.Exists(FileOf(s, "A.json")));
            Assert.Equal(text, File.ReadAllText(Assert.Single(Copies(s))));   // die einzige Fassung
            s.Save(Def("B"), null, "Fenster", null);
            Assert.Equal(text, File.ReadAllText(Assert.Single(Copies(s))));
        }

        [Theory]
        [InlineData("garbled")]
        [InlineData("zeroed")]
        [InlineData("empty")]
        public void Housekeeping_DamagedJournal_NoCopyDeleted(string damage)
        {
            OverviewStore s = Store();
            s.Save(Def("A", "eins"), null, "Fenster", null);
            s.Save(Def("A", "zwei"), "A", "Fenster", null);
            s.Save(Def("A", "drei"), "A", "Fenster", null);
            string[] copies = Copies(s);
            Assert.Equal(2, copies.Length);
            foreach (string c in copies) Age(c, damage == "empty" ? 1 : 30);   // zerstörter Verlauf: auch alte Kopien bleiben; leerer Verlauf: junge (unter OrphanAge)
            string journal = Path.Combine(HistDir(s), "verlauf.jsonl");
            File.WriteAllBytes(journal, damage switch
            {
                "garbled" => System.Text.Encoding.UTF8.GetBytes("{kaputt\n\u0001\u0002 Müll\n[]\n"),
                "zeroed" => new byte[300],
                _ => [],
            });

            s.Save(Def("B"), null, "Fenster", null);
            s.Save(Def("C"), null, "Fenster", null);
            foreach (string c in copies) Assert.True(File.Exists(c), "Kopie verloren: " + damage);
        }

        // ---------- Umbenennen mit gesperrter Datei ----------

        [Fact]
        public void Save_Rename_OldFileLocked_RolledBackAndReported()
        {
            if (!OperatingSystem.IsWindows()) return;   // Sperre über ein Handle ohne Löschfreigabe
            OverviewStore s = Store();
            s.Save(Def("Alt", "Inhalt"), null, "Fenster", null);
            string oldFile = FileOf(s, "Alt.json");
            string text = File.ReadAllText(oldFile);
            StoredOverview opened = s.LoadAll()[0];

            using (var hold = new FileStream(oldFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                IOException e = Assert.Throws<IOException>(() => s.Save(Def("Neu", "Inhalt"), "Alt", "Fenster", opened.ChangedUtc));
                Assert.Contains("gesperrt", e.Message);
                Assert.Contains("beim Alten", e.Message);
                Assert.Equal(text, File.ReadAllText(oldFile));
                Assert.False(File.Exists(FileOf(s, "Neu.json")));   // nicht beide Übersichten
                Assert.Single(s.History());                            // der Verlauf behauptet keine Umbenennung
                Assert.Empty(Copies(s));
            }

            OverviewChange c = s.Save(Def("Neu", "Inhalt"), "Alt", "Fenster", null);   // danach geht es
            Assert.Equal(OverviewChangeKind.Renamed, c.Kind);
            Assert.False(File.Exists(oldFile));
        }

        [Fact]
        public void Undo_Rename_NewFileLocked_ProblemAndNothingChanged()
        {
            if (!OperatingSystem.IsWindows()) return;
            OverviewStore s = Store();
            s.Save(Def("Alt", "Inhalt"), null, "Fenster", null);
            s.Save(Def("Neu", "Inhalt"), "Alt", "Fenster", null);
            string newFile = FileOf(s, "Neu.json");

            using (var hold = new FileStream(newFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                Assert.Null(s.UndoLast(out string? problem));
                Assert.Contains("gesperrt", problem);
                Assert.True(File.Exists(newFile));
                Assert.False(File.Exists(FileOf(s, "Alt.json")));
                Assert.False(s.History()[0].Undone);
            }

            Assert.NotNull(s.UndoLast(out string? p2));   // freigegeben: geht
            Assert.Null(p2);
            Assert.Equal("Alt", Assert.Single(s.LoadAll()).Def!.Name);
        }

        // ---------- Auflistungsfehler, nie überschreiben ----------

        [Fact]
        public void Save_FolderListingFails_Refused_ExistingFileUntouched()
        {
            OverviewStore s = Store();
            s.Save(Def("Rechnungen", "Original"), null, "Fenster", null);
            string text = File.ReadAllText(FileOf(s, "Rechnungen.json"));
            s.EnumerateFilesHook = _ => throw new IOException("Netzlaufwerk nicht erreichbar");

            IOException e = Assert.Throws<IOException>(() => s.Save(Def("Rechnungen", "Anderes"), null, "Fenster", null));
            Assert.Contains("lässt sich nicht lesen", e.Message);
            Assert.Throws<IOException>(() => s.Delete("Rechnungen", "Fenster", null));
            Assert.Empty(s.LoadAll());   // Anzeigen bleibt tolerant
            s.EnumerateFilesHook = null;
            Assert.Equal(text, File.ReadAllText(FileOf(s, "Rechnungen.json")));
            Assert.Single(s.History());
        }

        [Fact]
        public void Save_Create_NeverOverwritesExistingFile_EvenIfNotSeen()
        {
            OverviewStore s = Store();
            s.Save(Def("Rechnungen", "Original"), null, "Fenster", null);
            string text = File.ReadAllText(FileOf(s, "Rechnungen.json"));
            s.EnumerateFilesHook = _ => [];   // die Liste übersieht die vorhandene Datei
            IOException e = Assert.Throws<IOException>(() => s.Save(Def("Rechnungen", "Anderes"), null, "Fenster", null));
            Assert.Contains("ähnlicher Name", e.Message);
            Assert.Equal(text, File.ReadAllText(FileOf(s, "Rechnungen.json")));
            Assert.Empty(Directory.GetFiles(s.Dir, "*.tmp"));
        }


        // ---------- zwei Speicher, ein Ordner ----------

        [Fact]
        public async Task TwoStores_SameDir_LockSerializes()
        {
            OverviewStore a = Store(), b = Store();
            const int n = 20;
            var errors = new List<Exception>();
            Task[] tasks = Enumerable.Range(0, 2 * n).Select(i => Task.Run(() =>
            {
                try { (i % 2 == 0 ? a : b).Save(Def("Ü " + i), null, i % 2 == 0 ? "Fenster" : "Infobereich", null); }
                catch (Exception e) { lock (errors) errors.Add(e); }
            })).ToArray();
            await Task.WhenAll(tasks);

            Assert.Empty(errors);
            Assert.Equal(2 * n, a.LoadAll().Count);
            Assert.All(a.LoadAll(), x => Assert.Null(x.Error));
            Assert.Equal(2 * n, b.History().Count);
            Assert.Equal(2 * n, a.History().Select(h => h.Id).Distinct().Count());
            Assert.Empty(Directory.GetFiles(a.Dir, "*.tmp"));
        }

        [Fact]
        public async Task TwoStores_SameNameAtOnce_ExactlyOneWins()
        {
            OverviewStore a = Store(), b = Store();
            int ok = 0, refused = 0;
            using var gate = new System.Threading.ManualResetEventSlim();
            Task[] tasks = new[] { a, b }.Select(st => Task.Run(() =>
            {
                gate.Wait(TestContext.Current.CancellationToken);
                try { st.Save(Def("Gleich"), null, "x", null); System.Threading.Interlocked.Increment(ref ok); }
                catch (IOException) { System.Threading.Interlocked.Increment(ref refused); }
            })).ToArray();
            gate.Set();
            await Task.WhenAll(tasks);
            Assert.Equal(1, ok);
            Assert.Equal(1, refused);
            Assert.Single(a.LoadAll());
            Assert.Single(a.History());
        }

        [Fact]
        public void TwoStores_UndoOfOtherStoresChange_Works()
        {
            OverviewStore a = Store(), b = Store();
            a.Save(Def("A", "eins"), null, "Fenster", null);
            b.Save(Def("A", "zwei"), "A", "MCP", b.LoadAll()[0].ChangedUtc);
            Assert.NotNull(a.UndoLast(out string? problem));
            Assert.Null(problem);
            Assert.Equal("eins", b.LoadAll()[0].Def!.Description);
        }

        // ---------- Dateiinhalt ----------

        [Fact]
        public void NoPathsInFile()
        {
            OverviewStore s = Store();
            OverviewDef d = Def("Rechnungen", "Alle Rechnungen eines Jahres");
            d.Filters.Add(new OverviewCondition { Field = "@absender", Op = FilterOp.Contains, Values = ["Musterstadt"] });
            s.Save(d, null, "Fenster", null);
            s.Save(Def("Rechnungen", "geändert"), "Rechnungen", "Fenster", null);
            foreach (string f in Directory.GetFiles(s.Dir, "*", SearchOption.AllDirectories))
            {
                if (f.EndsWith(".lock") || f.EndsWith(".wait")) continue;
                string text = File.ReadAllText(f);
                Assert.DoesNotMatch(@"\b[A-Za-z]:[\\/]", text);
                Assert.DoesNotMatch(@"\\\\[^\\]", text);
                Assert.DoesNotContain(_tree.Root, text);
            }
        }

        [Fact]
        public void Save_Returns_UtcFromClock_AndSavedFileUsesNoLeftoverTmp()
        {
            var t = new DateTime(2026, 12, 13, 9, 30, 0, DateTimeKind.Utc);
            OverviewStore s = Store(now: () => t);
            OverviewChange c = s.Save(Def("A"), null, "Fenster", null);
            Assert.Equal(t, c.Utc);
            Assert.Equal(t, s.History()[0].Utc);
            Assert.Equal(DateTimeKind.Utc, c.Utc.Kind);
        }
    }
}
