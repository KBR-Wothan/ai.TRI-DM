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
            Assert.Equal(RcloneProblem.AuthExpired, C("Failed to copy: InvalidAuthenticationToken: Access token has expired"));
            Assert.Equal(RcloneProblem.AuthExpired, C("expired_access_token"));
            Assert.Equal(RcloneProblem.AuthExpired, C("couldn't fetch token: unauthorized"));
            Assert.Equal(RcloneProblem.AuthExpired, C("Failed to create file system: oauth2: cannot fetch token: 400 Bad Request Response: {\"error\":\"invalid_grant\"}"));
        }

        [Fact]
        public void Classify_QuotaFull()
        {
            Assert.Equal(RcloneProblem.QuotaFull, C("Failed to copy: path/insufficient_space/"));
            Assert.Equal(RcloneProblem.QuotaFull, C("googleapi: Error 403: The user's Drive storage quota has been exceeded, storageQuotaExceeded"));
            Assert.Equal(RcloneProblem.QuotaFull, C("Failed to copy: insufficientStorage"));
            Assert.Equal(RcloneProblem.QuotaFull, C("quotaLimitReached"));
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
            Assert.Equal(RcloneProblem.Unreachable, C("connection refused: dial tcp 127.0.0.1:443"));
        }

        [Fact]
        public void Classify_None_ForOtherErrors()
        {
            Assert.Equal(RcloneProblem.None, C("Failed to create file system for \"t:\": didn't find section in config file"));
            Assert.Equal(RcloneProblem.None, C("directory not found"));
            Assert.Equal(RcloneProblem.None, C("object not found"));
            Assert.Equal(RcloneProblem.None, C());
        }

        [Fact]
        public void Classify_RateLimiting_IsNotQuotaFull()
        {
            Assert.Equal(RcloneProblem.None, C("userRateLimitExceeded"));
            Assert.Equal(RcloneProblem.None, C("rateLimitExceeded"));
            Assert.Equal(RcloneProblem.None, C("quotaExceeded"));
        }

        [Fact]
        public void Classify_FileNameContaining401_IsNone()
        {
            var r = new RcloneResult();
            r.ErrorEntries.Add(new KeyValuePair<string, string>("Docs/401.pdf", "object not found"));
            r.ErrorEntries.Add(new KeyValuePair<string, string>("Docs/invalid_grant.txt", "object not found"));
            Assert.Equal(RcloneProblem.None, RcloneErrors.Classify(r));
            r.ErrorEntries.Add(new KeyValuePair<string, string>("", "couldn't fetch token: invalid_grant"));
            Assert.Equal(RcloneProblem.AuthExpired, RcloneErrors.Classify(r));
        }

        [Fact]
        public void HandleLine_FillsErrorEntriesSeparately()
        {
            var r = new RcloneResult();
            long total = 0;
            Assert.True(Rclone.HandleLine("{\"level\":\"error\",\"msg\":\"Failed to copy: boom\",\"object\":\"Docs/a.txt\"}", r, null, ref total));
            Assert.True(Rclone.HandleLine("{\"level\":\"error\",\"msg\":\"no object here\"}", r, null, ref total));
            Assert.Equal(2, r.ErrorEntries.Count);
            Assert.Equal("Docs/a.txt", r.ErrorEntries[0].Key);
            Assert.Equal("Failed to copy: boom", r.ErrorEntries[0].Value);
            Assert.Equal("", r.ErrorEntries[1].Key);
            Assert.Equal("Docs/a.txt: Failed to copy: boom", r.Errors[0]);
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
