using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>U3 Teil 3: Inhalt prüfen, Prüfsummenliste erstellen und vergleichen, gespeicherte Befundliste und Neubewertung (nur Windows).</summary>
    [Collection("BackupPaths")]
    public sealed class CheckProofTests : IDisposable
    {
        readonly string _root = Path.Combine(Path.GetTempPath(), "aitri-proof-" + Guid.NewGuid().ToString("N"));
        readonly string _settings;
        readonly bool _readOnly = Settings.ReadOnly;

        public CheckProofTests()
        {
            _settings = Path.Combine(_root, "settings");
            Directory.CreateDirectory(Path.Combine(_root, "data", "sub"));
            Directory.CreateDirectory(_settings);
            File.WriteAllText(Path.Combine(_root, "data", "a.txt"), "eins");
            File.WriteAllText(Path.Combine(_root, "data", "sub", "b.txt"), "zwei");
            File.WriteAllText(Path.Combine(_root, "data", "kaputt.pdf"), "das ist kein PDF");
            File.WriteAllText(Path.Combine(_root, "data", "Ein recht langer Dateiname ohne Sinn.txt"), "drei");
            ResilienzPaths.SettingsDir = _settings;
            Settings.ReadOnly = false;
        }

        public void Dispose()
        {
            ResilienzPaths.SettingsDir = null;
            Settings.ReadOnly = _readOnly;
            try { Directory.Delete(_root, true); } catch (IOException) { }
        }

        string Data => Path.Combine(_root, "data");

        static Options Opt(string root) => ArchiveTargets.Options(root, ArchiveTarget.OneDrive, 400, 50, 9999, 100, 250);

        [Fact]
        public void Content_FindsWrongType()
        {
            CheckResult r = CheckProof.Content(new[] { Data }, Opt, new Progress());
            Assert.Equal(4, r.Files);
            Rec bad = Assert.Single(r.Recs);
            Assert.Equal("kaputt.pdf", bad.Name);
            Assert.NotNull(r.Heading);
        }

        [Fact]
        public void Manifest_ThenVerify_ReportsChangedMissingExtra()
        {
            string list = Path.Combine(_root, "liste.sha256");
            CheckResult made = CheckProof.Manifest(new[] { Data }, Opt, list, new Progress());
            Assert.Empty(made.Recs);
            string[] lines = File.ReadAllLines(list);
            Assert.Equal(4, lines.Length);
            Assert.Contains(lines, l => l.EndsWith(" *sub/b.txt", StringComparison.Ordinal));

            CheckResult same = CheckProof.Verify(new[] { Data }, Opt, list, new Progress());
            Assert.Empty(same.Recs);

            File.WriteAllText(Path.Combine(Data, "a.txt"), "geändert");
            File.Delete(Path.Combine(Data, "sub", "b.txt"));
            File.WriteAllText(Path.Combine(Data, "neu.txt"), "neu");
            CheckResult diff = CheckProof.Verify(new[] { Data }, Opt, list, new Progress());
            Assert.Equal(3, diff.Recs.Count);
            Assert.Contains(diff.Recs, x => x.Problem == P.SumChanged && x.Name == "a.txt");
            Assert.Contains(diff.Recs, x => x.Problem == P.SumMissing && x.Name == "b.txt");
            Assert.Contains(diff.Recs, x => x.Problem == P.SumExtra && x.Name == "neu.txt");
        }

        [Fact]
        public void SelectedFiles_PathsFromTheirFolder()
        {
            string list = Path.Combine(_root, "einzeln.sha256");
            CheckProof.Manifest(new[] { Path.Combine(Data, "a.txt"), Path.Combine(Data, "sub", "b.txt") }, Opt, list, new Progress());
            Assert.Equal(new[] { "a.txt", "sub/b.txt" }, File.ReadAllLines(list).Select(l => l.Substring(66)).OrderBy(x => x, StringComparer.Ordinal).ToArray());
        }

        [Fact]
        public void Duplicates_GroupFound_CleanKeepsOnePerGroup()
        {
            File.WriteAllText(Path.Combine(Data, "sub", "Kopie von a.txt"), "eins");
            File.WriteAllText(Path.Combine(Data, "x.txt"), "eins");
            CheckResult r = CheckProof.Duplicates(new[] { Data }, Opt, new Progress());
            DupGroup g = Assert.Single(r.Dups);
            Assert.Equal(3, g.Files.Count);
            Assert.Equal(3, r.Recs.Count(x => x.Cat == C.Dup));

            // ganze Gruppe im Wirkungsbereich: die mit dem kürzesten Pfad bleibt
            List<Rec> all = CheckActions.DupsToRemove(r, r.Recs);
            Assert.Equal(2, all.Count);
            Assert.DoesNotContain(all, x => x.Name == "a.txt");

            // nur eine gewählt: genau diese
            Rec one = r.Recs.First(x => x.Name == "x.txt");
            Assert.Same(one, Assert.Single(CheckActions.DupsToRemove(r, new[] { one })));
        }

        [Fact]
        public void EmptyFolders_Counted_AndRemovedUpToRoot()
        {
            Directory.CreateDirectory(Path.Combine(Data, "leer", "auch leer"));
            CheckResult r = CheckRun.Run(new[] { Data }, Opt, new Progress());
            Rec empty = Assert.Single(r.Recs, x => x.Problem == P.EmptyDir);
            Assert.Equal(1, CheckActions.Count(r, CheckFix.Clean));
            List<Rec> res = Engine.ExecEmptyDirs(new List<Rec> { empty }, Data, Path.Combine(_root, "q"), false, new Progress());
            Assert.Equal(2, CheckActions.Steps(res).Count);
            Assert.False(Directory.Exists(Path.Combine(Data, "leer")));
            Assert.True(Directory.Exists(Data));
        }

        [Fact]
        public void References_ListsBrokenShortcutTarget()
        {
            File.WriteAllText(Path.Combine(Data, "link.url"), "[InternetShortcut]\r\nURL=file:///" + Path.Combine(Data, "fehlt.pdf").Replace('\\', '/') + "\r\n");
            CheckResult r = CheckProof.References(new[] { Data }, Opt, new Progress());
            Assert.Contains(r.Recs, x => x.Name == "link.url" && x.Problem == P.RefBroken);
        }

        [Fact]
        public void Cache_SavedOnRun_LoadedAndReevaluated_DroppedOnChange()
        {
            Assert.Null(CheckRun.FromCache(new[] { Data }, Opt));
            CheckResult run = CheckRun.Run(new[] { Data }, Opt, new Progress(), cache: true);
            Assert.DoesNotContain(run.Recs, x => x.Problem == P.LongName);

            CheckResult cached = Assert.IsType<CheckResult>(CheckRun.FromCache(new[] { Data }, Opt));
            Assert.NotNull(cached.CachedAt);
            Assert.Equal(run.Recs.Count, cached.Recs.Count);
            Assert.Equal(run.Files, cached.Files);

            // kürzere Namensgrenze: ohne neues Einlesen ein Befund „Überlanger Dateiname“ mehr
            CheckResult strict = Assert.IsType<CheckResult>(CheckRun.Reevaluate(run, root => ArchiveTargets.Options(root, ArchiveTarget.OneDrive, 400, 20, 9999, 100, 250)));
            Assert.Contains(strict.Recs, x => x.Problem == P.LongName && x.Name.StartsWith("Ein recht", StringComparison.Ordinal));

            // einzelne Dateien in der Auswahl (außerhalb des Ordners; eine Datei darin deckt der Ordner ab): keine gespeicherte Liste
            string single = Path.Combine(_root, "einzeln.txt");
            File.WriteAllText(single, "vier");
            Assert.Null(CheckRun.FromCache(new[] { Data, single }, Opt));
            Assert.NotNull(CheckRun.FromCache(new[] { Data, Path.Combine(Data, "a.txt") }, Opt));

            ScanCache.DropAffected(new[] { Path.Combine(Data, "sub", "b.txt") });
            Assert.Null(CheckRun.FromCache(new[] { Data }, Opt));
        }
    }

    /// <summary>Gemeinsamer Ordner einer Auswahl für die Prüfsummenliste (ohne Dateizugriff, auf jedem System).</summary>
    public sealed class CommonRootTests
    {
        [Theory]
        [InlineData(@"D:\Archiv", @"D:\Archiv", null)]
        [InlineData(@"D:\Archiv", @"D:\Archiv\A", @"D:\Archiv\B")]
        [InlineData(@"D:\", @"D:\A", @"D:\B")]
        [InlineData(@"D:\Archiv", @"D:\Archiv\A", @"d:\archiv")]
        [InlineData("", @"C:\A", @"D:\A")]
        [InlineData(@"D:\Ab", @"D:\Ab\Cd", @"D:\Ab\Ce")]
        [InlineData(@"\\server\share", @"\\server\share\x", @"\\server\share\y")]
        public void CommonRoot(string expected, string a, string? b)
        {
            Assert.Equal(expected, CheckProof.CommonRoot(b == null ? new[] { a } : new[] { a, b }));
        }
    }
}
