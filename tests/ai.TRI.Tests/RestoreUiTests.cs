using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Views;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Stand 8, Task 11: „Wiederherstellen …“ (Spec 4.9) – Dialog über den Ersatz <see cref="FakeBackupHost"/> (Stand, alles oder eine Quelle,
    /// Zielordner, Auftrag), der Auftrag der Warteschlange und die echte Fassung des Hosts mit restic auf Temp-Ordnern.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public sealed class RestoreUiTests : IDisposable
    {
        readonly FakeTargetJobHost _host = new(BackupJobDefinition.Art);
        FakeBackupHost Backup => _host.BackupFake!;

        public RestoreUiTests() => L.Init("de");

        public void Dispose()
        {
            _host.Dispose();
            L.Init(L.Detect());
        }

        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        static T Owned<T>(Window owner) where T : Window
        {
            T? found = null;
            Pump.Until(() => (found = owner.OwnedWindows.OfType<T>().FirstOrDefault(x => x.IsVisible)) != null);
            return found!;
        }

        TargetJobWindow Open()
        {
            var w = new TargetJobWindow(_host);
            w.Show();
            Pump.Until(() => !w.Loading && w.IsVisible);
            Pump.Until(() => !w.Loading);
            return w;
        }

        string Docs => Path.Combine(_host.Root, "Quelle");
        string Pics => Path.Combine(_host.Root, "Bilder");

        /// <summary>Ein gespeicherter Job „Tresor“ mit zwei Quellen und den Zielen (verschlüsselt „Geheim“, auf Wunsch Zeitreise „Platte“).</summary>
        BackupJobDefinition Save(bool encrypted = true, bool timeTravel = false)
        {
            var j = new BackupJobDefinition
            {
                Name = "Tresor", SecretStamp = "0123456789abcdef",
                Sources = [new JobSource { Path = Docs, Name = "Quelle" }, new JobSource { Path = Pics, Name = "Bilder" }],
            };
            if (timeTravel) j.Targets.Add(new JobTarget { Name = "Platte", Path = Path.Combine(_host.Root, "platte") });
            if (encrypted) j.Targets.Add(new JobTarget { Name = "Geheim", Path = Path.Combine(_host.Root, "geheim"), Store = TargetStore.Encrypted });
            foreach (JobTarget t in j.Targets) j.Confirm(t.Id, j.Fingerprint(t));
            _host.Jobs.Save(j, null);
            return j;
        }

        static RestoreDialog Show(RestoreDialog d)
        {
            d.Show();
            Pump.Until(() => d.IsVisible && !d.Loading);
            return d;
        }

        // Aus dem Fenster: Job und verschlüsseltes Ziel gewählt, Stände neueste zuerst (Datum, Rechner, kurze Kennung), dann „eine Quelle“,
        // Zielordner über „Durchsuchen“, Hinweis auf die Struktur; „Wiederherstellen“ prüft den Ordner und startet den Auftrag
        [AvaloniaFact]
        public void RestoreDialog_Steps_SnapshotSourceFolder()
        {
            BackupJobDefinition j = Save();
            TargetJobWindow w = Open();
            Button restore = w.BackupParts.Restore;
            Assert.True(restore.IsVisible);
            Assert.True(restore.IsEnabled);
            Click(restore);
            RestoreDialog d = Owned<RestoreDialog>(w);
            Pump.Until(() => !d.Loading && d.Parts.Snapshots.ItemCount == 2);

            Assert.Contains("Tresor", d.Parts.Choice.SelectedItem!.ToString());
            Assert.Contains("Geheim", d.Parts.Choice.SelectedItem!.ToString());
            Assert.Equal(["snapshots:Geheim"], Backup.Calls);
            var rows = d.Parts.Snapshots.Items.Cast<object>().Select(x => x.ToString()!).ToList();
            Assert.Contains("RECHNER-B", rows[0]);
            Assert.Contains("bbbbbbbb", rows[0]);
            Assert.DoesNotContain(new string('b', 9), rows[0]);
            Assert.Contains("RECHNER-A", rows[1]);
            Assert.Contains(FakeBackupHost.Newer.TimeUtc.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture), rows[0]);
            Assert.Equal(0, d.Parts.Snapshots.SelectedIndex);   // Vorgabe: der neueste
            Assert.True(d.Parts.All.IsChecked);
            Assert.False(d.Parts.Source.IsEnabled);

            d.Parts.Snapshots.SelectedIndex = 1;
            d.Parts.One.IsChecked = true;
            Pump.Until(() => d.Parts.Source.IsEnabled);
            d.Parts.Source.SelectedIndex = 1;   // „Bilder“
            string to = Path.Combine(_host.Root, "zurueck");
            _host.Folders.Enqueue(to);
            Click(d.Parts.Browse);
            Pump.Until(() => d.Parts.Folder.Text == to);
            // die Struktur der Sicherung: Laufwerk als erster Ordner
            Pump.Until(() => d.Parts.Structure.Text?.Contains(Path.Combine(to, Pics[..1], Pics[3..])) == true);

            Click(d.Parts.Start);
            Pump.Until(() => !d.IsVisible);
            Assert.Equal(["Geheim:" + FakeBackupHost.Older.Id + ":" + Pics + ":" + to], Backup.Restores);
            Assert.Contains("dest:" + to, Backup.Calls);
            w.Close();
        }

        // Ein Zeitreise-Ziel: kein restic, sondern der Hinweis auf „Vergleichen“ und „Kopie holen“; Wechsel auf das verschlüsselte Ziel lädt
        [AvaloniaFact]
        public void RestoreDialog_UnencryptedTarget_HintCompare()
        {
            BackupJobDefinition only = Save(encrypted: false, timeTravel: true);
            RestoreDialog d = Show(new RestoreDialog(_host, only.Id));
            Assert.Contains("Vergleichen", d.Parts.Hint.Text);
            Assert.Contains("Kopie holen", d.Parts.Hint.Text);
            Assert.True(d.Parts.Hint.IsVisible);
            Assert.False(d.Parts.Start.IsEnabled);
            Assert.False(d.Parts.Snapshots.IsEnabled);
            Assert.Empty(Backup.Calls);
            d.Close();

            _host.Jobs.Delete(only);
            BackupJobDefinition both = Save(encrypted: true, timeTravel: true);
            // vom Fenster gewählt: das verschlüsselte Ziel zuerst
            d = Show(new RestoreDialog(_host, both.Id));
            Pump.Until(() => d.Parts.Snapshots.ItemCount == 2);
            Assert.Contains("Geheim", d.Parts.Choice.SelectedItem!.ToString());
            Assert.False(d.Parts.Hint.IsVisible);
            // Wechsel auf das Zeitreise-Ziel: Hinweis, Stände weg, nichts zu starten
            d.Parts.Choice.SelectedItem = d.Parts.Choice.Items.Cast<object>().Single(x => x.ToString()!.Contains("Platte"));
            Pump.Until(() => d.Parts.Hint.IsVisible);
            Assert.Equal(0, d.Parts.Snapshots.ItemCount);
            Assert.False(d.Parts.Start.IsEnabled);
            Assert.Equal(["snapshots:Geheim"], Backup.Calls);
            d.Close();

            // das Fenster bietet „Wiederherstellen …“ auch dann an (der Dialog sagt, wie es geht)
            TargetJobWindow w = Open();
            Assert.True(w.BackupParts.Restore.IsEnabled);
            w.Close();
        }

        // Der Zielordner wird vor dem Start geprüft (nicht leer → Grund, nichts gestartet); danach ein Auftrag der Warteschlange
        [AvaloniaFact]
        public void RestoreDialog_StartsQueueJob()
        {
            BackupJobDefinition j = Save();
            string full = Path.Combine(_host.Root, "voll");
            Backup.Destination = dir => dir == full ? "Der Ordner ist nicht leer." : null;
            RestoreDialog d = Show(new RestoreDialog(_host, j.Id));
            Pump.Until(() => d.Parts.Snapshots.ItemCount == 2);

            // ohne Ordner: Hinweis, keine Prüfung
            Click(d.Parts.Start);
            Pump.Until(() => d.Parts.Message.Text?.Length > 0);
            Assert.Empty(Backup.Restores);
            Assert.DoesNotContain(Backup.Calls, c => c.StartsWith("dest:", StringComparison.Ordinal));

            d.Parts.Folder.Text = full;
            Click(d.Parts.Start);
            Pump.Until(() => d.Parts.Message.Text == "Der Ordner ist nicht leer.");
            Assert.True(d.IsVisible);
            Assert.Empty(Backup.Restores);
            Assert.True(d.Parts.Start.IsEnabled);

            string to = Path.Combine(_host.Root, "neu");
            d.Parts.Folder.Text = to;
            Click(d.Parts.Start);
            Pump.Until(() => !d.IsVisible);
            Assert.Equal(["Geheim:" + FakeBackupHost.Newer.Id + "::" + to], Backup.Restores);

            // inzwischen entfernter Job: nichts gestartet, Grund sichtbar
            d = Show(new RestoreDialog(_host, j.Id));
            Pump.Until(() => d.Parts.Snapshots.ItemCount == 2);
            _host.Jobs.Delete(j);
            d.Parts.Folder.Text = Path.Combine(_host.Root, "noch");
            Click(d.Parts.Start);
            Pump.Until(() => d.Parts.Message.Text?.Contains("nicht mehr") == true);
            Assert.Single(Backup.Restores);
            d.Close();
        }

        // Der Auftrag: Fertig mit Zahl der Dateien; Hinweise einzelner Einträge → mit Problemen; Abbruch → „unvollständig“; Fehler → Grund
        [AvaloniaFact]
        public void RestoreQueueJob_DoneCancelledFailed()
        {
            var queue = new JobQueue(new AutoSkipPrompt(), TimeSpan.FromMilliseconds(20));
            var done = new RestoreQueueJob("Tresor", @"D:\zurueck", (progress, warning, ct) =>
            {
                progress("Hole …");
                return 3;
            });
            queue.Enqueue(done);
            Assert.True(done.Completion.Wait(10000));
            Assert.Equal(JobState.Done, done.State);
            Assert.Equal(3, done.Files);
            Assert.Contains("3", done.ResultText);
            Assert.Contains(@"D:\zurueck", done.Title);

            var issues = new RestoreQueueJob("Tresor", @"D:\z2", (progress, warning, ct) =>
            {
                warning("eine Datei nicht");
                return 1;
            });
            queue.Enqueue(issues);
            Assert.True(issues.Completion.Wait(10000));
            Assert.Equal(JobState.DoneWithIssues, issues.State);

            using var started = new ManualResetEventSlim();
            var cancelled = new RestoreQueueJob("Tresor", @"D:\z3", (progress, warning, ct) =>
            {
                started.Set();
                Task.Delay(Timeout.Infinite, ct).GetAwaiter().GetResult();
                return 0;
            });
            queue.Enqueue(cancelled);
            Assert.True(started.Wait(10000));
            queue.Cancel(cancelled);
            Assert.True(cancelled.Completion.Wait(10000));
            Assert.Equal(JobState.Cancelled, cancelled.State);
            Assert.Equal(RestoreQueueJob.CancelledText, cancelled.ResultText);
            Assert.Contains(cancelled.Issues, i => i.Message == RestoreQueueJob.CancelledText);
            Assert.Null(cancelled.Files);

            var failed = new RestoreQueueJob("Tresor", @"D:\z4", (progress, warning, ct) => throw new InvalidOperationException("Das Kennwort fehlt."));
            queue.Enqueue(failed);
            Assert.True(failed.Completion.Wait(10000));
            Assert.Equal(JobState.Failed, failed.State);
            Assert.Contains("Das Kennwort fehlt.", failed.ResultText);
        }

        // Stände laden hängt (restic antwortet nicht): Fenster bedienbar, Laden abbrechbar, auch Schließen geht
        [AvaloniaFact]
        public void RestoreDialog_SnapshotsHang_UiResponsive()
        {
            BackupJobDefinition j = Save();
            Backup.Snapshots = (_, _) => new TaskCompletionSource<IReadOnlyList<SnapshotInfo>>().Task;   // kommt nie zurück
            var d = new RestoreDialog(_host, j.Id);
            d.Show();
            Pump.Until(() => d.Loading && d.Parts.LoadCancel.IsVisible);
            Assert.True(d.Parts.LoadCancel.IsEnabled);
            Assert.False(d.Parts.Start.IsEnabled);
            Assert.True(d.Parts.Cancel.IsEnabled);
            Click(d.Parts.LoadCancel);
            Pump.Until(() => !d.Loading);
            Assert.False(d.Parts.LoadCancel.IsVisible);
            Assert.Contains("abgebrochen", d.Parts.Message.Text);
            Assert.False(d.Parts.Start.IsEnabled);
            d.Close();

            d = new RestoreDialog(_host, j.Id);
            d.Show();
            Pump.Until(() => d.Loading);
            Click(d.Parts.Cancel);
            Pump.Until(() => !d.IsVisible);
            Assert.Empty(Backup.Restores);

            // Fehler beim Laden (z. B. Kennwort fehlt): Grund sichtbar, nichts zu starten
            Backup.Snapshots = (_, _) => Task.FromException<IReadOnlyList<SnapshotInfo>>(new InvalidOperationException("Das Kennwort des Jobs fehlt auf diesem Rechner."));
            d = Show(new RestoreDialog(_host, j.Id));
            Assert.Contains("fehlt auf diesem Rechner", d.Parts.Message.Text);
            Assert.False(d.Parts.Start.IsEnabled);
            d.Close();
        }

        // backup.restore: Kategorie „Resilienz“, ohne Jobs nicht verfügbar (mit Grund); in der echten App öffnet er den Dialog
        [AvaloniaFact]
        public void RestoreCommand_OpensDialog_NotWithoutJobs()
        {
            var r = new CommandRegistry();
            BackupCommands.Register(r);
            CommandDef def = r.All.Single(x => x.Id == "backup.restore");
            Assert.Equal(("Wiederherstellen …", "Resilienz"), (def.Name, def.Category));
            var ui = new FakeUiHost();
            var services = new AppServices { Visits = new VisitStore(), Favorites = new Favorites(), Keys = KeyMap.FromTemplate("commander") };
            var c = new CommandContext { Ws = null!, Platform = new FakePlatform(), Ui = ui, Services = services };
            Assert.False(r.CanExecute("backup.restore", c));
            Assert.Equal("Jobs lassen sich hier nicht einrichten.", r.WhyNot("backup.restore", c));
            services.Jobs = _host.Jobs;
            Task<bool> run = r.ExecuteAsync("backup.restore", c);
            Pump.Until(() => run.IsCompleted);
            Assert.True(run.Result);
            Assert.Equal(["OpenRestoreAsync"], ui.Calls);

            using var env = new TestEnv();
            AppRuntime rt = env.Start();
            MainWindow main = App.CreateMainWindow(rt);
            main.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            _ = rt.Commands.ExecuteAsync("backup.restore", main.NewContext());
            RestoreDialog d = Owned<RestoreDialog>(main);
            Pump.Until(() => !d.Loading);
            Assert.Equal("Es gibt noch keinen Sicherungs-Job mit Zielen.", d.Parts.Message.Text);
            Assert.False(d.Parts.Start.IsEnabled);
            d.Close();
            main.Close();
        }

        [AvaloniaFact]
        public void RestoreDialog_AccessKeysUnique_AutomationNames()
        {
            BackupJobDefinition j = Save(encrypted: true, timeTravel: true);
            var counts = new Dictionary<string, int>();
            foreach (string lang in new[] { "de", "en" })
            {
                L.Init(lang);
                foreach ((string name, Control dialog) in new (string, Control)[]
                {
                    ("Wiederherstellen", new RestoreDialog(_host, j.Id)),
                    ("Wiederherstellen ohne Wahl", new RestoreDialog(_host)),
                    ("Fenster", new TargetJobWindow(_host)),
                })
                {
                    var keys = dialog.GetLogicalDescendants().OfType<ContentControl>().Select(c => c.Content).OfType<string>()
                        .Where(t => t.Contains('_')).Select(t => char.ToUpperInvariant(t[t.IndexOf('_') + 1])).ToList();
                    Assert.True(keys.Count == keys.Distinct().Count(), lang + " " + name + ": " + string.Join(",", keys));
                    if (lang == "de") counts[name] = keys.Count;
                    else Assert.True(counts[name] == keys.Count, name + ": de " + counts[name] + ", en " + keys.Count);
                    foreach (Button b in dialog.GetLogicalDescendants().OfType<Button>())
                        Assert.True(b.Content is string s && s.Contains('_'), lang + " " + name + ": Knopf ohne Zugriffstaste " + b.Content);
                    var labelled = dialog.GetLogicalDescendants().OfType<Label>().Select(l => l.Target).OfType<Control>().ToHashSet();
                    foreach (Control input in dialog.GetLogicalDescendants().OfType<Control>()
                                 .Where(x => x is TextBox or ComboBox or ListBox or NumericUpDown))
                        Assert.True(labelled.Contains(input) || !string.IsNullOrEmpty(AutomationProperties.GetName(input)),
                            lang + " " + name + ": " + input.GetType().Name + " ohne Namen");
                }
            }
        }
    }

    /// <summary>
    /// Die echte Fassung von <see cref="IBackupHost"/> für „Wiederherstellen“ mit restic auf Temp-Ordnern: Stände, Prüfung des Ordners, Auftrag
    /// in einer eigenen Warteschlange, fehlendes Kennwort. Setzt die Pfade des Sicherungskerns: allein, wie die Tests der Kommandozeile.
    /// </summary>
    [Collection(CommandLineCollection.Name)]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public sealed class RestoreHostTests : IDisposable
    {
        const string Pw = "QWERT-ZUPAS-DFGHJ-KLYXC-VBNMQ-WERTZ";
        readonly string _dir = Path.Combine(Path.GetTempPath(), "aitri-restorehost-" + Guid.NewGuid().ToString("N"));
        readonly string? _data = Resilienz.BackupPaths.DataDirOverride, _restic = Resilienz.BackupPaths.ResticOverride,
            _cache = Resilienz.BackupPaths.ResticCacheOverride, _rclone = Resilienz.BackupPaths.RcloneOverride;

        public RestoreHostTests()
        {
            L.Init("de");
            Directory.CreateDirectory(_dir);
            string? root = AppContext.BaseDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "tools", "restic.exe"))) root = Path.GetDirectoryName(root);
            Assert.NotNull(root);
            Resilienz.BackupPaths.ResticOverride = Path.Combine(root!, "tools", "restic.exe");
            Resilienz.BackupPaths.RcloneOverride = Path.Combine(root!, "tools", "rclone.exe");
            Resilienz.BackupPaths.DataDirOverride = Folder("daten");
            Resilienz.BackupPaths.ResticCacheOverride = Folder("cache");
        }

        public void Dispose()
        {
            Resilienz.BackupPaths.DataDirOverride = _data;
            Resilienz.BackupPaths.ResticOverride = _restic;
            Resilienz.BackupPaths.RcloneOverride = _rclone;
            Resilienz.BackupPaths.ResticCacheOverride = _cache;
            L.Init(L.Detect());
            try { Directory.Delete(_dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        string Folder(string name) => Directory.CreateDirectory(Path.Combine(_dir, name)).FullName;

        sealed class MemorySecrets : IJobSecrets
        {
            public readonly Dictionary<Guid, string> Values = [];
            public JobSecret Read(Guid jobId) => Values.TryGetValue(jobId, out string? v) ? new JobSecret(SecretState.Ok, v) : new JobSecret(SecretState.Missing, null);
            public void Write(Guid jobId, string password) => Values[jobId] = password;
            public void Delete(Guid jobId) => Values.Remove(jobId);
        }

        [Fact]
        public async Task BackupHost_RealRestic_SnapshotsCheckRestore()
        {
            var secrets = new MemorySecrets();
            var store = new JobStore(Folder("einstellungen"));
            var host = new UiHost.BackupHost(null, store, secrets);
            CancellationToken ct = TestContext.Current.CancellationToken;

            string src = Folder("quelle");
            File.WriteAllText(Path.Combine(src, "a.txt"), "eins");
            var t = new JobTarget { Name = "Geheim", Path = Folder("geheim"), Store = TargetStore.Encrypted };
            var job = new BackupJobDefinition { Name = "Tresor", SecretStamp = "0123456789abcdef", Sources = [new JobSource { Path = src, Name = "quelle" }], Targets = [t] };
            store.Save(job, null);

            // ohne Kennwort: klarer Grund (restic startet nicht)
            var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => host.SnapshotsAsync(job, t, ct));
            Assert.Contains("fehlt auf diesem Rechner", missing.Message);

            // ein Stand mit der Marke des Jobs, wie der Lauf ihn anlegt
            secrets.Write(job.Id, Pw);
            Resilienz.BackupTarget bt = Resilienz.TargetJobRunner.ToBackupJob(job).Targets[0];
            string repo = Resilienz.ResticRepo.Init(bt, Pw, new Resilienz.Progress());
            await host.BindAsync(job.Id, t.Id, repo, null);
            string list = Path.Combine(_dir, "liste.bin");
            File.WriteAllBytes(list, new UTF8Encoding(false).GetBytes(Path.Combine(src, "a.txt") + "\0"));
            Resilienz.ResticResult r = Resilienz.Restic.For(bt, Pw).Run(
                ["backup", "--files-from-raw", list, "--tag", Resilienz.ResticRepo.DefaultTag(Resilienz.TargetJobRunner.ToBackupJob(job))], new Resilienz.Progress());
            Assert.True(r.ExitCode == 0, string.Join(" | ", r.Errors));

            SnapshotInfo snap = Assert.Single(await host.SnapshotsAsync(job, t, ct));
            Assert.Equal(r.SnapshotId, snap.Id);

            // Zielordner: in der Quelle bzw. nicht leer abgelehnt; neu in Ordnung
            Assert.NotNull(await host.CheckDestinationAsync(job, t, Path.Combine(src, "x")));
            string full = Folder("voll");
            File.WriteAllText(Path.Combine(full, "b.txt"), "b");
            Assert.Contains("nicht leer", await host.CheckDestinationAsync(job, t, full));
            string to = Path.Combine(_dir, "zurueck");
            Assert.Null(await host.CheckDestinationAsync(job, t, to));

            // der Auftrag in einer eigenen Warteschlange: Job, Ziel und Kennwort frisch, Datei wieder da
            var queue = new JobQueue(new AutoSkipPrompt(), TimeSpan.FromMilliseconds(20));
            RestoreQueueJob work = host.NewRestoreJob(job, t, snap.Id, null, to);
            queue.Enqueue(work);
            await work.Completion.WaitAsync(TimeSpan.FromMinutes(2), ct);
            Assert.True(work.State == JobState.Done, work.State + ": " + string.Join(" | ", work.Issues.Select(i => i.Message)));
            Assert.Equal(1, work.Files);
            string restored = Path.Combine(to, src[..1], src[3..], "a.txt");
            Assert.Equal("eins", File.ReadAllText(restored));

            // in einen nicht leeren Ordner: gescheitert mit Grund, nichts überschrieben
            RestoreQueueJob again = host.NewRestoreJob(job, t, snap.Id, null, full);
            queue.Enqueue(again);
            await again.Completion.WaitAsync(TimeSpan.FromMinutes(2), ct);
            Assert.Equal(JobState.Failed, again.State);
            Assert.Contains("nicht leer", again.ResultText);
            Assert.Equal("b", File.ReadAllText(Path.Combine(full, "b.txt")));

            // Ziel inzwischen entfernt: abgelehnt
            store.Update(job.Id, x =>
            {
                ((TargetJob)x).Targets.Clear();
                return true;
            });
            var gone = await Assert.ThrowsAsync<InvalidOperationException>(() => host.SnapshotsAsync(job, t, ct));
            Assert.Contains("nicht mehr", gone.Message);
        }
    }
}
