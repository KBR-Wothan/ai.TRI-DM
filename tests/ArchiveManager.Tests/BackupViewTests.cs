using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace ToxArchiv.Tests
{
    /// <summary>Reine Funktionen hinter dem Bereich „Sichern“ (BackupStatus): Zustand je Ziel aus Verlauf und Warteschlange,
    /// Rangfolge für die Auftragszeile, Auftrag löschen.</summary>
    [Collection("BackupPaths")]
    public class BackupViewTests : IDisposable
    {
        readonly TestDir dir = new TestDir();
        readonly string data;

        public BackupViewTests()
        {
            data = Path.Combine(dir.Path, "daten");
            BackupPaths.DataDirOverride = data;
            BackupPaths.RcloneOverride = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
        }

        public void Dispose()
        {
            BackupPaths.DataDirOverride = TestData.Default;
            BackupPaths.RcloneOverride = null;
            dir.Dispose();
        }

        static QueueItem Item(string job, string target, QueueState s)
        {
            return new QueueItem { JobId = job, TargetId = target, JobName = job, TargetName = target, State = s };
        }

        static RunReport Report(RunResult res, DateTime start, int warnings = 0)
        {
            var r = new RunReport { Start = start, End = start.AddMinutes(3), Result = res, New = 5 };
            for (int i = 0; i < warnings; i++) r.Warnings.Add("w" + i);
            if (res != RunResult.Ok && res != RunResult.Warnings) r.Errors.Add("e");
            return r;
        }

        [Fact]
        public void Status_NoRun_Never()
        {
            Assert.Null(RunHistory.LastReal("j1", "t1"));
            Assert.Equal(TargetStatus.Never, BackupStatus.Of(RunHistory.LastReal("j1", "t1"), false, false));
            Assert.Equal("–", BackupStatus.Symbol(TargetStatus.Never));
        }

        [Fact]
        public void Status_LastRealWarnings_Warnings_DryRunIgnored()
        {
            var t0 = new DateTime(2026, 12, 9, 14, 0, 0);
            RunHistory.Append("j1", "t1", RunKind.Regular, Report(RunResult.Warnings, t0, 2), null);
            // danach ein Probelauf (fehlerfrei) und ein „läuft bereits“: beide sagen nichts über den Stand am Ziel
            RunHistory.Append("j1", "t1", RunKind.DryRun, Report(RunResult.Ok, t0.AddHours(1)), null);
            RunHistory.Append("j1", "t1", RunKind.Regular, Report(RunResult.AlreadyRunning, t0.AddHours(2)), null);
            var last = RunHistory.LastReal("j1", "t1");
            Assert.Equal(TargetStatus.Warnings, BackupStatus.Of(last, false, false));
            Assert.Equal("⚠", BackupStatus.Symbol(TargetStatus.Warnings));
            Assert.Contains("2", BackupStatus.TargetText(TargetStatus.Warnings, last));
        }

        [Fact]
        public void Status_QuotaFull_IsOwnStatus()
        {
            var t0 = new DateTime(2026, 12, 9, 14, 0, 0);
            RunHistory.Append("j1", "t1", RunKind.Regular, Report(RunResult.QuotaFull, t0), null);
            var s = BackupStatus.Of(RunHistory.LastReal("j1", "t1"), false, false);
            Assert.Equal(TargetStatus.QuotaFull, s);
            Assert.NotEqual(BackupStatus.Text(TargetStatus.Failed), BackupStatus.Text(s));
            Assert.Equal("✖", BackupStatus.Symbol(s));
            // jeder Zustand hat seinen eigenen Text
            var texts = Enum.GetValues(typeof(TargetStatus)).Cast<TargetStatus>().Select(BackupStatus.Text).ToList();
            Assert.Equal(texts.Count, texts.Distinct().Count());
            // die übrigen eigenen Fehlerarten ebenso
            Assert.Equal(TargetStatus.AuthExpired, BackupStatus.Of(new RunEntry { Result = RunResult.AuthExpired }, false, false));
            Assert.Equal(TargetStatus.AuthMissing, BackupStatus.Of(new RunEntry { Result = RunResult.AuthMissing }, false, false));
            Assert.Equal(TargetStatus.Blocked, BackupStatus.Of(new RunEntry { Result = RunResult.Blocked }, false, false));
            Assert.Equal(TargetStatus.Unreachable, BackupStatus.Of(new RunEntry { Result = RunResult.TargetUnreachable }, false, false));
            Assert.True(BackupStatus.NeedsLogin(TargetStatus.AuthExpired) && BackupStatus.NeedsLogin(TargetStatus.AuthMissing));
            Assert.False(BackupStatus.NeedsLogin(TargetStatus.QuotaFull));
        }

        [Fact]
        public void Status_Running_Overrides()
        {
            var failed = new RunEntry { Result = RunResult.Failed };
            Assert.Equal(TargetStatus.Running, BackupStatus.Of(failed, true, true));
            Assert.Equal(TargetStatus.Running, BackupStatus.Of(null, true, false));
            Assert.Equal(TargetStatus.Waiting, BackupStatus.Of(failed, false, true));
            Assert.Equal(TargetStatus.Failed, BackupStatus.Of(failed, false, false));

            // aus der Warteschlange: der laufende Eintrag und ein wartender (auch „wartet auf anderen Lauf“)
            var items = new[]
            {
                new QueueItem { JobId = "j1", TargetId = "t1", State = QueueState.Running },
                new QueueItem { JobId = "j1", TargetId = "t2", State = QueueState.WaitingForOther },
                new QueueItem { JobId = "j2", TargetId = "t1", State = QueueState.Waiting },
            };
            bool running, waiting;
            BackupStatus.QueueFlags(items, "j1", "t1", out running, out waiting);
            Assert.True(running); Assert.False(waiting);
            BackupStatus.QueueFlags(items, "j1", "t2", out running, out waiting);
            Assert.False(running); Assert.True(waiting);
            BackupStatus.QueueFlags(items, "j2", "t2", out running, out waiting);
            Assert.False(running); Assert.False(waiting);
        }

        // M3 (Spec 5.2): Anmeldedaten verloren – alle Cloud-Ziele zeigen sofort „Anmeldung fehlt“ (mit „Neu anmelden“), nicht
        // erst nach dem nächsten Lauf; lokale und Netz-Ziele bleiben, wie sie sind; was läuft oder wartet, zeigt das
        [Fact]
        public void Status_PasswordLost_CloudTargetsShowAuthMissing()
        {
            var cloud = new BackupTarget { Kind = TargetKind.Dropbox, Remote = "dropbox-1", Path = "Archiv" };
            var local = new BackupTarget { Kind = TargetKind.Local, Path = @"E:\Sicherung" };
            var ok = new RunEntry { Result = RunResult.Ok };
            var job = new BackupJob { Name = "J" };
            Assert.Equal(TargetStatus.Ok, BackupStatus.Of(job, cloud, ok, false, false, false));
            Assert.Equal(TargetStatus.AuthMissing, BackupStatus.Of(job, cloud, ok, false, false, true));
            Assert.Equal(TargetStatus.AuthMissing, BackupStatus.Of(job, cloud, null, false, false, true));
            Assert.True(BackupStatus.NeedsLogin(BackupStatus.Of(job, cloud, ok, false, false, true)));
            Assert.Equal(TargetStatus.Ok, BackupStatus.Of(job, local, ok, false, false, true));
            Assert.Equal(TargetStatus.Running, BackupStatus.Of(job, cloud, ok, true, false, true));
            Assert.Equal(TargetStatus.Waiting, BackupStatus.Of(job, cloud, ok, false, true, true));

            // LoginLost liest den Zustand der Konfiguration (ohne rclone-Aufruf)
            Assert.False(BackupStatus.LoginLost());
            var s = RcloneConfig.Begin("t1", "alias", new Dictionary<string, string> { { "remote", dir.Path } }, new Progress());
            Assert.True(s.Done && !s.Failed, s.Error);
            RcloneConfig.EnsureEncrypted();
            Assert.False(BackupStatus.LoginLost());
            File.Delete(Path.Combine(data, "rclone.pass"));
            Assert.True(BackupStatus.LoginLost());
        }

        // Stufe 3: ein verschlüsseltes Ziel ohne bestätigtes Notfallblatt zeigt das sofort, auch ohne vorherigen Lauf
        [Fact]
        public void Status_UnconfirmedEncryptedTarget_SheetMissing()
        {
            var job = new BackupJob { Name = "J" };
            var t = new BackupTarget { Kind = TargetKind.Local, Path = @"E:\Tresor", Mode = StoreMode.Encrypted };
            job.Targets.Add(t);
            JobSecret.Write(job.Id, "ein gutes Kennwort");
            var ok = new RunEntry { Result = RunResult.Ok };
            Assert.Equal(TargetStatus.SheetMissing, BackupStatus.Of(job, t, null, false, false, false));
            Assert.Equal(TargetStatus.SheetMissing, BackupStatus.Of(job, t, ok, false, false, false));
            Assert.Equal(TargetStatus.Running, BackupStatus.Of(job, t, ok, true, false, false));
            Assert.Equal(TargetStatus.Waiting, BackupStatus.Of(job, t, ok, false, true, false));
            Assert.True(BackupStatus.IsError(TargetStatus.SheetMissing));
            Assert.Equal(BackupStatus.Rank(TargetStatus.Failed), BackupStatus.Rank(TargetStatus.SheetMissing));
            Assert.Equal("✖", BackupStatus.Symbol(TargetStatus.SheetMissing));
            Assert.Equal(L.T("Notfallblatt nicht bestätigt"), BackupStatus.Text(TargetStatus.SheetMissing));
            t.SheetConfirmed = true;
            Assert.Equal(TargetStatus.Ok, BackupStatus.Of(job, t, ok, false, false, false));
            Assert.Equal(TargetStatus.Never, BackupStatus.Of(job, t, null, false, false, false));
            // ein Ergebnis des Laufs wird zum Zustand
            Assert.Equal(TargetStatus.RepoMismatch, BackupStatus.Of(job, t, new RunEntry { Result = RunResult.RepoMismatch }, false, false, false));
            Assert.True(BackupStatus.IsError(TargetStatus.RepoMismatch));
            // das Notfallblatt ist inzwischen bestätigt: der Lauf, der daran scheiterte, zählt nicht mehr
            Assert.Equal(TargetStatus.Never, BackupStatus.Of(job, t, new RunEntry { Result = RunResult.SheetMissing }, false, false, false));
        }

        // Veralteter Zustand: Der letzte Lauf scheiterte am unbestätigten Notfallblatt bzw. am fehlenden Kennwort, das ist
        // inzwischen behoben – die Zeile zeigt den Lauf davor (bzw. „noch nie“), nicht mehr den behobenen Fehler
        [Fact]
        public void Status_ResolvedPrecondition_ShowsRunBefore()
        {
            var job = new BackupJob { Name = "J" };
            var t = new BackupTarget { Kind = TargetKind.Local, Path = @"E:\Tresor", Mode = StoreMode.Encrypted };
            job.Targets.Add(t);
            var t0 = DateTime.Now.AddHours(-3);
            RunHistory.Append(job.Id, t.Id, RunKind.Regular, Report(RunResult.Ok, t0), null);
            RunHistory.Append(job.Id, t.Id, RunKind.Regular, Report(RunResult.SheetMissing, t0.AddHours(1)), null);
            JobSecret.Write(job.Id, "ein gutes Kennwort");
            Func<RunEntry, bool> skip = e => BackupStatus.Resolved(job, t, e);

            // noch unbestätigt: der Fehler bleibt
            Assert.Equal(RunResult.SheetMissing, RunHistory.LastReal(job.Id, t.Id, skip).Result);
            Assert.Equal(TargetStatus.SheetMissing, BackupStatus.Of(job, t, RunHistory.LastReal(job.Id, t.Id, skip), false, false, false));
            // bestätigt: der Lauf davor gilt
            t.SheetConfirmed = true;
            var e1 = RunHistory.LastReal(job.Id, t.Id, skip);
            Assert.Equal(RunResult.Ok, e1.Result);
            Assert.Equal(TargetStatus.Ok, BackupStatus.Of(job, t, e1, false, false, false));

            // Kennwort fehlte beim letzten Lauf; abgelegt wurde es erst danach („Kennwort eingeben …“)
            var t1 = DateTime.Now.AddHours(-1);
            RunHistory.Append(job.Id, t.Id, RunKind.Regular, Report(RunResult.PasswordMissing, t1), null);
            File.SetLastWriteTimeUtc(Path.Combine(data, "kennwort", job.Id + ".pass"), t1.ToUniversalTime().AddMinutes(-30));
            Assert.Equal(RunResult.PasswordMissing, RunHistory.LastReal(job.Id, t.Id, skip).Result);   // vor dem Lauf abgelegt
            JobSecret.Write(job.Id, "ein gutes Kennwort");                                               // nach dem Lauf
            Assert.Equal(RunResult.Ok, RunHistory.LastReal(job.Id, t.Id, skip).Result);
            Assert.Equal(TargetStatus.Never, BackupStatus.Of(job, t, new RunEntry { Result = RunResult.PasswordMissing, End = t1 }, false, false, false));
            // ohne lesbares Kennwort bleibt es beim Fehler
            JobSecret.Delete(job.Id);
            Assert.Equal(RunResult.PasswordMissing, RunHistory.LastReal(job.Id, t.Id, skip).Result);
        }

        [Fact]
        public void Status_LostPassword_PasswordMissing()
        {
            var job = new BackupJob { Name = "J" };
            var t = new BackupTarget { Kind = TargetKind.Local, Path = @"E:\Tresor", Mode = StoreMode.Encrypted, SheetConfirmed = true };
            var plain = new BackupTarget { Kind = TargetKind.Local, Path = @"E:\Offen" };
            job.Targets.Add(t);
            job.Targets.Add(plain);
            var ok = new RunEntry { Result = RunResult.Ok };
            // noch kein Kennwort abgelegt: nicht „verloren“ – das meldet erst der Lauf
            Assert.Equal(TargetStatus.Ok, BackupStatus.Of(job, t, ok, false, false, false));
            // Kennwortdatei da, aber nicht entschlüsselbar (anderer Benutzer oder Rechner)
            Directory.CreateDirectory(Path.Combine(data, "kennwort"));
            File.WriteAllText(Path.Combine(data, "kennwort", job.Id + ".pass"), Convert.ToBase64String(new byte[] { 1, 2, 3, 4 }));
            Assert.True(JobSecret.Lost(job.Id));
            Assert.Equal(TargetStatus.PasswordMissing, BackupStatus.Of(job, t, ok, false, false, false));
            Assert.Equal(TargetStatus.PasswordMissing, BackupStatus.Of(job, t, null, false, false, false));
            Assert.Equal(TargetStatus.Running, BackupStatus.Of(job, t, ok, true, false, false));
            Assert.Equal(TargetStatus.Ok, BackupStatus.Of(job, plain, ok, false, false, false));
            Assert.True(BackupStatus.IsError(TargetStatus.PasswordMissing));
            Assert.Equal(L.T("Kennwort fehlt oder passt nicht"), BackupStatus.Text(TargetStatus.PasswordMissing));
            Assert.Equal(TargetStatus.PasswordMissing, BackupStatus.Worst(new[] { TargetStatus.Ok, TargetStatus.PasswordMissing, TargetStatus.Unreachable }));
        }

        // M5: eine Prüfung „Sicherung läuft?“ für alle Einstiege, die eine Anmeldung erneuern können: die Warteschlange ist
        // beschäftigt oder ein anderer Prozess hält die Sperre
        [Fact]
        public void BackupRunning_QueueBusyOrLockHeld()
        {
            Assert.False(BackupStatus.BackupRunning(null));
            Assert.False(BackupStatus.BackupRunning(new BackupQueue()));
            BackupStatus.RequireNoBackup(null);
            using (RunLock.TryAcquire())
            {
                Assert.True(BackupStatus.BackupRunning(null));
                Assert.Equal(BackupStatus.BackupRunningText, Assert.Throws<BackupRunningException>(() => BackupStatus.RequireNoBackup(null)).Message);

                // Warteschlange mit einem Eintrag, der auf die fremde Sperre wartet
                var q = new BackupQueue();
                var job = new BackupJob { Name = "J" };
                job.Targets.Add(new BackupTarget { Name = "Z", Path = Path.Combine(dir.Path, "z") });
                q.Enqueue(job, null, RunKind.Regular);
                Assert.True(q.Busy);
                Assert.True(BackupStatus.BackupRunning(q));
                q.CancelAll();
                Assert.True(System.Threading.SpinWait.SpinUntil(() => !q.Busy, 10000));
            }
            Assert.False(BackupStatus.BackupRunning(null));
        }

        [Fact]
        public void Worst_FailedBeatsUnreachableBeatsWarnings()
        {
            Assert.Equal(TargetStatus.Failed, BackupStatus.Worst(new[] { TargetStatus.Warnings, TargetStatus.Unreachable, TargetStatus.Failed, TargetStatus.Ok }));
            Assert.Equal(TargetStatus.Unreachable, BackupStatus.Worst(new[] { TargetStatus.Warnings, TargetStatus.Unreachable, TargetStatus.Ok }));
            Assert.Equal(TargetStatus.Warnings, BackupStatus.Worst(new[] { TargetStatus.Ok, TargetStatus.Warnings, TargetStatus.Never }));
            Assert.Equal(TargetStatus.Never, BackupStatus.Worst(new[] { TargetStatus.Ok, TargetStatus.Never }));
            Assert.Equal(TargetStatus.Ok, BackupStatus.Worst(new[] { TargetStatus.Ok, TargetStatus.Ok }));
            Assert.Equal(TargetStatus.Waiting, BackupStatus.Worst(new[] { TargetStatus.AuthExpired, TargetStatus.Waiting }));
            Assert.Equal(TargetStatus.Running, BackupStatus.Worst(new[] { TargetStatus.Waiting, TargetStatus.Running, TargetStatus.QuotaFull }));
            // Anmeldung, Speicher, gesperrt und gescheitert stehen gleichauf vor „nicht erreichbar“
            foreach (var e in new[] { TargetStatus.AuthExpired, TargetStatus.AuthMissing, TargetStatus.QuotaFull, TargetStatus.Blocked })
            {
                Assert.Equal(BackupStatus.Rank(TargetStatus.Failed), BackupStatus.Rank(e));
                Assert.Equal(e, BackupStatus.Worst(new[] { TargetStatus.Unreachable, e, TargetStatus.Warnings }));
                Assert.Equal(BackupStatus.Text(TargetStatus.Failed), BackupStatus.JobText(e));
            }
            // Auftrag ohne Ziel
            Assert.Equal(TargetStatus.Never, BackupStatus.Worst(new TargetStatus[0]));
        }

        [Fact]
        public void Status_CancelledRun_IsWarningNotFailure()
        {
            var t0 = new DateTime(2026, 12, 9, 14, 0, 0);
            var r = Report(RunResult.Failed, t0);
            r.Cancelled = true;
            RunHistory.Append("j1", "t1", RunKind.Regular, r, @"C:\p\log.txt");
            var last = RunHistory.LastReal("j1", "t1");
            Assert.True(last.Cancelled);
            Assert.Equal(@"C:\p\log.txt", last.LogPath);
            Assert.Equal(TargetStatus.Warnings, BackupStatus.Of(last, false, false));
            Assert.Equal(BackupStatus.CancelledText, BackupStatus.TargetText(TargetStatus.Warnings, last));
            // ein gewöhnlich gescheiterter Lauf bleibt ein Fehler
            RunHistory.Append("j1", "t1", RunKind.Regular, Report(RunResult.Failed, t0.AddHours(1)), null);
            Assert.False(RunHistory.LastReal("j1", "t1").Cancelled);
            Assert.Equal(TargetStatus.Failed, BackupStatus.Of(RunHistory.LastReal("j1", "t1"), false, false));
        }

        [Fact]
        public void DeleteJob_RemovesDefinitionAndLocalStateOnly()
        {
            string target = Path.Combine(dir.Path, "ziel");
            string kept = dir.Make(@"ziel\aktuell\Docs\a.txt", "a");
            dir.Make(@"ziel\_archivemanager\job.txt", "#CSAM-JOB 1");
            var a = new BackupJob { Name = "A" };
            a.AddSource(Path.Combine(dir.Path, "quelle"));
            a.Targets.Add(new BackupTarget { Name = "Ziel", Path = target });
            var b = new BackupJob { Name = "B" };
            b.Targets.Add(new BackupTarget { Name = "Andere", Path = Path.Combine(dir.Path, "anders") });
            JobStore.Save(new List<BackupJob> { a, b });
            RunHistory.Append(a.Id, a.Targets[0].Id, RunKind.Regular, Report(RunResult.Ok, DateTime.Now), null);
            RunHistory.Append(b.Id, b.Targets[0].Id, RunKind.Regular, Report(RunResult.Ok, DateTime.Now), null);
            string logDir = Path.Combine(data, "protokolle", a.Id);
            Directory.CreateDirectory(logDir);

            Assert.Null(BackupStatus.DeleteJob(a.Id));

            var left = JobStore.Load();
            Assert.Single(left);
            Assert.Equal(b.Id, left[0].Id);
            Assert.False(Directory.Exists(Path.Combine(data, "stand", a.Id)));
            Assert.True(Directory.Exists(Path.Combine(data, "stand", b.Id)));
            // nichts am Ziel, Protokolle bleiben
            Assert.True(File.Exists(kept));
            Assert.True(File.Exists(Path.Combine(target, "_archivemanager", "job.txt")));
            Assert.True(Directory.Exists(logDir));
        }

        [Fact]
        public void DeleteJob_UnsafeOrUnknownId_ChangesNothing()
        {
            var a = new BackupJob { Name = "A" };
            JobStore.Save(new List<BackupJob> { a });
            string outside = Path.Combine(data, "stand-x");
            Directory.CreateDirectory(outside);
            foreach (var bad in new[] { "", ".", "..", @"..\stand-x", "a/b", null })
                Assert.NotNull(BackupStatus.DeleteJob(bad));
            Assert.NotNull(BackupStatus.DeleteJob("unbekannt"));
            Assert.Single(JobStore.Load());
            Assert.True(Directory.Exists(outside));
        }

        [Fact]
        public void DeleteBlocker_OwnRunOrForeignLock_QueuedOfJob()
        {
            var a = new BackupJob { Id = "ja", Name = "A" };
            var b = new BackupJob { Id = "jb", Name = "B" };
            bool asked = false;
            Func<bool> held = () => { asked = true; return true; };
            Func<bool> free = () => false;

            // ein Lauf von A läuft: A nicht löschbar, B schon (die Sperre ist dann unsere, nicht gefragt)
            var runA = Item("ja", "t1", QueueState.Running);
            var waitA = Item("ja", "t2", QueueState.Waiting);
            var waitB = Item("jb", "t1", QueueState.Waiting);
            var items = new[] { runA, waitA, waitB };
            Assert.Contains("A", BackupStatus.DeleteBlocker(items, runA, a, held));
            Assert.Null(BackupStatus.DeleteBlocker(items, runA, b, held));
            Assert.False(asked);

            // nichts läuft hier, aber ein anderer Prozess hält die Sperre
            Assert.NotNull(BackupStatus.DeleteBlocker(new[] { waitB }, null, a, held));
            Assert.True(asked);
            // unser Eintrag wartet auf die fremde Sperre: zählt nicht als „unser Lauf läuft“
            var other = Item("jb", "t1", QueueState.WaitingForOther);
            Assert.NotNull(BackupStatus.DeleteBlocker(new[] { other }, other, a, held));
            Assert.Null(BackupStatus.DeleteBlocker(new[] { other }, other, a, free));

            // vor dem Löschen heraus: alle Einträge des Auftrags, nur seine
            Assert.Equal(new[] { runA, waitA }, BackupStatus.QueuedOf(items, "JA").ToArray());
            Assert.Empty(BackupStatus.QueuedOf(items, "jc"));
        }

        [Fact]
        public void JobState_OnlyCancelledWarnings_SaysCancelled()
        {
            var cancelled = new RunEntry { Result = RunResult.Failed, Cancelled = true };
            var warned = new RunEntry { Result = RunResult.Warnings, Warnings = 2 };
            var ok = new RunEntry { Result = RunResult.Ok };
            string text;

            var s = BackupStatus.JobState(new[] { TargetStatus.Ok, TargetStatus.Warnings }, new[] { ok, cancelled }, out text);
            Assert.Equal(TargetStatus.Warnings, s);
            Assert.Equal(BackupStatus.CancelledText, text);

            s = BackupStatus.JobState(new[] { TargetStatus.Warnings, TargetStatus.Warnings }, new[] { warned, cancelled }, out text);
            Assert.Equal(BackupStatus.Text(TargetStatus.Warnings), text);

            s = BackupStatus.JobState(new[] { TargetStatus.QuotaFull, TargetStatus.Warnings }, new[] { new RunEntry { Result = RunResult.QuotaFull }, cancelled }, out text);
            Assert.Equal(TargetStatus.QuotaFull, s);
            Assert.Equal(BackupStatus.Text(TargetStatus.Failed), text);

            s = BackupStatus.JobState(new TargetStatus[0], new RunEntry[0], out text);
            Assert.Equal(TargetStatus.Never, s);
            Assert.Equal(BackupStatus.Text(TargetStatus.Never), text);
        }

        [Fact]
        public void History_CancelledWithoutCounts_DryRunPlanned_AlreadyRunning()
        {
            var t0 = new DateTime(2026, 12, 9, 14, 0, 0);
            // abgebrochen: 3.000 geplant, nur ein Teil übertragen – keine Zähler, als wäre alles erledigt
            var c = BackupStatus.History(new RunEntry { Start = t0, End = t0.AddMinutes(2), Kind = RunKind.Regular, Result = RunResult.Failed, Cancelled = true, New = 3000, Errors = 1 });
            Assert.Equal(TargetStatus.Warnings, c.State);
            Assert.Equal(BackupStatus.CancelledText, c.Result);
            Assert.DoesNotContain("3", c.Changes);

            var d = BackupStatus.History(new RunEntry { Start = t0, End = t0, Kind = RunKind.DryRun, Result = RunResult.Ok, New = 12 });
            Assert.Equal(TargetStatus.Ok, d.State);
            Assert.StartsWith(L.T("geplant:"), d.Changes);
            Assert.Contains("12", d.Changes);
            Assert.Equal(BackupStatus.KindText(RunKind.DryRun), d.Kind);

            var r = BackupStatus.History(new RunEntry { Start = t0, End = t0.AddMinutes(3), Kind = RunKind.Regular, Result = RunResult.Ok, New = 5 });
            Assert.Equal(BackupStatus.Counts(new RunEntry { New = 5 }), r.Changes);
            Assert.Equal(BackupStatus.Duration(TimeSpan.FromMinutes(3)), r.Duration);

            var busy = BackupStatus.History(new RunEntry { Start = t0, End = t0, Kind = RunKind.Regular, Result = RunResult.AlreadyRunning, Errors = 1 });
            Assert.Equal(TargetStatus.Never, busy.State);
            Assert.Equal(BackupLog.ResultText(RunResult.AlreadyRunning), busy.Result);
        }

        [Fact]
        public void Finished_DryRunSaysWhatWouldHappen_CancelledHasNoCounts()
        {
            var dry = new RunReport { JobName = "Archiv", TargetName = "NAS", Result = RunResult.Ok, New = 3000, Changed = 2, Deleted = 1, DryRun = true };
            string s = BackupStatus.Finished(dry, RunKind.DryRun);
            Assert.Contains(BackupStatus.PlanText(3000, 2, 1), s);
            Assert.Contains(L.T("nichts wurde verändert."), s);
            Assert.DoesNotContain(BackupStatus.Text(TargetStatus.Ok), s);
            Assert.Equal(L.T("nichts zu übertragen"), BackupStatus.PlanText(0, 0, 0));

            var cancelled = new RunReport { JobName = "Archiv", TargetName = "NAS", Result = RunResult.Failed, New = 3000, Cancelled = true };
            cancelled.Errors.Add(L.T("Abgebrochen."));
            string c = BackupStatus.Finished(cancelled, RunKind.Regular);
            Assert.Contains(BackupStatus.CancelledText, c);
            Assert.DoesNotContain("3", c.Replace("Archiv", "").Replace("NAS", ""));
        }

        [Fact]
        public void OpenTarget_TimeTravelMirrorCloudMissing()
        {
            var job = new BackupJob { Name = "A" };
            job.AddSource(@"D:\Archiv");
            var tt = new BackupTarget { Path = @"\\nas\backup" };
            var mirror = new BackupTarget { Path = @"\\nas\spiegel", Mode = StoreMode.Mirror };
            var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"\\nas\backup", @"\\nas\backup\aktuell", @"\\nas\spiegel", @"\\nas\spiegel\Archiv" };

            var p = BackupStatus.OpenTarget(job, tt, all.Contains);
            Assert.Equal(@"\\nas\backup\aktuell", p.Path); Assert.True(p.Select); Assert.Null(p.Url);
            p = BackupStatus.OpenTarget(job, mirror, all.Contains);
            Assert.Equal(@"\\nas\spiegel\Archiv", p.Path); Assert.True(p.Select);
            // noch nie gesichert: der Zielordner selbst
            p = BackupStatus.OpenTarget(job, tt, x => x == @"\\nas\backup");
            Assert.Equal(@"\\nas\backup", p.Path); Assert.False(p.Select);
            // nicht erreichbar (auch: Abfrage wirft)
            p = BackupStatus.OpenTarget(job, tt, x => { throw new IOException("weg"); });
            Assert.Null(p.Path); Assert.Null(p.Url);
            // Cloud: Webseite, ohne den Ordner abzufragen
            p = BackupStatus.OpenTarget(job, new BackupTarget { Kind = TargetKind.Dropbox, Remote = "d", Path = "Archiv" }, x => { throw new InvalidOperationException(); });
            Assert.Equal(TargetSetup.WebUrl(new BackupTarget { Kind = TargetKind.Dropbox, Path = "Archiv" }), p.Url);
            Assert.Null(p.Path);
        }

        [Fact]
        public void ModeText_Encrypted()
        {
            Assert.Equal(L.T("verschlüsselt"), BackupStatus.ModeText(StoreMode.Encrypted));
            Assert.NotEqual(BackupStatus.ModeText(StoreMode.Mirror), BackupStatus.ModeText(StoreMode.Encrypted));
            Assert.NotEqual(BackupStatus.ModeText(StoreMode.TimeTravel), BackupStatus.ModeText(StoreMode.Encrypted));
        }

        [Fact]
        public void WriteTarget_Encrypted_ReturnsNull_WritesNothing()
        {
            string target = Path.Combine(dir.Path, "ziel");
            Directory.CreateDirectory(target);
            var t = new BackupTarget { Name = "Ziel", Path = target, Mode = StoreMode.Encrypted };
            var r = new RunReport { JobName = "A", TargetName = "Ziel", Stamp = "2026-12-09_140000", Start = DateTime.Now, End = DateTime.Now, Result = RunResult.Failed };
            Assert.Null(BackupLog.WriteTarget(r, t));
            Assert.Empty(Directory.GetFileSystemEntries(target));
        }

        [Fact]
        public void OpenTarget_Encrypted_OpensOnlyTheRoot()
        {
            string root = Path.Combine(dir.Path, "ziel");
            var t = new BackupTarget { Path = root, Mode = StoreMode.Encrypted };
            var job = new BackupJob();
            job.AddSource(@"C:\Daten\Fotos");
            var p = BackupStatus.OpenTarget(job, t, x => true);
            Assert.Equal(root, p.Path);
            Assert.False(p.Select);
        }

        [Fact]
        public void RemoveNote_Encrypted_SaysOlderVersionsStay()
        {
            var job = new BackupJob();
            Assert.Equal("", JobForm.RemoveNote(job));
            job.Targets.Add(new BackupTarget { Mode = StoreMode.Encrypted });
            string n = JobForm.RemoveNote(job);
            Assert.NotEqual("", n);
            Assert.DoesNotContain("versionen", n);
            Assert.DoesNotContain("Spiegel", n);
        }

        [Fact]
        public void TargetCompare_Encrypted_IsNotSupported()
        {
            var t = new BackupTarget { Mode = StoreMode.Encrypted };
            var job = new BackupJob();
            var s = job.AddSource(@"C:\Daten\Fotos");
            Assert.Throws<NotSupportedException>(() => TargetCompare.TargetDir(t, s));
            Assert.Throws<NotSupportedException>(() => TargetCompare.Place(job, t, "", true));
            Assert.Throws<NotSupportedException>(() => TargetCompare.Run(job, t, new Progress()));
        }

        // ---------- Auftragsfenster und Übersicht: verschlüsselte Ziele ----------

        static BackupJob EncJob(out BackupTarget t)
        {
            var job = new BackupJob { Name = "Tresor-Auftrag" };
            t = new BackupTarget { Name = "Tresor", Kind = TargetKind.Local, Path = @"E:\Tresor", Mode = StoreMode.Encrypted, SheetConfirmed = true };
            job.Targets.Add(t);
            return job;
        }

        void LoseSecret(BackupJob job)
        {
            Directory.CreateDirectory(Path.Combine(data, "kennwort"));
            File.WriteAllText(Path.Combine(data, "kennwort", job.Id + ".pass"), Convert.ToBase64String(new byte[] { 1, 2, 3, 4 }));
            Assert.True(JobSecret.Lost(job.Id));
        }

        [Fact]
        public void EncryptedActions_Dirty_ChangePasswordBlocked()
        {
            var job = EncJob(out var t);
            JobSecret.Write(job.Id, "ein gutes Kennwort");
            var a = BackupStatus.EncryptedActions(job, t, true, null);
            Assert.True(a.Any);
            Assert.False(a.Change);
            Assert.Equal(L.T("Bitte zuerst speichern."), a.ChangeWhy);
            Assert.True(a.Sheet);
            Assert.Null(a.SheetWhy);
            Assert.False(a.ShowEnter);
            // gespeichert: geht
            a = BackupStatus.EncryptedActions(job, t, false, null);
            Assert.True(a.Change);
            Assert.Null(a.ChangeWhy);
            // „Ort ändern“ braucht eine gemerkte Sicherung; nachgesehen wird, ohne einen Zustandsordner anzulegen
            Assert.False(a.Move);
            Assert.NotNull(a.MoveWhy);
            Assert.False(Directory.Exists(Path.Combine(data, "stand")));
            ResticRepo.WriteBinding(job.Id, t.Id, new RepoBinding { RepoId = new string('a', 64), Tag = "csam-x" });
            Assert.True(BackupStatus.EncryptedActions(job, t, false, null).Move);
            // ein Ziel ohne Verschlüsselung: keine dieser Aktionen
            var plain = new BackupTarget { Name = "Offen", Path = @"E:\Offen" };
            job.Targets.Add(plain);
            a = BackupStatus.EncryptedActions(job, plain, false, null);
            Assert.False(a.Any || a.Sheet || a.Change || a.ShowEnter || a.Move);
        }

        [Fact]
        public void EncryptedActions_QueuedRun_ChangePasswordBlocked()
        {
            var job = EncJob(out var t);
            JobSecret.Write(job.Id, "ein gutes Kennwort");
            var queue = new[] { new QueueItem { JobId = job.Id, TargetId = t.Id, JobName = job.Name, TargetName = t.Name, State = QueueState.Waiting } };
            var a = BackupStatus.EncryptedActions(job, t, false, queue);
            Assert.False(a.Change);
            Assert.NotNull(a.ChangeWhy);
            Assert.Equal(PasswordChange.Blocker(job, queue), a.ChangeWhy);
            // ungespeichert geht vor
            Assert.Equal(L.T("Bitte zuerst speichern."), BackupStatus.EncryptedActions(job, t, true, queue).ChangeWhy);
        }

        [Fact]
        public void EncryptedActions_PasswordLost_OffersEnter()
        {
            var job = EncJob(out var t);
            JobSecret.Write(job.Id, "ein gutes Kennwort");
            Assert.False(BackupStatus.EncryptedActions(job, t, false, null).ShowEnter);
            LoseSecret(job);
            var a = BackupStatus.EncryptedActions(job, t, false, null);
            Assert.True(a.ShowEnter);
            Assert.True(a.Enter);
            Assert.False(a.Change);
            Assert.NotNull(a.ChangeWhy);
            Assert.False(a.Sheet);
            Assert.NotNull(a.SheetWhy);
        }

        [Fact]
        public void EncryptedActions_ReadableButWrongPassword_OffersEnter()
        {
            // der Lauf meldete „Kennwort fehlt oder passt nicht“, das abgelegte ist aber lesbar: „Kennwort eingeben“ trotzdem
            var job = EncJob(out var t);
            JobSecret.Write(job.Id, "lesbar, aber falsch");
            Assert.False(BackupStatus.EncryptedActions(job, t, false, null).ShowEnter);   // noch keine Sicherung: nichts zu prüfen
            ResticRepo.WriteBinding(job.Id, t.Id, new RepoBinding { RepoId = new string('a', 64), Tag = "csam-x" });
            var a = BackupStatus.EncryptedActions(job, t, false, null);
            Assert.True(a.ShowEnter);
            Assert.True(a.Enter);
            Assert.True(a.Sheet);   // das lesbare Kennwort sperrt nichts
            Assert.True(a.Change);
        }

        [Fact]
        public void RemoveNote_EncryptedTarget_MentionsSheet()
        {
            var job = EncJob(out var t);
            string sheet = L.T("Die Sicherung am Ziel bleibt liegen und ist nur noch mit dem Notfallblatt lesbar.");
            Assert.Equal(sheet, BackupStatus.TargetRemoveNote(t));
            Assert.Equal(sheet, BackupStatus.DeleteNote(job));
            var plain = new BackupTarget { Path = @"E:\Offen" };
            Assert.Equal(L.T("Die Dateien am Ziel selbst bleiben erhalten."), BackupStatus.TargetRemoveNote(plain));
            Assert.Equal("", BackupStatus.DeleteNote(new BackupJob { Targets = { plain } }));
        }

        [Fact]
        public void DeleteJob_DeletesSecret()
        {
            var job = EncJob(out var t);
            var other = new BackupJob { Name = "Andere" };
            JobStore.Save(new List<BackupJob> { job, other });
            JobSecret.Write(job.Id, "ein gutes Kennwort");
            JobSecret.Write(other.Id, "noch ein Kennwort");
            Assert.Null(BackupStatus.DeleteJob(job.Id));
            Assert.Null(JobSecret.Read(job.Id));
            Assert.False(File.Exists(Path.Combine(data, "kennwort", job.Id + ".pass")));
            Assert.Equal("noch ein Kennwort", JobSecret.Read(other.Id));
        }

        [Fact]
        public void OpenTarget_Encrypted_Local_OpensFolderWithHint()
        {
            string root = Path.Combine(dir.Path, "ziel");
            var job = EncJob(out var t);
            t.Path = root;
            var p = BackupStatus.OpenTarget(job, t, x => true);
            Assert.Equal(root, p.Path);
            Assert.Equal(L.T("Hier liegen nur verschlüsselte Datenblöcke."), p.Hint);
            // andere Ablagearten ohne diesen Hinweis
            Assert.Null(BackupStatus.OpenTarget(job, new BackupTarget { Path = root }, x => true).Hint);
        }

        [Fact]
        public void ModeLine_Encrypted_CountAndLast()
        {
            var job = EncJob(out var t);
            Assert.Equal(L.T("verschlüsselt"), BackupStatus.ModeLine(job, t));   // noch kein Stand
            string state = BackupPaths.TargetState(job.Id, t.Id);
            var last = new DateTime(2026, 12, 13, 9, 30, 0, DateTimeKind.Local);
            File.WriteAllText(Path.Combine(state, "staende.txt"), "#CSAM-STAENDE 1\nanzahl=12\nletzter=" + last.ToString("o", System.Globalization.CultureInfo.InvariantCulture) + "\n");
            Assert.Equal(L.F("{0} · {1} Stände, zuletzt {2}", L.T("verschlüsselt"), "12", last.ToString("g")), BackupStatus.ModeLine(job, t));
            File.WriteAllText(Path.Combine(state, "staende.txt"), "#CSAM-STAENDE 1\nanzahl=1\nletzter=" + last.ToString("o", System.Globalization.CultureInfo.InvariantCulture) + "\n");
            Assert.Equal(L.F("{0} · 1 Stand, zuletzt {1}", L.T("verschlüsselt"), last.ToString("g")), BackupStatus.ModeLine(job, t));
            Assert.Equal(L.T("Spiegel"), BackupStatus.ModeLine(job, new BackupTarget { Mode = StoreMode.Mirror }));
        }

        [Fact]
        public void WriteTarget_CancelledRun_WritesNothingAtTarget()
        {
            string target = Path.Combine(dir.Path, "ziel");
            Directory.CreateDirectory(target);
            var t = new BackupTarget { Name = "Ziel", Path = target };
            var r = new RunReport { JobName = "A", TargetName = "Ziel", Stamp = "2026-12-09_140000", Start = DateTime.Now, End = DateTime.Now, Result = RunResult.Failed, Cancelled = true };
            r.Errors.Add(L.T("Abgebrochen."));
            Assert.Null(BackupLog.WriteTarget(r, t));
            Assert.False(Directory.Exists(Path.Combine(target, "_archivemanager")));
            // Gegenprobe: ein gewöhnlich gescheiterter Lauf mit Stempel schreibt sein Protokoll ans Ziel
            r.Cancelled = false;
            Assert.NotNull(BackupLog.WriteTarget(r, t));
            Assert.True(File.Exists(Path.Combine(target, "_archivemanager", "protokolle", "2026-12-09_140000.txt")));
        }
    }
}
