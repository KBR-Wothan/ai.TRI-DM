using System;
using System.IO;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Die eine Ordnerprüfung des Belegeingangs (<see cref="ArchiveFolder.Resolve"/>), die Vorschlag (<see cref="ProposalCheck"/>) und Ablegen
    /// (<see cref="Filer"/>) gemeinsam benutzen – im Speicher (<see cref="TestArchive"/>): Wurzel X:\Archiv mit Haus\Strom, Privat, einer
    /// Verknüpfung, einem versteckten Ordner und einer Datei.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class ArchiveFolderTests
    {
        static readonly string Root = TestArchive.Root;
        static readonly char Sep = Path.DirectorySeparatorChar;

        public ArchiveFolderTests() => L.Init("de");

        static RecordingFs World()
        {
            RecordingFs fs = TestArchive.Fs([("Haus/Strom", "Stadtwerke - Abrechnung - 261204.pdf", null)], ["Privat/Steuer"]);
            fs.Inner.Add(Root, TestArchive.D("Verknüpft", link: true));
            fs.Inner.Add(Root, new FileEntry { Name = "Versteckt", Kind = EntryKind.Directory, IsHidden = true });
            fs.Inner.Add(Root, TestArchive.F("Notiz.txt"));
            return fs;
        }

        static string R(string rel) => rel.Replace('/', Sep);

        [Theory]
        [InlineData("Haus/Strom", "Existing", "Haus/Strom", null)]
        [InlineData(" Haus \\ Strom ", "Existing", "Haus/Strom", null)]
        [InlineData("Haus/Gas", "New", "Haus/Gas", null)]
        [InlineData("Neu/Tiefer", "TooDeep", "Neu/Tiefer", "Mehr als eine neue Ordnerebene")]
        [InlineData("", "Outside", "", "Ordner außerhalb des Archivs")]
        [InlineData("..", "Outside", "", "Ordner außerhalb des Archivs")]
        [InlineData("Haus/../Privat", "Outside", "", "Ordner außerhalb des Archivs")]
        [InlineData("Haus//Strom", "Outside", "", "Ordner außerhalb des Archivs")]
        [InlineData("/Haus", "Outside", "", "Ordner außerhalb des Archivs")]
        [InlineData("\\\\Server\\Freigabe", "Outside", "", "Ordner außerhalb des Archivs")]
        [InlineData("C:\\Haus", "Outside", "", "Ordner außerhalb des Archivs")]
        [InlineData("Verknüpft/Unten", "Outside", "", "Ordner außerhalb des Archivs")]
        [InlineData("Notiz.txt/Unten", "Unusable", "Notiz.txt/Unten", "Im Ordnerpfad liegt eine Datei statt eines Ordners")]
        [InlineData("Versteckt/Unten", "Excluded", "Versteckt/Unten", "Ordner ist vom Archiv ausgeschlossen")]
        [InlineData("$RECYCLE.BIN", "Excluded", "$RECYCLE.BIN", "Ordner ist vom Archiv ausgeschlossen")]
        public void Resolve_States(string text, string state, string rel, string? problem)
        {
            ResolvedFolder r = ArchiveFolder.Resolve(World(), Root, null, text, repair: false);

            Assert.Equal(Enum.Parse<FolderState>(state), r.State);
            Assert.Equal(R(rel), r.Rel);
            Assert.Equal(rel.Length == 0 ? "" : Path.Combine(Root, R(rel)), r.Full);
            Assert.Equal(problem == null ? null : L.T(problem), r.Problem);
            Assert.False(r.Repaired);
        }

        [Fact]
        public void Resolve_NoRoot_Outside()
        {
            ResolvedFolder r = ArchiveFolder.Resolve(World(), "", null, "Haus/Strom", repair: false);
            Assert.Equal((FolderState.Outside, L.T("Keine Archivwurzel eingestellt.")), (r.State, r.Problem));
        }

        /// <summary>Ausgeschlossene Teilbäume werden verglichen wie das Dateisystem (<see cref="IFileSystem.NameComparer"/>) – nie fest ohne Groß-/Kleinschreibung.</summary>
        [Fact]
        public void Resolve_Excluded_ComparedLikeFileSystem()
        {
            RecordingFs fs = World();
            string[] excluded = ["privat"];

            Assert.Equal(FolderState.Excluded, ArchiveFolder.Resolve(fs, Root, excluded, "Privat/Steuer", repair: false).State);
            Assert.Equal(FolderState.Excluded, ArchiveFolder.Resolve(fs, Root, ["Privat"], "Privat", repair: false).State);   // der Ordner selbst

            fs.Comparer = StringComparer.Ordinal;                                                                  // mit Groß-/Kleinschreibung
            Assert.Equal(FolderState.Existing, ArchiveFolder.Resolve(fs, Root, excluded, "Privat/Steuer", repair: false).State);
            Assert.Equal(FolderState.Excluded, ArchiveFolder.Resolve(fs, Root, ["Privat"], "Privat/Steuer", repair: false).State);
        }

        /// <summary>„Unterordner einschließen“ aus (<see cref="InboxJob.ExcludedFolderOnly"/>): nur der Ordner selbst ist ausgeschlossen, seine Unterordner nicht.</summary>
        [Fact]
        public void Resolve_ExcludedFolderOnly_LeavesSubfolders()
        {
            RecordingFs fs = World();
            string[] only = ["Privat"];
            Assert.Equal(FolderState.Excluded, ArchiveFolder.Resolve(fs, Root, null, "Privat", repair: false, folderOnly: only).State);
            Assert.Equal(FolderState.Existing, ArchiveFolder.Resolve(fs, Root, null, "Privat/Steuer", repair: false, folderOnly: only).State);
            Assert.True(ArchiveFolder.IsExcluded(["Privat"], [], StringComparer.Ordinal, only));
            Assert.False(ArchiveFolder.IsExcluded(["Privat", "Steuer"], [], StringComparer.Ordinal, only));
            Assert.False(ArchiveFolder.IsExcluded(["Haus"], null, StringComparer.Ordinal, only));
        }

        /// <summary>Ohne einzeln ausgeschlossene Ordner bleibt die Fassung der Einstellungen wie bisher (ältere Vorschläge gelten nicht als veraltet); mit ändert sie sich.</summary>
        [Fact]
        public void SettingsVersion_ExcludedFolderOnly()
        {
            var ki = new KiSettings();
            var job = new InboxJob { ArchiveRoot = Root, Excluded = ["_Bilder"] };
            string before = job.SettingsVersion(ki);
            Assert.Equal(before, job.Clone().SettingsVersion(ki));
            job.ExcludedFolderOnly = ["Privat"];
            Assert.NotEqual(before, job.SettingsVersion(ki));
        }

        [Fact]
        public void Resolve_NewName_CheckedLikeAnyName()
        {
            RecordingFs fs = World();
            fs.ValidateHook = n => n.Contains('*') ? "Zeichen * nicht erlaubt" : null;

            ResolvedFolder r = ArchiveFolder.Resolve(fs, Root, null, "Haus/G*s", repair: false);

            Assert.Equal((FolderState.Unusable, "Zeichen * nicht erlaubt"), (r.State, r.Problem));
            Assert.Equal(R("Haus/G*s"), r.Rel);
        }

        /// <summary>Für den Vorschlag der KI: Namen repariert (gemeldet), vorhandene Ebenen in der Schreibweise des Archivbestands.</summary>
        [Fact]
        public void Resolve_Repair_AndSpelling()
        {
            RecordingFs fs = World();

            ResolvedFolder r = ArchiveFolder.Resolve(fs, Root, null, "haus/Gas?", repair: true, (names, i) => i == 0 ? "Haus" : names[i]);

            Assert.Equal(FolderState.New, r.State);
            Assert.Equal(R("Haus/Gas_"), r.Rel);
            Assert.True(r.Repaired);
            Assert.False(ArchiveFolder.Resolve(fs, Root, null, "haus/Gas?", repair: false).Repaired);        // ohne Reparatur nie gemeldet
        }
    }
}
