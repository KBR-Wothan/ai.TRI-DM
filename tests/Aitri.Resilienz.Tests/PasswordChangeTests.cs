using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>
    /// Kennwort eines Jobs „sichern“ ändern (<see cref="PasswordChange"/>, Task 8) gegen das echte tools\restic.exe: an allen verschlüsselten
    /// Zielen mit Bindung; nie ein Ziel mit einem Kennwort, das sein Repository nicht kennt, und nie ein bestätigtes Notfallblatt, das nicht
    /// mehr öffnet (Ruling F2: erst der neue Kennwortstand, dann das Kennwort). Übernommen aus ArchiveManager v1.9.0 (PasswordChangeTests);
    /// die Daten sind absichtlich klein.
    /// </summary>
    [Collection("BackupPaths")]
    public sealed class PasswordChangeTests : IDisposable
    {
        const string Pw = "ABCDE-FGHJK-LMNPQ-RSTUV-WXYZ2-34567";
        const string NewPw = "neu \"$&^%PATH%\" anders 7";   // ein neues Kennwort ist druckbares ASCII (JobPasswords.EntryError)
        const string JobName = "Geheimjob";

        readonly TestDir dir = new TestDir();
        readonly string src, ziel1, ziel2, data, settings;
        readonly JobStore store;
        readonly TestSecrets secrets = new TestSecrets();
        readonly List<Restic> calls = new List<Restic>();
        readonly List<string> readOnly = new List<string>();   // Dateien, die ein Test schreibgeschützt hat (Dispose hebt es auf)

        public PasswordChangeTests()
        {
            L.Init("de");
            src = Path.Combine(dir.Path, "quelle", "Docs");
            ziel1 = Path.Combine(dir.Path, "ziel1");
            ziel2 = Path.Combine(dir.Path, "ziel2");
            data = Path.Combine(dir.Path, "daten");
            settings = Path.Combine(dir.Path, "einstellungen");
            Directory.CreateDirectory(src);
            Directory.CreateDirectory(ziel1);
            Directory.CreateDirectory(ziel2);
            Directory.CreateDirectory(settings);
            File.WriteAllText(Path.Combine(src, "a.txt"), "a");
            BackupPaths.DataDirOverride = data;
            BackupPaths.RcloneOverride = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
            BackupPaths.ResticOverride = Path.Combine(TestEnv.RepoRoot, "tools", "restic.exe");
            BackupPaths.ResticCacheOverride = Path.Combine(dir.Path, "cache");
            ResticRepo.Created = r => { lock (calls) calls.Add(r); };
            store = new JobStore(settings);
            TargetJobRunner.Register(store);
        }

        public void Dispose()
        {
            PasswordChange.TestHook = null;
            foreach (string f in readOnly) { try { File.SetAttributes(f, FileAttributes.Normal); } catch (Exception) { } }
            ResticRepo.Created = null;
            BackupJobStore.OtherJobs = null;
            BackupPaths.DataDirOverride = TestData.Default;
            BackupPaths.RcloneOverride = null;
            BackupPaths.ResticOverride = null;
            BackupPaths.ResticCacheOverride = null;
            dir.Dispose();
        }

        // ---------- Helfer ----------

        /// <summary>Kennwörter im Speicher; <see cref="FailWrite"/>: Write wirft (Datei gesperrt), ohne etwas zu ändern.</summary>
        sealed class TestSecrets : IJobSecrets
        {
            readonly Dictionary<Guid, JobSecret> items = new Dictionary<Guid, JobSecret>();
            public bool FailWrite, FailRead;
            public JobSecret Read(Guid jobId) { if (FailRead) throw new IOException("Testfehler beim Lesen"); lock (items) return items.TryGetValue(jobId, out JobSecret s) ? s : new JobSecret(SecretState.Missing, null); }
            public void Write(Guid jobId, string password)
            {
                if (FailWrite) throw new IOException("Testfehler beim Schreiben");
                lock (items) items[jobId] = new JobSecret(SecretState.Ok, password);
            }
            public void Delete(Guid jobId) { lock (items) items.Remove(jobId); }
            public void Set(Guid jobId, JobSecret s) { lock (items) items[jobId] = s; }
        }

        /// <summary>Job mit verschlüsselten lokalen Zielen „Tresor1“, „Tresor2“ … (Notfallblatt bestätigt) und Kennwort, gespeichert; die
        /// ersten <paramref name="ran"/> Ziele sind einmal gelaufen (Repository und Bindung vorhanden).</summary>
        BackupJobDefinition NewJob(int ran, params string[] zielPfade)
        {
            var j = new BackupJobDefinition { Name = JobName, SecretStamp = BackupJobDefinition.NewSecretStamp() };
            j.Sources.Add(new JobSource { Path = src });
            for (int i = 0; i < zielPfade.Length; i++)
                j.Targets.Add(new JobTarget { Name = "Tresor" + (i + 1), Path = zielPfade[i], Store = TargetStore.Encrypted });
            foreach (JobTarget t in j.Targets) Assert.True(j.Confirm(t.Id, j.Fingerprint(t)));
            secrets.Write(j.Id, Pw);
            store.Save(j, null);
            for (int i = 0; i < ran; i++) AssertRunOk(j, j.Targets[i].Id);
            return j;
        }

        RunResult RunJob(BackupJobDefinition j, string targetId = null, RunReason reason = RunReason.Manual) =>
            new TargetJobRunner(store, TargetJobRunner.BackupKind, secrets)
                .RunAsync(j, reason, new JobRunOptions(TargetId: targetId), null, default).GetAwaiter().GetResult();

        void AssertRunOk(BackupJobDefinition j, string targetId)
        {
            RunResult r = RunJob(j, targetId);
            TargetResult t = r.Targets.Single();
            Assert.True(t.Outcome == TargetOutcome.Ok, "Lauf " + t.Outcome + ": " + t.Detail + " / " + r.Summary);
        }

        BackupJobDefinition Stored(BackupJobDefinition j) => store.All().OfType<BackupJobDefinition>().Single(x => x.Id == j.Id);

        static BackupTarget Bt(BackupJobDefinition j, int i) => TargetJobRunner.ToBackupJob(j).Targets[i];

        static string Opens(BackupTarget t, string password) => ResticRepo.Open(t, password, new Progress());

        static void AssertOpens(BackupTarget t, string password) => Assert.False(string.IsNullOrEmpty(Opens(t, password)));

        static void AssertRejects(BackupTarget t, string password)
        {
            var ex = Assert.Throws<ResticException>(() => Opens(t, password));
            Assert.Equal(ResticProblem.WrongPassword, ex.Problem);
        }

        static List<string> Keys(BackupTarget t, string password) => ResticRepo.KeyIds(t, password, new Progress()).OrderBy(k => k).ToList();

        string OldKeyFile(BackupJobDefinition j, int i) =>
            Path.Combine(BackupPaths.TargetStatePath(j.Id.ToString("N"), j.Targets[i].Id), ResticRunner.OldKeyFile);

        string Password(BackupJobDefinition j) => secrets.Read(j.Id).Value;

        void Change(BackupJobDefinition j, string pw = NewPw, Progress p = null) => PasswordChange.Run(store, secrets, j.Id, pw, p ?? new Progress());

        void LockFile(string path)
        {
            File.SetAttributes(path, FileAttributes.ReadOnly);
            readOnly.Add(path);
        }

        string JobFile(BackupJobDefinition j) => Path.Combine(settings, JobStore.FolderName, j.Name + ".json");

        /// <summary>Alles wie vorher: Kennwort, Kennwortstand, Bestätigung, Schlüssel beider Ziele, kein alter Schlüssel vermerkt.</summary>
        void AssertNothingChanged(BackupJobDefinition j, Dictionary<int, List<string>> keysBefore)
        {
            Assert.Equal(Pw, Password(j));
            BackupJobDefinition st = Stored(j);
            Assert.Equal(j.SecretStamp, st.SecretStamp);
            for (int i = 0; i < st.Targets.Count; i++)
            {
                Assert.True(st.IsConfirmed(st.Targets[i]));
                Assert.False(File.Exists(OldKeyFile(j, i)));
                if (!keysBefore.ContainsKey(i)) continue;
                AssertOpens(Bt(st, i), Pw);
                AssertRejects(Bt(st, i), NewPw);
                Assert.Equal(keysBefore[i], Keys(Bt(st, i), Pw));
            }
        }

        Dictionary<int, List<string>> KeysOf(BackupJobDefinition j, int count)
        {
            var d = new Dictionary<int, List<string>>();
            for (int i = 0; i < count; i++) d[i] = Keys(Bt(j, i), Pw);
            return d;
        }

        // ---------- Erfolg ----------

        /// <summary>Bestätigt die Notfallblätter aller Ziele zum jetzigen gespeicherten Stand und speichert den Job.</summary>
        BackupJobDefinition ConfirmAll(BackupJobDefinition j)
        {
            BackupJobDefinition st = Stored(j);
            foreach (JobTarget t in st.Targets) Assert.True(st.Confirm(t.Id, st.Fingerprint(t)));
            store.Save(st, st.Name);
            return st;
        }

        // Review I1 (Controller): der alte Schlüssel verschwindet nie, bevor das neue Notfallblatt bestätigt ist – nach Run öffnet das bisherige
        // Kennwort (das Papier des Benutzers) jedes Ziel weiter, sein Schlüssel ist vermerkt
        [Fact]
        public void PasswordChange_Success_NewStampAllUnconfirmed_OldKeyKeptAndRecorded()
        {
            BackupJobDefinition j = NewJob(2, ziel1, ziel2);
            var before = KeysOf(j, 2);
            Change(j);

            Assert.Equal(NewPw, Password(j));
            BackupJobDefinition st = Stored(j);
            Assert.NotEqual(j.SecretStamp, st.SecretStamp);
            Assert.Matches("^[0-9a-f]{16}$", st.SecretStamp);
            for (int i = 0; i < 2; i++)
            {
                Assert.False(st.IsConfirmed(st.Targets[i]));
                AssertOpens(Bt(st, i), NewPw);
                AssertOpens(Bt(st, i), Pw);
                Assert.Equal(before[i], ResticRunner.ReadOldKeys(OldKeyFile(j, i)));   // genau der bisherige Schlüssel
                Assert.Equal(2, Keys(Bt(st, i), NewPw).Count);
            }
            IReadOnlyList<string> pending = PasswordChange.PendingTargets(j.Id, st);
            Assert.Equal(new[] { "Tresor1", "Tresor2" }, pending.ToArray());
            string done = PasswordChange.DoneText(pending, null);
            Assert.Contains("öffnet auch das alte Kennwort", done);
            Assert.Contains("Notfallblatt speichern und bestätigen", done);
            Assert.DoesNotContain("gilt nicht mehr", done);
            // das Kennwort steht weder in der Job-Datei noch in einem Aufruf
            string json = File.ReadAllText(JobFile(j));
            Assert.DoesNotContain(NewPw, json);
            Assert.DoesNotContain(Pw, json);
            lock (calls) Assert.DoesNotContain(calls.SelectMany(c => c.CallLog), l => l.Contains(NewPw) || l.Contains(Pw));
            // ohne neues Notfallblatt läuft kein Ziel – und der alte Schlüssel bleibt
            RunResult r = RunJob(st);
            Assert.All(r.Targets, t => Assert.Equal(TargetOutcome.NotConfirmed, t.Outcome));
            for (int i = 0; i < 2; i++) { AssertOpens(Bt(st, i), Pw); Assert.True(File.Exists(OldKeyFile(j, i))); }
        }

        // erst nach Bestätigung des neuen Blatts und einem gelungenen Lauf ist der alte Schlüssel weg
        [Fact]
        public void PasswordChange_OldKeyRemoved_OnlyAfterConfirmAndSuccessfulRun()
        {
            BackupJobDefinition j = NewJob(2, ziel1, ziel2);
            Change(j);
            BackupJobDefinition st = ConfirmAll(j);
            // bestätigt, aber noch kein Lauf: alter Schlüssel noch da
            AssertOpens(Bt(st, 0), Pw);
            AssertRunOk(st, st.Targets[0].Id);
            // Ziel 1 gelaufen: dort entfernt, Ziel 2 noch nicht
            Assert.False(File.Exists(OldKeyFile(j, 0)));
            AssertRejects(Bt(st, 0), Pw);
            Assert.Single(Keys(Bt(st, 0), NewPw));
            AssertOpens(Bt(st, 1), Pw);
            Assert.Equal(new[] { "Tresor2" }, PasswordChange.PendingTargets(j.Id, Stored(j)).ToArray());
            AssertRunOk(st, st.Targets[1].Id);
            Assert.False(File.Exists(OldKeyFile(j, 1)));
            AssertRejects(Bt(st, 1), Pw);
            AssertOpens(Bt(st, 1), NewPw);
            Assert.Empty(PasswordChange.PendingTargets(j.Id, Stored(j)));
            Assert.Contains("gilt nicht mehr", PasswordChange.DoneText(PasswordChange.PendingTargets(j.Id, Stored(j)), null));
        }

        [Fact]
        public void Run_TargetNeverRun_Ignored()
        {
            BackupJobDefinition j = NewJob(1, ziel1, ziel2);
            Change(j);

            Assert.Empty(Directory.EnumerateFileSystemEntries(ziel2));   // nichts angelegt
            BackupJobDefinition st = Stored(j);
            Assert.All(st.Targets, t => Assert.False(st.IsConfirmed(t)));
            AssertOpens(Bt(st, 0), NewPw);
            AssertOpens(Bt(st, 0), Pw);   // bis das neue Blatt bestätigt ist
            Assert.False(File.Exists(OldKeyFile(j, 1)));
            Assert.Equal(NewPw, Password(j));
            // das ungebundene Ziel nimmt beim ersten Lauf (nach dem neuen Notfallblatt) das neue Kennwort
            Assert.True(st.Confirm(st.Targets[1].Id, st.Fingerprint(st.Targets[1])));
            store.Save(st, st.Name);
            AssertRunOk(st, st.Targets[1].Id);
            AssertOpens(Bt(st, 1), NewPw);
            AssertRejects(Bt(st, 1), Pw);
        }

        // ---------- Schritt 0/1: Prüfung, neue Schlüssel ----------

        [Fact]
        public void PasswordChange_TargetUnreachable_Refused_NamesTarget()
        {
            BackupJobDefinition j = NewJob(2, ziel1, ziel2);
            var before = KeysOf(j, 1);
            Directory.Move(ziel2, ziel2 + "-weg");

            var ex = Assert.Throws<InvalidOperationException>(() => Change(j));
            Assert.Contains("„Tresor2“", ex.Message);
            Assert.DoesNotContain(NewPw, ex.ToString());
            AssertNothingChanged(j, before);
        }

        [Fact]
        public void PasswordChange_Step1FailsOnSecondTarget_RollbackNothingChanged()
        {
            BackupJobDefinition j = NewJob(2, ziel1, ziel2);
            var before = KeysOf(j, 2);
            string second = j.Targets[1].Id;
            PasswordChange.TestHook = (step, t) => { if (step == 1 && t?.Id == second) throw new InvalidOperationException("Testfehler"); };

            Assert.Throws<InvalidOperationException>(() => Change(j));
            AssertNothingChanged(j, before);

            // Review M6: am zweiten Ziel ist der neue Schlüssel schon angelegt, dann der Fehler – auch dort zurückgenommen
            PasswordChange.TestHook = (step, t) => { if (step == 11 && t?.Id == second) throw new InvalidOperationException("Testfehler"); };
            Assert.Throws<InvalidOperationException>(() => Change(j));
            AssertNothingChanged(j, before);
        }

        [Fact]
        public void Run_CancelBeforeStoring_RolledBack_OperationCanceled()
        {
            BackupJobDefinition j = NewJob(2, ziel1, ziel2);
            var before = KeysOf(j, 2);
            var p = new Progress();
            string second = j.Targets[1].Id;
            PasswordChange.TestHook = (step, t) => { if (step == 1 && t?.Id == second) p.Cancel = true; };

            Assert.Throws<OperationCanceledException>(() => Change(j, p: p));
            AssertNothingChanged(j, before);
        }

        [Fact]
        public void Run_RepoIdMismatch_NothingChanged()
        {
            BackupJobDefinition j = NewJob(2, ziel1, ziel2);
            var before = KeysOf(j, 2);
            ResticRepo.WriteBinding(j.Id.ToString("N"), j.Targets[1].Id,
                new RepoBinding { RepoId = new string('a', 64), Tag = ResticRepo.DefaultTag(TargetJobRunner.ToBackupJob(j)) });

            var ex = Assert.Throws<InvalidOperationException>(() => Change(j));
            Assert.Contains("Tresor2", ex.Message);
            Assert.Equal(Pw, Password(j));
            Assert.Equal(j.SecretStamp, Stored(j).SecretStamp);
            Assert.Equal(before[1], Keys(Bt(j, 1), Pw));
            Assert.Equal(before[0], Keys(Bt(j, 0), Pw));
        }

        [Fact]
        public void Run_DamagedBinding_NothingChanged()
        {
            BackupJobDefinition j = NewJob(2, ziel1, ziel2);
            var before = KeysOf(j, 2);
            File.WriteAllText(Path.Combine(BackupPaths.TargetStatePath(j.Id.ToString("N"), j.Targets[1].Id), "repo.txt"), "kaputt");

            var ex = Assert.Throws<InvalidOperationException>(() => Change(j));
            Assert.Contains("Tresor2", ex.Message);
            Assert.Equal(Pw, Password(j));
            Assert.Equal(j.SecretStamp, Stored(j).SecretStamp);
            Assert.Equal(before[0], Keys(Bt(j, 0), Pw));
        }

        [Fact]
        public void Run_InvalidOrSameOrMissingPassword_Refused()
        {
            BackupJobDefinition j = NewJob(0, ziel1);
            Assert.Throws<ArgumentException>(() => Change(j, " zu kurz "));
            Assert.Throws<ArgumentException>(() => Change(j, Pw));
            Assert.Equal(Pw, Password(j));
            Assert.Equal(j.SecretStamp, Stored(j).SecretStamp);

            // bisheriges Kennwort nicht lesbar (anderer Benutzer): nichts geändert, nie überschrieben
            secrets.Set(j.Id, new JobSecret(SecretState.Unreadable, null));
            var ex = Assert.Throws<InvalidOperationException>(() => Change(j));
            Assert.Contains("Kennwort eingeben", ex.Message);
            Assert.Equal(SecretState.Unreadable, secrets.Read(j.Id).State);
            Assert.Equal(j.SecretStamp, Stored(j).SecretStamp);
        }

        // ---------- Schritt 2: Kennwortstand und Kennwort (Ruling F2) ----------

        [Fact]
        public void PasswordChange_Step2Fails_StampSave_RollbackNothingChanged()
        {
            BackupJobDefinition j = NewJob(2, ziel1, ziel2);
            var before = KeysOf(j, 2);
            PasswordChange.TestHook = (step, t) => { if (step == 2) LockFile(JobFile(j)); };

            var ex = Assert.Throws<InvalidOperationException>(() => Change(j));
            Assert.Contains("nichts wurde geändert", ex.Message);
            AssertNothingChanged(j, before);
        }

        [Fact]
        public void PasswordChange_Step2Fails_SecretWrite_StampRestored_OldKeysKept()
        {
            BackupJobDefinition j = NewJob(2, ziel1, ziel2);
            var before = KeysOf(j, 2);
            secrets.FailWrite = true;

            var ex = Assert.Throws<InvalidOperationException>(() => Change(j));
            Assert.Contains("nichts wurde geändert", ex.Message);
            secrets.FailWrite = false;
            AssertNothingChanged(j, before);
        }

        // Kennwort lässt sich nicht ablegen, und der alte Kennwortstand lässt sich nicht zurückschreiben: das alte Kennwort gilt weiter an allen
        // Zielen, die Notfallblätter sind aber unbestätigt (der sichere Fehlerzustand) – nie ein bestätigtes Blatt zu einem anderen Kennwort
        [Fact]
        public void PasswordChange_Step2Fails_SecretWriteAndStampRestore_OldSheetNotConfirmed_OldKeysKept()
        {
            BackupJobDefinition j = NewJob(2, ziel1, ziel2);
            var before = KeysOf(j, 2);
            secrets.FailWrite = true;
            PasswordChange.TestHook = (step, t) => { if (step == 21) LockFile(JobFile(j)); };

            var ex = Assert.Throws<InvalidOperationException>(() => Change(j));
            Assert.Contains("neu bestätigt", ex.Message);
            secrets.FailWrite = false;

            Assert.Equal(Pw, Password(j));
            BackupJobDefinition st = Stored(j);
            Assert.NotEqual(j.SecretStamp, st.SecretStamp);
            for (int i = 0; i < 2; i++)
            {
                Assert.False(st.IsConfirmed(st.Targets[i]));
                AssertOpens(Bt(st, i), Pw);
                AssertRejects(Bt(st, i), NewPw);
                Assert.Equal(before[i], Keys(Bt(st, i), Pw));
                Assert.False(File.Exists(OldKeyFile(j, i)));
            }
        }

        // 0.8.1 (Review T8 M2): das Ablegen scheitert, das Nachlesen auch, und das bisherige lässt sich nicht zurückschreiben – welches Kennwort
        // abgelegt ist, ist unbekannt. Dann nichts zurücknehmen: beide Kennwörter öffnen jedes Ziel, der neue Kennwortstand bleibt (Blätter
        // unbestätigt), die Meldung sagt es
        [Fact]
        public void PasswordChange_SecretStateUnknown_NewKeysAndStampKept()
        {
            BackupJobDefinition j = NewJob(2, ziel1, ziel2);
            PasswordChange.TestHook = (step, t) =>
            {
                if (step != 21) return;
                secrets.FailWrite = true;
                secrets.FailRead = true;
            };

            var ex = Assert.Throws<InvalidOperationException>(() => Change(j));
            secrets.FailWrite = secrets.FailRead = false;
            Assert.Contains("ließ sich nicht feststellen", ex.Message);
            Assert.DoesNotContain(NewPw, ex.ToString());

            BackupJobDefinition st = Stored(j);
            Assert.NotEqual(j.SecretStamp, st.SecretStamp);
            for (int i = 0; i < 2; i++)
            {
                Assert.False(st.IsConfirmed(st.Targets[i]));
                Assert.Single(ResticRunner.ReadOldKeys(OldKeyFile(j, i)));   // Review 0.8.1 M4: der alte Schlüssel ist trotzdem vermerkt
                AssertOpens(Bt(st, i), Pw);
                AssertOpens(Bt(st, i), NewPw);
            }
        }

        // 0.8.1 (Schlussprüfung A-M3): ein Ziel ohne gemerkte Verbindung, an dem schon eine Sicherung liegt (repo.txt verloren) – der Wechsel
        // lehnt ab, statt danach „das alte gilt nicht mehr“ zu melden; nichts geändert
        [Fact]
        public void PasswordChange_UnboundTargetWithRepository_Refused_NothingChanged()
        {
            BackupJobDefinition j = NewJob(2, ziel1, ziel2);
            var before = KeysOf(j, 2);
            File.Delete(Path.Combine(BackupPaths.TargetStatePath(j.Id.ToString("N"), j.Targets[1].Id), "repo.txt"));

            var ex = Assert.Throws<InvalidOperationException>(() => Change(j));
            Assert.Contains("„Tresor2“", ex.Message);
            Assert.Contains("noch nicht wiedererkannt", ex.Message);
            AssertNothingChanged(j, before);
        }

        // 0.8.1 (Review T8 M3): Schritt 0 entfernt Schlüssel früherer Kennwörter erst, wenn alle Ziele offen sind; scheitert danach ein Schritt,
        // sagt die Meldung, dass solche Schlüssel entfernt wurden (nicht bloß „nichts wurde geändert“)
        [Fact]
        public void SecondChange_FailsAfterEarlierKeysDropped_MessageSaysSo()
        {
            const string NewPw2 = "zwei \"$&^%PATH%\" anders 8";
            BackupJobDefinition j = NewJob(2, ziel1, ziel2);
            Change(j);
            ConfirmAll(j);
            string second = j.Targets[1].Id;
            PasswordChange.TestHook = (step, t) => { if (step == 1 && t?.Id == second) throw new InvalidOperationException("Testfehler"); };

            var ex = Assert.Throws<InvalidOperationException>(() => Change(j, NewPw2));
            Assert.Contains("nur Schlüssel früherer Kennwörter", ex.Message);
            Assert.Equal(NewPw, Password(j));
            BackupJobDefinition st = Stored(j);
            for (int i = 0; i < 2; i++)
            {
                AssertRejects(Bt(st, i), Pw);   // der Schlüssel des ersten Kennworts ist entfernt (sein Blatt galt nicht mehr)
                AssertOpens(Bt(st, i), NewPw);
                AssertRejects(Bt(st, i), NewPw2);
            }

            // scheitert schon das Öffnen eines Ziels, ist wirklich nichts geändert: kein Schlüssel entfernt
            PasswordChange.TestHook = null;
            Change(j, NewPw2);
            ConfirmAll(j);
            Directory.Move(ziel2, ziel2 + "-weg");
            const string NewPw3 = "drei \"$&^%PATH%\" anders 9";
            var ex2 = Assert.Throws<InvalidOperationException>(() => Change(j, NewPw3));
            Assert.DoesNotContain("nur Schlüssel früherer Kennwörter", ex2.Message);
            Assert.Single(ResticRunner.ReadOldKeys(OldKeyFile(j, 0)));
            AssertOpens(Bt(Stored(j), 0), NewPw);
        }

        // ---------- Schritt 3: alte Schlüssel nur vermerken ----------

        // Am zweiten Ziel scheitert das Vermerken: das neue Kennwort gilt (PasswordStoredException), der alte Schlüssel bleibt gültig (das Papier
        // öffnet weiter); die Meldung nennt das Ziel und den Befehl – kein Versprechen, dass ein Lauf ihn entfernt
        [Fact]
        public void Record_Fails_NewValid_OldKeyKept_MessageNamesTargetAndCommand()
        {
            BackupJobDefinition j = NewJob(2, ziel1, ziel2);
            string file2 = OldKeyFile(j, 1);
            PasswordChange.TestHook = (step, t) =>
            {
                if (step == 22) Directory.CreateDirectory(file2);   // an der Stelle der Datei liegt ein Ordner: Vermerken scheitert
            };

            var ex = Assert.Throws<PasswordStoredException>(() => Change(j));
            Assert.Contains("„Tresor2“", ex.Message);
            Assert.DoesNotContain("„Tresor1“", ex.Message);
            Assert.Contains("restic key remove", ex.Message);
            Assert.DoesNotContain(NewPw, ex.Message);
            string done = PasswordChange.DoneText(PasswordChange.PendingTargets(j.Id, Stored(j)), ex);
            Assert.Contains(ex.Message, done);
            Assert.DoesNotContain("gilt nicht mehr", done);

            Assert.Equal(NewPw, Password(j));
            BackupJobDefinition st = Stored(j);
            Assert.NotEqual(j.SecretStamp, st.SecretStamp);
            Assert.Single(ResticRunner.ReadOldKeys(OldKeyFile(j, 0)));
            for (int i = 0; i < 2; i++) { AssertOpens(Bt(st, i), Pw); AssertOpens(Bt(st, i), NewPw); }
            Directory.Delete(file2);
        }

        // Zweiter Wechsel, während das Blatt des ersten noch unbestätigt ist: das Papier des Benutzers kann noch das erste Kennwort sein – beide
        // früheren Schlüssel bleiben gültig und vermerkt, bis das neueste Blatt bestätigt ist und ein Lauf gelang
        [Fact]
        public void SecondChange_FirstSheetUnconfirmed_BothOldKeysKeptUntilConfirmed()
        {
            const string NewPw2 = "zwei \"$&^%PATH%\" anders 8";
            BackupJobDefinition j = NewJob(2, ziel1, ziel2);
            Change(j);
            Change(j, NewPw2);

            Assert.Equal(NewPw2, Password(j));
            BackupJobDefinition st = Stored(j);
            for (int i = 0; i < 2; i++)
            {
                AssertOpens(Bt(st, i), Pw);
                AssertOpens(Bt(st, i), NewPw);
                AssertOpens(Bt(st, i), NewPw2);
                List<string> noted = ResticRunner.ReadOldKeys(OldKeyFile(j, i));
                Assert.Equal(2, noted.Count);
                Assert.Equal(noted.Distinct().Count(), noted.Count);
                Assert.Equal(3, Keys(Bt(st, i), NewPw2).Count);
            }

            st = ConfirmAll(j);
            for (int i = 0; i < 2; i++)
            {
                AssertRunOk(st, st.Targets[i].Id);
                Assert.False(File.Exists(OldKeyFile(j, i)));
                AssertOpens(Bt(st, i), NewPw2);
                AssertRejects(Bt(st, i), NewPw);
                AssertRejects(Bt(st, i), Pw);
                Assert.Single(Keys(Bt(st, i), NewPw2));
            }
        }

        // Zweiter Wechsel, nachdem das Blatt des ersten bestätigt ist (aber noch kein Lauf): Schritt 0 entfernt den vermerkten Schlüssel des
        // ersten Kennworts (das bestätigte Papier gehört zum zweiten); der Schlüssel des zweiten bleibt bis zur nächsten Bestätigung
        [Fact]
        public void SecondChange_FirstSheetConfirmed_EarlierKeyDropped_PreviousKept()
        {
            const string NewPw2 = "zwei \"$&^%PATH%\" anders 8";
            BackupJobDefinition j = NewJob(2, ziel1, ziel2);
            Change(j);
            ConfirmAll(j);
            Change(j, NewPw2);

            BackupJobDefinition st = Stored(j);
            Assert.All(st.Targets, t => Assert.False(st.IsConfirmed(t)));
            for (int i = 0; i < 2; i++)
            {
                AssertRejects(Bt(st, i), Pw);
                AssertOpens(Bt(st, i), NewPw);
                AssertOpens(Bt(st, i), NewPw2);
                List<string> noted = ResticRunner.ReadOldKeys(OldKeyFile(j, i));
                Assert.Single(noted);
                Assert.Equal(2, Keys(Bt(st, i), NewPw2).Count);
                Assert.True(ResticRepo.HasKey(Bt(st, i), NewPw2, noted[0], new Progress()));
            }
        }

        // Eine liegengebliebene Sperre (Sicherung hart beendet) blockiert "key add"/"key remove" (Rückgabewert 11). Schritt 0 räumt sie ab: Der
        // Wechsel gelingt, und nach Bestätigung entfernt der Lauf den alten Schlüssel.
        [Fact]
        public void Run_StaleLockAtTarget_ChangeWorks_OldKeyRemovedAfterConfirm()
        {
            BackupJobDefinition j = NewJob(2, ziel1, ziel2);
            LeaveStaleLock(Bt(j, 1), Pw);

            Change(j);

            for (int i = 0; i < 2; i++) { AssertOpens(Bt(j, i), NewPw); AssertOpens(Bt(j, i), Pw); }
            BackupJobDefinition st = ConfirmAll(j);
            AssertRunOk(st, st.Targets[1].Id);
            AssertRejects(Bt(st, 1), Pw);
            Assert.Equal(new[] { "Tresor1" }, PasswordChange.PendingTargets(j.Id, Stored(j)).ToArray());
        }


        /// <summary>Hinterlässt am Ziel die Sperre einer hart beendeten Sicherung: restic sichert gebremst, Abbruch (Kill) sobald die Sperre
        /// liegt.</summary>
        void LeaveStaleLock(BackupTarget t, string password)
        {
            string big = Path.Combine(dir.Path, "gross-" + Guid.NewGuid().ToString("N") + ".bin");
            var buf = new byte[2 * 1024 * 1024];
            new Random(9).NextBytes(buf);
            File.WriteAllBytes(big, buf);
            string locks = Path.Combine(t.Path, "locks");
            var p = new Progress();
            var run = Task.Run(() => Restic.For(t, password).Run(new[] { "backup", Path.GetFullPath(big), "--limit-upload", "50" }, p));
            Assert.True(ResticProbeTests.Wait(() => Directory.Exists(locks) && Directory.GetFiles(locks).Length > 0, 30000), "Sperre wurde nicht angelegt");
            p.Cancel = true;
            Assert.True(run.Wait(30000), "Sicherung endete nicht");
            Assert.Equal(-1, run.Result.ExitCode);
            Assert.NotEmpty(Directory.GetFiles(locks));
        }

        // ---------- Review 4: während eines Laufs ----------

        [Fact]
        public void PasswordChange_WhileRunning_Refused()
        {
            BackupJobDefinition j = NewJob(1, ziel1);
            var before = KeysOf(j, 1);

            // ein Lauf dieses Jobs läuft oder wartet
            string busy = PasswordChange.Blocker(jobBusy: true, BackupRunLock.TryAcquire);
            Assert.False(string.IsNullOrWhiteSpace(busy));
            // ein anderer Lauf hält die Sperre je Benutzer
            string locked;
            using (IDisposable held = BackupRunLock.TryAcquire())
            {
                Assert.NotNull(held);
                locked = PasswordChange.Blocker(jobBusy: false, BackupRunLock.TryAcquire);
                Assert.False(string.IsNullOrWhiteSpace(locked));
                var ex = Assert.Throws<InvalidOperationException>(() => Change(j));
                Assert.Equal(locked, ex.Message);
            }
            Assert.NotEqual(busy, locked);
            // nichts läuft: kein Hindernis, und Blocker gibt die Sperre wieder frei
            Assert.Null(PasswordChange.Blocker(jobBusy: false, BackupRunLock.TryAcquire));
            using (IDisposable again = BackupRunLock.TryAcquire()) Assert.NotNull(again);

            // die Laufsperre des Jobs ist belegt (ein Lauf dieses Jobs in einem anderen Prozess)
            using (IDisposable run = RunLock.TryAcquire(store.DirOf(j.Name)))
            {
                Assert.NotNull(run);
                var ex = Assert.Throws<InvalidOperationException>(() => Change(j));
                Assert.Equal(busy, ex.Message);
            }
            AssertNothingChanged(j, before);

            // während der Arbeit hält Run die Sperre je Benutzer und die Laufsperre des Jobs: ein Lauf dieses Jobs beginnt nicht
            bool userLockFree = true, jobLockFree = true;
            RunResult during = null;
            PasswordChange.TestHook = (step, t) =>
            {
                if (step != 1) return;
                using (IDisposable u = BackupRunLock.TryAcquire()) userLockFree = u != null;
                using (IDisposable r = RunLock.TryAcquire(store.DirOf(j.Name))) jobLockFree = r != null;
                during = RunJob(j, reason: RunReason.Schedule);
            };
            Change(j);
            Assert.False(userLockFree);
            Assert.False(jobLockFree);
            Assert.Equal(RunOutcome.Busy, during.Outcome);
            Assert.Equal(NewPw, Password(j));
            using (IDisposable after = BackupRunLock.TryAcquire()) Assert.NotNull(after);
        }
    }
}
