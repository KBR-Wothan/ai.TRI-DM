using System.Linq;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>Grenzwerte aus den Archivzielen (vorher in der Oberfläche des ArchiveManagers): je Grenze das strengste Ziel, sonst die Vorgabe.</summary>
    public class ArchiveTargetsTests
    {
        [Fact]
        public void Default_OneDrive_400_250GB_Depth100()
        {
            Assert.Equal(ArchiveTarget.OneDrive, ArchiveTargets.Default);
            Assert.Equal(400, ArchiveTargets.MaxPath(ArchiveTargets.Default).Value);
            Assert.Equal(250, ArchiveTargets.MaxSizeGb(ArchiveTargets.Default).Value);
            DerivedLimit depth = ArchiveTargets.MaxDepth(ArchiveTargets.Default);
            Assert.Equal((100, 0), (depth.Value, depth.From.Count));   // OneDrive begrenzt die Tiefe nicht: Vorgabe
        }

        [Fact]
        public void Strictest_Wins_AndNamesSource()
        {
            ArchiveTarget on = ArchiveTarget.OneDrive | ArchiveTarget.Windows | ArchiveTarget.GoogleDrive | ArchiveTarget.Fat32;
            DerivedLimit path = ArchiveTargets.MaxPath(on);
            Assert.Equal(259, path.Value);
            Assert.Equal(ArchiveTarget.Windows, Assert.Single(path.From));
            Assert.Equal(4, ArchiveTargets.MaxSizeGb(on).Value);
            Assert.Equal(20, ArchiveTargets.MaxDepth(on).Value);
        }

        [Fact]
        public void None_Defaults()
        {
            Assert.Equal(ArchiveTargets.DefaultMaxPath, ArchiveTargets.MaxPath(ArchiveTarget.None).Value);
            Assert.Equal(ArchiveTargets.DefaultMaxSizeGb, ArchiveTargets.MaxSizeGb(ArchiveTarget.Windows).Value);   // Windows begrenzt die Größe nicht
        }

        [Fact]
        public void Options_Fat32Cap_ByteNames_ICloud()
        {
            Options o = ArchiveTargets.Options(@"C:\Archiv", ArchiveTarget.Fat32 | ArchiveTarget.MacOs | ArchiveTarget.ICloud, 259, 50, 9999, 100, 4);
            Assert.Equal((4L << 30) - 1, o.MaxSize);
            Assert.True(o.ByteNames);
            Assert.True(o.ICloud);
            Assert.Equal((@"C:\Archiv", 259, 50, 9999, 100), (o.Root, o.MaxPath, o.MaxName, o.MaxItems, o.MaxDepth));
            Options p = ArchiveTargets.Options(@"C:\Archiv", ArchiveTarget.OneDrive, 400, 50, 9999, 100, 250);
            Assert.Equal(250L << 30, p.MaxSize);
            Assert.False(p.ByteNames || p.ICloud);
        }

        [Fact]
        public void All_EightTargets_EachWithHint()
        {
            Assert.Equal(8, ArchiveTargets.All.Count);
            Assert.All(ArchiveTargets.All, t => Assert.False(string.IsNullOrWhiteSpace(t.Hint)));
            Assert.Equal(8, ArchiveTargets.All.Select(t => t.Target).Distinct().Count());
        }
    }
}
