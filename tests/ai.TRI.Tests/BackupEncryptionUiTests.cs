using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    /// Die Oberfläche der Verschlüsselung über einen Ersatz des Sicherungskerns (ohne restic): Speichern, Probe, Verbinden, Notfallblatt,
    /// Kennwort ändern und eingeben. Kein Kennwort steht in <see cref="Calls"/>.
    /// </summary>
    sealed class FakeBackupHost : IBackupHost
    {
        /// <summary>Das abgelegte Kennwort, wenn ein Test nichts anderes einträgt.</summary>
        public const string Password = "ABCDE-FGHJK-LMNPQ-RSTUV-WXYZ2-34567";

        readonly JobStore _jobs;
        public FakeBackupHost(JobStore jobs) => _jobs = jobs;

        public readonly List<string> Calls = [];
        public readonly Dictionary<Guid, JobSecret> Secrets = [];
        public Func<JobTarget, CancellationToken, Task<RepoProbe>>? Probe;
        public int Probes;
        public Func<JobTarget, string, RepoConnect>? Connect;
        public readonly List<string> ConnectPasswords = [];
        public Func<BackupJobDefinition, string, PasswordEntryCheck>? Check;
        public readonly List<string> CheckedPasswords = [];
        public Func<CancellationToken, Task<string>>? Sheet;
        public readonly List<string> SheetPasswords = [];
        public readonly Queue<string?> SavePaths = new();
        public string? Blocker;
        public string? ChangedTo;
        public Func<BackupJobDefinition, JobTarget, JobTarget, string?>? Same;
        public readonly List<OldKeyHit> Kept = [];

        public Task<RepoProbe> ProbeAsync(JobTarget t, CancellationToken ct)
        {
            Probes++;
            Calls.Add("probe:" + t.Path);
            return Probe?.Invoke(t, ct) ?? Task.FromResult(new RepoProbe(TargetFolderState.Empty, ""));
        }

        public Task<RepoConnect> ConnectAsync(JobTarget t, string password, CancellationToken ct)
        {
            Calls.Add("connect:" + t.Path);
            ConnectPasswords.Add(password);
            return Task.FromResult(Connect?.Invoke(t, password) ?? new RepoConnect(null, new string('a', 64), []));
        }

        public Task<PasswordEntryCheck> CheckPasswordAsync(BackupJobDefinition job, string password, CancellationToken ct)
        {
            Calls.Add("check:" + job.Name);
            CheckedPasswords.Add(password);
            return Task.FromResult(Check?.Invoke(job, password) ?? new PasswordEntryCheck(true, null, []));
        }

        public Task<string> SheetHtmlAsync(BackupJobDefinition job, string password, CancellationToken ct)
        {
            Calls.Add("sheet:" + job.Name);
            SheetPasswords.Add(password);
            return Sheet?.Invoke(ct) ?? Task.FromResult("<html>" + job.Name + "</html>");
        }

        public Task SaveSheetAsync(string path, string html)
        {
            Calls.Add("save-sheet:" + path);
            return Task.CompletedTask;
        }

        /// <summary>Wird vor jedem Lesen des Kennworts aufgerufen (z. B. ein Kennwortwechsel genau dazwischen).</summary>
        public Action? BeforeRead;

        public Task<JobSecret> ReadSecretAsync(Guid jobId)
        {
            BeforeRead?.Invoke();
            return Task.FromResult(Secrets.TryGetValue(jobId, out JobSecret? s) ? s : new JobSecret(SecretState.Ok, Password));
        }

        /// <summary>Wird nach dem Ablegen des Kennworts aufgerufen (z. B. um das Speichern danach scheitern zu lassen).</summary>
        public Action? AfterWrite;

        public Task WriteSecretAsync(Guid jobId, string password)
        {
            Calls.Add("write:" + jobId);
            Secrets[jobId] = new JobSecret(SecretState.Ok, password);
            AfterWrite?.Invoke();
            return Task.CompletedTask;
        }

        public Task<string?> PasswordChangeBlockerAsync(BackupJobDefinition job) => Task.FromResult(Blocker);

        public Task<string> ChangePasswordAsync(Guid jobId, string newPassword, IProgress<string> progress, CancellationToken ct)
        {
            Calls.Add("change:" + jobId);
            ChangedTo = newPassword;
            progress.Report("Schritt 1");
            // wie PasswordChange.Run: neuer Kennwortstand im gespeicherten Job, neues Kennwort abgelegt
            Assert.True(_jobs.Update(jobId, j =>
            {
                ((BackupJobDefinition)j).SecretStamp = "fedcba9876543210";
                return true;
            }));
            Secrets[jobId] = new JobSecret(SecretState.Ok, newPassword);
            return Task.FromResult("Das Kennwort ist geändert. Bitte jetzt das neue Notfallblatt speichern und bestätigen.");
        }

        public Task<string?> PickSavePathAsync(Window owner, string suggestedName)
        {
            Calls.Add("pick:" + suggestedName);
            return Task.FromResult(SavePaths.Count > 0 ? SavePaths.Dequeue() : null);
        }

        /// <summary>Löschen des Kennworts scheitert mit dieser Ausnahme.</summary>
        public Exception? DeleteFails;

        public Task DeleteSecretAsync(Guid jobId)
        {
            Calls.Add("delete:" + jobId);
            if (DeleteFails != null) return Task.FromException(DeleteFails);
            Secrets.Remove(jobId);
            return Task.CompletedTask;
        }

        public Task<string?> SameRepositoryAsync(BackupJobDefinition job, JobTarget before, JobTarget after, CancellationToken ct)
        {
            Calls.Add("same:" + before.Path + ">" + after.Path);
            return Task.FromResult(Same?.Invoke(job, before, after));
        }

        /// <summary>Merken der verbundenen Sicherung scheitert mit dieser Ausnahme.</summary>
        public Exception? BindFails;

        public Task BindAsync(Guid jobId, string targetId, string repoId, string? tag)
        {
            Calls.Add("bind:" + targetId + ":" + repoId + ":" + tag);
            if (BindFails != null) return Task.FromException(BindFails);
            return Task.CompletedTask;
        }

        /// <summary>Marken der verbundenen Sicherung (B-M10); null = keine Bindung.</summary>
        public RepoTags? TagsOfRepo = new("aitri-0011223344556677", "aitri-0011223344556677", ["aitri-0011223344556677"]);

        public Task<RepoTags> TagsAsync(BackupJobDefinition job, JobTarget t, CancellationToken ct)
        {
            Calls.Add("tags:" + t.Id);
            return TagsOfRepo is { } r ? Task.FromResult(r) : Task.FromException<RepoTags>(new InvalidOperationException("Dieses Ziel hat noch keine verbundene Sicherung."));
        }

        public Task RetagAsync(Guid jobId, string targetId, string tag)
        {
            Calls.Add("retag:" + targetId + ":" + tag);
            // wie der echte Host: erst unbestätigt, dann die Marke
            _jobs.Update(jobId, j =>
            {
                foreach (JobTarget x in j is BackupJobDefinition b ? b.Targets : []) if (x.Id == targetId) x.Confirmed = "";
                return true;
            });
            return Task.CompletedTask;
        }

        // ---------- Wiederherstellen (Task 11) ----------

        /// <summary>Zwei Stände: der neuere zuerst.</summary>
        public static readonly SnapshotInfo Newer = new(new string('b', 64), new DateTime(2026, 12, 16, 9, 30, 0, DateTimeKind.Utc), "RECHNER-B", []),
            Older = new(new string('a', 64), new DateTime(2026, 12, 1, 18, 0, 0, DateTimeKind.Utc), "RECHNER-A", []);

        /// <summary>Stände je Ziel; null = <see cref="Newer"/>, <see cref="Older"/>.</summary>
        public Func<JobTarget, CancellationToken, Task<IReadOnlyList<SnapshotInfo>>>? Snapshots;
        /// <summary>Prüfung des Zielordners; null = in Ordnung.</summary>
        public Func<string, string?>? Destination;
        /// <summary>Gestartete Wiederherstellungen: „Ziel:Stand:Quelle:Ordner“.</summary>
        public readonly List<string> Restores = [];

        public Task<IReadOnlyList<SnapshotInfo>> SnapshotsAsync(BackupJobDefinition job, JobTarget t, CancellationToken ct)
        {
            Calls.Add("snapshots:" + t.Name);
            return Snapshots?.Invoke(t, ct) ?? Task.FromResult<IReadOnlyList<SnapshotInfo>>([Newer, Older]);
        }

        public Task<string?> CheckDestinationAsync(BackupJobDefinition job, JobTarget t, string dir)
        {
            Calls.Add("dest:" + dir);
            return Task.FromResult(Destination?.Invoke(dir));
        }

        public void StartRestore(BackupJobDefinition job, JobTarget t, string snapshotId, string? includePath, string dir)
        {
            Calls.Add("restore:" + job.Name);
            Restores.Add(t.Name + ":" + snapshotId + ":" + includePath + ":" + dir);
        }

        /// <summary>„Trotzdem speichern“: neuer Kennwortstand und Vermerk scheitern mit dieser Ausnahme.</summary>
        public Exception? KeepFails;

        public Task KeepKeysAsync(Guid jobId, IReadOnlyList<OldKeyHit> keys)
        {
            Calls.Add("keep:" + jobId);
            if (KeepFails != null) return Task.FromException(KeepFails);
            Kept.AddRange(keys);
            Assert.True(_jobs.Update(jobId, j =>
            {
                ((BackupJobDefinition)j).SecretStamp = "5555666677778888";
                return true;
            }));
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Stand 8, Task 10: verschlüsselte Ziele anlegen und verbinden, Notfallblatt, Kennwort ändern und eingeben, Löschen mit Kennwort, Ort eines
    /// verschlüsselten Ziels – über den Ersatz <see cref="FakeBackupHost"/>.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public sealed class BackupEncryptionUiTests : IDisposable
    {
        const string Typed = "Mein-eigenes-Kennwort-42";
        readonly FakeTargetJobHost _host = new(BackupJobDefinition.Art);
        FakeBackupHost Backup => _host.BackupFake!;

        public BackupEncryptionUiTests() => L.Init("de");

        public void Dispose()
        {
            _host.Dispose();
            L.Init(L.Detect());
        }

        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        static Button Find(Control root, string text) =>
            root.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == L.T(text));

        static T Owned<T>(Window owner) where T : Window
        {
            T? found = null;
            Pump.Until(() => (found = owner.OwnedWindows.OfType<T>().FirstOrDefault(x => x.IsVisible)) != null);
            return found!;
        }

        TargetJobDialog Dialog(TargetJob? job)
        {
            var d = new TargetJobDialog(job, _host);
            d.Show();
            return d;
        }

        TargetJobWindow Open()
        {
            var w = new TargetJobWindow(_host);
            w.Show();
            Pump.Until(() => !w.Loading && w.IsVisible);
            Pump.Until(() => !w.Loading);
            return w;
        }

        /// <summary>Ein gespeicherter Job mit einem verschlüsselten Ziel (Kennwortstand gesetzt), auf Wunsch mit bestätigtem Notfallblatt.</summary>
        BackupJobDefinition SaveEncrypted(string name = "Tresor", bool confirmed = false)
        {
            var j = new BackupJobDefinition
            {
                Name = name, SecretStamp = "0123456789abcdef",
                Sources = [new JobSource { Path = Path.Combine(_host.Root, "Quelle"), Name = "Quelle" }],
                Targets = [new JobTarget { Name = "Geheim", Path = Path.Combine(_host.Root, "geheim"), Store = TargetStore.Encrypted }],
            };
            if (confirmed) j.Confirm(j.Targets[0].Id, j.Fingerprint(j.Targets[0]));
            _host.Jobs.Save(j, null);
            return j;
        }

        /// <summary>Neuer Job „Neu“ mit einer Quelle, Ablage neuer Ziele „verschlüsselt“; dann „Ordner als Ziel“ mit <paramref name="folder"/>.</summary>
        TargetJobDialog NewJobAddEncrypted(string folder)
        {
            TargetJobDialog d = Dialog(null);
            d.Parts.Name.Text = "Neu";
            _host.Folders.Enqueue(Path.Combine(_host.Root, "Quelle"));
            Click(Find(d, "_Quelle hinzufügen …"));
            Pump.Until(() => d.Draft.Sources.Count == 1);
            Assert.True(d.Options.Encrypted.IsEnabled);
            d.Options.Encrypted.IsChecked = true;
            _host.Folders.Enqueue(folder);
            Click(Find(d, "_Ordner als Ziel …"));
            return d;
        }

        [AvaloniaFact]
        public void NewEncryptedTarget_GeneratesPassword_NothingStoredOnCancel()
        {
            string folder = Path.Combine(_host.Root, "leer");
            TargetJobDialog d = NewJobAddEncrypted(folder);
            // leerer Ordner: neues Kennwort – Vorgabe „erzeugen“; Abbrechen fügt nichts hinzu
            EncryptedTargetDialog pw = Owned<EncryptedTargetDialog>(d);
            Assert.True(pw.Parts.Generate.IsChecked);
            Assert.False(pw.Parts.Password.IsEffectivelyVisible);
            Click(pw.Parts.Cancel);
            Pump.Until(() => !pw.IsVisible && !d.Working);
            Assert.Empty(d.Draft.Targets);
            Assert.Equal(["probe:" + folder], Backup.Calls);

            _host.Folders.Enqueue(folder);
            Click(Find(d, "_Ordner als Ziel …"));
            pw = Owned<EncryptedTargetDialog>(d);
            Click(pw.Parts.Ok);
            Pump.Until(() => d.Draft.Targets.Count == 1);
            Assert.Equal(TargetStore.Encrypted, d.Draft.Targets[0].Store);
            Assert.Matches("^[0-9a-f]{16}$", ((BackupJobDefinition)d.Draft).SecretStamp);
            Assert.Contains("Notfallblatt nicht bestätigt", d.Parts.Targets.ItemsSource!.Cast<string>().Single());

            // Dialog verworfen: kein Kennwort abgelegt, kein Job gespeichert
            Click(Find(d, "Ab_brechen"));
            Pump.Until(() => !d.IsVisible);
            Assert.DoesNotContain(Backup.Calls, c => c.StartsWith("write:", StringComparison.Ordinal));
            Assert.Empty(Backup.Secrets);
            Assert.Empty(_host.Jobs.All());
        }

        // gespeichert: erst das Kennwort, dann der Job (mit Kennwortstand), danach das Notfallblatt mit diesem Kennwort
        [AvaloniaFact]
        public void NewEncryptedTarget_Saved_SecretWritten_SheetShown()
        {
            TargetJobDialog d = NewJobAddEncrypted(Path.Combine(_host.Root, "leer"));
            Click(Owned<EncryptedTargetDialog>(d).Parts.Ok);
            Pump.Until(() => d.Draft.Targets.Count == 1);
            Click(d.Parts.Save);
            EmergencySheetDialog sheet = Owned<EmergencySheetDialog>(d);
            BackupJobDefinition saved = _host.LoadBackup("Neu");
            Assert.Matches("^[0-9a-f]{16}$", saved.SecretStamp);
            Assert.Contains("write:" + saved.Id, Backup.Calls);
            Pump.Until(() => sheet.Ready);
            string password = Backup.Secrets[saved.Id].Value!;
            Assert.Null(JobPasswords.EntryError(password));
            Assert.Equal([password], Backup.SheetPasswords);
            Assert.DoesNotContain(Backup.Calls, c => c.Contains(password, StringComparison.Ordinal));
            Assert.DoesNotContain(password, File.ReadAllText(Directory.GetFiles(_host.Root, "*.json", SearchOption.AllDirectories).Single()));
            Click(sheet.Parts.Cancel);
            Pump.Until(() => !d.IsVisible);
            Assert.False(_host.LoadBackup("Neu").IsConfirmed(saved.Targets[0]));
        }

        /// <summary>
        /// 0.8.1 (Review T10 M8, Testlücke): Das neue Kennwort ist abgelegt, dann scheitert das Speichern des Jobs (inzwischen gibt es einen Job
        /// gleichen Namens) – das Kennwort wird wieder entfernt, der Grund steht im Dialog, kein Blatt.
        /// </summary>
        [AvaloniaFact]
        public void NewEncryptedTarget_SaveFailsAfterSecret_SecretRemoved()
        {
            TargetJobDialog d = NewJobAddEncrypted(Path.Combine(_host.Root, "leer"));
            Click(Owned<EncryptedTargetDialog>(d).Parts.Ok);
            Pump.Until(() => d.Draft.Targets.Count == 1);
            Backup.AfterWrite = () => _host.Jobs.Save(new BackupJobDefinition
            {
                Name = "Neu",
                Sources = [new JobSource { Path = Path.Combine(_host.Root, "Quelle"), Name = "Quelle" }],
                Targets = [new JobTarget { Name = "Platte", Path = Path.Combine(_host.Root, "platte") }],
            }, null);
            Click(d.Parts.Save);
            Pump.Until(() => Backup.Calls.Any(c => c.StartsWith("delete:", StringComparison.Ordinal)));
            Assert.Equal("delete:" + d.Draft.Id, Backup.Calls.Single(c => c.StartsWith("delete:", StringComparison.Ordinal)));
            Assert.True(d.IsVisible);
            Assert.NotEqual("", d.Parts.Error.Text);
            Assert.False(Backup.Secrets.ContainsKey(d.Draft.Id));
            Assert.Empty(d.OwnedWindows.OfType<EmergencySheetDialog>());
            d.Close();
        }

        /// <summary>
        /// 0.8.1 (Review T10 M8): Der gespeicherte Job hat inzwischen anderswo ein Kennwort bekommen, während der Dialog ein neues gewählt hat – nichts
        /// gespeichert, kein Kennwort abgelegt.
        /// </summary>
        [AvaloniaFact]
        public void NewPassword_JobGotPasswordElsewhere_NothingWritten()
        {
            BackupJobDefinition j = _host.SaveBackup("Platte", Path.Combine(_host.Root, "platte"));
            TargetJobDialog d = Dialog(_host.LoadBackup("Platte"));
            d.Options.Encrypted.IsChecked = true;
            _host.Folders.Enqueue(Path.Combine(_host.Root, "leer"));
            Click(Find(d, "_Ordner als Ziel …"));
            Click(Owned<EncryptedTargetDialog>(d).Parts.Ok);
            Pump.Until(() => d.Draft.Targets.Count == 2);
            Assert.True(_host.Jobs.Update(j.Id, x => { ((BackupJobDefinition)x).SecretStamp = "fedcba9876543210"; return true; }));
            Click(d.Parts.Save);
            Pump.Until(() => (d.Parts.Error.Text ?? "").Contains("anderswo ein Kennwort"));
            Assert.DoesNotContain(Backup.Calls, c => c.StartsWith("write:", StringComparison.Ordinal));
            Assert.Single(_host.LoadBackup("Platte").Targets);
            d.Close();
        }

        /// <summary>0.8.1 (Review T10 M8): Lässt sich eine verbundene Sicherung nicht merken, sagt es der Hinweis nach dem Speichern.</summary>
        [AvaloniaFact]
        public void ConnectExisting_BindFails_HintAfterSave()
        {
            Backup.Probe = (_, _) => Task.FromResult(new RepoProbe(TargetFolderState.Repository, ""));
            Backup.BindFails = new IOException("Zugriff verweigert.");
            TargetJobDialog d = NewJobAddEncrypted(Path.Combine(_host.Root, "vorhanden"));
            EncryptedTargetDialog c = Owned<EncryptedTargetDialog>(d);
            c.Parts.Password.Text = Typed;
            Click(c.Parts.Ok);
            Pump.Until(() => d.Draft.Targets.Count == 1);
            Click(d.Parts.Save);
            EmergencySheetDialog sheet = Owned<EmergencySheetDialog>(d);
            Assert.Contains(d.SavedEffects, e => e.Contains("ließ sich nicht merken") && e.Contains("Zugriff verweigert."));
            Click(sheet.Parts.Cancel);
            Pump.Until(() => !d.IsVisible);
        }

        /// <summary>
        /// 0.8.1 (Review T11 M4): die Texte beim Wiederherstellen für gesperrt (mit „in einer Minute erneut“), Zeitgrenze und nicht gestartet –
        /// der Text von restic bzw. des Kerns bleibt, abgebrochen bleibt abgebrochen, falsches Kennwort nennt „Kennwort eingeben“.
        /// </summary>
        [Fact]
        public void RestoreProblem_Texts_PerProblem()
        {
            Exception Map(Aitri.Resilienz.ResticProblem p, string text) =>
                UiHost.BackupHost.Problem(new Aitri.Resilienz.ResticException(text, p, Aitri.Resilienz.RcloneProblem.None), CancellationToken.None);
            string locked = Assert.IsType<InvalidOperationException>(Map(Aitri.Resilienz.ResticProblem.Locked, "Die Sicherung ist gesperrt.")).Message;
            Assert.StartsWith("Die Sicherung ist gesperrt.", locked);
            Assert.EndsWith("Bitte in einer Minute erneut versuchen.", locked);
            Assert.Equal(Aitri.Resilienz.ResticErrors.Text(Aitri.Resilienz.ResticProblem.TimedOut),
                Assert.IsType<InvalidOperationException>(Map(Aitri.Resilienz.ResticProblem.TimedOut, Aitri.Resilienz.ResticErrors.Text(Aitri.Resilienz.ResticProblem.TimedOut))).Message);
            Assert.Equal("restic ließ sich nicht starten: fehlt",
                Assert.IsType<InvalidOperationException>(Map(Aitri.Resilienz.ResticProblem.NotStarted, "restic ließ sich nicht starten: fehlt")).Message);
            Assert.Contains("Kennwort eingeben", Map(Aitri.Resilienz.ResticProblem.WrongPassword, "wrong password").Message);
            Assert.IsType<OperationCanceledException>(Map(Aitri.Resilienz.ResticProblem.Cancelled, "abgebrochen"));
        }

        /// <summary>0.8.1 (Review T11 M3): Der Fortschritt endet mit dem Auftrag – Dispose wartet auf einen laufenden Aufruf, danach kommt keiner mehr.</summary>
        [Fact]
        public void TextPump_Dispose_WaitsForRunningTick_NoTickAfter()
        {
            int running = 0, after = 0, disposed = 0;
            using var entered = new ManualResetEventSlim();
            var pump = new UiHost.TextPump(() =>
            {
                if (Volatile.Read(ref disposed) == 1) Interlocked.Increment(ref after);
                Interlocked.Increment(ref running);
                entered.Set();
                Thread.Sleep(300);
                Interlocked.Decrement(ref running);
            });
            Assert.True(entered.Wait(5000));
            pump.Dispose();
            Volatile.Write(ref disposed, 1);
            Assert.Equal(0, Volatile.Read(ref running));
            Thread.Sleep(700);
            Assert.Equal(0, Volatile.Read(ref after));
        }

        [AvaloniaFact]
        public void NewEncryptedTarget_ForeignFolder_Refused()
        {
            Backup.Probe = (_, _) => Task.FromResult(new RepoProbe(TargetFolderState.Foreign,
                "Im Zielordner liegt schon eine Sicherung ohne Verschlüsselung."));
            TargetJobDialog d = NewJobAddEncrypted(Path.Combine(_host.Root, "voll"));
            Pump.Until(() => !d.Working && (d.Parts.Error.Text ?? "").Length > 0);
            Assert.Contains("Bitte einen neuen, leeren Ordner wählen.", d.Parts.Error.Text);
            Assert.Contains("ohne Verschlüsselung", d.Parts.Error.Text);
            Assert.Empty(d.Draft.Targets);
            Assert.DoesNotContain(d.OwnedWindows, x => x.IsVisible);
            d.Close();
        }

        [AvaloniaFact]
        public void ConnectExisting_PasswordNotOpening_Refused()
        {
            Backup.Probe = (_, _) => Task.FromResult(new RepoProbe(TargetFolderState.Repository, ""));
            Backup.Connect = (_, pw) => pw == Typed ? new RepoConnect(null, new string('b', 64), ["aitri-0011223344556677"])
                : new RepoConnect("Das Kennwort passt nicht zur verschlüsselten Sicherung.", "", []);
            string folder = Path.Combine(_host.Root, "vorhanden");
            TargetJobDialog d = NewJobAddEncrypted(folder);
            EncryptedTargetDialog c = Owned<EncryptedTargetDialog>(d);
            Assert.True(c.Parts.Password.IsEffectivelyVisible);
            c.Parts.Password.Text = "Falsches-Kennwort-1";
            Click(c.Parts.Ok);
            Pump.Until(() => (c.Parts.Message.Text ?? "").Contains("passt nicht"));
            Assert.True(c.IsVisible);
            Assert.Equal("", c.Parts.Password.Text);   // geleert
            Assert.Empty(d.Draft.Targets);
            Click(c.Parts.Cancel);
            Pump.Until(() => !c.IsVisible && !d.Working);
            Assert.Empty(d.Draft.Targets);
            Assert.Equal(TargetStore.Encrypted, d.Options.Encrypted.IsChecked == true ? TargetStore.Encrypted : TargetStore.TimeTravel);

            // richtiges Kennwort: verbunden, das Kennwort wird das des Jobs
            _host.Folders.Enqueue(folder);
            Click(Find(d, "_Ordner als Ziel …"));
            c = Owned<EncryptedTargetDialog>(d);
            c.Parts.Password.Text = Typed;
            Click(c.Parts.Ok);
            Pump.Until(() => d.Draft.Targets.Count == 1);
            Click(d.Parts.Save);
            EmergencySheetDialog sheet = Owned<EmergencySheetDialog>(d);
            BackupJobDefinition saved = _host.LoadBackup("Neu");
            Assert.Equal(Typed, Backup.Secrets[saved.Id].Value);
            Assert.Contains("bind:" + saved.Targets[0].Id + ":" + new string('b', 64) + ":aitri-0011223344556677", Backup.Calls);
            Click(sheet.Parts.Cancel);
            Pump.Until(() => !d.IsVisible);
        }

        [AvaloniaFact]
        public void ConnectExisting_JobHasOtherPassword_Refused()
        {
            BackupJobDefinition j = SaveEncrypted();
            Backup.Probe = (_, _) => Task.FromResult(new RepoProbe(TargetFolderState.Repository, ""));
            Backup.Connect = (_, _) => new RepoConnect("Das Kennwort passt nicht zur verschlüsselten Sicherung.", "", [], WrongPassword: true);
            TargetJobDialog d = Dialog(_host.LoadBackup("Tresor"));
            d.Options.Encrypted.IsChecked = true;
            _host.Folders.Enqueue(Path.Combine(_host.Root, "fremd"));
            Click(Find(d, "_Ordner als Ziel …"));
            EncryptedTargetDialog c = Owned<EncryptedTargetDialog>(d);
            // das Kennwort des Jobs wird ohne Eingabe geprüft – es öffnet die Sicherung nicht: abgelehnt, mit Ausweg
            Pump.Until(() => (c.Parts.Message.Text ?? "").Contains("eigenen Job"));
            Assert.False(c.Parts.Password.IsEffectivelyVisible);
            Assert.False(c.Parts.Ok.IsEnabled);
            Assert.Equal([FakeBackupHost.Password], Backup.ConnectPasswords);
            Click(c.Parts.Cancel);
            Pump.Until(() => !c.IsVisible && !d.Working);
            Assert.Single(d.Draft.Targets);
            d.Close();
            Assert.Single(_host.LoadBackup("Tresor").Targets);
        }

        /// <summary>
        /// 0.8.1 (Schlussprüfung B-M3): Scheitert das Öffnen mit dem Kennwort des Jobs nicht am Kennwort (nicht erreichbar, gesperrt), steht der
        /// Grund da – ohne den Rat „eigener Job“ und ohne dauerhafte Ablehnung: „Verbinden“ versucht es noch einmal.
        /// </summary>
        [AvaloniaFact]
        public void ConnectExisting_JobPassword_Unreachable_RetryPossible()
        {
            SaveEncrypted();
            Backup.Probe = (_, _) => Task.FromResult(new RepoProbe(TargetFolderState.Repository, ""));
            int tries = 0;
            Backup.Connect = (_, _) => ++tries == 1
                ? new RepoConnect("Das Ziel ist nicht erreichbar.", "", [])
                : new RepoConnect(null, new string('d', 64), []);
            TargetJobDialog d = Dialog(_host.LoadBackup("Tresor"));
            d.Options.Encrypted.IsChecked = true;
            _host.Folders.Enqueue(Path.Combine(_host.Root, "wackelig"));
            Click(Find(d, "_Ordner als Ziel …"));
            EncryptedTargetDialog c = Owned<EncryptedTargetDialog>(d);
            Pump.Until(() => (c.Parts.Message.Text ?? "").Contains("nicht erreichbar"));
            Assert.DoesNotContain("eigenen Job", c.Parts.Message.Text);
            Pump.Until(() => c.Parts.Ok.IsEnabled);
            Click(c.Parts.Ok);
            Pump.Until(() => !c.IsVisible && !d.Working);
            Assert.Equal([FakeBackupHost.Password, FakeBackupHost.Password], Backup.ConnectPasswords);
            Assert.Equal(2, d.Draft.Targets.Count);
            d.Close();
        }

        /// <summary>
        /// 0.8.1 (Schlussprüfung B-M10, „Jobs immer änderbar“): Die beim Verbinden gewählte Marke lässt sich später ändern – „Marke der Stände …“
        /// am gespeicherten verschlüsselten Ziel: Marken der Sicherung zur Wahl (die gemerkte vorgewählt), dann gilt die neue sofort, das Blatt ist
        /// unbestätigt und wird angeboten. Ein Ziel, das noch nicht gespeichert ist oder umzieht, bietet es nicht an.
        /// </summary>
        [AvaloniaFact]
        public void Tag_ChangedLater_TargetUnconfirmed_SheetOffered()
        {
            BackupJobDefinition j = SaveEncrypted(confirmed: true);
            Backup.TagsOfRepo = new RepoTags("aitri-0011223344556677", "aitri-0011223344556677", ["aitri-0011223344556677", "csam-8899aabbccddeeff"],
                new Dictionary<string, string> { ["csam-8899aabbccddeeff"] = "Anderer Job" });
            TargetJobDialog d = Dialog(_host.LoadBackup("Tresor"));
            Assert.True(d.Options.Tag.IsVisible);
            Assert.False(d.Options.Tag.IsEnabled);   // kein Ziel gewählt
            d.Parts.Targets.SelectedIndex = 0;
            Pump.Until(() => d.Options.Tag.IsEnabled);
            // Review 0.8.1 M1: läuft gerade eine Sicherung, nicht – mit Grund, ohne die Marken zu lesen
            Backup.Blocker = "Gerade läuft eine Sicherung.";
            Click(d.Options.Tag);
            Pump.Until(() => (d.Parts.Error.Text ?? "").Contains("Gerade läuft eine Sicherung."));
            Assert.DoesNotContain(Backup.Calls, x => x.StartsWith("tags:", StringComparison.Ordinal));
            Backup.Blocker = null;
            Click(d.Options.Tag);
            TagChoiceDialog c = Owned<TagChoiceDialog>(d);
            Assert.Equal(0, c.Parts.Tags.SelectedIndex);
            Assert.Contains("eigene Marke", c.Parts.Tags.Items[0] as string);
            Assert.False(c.Parts.Ok.IsEnabled);   // unverändert
            Assert.Contains("gehört zum Job „Anderer Job“", c.Parts.Tags.Items[1] as string);
            Assert.Equal("", c.Parts.Warning.Text ?? "");
            c.Parts.Tags.SelectedIndex = 1;
            Pump.Until(() => c.Parts.Ok.IsEnabled);
            Assert.Contains("„Anderer Job“", c.Parts.Warning.Text);   // Review 0.8.1 M3: die Marke eines anderen Jobs mit Warnung
            Click(c.Parts.Ok);
            EmergencySheetDialog sheet = Owned<EmergencySheetDialog>(d);
            Assert.Contains("retag:" + j.Targets[0].Id + ":csam-8899aabbccddeeff", Backup.Calls);
            BackupJobDefinition after = _host.LoadBackup("Tresor");
            Assert.False(after.IsConfirmed(after.Targets[0]));
            Pump.Until(() => sheet.Ready);
            Click(sheet.Parts.Cancel);
            Pump.Until(() => !sheet.IsVisible);
            Assert.Contains("csam-8899aabbccddeeff", d.Parts.Error.Text);
            Assert.False(d.Draft.IsConfirmed(d.Draft.Targets[0]));   // der Entwurf weiß es auch (Speichern schreibt keine alte Bestätigung zurück)

            // ein eben hinzugefügtes (ungespeichertes) verschlüsseltes Ziel: noch keine Marke zu wählen
            d.Options.Encrypted.IsChecked = true;
            _host.Folders.Enqueue(Path.Combine(_host.Root, "neu-leer"));
            Click(Find(d, "_Ordner als Ziel …"));
            Pump.Until(() => d.Draft.Targets.Count == 2 && !d.Working);
            d.Parts.Targets.SelectedIndex = 1;
            Pump.Until(() => !d.Options.Tag.IsEnabled);
            Assert.Contains("gespeichert", ToolTip.GetTip(d.Options.Tag) as string);
            d.Close();
        }

        /// <summary>
        /// 0.8.1 (Review I-1): Kommt eine Quelle auf einer Netzfreigabe dazu, sagt der Dialog vor dem Speichern, dass das Notfallblatt des
        /// verschlüsselten Ziels neu zu bestätigen ist (bis dahin läuft es nicht); ein weiteres Laufwerk ändert die Befehle nicht – kein Satz.
        /// </summary>
        [AvaloniaFact]
        public void Effects_ShareSourceAdded_SaysSheetUnconfirmed_DriveSourceNot()
        {
            SaveEncrypted(confirmed: true);
            const string sentence = "Mit einer Quelle auf einer Netzfreigabe ändern sich die Befehle des Notfallblatts";

            TargetJobDialog d = Dialog(_host.LoadBackup("Tresor"));
            _host.Folders.Enqueue(Path.Combine(_host.Root, "Weitere"));
            Click(Find(d, "_Quelle hinzufügen …"));
            Pump.Until(() => d.Draft.Sources.Count == 2);
            Assert.Contains("Quellen: gilt ab dem nächsten Lauf", d.Options.Effects.Text);
            Assert.DoesNotContain(sentence, d.Options.Effects.Text);
            d.Close();

            d = Dialog(_host.LoadBackup("Tresor"));
            _host.Folders.Enqueue(@"\\server\share\Fotos");
            Click(Find(d, "_Quelle hinzufügen …"));
            Pump.Until(() => d.Draft.Sources.Count == 2);
            Assert.Contains(sentence, d.Options.Effects.Text);
            Assert.Contains("„Geheim“", d.Options.Effects.Text);
            // gespeichert: das Blatt ist unbestätigt und wird gleich angeboten
            Click(d.Parts.Save);
            EmergencySheetDialog sheet = Owned<EmergencySheetDialog>(d);
            BackupJobDefinition saved = _host.LoadBackup("Tresor");
            Assert.False(saved.IsConfirmed(saved.Targets[0]));
            Assert.Contains(d.SavedEffects, e => e.Contains(sentence));
            Pump.Until(() => sheet.Ready);
            Click(sheet.Parts.Cancel);
            Pump.Until(() => !d.IsVisible);
        }

        /// <summary>
        /// 0.8.1 (Review T9 M3): Den Job gibt es beim Speichern nicht mehr (anderswo gelöscht) – der Dialog lehnt mit Grund ab, statt den Entwurf
        /// mit altem Kennwortstand und alten Bestätigungen neu anzulegen.
        /// </summary>
        [AvaloniaFact]
        public void Save_JobDeletedMeanwhile_Refused_NothingCreated()
        {
            BackupJobDefinition j = SaveEncrypted(confirmed: true);
            TargetJobDialog d = Dialog(_host.LoadBackup("Tresor"));
            _host.Jobs.Delete(j);
            Click(d.Parts.Save);
            Pump.Until(() => (d.Parts.Error.Text ?? "").Contains("gibt es so nicht mehr"));
            Assert.True(d.IsVisible);
            Assert.Null(_host.Jobs.Get("Tresor"));
            Assert.DoesNotContain(Backup.Calls, c => c.StartsWith("write:", StringComparison.Ordinal));
            d.Close();
        }

        /// <summary>
        /// 0.8.1 (Review T10 M7): ohne geschützten Ort für das Kennwort (keine Sicherungs-Oberfläche) lässt sich ein gespeichertes verschlüsseltes
        /// Ziel nicht ungeprüft verlegen – Speichern lehnt mit Grund ab, der gespeicherte Ort bleibt.
        /// </summary>
        [AvaloniaFact]
        public void EncryptedTarget_Move_WithoutSecretStore_Refused()
        {
            using var bare = new FakeTargetJobHost(BackupJobDefinition.Art, secrets: false);
            var j = new BackupJobDefinition
            {
                Name = "Tresor", SecretStamp = "0123456789abcdef",
                Sources = [new JobSource { Path = Path.Combine(bare.Root, "Quelle"), Name = "Quelle" }],
                Targets = [new JobTarget { Name = "Geheim", Path = Path.Combine(bare.Root, "geheim"), Store = TargetStore.Encrypted }],
            };
            bare.Jobs.Save(j, null);
            var d = new TargetJobDialog(bare.LoadBackup("Tresor"), bare);
            d.Show();
            d.Parts.Targets.SelectedIndex = 0;
            bare.Folders.Enqueue(Path.Combine(bare.Root, "anderswo"));
            Pump.Until(() => d.Options.Relocate.IsEnabled);
            Click(d.Options.Relocate);
            Pump.Until(() => d.Draft.Targets[0].Path.EndsWith("anderswo", StringComparison.Ordinal));
            Click(d.Parts.Save);
            Pump.Until(() => (d.Parts.Error.Text ?? "").Contains("keinen geschützten Ort"));
            Assert.True(d.IsVisible);
            Assert.EndsWith("geheim", bare.LoadBackup("Tresor").Targets[0].Path, StringComparison.Ordinal);
            d.Close();
        }

        [AvaloniaFact]
        public void ConnectExisting_MultipleTags_UserChooses()
        {
            Backup.Probe = (_, _) => Task.FromResult(new RepoProbe(TargetFolderState.Repository, ""));
            Backup.Connect = (_, _) => new RepoConnect(null, new string('c', 64), ["aitri-0011223344556677", "csam-8899aabbccddeeff"]);
            TargetJobDialog d = NewJobAddEncrypted(Path.Combine(_host.Root, "zwei"));
            EncryptedTargetDialog c = Owned<EncryptedTargetDialog>(d);
            c.Parts.Password.Text = Typed;
            Click(c.Parts.Ok);
            // zwei Marken: der Nutzer wählt, vorher geht es nicht weiter
            Pump.Until(() => c.Parts.Tags.IsEffectivelyVisible);
            Assert.True(c.IsVisible);
            Assert.Equal(-1, c.Parts.Tags.SelectedIndex);
            Assert.False(c.Parts.Ok.IsEnabled);
            Assert.Equal(2, c.Parts.Tags.ItemCount);
            c.Parts.Tags.SelectedIndex = 1;
            Pump.Until(() => c.Parts.Ok.IsEnabled);
            Click(c.Parts.Ok);
            Pump.Until(() => d.Draft.Targets.Count == 1);
            Assert.Single(Backup.ConnectPasswords);   // kein zweites Öffnen
            Click(d.Parts.Save);
            EmergencySheetDialog sheet = Owned<EmergencySheetDialog>(d);
            BackupJobDefinition saved = _host.LoadBackup("Neu");
            Assert.Contains("bind:" + saved.Targets[0].Id + ":" + new string('c', 64) + ":csam-8899aabbccddeeff", Backup.Calls);
            Click(sheet.Parts.Cancel);
            Pump.Until(() => !d.IsVisible);
        }

        [AvaloniaFact]
        public void Sheet_ConfirmCheckbox_ConfirmsTargetViaUpdate()
        {
            BackupJobDefinition j = SaveEncrypted();
            var sheet = new EmergencySheetDialog(Backup, _host, j.Id, null);
            sheet.Show();
            Pump.Until(() => sheet.Ready);
            Assert.Equal([FakeBackupHost.Password], Backup.SheetPasswords);
            // erst nach dem Speichern lässt sich bestätigen
            Assert.False(sheet.Parts.Confirmed.IsEnabled);
            string file = Path.Combine(_host.Root, "Notfallblatt.html");
            Backup.SavePaths.Enqueue(file);
            Click(sheet.Parts.Save);
            Pump.Until(() => sheet.Parts.Confirmed.IsEnabled);
            Assert.Contains("save-sheet:" + file, Backup.Calls);
            Assert.Equal("_Ich habe das Notfallblatt gedruckt oder sicher abgelegt.", sheet.Parts.Confirmed.Content as string);
            sheet.Parts.Confirmed.IsChecked = true;
            Click(sheet.Parts.Done);
            Pump.Until(() => !sheet.IsVisible);
            BackupJobDefinition after = _host.LoadBackup("Tresor");
            Assert.True(after.IsConfirmed(after.Targets[0]));

            // inzwischen ein neuer Kennwortstand: das eben gespeicherte Blatt bestätigt nichts mehr
            var again = new EmergencySheetDialog(Backup, _host, j.Id, null);
            again.Show();
            Pump.Until(() => again.Ready);
            Assert.True(_host.Jobs.Update(j.Id, x =>
            {
                ((BackupJobDefinition)x).SecretStamp = "1111222233334444";
                return true;
            }));
            Backup.SavePaths.Enqueue(file);
            Click(again.Parts.Save);
            Pump.Until(() => again.Parts.Confirmed.IsEnabled);
            again.Parts.Confirmed.IsChecked = true;
            Click(again.Parts.Done);
            Pump.Until(() => (again.Parts.Message.Text ?? "").Contains("neu erzeugen"));
            BackupJobDefinition stale = _host.LoadBackup("Tresor");
            Assert.False(stale.IsConfirmed(stale.Targets[0]));
            again.Close();
        }

        // M4: zwischen dem Lesen des Jobs und dem des Kennworts ein Kennwortwechsel – kein Blatt mit altem Kennwort zum neuen Stand
        [AvaloniaFact]
        public void Sheet_PasswordChangedWhileLoading_NoSheet()
        {
            BackupJobDefinition j = SaveEncrypted();
            Backup.BeforeRead = () => Assert.True(_host.Jobs.Update(j.Id, x =>
            {
                ((BackupJobDefinition)x).SecretStamp = "9999000011112222";
                return true;
            }));
            var sheet = new EmergencySheetDialog(Backup, _host, j.Id, null);
            sheet.Show();
            Pump.Until(() => (sheet.Parts.Message.Text ?? "").Contains("gerade geändert"));
            Assert.False(sheet.Ready);
            Assert.Empty(Backup.SheetPasswords);
            sheet.Close();
        }

        // „Notfallblatt …“ im Fenster erzeugt das Blatt neu – eine Bestätigung bleibt, wie sie ist
        [AvaloniaFact]
        public void Sheet_Regenerate_KeepsConfirmation()
        {
            BackupJobDefinition j = SaveEncrypted(confirmed: true);
            string confirmed = j.Targets[0].Confirmed;
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1 && w.BackupParts.Sheet.IsEnabled);
            Assert.True(w.BackupParts.Sheet.IsVisible);
            // B-I1: auch bei lesbarem Kennwort bereit (es könnte die Sicherung nicht mehr öffnen)
            Assert.True(w.BackupParts.EnterPassword.IsVisible);
            Click(w.BackupParts.Sheet);
            EmergencySheetDialog sheet = Owned<EmergencySheetDialog>(w);
            Pump.Until(() => sheet.Ready);
            Backup.SavePaths.Enqueue(Path.Combine(_host.Root, "neu.html"));
            Click(sheet.Parts.Save);
            Pump.Until(() => sheet.Parts.Confirmed.IsEnabled);
            Click(sheet.Parts.Done);   // ohne Haken: nichts geändert
            Pump.Until(() => !sheet.IsVisible);
            Assert.Equal(confirmed, _host.LoadBackup("Tresor").Targets[0].Confirmed);

            // auch mit Haken bleibt die Bestätigung dieselbe
            Click(w.BackupParts.Sheet);
            sheet = Owned<EmergencySheetDialog>(w);
            Pump.Until(() => sheet.Ready);
            Backup.SavePaths.Enqueue(Path.Combine(_host.Root, "neu.html"));
            Click(sheet.Parts.Save);
            Pump.Until(() => sheet.Parts.Confirmed.IsEnabled);
            sheet.Parts.Confirmed.IsChecked = true;
            Click(sheet.Parts.Done);
            Pump.Until(() => !sheet.IsVisible);
            Assert.Equal(confirmed, _host.LoadBackup("Tresor").Targets[0].Confirmed);
            w.Close();
        }

        [AvaloniaFact]
        public void PasswordChange_UnsavedChanges_Disabled()
        {
            SaveEncrypted(confirmed: true);
            TargetJobDialog d = Dialog(_host.LoadBackup("Tresor"));
            var e = d.Encryption;
            Assert.True(e.ChangePassword.IsVisible);
            Assert.Equal("Kenn_wort ändern …", e.ChangePassword.Content);
            Pump.Until(() => e.ChangePassword.IsEnabled);
            d.Parts.Name.Text = "Tresor 2";
            Pump.Until(() => !e.ChangePassword.IsEnabled);
            Assert.Contains("erst speichern", e.PasswordHint.Text, StringComparison.OrdinalIgnoreCase);
            d.Parts.Name.Text = "Tresor";
            Pump.Until(() => e.ChangePassword.IsEnabled);

            // neuer Job: noch kein Kennwort zu ändern
            TargetJobDialog fresh = Dialog(null);
            Assert.False(fresh.Encryption.ChangePassword.IsEnabled);
            fresh.Close();
            d.Close();
        }

        [AvaloniaFact]
        public void PasswordChange_Blocker_DisabledWithReason()
        {
            SaveEncrypted(confirmed: true);
            Backup.Blocker = "Gerade läuft eine Sicherung. Das Kennwort lässt sich ändern, sobald sie beendet ist.";
            TargetJobDialog d = Dialog(_host.LoadBackup("Tresor"));
            Pump.Until(() => (d.Encryption.PasswordHint.Text ?? "").Contains("Gerade läuft eine Sicherung"));
            Assert.False(d.Encryption.ChangePassword.IsEnabled);
            Assert.Equal(Backup.Blocker, ToolTip.GetTip(d.Encryption.ChangePassword) as string);
            d.Close();
        }

        [AvaloniaFact]
        public void PasswordChange_Done_TargetsUnconfirmed_SheetOffered()
        {
            BackupJobDefinition j = SaveEncrypted(confirmed: true);
            TargetJobDialog d = Dialog(_host.LoadBackup("Tresor"));
            Pump.Until(() => d.Encryption.ChangePassword.IsEnabled);
            Click(d.Encryption.ChangePassword);
            PasswordChangeDialog change = Owned<PasswordChangeDialog>(d);
            Assert.True(change.Parts.Generate.IsChecked);
            Click(change.Parts.Change);
            // nach dem Wechsel führt der Dialog zum neuen Notfallblatt – mit dem neuen Kennwort
            EmergencySheetDialog sheet = Owned<EmergencySheetDialog>(d);
            Pump.Until(() => sheet.Ready);
            Assert.False(change.IsVisible);
            Assert.NotNull(Backup.ChangedTo);
            Assert.Null(JobPasswords.EntryError(Backup.ChangedTo!));
            Assert.Equal([Backup.ChangedTo!], Backup.SheetPasswords);
            Assert.Contains("Das Kennwort ist geändert.", sheet.Parts.Intro.Text);
            Click(sheet.Parts.Cancel);
            Pump.Until(() => !sheet.IsVisible);
            Assert.Contains("Notfallblatt nicht bestätigt", d.Parts.Targets.ItemsSource!.Cast<string>().Single());

            // Speichern danach dreht den Kennwortstand nicht zurück
            d.Options.OnStart.IsChecked = true;
            Click(d.Parts.Save);
            Pump.Until(() => !d.IsVisible);
            BackupJobDefinition saved = _host.LoadBackup("Tresor");
            Assert.Equal("fedcba9876543210", saved.SecretStamp);
            Assert.True(saved.RunOnAppStart);
            Assert.False(saved.IsConfirmed(saved.Targets[0]));
            Assert.Equal(j.Id, saved.Id);
        }

        [AvaloniaFact]
        public void PasswordEntry_ChecksAgainstRepo_ThenStores()
        {
            BackupJobDefinition j = SaveEncrypted(confirmed: true);
            Backup.Secrets[j.Id] = new JobSecret(SecretState.Missing, null);
            Backup.Check = (_, pw) => pw == Typed ? new PasswordEntryCheck(true, null, [])
                : new PasswordEntryCheck(true, "Das Kennwort öffnet die Sicherung am Ziel „Geheim“ nicht.", []);
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1 && w.BackupParts.EnterPassword.IsVisible);
            Assert.Contains("Kennwort fehlt", w.Rows[0].SecretText);
            Assert.False(w.BackupParts.Sheet.IsEnabled);   // ohne Kennwort kein Blatt
            Pump.Until(() => w.BackupParts.EnterPassword.IsEnabled);
            Click(w.BackupParts.EnterPassword);
            PasswordEntryDialog e = Owned<PasswordEntryDialog>(w);
            Assert.False(e.Parts.Repeat.IsEffectivelyVisible);
            e.Parts.Password.Text = "Falsches-Kennwort-1";
            Click(e.Parts.Store);
            Pump.Until(() => (e.Parts.Message.Text ?? "").Contains("öffnet die Sicherung"));
            Assert.DoesNotContain(Backup.Calls, c => c.StartsWith("write:", StringComparison.Ordinal));
            Assert.Equal("", e.Parts.Password.Text);
            e.Parts.Password.Text = Typed;
            Click(e.Parts.Store);
            Pump.Until(() => !e.IsVisible);
            Assert.Equal(Typed, Backup.Secrets[j.Id].Value);
            Assert.Equal(["Falsches-Kennwort-1", Typed], Backup.CheckedPasswords);
            Pump.Until(() => w.Rows.Count == 1 && w.Rows[0].SecretText == null);
            Assert.True(w.BackupParts.EnterPassword.IsVisible);
            w.Close();
        }

        // Schlussprüfung B-I1: das abgelegte Kennwort ist lesbar, öffnet die Sicherung aber nicht mehr (Lauf: „Kennwort fehlt“, Meldung verweist
        // auf „Kennwort eingeben …“) – der Knopf ist da, die geprüfte Eingabe ersetzt das falsche Kennwort
        [AvaloniaFact]
        public void PasswordEntry_StoredPasswordReadableButWrong_ButtonAvailable_Replaces()
        {
            BackupJobDefinition j = SaveEncrypted(confirmed: true);
            Backup.Secrets[j.Id] = new JobSecret(SecretState.Ok, "Altes-Kennwort-passt-nicht-1");
            Backup.Check = (_, pw) => pw == Typed ? new PasswordEntryCheck(true, null, [])
                : new PasswordEntryCheck(true, "Das Kennwort öffnet die Sicherung am Ziel „Geheim“ nicht.", []);
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1 && w.BackupParts.EnterPassword.IsVisible && w.BackupParts.EnterPassword.IsEnabled);
            Assert.Null(w.Rows[0].SecretText);   // lesbar: keine rote Zeile – und doch zu ersetzen
            Assert.True(w.BackupParts.Sheet.IsEnabled);
            Click(w.BackupParts.EnterPassword);
            PasswordEntryDialog e = Owned<PasswordEntryDialog>(w);
            Assert.Contains(e.GetLogicalDescendants().OfType<TextBlock>(), t => (t.Text ?? "").Contains("öffnet die Sicherung nicht mehr"));
            e.Parts.Password.Text = Typed;
            Click(e.Parts.Store);
            Pump.Until(() => !e.IsVisible);
            Assert.Equal(Typed, Backup.Secrets[j.Id].Value);
            Assert.Equal([Typed], Backup.CheckedPasswords);
            w.Close();
        }

        // „nicht lesbar“ (anderer Benutzer) ist kein „fehlt“, wird aber nach geprüfter Eingabe ersetzt; ein früheres Kennwort: Warnung, dann erst
        [AvaloniaFact]
        public void PasswordEntry_Unreadable_OldKey_WarnsThenKeeps()
        {
            BackupJobDefinition j = SaveEncrypted(confirmed: true);
            Backup.Secrets[j.Id] = new JobSecret(SecretState.Unreadable, null);
            var hit = new OldKeyHit(j.Targets[0].Id, "Geheim", "0a1b2c3d");
            Backup.Check = (_, _) => new PasswordEntryCheck(true, null, [hit]);
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1 && w.BackupParts.EnterPassword.IsVisible && w.BackupParts.EnterPassword.IsEnabled);
            Assert.Contains("nicht lesbar", w.Rows[0].SecretText);
            Click(w.BackupParts.EnterPassword);
            PasswordEntryDialog e = Owned<PasswordEntryDialog>(w);
            e.Parts.Password.Text = Typed;
            Click(e.Parts.Store);
            Pump.Until(() => (e.Parts.Message.Text ?? "").Contains("früheres Kennwort"));
            Assert.True(e.IsVisible);
            Assert.Equal(SecretState.Unreadable, Backup.Secrets[j.Id].State);
            Assert.Equal("_Trotzdem speichern", e.Parts.Store.Content);
            Click(e.Parts.Store);
            Pump.Until(() => !e.IsVisible);
            Assert.Equal(Typed, Backup.Secrets[j.Id].Value);
            Assert.Equal([hit], Backup.Kept);
            // erst abgelegt, dann der Vermerk; neuer Kennwortstand: das bisher bestätigte Blatt gilt nicht mehr, das neue wird angeboten
            Assert.True(Backup.Calls.IndexOf("write:" + j.Id) < Backup.Calls.IndexOf("keep:" + j.Id));
            BackupJobDefinition after = _host.LoadBackup("Tresor");
            Assert.Equal("5555666677778888", after.SecretStamp);
            Assert.False(after.IsConfirmed(after.Targets[0]));
            EmergencySheetDialog sheet = Owned<EmergencySheetDialog>(w);
            Pump.Until(() => sheet.Ready);
            Assert.Equal([Typed], Backup.SheetPasswords);
            Click(sheet.Parts.Cancel);
            Pump.Until(() => !sheet.IsVisible);
            w.Close();
        }

        /// <summary>
        /// 0.8.1 (Nachprüfung T10, Schlussprüfung B-M8): Nach „Trotzdem speichern“ lässt sich der neue Kennwortstand nicht setzen (Job-Datei
        /// gesperrt oder beschädigt) – das Kennwort ist abgelegt, die Statuszeile sagt, dass das Blatt neu zu erzeugen ist, und das Blatt kommt;
        /// auch eine andere Ausnahme als ein Dateifehler läuft nicht aus dem Klick.
        /// </summary>
        [AvaloniaTheory]
        [InlineData(false)]
        [InlineData(true)]
        public void PasswordEntry_EarlierPassword_StampFails_StatusSaysRecreateSheet(bool damaged)
        {
            BackupJobDefinition j = SaveEncrypted(confirmed: true);
            Backup.Secrets[j.Id] = new JobSecret(SecretState.Unreadable, null);
            var hit = new OldKeyHit(j.Targets[0].Id, "Geheim", "0a1b2c3d");
            Backup.Check = (_, _) => new PasswordEntryCheck(true, null, [hit]);
            Backup.KeepFails = damaged ? new System.Text.Json.JsonException("kaputt") : new IOException("Die Datei ist gesperrt.");
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1 && w.BackupParts.EnterPassword.IsEnabled);
            Click(w.BackupParts.EnterPassword);
            PasswordEntryDialog e = Owned<PasswordEntryDialog>(w);
            e.Parts.Password.Text = Typed;
            Click(e.Parts.Store);
            Pump.Until(() => (e.Parts.Message.Text ?? "").Contains("früheres Kennwort"));
            Click(e.Parts.Store);
            Pump.Until(() => !e.IsVisible);
            Assert.Equal(Typed, Backup.Secrets[j.Id].Value);
            EmergencySheetDialog sheet = Owned<EmergencySheetDialog>(w);
            Pump.Until(() => sheet.Ready);
            Click(sheet.Parts.Cancel);
            Pump.Until(() => !sheet.IsVisible);
            Pump.Until(() => (w.Parts.Status.Text ?? "").Contains("neu erzeugen"));
            w.Close();
        }

        // I1: nach der Warnung zum früheren Kennwort P1 das neueste P2 eingegeben – gespeichert wird P2, der alte Schlüssel bleibt vermerkt
        [AvaloniaFact]
        public void PasswordEntry_WarnedThenOtherPassword_StoresTypedOne_KeyStaysRecorded()
        {
            const string P2 = "Neuestes-Kennwort-2026";
            BackupJobDefinition j = SaveEncrypted(confirmed: true);
            Backup.Secrets[j.Id] = new JobSecret(SecretState.Unreadable, null);
            var hit = new OldKeyHit(j.Targets[0].Id, "Geheim", "0a1b2c3d");
            Backup.Check = (_, pw) => new PasswordEntryCheck(true, null, pw == Typed ? [hit] : []);
            var e = new PasswordEntryDialog(Backup, j);
            e.Show();
            e.Parts.Password.Text = Typed;
            Click(e.Parts.Store);
            Pump.Until(() => (e.Parts.Message.Text ?? "").Contains("früheres Kennwort"));
            Assert.Equal("_Trotzdem speichern", e.Parts.Store.Content);
            // ein anderes Kennwort eingetippt: die Warnung gilt nicht mehr, „Speichern“ prüft neu
            e.Parts.Password.Text = P2;
            Pump.Until(() => e.Parts.Store.Content as string == "Prüfen und _speichern");
            Click(e.Parts.Store);
            Pump.Until(() => !e.IsVisible);
            Assert.Equal([Typed, P2], Backup.CheckedPasswords);
            Assert.Equal(P2, Backup.Secrets[j.Id].Value);
            Assert.Empty(Backup.Kept);
            Assert.DoesNotContain("keep:" + j.Id, Backup.Calls);
            Assert.False(e.NeedsSheet);
            BackupJobDefinition after = _host.LoadBackup("Tresor");
            Assert.Equal(j.SecretStamp, after.SecretStamp);
            Assert.True(after.IsConfirmed(after.Targets[0]));
        }

        // ohne gemerkte Sicherung lässt sich nichts prüfen: zweimal eingeben, mit Warnung (F25)
        [AvaloniaFact]
        public void PasswordEntry_NoBoundTarget_TwiceWithWarning()
        {
            BackupJobDefinition j = SaveEncrypted(confirmed: true);
            Backup.Secrets[j.Id] = new JobSecret(SecretState.Missing, null);
            Backup.Check = (_, _) => new PasswordEntryCheck(false, null, []);
            var e = new PasswordEntryDialog(Backup, j);
            e.Show();
            e.Parts.Password.Text = Typed;
            Click(e.Parts.Store);
            Pump.Until(() => e.Parts.Repeat.IsEffectivelyVisible);
            Assert.Contains("nicht prüfen", e.Parts.Message.Text);
            Assert.DoesNotContain(Backup.Calls, c => c.StartsWith("write:", StringComparison.Ordinal));
            e.Parts.Password.Text = Typed;
            e.Parts.Repeat.Text = Typed + "x";
            Click(e.Parts.Store);
            Pump.Until(() => (e.Parts.Message.Text ?? "").Contains("nicht überein"));
            Assert.DoesNotContain(Backup.Calls, c => c.StartsWith("write:", StringComparison.Ordinal));
            e.Parts.Password.Text = Typed;
            e.Parts.Repeat.Text = Typed;
            Click(e.Parts.Store);
            Pump.Until(() => !e.IsVisible);
            Assert.Equal(Typed, Backup.Secrets[j.Id].Value);
        }

        [AvaloniaFact]
        public void PasswordFields_ClearedAfterUse()
        {
            // neues Kennwort selbst eingegeben
            var pw = new EncryptedTargetDialog();
            pw.Show();
            pw.Parts.Own.IsChecked = true;
            Pump.Until(() => pw.Parts.Password.IsEffectivelyVisible && pw.Parts.Repeat.IsEffectivelyVisible);
            Assert.Equal('•', pw.Parts.Password.PasswordChar);
            Assert.Equal('•', pw.Parts.Repeat.PasswordChar);
            pw.Parts.Password.Text = Typed;
            pw.Parts.Repeat.Text = "anderes-Kennwort-99";
            Click(pw.Parts.Ok);
            Pump.Until(() => (pw.Parts.Message.Text ?? "").Contains("nicht überein"));
            Assert.Equal("", pw.Parts.Password.Text);
            Assert.Equal("", pw.Parts.Repeat.Text);
            pw.Parts.Password.Text = "kurz";
            pw.Parts.Repeat.Text = "kurz";
            Click(pw.Parts.Ok);
            Pump.Until(() => (pw.Parts.Message.Text ?? "").Contains("mindestens"));
            pw.Parts.Password.Text = Typed;
            pw.Parts.Repeat.Text = Typed;
            Click(pw.Parts.Ok);
            Pump.Until(() => !pw.IsVisible);
            Assert.Equal(Typed, pw.Result?.Password);
            Assert.Equal("", pw.Parts.Password.Text);
            Assert.Equal("", pw.Parts.Repeat.Text);

            // Kennwort ändern mit eigenem Kennwort
            BackupJobDefinition j = SaveEncrypted(confirmed: true);
            var change = new PasswordChangeDialog(Backup, j);
            change.Show();
            change.Parts.Own.IsChecked = true;
            change.Parts.Password.Text = Typed;
            change.Parts.Repeat.Text = Typed;
            Click(change.Parts.Change);
            Pump.Until(() => !change.IsVisible);
            Assert.Equal(Typed, Backup.ChangedTo);
            Assert.Equal(Typed, change.Result?.Password);
            Assert.Equal("", change.Parts.Password.Text);
            Assert.Equal("", change.Parts.Repeat.Text);

            // Kennwort eingeben
            var entry = new PasswordEntryDialog(Backup, j);
            entry.Show();
            entry.Parts.Password.Text = Typed;
            Click(entry.Parts.Store);
            Pump.Until(() => !entry.IsVisible);
            Assert.Equal("", entry.Parts.Password.Text);
        }

        [AvaloniaFact]
        public void DeleteJob_DeletesSecret_SaysBackupStays()
        {
            BackupJobDefinition j = SaveEncrypted(confirmed: true);
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1 && w.Parts.Delete.IsEnabled);
            Click(w.Parts.Delete);
            Aitri.Dialogs.ConfirmDialog q = Owned<Aitri.Dialogs.ConfirmDialog>(w);
            Assert.Contains("Die Sicherung am Ziel bleibt und ist nur noch mit dem Notfallblatt lesbar.", q.Message);
            Click(q.FindControl<Button>("NoButton")!);
            Pump.Until(() => !q.IsVisible);
            Assert.NotNull(_host.Jobs.Get("Tresor"));
            Assert.DoesNotContain("delete:" + j.Id, Backup.Calls);

            Pump.Until(() => w.Parts.Delete.IsEnabled);
            Click(w.Parts.Delete);
            q = Owned<Aitri.Dialogs.ConfirmDialog>(w);
            Click(q.FindControl<Button>("YesButton")!);
            Pump.Until(() => Backup.Calls.Contains("delete:" + j.Id));
            Assert.Null(_host.Jobs.Get("Tresor"));
            w.Close();
        }

        /// <summary>
        /// 0.8.1 (Schlussprüfung B-M7): Löschen fragt mit dem gespeicherten Stand (frisch gelesen, nicht dem der Liste) – hier hat der Job
        /// inzwischen ein verschlüsseltes Ziel bekommen; scheitert das Entfernen des Kennworts, sagt die Statuszeile, dass der Job gelöscht ist.
        /// </summary>
        [AvaloniaFact]
        public void DeleteJob_FreshQuestion_SecretDeleteFails_SaysJobDeleted()
        {
            var plain = new BackupJobDefinition
            {
                Name = "Tresor",
                Sources = [new JobSource { Path = Path.Combine(_host.Root, "Quelle"), Name = "Quelle" }],
                Targets = [new JobTarget { Name = "Platte", Path = Path.Combine(_host.Root, "platte") }],
            };
            _host.Jobs.Save(plain, null);
            TargetJobWindow w = Open();
            Pump.Until(() => w.Rows.Count == 1 && w.Parts.Delete.IsEnabled);
            // inzwischen (anderer Prozess): ein verschlüsseltes Ziel mit Kennwort
            Assert.True(_host.Jobs.Update(plain.Id, x =>
            {
                var b = (BackupJobDefinition)x;
                b.SecretStamp = "0123456789abcdef";
                b.Targets.Add(new JobTarget { Name = "Geheim", Path = Path.Combine(_host.Root, "geheim"), Store = TargetStore.Encrypted });
                return true;
            }));
            Backup.DeleteFails = new IOException("Zugriff verweigert.");
            Click(w.Parts.Delete);
            Aitri.Dialogs.ConfirmDialog q = Owned<Aitri.Dialogs.ConfirmDialog>(w);
            Assert.Contains("Die Sicherung am Ziel bleibt und ist nur noch mit dem Notfallblatt lesbar.", q.Message);
            Click(q.FindControl<Button>("YesButton")!);
            Pump.Until(() => (w.Parts.Status.Text ?? "").Contains("Kennwort"));
            Assert.Null(_host.Jobs.Get("Tresor"));
            Assert.Contains("gelöscht", w.Parts.Status.Text);
            Assert.Contains("Zugriff verweigert.", w.Parts.Status.Text);
            w.Close();
        }

        [AvaloniaFact]
        public void EncryptedTarget_MoveToOtherRepo_Refused()
        {
            BackupJobDefinition j = SaveEncrypted(confirmed: true);
            string old = j.Targets[0].Path, moved = Path.Combine(_host.Root, "anderswo");
            Backup.Same = (_, _, _) => "Am neuen Ort liegt nicht dieselbe verschlüsselte Sicherung.";
            TargetJobDialog d = Dialog(_host.LoadBackup("Tresor"));
            d.Parts.Targets.SelectedIndex = 0;
            Pump.Until(() => d.Options.Relocate.IsEnabled);
            _host.Folders.Enqueue(moved);
            Click(d.Options.Relocate);
            Pump.Until(() => d.Draft.Targets[0].Path == moved);
            Assert.Contains("dieselbe Sicherung", d.Options.Effects.Text);
            Click(d.Parts.Save);
            Pump.Until(() => (d.Parts.Error.Text ?? "").Contains("nicht dieselbe"));
            Assert.True(d.IsVisible);
            Assert.Contains("same:" + old + ">" + moved, Backup.Calls);
            BackupJobDefinition stored = _host.LoadBackup("Tresor");
            Assert.Equal(old, stored.Targets[0].Path);
            Assert.True(stored.IsConfirmed(stored.Targets[0]));
            d.Close();
        }

        [AvaloniaFact]
        public void EncryptedTarget_MoveToSameRepo_SavedUnconfirmed()
        {
            BackupJobDefinition j = SaveEncrypted(confirmed: true);
            string moved = Path.Combine(_host.Root, "umgezogen");
            TargetJobDialog d = Dialog(_host.LoadBackup("Tresor"));
            d.Parts.Targets.SelectedIndex = 0;
            Pump.Until(() => d.Options.Relocate.IsEnabled);
            _host.Folders.Enqueue(moved);
            Click(d.Options.Relocate);
            Pump.Until(() => d.Draft.Targets[0].Path == moved);
            Click(d.Parts.Save);
            Pump.Until(() => !d.IsVisible || d.OwnedWindows.Any(x => x.IsVisible));
            // dasselbe Repository: gespeichert, Notfallblatt danach neu zu bestätigen
            EmergencySheetDialog sheet = Owned<EmergencySheetDialog>(d);
            Click(sheet.Parts.Cancel);
            Pump.Until(() => !d.IsVisible);
            BackupJobDefinition stored = _host.LoadBackup("Tresor");
            Assert.Equal(moved, stored.Targets[0].Path);
            Assert.Equal(j.Targets[0].Id, stored.Targets[0].Id);
            Assert.False(stored.IsConfirmed(stored.Targets[0]));
            Assert.Single(Backup.Calls, c => c.StartsWith("same:", StringComparison.Ordinal));
        }

        [AvaloniaFact]
        public void Dialogs_ProbeHangs_UiResponsive()
        {
            var hang = new TaskCompletionSource<RepoProbe>();   // kommt nie zurück, auch nicht beim Abbruch
            Backup.Probe = (_, _) => hang.Task;
            TargetJobDialog d = NewJobAddEncrypted(Path.Combine(_host.Root, "haengt"));
            Pump.Until(() => d.Working && d.Encryption.ProbeCancel.IsVisible);
            Assert.False(d.Parts.Save.IsEnabled);
            Assert.False(Find(d, "_Ordner als Ziel …").IsEnabled);
            // ein zweiter Klick startet keine zweite Prüfung
            _host.Folders.Enqueue(Path.Combine(_host.Root, "zweiter"));
            Click(Find(d, "_Ordner als Ziel …"));
            Pump.Until(() => true);
            Assert.Equal(1, Backup.Probes);
            Assert.True(d.Encryption.ProbeCancel.IsEnabled);
            Click(d.Encryption.ProbeCancel);
            Pump.Until(() => !d.Working);
            Assert.True(d.Parts.Save.IsEnabled);
            Assert.False(d.Encryption.ProbeCancel.IsVisible);
            Assert.Empty(d.Draft.Targets);
            Assert.Equal(1, Backup.Probes);
            d.Close();

            // das Notfallblatt hängt (restic version): „Abbrechen“ schließt trotzdem
            BackupJobDefinition j = SaveEncrypted();
            Backup.Sheet = _ => new TaskCompletionSource<string>().Task;
            var sheet = new EmergencySheetDialog(Backup, _host, j.Id, null);
            sheet.Show();
            Pump.Until(() => Backup.Calls.Contains("sheet:Tresor"));
            Assert.False(sheet.Ready);
            Assert.False(sheet.Parts.Save.IsEnabled);
            Click(sheet.Parts.Cancel);
            Pump.Until(() => !sheet.IsVisible);
        }

        [AvaloniaFact]
        public void EncryptionDialogs_AccessKeysUnique_AutomationNames()
        {
            BackupJobDefinition j = SaveEncrypted(confirmed: true);
            var target = new JobTarget { Name = "x", Path = Path.Combine(_host.Root, "x"), Store = TargetStore.Encrypted };
            var counts = new Dictionary<string, int>();
            foreach (string lang in new[] { "de", "en" })
            {
                L.Init(lang);
                foreach ((string name, Control dialog) in new (string, Control)[]
                {
                    ("Neues Kennwort", new EncryptedTargetDialog()),
                    ("Verbinden", new EncryptedTargetDialog(Backup, target, null)),
                    ("Notfallblatt", new EmergencySheetDialog(Backup, _host, j.Id, null)),
                    ("Kennwort ändern", new PasswordChangeDialog(Backup, j)),
                    ("Kennwort eingeben", new PasswordEntryDialog(Backup, j)),
                    ("Fenster", new TargetJobWindow(_host)),
                    ("Dialog verschlüsselt", new TargetJobDialog(j, _host)),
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
    /// Die echte Fassung von <see cref="IBackupHost"/> (<see cref="UiHost.BackupHost"/>) mit restic auf Temp-Ordnern: Probe, Verbinden, Bindung,
    /// „Kennwort eingeben“ samt altem Schlüssel, Ortswechsel, Notfallblatt. Setzt die Pfade des Sicherungskerns: allein, wie die Tests der
    /// Kommandozeile.
    /// </summary>
    [Collection(CommandLineCollection.Name)]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public sealed class BackupHostTests : IDisposable
    {
        const string Pw = "QWERT-ZUPAS-DFGHJ-KLYXC-VBNMQ-WERTZ", Other = "ANDER-ESKEN-NWORT-23456-789AB-CDEFG";
        readonly string _dir = Path.Combine(Path.GetTempPath(), "aitri-backuphost-" + Guid.NewGuid().ToString("N"));
        readonly string? _data = Resilienz.BackupPaths.DataDirOverride, _restic = Resilienz.BackupPaths.ResticOverride,
            _cache = Resilienz.BackupPaths.ResticCacheOverride, _rclone = Resilienz.BackupPaths.RcloneOverride;

        public BackupHostTests()
        {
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

        static JobTarget Encrypted(string name, string path) => new() { Name = name, Path = path, Store = TargetStore.Encrypted };

        static string Init(JobTarget t, string password) => Resilienz.ResticRepo.Init(
            Resilienz.TargetJobRunner.ToBackupJob(new BackupJobDefinition { Targets = [t] }).Targets[0], password, new Resilienz.Progress());

        /// <summary>
        /// 0.8.1 mit echtem restic: „Kennwort eingeben“ prüft gegen jede gemerkte Sicherung – öffnet es eine, lehnt die andere es ab, ist es
        /// abgelehnt (Review T10 M8); Verbinden meldet ein falsches Kennwort als solches (B-M3); „Marke der Stände …“ liest die Marken und merkt
        /// eine andere (B-M10): Kennung bleibt, Blatt unbestätigt, gezählte Stände verworfen; ohne Bindung mit Grund abgelehnt.
        /// </summary>
        [Fact]
        public async Task BackupHost_RealRestic_TwoBindings_WrongPasswordFlag_Retag()
        {
            var secrets = new MemorySecrets();
            var store = new JobStore(Folder("einstellungen2"));
            var host = new UiHost.BackupHost(null, store, secrets);
            CancellationToken ct = TestContext.Current.CancellationToken;
            JobTarget a = Encrypted("A", Folder("ta")), c = Encrypted("C", Folder("tc")), n = Encrypted("N", Folder("tn"));
            string idA = Init(a, Pw), idC = Init(c, Other);
            var job = new BackupJobDefinition
            {
                Name = "Zwei", SecretStamp = "0123456789abcdef",
                Sources = [new JobSource { Path = Folder("quelle2"), Name = "quelle2" }], Targets = [a, c, n],
            };
            Assert.True(job.Confirm(a.Id, job.Fingerprint(a)));
            store.Save(job, null);
            secrets.Write(job.Id, Pw);
            await host.BindAsync(job.Id, a.Id, idA, null);
            await host.BindAsync(job.Id, c.Id, idC, null);

            PasswordEntryCheck mixed = await host.CheckPasswordAsync(job, Pw, ct);
            Assert.True(mixed.AnyBound);
            Assert.Contains("„C“", mixed.Error);
            Assert.True((await host.ConnectAsync(c, Pw, ct)).WrongPassword);
            Assert.False((await host.ConnectAsync(a, Pw, ct)).WrongPassword);

            string own = "aitri-" + job.Id.ToString("N")[..16];
            // Review 0.8.1 M3: ein zweiter Job sichert in dieselbe Sicherung – seine Marke wird genannt
            var second = new BackupJobDefinition
            {
                Name = "Zweiter", SecretStamp = "0123456789abcdef",
                Sources = [new JobSource { Path = Folder("quelle3"), Name = "quelle3" }], Targets = [Encrypted("A2", a.Path)],
            };
            store.Save(second, null);
            await host.BindAsync(second.Id, second.Targets[0].Id, idA, "csam-ffeeddccbbaa9988");
            RepoTags tags = await host.TagsAsync(job, a, ct);
            Assert.Equal((own, own), (tags.Current, tags.Own));
            Assert.Empty(tags.Tags);
            Assert.Equal("Zweiter", tags.Others!["csam-ffeeddccbbaa9988"]);
            Assert.False(tags.Others.ContainsKey(own));
            string state = Resilienz.BackupPaths.TargetState(job.Id.ToString("N"), a.Id);
            File.WriteAllText(Path.Combine(state, "staende.txt"), "#CSAM-STAENDE 1\nanzahl=7\nletzter=\n");
            await host.RetagAsync(job.Id, a.Id, "csam-0011223344556677");
            Resilienz.RepoBinding b = Resilienz.ResticRepo.ReadBinding(job.Id.ToString("N"), a.Id);
            Assert.Equal((idA, "csam-0011223344556677"), (b.RepoId, b.Tag));
            Assert.False(File.Exists(Path.Combine(state, "staende.txt")));
            BackupJobDefinition after = (BackupJobDefinition)store.Get("Zwei")!;
            Assert.False(after.IsConfirmed(after.Targets[0]));
            Assert.Equal("csam-0011223344556677", (await host.TagsAsync(after, a, ct)).Current);

            // ohne gemerkte Sicherung: Grund statt Marken
            var e = await Assert.ThrowsAsync<InvalidOperationException>(() => host.TagsAsync(after, n, ct));
            Assert.Contains("erste Lauf", e.Message);
        }

        [Fact]
        public async Task BackupHost_RealRestic_ProbeConnectCheckKeepRelocate()
        {
            var secrets = new MemorySecrets();
            var store = new JobStore(Folder("einstellungen"));
            var host = new UiHost.BackupHost(null, store, secrets);
            CancellationToken ct = TestContext.Current.CancellationToken;

            JobTarget a = Encrypted("A", Folder("a"));
            Assert.Equal(TargetFolderState.Empty, (await host.ProbeAsync(a, ct)).State);
            string idA = Init(a, Pw);
            Assert.Equal(TargetFolderState.Repository, (await host.ProbeAsync(a, ct)).State);
            JobTarget foreign = Encrypted("F", Folder("fremd"));
            File.WriteAllText(Path.Combine(foreign.Path, "x.txt"), "x");
            Assert.Equal(TargetFolderState.Foreign, (await host.ProbeAsync(foreign, ct)).State);

            // verbinden: falsches Kennwort abgelehnt (ohne das Kennwort im Text), richtiges liefert Kennung und (noch keine) Marken
            RepoConnect wrong = await host.ConnectAsync(a, Other, ct);
            Assert.NotNull(wrong.Error);
            Assert.DoesNotContain(Other, wrong.Error);
            RepoConnect right = await host.ConnectAsync(a, Pw, ct);
            Assert.Null(right.Error);
            Assert.Equal(idA, right.RepoId);
            Assert.Empty(right.Tags);

            var job = new BackupJobDefinition
            {
                Name = "Tresor", SecretStamp = "0123456789abcdef",
                Sources = [new JobSource { Path = Folder("quelle"), Name = "quelle" }], Targets = [a],
            };
            store.Save(job, null);
            // noch nichts gemerkt: nichts zu prüfen
            Assert.False((await host.CheckPasswordAsync(job, Pw, ct)).AnyBound);
            await host.BindAsync(job.Id, a.Id, idA, null);
            Resilienz.RepoBinding b = Resilienz.ResticRepo.ReadBinding(job.Id.ToString("N"), a.Id);
            Assert.Equal((idA, "aitri-" + job.Id.ToString("N")[..16]), (b.RepoId, b.Tag));

            PasswordEntryCheck no = await host.CheckPasswordAsync(job, Other, ct);
            Assert.True(no.AnyBound);
            Assert.Contains("„A“", no.Error);
            PasswordEntryCheck ok = await host.CheckPasswordAsync(job, Pw, ct);
            Assert.Null(ok.Error);
            Assert.Empty(ok.OldKeys);

            // der Schlüssel des Kennworts ist als alter Schlüssel vermerkt: gemeldet; „trotzdem“ nimmt ihn aus dem Vermerk
            string key = Resilienz.ResticRepo.CurrentKey(Resilienz.TargetJobRunner.ToBackupJob(job).Targets[0], Pw, new Resilienz.Progress());
            string oldFile = Path.Combine(Resilienz.BackupPaths.TargetState(job.Id.ToString("N"), a.Id), Resilienz.ResticRunner.OldKeyFile);
            File.WriteAllText(oldFile, "0000000000000000000000000000000000000000000000000000000000000000\n" + key + "\n");
            OldKeyHit hit = Assert.Single((await host.CheckPasswordAsync(job, Pw, ct)).OldKeys);
            Assert.Equal((a.Id, key), (hit.TargetId, hit.KeyId));
            await host.KeepKeysAsync(job.Id, [hit]);
            Assert.Equal("0000000000000000000000000000000000000000000000000000000000000000\n", File.ReadAllText(oldFile));
            Assert.Empty((await host.CheckPasswordAsync(job, Pw, ct)).OldKeys);

            // Ort ändern: nur, wo dieselbe Sicherung liegt
            secrets.Write(job.Id, Pw);
            JobTarget elsewhere = Encrypted("A", Folder("b"));
            elsewhere.Id = a.Id;
            Init(elsewhere, Pw);
            Assert.Contains("nicht dieselbe", await host.SameRepositoryAsync(job, a, elsewhere, ct));
            JobTarget copy = Encrypted("A", Folder("kopie"));
            copy.Id = a.Id;
            foreach (string f in Directory.GetFiles(a.Path, "*", SearchOption.AllDirectories))
            {
                string to = Path.Combine(copy.Path, Path.GetRelativePath(a.Path, f));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(f, to);
            }
            Assert.Null(await host.SameRepositoryAsync(job, a, copy, ct));
            Assert.Null(await host.SameRepositoryAsync(job, Encrypted("N", Folder("nie")), copy, ct));   // ohne gemerkte Sicherung

            // Notfallblatt (restic version im Hintergrund) und Kennwort ablegen/lesen/löschen
            string html = await host.SheetHtmlAsync(job, Pw, ct);
            Assert.Contains(Pw, html);
            Assert.Contains("Tresor", html);
            Assert.Null(await host.PasswordChangeBlockerAsync(job));
            await host.WriteSecretAsync(job.Id, Other);
            Assert.Equal(Other, (await host.ReadSecretAsync(job.Id)).Value);
            await host.DeleteSecretAsync(job.Id);
            Assert.Equal(SecretState.Missing, (await host.ReadSecretAsync(job.Id)).State);
        }
    }
}
