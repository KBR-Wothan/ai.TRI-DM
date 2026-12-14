using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Aitri.Platform.Windows;
using Avalonia.Headless.XUnit;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Selbsttests aus der Kommandozeile: <c>--selftest perf</c> (großer Ordner: Lesen, Sortieren, Filtern) und <c>--selftest start</c>,
    /// der die Einstellungen des Nutzers nie verändern darf.
    /// </summary>
    public class SelfTestTests
    {
        /// <summary>Messungen des Leistungstests in ihrer Reihenfolge, mit den festen Grenzen (Konzept 5.7).</summary>
        static readonly (string Name, int LimitMs)[] PerfLines =
        {
            ("first", 100), ("load", 2000),
            ("sortName", 200), ("sortExt", 200), ("sortDate", 200), ("sortSize", 200),
            ("filter", 200), ("filterClear", 200), ("mcpList", 500),
        };

        static readonly Regex LineFormat = new(@"^(\w+)=(\d+)ms (\d+)ms (ok|ZU LANGSAM)$");

        // ---- perf ----

        [Fact]
        public void SelfTest_Perf_ParsesOptions()
        {
            Assert.True(SelfTest.TryParse(["--selftest", "perf", @"dir=C:\leer", "out=p.txt", "count=1000"], out var r, out _));
            Assert.Equal(new SelfTestRequest("perf", "p.txt", 0, @"C:\leer", 1000), r);
            Assert.True(SelfTest.TryParse(["--selftest", "perf", @"dir=C:\leer"], out r, out _));
            Assert.Equal(100_000, r!.Count);
            Assert.Null(r.OutFile);

            // ohne Ordner, mit unbrauchbarer Anzahl oder mit einer Grenze (die sind beim Leistungstest fest): abgelehnt
            Assert.False(SelfTest.TryParse(["--selftest", "perf"], out _, out string? error));
            Assert.Contains("dir=", error);
            Assert.False(SelfTest.TryParse(["--selftest", "perf", @"dir=C:\leer", "count=0"], out _, out error));
            Assert.Contains("count=0", error);
            Assert.False(SelfTest.TryParse(["--selftest", "perf", @"dir=C:\leer", "limit=500"], out _, out error));
            Assert.Contains("limit=500", error);
            Assert.False(SelfTest.TryParse(["--selftest", "start", @"dir=C:\leer"], out _, out error));
            Assert.Contains("dir=", error);
        }

        [Fact]
        [SupportedOSPlatform("windows")]
        public void SelfTestPerf_SmallDir_WritesAllMeasurements()
        {
            string root = Path.Combine(Path.GetTempPath(), "aitri-perf-" + Guid.NewGuid().ToString("N"));
            string dir = Directory.CreateDirectory(Path.Combine(root, "leer")).FullName;
            string outFile = Path.Combine(root, "perf.txt");
            try
            {
                Assert.True(SelfTest.TryParse(["--selftest", "perf", "dir=" + dir, "out=" + outFile, "count=1000"], out var request, out string? error), error);
                int exit = SelfTest.RunPerf(request!, new WindowsPlatform(Path.Combine(root, "Einstellungen")));

                string[] lines = File.ReadAllLines(outFile);
                Assert.Equal(PerfLines.Length, lines.Length);
                int tooSlow = 0;
                for (int i = 0; i < lines.Length; i++)
                {
                    Match m = LineFormat.Match(lines[i]);
                    Assert.True(m.Success, "Zeile im falschen Format: " + lines[i]);
                    Assert.Equal(PerfLines[i].Name, m.Groups[1].Value);
                    Assert.Equal(PerfLines[i].LimitMs, int.Parse(m.Groups[3].Value));
                    bool ok = int.Parse(m.Groups[2].Value) <= PerfLines[i].LimitMs;
                    Assert.Equal(ok ? "ok" : "ZU LANGSAM", m.Groups[4].Value);
                    if (!ok) tooSlow++;
                }
                Assert.Equal(tooSlow, exit);                               // Exit = Zahl der überschrittenen Grenzen
                Assert.Empty(Directory.EnumerateFileSystemEntries(dir));   // aufgeräumt; der leere Ordner bleibt
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        [SupportedOSPlatform("windows")]
        public void SelfTestPerf_MissingDir_CreatedAndRemoved()
        {
            string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "aitri-perf-" + Guid.NewGuid().ToString("N"))).FullName;
            string dir = Path.Combine(root, "neu");
            string outFile = Path.Combine(root, "perf.txt");
            try
            {
                Assert.True(SelfTest.TryParse(["--selftest", "perf", "dir=" + dir, "out=" + outFile, "count=200"], out var request, out _));
                int exit = SelfTest.RunPerf(request!, new WindowsPlatform(Path.Combine(root, "Einstellungen")));

                Assert.InRange(exit, 0, PerfLines.Length);
                Assert.Equal(PerfLines.Length, File.ReadAllLines(outFile).Length);
                Assert.False(Directory.Exists(dir));   // selbst angelegt, also auch wieder entfernt
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        [SupportedOSPlatform("windows")]
        public void SelfTestPerf_FolderNotEmpty_RefusesAndTouchesNothing()
        {
            string root = Path.Combine(Path.GetTempPath(), "aitri-perf-" + Guid.NewGuid().ToString("N"));
            string dir = Directory.CreateDirectory(Path.Combine(root, "voll")).FullName;
            string own = Path.Combine(dir, "eigene.txt");
            File.WriteAllText(own, "bleibt");
            string outFile = Path.Combine(root, "perf.txt");
            try
            {
                Assert.True(SelfTest.TryParse(["--selftest", "perf", "dir=" + dir, "out=" + outFile, "count=50"], out var request, out _));
                int exit = SelfTest.RunPerf(request!, new WindowsPlatform(Path.Combine(root, "Einstellungen")));

                Assert.Equal(SelfTest.ErrorExit, exit);
                Assert.Equal(new[] { own }, Directory.GetFileSystemEntries(dir));
                Assert.Equal("bleibt", File.ReadAllText(own));
                Assert.False(File.Exists(outFile));
            }
            finally { Directory.Delete(root, true); }
        }

        // ---- search ----

        /// <summary>Messungen des Suchtests in ihrer Reihenfolge, mit den festen Grenzen (Konzept 5.8).</summary>
        static readonly (string Name, int LimitMs)[] SearchLines =
        {
            ("indexFirst", 300), ("indexAll", 1000), ("flatLoad", 3000), ("flatSort", 200), ("flatFilter", 200), ("compare", 10000),
        };

        [Fact]
        public void SelfTest_Search_ParsesArgs()
        {
            Assert.True(SelfTest.TryParse(["--selftest", "search", @"dir=C:\leer", "out=s.txt", "count=1000"], out var r, out _));
            Assert.Equal(new SelfTestRequest("search", "s.txt", 0, @"C:\leer", 1000), r);
            Assert.True(SelfTest.TryParse(["--selftest", "search", @"dir=C:\leer"], out r, out _));
            Assert.Equal(100_000, r!.Count);
            Assert.Null(r.OutFile);

            Assert.False(SelfTest.TryParse(["--selftest", "search"], out _, out string? error));
            Assert.Contains("dir=", error);
            Assert.False(SelfTest.TryParse(["--selftest", "search", @"dir=C:\leer", "count=0"], out _, out error));
            Assert.Contains("count=0", error);
            Assert.False(SelfTest.TryParse(["--selftest", "search", @"dir=C:\leer", "limit=500"], out _, out error));
            Assert.Contains("limit=500", error);
        }

        [Fact]
        [SupportedOSPlatform("windows")]
        public void SelfTest_Search_SmallCount_AllLinesPresent_CleansUp()
        {
            string root = Path.Combine(Path.GetTempPath(), "aitri-search-" + Guid.NewGuid().ToString("N"));
            string dir = Directory.CreateDirectory(Path.Combine(root, "leer")).FullName;
            string outFile = Path.Combine(root, "search.txt");
            try
            {
                Assert.True(SelfTest.TryParse(["--selftest", "search", "dir=" + dir, "out=" + outFile, "count=1000"], out var request, out string? error), error);
                int exit = SelfTest.RunSearch(request!, new WindowsPlatform(Path.Combine(root, "Einstellungen")));

                string[] lines = File.ReadAllLines(outFile);
                Assert.Equal(SearchLines.Length, lines.Length);
                int tooSlow = 0;
                for (int i = 0; i < lines.Length; i++)
                {
                    Match m = LineFormat.Match(lines[i]);
                    Assert.True(m.Success, "Zeile im falschen Format: " + lines[i]);
                    Assert.Equal(SearchLines[i].Name, m.Groups[1].Value);
                    Assert.Equal(SearchLines[i].LimitMs, int.Parse(m.Groups[3].Value));
                    bool ok = int.Parse(m.Groups[2].Value) <= SearchLines[i].LimitMs;
                    Assert.Equal(ok ? "ok" : "ZU LANGSAM", m.Groups[4].Value);
                    if (!ok) tooSlow++;
                }
                Assert.Equal(tooSlow, exit);                               // Exit = Zahl der überschrittenen Grenzen
                Assert.Empty(Directory.EnumerateFileSystemEntries(dir));   // aufgeräumt (Dateien, Ordner, Index); der leere Ordner bleibt
                Assert.False(Directory.Exists(Path.Combine(root, "Einstellungen", "Index")));   // der echte Index wurde nie berührt
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        [SupportedOSPlatform("windows")]
        public void SelfTest_Search_NonEmptyDir_Fails()
        {
            string root = Path.Combine(Path.GetTempPath(), "aitri-search-" + Guid.NewGuid().ToString("N"));
            string dir = Directory.CreateDirectory(Path.Combine(root, "voll")).FullName;
            string own = Path.Combine(dir, "eigene.txt");
            File.WriteAllText(own, "bleibt");
            string outFile = Path.Combine(root, "search.txt");
            try
            {
                Assert.True(SelfTest.TryParse(["--selftest", "search", "dir=" + dir, "out=" + outFile, "count=1000"], out var request, out _));
                int exit = SelfTest.RunSearch(request!, new WindowsPlatform(Path.Combine(root, "Einstellungen")));

                Assert.Equal(SelfTest.ErrorExit, exit);
                Assert.Equal(new[] { own }, Directory.GetFileSystemEntries(dir));
                Assert.Equal("bleibt", File.ReadAllText(own));
                Assert.False(File.Exists(outFile));
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        [SupportedOSPlatform("windows")]
        public void SelfTest_Perf_HasMcpListLine()
        {
            string root = Path.Combine(Path.GetTempPath(), "aitri-perf-" + Guid.NewGuid().ToString("N"));
            string dir = Directory.CreateDirectory(Path.Combine(root, "leer")).FullName;
            string outFile = Path.Combine(root, "perf.txt");
            try
            {
                Assert.True(SelfTest.TryParse(["--selftest", "perf", "dir=" + dir, "out=" + outFile, "count=1200"], out var request, out _));
                SelfTest.RunPerf(request!, new WindowsPlatform(Path.Combine(root, "Einstellungen")));

                string last = File.ReadAllLines(outFile)[^1];
                Match m = LineFormat.Match(last);
                Assert.True(m.Success, last);
                Assert.Equal("mcpList", m.Groups[1].Value);
                Assert.Equal(500, int.Parse(m.Groups[3].Value));
                Assert.Empty(Directory.EnumerateFileSystemEntries(dir));   // die Freigabe schrieb nichts
            }
            finally { Directory.Delete(root, true); }
        }

        // ---- zip ----

        static readonly (string Name, int LimitMs)[] ZipLines = { ("zipFirst", 100), ("zipSort", 200), ("zipFilter", 200) };

        [Fact]
        [SupportedOSPlatform("windows")]
        public void SelfTest_Zip_ParsesArgs_SmallCount_AllLinesPresent_CleansUp()
        {
            Assert.True(SelfTest.TryParse(["--selftest", "zip", @"dir=C:\leer", "out=z.txt", "count=1000"], out var r, out _));
            Assert.Equal(new SelfTestRequest("zip", "z.txt", 0, @"C:\leer", 1000), r);
            Assert.True(SelfTest.TryParse(["--selftest", "zip", @"dir=C:\leer"], out r, out _));
            Assert.Equal(100_000, r!.Count);
            Assert.False(SelfTest.TryParse(["--selftest", "zip"], out _, out string? error));
            Assert.Contains("dir=", error);
            Assert.False(SelfTest.TryParse(["--selftest", "zip", @"dir=C:\leer", "limit=5"], out _, out error));
            Assert.Contains("limit=5", error);

            string root = Path.Combine(Path.GetTempPath(), "aitri-zip-" + Guid.NewGuid().ToString("N"));
            string dir = Directory.CreateDirectory(Path.Combine(root, "leer")).FullName;
            string outFile = Path.Combine(root, "zip.txt");
            try
            {
                Assert.True(SelfTest.TryParse(["--selftest", "zip", "dir=" + dir, "out=" + outFile, "count=1000"], out var request, out error), error);
                int exit = SelfTest.RunZip(request!, new WindowsPlatform(Path.Combine(root, "Einstellungen")));

                string[] lines = File.ReadAllLines(outFile);
                Assert.Equal(ZipLines.Length, lines.Length);
                int tooSlow = 0;
                for (int i = 0; i < lines.Length; i++)
                {
                    Match m = LineFormat.Match(lines[i]);
                    Assert.True(m.Success, "Zeile im falschen Format: " + lines[i]);
                    Assert.Equal(ZipLines[i].Name, m.Groups[1].Value);
                    Assert.Equal(ZipLines[i].LimitMs, int.Parse(m.Groups[3].Value));
                    bool ok = int.Parse(m.Groups[2].Value) <= ZipLines[i].LimitMs;
                    Assert.Equal(ok ? "ok" : "ZU LANGSAM", m.Groups[4].Value);
                    if (!ok) tooSlow++;
                }
                Assert.Equal(tooSlow, exit);
                Assert.Empty(Directory.EnumerateFileSystemEntries(dir));   // das zip ist weg; der leere Ordner bleibt
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        [SupportedOSPlatform("windows")]
        public void SelfTest_Zip_NonEmptyDir_Fails()
        {
            string root = Path.Combine(Path.GetTempPath(), "aitri-zip-" + Guid.NewGuid().ToString("N"));
            string dir = Directory.CreateDirectory(Path.Combine(root, "voll")).FullName;
            string own = Path.Combine(dir, "eigene.txt");
            File.WriteAllText(own, "bleibt");
            string outFile = Path.Combine(root, "zip.txt");
            try
            {
                Assert.True(SelfTest.TryParse(["--selftest", "zip", "dir=" + dir, "out=" + outFile, "count=1000"], out var request, out _));
                int exit = SelfTest.RunZip(request!, new WindowsPlatform(Path.Combine(root, "Einstellungen")));

                Assert.Equal(SelfTest.ErrorExit, exit);
                Assert.Equal(new[] { own }, Directory.GetFileSystemEntries(dir));
                Assert.Equal("bleibt", File.ReadAllText(own));
                Assert.False(File.Exists(outFile));
            }
            finally { Directory.Delete(root, true); }
        }

        // ---- overview ----

        static readonly (string Name, int LimitMs)[] OverviewLines = { ("overviewList", 1000), ("overviewGrouped", 1000), ("overviewCrosstab", 1000) };

        [Fact]
        public void SelfTest_Overview_AllThreeLines()
        {
            Assert.True(SelfTest.TryParse(["--selftest", "overview", "out=o.txt"], out var r, out _));
            Assert.Equal("overview", r!.Kind);
            Assert.Equal("o.txt", r.OutFile);
            Assert.False(SelfTest.TryParse(["--selftest", "overview", @"dir=C:\leer"], out _, out string? error));   // schreibt nichts, braucht keinen Ordner
            Assert.Contains("dir=", error);

            string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "aitri-ovw-" + Guid.NewGuid().ToString("N"))).FullName;
            string outFile = Path.Combine(root, "overview.txt");
            try
            {
                Assert.True(SelfTest.TryParse(["--selftest", "overview", "out=" + outFile, "count=500"], out var request, out error), error);
                int exit = SelfTest.RunOverview(request!);

                string[] lines = File.ReadAllLines(outFile);
                Assert.Equal(OverviewLines.Length, lines.Length);
                int tooSlow = 0;
                for (int i = 0; i < lines.Length; i++)
                {
                    Match m = LineFormat.Match(lines[i]);
                    Assert.True(m.Success, "Zeile im falschen Format: " + lines[i]);
                    Assert.Equal(OverviewLines[i].Name, m.Groups[1].Value);
                    Assert.Equal(OverviewLines[i].LimitMs, int.Parse(m.Groups[3].Value));
                    bool ok = int.Parse(m.Groups[2].Value) <= OverviewLines[i].LimitMs;
                    Assert.Equal(ok ? "ok" : "ZU LANGSAM", m.Groups[4].Value);
                    if (!ok) tooSlow++;
                }
                Assert.Equal(tooSlow, exit);
                Assert.Equal([outFile], Directory.GetFileSystemEntries(root));   // nur die Ausgabedatei
            }
            finally { Directory.Delete(root, true); }
        }

        // ---- start ----

        [AvaloniaFact]
        public void SelfTestStart_ChangesAndClose_WriteNoSettingsFiles()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt"), b = env.Folder("b");
            env.Session(a, a);
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings());
            env.Store.SaveKeys(KeyMap.FromTemplate(KeyMapTemplates.Commander));
            env.Store.Save(SettingsStore.FavoritesFile, new Favorites());
            env.Store.Save(SettingsStore.VisitsFile, new VisitStore());
            Dictionary<string, byte[]> before = Snapshot(env.SettingsDir);

            var rt = env.Start(selfTest: new SelfTestRequest(SelfTest.Start, null, 1000));
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);

            // was beim normalen Beenden alles gespeichert würde: Sitzung, Einstellungen, Tasten, Favoriten, Verlauf
            rt.Ws.Right.NewTab(b);
            rt.Services.Settings.ShowHidden = true;
            rt.Services.Keys.Set("app.palette", [new KeyChord(Mods.Ctrl | Mods.Shift, "P")]);
            rt.Services.Favorites.Items.Add(new Favorite("b", b, 1));
            Pump.Until(() => rt.Services.Visits.All.Any(v => v.Path == b));
            w.Close();
            Pump.Until(() => !w.IsVisible);

            Dictionary<string, byte[]> after = Snapshot(env.SettingsDir);
            Assert.Equal(before.Keys.Order(), after.Keys.Order());
            foreach (var (file, bytes) in before) Assert.True(bytes.AsSpan().SequenceEqual(after[file]), file + " wurde verändert");
        }

        [AvaloniaFact]
        public void NormalStart_ChangesAndClose_SaveSettingsFiles()
        {
            // Gegenprobe zum Selbsttest: dieselben Änderungen werden beim normalen Beenden gespeichert
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt"), b = env.Folder("b");
            env.Session(a, a);
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings());
            Dictionary<string, byte[]> before = Snapshot(env.SettingsDir);

            var rt = env.Start(selfTest: null);
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Loaded(rt);
            rt.Ws.Right.NewTab(b);
            rt.Services.Settings.ShowHidden = true;
            w.Close();
            Pump.Until(() => !w.IsVisible);

            Dictionary<string, byte[]> after = Snapshot(env.SettingsDir);
            Assert.False(before[SettingsStore.SessionFile].AsSpan().SequenceEqual(after[SettingsStore.SessionFile]));
            Assert.False(before[SettingsStore.SettingsFile].AsSpan().SequenceEqual(after[SettingsStore.SettingsFile]));
        }

        static Dictionary<string, byte[]> Snapshot(string dir)
            => Directory.GetFiles(dir).ToDictionary(f => Path.GetFileName(f), File.ReadAllBytes, StringComparer.OrdinalIgnoreCase);
    }
}
