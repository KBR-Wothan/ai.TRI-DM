using System;
using System.IO;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>Protokoll eines Sicherungslaufs (Text in beiden Sprachen, Kopie am Ziel). Die Kommandozeile prüfen die Tests von ai.TRI
    /// (CommandLineCliTests).</summary>
    [Collection("BackupPaths")]
    public class BackupLogTests : IDisposable
    {
        readonly TestDir dir = new TestDir();
        readonly string lang;

        public BackupLogTests()
        {
            BackupPaths.DataDirOverride = Path.Combine(dir.Path, "daten");
            lang = L.Current;
        }

        public void Dispose()
        {
            L.Init(lang);
            BackupPaths.DataDirOverride = TestData.Default;
            dir.Dispose();
        }

        [Fact]
        public void Log_ContainsCounts()
        {
            var r = SampleReport();
            string de = BackupLog.Format(r);
            Assert.Contains("Job: Test", de);
            Assert.Contains("neu: 3", de);
            Assert.Contains("geändert: 2", de);
            Assert.Contains("versioniert: 4", de);
            Assert.Contains("gelöscht: 1", de);
            Assert.Contains("übersprungen: 5", de);
            Assert.Contains("nur online: 6", de);
            Assert.Contains("Warnung A", de);
            Assert.Contains("Mit Warnungen", de);

            L.Init("en");
            string en = BackupLog.Format(r);
            Assert.Contains("Job: Test", en);
            Assert.Contains("new: 3", en);
            Assert.Contains("changed: 2", en);
            Assert.Contains("versioned: 4", en);
            Assert.Contains("deleted: 1", en);
            Assert.Contains("skipped: 5", en);
            Assert.Contains("online only: 6", en);
            Assert.Contains("With warnings", en);
            Assert.DoesNotContain("geändert", en);
        }

        [Fact]
        public void WriteTarget_Unreachable_ReturnsNull_CreatesNothing()
        {
            string z = Path.Combine(dir.Path, "leer");
            Directory.CreateDirectory(z);
            var t = new BackupTarget { Name = "Z", Path = z };
            var r = SampleReport();
            r.Result = BackupResult.TargetUnreachable;
            Assert.Null(BackupLog.WriteTarget(r, t));
            Assert.Empty(Directory.GetFileSystemEntries(z));
            r.Result = BackupResult.Ok; r.DryRun = true;
            Assert.Null(BackupLog.WriteTarget(r, t));
            Assert.Empty(Directory.GetFileSystemEntries(z));
        }

        // Spiegel: am Ziel Korrigiertes steht im Protokoll (beide Sprachen); das Protokoll bleibt lokal
        [Fact]
        public void Log_Corrected_Listed_MirrorWritesNoTargetCopy()
        {
            var r = SampleReport();
            Assert.DoesNotContain("korrigiert", BackupLog.Format(r));
            r.Corrected = 2;
            r.CorrectedRels.AddRange(new[] { "Docs/a.txt", "Docs/x.txt" });
            string de = BackupLog.Format(r);
            Assert.Contains("am Ziel korrigiert: 2\r\n", de);
            Assert.Contains("Am Ziel korrigiert:\r\n  Docs/a.txt\r\n  Docs/x.txt\r\n", de);

            L.Init("en");
            string en = BackupLog.Format(r);
            Assert.Contains("corrected at target: 2\r\n", en);
            Assert.Contains("Corrected at target:\r\n  Docs/a.txt\r\n  Docs/x.txt\r\n", en);

            string z = Path.Combine(dir.Path, "spiegel");
            Directory.CreateDirectory(z);
            var t = new BackupTarget { Name = "S", Path = z, Mode = StoreMode.Mirror };
            r.Result = BackupResult.Ok;
            Assert.Null(BackupLog.WriteTarget(r, t));
            Assert.Empty(Directory.GetFileSystemEntries(z));
        }

        static RunReport SampleReport()
        {
            var r = new RunReport
            {
                JobId = "j1", JobName = "Test", TargetId = "t1", TargetName = "Z1", Stamp = "2026-04-01_100000",
                Start = new DateTime(2026, 4, 1, 10, 0, 0), End = new DateTime(2026, 4, 1, 10, 0, 7),
                New = 3, Changed = 2, Versioned = 4, Deleted = 1, Skipped = 5, Online = 6, Bytes = 2048,
                Result = BackupResult.Warnings,
            };
            r.Warnings.Add("Warnung A");
            return r;
        }
    }
}
