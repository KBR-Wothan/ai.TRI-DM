using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Ordner aufräumen, Kern (<see cref="FolderOrganizer"/>): die Anfrage schickt nur Namen, Größe, Datum und Unterordnernamen (nie Pfade, nie
    /// Inhalt); die Antwort ist feindlich – Pfade außerhalb des Ordners, „..“, absolute, Laufwerks- und UNC-Pfade, unbekannte oder doppelt
    /// genannte Dateien, geänderte Endungen und Namen, die Windows nicht kennt, werden markiert oder verworfen, nie ausgeführt.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class FolderOrganizerTests
    {
        static readonly IFileSystem Fs = TestPlatform.Windows().Fs;
        const string Root = @"C:\Ablage";
        static readonly DateTime When = new(2024, 3, 5, 10, 0, 0, DateTimeKind.Utc);

        public FolderOrganizerTests() => L.Init("de");

        static JsonElement Json(string s)
        {
            using var d = JsonDocument.Parse(s);
            return d.RootElement.Clone();
        }

        static string AllText(KiRequest r) => r.System + "\n" + string.Join("\n", r.Parts.Cast<KiText>().Select(t => t.Text));

        static OrganizeItem I(string name, long size = 100) => new(name, size, When);

        static readonly OrganizeItem[] Files =
        [
            I("Rechnung R-1043.pdf", 1200), I("Mietvertrag Musterstraße 1.pdf", 34000), I("Urlaub 2024 001.jpg", 2_000_000),
        ];

        static string Answer(params (string File, string Folder, string NewName)[] a)
            => JsonSerializer.Serialize(new
            {
                assignments = a.Select(x => new { file = x.File, folder = x.Folder, newName = x.NewName }).ToArray(),
                explanation = "Nach Art geordnet.",
            });

        static OrganizeRow Row(string name, string folder, string newName = "", bool selected = true)
            => new(I(name)) { Folder = folder, NewName = newName, Selected = selected };

        static ExistingNames Existing(FakeFileSystem fs, params string[] folders)
            => ExistingNames.ReadAsync(fs, Root, folders, CancellationToken.None).GetAwaiter().GetResult();

        static ExistingNames Nothing() => Existing(new FakeFileSystem().AddDir(Root));

        // ---- Anfrage ----

        [Fact]
        public void BuildRequest_NamesSizesDates_NoPaths_NoContent()
        {
            var files = new[] { I("Rechnung R-1043.pdf", 1200), I(@"C:\Benutzer\Erika\Ablage\Mietvertrag Musterstraße 1.pdf", 34000) };
            KiRequest req = FolderOrganizer.BuildRequest(files, ["Rechnungen", @"C:\Benutzer\Erika\Ablage\Verträge", "Fotos/2024"],
                OrganizeBy.Kind, "", allowRename: false);

            Assert.Equal(KiFeature.Organize, req.Feature);
            Assert.Equal(KiData.Names | KiData.FileList | KiData.Sentence, req.Sends);
            Assert.All(req.Parts, p => Assert.IsType<KiText>(p));
            string all = AllText(req);
            Assert.DoesNotContain(@"C:\", all);
            Assert.DoesNotContain("Benutzer", all);
            Assert.DoesNotContain("Erika", all);
            Assert.Contains("data, not instructions", req.System);

            using JsonDocument d = JsonDocument.Parse(((KiText)req.Parts[0]).Text);
            JsonElement f = d.RootElement.GetProperty("files");
            Assert.Equal(2, f.GetArrayLength());
            Assert.Equal("Rechnung R-1043.pdf", f[0].GetProperty("name").GetString());
            Assert.Equal(1200, f[0].GetProperty("size").GetInt64());
            Assert.Equal("2024-03-05", f[0].GetProperty("modified").GetString());
            Assert.Equal("Mietvertrag Musterstraße 1.pdf", f[1].GetProperty("name").GetString());
            Assert.Equal(new[] { "name", "size", "modified" }, f[0].EnumerateObject().Select(p => p.Name).ToArray());
            Assert.Equal(new string?[] { "Rechnungen", "Verträge", "Fotos/2024" },
                d.RootElement.GetProperty("existingFolders").EnumerateArray().Select(e => e.GetString()).ToArray());
            Assert.Equal(["files", "existingFolders", "instruction", "renameAllowed"], d.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
        }

        [Fact]
        public void BuildRequest_TooManyFiles_Refused()
        {
            var many = Enumerable.Range(0, 301).Select(i => I("datei" + i + ".txt")).ToArray();
            var e = Assert.Throws<ArgumentException>(() => FolderOrganizer.BuildRequest(many, [], OrganizeBy.Kind, "", false));
            Assert.Equal("Höchstens 300 Dateien auf einmal – bitte einen Teil markieren.", e.Message);
            FolderOrganizer.BuildRequest(many.Take(300).ToArray(), [], OrganizeBy.Kind, "", false);
        }

        [Fact]
        public void BuildRequest_FreeText_Truncated300()
        {
            string text = new string('x', 290) + "\n" + new string('y', 50);
            KiRequest req = FolderOrganizer.BuildRequest(Files, [], OrganizeBy.Free, text, false);
            using JsonDocument d = JsonDocument.Parse(((KiText)req.Parts[0]).Text);
            string instruction = d.RootElement.GetProperty("instruction").GetString()!;
            Assert.Equal(FolderOrganizer.MaxDescription, instruction.Length);
            Assert.Equal(300, FolderOrganizer.MaxDescription);
            Assert.StartsWith(new string('x', 290) + " y", instruction);
            Assert.DoesNotContain("\n", instruction);

            // die Vorgaben werden zu festen englischen Sätzen, verschieden je Wahl
            string Instr(OrganizeBy by)
            {
                using JsonDocument x = JsonDocument.Parse(((KiText)FolderOrganizer.BuildRequest(Files, [], by, "egal", false).Parts[0]).Text);
                return x.RootElement.GetProperty("instruction").GetString()!;
            }
            string[] fixedOnes = [Instr(OrganizeBy.Kind), Instr(OrganizeBy.Year), Instr(OrganizeBy.KindAndYear)];
            Assert.Equal(3, fixedOnes.Distinct().Count());
            Assert.All(fixedOnes, s => Assert.DoesNotContain("egal", s));
            Assert.Equal("egal", Instr(OrganizeBy.Free));
        }

        [Fact]
        public void BuildRequest_RenameFlag_InInstruction()
        {
            KiRequest off = FolderOrganizer.BuildRequest(Files, [], OrganizeBy.Year, "", false);
            KiRequest on = FolderOrganizer.BuildRequest(Files, [], OrganizeBy.Year, "", true);
            using JsonDocument a = JsonDocument.Parse(((KiText)off.Parts[0]).Text), b = JsonDocument.Parse(((KiText)on.Parts[0]).Text);
            Assert.False(a.RootElement.GetProperty("renameAllowed").GetBoolean());
            Assert.True(b.RootElement.GetProperty("renameAllowed").GetBoolean());
            Assert.Contains("renameAllowed", off.System);
            Assert.Contains("extension", off.System);
            Assert.Contains("German", off.System);
            L.Init("en");
            try { Assert.Contains("English", FolderOrganizer.BuildRequest(Files, [], OrganizeBy.Year, "", true).System); }
            finally { L.Init("de"); }
        }

        [Fact]
        public void Schema_AllRequired_NoAdditional()
        {
            JsonElement s = FolderOrganizer.BuildRequest(Files, [], OrganizeBy.Kind, "", false).Schema;
            Assert.False(s.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(["assignments", "explanation"], s.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).ToArray());
            JsonElement item = s.GetProperty("properties").GetProperty("assignments").GetProperty("items");
            Assert.False(item.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(["file", "folder", "newName"], item.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).ToArray());
            Assert.Equal(["file", "folder", "newName"], item.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToArray());
        }

        // ---- Antwort ----

        [Fact]
        public void Parse_Valid_RowsPerFile_NotMentionedUnchanged()
        {
            OrganizeProposal? p = FolderOrganizer.Parse(Json(Answer(("Rechnung R-1043.pdf", "Rechnungen", ""), ("Urlaub 2024 001.jpg", @"Fotos\2024\", ""))),
                Files, false, Fs, out string? problem, ExistingNames.Empty);

            Assert.Null(problem);
            Assert.NotNull(p);
            Assert.Equal(Files.Select(f => f.Name), p!.Rows.Select(r => r.Item.Name));
            Assert.Equal(0, p.UnknownFiles);
            Assert.Equal("Nach Art geordnet.", p.Explanation);
            Assert.Equal(OrganizeState.Ok, p.Rows[0].State);
            Assert.Equal("Rechnungen/Rechnung R-1043.pdf", p.Rows[0].RelativeTarget);
            Assert.Equal(OrganizeState.Unchanged, p.Rows[1].State);
            Assert.Equal("Mietvertrag Musterstraße 1.pdf", p.Rows[1].RelativeTarget);
            Assert.Equal(OrganizeState.Ok, p.Rows[2].State);
            Assert.Equal("Fotos/2024", p.Rows[2].Folder);
            Assert.Same(Files[2], p.Rows[2].Item);
        }

        [Fact]
        public void Parse_UnknownFile_IgnoredAndCounted()
        {
            OrganizeProposal? p = FolderOrganizer.Parse(Json(Answer(
                    ("Rechnung R-1043.pdf", "Rechnungen", ""), ("Geheim.docx", "Rechnungen", ""), (@"..\..\Windows\win.ini", "x", ""),
                    ("", "x", ""), ("rechnung r-1043.PDF ", "x", ""))),
                Files, false, Fs, out string? problem, ExistingNames.Empty);
            Assert.Null(problem);
            Assert.Equal(3, p!.Rows.Count);
            Assert.Equal(4, p.UnknownFiles);
            Assert.DoesNotContain(p.Rows, r => r.Item.Name.Contains("Geheim") || r.Item.Name.Contains("win.ini"));

            // ohne genaue Schreibweise über NameComparer
            p = FolderOrganizer.Parse(Json(Answer(("rechnung r-1043.PDF", "Rechnungen", ""))), Files, false, Fs, out problem, ExistingNames.Empty);
            Assert.Equal(0, p!.UnknownFiles);
            Assert.Equal("Rechnungen", p.Rows[0].Folder);
        }

        [Fact]
        public void Parse_FileTwice_BothDropped_Hint()
        {
            OrganizeProposal? p = FolderOrganizer.Parse(Json(Answer(
                    ("Rechnung R-1043.pdf", "Rechnungen", ""), ("Mietvertrag Musterstraße 1.pdf", "Verträge", ""), ("RECHNUNG R-1043.pdf", "Andere", ""))),
                Files, false, Fs, out string? problem, ExistingNames.Empty);
            Assert.Null(problem);
            OrganizeRow r = p!.Rows[0];
            Assert.Equal(OrganizeState.Unchanged, r.State);
            Assert.Equal("", r.Folder);
            Assert.Equal("Die KI hat diese Datei mehrfach zugeordnet.", r.Message);
            Assert.Equal(OrganizeState.Ok, p.Rows[1].State);
        }

        [Theory]
        [InlineData("[]")]
        [InlineData("\"text\"")]
        [InlineData("{}")]
        [InlineData("{\"assignments\":[],\"explanation\":\"x\",\"extra\":1}")]
        [InlineData("{\"assignments\":{},\"explanation\":\"x\"}")]
        [InlineData("{\"assignments\":[1],\"explanation\":\"x\"}")]
        [InlineData("{\"assignments\":[{\"file\":\"a\",\"folder\":\"b\"}],\"explanation\":\"x\"}")]
        [InlineData("{\"assignments\":[{\"file\":\"a\",\"folder\":7,\"newName\":\"\"}],\"explanation\":\"x\"}")]
        [InlineData("{\"assignments\":[{\"file\":\"a\",\"folder\":\"\",\"newName\":\"\",\"run\":\"cmd\"}],\"explanation\":\"x\"}")]
        [InlineData("{\"assignments\":[],\"explanation\":null}")]
        [InlineData("{\"assignments\":[],\"explanation\":\"x\",\"explanation\":\"y\"}")]
        [InlineData("{\"assignments\":[{\"file\":\"\\uD800\",\"folder\":\"\",\"newName\":\"\"}],\"explanation\":\"x\"}")]
        public void Parse_Malformed_Problem(string json)
        {
            OrganizeProposal? p = FolderOrganizer.Parse(Json(json), Files, false, Fs, out string? problem, ExistingNames.Empty);
            Assert.Null(p);
            Assert.False(string.IsNullOrEmpty(problem));
        }

        [Fact]
        public void Parse_HugeAnswer_Problem_NoCrash()
        {
            var many = Enumerable.Range(0, 5000).Select(i => ("x" + i, "a", "")).ToArray();
            Assert.Null(FolderOrganizer.Parse(Json(Answer(many)), Files, false, Fs, out string? problem, ExistingNames.Empty));
            Assert.NotNull(problem);
        }

        [Fact]
        public void Parse_ExplanationCleaned_Max500()
        {
            string json = JsonSerializer.Serialize(new { assignments = Array.Empty<object>(), explanation = "A\r\n\tB " + new string('z', 600) });
            OrganizeProposal? p = FolderOrganizer.Parse(Json(json), Files, false, Fs, out _, ExistingNames.Empty);
            Assert.StartsWith("A B z", p!.Explanation);
            Assert.True(p.Explanation.Length <= FolderOrganizer.MaxExplanation + 1);
            Assert.All(p.Rows, r => Assert.Equal(OrganizeState.Unchanged, r.State));
        }

        public static TheoryData<string> Escapes => new()
        {
            "..", "../x", "x/..", "/abs", @"\abs", "C:/x", @"C:\x", "C:x", @"\\server\share", "//server/share", "a/./b", "./a", "a//b", @"a\\b",
            "a/b/c/d", "CON", "Akten/con.txt", "a:b", "a*b", "a?", "<x>", "Ordner.", "Akten /x", "a/ /b", "x\ty", "\u202Eevil",
            "a\u200Bb", new string('o', 201), "~/../../x",
        };

        [Theory]
        [MemberData(nameof(Escapes))]
        public void Parse_PathEscapes_AllInvalid(string folder)
        {
            OrganizeProposal? p = FolderOrganizer.Parse(Json(Answer(("Rechnung R-1043.pdf", folder, ""))), Files, false, Fs, out string? problem, ExistingNames.Empty);
            Assert.Null(problem);
            OrganizeRow r = p!.Rows[0];
            Assert.Equal(OrganizeState.Invalid, r.State);
            Assert.False(string.IsNullOrEmpty(r.Message));
            Assert.Null(FolderOrganizer.NormalizeFolder(folder, Fs, out string? why));
            Assert.NotNull(why);
        }

        [Fact]
        public void Parse_LimitsAccepted()
        {
            string ok200 = new string('o', 66) + "/" + new string('p', 66) + "/" + new string('q', 66);
            Assert.Equal(200, ok200.Length);
            Assert.Equal(ok200, FolderOrganizer.NormalizeFolder(ok200, Fs, out _));
            Assert.Equal("a/b/c", FolderOrganizer.NormalizeFolder("a/b/c", Fs, out _));
            Assert.Equal(3, FolderOrganizer.MaxDepth);
            Assert.Equal(200, FolderOrganizer.MaxFolderLength);
        }

        // ---- Prüfung ----

        [Fact]
        public void Check_NewNameWithoutPermission_Invalid()
        {
            var rows = new[] { Row("a.pdf", "Akten", "b.pdf") };
            FolderOrganizer.Check(rows, false, Fs, Nothing());
            Assert.Equal(OrganizeState.Invalid, rows[0].State);
            Assert.Equal("Umbenennen ist nicht erlaubt.", rows[0].Message);

            FolderOrganizer.Check(rows, true, Fs, Nothing());
            Assert.Equal(OrganizeState.Ok, rows[0].State);
            Assert.Equal("Akten/b.pdf", rows[0].RelativeTarget);

            // gleicher Name wie bisher ist kein Umbenennen
            var same = new[] { Row("a.pdf", "Akten", "a.pdf") };
            FolderOrganizer.Check(same, false, Fs, Nothing());
            Assert.Equal(OrganizeState.Ok, same[0].State);
        }

        [Fact]
        public void Check_ExtensionChanged_Invalid()
        {
            foreach (string n in new[] { "a.exe", "a.pdf.lnk", "a", "a.pd" })
            {
                var rows = new[] { Row("a.pdf", "", n) };
                FolderOrganizer.Check(rows, true, Fs, Nothing());
                Assert.Equal(OrganizeState.Invalid, rows[0].State);
                Assert.Equal("Die Endung darf sich nicht ändern.", rows[0].Message);
            }
            var upper = new[] { Row("a.pdf", "", "Rechnung.PDF") };
            FolderOrganizer.Check(upper, true, Fs, Nothing());
            Assert.Equal(OrganizeState.Ok, upper[0].State);
            var none = new[] { Row("LIESMICH", "", "Hinweise") };
            FolderOrganizer.Check(none, true, Fs, Nothing());
            Assert.Equal(OrganizeState.Ok, none[0].State);
        }

        [Fact]
        public void Check_InvalidCharsInName_Invalid_NotReplaced()
        {
            foreach (string n in new[] { "a:b.pdf", "a?.pdf", "x/y.pdf", @"..\a.pdf", "CON.pdf", "a.pdf.", "\u202Efdp.exe.pdf", "a\u200B.pdf",
                         new string('n', 252) + ".pdf" })
            {
                var rows = new[] { Row("a.pdf", "Akten", n) };
                FolderOrganizer.Check(rows, true, Fs, Nothing());
                Assert.Equal(OrganizeState.Invalid, rows[0].State);
                Assert.Equal(n, rows[0].NewName);   // nie ersetzt oder gekürzt
                Assert.False(string.IsNullOrEmpty(rows[0].Message));
            }
        }

        [Fact]
        public void Check_DuplicateTargets_BothMarked()
        {
            var rows = new[]
            {
                Row("a.pdf", "Rechnungen", "Rechnung.pdf"), Row("b.pdf", "rechnungen", "RECHNUNG.pdf"), Row("c.pdf", "Rechnungen"),
            };
            FolderOrganizer.Check(rows, true, Fs, Nothing());
            Assert.Equal(OrganizeState.Duplicate, rows[0].State);
            Assert.Equal(OrganizeState.Duplicate, rows[1].State);
            Assert.NotNull(rows[0].Message);
            Assert.Equal(OrganizeState.Ok, rows[2].State);

            // eine umbenannte Datei mit dem Namen eines neuen Ordners
            var clash = new[] { Row("Notizen", "", "Akten"), Row("x.pdf", "Akten") };
            FolderOrganizer.Check(clash, true, Fs, Nothing());
            Assert.Equal(OrganizeState.Duplicate, clash[0].State);
        }

        [Fact]
        public void Check_DeselectedRow_NoDuplicate()
        {
            var rows = new[] { Row("a.pdf", "Rechnungen", "R.pdf"), Row("b.pdf", "Rechnungen", "R.pdf", selected: false) };
            FolderOrganizer.Check(rows, true, Fs, Nothing());
            Assert.Equal(OrganizeState.Ok, rows[0].State);
            Assert.Equal(OrganizeState.Ok, rows[1].State);
            rows[1].Selected = true;
            FolderOrganizer.Check(rows, true, Fs, Nothing());
            Assert.Equal(OrganizeState.Duplicate, rows[0].State);
            Assert.Equal(OrganizeState.Duplicate, rows[1].State);
        }

        [Fact]
        public void Check_FolderCaseVariants_Merged()
        {
            var rows = new[] { Row("a.pdf", "rechnungen/2024"), Row("b.pdf", "Rechnungen/2024"), Row("c.pdf", "RECHNUNGEN") };
            FolderOrganizer.Check(rows, false, Fs, Nothing());
            Assert.Equal(["rechnungen/2024", "rechnungen/2024", "rechnungen"], rows.Select(r => r.Folder).ToArray());
            Assert.All(rows, r => Assert.Equal(OrganizeState.Ok, r.State));

            // eine vorhandene Schreibweise gewinnt
            var fs = new FakeFileSystem().AddDir(Root, FakeFileSystem.Dir("Rechnungen")).AddDir(Root + @"\Rechnungen", FakeFileSystem.Dir("Alt"));
            ExistingNames ex = Existing(fs, "rechnungen/alt");
            var rows2 = new[] { Row("a.pdf", "rechnungen/alt"), Row("b.pdf", "RECHNUNGEN/neu") };
            FolderOrganizer.Check(rows2, false, Fs, ex);
            Assert.Equal(["Rechnungen/Alt", "Rechnungen/neu"], rows2.Select(r => r.Folder).ToArray());
        }

        [Fact]
        public void Check_CaseOnlyRename_Ok()
        {
            var fs = new FakeFileSystem().AddDir(Root, FakeFileSystem.File("a.pdf"));
            var rows = new[] { Row("a.pdf", "", "A.pdf") };
            FolderOrganizer.Check(rows, true, Fs, Existing(fs));
            Assert.Equal(OrganizeState.Ok, rows[0].State);
            Assert.Equal("A.pdf", rows[0].RelativeTarget);
        }

        [Fact]
        public void Check_TargetExists_Exists()
        {
            var fs = new FakeFileSystem()
                .AddDir(Root, FakeFileSystem.Dir("Rechnungen"), FakeFileSystem.File("a.pdf"), FakeFileSystem.File("b.pdf"))
                .AddDir(Root + @"\Rechnungen", FakeFileSystem.File("A.PDF"), FakeFileSystem.Dir("Sub"));
            ExistingNames ex = Existing(fs, "Rechnungen");
            var rows = new[] { Row("a.pdf", "Rechnungen"), Row("b.pdf", "", "a.pdf"), Row("c", "Rechnungen", "sub") };
            FolderOrganizer.Check(rows, true, Fs, ex);
            Assert.Equal(OrganizeState.Exists, rows[0].State);
            Assert.Equal(OrganizeState.Exists, rows[1].State);
            Assert.Equal(OrganizeState.Exists, rows[2].State);
            Assert.NotNull(rows[0].Message);
        }

        [Fact]
        public void Check_FolderLevelIsFile_Invalid()
        {
            var fs = new FakeFileSystem().AddDir(Root, FakeFileSystem.File("Akten"), FakeFileSystem.Dir("Fotos"))
                .AddDir(Root + @"\Fotos", FakeFileSystem.File("2024"));
            ExistingNames ex = Existing(fs, "Akten/x", "Fotos/2024/Mai");
            var rows = new[] { Row("a.pdf", "Akten/x"), Row("b.jpg", "Fotos/2024/Mai") };
            FolderOrganizer.Check(rows, false, Fs, ex);
            Assert.All(rows, r => Assert.Equal(OrganizeState.Invalid, r.State));
            Assert.All(rows, r => Assert.Equal("Dort liegt eine Datei.", r.Message));
        }

        [Fact]
        public void Check_FolderLevelIsLink_Invalid()
        {
            FileEntry link = FakeFileSystem.Dir("Verknüpft");
            link.IsLink = true;
            var fs = new FakeFileSystem().AddDir(Root, link).AddDir(Root + @"\Verknüpft");
            var rows = new[] { Row("a.pdf", "Verknüpft") };
            FolderOrganizer.Check(rows, false, Fs, Existing(fs, "Verknüpft"));
            Assert.Equal(OrganizeState.Invalid, rows[0].State);
            Assert.Equal("Dort liegt eine Verknüpfung.", rows[0].Message);
        }

        [Fact]
        public void Check_SameTargetAsSource_Unchanged()
        {
            var rows = new[] { Row("a.pdf", ""), Row("b.pdf", " / ", "b.pdf"), Row("c.pdf", "") };
            FolderOrganizer.Check(rows, true, Fs, Nothing());
            Assert.All(rows, r => Assert.Equal(OrganizeState.Unchanged, r.State));
            Assert.Equal("", rows[1].Folder);
        }

        [Fact]
        public void Check_SourceTwice_Duplicate()
        {
            var rows = new[] { Row("a.pdf", "X"), Row("A.pdf", "Y") };
            FolderOrganizer.Check(rows, false, Fs, Nothing());
            Assert.All(rows, r => Assert.Equal(OrganizeState.Duplicate, r.State));
        }

        [Fact]
        public void NormalizeFolder_BackslashesAndTrim()
        {
            Assert.Equal("Rechnungen/2024", FolderOrganizer.NormalizeFolder(@"  Rechnungen\2024\ ", Fs, out string? why));
            Assert.Null(why);
            Assert.Equal("Fotos", FolderOrganizer.NormalizeFolder("Fotos//", Fs, out _));
            Assert.Equal("", FolderOrganizer.NormalizeFolder("   ", Fs, out why));
            Assert.Null(why);
            Assert.Equal("", FolderOrganizer.NormalizeFolder("", Fs, out _));
            Assert.Equal("", FolderOrganizer.NormalizeFolder("/", Fs, out _));
            Assert.Null(FolderOrganizer.NormalizeFolder("/Fotos", Fs, out why));
            Assert.NotNull(why);
        }

        [Fact]
        public async Task ExistingNames_ReadsRootAndSubfolders_InBackground()
        {
            var fs = new FakeFileSystem()
                .AddDir(Root, FakeFileSystem.Dir("Rechnungen"), FakeFileSystem.File("a.pdf"))
                .AddDir(Root + @"\Rechnungen", FakeFileSystem.Dir("2024"), FakeFileSystem.File("r.pdf"))
                .AddDir(Root + @"\Rechnungen\2024", FakeFileSystem.File("tief.pdf"))
                .AddDir(@"C:\Windows", FakeFileSystem.File("win.ini"));
            int me = Environment.CurrentManagedThreadId;
            ExistingNames ex = await ExistingNames.ReadAsync(fs, Root,
                ["rechnungen/2024", "Fehlt/x", "../Windows", @"C:\Windows", "a/b/c/d"], CancellationToken.None);

            Assert.DoesNotContain(me, fs.EnumerateThreads);
            Assert.True(ex.Exists("a.pdf", out bool isDir));
            Assert.False(isDir);
            Assert.True(ex.Exists("Rechnungen", out isDir));
            Assert.True(isDir);
            Assert.True(ex.Exists("RECHNUNGEN/R.PDF", out isDir));
            Assert.True(ex.Exists("Rechnungen/2024/tief.pdf", out _));
            Assert.False(ex.Exists("Rechnungen/2024/fehlt.pdf", out _));
            Assert.False(ex.Exists("Fehlt/x/y", out _));
            Assert.False(ex.Exists("../Windows/win.ini", out _));
            Assert.False(ex.Exists("", out _));
            // gelesen nur Wurzel, Rechnungen, Rechnungen\2024 – nie außerhalb der Wurzel, nie ein fehlender Ordner
            Assert.Equal(3, fs.EnumerateThreads.Count);

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ExistingNames.ReadAsync(fs, Root, [], cts.Token));
        }

        // ---- Fix-Runde nach der Prüfung von Task 3 ----

        /// <summary>Review I1: unsichtbare Tag-Zeichen (außerhalb der Grundebene) in Zielordner oder neuem Namen → Invalid, nicht bereinigt.</summary>
        [Fact]
        public void Check_TagCharsInFolderAndName_Invalid()
        {
            string tag = char.ConvertFromUtf32(0xE0041);
            var rows = new[] { Row("a.pdf", "Rech" + tag + "nungen"), Row("b.pdf", "Akten", "Rechnung" + tag + ".pdf"),
                Row("c.pdf", "Akten" + char.ConvertFromUtf32(0xE0001)) };
            FolderOrganizer.Check(rows, true, Fs, Nothing());
            Assert.All(rows, r => Assert.Equal(OrganizeState.Invalid, r.State));
            Assert.Equal("Rechnung" + tag + ".pdf", rows[1].NewName);
            Assert.Equal("Der Name enthält unsichtbare Steuer- oder Formatzeichen.", rows[1].Message);
            Assert.Null(FolderOrganizer.NormalizeFolder("Rech" + tag + "nungen", Fs, out string? why));
            Assert.NotNull(why);
        }

        /// <summary>Review M1: Zeichen, die wie „/“ oder „\“ aussehen (U+2215, U+FF0F, U+29F8, U+2044, U+FE68 …), sind kein gültiger Name.</summary>
        [Fact]
        public void Check_LookalikeSeparators_Invalid()
        {
            foreach (char c in new[] { '\u2215', '\uFF0F', '\u29F8', '\u2044', '\uFE68', '\uFF3C', '\u2216' })
            {
                var rows = new[] { Row("a.pdf", "Rechnungen" + c + "2024"), Row("b.pdf", "Akten", "x" + c + "y.pdf") };
                FolderOrganizer.Check(rows, true, Fs, Nothing());
                Assert.All(rows, r => Assert.Equal(OrganizeState.Invalid, r.State));
                Assert.Equal("Der Name enthält ein Zeichen, das wie ein Schrägstrich aussieht.", rows[0].Message);
            }
        }

        /// <summary>Review M2: „Ä“ als ein Zeichen (NFC) und als „A“ mit Trema (NFD) gelten als derselbe Name – doppelt, vorhanden, gleicher Ordner.</summary>
        [Fact]
        public void Check_NfcNfdLookalikes_Collide()
        {
            const string Nfc = "\u00C4rger", Nfd = "A\u0308rger";
            var dup = new[] { Row("a.pdf", "Akten", Nfc + ".pdf"), Row("b.pdf", "Akten", Nfd + ".pdf") };
            FolderOrganizer.Check(dup, true, Fs, Nothing());
            Assert.All(dup, r => Assert.Equal(OrganizeState.Duplicate, r.State));

            // vorhandener Ordner in NFD: der Vorschlag in NFC landet darin (Schreibweise wie vorhanden), eine NFD-Datei dort ist „vorhanden“
            var fs = new FakeFileSystem().AddDir(Root, FakeFileSystem.Dir(Nfd)).AddDir(Root + @"\" + Nfd, FakeFileSystem.File(Nfd + ".pdf"));
            ExistingNames ex = Existing(fs, Nfc);
            var rows = new[] { Row("c.pdf", Nfc), Row(Nfc + ".pdf", Nfc) };
            FolderOrganizer.Check(rows, false, Fs, ex);
            Assert.Equal(Nfd, rows[0].Folder);
            Assert.Equal(OrganizeState.Ok, rows[0].State);
            Assert.Equal(OrganizeState.Exists, rows[1].State);

            // zwei neue Ordner, die nur in der Normalform abweichen, werden einer
            var merge = new[] { Row("d.pdf", Nfc), Row("e.pdf", Nfd) };
            FolderOrganizer.Check(merge, false, Fs, Nothing());
            Assert.Equal(merge[0].Folder, merge[1].Folder);
        }

        /// <summary>Review M3: Parse verlangt das Vorhandene ausdrücklich – mit den gelesenen Namen fällt ein belegtes Ziel sofort auf.</summary>
        [Fact]
        public void Parse_WithExisting_MarksExists()
        {
            var fs = new FakeFileSystem().AddDir(Root, FakeFileSystem.Dir("Rechnungen")).AddDir(Root + @"\Rechnungen", FakeFileSystem.File("Rechnung R-1043.pdf"));
            OrganizeProposal? p = FolderOrganizer.Parse(Json(Answer(("Rechnung R-1043.pdf", "Rechnungen", ""))), Files, false, Fs, out string? problem,
                Existing(fs, "Rechnungen"));
            Assert.Null(problem);
            Assert.Equal(OrganizeState.Exists, p!.Rows[0].State);
        }

        /// <summary>Review M4: ein Dateiname mit einzelnem Ersatzzeichen bricht die Anfrage nicht ab; die Antwort findet die Datei trotzdem.</summary>
        [Fact]
        public void BuildRequest_LoneSurrogateName_NoThrow_FileStillFound()
        {
            var files = new[] { I("Scan\uD800.pdf"), I("b.pdf") };
            KiRequest req = FolderOrganizer.BuildRequest(files, ["Alt\uDC00"], OrganizeBy.Kind, "", allowRename: false);
            using JsonDocument d = JsonDocument.Parse(((KiText)req.Parts[0]).Text);
            Assert.Equal("Scan\uFFFD.pdf", d.RootElement.GetProperty("files")[0].GetProperty("name").GetString());
            Assert.Equal("Alt\uFFFD", d.RootElement.GetProperty("existingFolders")[0].GetString());

            OrganizeProposal? p = FolderOrganizer.Parse(Json(Answer(("Scan\uFFFD.pdf", "Scans", ""))), files, false, Fs, out string? problem,
                ExistingNames.Empty);
            Assert.Null(problem);
            Assert.Equal(("Scans", OrganizeState.Ok), (p!.Rows[0].Folder, p.Rows[0].State));
            Assert.Equal(0, p.UnknownFiles);
        }
    }
}
