using System;
using System.IO;
using System.Security.Cryptography;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    // BackupPaths_Restic_ProgramFolder berührt den statischen Testhaken BackupPaths.ResticOverride: nicht parallel
    [Collection("BackupPaths")]
    public class ToolsTests
    {
        const string ResticZipSha = "bba9061c3dce081701ab353ec8cb73a78be73b71a538aad560f2d1067602b7fe";
        const string ResticLicenseSha = "6f08a01a9fab5b24e139a09f15cc24a73087c7bc09e3bacf099fdf2d767bf897";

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
        public void Restic_Present_Version0200()
        {
            string exe = Path.Combine(TestEnv.RepoRoot, "tools", "restic.exe");
            Assert.True(File.Exists(exe));
            var r = TestDir.RunProcess(exe, "version");
            Assert.Equal(0, r.ExitCode);
            Assert.StartsWith("restic 0.20.0", r.StdOut);
        }

        [Fact]
        public void GetRestic_PinsVersionAndSha()
        {
            string script = File.ReadAllText(Path.Combine(TestEnv.RepoRoot, "tools", "get-restic.ps1"));
            Assert.Contains("0.20.0", script);
            Assert.Contains(ResticZipSha, script);
            Assert.Contains(ResticLicenseSha, script);
        }

        [Fact]
        public void Notices_ListRestic()
        {
            string notices = File.ReadAllText(Path.Combine(TestEnv.RepoRoot, "THIRD-PARTY-NOTICES.md"));
            Assert.Contains("| restic (0.20.0) | tools/restic.exe |", notices);
            string lic = Path.Combine(TestEnv.RepoRoot, "licenses", "restic-LICENSE.txt");
            Assert.True(File.Exists(lic));
            Assert.Equal(ResticLicenseSha, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(lic))).ToLowerInvariant());
        }

        [Fact]
        public void BackupPaths_Restic_ProgramFolder()
        {
            string saved = BackupPaths.ResticOverride;
            try
            {
                BackupPaths.ResticOverride = null;
                Assert.Equal(Path.Combine(AppContext.BaseDirectory, "tools", "restic.exe"), BackupPaths.Restic);
                BackupPaths.ResticOverride = @"C:\x\restic.exe";
                Assert.Equal(@"C:\x\restic.exe", BackupPaths.Restic);
            }
            finally { BackupPaths.ResticOverride = saved; }
        }
    }
}
