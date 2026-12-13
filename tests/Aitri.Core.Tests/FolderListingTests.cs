using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>Ordnerliste für „Ordner zusammenfassen“ (<see cref="FolderListing"/>): relative Pfade, Reihenfolge, Grenzen, Fehler.</summary>
    public class FolderListingTests
    {
        const string Root = @"C:\Ablage";

        static FileEntry F(string name, long size = 1, bool hidden = false, bool system = false)
        {
            FileEntry e = FakeFileSystem.File(name, size);
            e.IsHidden = hidden;
            e.IsSystem = system;
            return e;
        }

        [Fact]
        public async Task Collect_FoldersFirst_ThenFiles_SortedByName()
        {
            var fs = new FakeFileSystem()
                .AddDir(Root, F("b.pdf", 20), FakeFileSystem.Dir("Zeta"), F("A.pdf", 10), FakeFileSystem.Dir("alpha"))
                .AddDir(Root + @"\alpha", F("y.txt"), FakeFileSystem.Dir("neu"), F("x.txt"))
                .AddDir(Root + @"\Zeta", F("z.txt"))
                .AddDir(Root + @"\alpha\neu", F("tief.txt"));

            var (entries, truncated) = await FolderListing.CollectAsync(fs, Root, CancellationToken.None);

            Assert.False(truncated);
            Assert.Equal(["alpha", "Zeta", "A.pdf", "b.pdf", "alpha/neu", "alpha/x.txt", "alpha/y.txt", "Zeta/z.txt"],
                entries.Select(e => e.RelativePath).ToArray());
            Assert.Equal([true, true, false, false, true, false, false, false], entries.Select(e => e.IsDir).ToArray());
            Assert.Equal(10, entries.Single(e => e.RelativePath == "A.pdf").Size);
            Assert.Equal(0, entries.Single(e => e.RelativePath == "alpha").Size);
        }

        [Fact]
        public async Task Collect_Depth2_Max300_Truncated()
        {
            var fs = new FakeFileSystem()
                .AddDir(Root, FakeFileSystem.Dir("u"))
                .AddDir(Root + @"\u", FakeFileSystem.Dir("v"), F("a.txt"))
                .AddDir(Root + @"\u\v", F("zu-tief.txt"));
            var (entries, truncated) = await FolderListing.CollectAsync(fs, Root, CancellationToken.None);
            Assert.False(truncated);                                                                // die dritte Ebene wird nicht gelesen und gilt nicht als Kürzung
            Assert.Equal(["u", "u/v", "u/a.txt"], entries.Select(e => e.RelativePath).ToArray());
            Assert.DoesNotContain(entries, e => e.RelativePath.Contains("zu-tief"));

            var many = new FakeFileSystem().AddMany(Root, 400);
            var (limited, cut) = await FolderListing.CollectAsync(many, Root, CancellationToken.None);
            Assert.Equal(FolderListing.MaxEntries, limited.Count);
            Assert.Equal(300, FolderListing.MaxEntries);
            Assert.Equal(2, FolderListing.MaxDepth);
            Assert.True(cut);

            var exact = new FakeFileSystem().AddMany(Root, 300);
            var (all, notCut) = await FolderListing.CollectAsync(exact, Root, CancellationToken.None);
            Assert.Equal(300, all.Count);
            Assert.False(notCut);
        }

        [Fact]
        public async Task Collect_SkipsHiddenAndSystem()
        {
            var hiddenDir = FakeFileSystem.Dir("versteckt");
            hiddenDir.IsHidden = true;
            var fs = new FakeFileSystem().AddDir(Root, F("a.txt"), F("h.txt", hidden: true), F("s.sys", system: true), hiddenDir);
            var (entries, truncated) = await FolderListing.CollectAsync(fs, Root, CancellationToken.None);
            Assert.Equal(["a.txt"], entries.Select(e => e.RelativePath).ToArray());
            Assert.False(truncated);
        }

        [Fact]
        public async Task Collect_UnreadableSubfolder_SkippedTruncated()
        {
            var fs = new FakeFileSystem()
                .AddDir(Root, FakeFileSystem.Dir("gesperrt"), FakeFileSystem.Dir("offen"), F("a.txt"))
                .AddDir(Root + @"\gesperrt", F("x.txt"))
                .AddDir(Root + @"\offen", F("y.txt"));
            fs.Fail(Root + @"\gesperrt");
            var (entries, truncated) = await FolderListing.CollectAsync(fs, Root, CancellationToken.None);
            Assert.True(truncated);
            Assert.Contains(entries, e => e.RelativePath == "offen/y.txt");
            Assert.DoesNotContain(entries, e => e.RelativePath.StartsWith("gesperrt/", StringComparison.Ordinal));
        }

        [Fact]
        public async Task Collect_RootUnreadable_Throws()
        {
            var fs = new FakeFileSystem().AddDir(Root, F("a.txt"));
            fs.Fail(Root);
            await Assert.ThrowsAsync<FsException>(() => FolderListing.CollectAsync(fs, Root, CancellationToken.None));
        }

        [Fact]
        public async Task Collect_Cancel_Throws()
        {
            var fs = new FakeFileSystem().AddDir(Root, F("a.txt"));
            var gate = fs.Block(Root);
            using var cts = new CancellationTokenSource();
            Task run = FolderListing.CollectAsync(fs, Root, cts.Token);
            await Task.Delay(100, TestContext.Current.CancellationToken);
            Assert.False(run.IsCompleted);
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
            gate.Set();

            using var already = new CancellationTokenSource();
            already.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FolderListing.CollectAsync(fs, Root, already.Token));
        }
    }
}
