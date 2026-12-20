using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>
    /// Lauf in ein verschlüsseltes Ziel (Task 7): Job „sichern“ über <see cref="TargetJobRunner"/> mit einem Kennwort im Speicher
    /// (<see cref="IJobSecrets"/>) gegen das echte tools\restic.exe – Notfallblatt, Kennwort, Bindung an das Repository, Stände und Zähler,
    /// Probelauf, Abbruch, Sperren und was am Ziel (nicht) zu lesen ist. Übernommen aus ArchiveManager v1.9.0 (EncryptedRunTests). Die Daten
    /// sind absichtlich klein – fast jeder Test startet restic mehrmals.
    /// </summary>
    [Collection("BackupPaths")]
    public sealed class EncryptedRunTests : IDisposable
    {
        const string Pw = "geüheim \"$x\" %PATH% 99";
        const string NewPw = "nüu \"$%PATH%\" anders 7";
        const string JobName = "Geheimauftrag";

        readonly TestDir dir = new TestDir();
        readonly string src, zielDir, data, settings;
        readonly JobStore store;
        readonly MemorySecrets secrets = new MemorySecrets();
        readonly List<Restic> calls = new List<Restic>();

        public EncryptedRunTests()
        {
            L.Init("de");
            src = Path.Combine(dir.Path, "quelle", "Docs");
            zielDir = Path.Combine(dir.Path, "ziel");
            data = Path.Combine(dir.Path, "daten");
            settings = Path.Combine(dir.Path, "einstellungen");
            Directory.CreateDirectory(src);
            Directory.CreateDirectory(zielDir);
            Directory.CreateDirectory(settings);
            BackupPaths.DataDirOverride = data;
            BackupPaths.RcloneOverride = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
            BackupPaths.ResticOverride = Path.Combine(TestEnv.RepoRoot, "tools", "restic.exe");
            BackupPaths.ResticCacheOverride = Path.Combine(dir.Path, "cache");
            ResticRepo.Created = r => { lock (calls) calls.Add(r); };
            ResticRunner.LockRetryWait = TimeSpan.FromMilliseconds(200);
            store = new JobStore(settings);
            TargetJobRunner.Register(store);
        }

        public void Dispose()
        {
            ResticRepo.Created = null;
            ResticRunner.TestBeforeBackup = null;
            ResticRunner.TestBackupArgs = null;
            ResticRunner.LockRetries = 3;
            ResticRunner.LockRetryWait = TimeSpan.FromSeconds(2);
            BackupRunner.TestLister = null;
            BackupRunner.TestAfterCall = null;
            BackupJobStore.OtherJobs = null;
            BackupPaths.DataDirOverride = TestData.Default;
            BackupPaths.RcloneOverride = null;
            BackupPaths.ResticOverride = null;
            BackupPaths.ResticCacheOverride = null;
            dir.Dispose();
        }

        // ---------- Helfer ----------

        /// <summary>Kennwörter im Speicher; <see cref="Fail"/>: Read wirft (Datei gesperrt). Zählt, wie oft geschrieben wurde.</summary>
        sealed class MemorySecrets : IJobSecrets
        {
            public readonly Dictionary<Guid, JobSecret> Items = new Dictionary<Guid, JobSecret>();
            public Exception Fail;
            public int Writes;

            public JobSecret Read(Guid jobId)
            {
                if (Fail != null) throw Fail;
                lock (Items) return Items.TryGetValue(jobId, out JobSecret s) ? s : new JobSecret(SecretState.Missing, null);
            }

            public void Write(Guid jobId, string password)
            {
                Writes++;
                lock (Items) Items[jobId] = new JobSecret(SecretState.Ok, password);
            }

            public void Delete(Guid jobId) { lock (Items) Items.Remove(jobId); }

            /// <summary>Setzt ein Kennwort, ohne als Schreiben des Laufs zu zählen.</summary>
            public void Set(Guid jobId, JobSecret s) { lock (Items) Items[jobId] = s; }
        }

        /// <summary>Ein Job „sichern“ mit einem verschlüsselten Ziel „Tresor“ (Notfallblatt bestätigt, außer <paramref name="confirmed"/> =
        /// false) und Kennwort im Speicher (<paramref name="password"/> null: keines), gespeichert. Quellnamen aus den Ordnernamen.</summary>
        BackupJobDefinition NewJob(bool confirmed = true, string password = Pw, params string[] sources)
        {
            var j = new BackupJobDefinition { Name = JobName, SecretStamp = BackupJobDefinition.NewSecretStamp() };
            foreach (string s in sources.Length == 0 ? new[] { src } : sources) j.Sources.Add(new JobSource { Path = s });
            j.Targets.Add(new JobTarget { Name = "Tresor", Path = zielDir, Store = TargetStore.Encrypted });
            if (confirmed) Assert.True(j.Confirm(j.Targets[0].Id, j.Fingerprint(j.Targets[0])));
            if (password != null) secrets.Set(j.Id, new JobSecret(SecretState.Ok, password));
            store.Save(j, null);
            return j;
        }

        RunResult Run(BackupJobDefinition j, RunReason reason = RunReason.Manual, JobRunOptions o = null, CancellationToken ct = default,
            bool withSecrets = true) =>
            new TargetJobRunner(store, TargetJobRunner.BackupKind, withSecrets ? secrets : null).RunAsync(j, reason, o ?? JobRunOptions.Default, null, ct)
                .GetAwaiter().GetResult();

        /// <summary>Das Ergebnis des verschlüsselten Ziels (des ersten Ziels namens „Tresor“).</summary>
        static TargetResult Tresor(RunResult r) => r.Targets.Single(t => t.TargetName == "Tresor");

        static TargetResult AssertOk(RunResult r)
        {
            TargetResult t = Tresor(r);
            Assert.True(t.Outcome == TargetOutcome.Ok, "Ergebnis " + t.Outcome + ": " + t.Detail + " / " + r.Summary);
            return t;
        }

        static BackupTarget Bt(BackupJobDefinition j) => TargetJobRunner.ToBackupJob(j).Targets.Single(t => t.Name == "Tresor");

        static string Id(BackupJobDefinition j) => j.Id.ToString("N");

        string State(BackupJobDefinition j) => BackupPaths.TargetStatePath(Id(j), j.Targets[0].Id);

        static readonly DateTime M1 = new DateTime(2025, 1, 1, 12, 0, 0), M2 = new DateTime(2025, 2, 1, 12, 0, 0);

        string Src(string rel, string content, DateTime? mtime = null, string root = null)
        {
            string full = Path.Combine(root ?? src, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, content);
            File.SetLastWriteTime(full, mtime ?? M1);
            return full;
        }

        // Dateien eines Stands als Windows-Pfade (restic ls … --json)
        static HashSet<string> Snapshot(BackupTarget t, string snapshot = "latest", string password = Pw)
        {
            var r = Restic.For(t, password).Run(new[] { "ls", snapshot }, new Progress());
            Assert.True(r.ExitCode == 0, "ls: " + r.ExitCode + " " + string.Join(" | ", r.Errors));
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in r.StdOut.Split('\n'))
            {
                if (line.Trim().Length == 0) continue;
                using (var doc = JsonDocument.Parse(line))
                {
                    var e = doc.RootElement;
                    if (e.TryGetProperty("type", out var ty) && ty.GetString() == "file")
                        set.Add(WinPath(e.GetProperty("path").GetString()));
                }
            }
            return set;
        }

        // "/D/Daten/a.txt" → "D:\Daten\a.txt"
        static string WinPath(string p) => p[1] + ":" + p.Substring(2).Replace('/', '\\');

        static int SnapshotCount(BackupJobDefinition j, string password = Pw) =>
            ResticRepo.Info(Bt(j), password, ResticRepo.DefaultTag(TargetJobRunner.ToBackupJob(j)), new Progress()).Snapshots;

        bool TargetEmpty() => !Directory.EnumerateFileSystemEntries(zielDir).Any();

        List<string> CallLines()
        {
            lock (calls) return calls.SelectMany(c => c.CallLog).ToList();
        }

        StateIndex Last(BackupJobDefinition j) => BackupRunner.ReadLast(Path.Combine(State(j), BackupRunner.LastFile));

        // ---------- Review 1: Notfallblatt, Kennwort ----------

        // Ohne bestätigtes Notfallblatt läuft das Ziel aus keinem Weg (Fenster, Zeitplan, Programmstart, Anstecken, Kommandozeile), auch nicht
        // als Probelauf: restic startet nicht, am Ziel und im lokalen Stand entsteht nichts
        [Fact]
        public void Encrypted_SheetNotConfirmed_NeverRuns_AllReasons()
        {
            Src("a.txt", "a");
            BackupJobDefinition j = NewJob(confirmed: false);
            string text = string.Format("Das Notfallblatt für das Ziel „{0}“ ist noch nicht bestätigt. Im Fenster „Daten sichern“ das Notfallblatt erzeugen und bestätigen.", "Tresor");
            foreach (RunReason reason in new[] { RunReason.Manual, RunReason.Schedule, RunReason.AppStart, RunReason.DriveArrived, RunReason.CommandLine })
            foreach (JobRunOptions o in new[] { JobRunOptions.Default, new JobRunOptions(DryRun: true) })
            {
                RunResult r = Run(j, reason, o);
                TargetResult t = Tresor(r);
                Assert.Equal(TargetOutcome.NotConfirmed, t.Outcome);
                Assert.Equal(text, t.Detail);
                Assert.Null(t.LogPath);
            }
            Assert.Empty(CallLines());
            Assert.True(TargetEmpty());
            Assert.Null(Last(j));
            Assert.Empty(RunHistory.Read(Id(j), j.Targets[0].Id));
        }

        // Kennwort fehlt bzw. ist auf diesem Rechner nicht lesbar: PasswordMissing mit je eigenem Text (beide mit „Kennwort eingeben“), restic
        // startet nicht, das abgelegte Kennwort wird nie überschrieben. Ein Lesefehler (Datei gesperrt) ist kein Verlust: Failed.
        [Fact]
        public void Encrypted_PasswordMissingOrUnreadable_NoRestic()
        {
            Src("a.txt", "a");
            BackupJobDefinition j = NewJob(password: null);
            TargetResult missing = Tresor(Run(j, RunReason.Schedule));
            Assert.Equal(TargetOutcome.PasswordMissing, missing.Outcome);
            Assert.Contains("fehlt auf diesem Rechner", missing.Detail);
            Assert.Contains("Kennwort eingeben", missing.Detail);

            secrets.Set(j.Id, new JobSecret(SecretState.Unreadable, null));
            TargetResult unreadable = Tresor(Run(j));
            Assert.Equal(TargetOutcome.PasswordMissing, unreadable.Outcome);
            Assert.Contains("nicht lesbar", unreadable.Detail);
            Assert.Contains("Kennwort eingeben", unreadable.Detail);
            Assert.NotEqual(missing.Detail, unreadable.Detail);
            Assert.Equal(SecretState.Unreadable, secrets.Read(j.Id).State);

            secrets.Fail = new IOException("Die Datei wird von einem anderen Prozess verwendet.");
            TargetResult locked = Tresor(Run(j));
            Assert.Equal(TargetOutcome.Failed, locked.Outcome);
            Assert.Contains("von einem anderen Prozess verwendet", locked.Detail);
            secrets.Fail = new UnauthorizedAccessException("Zugriff verweigert.");
            Assert.Equal(TargetOutcome.Failed, Tresor(Run(j)).Outcome);

            // ohne IJobSecrets (Fassung ohne Kennwörter): fehlt
            RunResult none = Run(j, withSecrets: false);
            Assert.Equal(TargetOutcome.PasswordMissing, Tresor(none).Outcome);

            Assert.Empty(CallLines());
            Assert.True(TargetEmpty());
            Assert.Equal(0, secrets.Writes);
            // die Ablehnungen stehen im Verlauf (das Fenster zeigt den letzten Lauf), ohne das Kennwort
            Assert.Contains(RunHistory.Read(Id(j), j.Targets[0].Id), e => e.Result == BackupResult.PasswordMissing);
        }

        // 0.8.1 (Schlussprüfung A-M1): ein Lauf mit veralteter Job-Kopie (das Kennwort wurde inzwischen gewechselt, neuer Kennwortstand im
        // gespeicherten Job, neues Blatt unbestätigt) läuft nicht – unter der Laufsperre zählt der gespeicherte Stand; restic startet nicht, der
        // alte Schlüssel bleibt
        [Fact]
        public void Encrypted_StaleJobCopy_NewStampStored_Refused()
        {
            Src("a.txt", "a");
            BackupJobDefinition j = NewJob();
            BackupJobDefinition stale = j.Clone();
            Assert.True(stale.IsConfirmed(stale.Targets[0]));
            Assert.True(store.Update(j.Id, x =>
            {
                ((BackupJobDefinition)x).SecretStamp = BackupJobDefinition.NewSecretStamp();
                return true;
            }));
            secrets.Set(j.Id, new JobSecret(SecretState.Ok, NewPw));

            foreach (RunReason reason in new[] { RunReason.Manual, RunReason.Schedule })
            {
                TargetResult t = Tresor(Run(stale, reason));
                Assert.Equal(TargetOutcome.NotConfirmed, t.Outcome);
            }
            Assert.Empty(CallLines());
            Assert.True(TargetEmpty());

            // Review 0.8.1 M5: inzwischen auch umbenannt – gefunden über die Id, ebenfalls abgelehnt
            var renamed = (BackupJobDefinition)store.Get(JobName)!;
            renamed.Name = JobName + " neu";
            store.Save(renamed, JobName);
            Assert.Equal(TargetOutcome.NotConfirmed, Tresor(Run(stale, RunReason.Schedule)).Outcome);
            Assert.Empty(CallLines());
        }

        [Fact]
        public void Encrypted_WrongPassword_PasswordMissing()
        {
            Src("a.txt", "a");
            BackupJobDefinition j = NewJob();
            AssertOk(Run(j));
            secrets.Set(j.Id, new JobSecret(SecretState.Ok, NewPw));
            Src("b.txt", "b");
            TargetResult t = Tresor(Run(j));
            Assert.Equal(TargetOutcome.PasswordMissing, t.Outcome);
            Assert.Contains("passt nicht", t.Detail);
            Assert.Equal(1, SnapshotCount(j));
            Assert.False(Last(j).Files.ContainsKey("Docs/b.txt"));
        }

        [Fact]
        public void Encrypted_ResticMissing_Failed()
        {
            Src("a.txt", "a");
            BackupJobDefinition j = NewJob();
            string gone = Path.Combine(dir.Path, "fehlt", "restic.exe");
            BackupPaths.ResticOverride = gone;
            TargetResult t = Tresor(Run(j));
            Assert.Equal(TargetOutcome.Failed, t.Outcome);
            Assert.Contains("restic fehlt: " + gone, t.Detail);
            Assert.Empty(CallLines());
            Assert.True(TargetEmpty());
        }

        // ---------- Stände, Zähler, Bindung ----------

        [Fact]
        public void Encrypted_FirstRun_CreatesRepo_SecondRun_CountsLocally()
        {
            string bilder = Path.Combine(dir.Path, "quelle", "Bilder");
            string a = Src("a.txt", "a"), b = Src(@"sub\b.txt", "b"), c = Src("c.jpg", "c", root: bilder);
            BackupJobDefinition j = NewJob(true, Pw, src, bilder);
            RunResult r = Run(j);
            TargetResult t = AssertOk(r);
            Assert.Equal(3, t.New);
            Assert.True(t.Bytes > 0);
            Assert.Equal(new[] { a, b, c }.OrderBy(x => x), Snapshot(Bt(j)).OrderBy(x => x));
            Assert.DoesNotContain(CallLines(), l => l.StartsWith("snapshots"));
            Assert.False(File.Exists(Path.Combine(State(j), "liste.bin")));
            RepoBinding bind = ResticRepo.ReadBinding(Id(j), j.Targets[0].Id);
            Assert.Equal(ResticRepo.DefaultTag(TargetJobRunner.ToBackupJob(j)), bind.Tag);
            RepoInfo info = ResticRunner.LastInfo(Id(j), j.Targets[0].Id);
            Assert.Equal(1, info.Snapshots);
            Assert.NotNull(info.Last);
            Assert.True(File.Exists(Path.Combine(zielDir, "config")));
            // Stand und Anzahl im ausführlichen Protokoll; kein Protokoll am Ziel
            Assert.Contains("Stände am Ziel: 1", File.ReadAllText(t.LogPath));
            Assert.False(Directory.Exists(Path.Combine(zielDir, TargetLayout.Meta)));

            lock (calls) calls.Clear();
            Src("a.txt", "a, jetzt länger", M2);
            File.Delete(c);
            string d = Src("d.txt", "d");
            TargetResult t2 = AssertOk(Run(j, RunReason.Schedule));
            Assert.Equal((1, 1, 1), (t2.New, t2.Changed, t2.Deleted));
            Assert.Equal(2, ResticRunner.LastInfo(Id(j), j.Targets[0].Id).Snapshots);
            Assert.DoesNotContain(CallLines(), l => l.StartsWith("snapshots"));
            Assert.DoesNotContain(CallLines(), l => l.StartsWith("backup") && l.Contains("--force"));
            Assert.Equal(new[] { a, b, d }.OrderBy(x => x), Snapshot(Bt(j)).OrderBy(x => x));
            Assert.Equal(2, SnapshotCount(j));
            // Verlauf: zwei echte Läufe
            Assert.Equal(2, RunHistory.Read(Id(j), j.Targets[0].Id).Count);
        }

        // F1: ein Lauf ohne Fenster legt in einem Zielordner ohne Bindung keine Sicherung an (fremdes Laufwerk mit gleichem Buchstaben); erst
        // ein Lauf von Hand richtet das Ziel ein, danach läuft es auch ohne Fenster
        [Fact]
        public void Encrypted_NewTarget_UnattendedRefused_ManualCreates()
        {
            Src("a.txt", "a");
            BackupJobDefinition j = NewJob();
            foreach (RunReason reason in new[] { RunReason.Schedule, RunReason.DriveArrived, RunReason.CommandLine })
            {
                TargetResult t = Tresor(Run(j, reason));
                Assert.Equal(TargetOutcome.NotConfirmed, t.Outcome);
                Assert.Contains("noch nicht eingerichtet", t.Detail);
            }
            Assert.True(TargetEmpty());
            Assert.DoesNotContain(CallLines(), l => l.StartsWith("init") || l.StartsWith("backup"));
            AssertOk(Run(j));
            Src("b.txt", "b");
            AssertOk(Run(j, RunReason.Schedule));
            Assert.Equal(2, SnapshotCount(j));
        }

        // Am Ziel liegt nach dem Binden eine andere Sicherung (gleiches Kennwort) bzw. gar keine: RepoMismatch, nie still neu angelegt
        [Fact]
        public void Encrypted_RepoSwapped_RepoMismatch_NoInit()
        {
            Src("a.txt", "a");
            BackupJobDefinition j = NewJob();
            AssertOk(Run(j));
            foreach (var e in Directory.EnumerateDirectories(zielDir)) Directory.Delete(e, true);
            foreach (var e in Directory.EnumerateFiles(zielDir)) File.Delete(e);
            lock (calls) calls.Clear();
            TargetResult gone = Tresor(Run(j));
            Assert.Equal(TargetOutcome.RepoMismatch, gone.Outcome);
            Assert.True(TargetEmpty());

            Assert.Equal(0, Restic.For(Bt(j), Pw).Run(new[] { "init" }, new Progress()).ExitCode);
            TargetResult other = Tresor(Run(j));
            Assert.Equal(TargetOutcome.RepoMismatch, other.Outcome);
            Assert.Contains("Es wird keine neue angelegt", other.Detail);
            Assert.Equal(0, SnapshotCount(j));
            Assert.DoesNotContain(CallLines(), l => l.StartsWith("init") || l.StartsWith("backup"));
        }

        [Fact]
        public void Encrypted_DamagedBinding_RepoMismatch_NothingCreated()
        {
            Src("a.txt", "a");
            BackupJobDefinition j = NewJob();
            Directory.CreateDirectory(State(j));
            File.WriteAllText(Path.Combine(State(j), "repo.txt"), "kaputt");
            Assert.Equal(TargetOutcome.RepoMismatch, Tresor(Run(j)).Outcome);
            Assert.True(TargetEmpty());
        }

        [Fact]
        public void Encrypted_ForeignFolder_Failed()
        {
            Src("a.txt", "a");
            File.WriteAllText(Path.Combine(zielDir, "fremd.txt"), "fremd");
            BackupJobDefinition j = NewJob();
            TargetResult t = Tresor(Run(j));
            Assert.Equal(TargetOutcome.Failed, t.Outcome);
            Assert.Contains("nicht leer und enthält keine verschlüsselte Sicherung", t.Detail);
            Assert.Equal(new[] { "fremd.txt" }, Directory.EnumerateFileSystemEntries(zielDir).Select(Path.GetFileName).ToArray());
        }

        // Repository ohne gemerkte Bindung (erster Lauf brach nach dem Anlegen ab): der Lauf von Hand setzt es fort
        [Fact]
        public void Encrypted_UnboundRepo_ManualContinues()
        {
            Src("a.txt", "a");
            BackupJobDefinition j = NewJob();
            string id = ResticRepo.Init(Bt(j), Pw, new Progress());
            AssertOk(Run(j));
            Assert.Equal(id, ResticRepo.ReadBinding(Id(j), j.Targets[0].Id).RepoId);
            Assert.Equal(1, SnapshotCount(j));
        }

        // Mehrere Marken und keine Bindung: nicht raten, sondern RepoMismatch mit Hinweis aufs neue Verbinden; keine Zähler, keine Bindung
        [Fact]
        public void Encrypted_UnboundRepo_SeveralTags_RepoMismatch()
        {
            string a = Src("a.txt", "a");
            BackupJobDefinition j = NewJob();
            ResticRepo.Init(Bt(j), Pw, new Progress());
            string list = Path.Combine(dir.Path, "liste.bin");
            File.WriteAllBytes(list, new UTF8Encoding(false).GetBytes(a + "\0"));
            foreach (string tag in new[] { "aitri-eins", "aitri-zwei" })
                Assert.Equal(0, Restic.For(Bt(j), Pw).Run(new[] { "backup", "--files-from-raw", list, "--tag", tag }, new Progress()).ExitCode);
            TargetResult t = Tresor(Run(j));
            Assert.Equal(TargetOutcome.RepoMismatch, t.Outcome);
            Assert.Contains("neu verbinden", t.Detail);
            Assert.Equal(0, t.New);
            Assert.Null(ResticRepo.ReadBinding(Id(j), j.Targets[0].Id));
        }

        // ---------- Probelauf, Quellen, Ausschlüsse ----------

        [Fact]
        public void Encrypted_DryRun_CreatesNothing()
        {
            Src("a.txt", "a");
            Src(@"sub\b.txt", "b");
            BackupJobDefinition j = NewJob();
            TargetResult t = AssertOk(Run(j, RunReason.Schedule, new JobRunOptions(DryRun: true)));
            Assert.Equal(2, t.New);
            Assert.Contains("+ Docs/a.txt", t.Plan);
            Assert.Contains("+ Docs/sub/b.txt", t.Plan);
            Assert.True(TargetEmpty());
            Assert.Null(Last(j));
            Assert.Null(ResticRepo.ReadBinding(Id(j), j.Targets[0].Id));
            Assert.Null(ResticRunner.LastInfo(Id(j), j.Targets[0].Id));
            Assert.DoesNotContain(CallLines(), l => l.StartsWith("init") || l.StartsWith("backup"));

            // nach einem Lauf: nur die Änderung geplant, kein neuer Stand
            AssertOk(Run(j));
            Src("a.txt", "a, jetzt länger", M2);
            TargetResult t2 = AssertOk(Run(j, RunReason.Manual, new JobRunOptions(DryRun: true)));
            Assert.Contains("* Docs/a.txt", t2.Plan);
            Assert.Equal(1, SnapshotCount(j));
        }

        // Eine ganze Quelle fehlt: ein verschlüsselter Stand wäre unvollständig – gar nicht sichern, auch kein Repository anlegen
        [Fact]
        public void Encrypted_SourceUnreachable_NoSnapshot()
        {
            Src("a.txt", "a");
            string gone = Path.Combine(dir.Path, "quelle", "Weg");
            BackupJobDefinition j = NewJob(true, Pw, src, gone);
            foreach (JobRunOptions o in new[] { JobRunOptions.Default, new JobRunOptions(DryRun: true) })
            {
                TargetResult t = Tresor(Run(j, RunReason.Manual, o));
                Assert.Equal(TargetOutcome.Failed, t.Outcome);
                Assert.Contains(gone, t.Detail);
            }
            Assert.True(TargetEmpty());
            Assert.Null(Last(j));
            Assert.Empty(CallLines());
        }

        // Ein Job mit Zeitreise- und verschlüsseltem Ziel: dieselben Dateien (Ausschlüsse, Datenmüll) in beiden
        [Fact]
        public void Encrypted_ExcludesSameAsTimeTravel()
        {
            Src("a.txt", "a");
            Src("b.tmp", "tmp");
            Src("Thumbs.db", "müll");
            Src(@"cache\x.txt", "x");
            Src(@"sub\c.txt", "c");
            BackupJobDefinition j = NewJob();
            j.Excludes.AddRange(new[] { "*.tmp", "cache/" });
            j.ExcludeJunk = true;
            string tt = Path.Combine(dir.Path, "zeitreise");
            Directory.CreateDirectory(tt);
            j.Targets.Add(new JobTarget { Name = "Zeitreise", Path = tt });
            store.Save(j, j.Name);
            RunResult r = Run(j);
            AssertOk(r);
            Assert.Equal(TargetOutcome.Ok, r.Targets.Single(t => t.TargetName == "Zeitreise").Outcome);

            string akt = Path.Combine(tt, "aktuell");
            var inTt = Directory.EnumerateFiles(akt, "*", SearchOption.AllDirectories)
                .Select(f => f.Substring(akt.Length + 1).Replace('\\', '/')).OrderBy(x => x, StringComparer.Ordinal).ToList();
            var inSnap = Snapshot(Bt(j)).Select(f => "Docs/" + f.Substring(src.Length + 1).Replace('\\', '/'))
                .OrderBy(x => x, StringComparer.Ordinal).ToList();
            Assert.Equal(new[] { "Docs/a.txt", "Docs/sub/c.txt" }, inTt);
            Assert.Equal(inTt, inSnap);
        }

        // ---------- Abbruch, Sperren ----------

        // Abbruch unmittelbar vor dem Sichern: nichts im lokalen Stand, die Dateiliste ist weg; der nächste Lauf sichert alles
        [Fact]
        public void Encrypted_CancelThenResume()
        {
            string a = Src("a.txt", "a"), b = Src("b.txt", "b");
            BackupJobDefinition j = NewJob();
            using (var cts = new CancellationTokenSource())
            {
                ResticRunner.TestBeforeBackup = () => cts.Cancel();
                Assert.ThrowsAny<OperationCanceledException>(() => Run(j, ct: cts.Token));
            }
            Assert.Null(Last(j));
            Assert.False(File.Exists(Path.Combine(State(j), "liste.bin")));
            ResticRunner.TestBeforeBackup = null;
            TargetResult t = AssertOk(Run(j));
            Assert.Equal(2, t.New);
            Assert.Equal(new[] { a, b }.OrderBy(x => x), Snapshot(Bt(j)).OrderBy(x => x));
        }

        // M5: Abbruch, während restic wirklich sichert (Übertragung gebremst), und sofort danach ein neuer Lauf: kein „Fehlgeschlagen“ – die
        // Sperre des beendeten restic räumt der Lauf ab (bzw. versucht es nach kurzer Pause erneut) und sichert vollständig
        [Fact]
        public void Encrypted_CancelMidBackup_ImmediateRerun_Completes()
        {
            string big = Path.Combine(src, "gross.bin");
            var buf = new byte[1024 * 1024];
            new Random(5).NextBytes(buf);
            using (var f = File.Create(big)) for (int i = 0; i < 2; i++) f.Write(buf, 0, buf.Length);
            string a = Src("a.txt", "a");
            BackupJobDefinition j = NewJob();
            AssertOk(Run(j));          // Repository anlegen
            File.AppendAllText(a, " und mehr");
            new Random(6).NextBytes(buf);
            using (var f = File.Create(big)) for (int i = 0; i < 2; i++) f.Write(buf, 0, buf.Length);

            string locks = Path.Combine(zielDir, "locks");
            using (var cts = new CancellationTokenSource())
            {
                ResticRunner.TestBackupArgs = new[] { "--limit-upload", "50" };
                ResticRunner.TestBeforeBackup = () => Task.Run(() =>
                {
                    ResticProbeTests.Wait(() => Directory.Exists(locks) && Directory.GetFiles(locks).Length > 0, 30000);
                    cts.Cancel();
                });
                Assert.ThrowsAny<OperationCanceledException>(() => Run(j, ct: cts.Token));
            }
            Assert.False(File.Exists(Path.Combine(State(j), "liste.bin")));
            ResticRunner.TestBackupArgs = null;
            ResticRunner.TestBeforeBackup = null;
            TargetResult t = AssertOk(Run(j));
            Assert.Equal(2, t.Changed);
            Assert.Equal(2, ResticRunner.LastInfo(Id(j), j.Targets[0].Id).Snapshots);
        }

        // M5: gesperrt (Rückgabewert 11) – einmal: neuer Versuch nach kurzer Pause, der Lauf gelingt; dauerhaft: Fehler mit verständlichem
        // Text „gesperrt“ (nicht nur „Fehlgeschlagen“), lokaler Stand unverändert
        [Fact]
        public void Encrypted_Locked_RetriesThenReportsLocked()
        {
            Src("a.txt", "a");
            BackupJobDefinition j = NewJob();
            AssertOk(Run(j));
            int locked = 1;
            ResticRepo.Created = r =>
            {
                lock (calls) calls.Add(r);
                r.AfterRun = res =>
                {
                    if (res.Args.Count > 0 && res.Args[0] == "backup" && Interlocked.Decrement(ref locked) >= 0)
                    {
                        res.ExitCode = 11;
                        res.Errors.Add("repository is already locked exclusively");
                    }
                    return res;
                };
            };
            Src("b.txt", "b");
            AssertOk(Run(j));
            // der Testhaken meldet „gesperrt“ erst nach dem echten Aufruf (dessen Stand bleibt am Ziel): gezählt wird ein gelungener Lauf
            Assert.Equal(2, ResticRunner.LastInfo(Id(j), j.Targets[0].Id).Snapshots);
            Assert.Contains(Snapshot(Bt(j)), f => f.EndsWith("b.txt"));

            Src("c.txt", "c");
            locked = int.MaxValue;
            lock (calls) calls.Clear();
            TargetResult t = Tresor(Run(j));
            Assert.Equal(TargetOutcome.Failed, t.Outcome);
            Assert.Contains("gesperrt", t.Detail);
            Assert.Equal(ResticRunner.LockRetries + 1, CallLines().Count(l => l.StartsWith("backup")));
            Assert.False(Last(j).Files.ContainsKey("Docs/c.txt"));
            Assert.Contains("gesperrt", Run(j).Summary);
        }

        // 0.8.1 (Schlussprüfung A-M5): restic meldet „kein Platz“; hat das lokale Ziel genug Platz, ist ein Laufwerk dieses Rechners voll
        // (Zwischenspeicher, lokaler Stand) – gescheitert mit diesem Rat, nicht „Ziel voll“. Ist das Ziel wirklich voll: wie bisher QuotaFull.
        [Fact]
        public void Encrypted_LocalDiskFull_NotReportedAsTargetFull()
        {
            Src("a.txt", "a");
            BackupJobDefinition j = NewJob();
            AssertOk(Run(j));
            ResticRepo.Created = r =>
            {
                lock (calls) calls.Add(r);
                r.AfterRun = res =>
                {
                    if (res.Args.Count > 0 && res.Args[0] == "backup")
                    {
                        res.ExitCode = 1;
                        res.Errors.Add(@"Fatal: unable to save snapshot: write C:\Cache\x: There is not enough space on the disk.");
                    }
                    return res;
                };
            };
            try
            {
                Src("b.txt", "b");
                BackupRunner.FreeBytes = _ => 10L * 1024 * 1024 * 1024;
                TargetResult local = Tresor(Run(j));
                Assert.Equal(TargetOutcome.Failed, local.Outcome);
                Assert.Contains("Laufwerk dieses Rechners", local.Detail);
                Assert.DoesNotContain("Am Ziel ist kein Platz", local.Detail);

                BackupRunner.FreeBytes = _ => 0;
                TargetResult full = Tresor(Run(j));
                Assert.Equal(TargetOutcome.QuotaFull, full.Outcome);
            }
            finally { BackupRunner.FreeBytes = BackupRunner.DefaultFreeBytes; }
        }

        // ---------- Kennwortwechsel: übrig gebliebener alter Schlüssel ----------

        // alter-schluessel.txt (Kennwortwechsel, Task 8): der nächste gelungene Lauf entfernt den Schlüssel und die Datei; gibt es den Schlüssel
        // schon nicht mehr, gilt er ohne Warnung als erledigt
        [Fact]
        public void Encrypted_OldKey_RemovedAfterSuccessfulRun()
        {
            Src("a.txt", "a");
            BackupJobDefinition j = NewJob();
            AssertOk(Run(j));
            BackupTarget t = Bt(j);
            string oldKey = ResticRepo.CurrentKey(t, Pw, new Progress());
            ResticRepo.AddKey(t, Pw, NewPw, new Progress());
            secrets.Set(j.Id, new JobSecret(SecretState.Ok, NewPw));
            string file = Path.Combine(State(j), ResticRunner.OldKeyFile);
            File.WriteAllText(file, oldKey + "\n" + new string('a', 64) + "\n");

            Src("b.txt", "b");
            AssertOk(Run(j));
            Assert.False(File.Exists(file));
            Assert.Equal(12, Restic.For(t, Pw).Run(new[] { "cat", "config" }, new Progress()).ExitCode);
            Assert.Equal(0, Restic.For(t, NewPw).Run(new[] { "cat", "config" }, new Progress()).ExitCode);
        }

        // ---------- Nichts Lesbares am Ziel, Kennwort nirgends ----------

        // Nach zwei Läufen: keine Datei unter dem Ziel nennt Job-Name, Quellpfad oder einen Quelldateinamen (UTF-8 und UTF-16); Job-Datei,
        // CSV-Protokoll, ausführliches Protokoll, Verlauf und die restic-Aufrufe enthalten das Kennwort nicht
        [Fact]
        public void Encrypted_NoPlaintextAtTarget_NoPasswordInFiles()
        {
            Src("vertraulich.txt", "Inhalt im Klartext ABCDEFG");
            Src(@"Unterordner\bericht.docx", "noch mehr Klartext");
            BackupJobDefinition j = NewJob();
            RunResult r1 = Run(j);
            AssertOk(r1);
            Src("zweite.txt", "zweiter Klartext");
            RunResult r2 = Run(j);
            AssertOk(r2);

            var needles = new List<string> { JobName, src, src.Replace('\\', '/'), "vertraulich", "bericht.docx", "Unterordner", "zweite.txt", "ABCDEFG", "Klartext" };
            int n = 0;
            foreach (var f in Directory.EnumerateFiles(zielDir, "*", SearchOption.AllDirectories))
            {
                n++;
                string rel = f.Substring(zielDir.Length);
                foreach (var s in needles) Assert.DoesNotContain(s, rel, StringComparison.OrdinalIgnoreCase);
                byte[] bytes = File.ReadAllBytes(f);
                string content = Encoding.UTF8.GetString(bytes) + Encoding.Unicode.GetString(bytes);
                foreach (var s in needles) Assert.DoesNotContain(s, content, StringComparison.OrdinalIgnoreCase);
            }
            Assert.True(n > 0);

            // Kennwort: weder in den Aufrufen noch in einer Datei des Jobs (Job-Datei, CSV-Protokoll, Zustand) oder der Sicherung (ausführliches
            // Protokoll, Verlauf, lokaler Stand)
            Assert.NotEmpty(CallLines());
            foreach (var l in CallLines()) Assert.DoesNotContain("geüheim", l);
            var files = Directory.EnumerateFiles(settings, "*", SearchOption.AllDirectories)
                .Concat(Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories)).ToList();
            Assert.Contains(files, f => f.EndsWith("verlauf.tsv"));
            Assert.Contains(files, f => string.Equals(f, r2.LogPath, StringComparison.OrdinalIgnoreCase));
            Assert.Contains(files, f => string.Equals(f, Tresor(r2).LogPath, StringComparison.OrdinalIgnoreCase));
            foreach (var f in files)
            {
                byte[] bytes = File.ReadAllBytes(f);
                string text = Encoding.UTF8.GetString(bytes) + Encoding.Unicode.GetString(bytes);
                Assert.DoesNotContain("geüheim", text);
                Assert.DoesNotContain(Pw, text);
            }
        }

        // ---------- Ohne restic ----------

        [Fact]
        public void ToBackupJob_Encrypted()
        {
            var j = new BackupJobDefinition { Name = "S", Sources = [new JobSource { Path = src, Name = "Docs" }] };
            j.Targets.Add(new JobTarget { Id = "abcd1234", Path = zielDir, Store = TargetStore.Encrypted });
            j.Targets.Add(new JobTarget { Id = "efgh5678", Path = Path.Combine(dir.Path, "tt") });
            Assert.Equal(new[] { StoreMode.Encrypted, StoreMode.TimeTravel }, TargetJobRunner.ToBackupJob(j).Targets.Select(t => t.Mode));
        }

        // F8: alle Verzweigungen nach der Ablageart kennen „verschlüsselt“ – nie wie Zeitreise: kein Protokoll ans Ziel, kein Vergleich
        [Fact]
        public void StoreMode_Encrypted_HandledExplicitly()
        {
            var t = new BackupTarget { Name = "Tresor", Path = zielDir, Mode = StoreMode.Encrypted };
            var rep = new RunReport { Stamp = "2025-01-01_120000", Result = BackupResult.Ok, JobId = "j", TargetId = t.Id };
            Assert.Null(BackupLog.WriteTarget(rep, t));
            Assert.True(TargetEmpty());
            Assert.Equal("verschlüsselt", BackupStatus.ModeText(StoreMode.Encrypted));
            var job = new BackupJob { Name = "S" };
            job.Sources.Add(new BackupSource { Path = src, Name = "Docs" });
            job.Targets.Add(t);
            Assert.False(JobCheck.HasTimeTravel(job));
            Assert.Throws<NotSupportedException>(() => TargetCompare.TargetDir(t, job.Sources[0]));
            Assert.Equal(zielDir, BackupStatus.OpenTarget(job, t, Directory.Exists).Path);
            Assert.Equal("Kennwort fehlt oder passt nicht", BackupLog.ResultText(BackupResult.PasswordMissing));
            Assert.Equal("Sicherung am Ziel fehlt oder ist eine andere", BackupLog.ResultText(BackupResult.RepoMismatch));
            Assert.Equal(TargetOutcome.PasswordMissing, TargetJobRunner.ToOutcome(BackupResult.PasswordMissing, false));
            Assert.Equal(TargetOutcome.RepoMismatch, TargetJobRunner.ToOutcome(BackupResult.RepoMismatch, false));
            Assert.Equal(BackupResult.PasswordMissing, TargetJobRunner.ToBackupResult(TargetOutcome.PasswordMissing));
            Assert.Equal(BackupResult.RepoMismatch, TargetJobRunner.ToBackupResult(TargetOutcome.RepoMismatch));
            Assert.Equal("Kennwort fehlt oder passt nicht", TargetJobRunner.OutcomeText(TargetOutcome.PasswordMissing));
        }
    }
}
