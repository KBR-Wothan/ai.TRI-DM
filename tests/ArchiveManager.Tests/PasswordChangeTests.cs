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
        readonly List<string> readOnly = new List<string>();   // Dateien, die ein Test schreibgeschützt hat (Dispose hebt es auf)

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
            foreach (string f in readOnly) { try { File.SetAttributes(f, FileAttributes.Normal); } catch (Exception) { } }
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

        // ---------- Schritt 1: Prüfung der Ziele ----------

        [Fact]
        public void Run_RepoIdMismatch_NothingChanged()
        {
            var j = NewJob(2, ziel1, ziel2);
            var t2 = j.Targets[1];
            ResticRepo.WriteBinding(j.Id, t2.Id, new RepoBinding { RepoId = new string('a', 64), Tag = ResticRepo.DefaultTag(j) });

            var ex = Assert.Throws<InvalidOperationException>(() => PasswordChange.Run(j.Id, NewPw, new Progress()));
            Assert.Contains("Tresor2", ex.Message);
            AssertNothingChanged(j);
        }

        [Fact]
        public void Run_DamagedBinding_NothingChanged()
        {
            var j = NewJob(2, ziel1, ziel2);
            File.WriteAllText(Path.Combine(BackupPaths.TargetState(j.Id, j.Targets[1].Id), "repo.txt"), "kaputt");

            var ex = Assert.Throws<InvalidOperationException>(() => PasswordChange.Run(j.Id, NewPw, new Progress()));
            Assert.Contains("Tresor2", ex.Message);
            AssertNothingChanged(j);
        }

        void AssertNothingChanged(BackupJob j)
        {
            Assert.Equal(Pw, JobSecret.Read(j.Id));
            foreach (var t in Stored(j).Targets)
            {
                Assert.True(t.SheetConfirmed);
                Assert.Equal("", t.OldKeyId);
                AssertOpens(t, Pw);
                AssertRejects(t, NewPw);
            }
        }

        // ---------- Schritt 3: Ablegen und Speichern scheitern ----------

        void LockFile(string path)
        {
            File.SetAttributes(path, FileAttributes.ReadOnly);
            readOnly.Add(path);
        }

        string PassFile(BackupJob j) { return Path.Combine(data, "kennwort", j.Id + ".pass"); }
        string JobsFile() { return Path.Combine(data, "jobs.json"); }

        [Fact]
        public void Step3_WriteFails_OldPasswordStillStoredAndOpensAll()
        {
            var j = NewJob(2, ziel1, ziel2);
            PasswordChange.TestHook = (step, t) => { if (step == 3) LockFile(PassFile(j)); };

            var ex = Assert.Throws<InvalidOperationException>(() => PasswordChange.Run(j.Id, NewPw, new Progress()));
            Assert.Contains("nichts wurde geändert", ex.Message);
            AssertNothingChanged(j);
        }

        [Fact]
        public void Step3_SaveFails_OldPasswordRestored_NewKeysRolledBack()
        {
            var j = NewJob(2, ziel1, ziel2);
            PasswordChange.TestHook = (step, t) => { if (step == 3) LockFile(JobsFile()); };

            var ex = Assert.Throws<InvalidOperationException>(() => PasswordChange.Run(j.Id, NewPw, new Progress()));
            Assert.Contains("nichts wurde geändert", ex.Message);
            AssertNothingChanged(j);
        }

        [Fact]
        public void Step3_SaveAndRestoreFail_NewPasswordStored_BothOpenAll()
        {
            var j = NewJob(2, ziel1, ziel2);
            // nach dem Ablegen des neuen Kennworts: weder die Aufträge noch das Kennwort lassen sich noch schreiben
            PasswordChange.TestHook = (step, t) => { if (step == 33) { LockFile(JobsFile()); LockFile(PassFile(j)); } };

            var ex = Assert.ThrowsAny<InvalidOperationException>(() => PasswordChange.Run(j.Id, NewPw, new Progress()));
            // Schritt 4 läuft trotzdem: Das neue Kennwort gilt, die alten Schlüssel sind entfernt
            Assert.Contains("das alte an allen Zielen entfernt", ex.Message);
            Assert.DoesNotContain("gilt nicht mehr", PasswordChange.DoneText(new List<string>(), ex));
            Assert.Contains(ex.Message, PasswordChange.DoneText(new List<string>(), ex));

            Assert.Equal(NewPw, JobSecret.Read(j.Id));
            foreach (var t in Stored(j).Targets)
            {
                AssertOpens(t, NewPw);   // das abgelegte Kennwort öffnet jedes Ziel
                AssertRejects(t, Pw);
            }
        }

        // Wie oben, aber am zweiten Ziel scheitert auch das Entfernen: Nichts ist vermerkt, die Meldung sagt, wo das alte Kennwort
        // weiter öffnet und wie es sich entfernen lässt – kein Versprechen, dass ein Lauf es entfernt
        [Fact]
        public void Step3_SaveAndRestoreFail_RemoveFailsOnSecond_MessageNamesTargetAndCommand()
        {
            var j = NewJob(2, ziel1, ziel2);
            string second = j.Targets[1].Id;
            PasswordChange.TestHook = (step, t) =>
            {
                if (step == 33) { LockFile(JobsFile()); LockFile(PassFile(j)); }
                if (step == 4 && t.Id == second) throw new InvalidOperationException("Testfehler");
            };

            var ex = Assert.ThrowsAny<InvalidOperationException>(() => PasswordChange.Run(j.Id, NewPw, new Progress()));
            Assert.Contains("„Tresor2“", ex.Message);
            Assert.DoesNotContain("„Tresor1“", ex.Message);
            Assert.Contains("restic key remove", ex.Message);
            Assert.DoesNotContain("wird der alte Schlüssel entfernt", ex.Message);

            Assert.Equal(NewPw, JobSecret.Read(j.Id));
            var st = Stored(j);
            Assert.All(st.Targets, t => Assert.Equal("", t.OldKeyId));   // nicht speicherbar: nichts vermerkt
            AssertRejects(st.Targets[0], Pw);
            AssertOpens(st.Targets[1], Pw);
            AssertOpens(st.Targets[1], NewPw);
        }

        // ---------- Meldung nach dem Wechsel ----------

        [Fact]
        public void DoneText_AllRemoved_SaysOldNoLongerValid()
        {
            var j = NewJob(2, ziel1, ziel2);
            PasswordChange.Run(j.Id, NewPw, new Progress());
            var pending = PasswordChange.PendingTargets(j.Id);
            Assert.Empty(pending);
            Assert.Contains("gilt nicht mehr", PasswordChange.DoneText(pending, null));
        }

        [Fact]
        public void DoneText_RemoveFailedOnSecond_NamesTarget_NoClaimOldInvalid()
        {
            var j = NewJob(2, ziel1, ziel2);
            string second = j.Targets[1].Id;
            PasswordChange.TestHook = (step, t) => { if (step == 4 && t.Id == second) throw new InvalidOperationException("Testfehler"); };
            PasswordChange.Run(j.Id, NewPw, new Progress());
            var pending = PasswordChange.PendingTargets(j.Id);
            Assert.Equal(new[] { "Tresor2" }, pending.ToArray());
            string text = PasswordChange.DoneText(pending, null);
            Assert.Contains("„Tresor2“", text);
            Assert.Contains("öffnet das alte Kennwort", text);
            Assert.DoesNotContain("gilt nicht mehr", text);
        }

        // ---------- Sperre eines abgebrochenen Laufs ----------

        // Eine liegengebliebene Sperre (Sicherung hart beendet) blockiert "key remove" (Rückgabewert 11). Schritt 1 räumt sie ab:
        // Die alten Schlüssel sind danach überall entfernt, nichts bleibt vermerkt.
        [Fact]
        public void Run_StaleLockAtTarget_OldKeysRemovedAnyway()
        {
            var j = NewJob(2, ziel1, ziel2);
            LeaveStaleLock(Stored(j).Targets[1], Pw);

            PasswordChange.Run(j.Id, NewPw, new Progress());

            Assert.Empty(PasswordChange.PendingTargets(j.Id));
            foreach (var t in Stored(j).Targets) { AssertOpens(t, NewPw); AssertRejects(t, Pw); }
        }

        /// <summary>Hinterlässt am Ziel die Sperre einer hart beendeten Sicherung: restic sichert gebremst, Abbruch (Kill) sobald
        /// die Sperre liegt.</summary>
        internal static void LeaveStaleLock(BackupTarget t, string password)
        {
            string big = Path.Combine(t.Path, "..", "gross-" + Guid.NewGuid().ToString("N") + ".bin");
            var buf = new byte[2 * 1024 * 1024];
            new Random(9).NextBytes(buf);
            File.WriteAllBytes(big, buf);
            string locks = Path.Combine(t.Path, "locks");
            var p = new Progress();
            var run = System.Threading.Tasks.Task.Run(() =>
                Restic.For(t, password).Run(new[] { "backup", Path.GetFullPath(big), "--limit-upload", "50" }, p));
            Assert.True(ResticProbeTests.Wait(() => Directory.Exists(locks) && Directory.GetFiles(locks).Length > 0, 30000), "Sperre wurde nicht angelegt");
            p.Cancel = true;
            Assert.True(run.Wait(30000), "Sicherung endete nicht");
            Assert.Equal(-1, run.Result.ExitCode);
            Assert.NotEmpty(Directory.GetFiles(locks));
        }

        // ---------- Zweiter Wechsel nach nicht entferntem Schlüssel ----------

        [Fact]
        public void SecondChange_AfterFailedRemoval_FirstPasswordRejected()
        {
            const string NewPw2 = "zwei \"$&^%PATH%\" anders 8";
            var j = NewJob(2, ziel1, ziel2);
            string second = j.Targets[1].Id;
            PasswordChange.TestHook = (step, t) => { if (step == 4 && t.Id == second) throw new InvalidOperationException("Testfehler"); };
            PasswordChange.Run(j.Id, NewPw, new Progress());
            Assert.False(string.IsNullOrEmpty(Stored(j).Targets[1].OldKeyId));
            AssertOpens(Stored(j).Targets[1], Pw);   // der erste Schlüssel steht noch

            PasswordChange.TestHook = null;
            PasswordChange.Run(j.Id, NewPw2, new Progress());

            Assert.Equal(NewPw2, JobSecret.Read(j.Id));
            foreach (var t in Stored(j).Targets)
            {
                Assert.Equal("", t.OldKeyId);
                AssertOpens(t, NewPw2);
                AssertRejects(t, NewPw);
                AssertRejects(t, Pw);
            }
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
