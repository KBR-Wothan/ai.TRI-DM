using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace ToxArchiv.Tests
{
    /// <summary>
    /// Kennwort eines Auftrags ändern (PasswordChange) gegen das echte tools\restic.exe: an allen verschlüsselten Zielen, die
    /// schon gelaufen sind; nie ein Ziel mit unbekanntem Kennwort. Die Daten sind absichtlich klein.
    /// </summary>
    [Collection("BackupPaths")]
    public class PasswordChangeTests : IDisposable
    {
        const string Pw = "geüheim \"$x\" %PATH% 99";
        const string NewPw = "neu \"$&^%PATH%\" anders 7";   // ein neues Kennwort ist druckbares ASCII (JobSecret.EntryError)

        readonly TestDir dir = new TestDir();
        readonly string src, ziel1, ziel2, data;
        readonly List<Restic> calls = new List<Restic>();

        public PasswordChangeTests()
        {
            src = Path.Combine(dir.Path, "quelle", "Docs");
            ziel1 = Path.Combine(dir.Path, "ziel1");
            ziel2 = Path.Combine(dir.Path, "ziel2");
            data = Path.Combine(dir.Path, "daten");
            Directory.CreateDirectory(src);
            Directory.CreateDirectory(ziel1);
            Directory.CreateDirectory(ziel2);
            File.WriteAllText(Path.Combine(src, "a.txt"), "a");
            BackupPaths.DataDirOverride = data;
            BackupPaths.RcloneOverride = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
            BackupPaths.ResticOverride = Path.Combine(TestEnv.RepoRoot, "tools", "restic.exe");
            BackupPaths.ResticCacheOverride = Path.Combine(dir.Path, "cache");
            ResticRepo.Created = r => { lock (calls) calls.Add(r); };
        }

        public void Dispose()
        {
            PasswordChange.TestHook = null;
            ResticRepo.Created = null;
            BackupPaths.DataDirOverride = TestData.Default;
            BackupPaths.RcloneOverride = null;
            BackupPaths.ResticOverride = null;
            BackupPaths.ResticCacheOverride = null;
            dir.Dispose();
        }

        // ---------- Helfer ----------

        static BackupTarget Target(string name, string path)
        {
            return new BackupTarget { Name = name, Kind = TargetKind.Local, Path = path, Mode = StoreMode.Encrypted, SheetConfirmed = true };
        }

        /// <summary>Auftrag mit verschlüsselten lokalen Zielen und gespeichertem Kennwort in jobs.json; die ersten
        /// <paramref name="ran"/> Ziele sind einmal gelaufen (Repository und Bindung vorhanden).</summary>
        BackupJob NewJob(int ran, params string[] zielPfade)
        {
            var j = new BackupJob { Name = "Geheimauftrag", Hash = true };
            j.AddSource(src);
            for (int i = 0; i < zielPfade.Length; i++) j.Targets.Add(Target("Tresor" + (i + 1), zielPfade[i]));
            JobSecret.Write(j.Id, Pw);
            JobStore.Save(new List<BackupJob> { j });
            for (int i = 0; i < ran; i++)
            {
                var r = BackupRunner.Run(j, j.Targets[i], new RunOptions(), new Progress());
                Assert.True(r.Result == RunResult.Ok, "Lauf " + r.Result + ": " + string.Join(" | ", r.Errors));
            }
            return j;
        }

        static BackupJob Stored(BackupJob j)
        {
            return JobStore.Load().Single(x => x.Id == j.Id);
        }

        static string Opens(BackupTarget t, string password)
        {
            return ResticRepo.Open(t, password, new Progress());
        }

        static void AssertOpens(BackupTarget t, string password) { Assert.False(string.IsNullOrEmpty(Opens(t, password))); }

        static void AssertRejects(BackupTarget t, string password)
        {
            var ex = Assert.Throws<ResticException>(() => Opens(t, password));
            Assert.Equal(ResticProblem.WrongPassword, ex.Problem);
        }

        // ---------- Run ----------

        [Fact]
        public void Run_AllGood_NewOpensBoth_OldOpensNone_UnconfirmedBoth_OldKeyIdEmpty()
        {
            var j = NewJob(2, ziel1, ziel2);
            PasswordChange.Run(j.Id, NewPw, new Progress());

            Assert.Equal(NewPw, JobSecret.Read(j.Id));
            foreach (var t in Stored(j).Targets)
            {
                Assert.False(t.SheetConfirmed);
                Assert.Equal("", t.OldKeyId);
                AssertOpens(t, NewPw);
                AssertRejects(t, Pw);
            }
        }

        [Fact]
        public void Run_TargetUnreachable_NothingChanged_MessageNamesTarget()
        {
            var j = NewJob(2, ziel1, ziel2);
            string weg = ziel2 + "-weg";
            Directory.Move(ziel2, weg);

            var ex = Assert.Throws<InvalidOperationException>(() => PasswordChange.Run(j.Id, NewPw, new Progress()));
            Assert.Contains("Tresor2", ex.Message);

            Assert.Equal(Pw, JobSecret.Read(j.Id));
            foreach (var t in Stored(j).Targets) { Assert.True(t.SheetConfirmed); Assert.Equal("", t.OldKeyId); }
            var first = Stored(j).Targets[0];
            AssertOpens(first, Pw);
            AssertRejects(first, NewPw);
        }

        [Fact]
        public void Run_AddKeyFailsOnSecond_FirstRolledBack_OldPasswordStillStored()
        {
            var j = NewJob(2, ziel1, ziel2);
            string second = j.Targets[1].Id;
            PasswordChange.TestHook = (step, t) => { if (step == 2 && t.Id == second) throw new InvalidOperationException("Testfehler"); };

            Assert.Throws<InvalidOperationException>(() => PasswordChange.Run(j.Id, NewPw, new Progress()));

            Assert.Equal(Pw, JobSecret.Read(j.Id));
            foreach (var t in Stored(j).Targets)
            {
                Assert.True(t.SheetConfirmed);
                Assert.Equal("", t.OldKeyId);
                AssertOpens(t, Pw);
                AssertRejects(t, NewPw);
            }
        }

        [Fact]
        public void Run_RemoveFailsOnSecond_NewPasswordStored_OldKeyIdKeptOnSecond()
        {
            var j = NewJob(2, ziel1, ziel2);
            string second = j.Targets[1].Id;
            PasswordChange.TestHook = (step, t) => { if (step == 4 && t.Id == second) throw new InvalidOperationException("Testfehler"); };

            PasswordChange.Run(j.Id, NewPw, new Progress());

            Assert.Equal(NewPw, JobSecret.Read(j.Id));
            var st = Stored(j);
            Assert.Equal("", st.Targets[0].OldKeyId);
            Assert.False(string.IsNullOrEmpty(st.Targets[1].OldKeyId));
            Assert.All(st.Targets, t => Assert.False(t.SheetConfirmed));
            AssertRejects(st.Targets[0], Pw);
            AssertOpens(st.Targets[1], NewPw);
            // der alte Schlüssel steht noch am zweiten Ziel: dort gilt das alte Kennwort noch, und der gemerkte Schlüssel ist der alte
            AssertOpens(st.Targets[1], Pw);
            Assert.True(ResticRepo.HasKey(st.Targets[1], NewPw, st.Targets[1].OldKeyId, new Progress()));
        }

        [Fact]
        public void Run_TargetNeverRun_Ignored()
        {
            var j = NewJob(1, ziel1, ziel2);
            PasswordChange.Run(j.Id, NewPw, new Progress());

            Assert.Empty(Directory.EnumerateFileSystemEntries(ziel2));   // nichts angelegt
            var st = Stored(j);
            Assert.All(st.Targets, t => Assert.False(t.SheetConfirmed));
            Assert.All(st.Targets, t => Assert.Equal("", t.OldKeyId));
            AssertOpens(st.Targets[0], NewPw);
            AssertRejects(st.Targets[0], Pw);
            Assert.Equal(NewPw, JobSecret.Read(j.Id));
        }

        [Fact]
        public void Run_CancelBeforeStoring_RolledBack_OperationCanceled()
        {
            var j = NewJob(2, ziel1, ziel2);
            var p = new Progress();
            string second = j.Targets[1].Id;
            PasswordChange.TestHook = (step, t) => { if (step == 2 && t.Id == second) p.Cancel = true; };

            Assert.Throws<OperationCanceledException>(() => PasswordChange.Run(j.Id, NewPw, p));

            Assert.Equal(Pw, JobSecret.Read(j.Id));
            foreach (var t in Stored(j).Targets) { Assert.True(t.SheetConfirmed); AssertOpens(t, Pw); AssertRejects(t, NewPw); }
        }

        [Fact]
        public void Run_InvalidNewPassword_ArgumentException()
        {
            var j = NewJob(0, ziel1);
            Assert.Throws<ArgumentException>(() => PasswordChange.Run(j.Id, " zu kurz ", new Progress()));
            Assert.Equal(Pw, JobSecret.Read(j.Id));
        }

        [Fact]
        public void Run_RunLockHeld_InvalidOperation_SameTextAsBlocker()
        {
            var j = NewJob(1, ziel1);
            using (RunLock.TryAcquire())
            {
                var ex = Assert.Throws<InvalidOperationException>(() => PasswordChange.Run(j.Id, NewPw, new Progress()));
                Assert.Equal(PasswordChange.Blocker(j, null), ex.Message);
            }
            Assert.Equal(Pw, JobSecret.Read(j.Id));
        }

        [Fact]
        public void Run_NewPasswordNotInJobsJson()
        {
            var j = NewJob(1, ziel1);
            PasswordChange.Run(j.Id, NewPw, new Progress());

            string json = File.ReadAllText(Path.Combine(data, "jobs.json"));
            Assert.DoesNotContain(NewPw, json);
            Assert.DoesNotContain(Pw, json);
            lock (calls) Assert.DoesNotContain(calls.SelectMany(c => c.CallLog), l => l.Contains(NewPw) || l.Contains(Pw));
        }

        // ---------- Blocker ----------

        [Fact]
        public void Blocker_QueuedRun_Text()
        {
            var job = new BackupJob { Id = "ja", Name = "Auftrag A" };
            var items = new[]
            {
                new QueueItem { JobId = "jb", TargetId = "t1", State = QueueState.Running },
                new QueueItem { JobId = "JA", TargetId = "t1", State = QueueState.Waiting }
            };
            string text = PasswordChange.Blocker(job, items);
            Assert.NotNull(text);
            Assert.Contains("Auftrag A", text);
        }

        [Fact]
        public void Blocker_Idle_Null()
        {
            var job = new BackupJob { Id = "ja", Name = "Auftrag A" };
            Assert.Null(PasswordChange.Blocker(job, new[] { new QueueItem { JobId = "jb", TargetId = "t1", State = QueueState.Waiting } }));
            Assert.Null(PasswordChange.Blocker(job, null));
        }

        [Fact]
        public void Blocker_RunLockHeld_Text()
        {
            var job = new BackupJob { Id = "ja", Name = "Auftrag A" };
            using (RunLock.TryAcquire()) Assert.NotNull(PasswordChange.Blocker(job, null));
        }
    }
}
