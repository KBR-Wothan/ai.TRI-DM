using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Wo restic die Quellen eines Stands ablegt (<see cref="SourceVolumes"/>, 0.8.1: eine Regel für Wiederherstellen, Dialog und Notfallblatt):
    /// Laufwerk bzw. Freigabe als oberster Eintrag, Pfade mit "\\?\" davor wie ohne.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public sealed class SourceVolumesTests
    {
        public SourceVolumesTests() => L.Init("de");

        [Fact]
        public void Locate_DriveAndShare()
        {
            SourceVolume c = SourceVolumes.Locate(@"c:\Daten\Docs\");
            Assert.Equal(("/C", "C", "/Daten/Docs", "C:"), (c.Subtree, c.Folder, c.Rel, c.Shown));
            Assert.False(c.IsShare);
            SourceVolume root = SourceVolumes.Locate(@"E:\");
            Assert.Equal(("/E", ""), (root.Subtree, root.Rel));

            SourceVolume s = SourceVolumes.Locate(@"\\server\share\Fotos\2020");
            Assert.Equal((@"/\\server\share", @"server\share", "/Fotos/2020", @"\\server\share"), (s.Subtree, s.Folder, s.Rel, s.Shown));
            Assert.True(s.IsShare);
            Assert.Equal("", SourceVolumes.Locate(@"\\server\share").Rel);
        }

        /// <summary>Schlussprüfung A-M6: "\\?\C:\…" und "\\?\UNC\server\share\…" (von Hand in der Job-Datei) sind kein Server „?“.</summary>
        [Fact]
        public void Locate_ExtendedLengthPrefix_Ignored()
        {
            Assert.Equal(SourceVolumes.Locate(@"C:\Daten"), SourceVolumes.Locate(@"\\?\C:\Daten"));
            Assert.Equal(SourceVolumes.Locate(@"\\server\share\Fotos"), SourceVolumes.Locate(@"\\?\UNC\server\share\Fotos"));
            Assert.Equal(SourceVolumes.Locate(@"\\server\share\Fotos"), SourceVolumes.Locate(@"\\?\unc\server\share\Fotos"));
            Assert.Throws<ArgumentException>(() => SourceVolumes.Locate(@"\\?\Volume{12345678-1234-1234-1234-123456789012}\Daten"));
            Assert.Throws<ArgumentException>(() => SourceVolumes.Locate(@"\\server"));
        }

        [Fact]
        public void Of_SourceOrder_OncePerVolume_InvalidSkipped()
        {
            var v = SourceVolumes.Of([@"D:\b", @"\\Server\Share\x", "", null, @"d:\a", @"\\server\share\y", @"\\server", @"C:\c"]);
            Assert.Equal(new[] { "/D", @"/\\Server\Share", "/C" }, v.Select(x => x.Subtree).ToArray());
            Assert.Empty(SourceVolumes.Of(null));
        }

        /// <summary>Review T11 M1: dieselbe Regel wie der Sicherungskern (früher doppelt im Dialog „Wiederherstellen“).</summary>
        [Fact]
        public void RestoredPath_DriveAsFirstFolder()
        {
            string dir = Path.Combine(Path.GetTempPath(), "Wieder");
            Assert.Equal(Path.Combine(dir, "C", "Daten", "Docs"), SourceVolumes.RestoredPath(dir + @"\", @"c:\Daten\Docs"));
            Assert.Equal(Path.Combine(dir, "E"), SourceVolumes.RestoredPath(dir, @"E:\"));
            Assert.Equal(Path.Combine(dir, "server", "share", "Fotos"), SourceVolumes.RestoredPath(dir, @"\\server\share\Fotos"));
            Assert.Equal(Path.Combine(dir, "C", "Daten"), SourceVolumes.RestoredPath(dir, @"\\?\C:\Daten"));
        }
    }
}
