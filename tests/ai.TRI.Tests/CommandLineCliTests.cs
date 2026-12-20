using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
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
            var j = new MirrorJob { Name = "NAS", Sources = [new JobSource { Path = _env.Folder("Q"), Name = "Q" }], Targets = [new JobTarget { Name = "Z", Path = _env.Folder("Z") }] };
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
            store.Save(new MirrorJob { Name = "NAS", Sources = [new JobSource { Path = _env.Folder("Q"), Name = "Q" }], Targets = [new JobTarget { Name = "Z", Path = _env.Folder("Z") }] }, null);
            var err = new StringWriter();
            Assert.Equal(3, CommandLineCli.Run("NAS", new() { ["ziel"] = "fehlt" }, store, new StringWriter(), err));
            Assert.Contains("Ziel nicht gefunden: fehlt", err.ToString());
        }

        static TargetResult Rep(Resilienz.BackupResult r, bool notConfirmed = false) =>
            new("t1", "Z", notConfirmed ? TargetOutcome.NotConfirmed : Resilienz.TargetJobRunner.ToOutcome(r, false), 0, 0, 0, 0, 0, "", null);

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
            store.Save(new MirrorJob { Name = "NAS", Sources = [new JobSource { Path = _env.Folder("Q"), Name = "Q" }], Targets = [new JobTarget { Name = "Z", Path = zielDir }] }, null);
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

        // ---------- Sichern über --cli job (Stand 8, Task 14; Spec 4.13, U13, U21) ----------

        /// <summary>Kennwörter im Speicher (wie <see cref="IJobSecrets"/> der Plattform, ohne Datei).</summary>
        sealed class MemorySecrets : IJobSecrets
        {
            public readonly Dictionary<Guid, JobSecret> Items = [];
            public JobSecret Read(Guid jobId) => Items.TryGetValue(jobId, out JobSecret? s) ? s : new JobSecret(SecretState.Missing, null);
            public void Write(Guid jobId, string password) => Items[jobId] = new JobSecret(SecretState.Ok, password);
            public void Delete(Guid jobId) => Items.Remove(jobId);
        }

        /// <summary>
        /// Pfade des Sicherungskerns für einen Test: Datenordner und restic-Zwischenspeicher im Testordner, rclone und restic aus tools\ der
        /// Kopie (restic: <paramref name="restic"/> ersetzt ihn, z. B. durch einen fehlenden Pfad). Dispose stellt alles wieder her.
        /// </summary>
        sealed class CorePaths : IDisposable
        {
            readonly string? _data = Resilienz.BackupPaths.DataDirOverride, _rclone = Resilienz.BackupPaths.RcloneOverride,
                _restic = Resilienz.BackupPaths.ResticOverride, _cache = Resilienz.BackupPaths.ResticCacheOverride;

            public CorePaths(TestEnv env)
            {
                string? root = AppContext.BaseDirectory;
                while (root != null && !File.Exists(Path.Combine(root, "tools", "restic.exe"))) root = Path.GetDirectoryName(root);
                Assert.NotNull(root);
                Tools = Path.Combine(root!, "tools");
                Data = env.Folder("daten");
                Resilienz.BackupPaths.DataDirOverride = Data;
                Resilienz.BackupPaths.RcloneOverride = Path.Combine(Tools, "rclone.exe");
                Resilienz.BackupPaths.ResticOverride = Path.Combine(Tools, "restic.exe");
                Resilienz.BackupPaths.ResticCacheOverride = env.Folder("restic-cache");
            }

            public string Tools { get; }
            public string Data { get; }

            public string? Restic
            {
                set => Resilienz.BackupPaths.ResticOverride = value;
            }

            public void Dispose()
            {
                Resilienz.BackupPaths.DataDirOverride = _data;
                Resilienz.BackupPaths.RcloneOverride = _rclone;
                Resilienz.BackupPaths.ResticOverride = _restic;
                Resilienz.BackupPaths.ResticCacheOverride = _cache;
            }
        }

        JobStore Store() => new(new SettingsPlace(_env.SettingsDir, true, true, null));

        /// <summary>Ein Job „sichern“ mit Quelle „Q“ (eine Datei) und einem Zeitreise-Ziel „Z“, gespeichert.</summary>
        BackupJobDefinition TimeTravelJob(JobStore store, string name = "Platte")
        {
            string q = _env.Folder(name + "-Q");
            File.WriteAllText(Path.Combine(q, "a.txt"), "eins");
            var j = new BackupJobDefinition
            {
                Name = name,
                Sources = [new JobSource { Path = q, Name = "Q" }],
                Targets = [new JobTarget { Name = "Z", Path = _env.Folder(name + "-Z") }],
            };
            store.Save(j, null);
            return j;
        }

        /// <summary>Ein Job „sichern“ mit einem verschlüsselten Ziel „T“ (Notfallblatt bestätigt nach <paramref name="confirmed"/>), gespeichert.</summary>
        BackupJobDefinition EncryptedJob(JobStore store, bool confirmed)
        {
            string q = _env.Folder("Tresor-Q");
            File.WriteAllText(Path.Combine(q, "a.txt"), "eins");
            var j = new BackupJobDefinition
            {
                Name = "Tresor",
                SecretStamp = BackupJobDefinition.NewSecretStamp(),
                Sources = [new JobSource { Path = q, Name = "Q" }],
                Targets = [new JobTarget { Name = "T", Path = _env.Folder("Tresor-T"), Store = TargetStore.Encrypted }],
            };
            if (confirmed) Assert.True(j.Confirm(j.Targets[0].Id, j.Fingerprint(j.Targets[0])));
            store.Save(j, null);
            return j;
        }

        /// <summary>Alle Dateien unter <paramref name="dir"/> mit Inhalt (Vergleich vorher/nachher).</summary>
        static string[] Tree(string dir) => Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
            .Select(f => f + ":" + Convert.ToBase64String(File.ReadAllBytes(f))).OrderBy(x => x, StringComparer.Ordinal).ToArray();

        /// <summary>Ein Lauf von Hand (wie im Fenster): richtet den Zeitreise-Ordner für den Job ein.</summary>
        static void RunByHand(JobStore store, BackupJobDefinition j)
        {
            RunResult r = new Resilienz.TargetJobRunner(store, Resilienz.TargetJobRunner.BackupKind)
                .RunAsync(j, RunReason.Manual, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
            Assert.True(r.Targets is { Count: > 0 } && r.Targets.All(t => t.Outcome == TargetOutcome.Ok), r.Summary);
        }

        // --cli job nimmt jeden Job mit Zielen: ein Zeitreise-Ziel läuft (0), aber nur in einen schon für den Job eingerichteten Ordner – einen
        // neuen beansprucht die Kommandozeile nie (F1, 19 mit dem Weg dorthin)
        [Fact]
        public void Cli_BackupJob_TimeTravel_Exit0()
        {
            if (!OperatingSystem.IsWindows()) return;
            JobStore store = Store();
            BackupJobDefinition j = TimeTravelJob(store);
            string z = j.Targets[0].Path;
            using var paths = new CorePaths(_env);

            var output = new StringWriter();
            Assert.Equal(19, CommandLineCli.Run("Platte", [], store, output, new StringWriter()));
            Assert.Contains(Resilienz.TargetJobRunner.NotConfirmedText(j, j.Targets[0]), output.ToString());
            Assert.Empty(Directory.GetFileSystemEntries(z));

            RunByHand(store, j);
            File.WriteAllText(Path.Combine(j.Sources[0].Path, "b.txt"), "zwei");
            output = new StringWriter();
            var error = new StringWriter();
            Assert.Equal(0, CommandLineCli.Run("Platte", [], store, output, error));
            Assert.Equal("zwei", File.ReadAllText(Path.Combine(z, "aktuell", "Q", "b.txt")));
            Assert.Contains("Platte -> Z: ", output.ToString());
            Assert.Equal("", error.ToString());
            // Protokoll lokal (Pfad auf stdout) und am Ziel, eine Zeile im Verlauf
            var history = Resilienz.RunHistory.Read(j.Id.ToString("N"), j.Targets[0].Id);
            Assert.Equal(2, history.Count);
            Assert.Equal(Resilienz.RunKind.Regular, history[^1].Kind);
            Assert.True(File.Exists(history[^1].LogPath));
            Assert.Contains(history[^1].LogPath, output.ToString());
            Assert.Equal(2, Directory.GetFiles(Path.Combine(z, "_archivemanager", "protokolle"), "*.txt").Length);
            // auch über die Id und mit ziel=
            Assert.Equal(0, CommandLineCli.Run(j.Id.ToString("D"), new() { ["ziel"] = "z" }, store, new StringWriter(), new StringWriter()));
        }

        // Fehlfälle wie beim ArchiveManager: rclone fehlt 4, Ziel nicht erreichbar 14, ein anderer Lauf hält die Sperre je Benutzer 15, der
        // Zielordner gehört einem anderen Job 13 – jeweils ohne Änderung am Ziel
        [Fact]
        public void Cli_BackupJob_FailureCodes()
        {
            if (!OperatingSystem.IsWindows()) return;
            JobStore store = Store();
            BackupJobDefinition j = TimeTravelJob(store);
            string z = j.Targets[0].Path;
            using var paths = new CorePaths(_env);
            RunByHand(store, j);
            File.WriteAllText(Path.Combine(j.Sources[0].Path, "b.txt"), "zwei");
            string[] before = Tree(z);

            Resilienz.BackupPaths.RcloneOverride = Path.Combine(_env.Folder("ohne"), "rclone.exe");
            Assert.Equal(4, CommandLineCli.Run("Platte", [], store, new StringWriter(), new StringWriter()));
            Resilienz.BackupPaths.RcloneOverride = Path.Combine(paths.Tools, "rclone.exe");

            using (Resilienz.BackupRunLock.TryAcquire())
                Assert.Equal(15, CommandLineCli.Run("Platte", [], store, new StringWriter(), new StringWriter()));

            BackupJobDefinition other = TimeTravelJob(store, "Zweiter");
            other.Targets[0].Path = z;
            store.Save(other, "Zweiter");
            Assert.Equal(13, CommandLineCli.Run("Zweiter", [], store, new StringWriter(), new StringWriter()));
            Assert.Equal(before, Tree(z));

            string blocker = Path.Combine(_env.Folder("block"), "datei.txt");
            File.WriteAllText(blocker, "x");
            other.Targets[0].Path = Path.Combine(blocker, "ziel");
            store.Save(other, "Zweiter");
            Assert.Equal(14, CommandLineCli.Run("Zweiter", [], store, new StringWriter(), new StringWriter()));
            Assert.Equal(before, Tree(z));
        }

        // Probelauf: ändert am Ziel nichts – weder in einem eingerichteten noch in einem neuen Ordner
        [Fact]
        public void Cli_BackupJob_DryRun_ChangesNothing()
        {
            if (!OperatingSystem.IsWindows()) return;
            JobStore store = Store();
            BackupJobDefinition j = TimeTravelJob(store);
            string z = j.Targets[0].Path;
            using var paths = new CorePaths(_env);

            Assert.Equal(0, CommandLineCli.Run("Platte", new() { ["dryrun"] = "1" }, store, new StringWriter(), new StringWriter()));
            Assert.Empty(Directory.GetFileSystemEntries(z));

            RunByHand(store, j);
            File.WriteAllText(Path.Combine(j.Sources[0].Path, "b.txt"), "zwei");
            File.WriteAllText(Path.Combine(j.Sources[0].Path, "a.txt"), "eins, geändert");
            string[] before = Tree(z);
            Assert.Equal(0, CommandLineCli.Run("Platte", new() { ["dryrun"] = "1" }, store, new StringWriter(), new StringWriter()));
            Assert.Equal(0, CommandLineCli.Run("Platte", new() { ["dryrun"] = "1", ["full"] = "1" }, store, new StringWriter(), new StringWriter()));
            Assert.Equal(before, Tree(z));
            Assert.False(File.Exists(Path.Combine(z, "aktuell", "Q", "b.txt")));
        }

        // Notfallblatt nicht bestätigt: 19 mit dem Weg dorthin – auch als Probelauf und auch, wenn restic fehlt (Vorrang vor 4, F21); nichts am Ziel
        [Fact]
        public void Cli_Encrypted_SheetNotConfirmed_19()
        {
            if (!OperatingSystem.IsWindows()) return;
            JobStore store = Store();
            BackupJobDefinition j = EncryptedJob(store, confirmed: false);
            var secrets = new MemorySecrets();
            secrets.Write(j.Id, "QWERT-ZUPAS-DFGHJ-KLYXC-VBNMQ-WERTZ");
            using var paths = new CorePaths(_env);
            paths.Restic = Path.Combine(_env.Folder("ohne"), "restic.exe");

            var output = new StringWriter();
            Assert.Equal(19, CommandLineCli.Run("Tresor", [], store, output, new StringWriter(), secrets));
            Assert.Contains(Resilienz.TargetJobRunner.NotConfirmedText(j, j.Targets[0]), output.ToString());
            Assert.Equal(19, CommandLineCli.Run("Tresor", new() { ["dryrun"] = "1" }, store, new StringWriter(), new StringWriter(), secrets));
            Assert.Empty(Directory.GetFileSystemEntries(j.Targets[0].Path));
        }

        // Kennwort fehlt bzw. ist auf diesem Rechner nicht lesbar (oder gar keine Kennwortablage): 20, ohne Rückfrage; restic startet nie (hier
        // ein leeres restic.exe – gestartet scheiterte es anders), nichts am Ziel
        [Fact]
        public void Cli_Encrypted_PasswordMissing_20()
        {
            if (!OperatingSystem.IsWindows()) return;
            JobStore store = Store();
            BackupJobDefinition j = EncryptedJob(store, confirmed: true);
            using var paths = new CorePaths(_env);
            string fake = Path.Combine(_env.Folder("leer"), "restic.exe");
            File.WriteAllText(fake, "");
            paths.Restic = fake;

            var secrets = new MemorySecrets();
            var output = new StringWriter();
            Assert.Equal(20, CommandLineCli.Run("Tresor", [], store, output, new StringWriter(), secrets));
            Assert.Contains("Tresor -> T: " + Resilienz.TargetJobRunner.OutcomeText(TargetOutcome.PasswordMissing), output.ToString());
            Assert.Contains(Resilienz.ResticRunner.PasswordMissingText, output.ToString());
            secrets.Items[j.Id] = new JobSecret(SecretState.Unreadable, null);
            output = new StringWriter();
            Assert.Equal(20, CommandLineCli.Run("Tresor", [], store, output, new StringWriter(), secrets));
            Assert.Contains(Resilienz.ResticRunner.PasswordUnreadableText, output.ToString());
            Assert.Equal(20, CommandLineCli.Run("Tresor", new() { ["dryrun"] = "1" }, store, new StringWriter(), new StringWriter(), null));
            Assert.Empty(Directory.GetFileSystemEntries(j.Targets[0].Path));
            // „nicht lesbar“ wird nie überschrieben
            Assert.Equal(SecretState.Unreadable, secrets.Read(j.Id).State);
        }

        // Die gemerkte Sicherung am Ziel passt nicht (hier: beschädigte Bindung): 21, nie still neu angelegt
        [Fact]
        public void Cli_Encrypted_RepoMismatch_21()
        {
            if (!OperatingSystem.IsWindows()) return;
            JobStore store = Store();
            BackupJobDefinition j = EncryptedJob(store, confirmed: true);
            var secrets = new MemorySecrets();
            secrets.Write(j.Id, "QWERT-ZUPAS-DFGHJ-KLYXC-VBNMQ-WERTZ");
            using var paths = new CorePaths(_env);
            string state = Resilienz.BackupPaths.TargetState(j.Id.ToString("N"), j.Targets[0].Id);
            File.WriteAllText(Path.Combine(state, "repo.txt"), "kaputt");

            var output = new StringWriter();
            Assert.Equal(21, CommandLineCli.Run("Tresor", [], store, output, new StringWriter(), secrets));
            Assert.Contains("Tresor -> T: " + Resilienz.TargetJobRunner.OutcomeText(TargetOutcome.RepoMismatch), output.ToString());
            Assert.Empty(Directory.GetFileSystemEntries(j.Targets[0].Path));

            // 0.8.1 (Review T14): die Bindung ist in Ordnung, aber die gemerkte Sicherung fehlt am Ziel (leerer Ordner) – ebenfalls 21, nichts angelegt
            Resilienz.ResticRepo.WriteBinding(j.Id.ToString("N"), j.Targets[0].Id, new Resilienz.RepoBinding { RepoId = new string('a', 64), Tag = "aitri-0011223344556677" });
            output = new StringWriter();
            Assert.Equal(21, CommandLineCli.Run("Tresor", [], store, output, new StringWriter(), secrets));
            Assert.Contains("Tresor -> T: " + Resilienz.TargetJobRunner.OutcomeText(TargetOutcome.RepoMismatch), output.ToString());
            Assert.Empty(Directory.GetFileSystemEntries(j.Targets[0].Path));
        }

        // restic fehlt und ein verschlüsseltes, bestätigtes Ziel soll laufen: 4 vor jedem Lauf, nichts am Ziel
        [Fact]
        public void Cli_Encrypted_ResticMissing_4()
        {
            if (!OperatingSystem.IsWindows()) return;
            JobStore store = Store();
            BackupJobDefinition j = EncryptedJob(store, confirmed: true);
            var secrets = new MemorySecrets();
            secrets.Write(j.Id, "QWERT-ZUPAS-DFGHJ-KLYXC-VBNMQ-WERTZ");
            using var paths = new CorePaths(_env);
            string missing = Path.Combine(_env.Folder("ohne"), "restic.exe");
            paths.Restic = missing;

            var error = new StringWriter();
            Assert.Equal(4, CommandLineCli.Run("Tresor", [], store, new StringWriter(), error, secrets));
            Assert.Contains(L.F("restic fehlt: {0}", missing), error.ToString());
            Assert.Equal(4, CommandLineCli.Run("Tresor", new() { ["dryrun"] = "1" }, store, new StringWriter(), new StringWriter(), secrets));
            Assert.Empty(Directory.GetFileSystemEntries(j.Targets[0].Path));
        }

        // restic wird nur für verschlüsselte Ziele gebraucht: ein Job nur mit Zeitreise läuft ohne restic (0), ebenso ein einzelnes
        // Zeitreise-Ziel (ziel=) eines Jobs, der auch ein verschlüsseltes Ziel hat
        [Fact]
        public void Cli_TimeTravelOnly_ResticMissing_Exit0()
        {
            if (!OperatingSystem.IsWindows()) return;
            JobStore store = Store();
            BackupJobDefinition j = TimeTravelJob(store);
            using var paths = new CorePaths(_env);
            RunByHand(store, j);
            paths.Restic = Path.Combine(_env.Folder("ohne"), "restic.exe");
            File.WriteAllText(Path.Combine(j.Sources[0].Path, "b.txt"), "zwei");

            Assert.Equal(0, CommandLineCli.Run("Platte", [], store, new StringWriter(), new StringWriter()));
            Assert.True(File.Exists(Path.Combine(j.Targets[0].Path, "aktuell", "Q", "b.txt")));

            j.SecretStamp = BackupJobDefinition.NewSecretStamp();
            var tresor = new JobTarget { Name = "T", Path = _env.Folder("Platte-T"), Store = TargetStore.Encrypted };
            j.Targets.Add(tresor);
            Assert.True(j.Confirm(tresor.Id, j.Fingerprint(tresor)));
            store.Save(j, "Platte");
            Assert.Equal(0, CommandLineCli.Run("Platte", new() { ["ziel"] = "Z" }, store, new StringWriter(), new StringWriter()));
            Assert.Equal(4, CommandLineCli.Run("Platte", [], store, new StringWriter(), new StringWriter()));
            Assert.Equal(4, CommandLineCli.Run("Platte", new() { ["ziel"] = "T" }, store, new StringWriter(), new StringWriter()));
            Assert.Empty(Directory.GetFileSystemEntries(tresor.Path));
        }

        static TargetResult Of(TargetOutcome o) => new("t1", "Z", o, 0, 0, 0, 0, 0, "", null);

        // Vorrang 16 > 17 > 18 > 20 > 21 > 19 > 14 > 15 > 13 > 0: je Paar gewinnt der vordere Wert, gleich in welcher Reihenfolge die Ziele stehen
        [Fact]
        public void ExitCode_Precedence()
        {
            (int Code, TargetOutcome Outcome)[] order =
            [
                (16, TargetOutcome.AuthExpired), (17, TargetOutcome.QuotaFull), (18, TargetOutcome.Blocked), (20, TargetOutcome.PasswordMissing),
                (21, TargetOutcome.RepoMismatch), (19, TargetOutcome.NotConfirmed), (14, TargetOutcome.Unreachable),
                (15, TargetOutcome.AlreadyRunning), (13, TargetOutcome.Failed), (0, TargetOutcome.Ok),
            ];
            for (int a = 0; a < order.Length; a++)
            {
                Assert.Equal(order[a].Code, CommandLineCli.ExitCode([Of(order[a].Outcome)]));
                for (int b = a + 1; b < order.Length; b++)
                {
                    Assert.Equal(order[a].Code, CommandLineCli.ExitCode([Of(order[a].Outcome), Of(order[b].Outcome)]));
                    Assert.Equal(order[a].Code, CommandLineCli.ExitCode([Of(order[b].Outcome), Of(order[a].Outcome)]));
                }
            }
            Assert.Equal(16, CommandLineCli.ExitCode([Of(TargetOutcome.AuthMissing)]));
            Assert.Equal(13, CommandLineCli.ExitCode([Of(TargetOutcome.Warnings), Of(TargetOutcome.Ok)]));
            Assert.Equal(13, CommandLineCli.ExitCode([Of(TargetOutcome.Cancelled)]));
            Assert.Equal((20, 21), (CommandLineCli.PasswordExit, CommandLineCli.RepoMismatchExit));
        }

        // U13: jobs.json wird nicht mehr gelesen – ein unbekannter Name gibt 3, liegt die Datei vor, mit einem Hinweis; die Datei bleibt
        // byte-gleich und mit demselben Zeitstempel
        [Fact]
        public void Cli_UnknownName_JobsJsonPresent_Hint_Exit3_FileUntouched()
        {
            if (!OperatingSystem.IsWindows()) return;
            JobStore store = Store();
            TimeTravelJob(store);
            using var paths = new CorePaths(_env);
            string hint = L.T("Aufträge aus jobs.json (CSS ArchiveManager) werden nicht mehr gelesen; bitte als Job „Daten sichern“ neu anlegen.");

            var error = new StringWriter();
            Assert.Equal(3, CommandLineCli.Run("Alt", [], store, new StringWriter(), error));
            Assert.Contains(L.F("Job nicht gefunden: {0}", "Alt"), error.ToString());
            Assert.DoesNotContain(hint, error.ToString());

            string file = Path.Combine(paths.Data, "jobs.json");
            Assert.Equal(file, CommandLineCli.LegacyJobsFile);
            byte[] content = Encoding.UTF8.GetBytes("[ { \"Id\": \"a1\", \"Name\": \"Alt\", \"Sources\": [], \"Targets\": [] } ]");
            File.WriteAllBytes(file, content);
            var stamp = new DateTime(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(file, stamp);
            File.SetCreationTimeUtc(file, stamp);

            error = new StringWriter();
            var output = new StringWriter();
            Assert.Equal(3, CommandLineCli.Run("Alt", new() { ["dryrun"] = "1" }, store, output, error));
            Assert.Contains(L.F("Job nicht gefunden: {0}", "Alt"), error.ToString());
            Assert.Contains(hint, error.ToString());
            Assert.Equal("", output.ToString());
            // ein bekannter Job läuft daneben wie immer und lässt die Datei ebenso in Ruhe
            Assert.Equal(0, CommandLineCli.Run("Platte", new() { ["dryrun"] = "1" }, store, new StringWriter(), new StringWriter()));
            Assert.Equal(content, File.ReadAllBytes(file));
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(file));
            Assert.Equal(stamp, File.GetCreationTimeUtc(file));
            Assert.Equal(["jobs.json"], Directory.GetFiles(paths.Data, "jobs*").Select(Path.GetFileName).ToArray());
        }

        // U21: data= wird angenommen, aber nicht mehr ausgewertet (Warnzeile); der Datenordner bleibt der des Einstellungsorts
        [Fact]
        public void Cli_DataOption_WarningIgnored()
        {
            if (!OperatingSystem.IsWindows()) return;
            JobStore store = Store();
            BackupJobDefinition j = TimeTravelJob(store);
            using var paths = new CorePaths(_env);
            string other = Path.Combine(_env.Data, "anderer-datenordner");
            string warning = L.T("data= wird nicht mehr ausgewertet; es gilt der Einstellungsort.");

            var error = new StringWriter();
            Assert.Equal(0, CommandLineCli.Run("Platte", new() { ["data"] = other, ["dryrun"] = "1" }, store, new StringWriter(), error));
            Assert.Contains(warning, error.ToString());
            Assert.Equal(paths.Data, Resilienz.BackupPaths.DataDirOverride);
            Assert.False(Directory.Exists(other));
            // das Protokoll des Probelaufs liegt im Datenordner des Einstellungsorts
            Assert.NotEmpty(Directory.GetFiles(Path.Combine(paths.Data, "protokolle"), "*.txt", SearchOption.AllDirectories));

            error = new StringWriter();
            Assert.Equal(3, CommandLineCli.Run("Gibt es nicht", new() { ["data"] = other }, store, new StringWriter(), error));
            Assert.Contains(warning, error.ToString());
            Assert.False(Directory.Exists(other));
            // ohne data= keine Warnung
            error = new StringWriter();
            CommandLineCli.Run("Platte", new() { ["dryrun"] = "1" }, store, new StringWriter(), error);
            Assert.DoesNotContain(warning, error.ToString());
            Assert.Empty(Directory.GetFileSystemEntries(j.Targets[0].Path));
        }
    }
}
