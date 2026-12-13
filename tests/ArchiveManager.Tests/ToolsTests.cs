using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace ToxArchiv.Tests
{
    [Collection("BackupPaths")]
    public class ToolsTests
    {
        [Fact]
        public void Rclone_IsProvided_AndRuns()
        {
            string exe = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
            Assert.True(File.Exists(exe));
            var r = TestDir.RunProcess(exe, "version");
            Assert.Equal(0, r.ExitCode);
            Assert.StartsWith("rclone v", r.StdOut);
        }

        [Fact]
        public void Restic_VersionMatchesGetTools()
        {
            string exe = Path.Combine(TestEnv.RepoRoot, "tools", "restic.exe");
            Assert.True(File.Exists(exe));
            var m = Regex.Match(File.ReadAllText(Path.Combine(TestEnv.RepoRoot, "tools", "get-tools.ps1")), @"\$ResticVersion\s*=\s*'([^']+)'");
            Assert.True(m.Success);
            var r = TestDir.RunProcess(exe, "version");
            Assert.Equal(0, r.ExitCode);
            Assert.StartsWith("restic " + m.Groups[1].Value + " ", r.StdOut);
        }

        [Fact]
        public void Restic_LicensePresent()
        {
            string lic = Path.Combine(TestEnv.RepoRoot, "tools", "licenses", "restic-LICENSE.txt");
            Assert.True(File.Exists(lic));
            Assert.Contains("BSD 2-Clause License", File.ReadAllText(lic));
        }

        [Fact]
        public void BackupPaths_Restic_DefaultsAndOverrides()
        {
            string alt = BackupPaths.ResticOverride, altCache = BackupPaths.ResticCacheOverride;
            try
            {
                BackupPaths.ResticOverride = null;
                BackupPaths.ResticCacheOverride = null;
                Assert.Equal(Path.Combine(System.AppContext.BaseDirectory, "tools", "restic.exe"), BackupPaths.Restic);
                Assert.Equal(Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "CSS ArchiveManager", "restic-cache"), BackupPaths.ResticCache);
                BackupPaths.ResticOverride = @"X:\restic.exe";
                BackupPaths.ResticCacheOverride = @"X:\cache";
                Assert.Equal(@"X:\restic.exe", BackupPaths.Restic);
                Assert.Equal(@"X:\cache", BackupPaths.ResticCache);
            }
            finally { BackupPaths.ResticOverride = alt; BackupPaths.ResticCacheOverride = altCache; }
        }
    }
}
