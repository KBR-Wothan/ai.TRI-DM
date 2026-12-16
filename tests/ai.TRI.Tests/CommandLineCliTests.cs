using System;
using System.Collections.Generic;
using System.IO;
using Aitri.Testing;
using Xunit;

namespace Aitri.Tests
{
    /// <summary><c>ai.TRI.exe --cli job …</c> (Kommandozeile des ArchiveManagers, Plan U4): Aufruf zerlegen, Job finden, Fehlfälle.</summary>
    [Collection(CommandLineCollection.Name)]
    public sealed class CommandLineCliTests : IDisposable
    {
        readonly TestEnv _env = new();

        public CommandLineCliTests() => L.Init("de");

        public void Dispose()
        {
            L.Init(L.Detect());
            _env.Dispose();
        }

        [Fact]
        public void TryParse_JobWithOptions()
        {
            Assert.True(CommandLineCli.TryParse(["--cli", "job", "NAS", "ziel=Platte", "full=1", "dryrun=1"], out string name, out Dictionary<string, string> o));
            Assert.Equal("NAS", name);
            Assert.Equal(("Platte", "1", "1"), (o["ziel"], o["FULL"], o["dryrun"]));
        }

        [Theory]
        [InlineData("--cli")]
        [InlineData("--cli job")]
        [InlineData("--cli lauf NAS")]
        [InlineData("--cli job NAS ohnewert")]
        public void TryParse_Wrong(string line) =>
            Assert.False(CommandLineCli.TryParse(line.Split(' '), out _, out _));

        [Fact]
        public void Find_ByNameOrId()
        {
            var store = new JobStore(new SettingsPlace(_env.SettingsDir, true, true, null));
            var j = new MirrorJob { Name = "NAS", Sources = [new MirrorSource { Path = _env.Folder("Q"), Name = "Q" }], Targets = [new MirrorTarget { Name = "Z", Path = _env.Folder("Z") }] };
            store.Save(j, null);
            Assert.Equal(j.Id, CommandLineCli.Find(store, "nas")!.Id);
            Assert.Equal(j.Id, CommandLineCli.Find(store, j.Id.ToString("N"))!.Id);
            Assert.Equal(j.Id, CommandLineCli.Find(store, j.Id.ToString("D"))!.Id);
            Assert.Null(CommandLineCli.Find(store, "Gibt es nicht"));
        }

        [Fact]
        public void Run_NotWindows_Fails()
        {
            if (OperatingSystem.IsWindows()) return;
            var store = new JobStore(new SettingsPlace(_env.SettingsDir, true, true, null));
            var err = new StringWriter();
            Assert.Equal(13, CommandLineCli.Run("NAS", [], store, new StringWriter(), err));
            Assert.Contains("nur unter Windows", err.ToString());
        }

        [Fact]
        public void Run_InboxJob_PointsToJobSwitch()
        {
            if (!OperatingSystem.IsWindows()) return;
            var store = new JobStore(new SettingsPlace(_env.SettingsDir, true, true, null));
            store.Save(new InboxJob { Name = "Belege", InputDir = _env.Folder("E"), ArchiveRoot = _env.Folder("A") }, null);
            var err = new StringWriter();
            Assert.Equal(3, CommandLineCli.Run("Belege", [], store, new StringWriter(), err));
            Assert.Contains("--job", err.ToString());
        }

        [Fact]
        public void Run_UnknownTarget_3()
        {
            if (!OperatingSystem.IsWindows()) return;
            var store = new JobStore(new SettingsPlace(_env.SettingsDir, true, true, null));
            store.Save(new MirrorJob { Name = "NAS", Sources = [new MirrorSource { Path = _env.Folder("Q"), Name = "Q" }], Targets = [new MirrorTarget { Name = "Z", Path = _env.Folder("Z") }] }, null);
            var err = new StringWriter();
            Assert.Equal(3, CommandLineCli.Run("NAS", new() { ["ziel"] = "fehlt" }, store, new StringWriter(), err));
            Assert.Contains("Ziel nicht gefunden: fehlt", err.ToString());
        }

        static TargetResult Rep(Resilienz.BackupResult r, bool notConfirmed = false) =>
            new("t1", "Z", notConfirmed ? TargetOutcome.NotConfirmed : Resilienz.MirrorJobRunner.ToOutcome(r, false), 0, 0, 0, 0, 0, "", null);

