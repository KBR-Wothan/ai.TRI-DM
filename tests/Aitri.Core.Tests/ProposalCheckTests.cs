using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Belegeingang, Prüfung eines Vorschlags (<see cref="ProposalCheck"/>, Konzept 5.5 Nr. 3 und 5.7): Ordner nur unter der Wurzel, nie in
    /// einem ausgeschlossenen Teilbaum, höchstens eine neue Ebene; Absender aus der Liste oder ausdrücklich neu; Name repariert, nie gekürzt;
    /// Kollisionen mit „ (2)“, „ (3)“ …, inhaltsgleiche Dateien erkannt, Cloud-Platzhalter nie gelesen; „sicher“ nur, wenn alles stimmt.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class ProposalCheckTests
    {
        static readonly string Root = TestArchive.Root;
        static readonly string TransferDir = Path.Combine(@"X:\", "Eingang", "Transfer");
        static readonly string TransferFile = Path.Combine(TransferDir, "Scan_0001.pdf");
        static readonly byte[] Scan = [1, 2, 3, 4, 5, 6, 7, 8];

        const string Strom = "Stadtwerke Musterstadt - Abrechnung Strom - 261204";

        public ProposalCheckTests() => L.Init("de");

        static string Rel(params string[] parts) => string.Join(Path.DirectorySeparatorChar, parts);

        static string Under(params string[] parts) => Path.Combine([Root, .. parts]);

        /// <summary>Dateisystem mit Inhalten: reicht an den Archivbaum durch, liefert Inhalte zum Lesen und merkt sich, was gelesen wurde.</summary>
        sealed class ArchiveFs(RecordingFs inner) : IFileSystem
        {
            public RecordingFs Tree { get; } = inner;
            public Dictionary<string, byte[]> Content { get; } = new(StringComparer.OrdinalIgnoreCase);
            public List<string> Reads { get; } = new();

            public void AddFile(string dir, string name, byte[] content, bool placeholder = false)
            {
                Tree.Inner.Add(dir, new FileEntry { Name = name, Kind = EntryKind.File, Size = content.Length, IsCloudPlaceholder = placeholder });
                Content[Path.Combine(dir, name)] = content;
            }

            public Stream OpenRead(string path)
            {
                lock (Reads) Reads.Add(path);
                return Content.TryGetValue(path, out byte[]? b) ? new MemoryStream(b, false) : throw new FsException(FsError.NotFound, path, "fehlt");
            }

            public StringComparer NameComparer => Tree.NameComparer;
            public IEnumerable<FileEntry> Enumerate(string dir, CancellationToken ct) => Tree.Enumerate(dir, ct);
            public FileEntry? Stat(string path) => Tree.Stat(path);
            public bool IsNetwork(string path) => false;
            public void CreateDirectory(string path) => throw new NotSupportedException();
            public void CreateFile(string path) => throw new NotSupportedException();
            public void Rename(string from, string to, bool replace, bool durable = false) => throw new NotSupportedException();
            public bool IsSameFile(string a, string b) => Tree.IsSameFile(a, b);
            public void DeleteFile(string path) => throw new NotSupportedException();
            public void DeleteEmptyDirectory(string path) => throw new NotSupportedException();
            public Stream Create(string path, bool overwrite) => throw new NotSupportedException();
            public void SetMetadata(string path, DateTime modifiedUtc, DateTime createdUtc, FileAttributes? attributes) => throw new NotSupportedException();
            public long FreeSpace(string dir) => -1;
            public bool IsInUse(string path) => false;
            public bool SameVolume(string a, string b) => true;
            public IReadOnlyList<DriveEntry> Drives() => [];
            public string? ValidateName(string name) => null;
        }

        /// <summary>Das Testarchiv: Ordner Haus\Energie\Strom, Steuern\Grundsteuer, Versicherung, Intern\Personal; der Scan liegt im Transfer.</summary>
        sealed class World
        {
            public ArchiveFs Fs { get; }
            public ArchiveIndex Index { get; }
            public InboxJob Job { get; } = new() { Name = "Belege", InputDir = Path.Combine(@"X:\", "Eingang"), ArchiveRoot = Root };
            public SenderList Senders { get; } = new();

            public World(IReadOnlyList<string>? excluded = null)
            {
                RecordingFs tree = TestArchive.Fs(
                [
                    ("Haus/Energie/Strom", "Stadtwerke Musterstadt - Abrechnung Strom - 251204.pdf", null),
                    ("Steuern/Grundsteuer", "FA Musterstadt - Bescheid Grundsteuer - 230101.pdf", null),
                    ("Intern/Personal", "Arbeitgeber - Lohnabrechnung - 250131.pdf", null),
                ], ["Versicherung", "Intern"]);
                tree.Inner.AddDir(TransferDir);
                Fs = new ArchiveFs(tree);
                Fs.AddFile(TransferDir, "Scan_0001.pdf", Scan);
                Index = ArchiveIndex.BuildAsync(Fs, Root, excluded ?? [], TestArchive.Template, null, null, CancellationToken.None).GetAwaiter().GetResult();
                if (excluded != null) Job.Excluded.AddRange(excluded);
                Senders.Add("Stadtwerke Musterstadt GmbH", "Stadtwerke Musterstadt");
                Senders.Add("Finanzamt Musterstadt", "FA Musterstadt");
            }

            public CheckedProposal Check(NamingFields f, IReadOnlyList<Example>? examples = null)
                => ProposalCheck.Check(f, Job, Senders, Index, examples ?? Examples, Fs, TransferFile);

            public CheckedProposal Recheck(Proposal edited) => ProposalCheck.Recheck(edited, Job, Senders, Index, Fs, TransferFile);
        }

        static readonly Example[] Examples = [new("Stadtwerke Musterstadt - Abrechnung Strom - 251204", Rel("Haus", "Energie", "Strom"), false)];

        static Dictionary<string, Certainty> Sure(Certainty c = Certainty.High)
            => new[] { "absender", "betreff", "datum", "person", "objekt", "nummer", "ordner" }.ToDictionary(k => k, _ => c);

        static NamingFields Fields(string? sender = "Stadtwerke Musterstadt", string? newLong = null, string? subject = "Abrechnung Strom",
            string? date = "2026-12-04", string precision = "full", string? folder = @"Haus\Energie\Strom", Dictionary<string, Certainty>? certainty = null)
            => new(sender, newLong, subject, date, precision, null, null, null, certainty ?? Sure(), "Briefkopf der Stadtwerke, Abrechnungszeitraum 2026")
            { Folder = folder };

        static void AssertInvalid(CheckedProposal c, string problem)
        {
            Assert.True(c.Marks.HasFlag(Marks.Invalid), c.Marks.ToString());
            Assert.Contains(problem, c.Proposal.Problem);
            Assert.False(c.Proposal.Safe);
            Assert.Equal("", c.TargetPath);
        }

        [Fact]
        public void Safe_AllConditions_True()
        {
            var w = new World();
            CheckedProposal c = w.Check(Fields());
            Assert.Equal(Marks.None, c.Marks);
            Assert.True(c.Proposal.Safe);
            Assert.False(c.Proposal.NewFolder);
            Assert.Null(c.Proposal.Problem);
            Assert.Equal(Strom + ".pdf", c.Proposal.Name);
            Assert.Equal(Rel("Haus", "Energie", "Strom"), c.Proposal.Folder);
            Assert.Equal((c.Proposal.Name, c.Proposal.Folder), (c.Proposal.KiName, c.Proposal.KiFolder));
            Assert.Equal("Briefkopf der Stadtwerke, Abrechnungszeitraum 2026", c.Proposal.Reason);
            Assert.Equal(Under("Haus", "Energie", "Strom", Strom + ".pdf"), c.TargetPath);
            Assert.Null(c.Proposal.NewSenderLong);

            // Schreibweise des Ordners wie im Archiv; „/“ als Trenner wird verstanden
            c = w.Check(Fields(folder: "haus/energie/STROM"));
            Assert.True(c.Proposal.Safe);
            Assert.Equal(Rel("Haus", "Energie", "Strom"), c.Proposal.Folder);

            // Sicherheiten von Feldern, die die Vorlage nicht benutzt (die KI meldet leere Felder als „low“), zählen nicht
            Dictionary<string, Certainty> unused = Sure();
            unused["person"] = unused["objekt"] = unused["nummer"] = Certainty.Low;
            Assert.True(w.Check(Fields(certainty: unused)).Proposal.Safe);
        }

        /// <summary>
        /// Belegdaten (Stufe A): geprüft an den Vorschlag; was aufgeht, lässt „sicher“ stehen. Geht etwas nicht auf (oder waren sie unbrauchbar):
        /// Marke „Belegdaten prüfen“, nie sicher. Die Felder der KI werden nicht verändert; eine von Hand geänderte Zeile behält sie.
        /// </summary>
        [Fact]
        public void Data_CheckedAttached_ImplausibleOrBrokenNeverSafe()
        {
            var w = new World();
            static DocData Invoice(string gross) => new()
            {
                Type = "rechnung",
                Fields = [new DocField { Name = "netto", Value = "100.00", Certainty = Certainty.High }, new DocField { Name = "ust", Value = "19.00", Certainty = Certainty.High },
                    new DocField { Name = "brutto", Value = gross, Certainty = Certainty.High }],
            };

            DocData ok = Invoice("119.00");
            CheckedProposal c = w.Check(Fields() with { Data = ok });
            Assert.True(c.Proposal.Safe);
            Assert.Equal(Marks.None, c.Marks);
            Assert.Equal("119.00", c.Proposal.Data!.Value("brutto"));
            Assert.NotSame(ok, c.Proposal.Data);

            c = w.Check(Fields() with { Data = Invoice("129.00") });
            Assert.False(c.Proposal.Safe);
            Assert.Equal(Marks.DataCheck, c.Marks);
            Assert.True(c.Proposal.Data!.NeedsReview);

            c = w.Check(Fields() with { DataProblem = "Belegdaten unbrauchbar: x" });
            Assert.False(c.Proposal.Safe);
            Assert.Equal(Marks.DataCheck, c.Marks);
            Assert.Equal("Belegdaten unbrauchbar: x", c.Proposal.DataProblem);

            // von Hand geändert: Belegdaten bleiben und werden neu geprüft
            Proposal edited = w.Check(Fields() with { Data = Invoice("129.00") }).Proposal.Copy();
            edited.Name = "Stadtwerke Musterstadt - Abrechnung - 260101.pdf";
            CheckedProposal r = w.Recheck(edited);
            Assert.Equal("129.00", r.Proposal.Data!.Value("brutto"));
            Assert.True((r.Marks & Marks.DataCheck) != 0);
        }

        [Theory]
        [InlineData("neuer Absender")]
        [InlineData("kein Absender")]
        [InlineData("nur Jahr")]
        [InlineData("kein Datum")]
        [InlineData("neuer Ordner")]
        [InlineData("Betreff unsicher")]
        [InlineData("Ordner unsicher")]
        [InlineData("Absender unsicher")]
        [InlineData("benutztes Feld unsicher")]
        [InlineData("kein Beispiel")]
        [InlineData("Beispiel anderer Ordner")]
        [InlineData("Beispiel anderer Absender")]
        [InlineData("Kollision")]
        [InlineData("zu lang")]
        [InlineData("Pfad zu lang")]
        [InlineData("schon im Archiv")]
        public void Safe_EachConditionAlone_False(string condition)
        {
            var w = new World();
            NamingFields f = Fields();
            IReadOnlyList<Example> examples = Examples;
            Dictionary<string, Certainty> sure = Sure();
            switch (condition)
            {
                case "neuer Absender": f = Fields(sender: "Neue Versicherung", newLong: "Neue Versicherung AG"); break;
                case "kein Absender": f = Fields(sender: null); break;
                case "nur Jahr": f = Fields(date: "2026", precision: "year"); break;
                case "kein Datum": f = Fields(date: null, precision: "unknown"); break;
                case "neuer Ordner": f = Fields(folder: @"Haus\Energie\Strom\2026"); break;
                case "Betreff unsicher": sure["betreff"] = Certainty.Medium; f = Fields(certainty: sure); break;
                case "Ordner unsicher": sure["ordner"] = Certainty.Low; f = Fields(certainty: sure); break;
                case "Absender unsicher": sure["absender"] = Certainty.Medium; f = Fields(certainty: sure); break;
                case "benutztes Feld unsicher":
                    w.Job.Naming.Template = "{Absender} - {Betreff} - {Nummer} - {Datum:yyMMdd}";
                    sure["nummer"] = Certainty.Medium;
                    f = Fields(certainty: sure) with { Number = "SW0012345678" };
                    break;
                case "kein Beispiel": examples = []; break;
                case "Beispiel anderer Ordner": examples = [new(Examples[0].Name, Rel("Haus", "Energie"), false)]; break;
                case "Beispiel anderer Absender": examples = [new("FA Musterstadt - Bescheid - 251204", Rel("Haus", "Energie", "Strom"), false)]; break;
                case "Kollision": w.Fs.AddFile(Under("Haus", "Energie", "Strom"), Strom + ".pdf", [9, 9, 9]); break;
                case "zu lang": w.Job.Naming.MaxNameLength = 30; break;
                case "Pfad zu lang": w.Job.MaxPathLength = 60; break;
                case "schon im Archiv": w.Fs.AddFile(Under("Haus", "Energie", "Strom"), Strom + ".pdf", Scan); break;
                default: throw new ArgumentException(condition);
            }
            // vorher sicher, jetzt nicht – und genau diese eine Bedingung ist anders
            Assert.True(new World().Check(Fields()).Proposal.Safe);
            CheckedProposal c = w.Check(f, examples);
            Assert.False(c.Proposal.Safe, condition);
        }

        /// <summary>
        /// Stammt der Archivbestand (und damit die Beispiele) noch von einer anderen Wurzel – etwa gleich nach dem Umstellen der Wurzel, während
        /// neu eingelesen wird –, ist kein Vorschlag „sicher“, auch wenn unter der neuen Wurzel alles passt.
        /// </summary>
        [Fact]
        public void Safe_IndexOfOtherRoot_False()
        {
            var w = new World();
            string other = Path.Combine(@"X:\", "Anderes");
            w.Fs.Tree.Inner.AddDir(other, TestArchive.D("Haus"));
            w.Fs.Tree.Inner.AddDir(Path.Combine(other, "Haus"), TestArchive.D("Energie"));
            w.Fs.Tree.Inner.AddDir(Path.Combine(other, "Haus", "Energie"), TestArchive.D("Strom"));
            w.Fs.Tree.Inner.AddDir(Path.Combine(other, "Haus", "Energie", "Strom"));
            w.Job.ArchiveRoot = other;

            CheckedProposal c = w.Check(Fields());
            Assert.Equal(Marks.None, c.Marks);
            Assert.Equal(Path.Combine(other, "Haus", "Energie", "Strom", Strom + ".pdf"), c.TargetPath);
            Assert.False(c.Proposal.Safe);
        }

        [Theory]
        [InlineData(@"..\Fremd")]
        [InlineData(@"Haus\..\..\Fremd")]
        [InlineData(@"Haus\..\Steuern")]
        [InlineData(@"\Haus")]
        [InlineData(@"/Haus")]
        [InlineData(@"X:\Archiv\Haus")]
        [InlineData(@"C:Haus")]
        [InlineData(@"\\server\freigabe\Haus")]
        [InlineData(@"Haus\\Energie")]
        [InlineData(@"Haus\.\Energie")]
        [InlineData(@"Haus\...\Energie")]
        [InlineData("Haus\u0001Energie")]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData(null)]
        public void Check_FolderOutsideRoot_DotDot_Absolute_Drive_Invalid(string? folder)
        {
            var w = new World();
            CheckedProposal c = w.Check(Fields(folder: folder));
            AssertInvalid(c, "Ordner außerhalb des Archivs");
            Assert.False(c.Proposal.NewFolder);
            Assert.False(c.Marks.HasFlag(Marks.NewFolder));
            Assert.Equal("", c.Proposal.Folder);   // nichts, was ein späterer Schritt als Ziel benutzen könnte
        }

        /// <summary>
        /// Eine Verknüpfung (Junction) im Archiv kann hinausführen, ein versteckter oder Systemordner gehört nicht zum Archiv, eine Datei ist
        /// kein Ordner – nie ein Ziel, auch nicht als neue Ebene.
        /// </summary>
        [Fact]
        public void Check_LinkHiddenOrFileInPath_Invalid()
        {
            var w = new World();
            w.Fs.Tree.Inner.Add(Root, TestArchive.D("Verknuepfung", link: true));
            w.Fs.Tree.Inner.Add(Root, new FileEntry { Name = "Versteckt", Kind = EntryKind.Directory, IsHidden = true });

            AssertInvalid(w.Check(Fields(folder: "Verknuepfung")), "Ordner außerhalb des Archivs");
            AssertInvalid(w.Check(Fields(folder: @"Verknuepfung\Neu")), "Ordner außerhalb des Archivs");
            AssertInvalid(w.Check(Fields(folder: "Versteckt")), "ausgeschlossen");
            AssertInvalid(w.Check(Fields(folder: @"Versteckt\Neu")), "ausgeschlossen");
            AssertInvalid(w.Check(Fields(folder: "$RECYCLE.BIN")), "ausgeschlossen");   // auch neu nie
            AssertInvalid(w.Check(Fields(folder: @"Haus\Energie\Strom\Stadtwerke Musterstadt - Abrechnung Strom - 251204.pdf")), "eine Datei statt eines Ordners");
        }

        [Fact]
        public void Check_Excluded_Invalid()
        {
            var w = new World(["Intern/Personal"]);
            AssertInvalid(w.Check(Fields(folder: @"Intern\Personal")), "ausgeschlossen");
            AssertInvalid(w.Check(Fields(folder: @"intern\PERSONAL\Befunde")), "ausgeschlossen");
            AssertInvalid(w.Check(Fields(folder: "Intern/Personal/Alt/Tief")), "ausgeschlossen");

            // daneben und darüber: erlaubt
            CheckedProposal c = w.Check(Fields(folder: "Intern"));
            Assert.Equal(Marks.None, c.Marks & Marks.Invalid);
            Assert.Equal(Under("Intern", Strom + ".pdf"), c.TargetPath);
            c = w.Check(Fields(folder: @"Intern\Personalakten"));
            Assert.Equal(Marks.NewFolder, c.Marks & (Marks.Invalid | Marks.NewFolder));
        }

        [Fact]
        public void Check_OneNewLevel_NewFolder_TwoInvalid()
        {
            var w = new World();
            CheckedProposal c = w.Check(Fields(folder: @"Versicherung\Neue Versicherung"));
            Assert.Equal(Marks.NewFolder, c.Marks);
            Assert.True(c.Proposal.NewFolder);
            Assert.False(c.Proposal.Safe);
            Assert.Equal(Rel("Versicherung", "Neue Versicherung"), c.Proposal.Folder);
            Assert.Equal(Under("Versicherung", "Neue Versicherung", Strom + ".pdf"), c.TargetPath);

            // eine neue Ebene direkt unter der Wurzel
            c = w.Check(Fields(folder: "Fahrzeuge"));
            Assert.Equal(Marks.NewFolder, c.Marks);
            Assert.Equal(Under("Fahrzeuge", Strom + ".pdf"), c.TargetPath);

            // der Name des neuen Ordners wird repariert
            c = w.Check(Fields(folder: @"Versicherung\Kfz <Auto>?"));
            Assert.Equal(Marks.NewFolder | Marks.CharsReplaced, c.Marks);
            Assert.Equal(Rel("Versicherung", "Kfz (Auto)_"), c.Proposal.Folder);

            // zwei neue Ebenen: ungültig
            c = w.Check(Fields(folder: @"Versicherung\Neu\Tiefer"));
            AssertInvalid(c, "Mehr als eine neue Ordnerebene");
            Assert.False(c.Proposal.NewFolder);
            AssertInvalid(w.Check(Fields(folder: @"Fahrzeuge\Kfz")), "Mehr als eine neue Ordnerebene");
        }

        [Fact]
        public void Check_UnknownSenderNotNew_Invalid()
        {
            var w = new World();
            CheckedProposal c = w.Check(Fields(sender: "Unbekannt GmbH"));
            AssertInvalid(c, "Unbekannter Absender ohne Neu-Markierung");
            Assert.False(c.Marks.HasFlag(Marks.NewSender));
            Assert.Null(c.Proposal.NewSenderLong);

            // als neu gemeldet: Markierung, Lang- und Kurzform im Vorschlag
            c = w.Check(Fields(sender: "Neue Versicherung", newLong: "Neue Versicherung AG"));
            Assert.Equal(Marks.NewSender, c.Marks);
            Assert.Equal(("Neue Versicherung AG", "Neue Versicherung"), (c.Proposal.NewSenderLong, c.Proposal.NewSenderShort));
            Assert.StartsWith("Neue Versicherung - ", c.Proposal.Name);

            // kein Absender erkannt: nicht ungültig, aber nie sicher
            c = w.Check(Fields(sender: null));
            Assert.Equal(Marks.None, c.Marks);
            Assert.False(c.Proposal.Safe);
            Assert.Equal("Abrechnung Strom - 261204.pdf", c.Proposal.Name);
        }

        [Fact]
        public void Check_LongFormSender_MappedToShort()
        {
            var w = new World();
            // die KI schreibt die Langform
            CheckedProposal c = w.Check(Fields(sender: "Stadtwerke Musterstadt GmbH"));
            Assert.Equal(Strom + ".pdf", c.Proposal.Name);
            Assert.Equal(Marks.None, c.Marks);
            Assert.True(c.Proposal.Safe);
            // … oder meldet einen „neuen“ Absender, dessen Langform schon in der Liste steht
            c = w.Check(Fields(sender: "SWM", newLong: "Stadtwerke Musterstadt GmbH"));
            Assert.Equal(Strom + ".pdf", c.Proposal.Name);
            Assert.Equal(Marks.None, c.Marks);
            Assert.Null(c.Proposal.NewSenderLong);
            Assert.True(c.Proposal.Safe);
        }

        [Fact]
        public void Check_TooLong_MarkedNotShortened()
        {
            var w = new World();
            w.Job.Naming.MaxNameLength = 30;
            CheckedProposal c = w.Check(Fields());
            Assert.Equal(Marks.TooLong, c.Marks);
            Assert.Equal(Strom + ".pdf", c.Proposal.Name);   // nie gekürzt
            Assert.Equal(Under("Haus", "Energie", "Strom", Strom + ".pdf"), c.TargetPath);
            Assert.False(c.Proposal.Safe);
            Assert.Null(c.Proposal.Problem);
        }

        [Fact]
        public void Check_PathTooLong()
        {
            var w = new World();
            string target = Under("Haus", "Energie", "Strom", Strom + ".pdf");
            w.Job.MaxPathLength = target.Length;
            Assert.Equal(Marks.None, w.Check(Fields()).Marks);
            w.Job.MaxPathLength = target.Length - 1;
            CheckedProposal c = w.Check(Fields());
            Assert.Equal(Marks.PathTooLong, c.Marks);
            Assert.Equal(target, c.TargetPath);
            Assert.False(c.Proposal.Safe);
        }

        [Fact]
        public void Check_Collision_Suffix2Then3()
        {
            var w = new World();
            string dir = Under("Haus", "Energie", "Strom");
            w.Fs.AddFile(dir, Strom + ".pdf", [9, 9, 9, 9, 9, 9, 9, 9]);   // gleich groß, anderer Inhalt
            CheckedProposal c = w.Check(Fields());
            Assert.Equal(Marks.Collision, c.Marks);
            Assert.Equal(Strom + " (2).pdf", c.Proposal.Name);
            Assert.Equal(Path.Combine(dir, Strom + " (2).pdf"), c.TargetPath);
            Assert.False(c.Proposal.Safe);

            w.Fs.AddFile(dir, Strom + " (2).pdf", [7]);
            c = w.Check(Fields());
            Assert.Equal(Marks.Collision, c.Marks);
            Assert.Equal(Strom + " (3).pdf", c.Proposal.Name);
            Assert.Equal(Path.Combine(dir, Strom + " (3).pdf"), c.TargetPath);

            // ein Ordner gleichen Namens belegt den Namen ebenso
            var v = new World();
            v.Fs.Tree.Inner.Add(dir, TestArchive.D(Strom + ".pdf"));
            Assert.Equal(Strom + " (2).pdf", v.Check(Fields()).Proposal.Name);
        }

        [Fact]
        public void Check_Identical_AlreadyInArchive()
        {
            var w = new World();
            string dir = Under("Haus", "Energie", "Strom");
            w.Fs.AddFile(dir, Strom + ".pdf", (byte[])Scan.Clone());
            CheckedProposal c = w.Check(Fields());
            Assert.Equal(Marks.AlreadyInArchive, c.Marks);
            Assert.Equal(Strom + ".pdf", c.Proposal.Name);
            Assert.Equal(Path.Combine(dir, Strom + ".pdf"), c.TargetPath);
            Assert.False(c.Proposal.Safe);

            // liegt die gleiche Datei schon unter „ (2)“: auch erkannt, keine dritte Kopie
            var v = new World();
            v.Fs.AddFile(dir, Strom + ".pdf", [9, 9, 9, 9, 9, 9, 9, 9]);
            v.Fs.AddFile(dir, Strom + " (2).pdf", (byte[])Scan.Clone());
            c = v.Check(Fields());
            Assert.Equal(Marks.AlreadyInArchive, c.Marks);
            Assert.Equal(Path.Combine(dir, Strom + " (2).pdf"), c.TargetPath);
        }

        [Fact]
        public void Check_Placeholder_NotRead_Suffix2()
        {
            var w = new World();
            string dir = Under("Haus", "Energie", "Strom");
            w.Fs.AddFile(dir, Strom + ".pdf", (byte[])Scan.Clone(), placeholder: true);   // gleicher Inhalt – wird aber nie gelesen
            CheckedProposal c = w.Check(Fields());
            Assert.Equal(Marks.Collision, c.Marks);
            Assert.Equal(Strom + " (2).pdf", c.Proposal.Name);
            Assert.DoesNotContain(Path.Combine(dir, Strom + ".pdf"), w.Fs.Reads, StringComparer.OrdinalIgnoreCase);
        }

        [Fact]
        public void Check_InvalidChars_Repaired()
        {
            var w = new World();
            CheckedProposal c = w.Check(Fields(subject: "Abrechnung: Strom?"));
            Assert.Equal(Marks.CharsReplaced, c.Marks);
            Assert.Equal("Stadtwerke Musterstadt - Abrechnung- Strom_ - 261204.pdf", c.Proposal.Name);
            Assert.Equal(c.Proposal.Name, c.Proposal.KiName);
            Assert.True(c.Proposal.Safe);   // reparierte Zeichen schließen „sicher“ nicht aus
        }

        /// <summary>Eine Vorlage, die sich nicht auswerten lässt, macht den Vorschlag ungültig, statt die Prüfung abzubrechen.</summary>
        [Fact]
        public void Check_BrokenTemplate_Invalid()
        {
            var w = new World();
            w.Job.Naming.Template = "{Absender} - {Unbekannt}";
            CheckedProposal c = w.Check(Fields());
            Assert.True(c.Marks.HasFlag(Marks.Invalid));
            Assert.False(c.Proposal.Safe);
            Assert.Equal("", c.TargetPath);
        }

        [Fact]
        public void Recheck_ManualEdit_MarksButNeverSafe()
        {
            var w = new World();
            CheckedProposal first = w.Check(Fields());
            Assert.True(first.Proposal.Safe);

            // unverändert neu geprüft: gleiche Marken, aber von Hand geprüfte Zeilen sind nie „sicher“
            CheckedProposal c = w.Recheck(first.Proposal);
            Assert.Equal(Marks.None, c.Marks);
            Assert.False(c.Proposal.Safe);
            Assert.Equal(first.TargetPath, c.TargetPath);
            Assert.Equal((first.Proposal.KiName, first.Proposal.KiFolder, first.Proposal.Reason), (c.Proposal.KiName, c.Proposal.KiFolder, c.Proposal.Reason));

            // neuer Ordner, nur das Jahr, ein unzulässiges Zeichen
            Proposal edited = Copy(first.Proposal);
            edited.Name = "Stadtwerke Musterstadt - Abrechnung Strom? - 2026.pdf";
            edited.Folder = @"Haus\Energie\Strom\2026";
            c = w.Recheck(edited);
            Assert.Equal(Marks.NewFolder | Marks.DateYearOnly | Marks.CharsReplaced, c.Marks);
            Assert.Equal("Stadtwerke Musterstadt - Abrechnung Strom_ - 2026.pdf", c.Proposal.Name);
            Assert.True(c.Proposal.NewFolder);
            Assert.False(c.Proposal.Safe);

            // ohne Endung: die des Scans; ohne Datum: „Datum fehlt“
            edited = Copy(first.Proposal);
            edited.Name = "FA Musterstadt - Bescheid";
            edited.Folder = "Steuern/Grundsteuer";
            c = w.Recheck(edited);
            Assert.Equal(Marks.DateMissing, c.Marks);
            Assert.Equal("FA Musterstadt - Bescheid.pdf", c.Proposal.Name);
            Assert.Equal(Under("Steuern", "Grundsteuer", "FA Musterstadt - Bescheid.pdf"), c.TargetPath);

            // Absender aus dem Namen, nicht in der Liste: neu (übernommen erst mit der Freigabe, R27); Ordner außerhalb → ungültig
            edited = Copy(first.Proposal);
            edited.Name = "Unbekannt - Brief - 261204.pdf";
            c = w.Recheck(edited);
            Assert.Equal(Marks.NewSender, c.Marks);
            Assert.Equal(("Unbekannt", "Unbekannt"), (c.Proposal.NewSenderLong, c.Proposal.NewSenderShort));
            Assert.Equal(Under("Haus", "Energie", "Strom", "Unbekannt - Brief - 261204.pdf"), c.TargetPath);
            Assert.False(c.Proposal.Safe);
            // die Langform eines Absenders aus der Liste im Namen: wie bisher aus der Liste, nicht neu
            edited.Name = "Stadtwerke Musterstadt GmbH - Abrechnung - 261204.pdf";
            c = w.Recheck(edited);
            Assert.Equal(Marks.None, c.Marks);
            Assert.Null(c.Proposal.NewSenderLong);
            edited = Copy(first.Proposal);
            edited.Folder = @"..\Fremd";
            AssertInvalid(w.Recheck(edited), "Ordner außerhalb des Archivs");

            // Kollision auch beim Nachprüfen
            w.Fs.AddFile(Under("Haus", "Energie", "Strom"), Strom + ".pdf", [9]);
            c = w.Recheck(first.Proposal);
            Assert.Equal(Marks.Collision, c.Marks);
            Assert.Equal(Strom + " (2).pdf", c.Proposal.Name);
        }

        /// <summary>Ein neuer Absender bleibt beim Nachprüfen neu, solange der Name ihn noch trägt; sonst fällt er weg.</summary>
        [Fact]
        public void Recheck_NewSender_KeptOnlyWhileInName()
        {
            var w = new World();
            CheckedProposal first = w.Check(Fields(sender: "Neue Versicherung", newLong: "Neue Versicherung AG", folder: "Versicherung"));
            Assert.Equal(Marks.NewSender, first.Marks);

            CheckedProposal c = w.Recheck(first.Proposal);
            Assert.Equal(Marks.NewSender, c.Marks);
            Assert.Equal(("Neue Versicherung AG", "Neue Versicherung"), (c.Proposal.NewSenderLong, c.Proposal.NewSenderShort));

            Proposal edited = Copy(first.Proposal);
            edited.Name = "FA Musterstadt - Bescheid - 261204.pdf";
            c = w.Recheck(edited);
            Assert.Equal(Marks.None, c.Marks);
            Assert.Null(c.Proposal.NewSenderLong);
            Assert.Null(c.Proposal.NewSenderShort);
        }

        /// <summary>
        /// Die Kurzform eines neuen Absenders der KI von Hand korrigiert: weiter neu, mit der korrigierten Kurzform und der Langform der KI
        /// (R27) – gültig, mit Ziel, nie sicher.
        /// </summary>
        [Fact]
        public void Recheck_NewSenderShortFormCorrected_NewSenderWithCorrectedShort()
        {
            var w = new World();
            CheckedProposal first = w.Check(Fields(sender: "Neue Versicherung", newLong: "Neue Versicherung AG", folder: "Versicherung"));
            Proposal edited = Copy(first.Proposal);
            edited.Name = "NV Versicherung - Abrechnung Strom - 261204.pdf";

            CheckedProposal c = w.Recheck(edited);
            Assert.Equal(Marks.NewSender, c.Marks);
            Assert.Equal(("Neue Versicherung AG", "NV Versicherung"), (c.Proposal.NewSenderLong, c.Proposal.NewSenderShort));
            Assert.Equal(Under("Versicherung", "NV Versicherung - Abrechnung Strom - 261204.pdf"), c.TargetPath);
            Assert.Null(c.Proposal.Problem);
            Assert.False(c.Proposal.Safe);
        }

        /// <summary>
        /// Ohne KI (kein Schlüssel, kein Netz, Limit – Konzept 5.9) von Hand benannt, mit einem Absender, den die Liste noch nicht kennt: neuer
        /// Absender (Lang- = Kurzform), gültiges Ziel, nie sicher – die Zeile lässt sich freigeben (R27).
        /// </summary>
        [Fact]
        public void Recheck_HandNamedWithoutKi_NewSender_ValidTarget()
        {
            var w = new World();
            var manual = new Proposal { Name = "Neue Versicherung - Versicherungsschein - 261201", Folder = "Versicherung" };

            CheckedProposal c = w.Recheck(manual);
            Assert.Equal(Marks.NewSender, c.Marks);
            Assert.Equal(("Neue Versicherung", "Neue Versicherung"), (c.Proposal.NewSenderLong, c.Proposal.NewSenderShort));
            Assert.Equal("Neue Versicherung - Versicherungsschein - 261201.pdf", c.Proposal.Name);
            Assert.Equal(Under("Versicherung", "Neue Versicherung - Versicherungsschein - 261201.pdf"), c.TargetPath);
            Assert.Null(c.Proposal.Problem);
            Assert.False(c.Proposal.Safe);
            Assert.Equal(("", "", ""), (c.Proposal.KiName, c.Proposal.KiFolder, c.Proposal.Reason));

            // ein Absendertext, den die Absenderliste nicht aufnehmen kann („=“ trennt dort Lang- und Kurzform): ungültig mit ihrem Grund
            manual.Name = "A=B - Brief - 261201";
            CheckedProposal bad = w.Recheck(manual);
            Assert.True(bad.Marks.HasFlag(Marks.Invalid));
            Assert.Contains("=", bad.Proposal.Problem);
            Assert.Equal("", bad.TargetPath);
        }

        /// <summary>„Alle Sicherheiten hoch“ gilt nur für die Felder, die die Vorlage benutzt, und den Ordner (R25).</summary>
        [Fact]
        public void Safe_CertaintyOnlyForTemplateFields()
        {
            var w = new World();
            w.Job.Naming.Template = "{Absender} - {Datum:yyMMdd}";
            Dictionary<string, Certainty> sure = Sure();
            sure["betreff"] = Certainty.Low;
            CheckedProposal c = w.Check(Fields(certainty: sure));
            Assert.Equal("Stadtwerke Musterstadt - 261204.pdf", c.Proposal.Name);
            Assert.Equal(Marks.None, c.Marks);
            Assert.True(c.Proposal.Safe);

            // mit {Betreff} in der Vorlage zählt der Betreff wieder
            w.Job.Naming.Template = TestArchive.Template;
            Assert.False(w.Check(Fields(certainty: sure)).Proposal.Safe);
            // der Ordner zählt immer
            sure = Sure();
            sure["ordner"] = Certainty.Medium;
            w.Job.Naming.Template = "{Absender} - {Datum:yyMMdd}";
            Assert.False(w.Check(Fields(certainty: sure)).Proposal.Safe);
        }

        static Proposal Copy(Proposal p) => new()
        {
            Name = p.Name, Folder = p.Folder, KiName = p.KiName, KiFolder = p.KiFolder, Reason = p.Reason,
            NewSenderLong = p.NewSenderLong, NewSenderShort = p.NewSenderShort, Problem = p.Problem, Safe = p.Safe, NewFolder = p.NewFolder,
        };
    }
}
