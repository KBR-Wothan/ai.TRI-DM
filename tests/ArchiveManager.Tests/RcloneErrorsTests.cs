using System.Collections.Generic;
using Xunit;

namespace ToxArchiv.Tests
{
    /// <summary>Fehlerarten aus rclone-Meldungen und Rückgabewerte der Kommandozeile.</summary>
    public class RcloneErrorsTests
    {
        static RcloneProblem C(params string[] m) { return RcloneErrors.Classify(m); }

        [Fact]
        public void Classify_AuthExpired()
        {
            Assert.Equal(RcloneProblem.AuthExpired, C("couldn't fetch token: invalid_grant: maybe token expired?"));
            Assert.Equal(RcloneProblem.AuthExpired, C("Docs/a.txt: Failed to copy: InvalidAuthenticationToken: Access token has expired"));
            Assert.Equal(RcloneProblem.AuthExpired, C("path/root: expired_access_token"));
        }

        [Fact]
        public void Classify_QuotaFull()
        {
            Assert.Equal(RcloneProblem.QuotaFull, C("Docs/a.txt: Failed to copy: path/insufficient_space/"));
            Assert.Equal(RcloneProblem.QuotaFull, C("Docs/a.txt: googleapi: Error 403: The user's Drive storage quota has been exceeded, storageQuotaExceeded"));
            Assert.Equal(RcloneProblem.QuotaFull, C("b.bin: Failed to copy: insufficientStorage"));
        }

        [Fact]
        public void Classify_Blocked()
        {
            Assert.Equal(RcloneProblem.Blocked, C("Failed to create file system: AADSTS65001: The user has not consented"));
            Assert.Equal(RcloneProblem.Blocked, C("error: Need admin consent"));
        }

        [Fact]
        public void Classify_Unreachable()
        {
            Assert.Equal(RcloneProblem.Unreachable, C("Failed to create file system: dial tcp: lookup api.dropbox.com: no such host"));
            Assert.Equal(RcloneProblem.Unreachable, C("error listing: directory not found"));
        }

        [Fact]
        public void Classify_FileNameContaining401_IsNone()
        {
            Assert.Equal(RcloneProblem.None, C("Docs/401.pdf: object not found"));
            Assert.Equal(RcloneProblem.None, C("Docs/invalid_grant.txt: object not found"));
            Assert.Equal(RcloneProblem.None, C());
        }

        [Fact]
        public void Classify_MostImportantWins()
        {
            Assert.Equal(RcloneProblem.AuthExpired, C("x: no such host", "y: invalid_grant"));
        }

        [Fact]
        public void Text_NamesProvider()
        {
            L.Init("de");
            Assert.Contains("Dropbox", RcloneErrors.Text(RcloneProblem.AuthExpired, TargetKind.Dropbox));
            Assert.Contains("OneDrive", RcloneErrors.Text(RcloneProblem.QuotaFull, TargetKind.OneDrive));
            Assert.False(string.IsNullOrEmpty(RcloneErrors.Text(RcloneProblem.Unreachable, TargetKind.Local)));
        }

        [Fact]
        public void ExitCode_PicksMostImportant()
        {
            Assert.Equal(16, BackupCli.ExitCode(new[] { RunResult.Warnings, RunResult.TargetUnreachable, RunResult.AuthExpired }));
            Assert.Equal(15, BackupCli.ExitCode(new[] { RunResult.Ok, RunResult.AlreadyRunning }));
            Assert.Equal(0, BackupCli.ExitCode(new[] { RunResult.Ok }));
            Assert.Equal(16, BackupCli.ExitCode(new[] { RunResult.AuthMissing }));
            Assert.Equal(17, BackupCli.ExitCode(new[] { RunResult.Failed, RunResult.QuotaFull, RunResult.Blocked }));
            Assert.Equal(18, BackupCli.ExitCode(new[] { RunResult.Blocked, RunResult.TargetUnreachable }));
            Assert.Equal(14, BackupCli.ExitCode(new[] { RunResult.Failed, RunResult.TargetUnreachable, RunResult.AlreadyRunning }));
            Assert.Equal(13, BackupCli.ExitCode(new[] { RunResult.Ok, RunResult.Failed }));
        }
    }
}
