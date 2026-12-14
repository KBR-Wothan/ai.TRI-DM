using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>Prüfen einer Auswahl aus dem Dateimanager (U3): Ordner als eigene Prüfordner, Dateien nur mit ihren eigenen Befunden.</summary>
    public sealed class CheckRunTests : IDisposable
    {
        readonly string _root = Path.Combine(Path.GetTempPath(), "aitri-checkrun-" + Guid.NewGuid().ToString("N"));
        const string Long = "-langer-dateiname-hier";

        public CheckRunTests()
        {
            Directory.CreateDirectory(Path.Combine(_root, "a"));
            Directory.CreateDirectory(Path.Combine(_root, "b"));
            foreach (string f in new[] { @"a\x" + Long + ".txt", @"a\kurz.txt", @"b\y" + Long + ".txt", "c" + Long + ".txt", "d" + Long + ".txt" })
                File.WriteAllText(Path.Combine(_root, f), "123");
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch (IOException) { }
        }

        static Options Opt(string root) => ArchiveTargets.Options(root, ArchiveTarget.OneDrive, 400, 12, 9999, 100, 250);

        string At(string rel) => Path.Combine(_root, rel);

        [Fact]
        public void FolderAndFile_OnlyTheirFindings_MissingReported()
        {
            CheckResult r = CheckRun.Run(new[] { At("a"), At("c" + Long + ".txt"), At("fehlt") }, Opt, new Progress());
            string[] hits = r.Recs.Where(x => x.Problem == P.LongName).Select(x => x.Name).OrderBy(x => x).ToArray();
            Assert.Equal(new[] { "c" + Long + ".txt", "x" + Long + ".txt" }, hits);   // nicht b\y…, nicht d…
            Assert.Equal(3, r.Files);   // a: 2 Dateien, dazu die eine gewählte
            Assert.Contains(r.Problems, x => x.StartsWith(At("fehlt"), StringComparison.Ordinal));
            Assert.False(r.Cancelled);
        }

        [Fact]
        public void NestedSelection_NotTwice()
        {
            CheckResult r = CheckRun.Run(new[] { _root, At("a"), At(@"a\x" + Long + ".txt") }, Opt, new Progress());
            Assert.Single(r.Recs, x => x.Name == "x" + Long + ".txt" && x.Problem == P.LongName);
            Assert.Equal(5, r.Files);
        }

        [Fact]
        public void PathLength_CountsFromSelectedFolder()
        {
            Options Strict(string root) => ArchiveTargets.Options(root, ArchiveTarget.OneDrive, 10, 255, 9999, 100, 250);
            CheckResult r = CheckRun.Run(new[] { At("a") }, Strict, new Progress());
            // ab a gezählt: "kurz.txt" (8) passt, "x-langer-….txt" nicht – der Pfad bis a zählt nicht mit
            Assert.Equal(new[] { "x" + Long + ".txt" }, r.Recs.Where(x => x.Problem == P.LongPath).Select(x => x.Name).ToArray());
        }
    }
}