        // E16: 19 = Ziel nicht bestätigt; Vorrang 16 > 17 > 18 > 19 > 14 > 15 > 13 > 0, Warnungen bleiben 13
        [Fact]
        public void ExitCode_NotConfirmed19_Precedence()
        {
            var nc = Rep(Resilienz.BackupResult.Failed, notConfirmed: true);
            Assert.Equal(19, CommandLineCli.ExitCode([nc]));
            Assert.Equal(19, CommandLineCli.ExitCode([Rep(Resilienz.BackupResult.Ok), nc]));
            Assert.Equal(19, CommandLineCli.ExitCode([Rep(Resilienz.BackupResult.TargetUnreachable), nc]));
            Assert.Equal(19, CommandLineCli.ExitCode([Rep(Resilienz.BackupResult.AlreadyRunning), nc]));
            Assert.Equal(19, CommandLineCli.ExitCode([Rep(Resilienz.BackupResult.Warnings), nc]));
            Assert.Equal(16, CommandLineCli.ExitCode([Rep(Resilienz.BackupResult.AuthExpired), nc]));
            Assert.Equal(17, CommandLineCli.ExitCode([Rep(Resilienz.BackupResult.QuotaFull), nc]));
            Assert.Equal(18, CommandLineCli.ExitCode([Rep(Resilienz.BackupResult.Blocked), nc]));
            Assert.Equal(13, CommandLineCli.ExitCode([Rep(Resilienz.BackupResult.Warnings)]));
            Assert.Equal(14, CommandLineCli.ExitCode([Rep(Resilienz.BackupResult.TargetUnreachable), Rep(Resilienz.BackupResult.AlreadyRunning)]));
            Assert.Equal(0, CommandLineCli.ExitCode([Rep(Resilienz.BackupResult.Ok)]));
            Assert.Equal(13, CommandLineCli.ExitCode([new TargetResult("t1", "Z", TargetOutcome.Cancelled, 0, 0, 0, 0, 0, "", null)]));
        }

        // R4 über --cli job: ein unbestätigtes Ziel läuft nicht (rclone wird nie aufgerufen), Rückgabe 19 – auch als Abgleich
        [Fact]
        public void Run_UnconfirmedTarget_19()
        {
            if (!OperatingSystem.IsWindows()) return;
            var store = new JobStore(new SettingsPlace(_env.SettingsDir, true, true, null));
            string zielDir = _env.Folder("Z");
            File.WriteAllText(Path.Combine(_env.Folder("Q"), "a.txt"), "eins");
            store.Save(new MirrorJob { Name = "NAS", Sources = [new MirrorSource { Path = _env.Folder("Q"), Name = "Q" }], Targets = [new MirrorTarget { Name = "Z", Path = zielDir }] }, null);
            string? rclone = Resilienz.BackupPaths.RcloneOverride, data = Resilienz.BackupPaths.DataDirOverride;
            // rclone muss nur vorhanden sein: ein abgelehntes Ziel ruft ihn nie auf
            string fake = Path.Combine(_env.Folder("werkzeug"), "rclone.exe");
            File.WriteAllText(fake, "");
            Resilienz.BackupPaths.RcloneOverride = fake;
            Resilienz.BackupPaths.DataDirOverride = _env.Folder("daten");
            try
            {
                var output = new StringWriter();
                Assert.Equal(19, CommandLineCli.Run("NAS", [], store, output, new StringWriter()));
                Assert.Contains("NAS -> Z: " + L.T("nicht bestätigt"), output.ToString());
                Assert.Equal(19, CommandLineCli.Run("NAS", new() { ["full"] = "1" }, store, new StringWriter(), new StringWriter()));
                Assert.Equal(19, CommandLineCli.Run("NAS", new() { ["ziel"] = "z" }, store, new StringWriter(), new StringWriter()));
                Assert.Empty(Directory.GetFileSystemEntries(zielDir));

                // ein Probelauf wird nie abgelehnt (hier scheitert er nur am leeren rclone)
                output = new StringWriter();
                Assert.NotEqual(19, CommandLineCli.Run("NAS", new() { ["dryrun"] = "1" }, store, output, new StringWriter()));
                Assert.DoesNotContain(L.T("nicht bestätigt"), output.ToString());
                Assert.Empty(Directory.GetFileSystemEntries(zielDir));

                // Probelauf des Abgleichlaufs (full=1 dryrun=1) wie bisher erlaubt: kein Aufruffehler (5), nie abgelehnt; hier scheitert nur rclone (13)
                output = new StringWriter();
                Assert.Equal(13, CommandLineCli.Run("NAS", new() { ["dryrun"] = "1", ["full"] = "1" }, store, output, new StringWriter()));
                Assert.DoesNotContain(L.T("nicht bestätigt"), output.ToString());
                Assert.Empty(Directory.GetFileSystemEntries(zielDir));
            }
            finally
            {
                Resilienz.BackupPaths.RcloneOverride = rclone;
                Resilienz.BackupPaths.DataDirOverride = data;
            }
        }
    }
}
