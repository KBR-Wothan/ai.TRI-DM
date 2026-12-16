using System.Collections.Generic;
using Xunit;

namespace Aitri.Resilienz.Tests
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

        // U17/F3: ein voller lokaler oder Netz-Datenträger kommt als Windows-Fehlertext von rclone (englisch, je nach System auch deutsch)
        [Fact]
        public void Classify_LocalDiskFull()
        {
            Assert.Equal(RcloneProblem.QuotaFull, C(@"Failed to copy: write \\?\E:\ziel\aktuell\Q\a.bin.5eab9d55.csam-partial: There is not enough space on the disk."));
            Assert.Equal(RcloneProblem.QuotaFull, C("Failed to copy: write E:\\x: Auf dem Datenträger ist nicht genügend Speicherplatz vorhanden."));
            Assert.Equal(RcloneProblem.QuotaFull, C("Failed to copy: write /mnt/x: no space left on device"));
            // ein Dateiname mit diesem Text macht keinen vollen Datenträger
            var r = new RcloneResult { ExitCode = 1 };
            r.ErrorEntries.Add(new KeyValuePair<string, string>("not enough space on the disk.txt", "Failed to copy: open not enough space on the disk.txt: Access is denied."));
            Assert.Equal(RcloneProblem.None, RcloneErrors.Classify(r));
        }

        [Fact]
        public void Classify_Blocked()
        {
            Assert.Equal(RcloneProblem.Blocked, C("Failed to create file system: AADSTS65001: The user has not consented"));
            Assert.Equal(RcloneProblem.Blocked, C("error: AADSTS65001: The user or administrator has not consented – admin consent required"));
            // R22: „admin consent“ zählt nur zusammen mit einem Entra-Code (AADSTS…) in derselben Meldung
            Assert.Equal(RcloneProblem.Blocked, C("AADSTS90094: Need admin consent"));
            Assert.Equal(RcloneProblem.None, C("error: Need admin consent"));
            Assert.Equal(RcloneProblem.None, C("admin consent required"));
            Assert.Equal(RcloneProblem.None, C("admin_consent"));
        }

        // ---------- R22: Namen aus Dateipfaden machen keine Fehlerart ----------

        static RcloneResult Entry(string obj, string msg, params string[] args)
        {
            var r = new RcloneResult { ExitCode = 1 };
            r.Args.AddRange(args);
            r.ErrorEntries.Add(new KeyValuePair<string, string>(obj, msg));
            r.Errors.Add(obj.Length > 0 ? obj + ": " + msg : msg);
            if (obj.Length > 0) r.FailedRel.Add(obj);
            return r;
        }

        const string Locked = ": The process cannot access the file because it is being used by another process.";

        [Fact]
        public void Classify_FileNameInMessage_IsNone()
        {
            Assert.Equal(RcloneProblem.None, RcloneErrors.Classify(Entry("Docs/Admin consent.pdf", @"open \\?\C:\q\Docs\Admin consent.pdf" + Locked)));
            Assert.Equal(RcloneProblem.None, RcloneErrors.Classify(Entry("Docs/token expired.docx", @"open \\?\C:\q\Docs\token expired.docx" + Locked)));
            Assert.Equal(RcloneProblem.None, RcloneErrors.Classify(Entry("Docs/TOKEN EXPIRED.docx", @"open C:/q/Docs/token expired.docx" + Locked)));
            Assert.Equal(RcloneProblem.None, RcloneErrors.Classify(Entry("Docs/invalid_grant.txt", "failed to open source object: open Docs/invalid_grant.txt: Access is denied.")));
            Assert.Equal(RcloneProblem.None, RcloneErrors.Classify(Entry("Docs/insufficient_space", @"read \\?\C:\q\Docs\insufficient_space: I/O error")));
        }

        [Fact]
        public void Classify_FolderNameInMessage_IsNone()
        {
            Assert.Equal(RcloneProblem.None, RcloneErrors.Classify(Entry("admin consent/x.txt", @"open \\?\C:\q\admin consent\x.txt" + Locked)));
            Assert.Equal(RcloneProblem.None, RcloneErrors.Classify(Entry("token expired/x.txt", @"open \\?\C:\q\Token Expired\x.txt" + Locked)));
            // der Quellordner selbst steht nicht im Objekt, aber in den Argumenten des Aufrufs
            Assert.Equal(RcloneProblem.None, RcloneErrors.Classify(Entry("x.txt", @"open \\?\C:\q\token expired\Docs\x.txt" + Locked,
                "copy", @"C:\q\token expired\Docs", "test:ziel/aktuell/Docs", "--files-from-raw", @"C:\daten\liste.txt")));
        }

        [Fact]
        public void Classify_AttemptLineRepeatingFileMessage_NamesRemoved()
        {
            var r = Entry("Docs/token expired.docx", @"open \\?\C:\q\Docs\token expired.docx" + Locked);
            r.ErrorEntries.Add(new KeyValuePair<string, string>("", @"Attempt 1/1 failed with 1 errors and: open \\?\C:\q\Docs\token expired.docx" + Locked));
            Assert.Equal(RcloneProblem.None, RcloneErrors.Classify(r));
        }

        [Fact]
        public void Classify_RealAccountErrorOnFile_StillRecognized()
        {
            Assert.Equal(RcloneProblem.AuthExpired, RcloneErrors.Classify(Entry("Docs/a.txt", "couldn't fetch token: invalid_grant")));
            Assert.Equal(RcloneProblem.QuotaFull, RcloneErrors.Classify(Entry("Docs/a.txt", "upload failed: path/insufficient_space/..")));
            Assert.Equal(RcloneProblem.Blocked, RcloneErrors.Classify(Entry("Docs/a.txt", "AADSTS65001: The user or administrator has not consented")));
            // Namen werden nur ganz entfernt: eine Datei „e“ oder ein Ordner „grant“ zerstören die Meldung nicht
            Assert.Equal(RcloneProblem.AuthExpired, RcloneErrors.Classify(Entry("Docs/e", "couldn't fetch token: invalid_grant: maybe token expired?")));
            Assert.Equal(RcloneProblem.AuthExpired, RcloneErrors.Classify(Entry("grant/x.txt", "oauth2: invalid_grant")));
            // Fehler ohne Objekt: unverändert
            Assert.Equal(RcloneProblem.AuthExpired, RcloneErrors.Classify(Entry("", "couldn't fetch token: invalid_grant")));
        }

        [Fact]
        public void WithoutNames_RemovesWholePathAndEachName()
        {
            Assert.Equal(@"open \\?\C:\q\*: x", RcloneErrors.WithoutNames(@"open \\?\C:\q\Docs\Admin consent.pdf: x", new[] { "Docs/Admin consent.pdf" }, null));
            Assert.Equal("open *: x", RcloneErrors.WithoutNames("open Docs/Admin consent.pdf: x", new[] { "Docs/Admin consent.pdf" }, null));
            Assert.Equal("tokens: *", RcloneErrors.WithoutNames("tokens: Token", new[] { "token" }, null));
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
            Assert.Equal(16, BackupCli.ExitCode(new[] { BackupResult.Warnings, BackupResult.TargetUnreachable, BackupResult.AuthExpired }));
            Assert.Equal(15, BackupCli.ExitCode(new[] { BackupResult.Ok, BackupResult.AlreadyRunning }));
            Assert.Equal(0, BackupCli.ExitCode(new[] { BackupResult.Ok }));
            Assert.Equal(16, BackupCli.ExitCode(new[] { BackupResult.AuthMissing }));
            Assert.Equal(17, BackupCli.ExitCode(new[] { BackupResult.Failed, BackupResult.QuotaFull, BackupResult.Blocked }));
            Assert.Equal(18, BackupCli.ExitCode(new[] { BackupResult.Blocked, BackupResult.TargetUnreachable }));
            Assert.Equal(14, BackupCli.ExitCode(new[] { BackupResult.Failed, BackupResult.TargetUnreachable, BackupResult.AlreadyRunning }));
            Assert.Equal(13, BackupCli.ExitCode(new[] { BackupResult.Ok, BackupResult.Failed }));
        }
    }
}
