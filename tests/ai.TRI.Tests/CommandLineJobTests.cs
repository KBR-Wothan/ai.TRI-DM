using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Testing;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Die Tests der Kommandozeile setzen beim Aufbau der Laufzeit ohne Fenster die Sprache (global) – sie laufen allein, nicht neben den Tests
    /// der Oberfläche.
    /// </summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class CommandLineCollection
    {
        public const string Name = "Kommandozeile";
    }

    /// <summary>
    /// <c>ai.TRI.exe --job "&lt;Name&gt;"</c> (Konzept 5.1 „Kommandozeile“): Job prüfen, an einen Infobereich-Prozess übergeben oder selbst
    /// ausführen, Zusammenfassung und Protokollpfad ausgeben, Rückgabewert nach <see cref="RunOutcome"/>. Einstellungsorte nur in Temp-Ordnern.
    /// </summary>
    [Collection(CommandLineCollection.Name)]
    [SupportedOSPlatform("windows")]
    public sealed class CommandLineJobTests : IDisposable
    {
        readonly TestEnv _env = new();

        public void Dispose()
        {
            L.Init(L.Detect());
            _env.Dispose();
        }

        /// <summary>Ein Job des Belegeingangs mit leerem Eingang und leerem Archiv im Testordner, gespeichert im Einstellungsort.</summary>
        void SaveJob(string settingsDir, string name)
            => new JobStore(new SettingsPlace(settingsDir, true, true, null))
                .Save(new InboxJob { Name = name, InputDir = _env.Folder(name + " Eingang"), ArchiveRoot = _env.Folder(name + " Archiv") }, null);

        static string LogDir(string settingsDir, string job) => Path.Combine(settingsDir, JobStore.FolderName, job, RunLog.FolderName);

        [Fact]
        public async Task CommandLine_UnknownJob_2()
        {
            SaveJob(_env.SettingsDir, "Belege");
            HeadlessRuntime rt = HeadlessRuntime.Create(_env.ExeDir);
            Assert.Equal(_env.SettingsDir, rt.SettingsDir);
            var output = new StringWriter();
            var error = new StringWriter();

            int exit = await CommandLineJob.RunAsync("Gibt es nicht", rt, output, error);

            Assert.Equal(2, exit);
            Assert.Contains("Gibt es nicht", error.ToString());
            Assert.False(Directory.Exists(Path.Combine(_env.SettingsDir, JobStore.FolderName, "Gibt es nicht")));
            Assert.False(Directory.Exists(LogDir(_env.SettingsDir, "Belege")));
        }

        /// <summary>Kennwort je Job (Task 5): die Laufzeit ohne Fenster legt es unter Sicherung\kennwort im Einstellungsort ab.</summary>
        [Fact]
        public void Headless_JobSecrets_InSettingsBackupFolder()
        {
            HeadlessRuntime rt = HeadlessRuntime.Create(_env.ExeDir);
            IJobSecrets secrets = Assert.IsType<Aitri.Platform.Windows.WinJobSecrets>(rt.JobSecrets);
            var id = Guid.NewGuid();
            secrets.Write(id, "TESTA-TESTB-TESTC-TESTD-TESTE-TESTF");
            // je Windows-Benutzer eine Datei (Schlussprüfung B-I2): <JobId>.<Benutzerschlüssel>.pass
            string key = Aitri.Platform.Windows.WinJobSecrets.UserKey(System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value);
            Assert.True(File.Exists(Path.Combine(_env.SettingsDir, "Sicherung", "kennwort", id.ToString("N") + "." + key + ".pass")));
            Assert.Equal(SecretState.Ok, secrets.Read(id).State);
            secrets.Delete(id);
            Assert.Equal(SecretState.Missing, secrets.Read(id).State);
        }

        [Fact]
        public async Task CommandLine_EmptyInput_0_LogWritten()
        {
            SaveJob(_env.SettingsDir, "Belege privat");
            HeadlessRuntime rt = HeadlessRuntime.Create(_env.ExeDir);
            var output = new StringWriter();
            var error = new StringWriter();

            int exit = await CommandLineJob.RunAsync("Belege privat", rt, output, error);

            Assert.True(exit == 0, "Rückgabe " + exit + ": " + output + error);
            string log = Assert.Single(Directory.GetFiles(LogDir(rt.SettingsDir, "Belege privat"), "*.csv"));
            Assert.Contains(log, output.ToString());
            Assert.Equal("", error.ToString());
            Assert.NotNull(JobStatus.Load(rt.Jobs.DirOf("Belege privat")).LastRunUtc);
            Assert.False(rt.Host.IsBusy("Belege privat"));
        }

        /// <summary>Läuft ein Infobereich-Prozess für diesen Einstellungsort, führt er den Lauf aus; die Kommandozeile gibt sein Ergebnis aus.</summary>
        [Fact]
        public async Task CommandLine_HandsOverToServer()
        {
            SaveJob(_env.SettingsDir, "Belege");
            HeadlessRuntime rt = HeadlessRuntime.Create(_env.ExeDir);
            string trayLog = Path.Combine(_env.Root, "Protokoll des Infobereichs.csv");
            var runner = new FakeJobRunner
            {
                Result = (j, r) => new RunResult(RunOutcome.KiSkipped, 2, 0, 0, 0, 2, 0, 0, null, "Vom Infobereich: Zustimmung fehlt.", trayLog),
            };
            var trayHost = new JobHost(new JobStore(new SettingsPlace(rt.SettingsDir, true, true, null)), [runner]);
            using var server = new JobChannelServer(JobChannelClient.PipeName(rt.SettingsDir), trayHost);
            server.Start();
            var output = new StringWriter();
            var error = new StringWriter();

            int exit = await CommandLineJob.RunAsync("Belege", rt, output, error);

            Assert.Equal(4, exit);   // KiSkipped
            Assert.Equal(("Belege", RunReason.CommandLine), runner.Calls.Single());
            Assert.Contains("Vom Infobereich: Zustimmung fehlt.", output.ToString());
            Assert.Contains(trayLog, output.ToString());
            Assert.False(Directory.Exists(LogDir(rt.SettingsDir, "Belege")));   // dieser Prozess lief nicht selbst
        }

        /// <summary>
        /// Ein langlebiger Prozess ohne Fenster (Infobereich) liest ki.json zu Beginn jedes Laufs neu: im Fenster geänderte KI-Einstellungen
        /// gelten ab dem nächsten Lauf.
        /// </summary>
        [Fact]
        public async Task Headless_KiJsonChangedBetweenRuns_NextRunUsesIt()
        {
            static KiSettings Ki(string model) => new()
            {
                Providers = { new KiProviderConfig { Id = "claude", Name = "Claude", Kind = KiProviderKind.Anthropic } },
                Routes = { [KiFeature.Inbox] = new KiRoute { ProviderId = "claude", Model = model } },
            };
            _env.Store.Save(KiSettings.FileName, Ki("modell-1"));
            SaveJob(_env.SettingsDir, "Belege");
            HeadlessRuntime rt = HeadlessRuntime.Create(_env.ExeDir, null, (c, s) => new FakeKiProvider());
            string Model() => rt.Ki.Settings.Routes[KiFeature.Inbox].Model;
            Assert.Equal("modell-1", Model());

            _env.Store.Save(KiSettings.FileName, Ki("modell-2"));   // im Fenster geändert, der Infobereich läuft weiter
            Assert.Equal("modell-1", Model());                      // erst der nächste Lauf
            RunResult r = await rt.Host.RunAsync("Belege", RunReason.Schedule, TestContext.Current.CancellationToken);
            Assert.Equal(RunOutcome.Done, r.Outcome);
            Assert.Equal("modell-2", Model());
        }

        /// <summary>
        /// Die Laufzeit ohne Fenster kennt beide Arten mit Zielen: <c>--job</c> startet einen Job „sichern“ und einen Job „spiegeln“. Einen neuen
        /// Zielordner beansprucht ein Lauf ohne Fenster nie (F1) – erst nach einem Lauf von Hand sichert <c>--job</c>.
        /// </summary>
        [Fact]
        public async Task Headless_RegistersBothKinds()
        {
            string? rclone = Resilienz.BackupPaths.RcloneOverride, data = Resilienz.BackupPaths.DataDirOverride;
            Resilienz.BackupPaths.RcloneOverride = Rclone();
            Resilienz.BackupPaths.DataDirOverride = _env.Folder("daten");
            try
            {
                var store = new JobStore(new SettingsPlace(_env.SettingsDir, true, true, null));
                string quelle = _env.Folder("Quelle");
                File.WriteAllText(Path.Combine(quelle, "a.txt"), "eins");
                string sicherung = _env.Folder("Sicherung"), spiegel = _env.Folder("Spiegel");
                store.Save(new BackupJobDefinition
                {
                    Name = "Sichern",
                    Sources = [new JobSource { Path = quelle, Name = "Quelle" }],
                    Targets = [new JobTarget { Name = "Platte", Path = sicherung }],
                }, null);
                var mirror = new MirrorJob { Name = "Verteilen", Sources = [new JobSource { Path = quelle, Name = "Quelle" }], Targets = [new JobTarget { Name = "NAS", Path = spiegel }] };
                Assert.True(mirror.Confirm(mirror.Targets[0].Id, mirror.Fingerprint(mirror.Targets[0])));
                store.Save(mirror, null);
                HeadlessRuntime rt = HeadlessRuntime.Create(_env.ExeDir);
                CancellationToken ct = TestContext.Current.CancellationToken;

                // ohne Fenster: der neue Zielordner wird nicht beansprucht
                var output = new StringWriter();
                var error = new StringWriter();
                int exit = await CommandLineJob.RunAsync("Sichern", rt, output, error);
                Assert.True(exit == 2, "Rückgabe " + exit + ": " + output + error);
                Assert.Contains("noch nicht eingerichtet", output.ToString() + error);
                Assert.Empty(Directory.GetFileSystemEntries(sicherung));

                RunResult manual = await rt.Host.RunAsync("Sichern", RunReason.Manual, ct);
                Assert.True(manual.Outcome == RunOutcome.Done, manual.Outcome + ": " + manual.Summary);

                File.WriteAllText(Path.Combine(quelle, "a.txt"), "eins, geändert");
                File.SetLastWriteTime(Path.Combine(quelle, "a.txt"), DateTime.Now.AddMinutes(1));
                output = new StringWriter();
                error = new StringWriter();
                exit = await CommandLineJob.RunAsync("Sichern", rt, output, error);
                Assert.True(exit == 0, "Rückgabe " + exit + ": " + output + error);
                Assert.Equal("eins, geändert", File.ReadAllText(Path.Combine(sicherung, "aktuell", "Quelle", "a.txt")));
                Assert.NotEmpty(Directory.GetFiles(Path.Combine(sicherung, "versionen"), "a.txt", SearchOption.AllDirectories));

                output = new StringWriter();
                error = new StringWriter();
                exit = await CommandLineJob.RunAsync("Verteilen", rt, output, error);
                Assert.True(exit == 0, "Rückgabe " + exit + ": " + output + error);
                Assert.Equal("eins, geändert", File.ReadAllText(Path.Combine(spiegel, "Quelle", "a.txt")));
            }
            finally
            {
                Resilienz.BackupPaths.RcloneOverride = rclone;
                Resilienz.BackupPaths.DataDirOverride = data;
            }
        }

        /// <summary>Das rclone des Repos bzw. der Testkopie (tools\rclone.exe über dem Testordner).</summary>
        static string Rclone()
        {
            for (string? d = AppContext.BaseDirectory; d != null; d = Path.GetDirectoryName(d))
            {
                string exe = Path.Combine(d, "tools", "rclone.exe");
                if (File.Exists(exe)) return exe;
            }
            throw new InvalidOperationException("tools\\rclone.exe nicht gefunden");
        }

        [Theory]
        [InlineData(RunOutcome.Done, 0)]
        [InlineData(RunOutcome.DoneWithErrors, 1)]
        [InlineData(RunOutcome.KiSkipped, 4)]
        [InlineData(RunOutcome.Busy, 3)]
        [InlineData(RunOutcome.Failed, 1)]
        [InlineData(RunOutcome.InvalidJob, 2)]
        public void CommandLine_ExitCodes(RunOutcome outcome, int exit) => Assert.Equal(exit, CommandLineJob.ExitCode(outcome));

        /// <summary>
        /// Die gebaute exe aus einer Temp-Kopie mit portable.txt (Einstellungsort daneben, nie der echte): <c>--job</c> arbeitet ohne Fenster,
        /// endet von selbst mit 0 und nennt das Protokoll.
        /// </summary>
        [Fact]
        public async Task CommandLine_Exe_Smoke()
        {
            string exeDir = Path.Combine(_env.Root, "programm");
            CopyProgram(AppContext.BaseDirectory, exeDir);
            File.WriteAllText(Path.Combine(exeDir, SettingsLocation.PortableMarker), "");
            string settings = Path.Combine(exeDir, SettingsLocation.PortableFolder);
            SaveJob(settings, "Belege Test");

            var psi = new ProcessStartInfo(Path.Combine(exeDir, "ai.TRI.exe"))
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true,
                WorkingDirectory = exeDir,
            };
            psi.ArgumentList.Add("--job");
            psi.ArgumentList.Add("Belege Test");
            CancellationToken ct = TestContext.Current.CancellationToken;
            using Process p = Process.Start(psi)!;
            Task<string> stdout = p.StandardOutput.ReadToEndAsync(ct);
            Task<string> stderr = p.StandardError.ReadToEndAsync(ct);
            bool exited = true;
            try
            {
                await p.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
            }
            catch (TimeoutException)
            {
                exited = false;
                p.Kill(entireProcessTree: true);
            }
            Assert.True(exited, "ai.TRI --job endete nicht von selbst (Fenster offen?)");

            string output = await stdout, errors = await stderr;
            Assert.True(p.ExitCode == 0, "Rückgabe " + p.ExitCode + ": " + output + errors);
            string log = Assert.Single(Directory.GetFiles(LogDir(settings, "Belege Test"), "*.csv"));
            Assert.Contains(log, output);
        }

        /// <summary>
        /// Kopiert das Programm aus dem Testordner: ai.TRI.exe mit Laufzeitangaben, alle Bibliotheken und die Windows-Teile unter runtimes (die
        /// ai.TRI.deps.json verlangt sie), ohne die anderen Plattformen.
        /// </summary>
        internal static void CopyProgram(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string f in Directory.EnumerateFiles(from))
            {
                string name = Path.GetFileName(f);
                if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || name.StartsWith("ai.TRI.", StringComparison.OrdinalIgnoreCase))
                    File.Copy(f, Path.Combine(to, name));
            }
            string arch = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
            foreach (string rid in new[] { "win", "win-" + arch })
            {
                string src = Path.Combine(from, "runtimes", rid);
                if (!Directory.Exists(src)) continue;
                foreach (string f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
                {
                    string target = Path.Combine(to, "runtimes", rid, Path.GetRelativePath(src, f));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(f, target);
                }
            }
            Assert.True(File.Exists(Path.Combine(to, "ai.TRI.exe")));
        }
    }
}
