using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>
    /// Wiederherstellen aus einem verschlüsselten Ziel (Task 11, Spec 4.9, U15) gegen das echte tools\restic.exe auf Temp-Ordnern: Stände mit
    /// der Marke des Ziels, „alles“ oder eine Quelle, nur in einen neuen oder leeren Ordner außerhalb von Quellen und Ziel (direkt vor dem Start
    /// erneut geprüft), nie überschreiben (--overwrite never, F4), Abbruch lässt Geholtes liegen.
    /// </summary>
    [Collection("BackupPaths")]
    public sealed class ResticRestoreTests : IDisposable
    {
        const string Pw = "geüheim \"$x\" %PATH% 42";

        readonly TestDir dir = new TestDir();
        readonly string docs, bilder, zielDir, settings;
        readonly JobStore store;
        readonly MemorySecrets secrets = new MemorySecrets();
        readonly List<Restic> calls = new List<Restic>();

        public ResticRestoreTests()
        {
            L.Init("de");
            docs = Path.Combine(dir.Path, "quelle", "Docs");
            bilder = Path.Combine(dir.Path, "quelle", "Bilder");
            zielDir = Path.Combine(dir.Path, "ziel");
            settings = Path.Combine(dir.Path, "einstellungen");
            Directory.CreateDirectory(docs);
            Directory.CreateDirectory(bilder);
            Directory.CreateDirectory(zielDir);
            Directory.CreateDirectory(settings);
            BackupPaths.DataDirOverride = Path.Combine(dir.Path, "daten");
            BackupPaths.RcloneOverride = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
            BackupPaths.ResticOverride = Path.Combine(TestEnv.RepoRoot, "tools", "restic.exe");
            BackupPaths.ResticCacheOverride = Path.Combine(dir.Path, "cache");
            ResticRepo.Created = r => { lock (calls) calls.Add(r); };
            store = new JobStore(settings);
            TargetJobRunner.Register(store);
        }

        public void Dispose()
        {
            ResticRepo.Created = null;
            ResticRestore.TestBeforeRestore = null;
            ResticRestore.TestRestoreArgs = null;
            BackupPaths.DataDirOverride = TestData.Default;
            BackupPaths.RcloneOverride = null;
            BackupPaths.ResticOverride = null;
            BackupPaths.ResticCacheOverride = null;
            dir.Dispose();
        }

        sealed class MemorySecrets : IJobSecrets
        {
            readonly Dictionary<Guid, string> items = new Dictionary<Guid, string>();
            public JobSecret Read(Guid jobId) { lock (items) return items.TryGetValue(jobId, out string v) ? new JobSecret(SecretState.Ok, v) : new JobSecret(SecretState.Missing, null); }
            public void Write(Guid jobId, string password) { lock (items) items[jobId] = password; }
            public void Delete(Guid jobId) { lock (items) items.Remove(jobId); }
        }

        // ---------- Helfer ----------

        /// <summary>Ein Job „sichern“ mit den Quellen und einem verschlüsselten Ziel „Tresor“ (Notfallblatt bestätigt), gespeichert.</summary>
        BackupJobDefinition NewJob(params string[] sources)
        {
            var j = new BackupJobDefinition { Name = "Wiederherstellen", SecretStamp = BackupJobDefinition.NewSecretStamp() };
            foreach (string s in sources.Length == 0 ? new[] { docs } : sources) j.Sources.Add(new JobSource { Path = s });
            j.Targets.Add(new JobTarget { Name = "Tresor", Path = zielDir, Store = TargetStore.Encrypted });
            Assert.True(j.Confirm(j.Targets[0].Id, j.Fingerprint(j.Targets[0])));
            secrets.Write(j.Id, Pw);
            store.Save(j, null);
            return j;
        }

        /// <summary>Ein Lauf von Hand (legt das Repository an bzw. setzt fort); muss gelingen.</summary>
        void Run(BackupJobDefinition j)
        {
            RunResult r = new TargetJobRunner(store, TargetJobRunner.BackupKind, secrets).RunAsync(j, RunReason.Manual, JobRunOptions.Default, null, default)
                .GetAwaiter().GetResult();
            TargetResult t = r.Targets.Single();
            Assert.True(t.Outcome == TargetOutcome.Ok, "Ergebnis " + t.Outcome + ": " + t.Detail + " / " + r.Summary);
        }

        static BackupJob Core(BackupJobDefinition j) => TargetJobRunner.ToBackupJob(j);

        static BackupTarget Bt(BackupJob j) => j.Targets.Single();

        static string Make(string root, string rel, string content)
        {
            string full = Path.Combine(root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, content);
            return full;
        }

        List<string> CallLines()
        {
            lock (calls) return calls.SelectMany(c => c.CallLog).ToList();
        }

        bool RestoreCalled() => CallLines().Any(l => l.StartsWith("restore ", StringComparison.Ordinal));

        // Dateien unter root, relativ, sortiert
        static List<string> Files(string root) =>
            Directory.Exists(root)
                ? Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f)).OrderBy(x => x, StringComparer.Ordinal).ToList()
                : new List<string>();

        string Out(string name = "zurueck") => Path.Combine(dir.Path, name);

        // ---------- Stände ----------

        // Nur die Stände mit der Marke dieses Ziels (eine fremde Marke im selben Repository bleibt außen vor), neueste zuerst
        [Fact]
        public void Snapshots_OnlyTargetTag_NewestFirst()
        {
            Make(docs, "a.txt", "a");
            BackupJobDefinition j = NewJob();
            Run(j);
            Make(docs, "b.txt", "b");
            Thread.Sleep(1100);   // die Zeit eines Stands hat Sekunden: zwei Stände sicher getrennt
            Run(j);
            BackupJob core = Core(j);
            // ein Stand eines anderen Jobs im selben Repository
            string list = Path.Combine(dir.Path, "liste.bin");
            File.WriteAllBytes(list, new UTF8Encoding(false).GetBytes(Path.Combine(docs, "a.txt") + "\0"));
            ResticResult other = Restic.For(Bt(core), Pw).Run(new[] { "backup", "--files-from-raw", list, "--tag", "aitri-fremd000000000" }, new Progress());
            Assert.True(other.ExitCode == 0, string.Join(" | ", other.Errors));

            IReadOnlyList<SnapshotInfo> snaps = ResticRestore.Snapshots(core, Bt(core), Pw, new Progress());
            Assert.Equal(2, snaps.Count);
            Assert.True(snaps[0].TimeUtc > snaps[1].TimeUtc, snaps[0].TimeUtc + " / " + snaps[1].TimeUtc);
            Assert.All(snaps, s => Assert.Matches("^[0-9a-f]{64}$", s.Id));
            Assert.All(snaps, s => Assert.Equal(DateTimeKind.Utc, s.TimeUtc.Kind));
            Assert.All(snaps, s => Assert.False(string.IsNullOrEmpty(s.Host)));
            Assert.DoesNotContain(snaps, s => s.Id == other.SnapshotId);
            Assert.Contains(CallLines(), l => l.StartsWith("snapshots --tag " + ResticRepo.DefaultTag(core), StringComparison.Ordinal));
            Assert.DoesNotContain(CallLines(), l => l.Contains(Pw));
        }

        // ---------- Wiederherstellen ----------

        // Alles in einen neuen Ordner: dieselben Dateien mit demselben Inhalt, in der Struktur der Sicherung (Laufwerk als erster Ordner);
        // restic läuft mit --overwrite never (F4)
        [Fact]
        public void Restore_All_EqualsSource()
        {
            Make(docs, "a.txt", "eins");
            Make(docs, @"unter\b.txt", "zwei");
            Make(bilder, "c.jpg", "drei");
            BackupJobDefinition j = NewJob(docs, bilder);
            Run(j);
            BackupJob core = Core(j);
            string id = ResticRestore.Snapshots(core, Bt(core), Pw, new Progress()).First().Id;

            string to = Out();
            Assert.Null(ResticRestore.CheckDestination(core, Bt(core), to));
            var warnings = new List<string>();
            int n = ResticRestore.Restore(core, Bt(core), Pw, id, null, to, new Progress(), warnings);
            Assert.Equal(3, n);
            Assert.Empty(warnings);   // Zeitstempel der Ordner über den Quellen (z. B. schreibgeschützt) zählen nicht
            foreach (string src in new[] { docs, bilder })
            {
                string restored = ResticRestore.RestoredPath(to, src);
                Assert.StartsWith(Path.Combine(to, src.Substring(0, 1)), restored, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(Files(src), Files(restored));
                foreach (string f in Files(src))
                    Assert.Equal(File.ReadAllText(Path.Combine(src, f)), File.ReadAllText(Path.Combine(restored, f)));
            }
            string call = CallLines().Single(l => l.StartsWith("restore ", StringComparison.Ordinal));
            Assert.Contains("--overwrite never", call);
            Assert.DoesNotContain("--delete", call);
            Assert.DoesNotContain("include", call);
        }

        // Eine Quelle: nur deren Dateien
        [Fact]
        public void Restore_OneSource_OnlyThatSource()
        {
            Make(docs, "a.txt", "eins");
            Make(bilder, "c.jpg", "drei");
            BackupJobDefinition j = NewJob(docs, bilder);
            Run(j);
            BackupJob core = Core(j);
            string id = ResticRestore.Snapshots(core, Bt(core), Pw, new Progress()).First().Id;

            string to = Out();
            int n = ResticRestore.Restore(core, Bt(core), Pw, id, bilder, to, new Progress());
            Assert.Equal(1, n);
            Assert.Equal(new[] { "c.jpg" }, Files(ResticRestore.RestoredPath(to, bilder)));
            Assert.Empty(Files(ResticRestore.RestoredPath(to, docs)));
            Assert.Single(Files(to));
            Assert.Contains("--iinclude", CallLines().Single(l => l.StartsWith("restore ", StringComparison.Ordinal)));

            // keine Quelle des Jobs: abgelehnt, restic nicht gestartet
            calls.Clear();
            Assert.Throws<ArgumentException>(() => ResticRestore.Restore(core, Bt(core), Pw, id, Path.Combine(dir.Path, "anders"), Out("z2"), new Progress()));
            Assert.False(RestoreCalled());
        }

        // Fix-Runde 1 (I1): eine Quelle mit Musterzeichen im Namen („Fotos [2020]“) und in anderer Schreibweise als im Stand – trotzdem geholt
        [Fact]
        public void Restore_OneSource_BracketsAndOtherCase()
        {
            string fotos = Path.Combine(dir.Path, "quelle", "Fotos [2020]");
            Make(fotos, "a.jpg", "bild");
            Make(fotos, @"Urlaub\b.jpg", "zwei");
            Make(docs, "a.txt", "eins");
            BackupJobDefinition j = NewJob(docs, fotos);
            Run(j);
            string id = ResticRestore.Snapshots(Core(j), Bt(Core(j)), Pw, new Progress()).First().Id;

            // genau so geschrieben wie gesichert
            BackupJob core = Core(j);
            string to = Out();
            Assert.Equal(2, ResticRestore.Restore(core, Bt(core), Pw, id, fotos, to, new Progress()));
            Assert.Equal(new[] { Path.Combine("Urlaub", "b.jpg"), "a.jpg" }, Files(ResticRestore.RestoredPath(to, fotos)));
            Assert.Contains("--iinclude", CallLines().Last(l => l.StartsWith("restore ", StringComparison.Ordinal)));
            Assert.Contains("Fotos [[]2020]", CallLines().Last(l => l.StartsWith("restore ", StringComparison.Ordinal)));

            // die Quelle im Job anders geschrieben (derselbe Ordner unter Windows): ebenfalls gefunden
            string upper = Path.Combine(dir.Path, "quelle", "FOTOS [2020]");
            j.Sources[1].Path = upper;
            core = Core(j);
            string to2 = Out("zurueck2");
            Assert.Equal(2, ResticRestore.Restore(core, Bt(core), Pw, id, upper, to2, new Progress()));
            Assert.Equal(2, Files(to2).Count);
            Assert.Empty(Files(ResticRestore.RestoredPath(to2, docs)));
        }

        // Fix-Runde 1 (I1): eine Quelle, von der der Stand nichts enthält (erst später zum Job gekommen) – kein „fertig“ mit 0 Dateien
        [Fact]
        public void Restore_OneSource_NotInSnapshot_NotSuccess()
        {
            Make(docs, "a.txt", "eins");
            BackupJobDefinition j = NewJob(docs);
            Run(j);
            string id = ResticRestore.Snapshots(Core(j), Bt(Core(j)), Pw, new Progress()).First().Id;
            Make(bilder, "c.jpg", "drei");
            j.Sources.Add(new JobSource { Path = bilder, Name = "Bilder" });
            BackupJob core = Core(j);

            var warnings = new List<string>();
            var ex = Assert.Throws<TargetException>(() => ResticRestore.Restore(core, Bt(core), Pw, id, bilder, Out(), new Progress(), warnings));
            Assert.Contains("keine Dateien der Quelle", ex.Message);
            Assert.Contains(bilder, ex.Message);
            Assert.Empty(Files(Out()));
        }

        // Fix-Runde 2: alles holen über zwei Laufwerke, eines fehlt in den Pfaden des Stands (Quelle kam später dazu) – ausgelassen, mit Hinweis,
        // ohne restic-Aufruf für dieses Laufwerk; das andere wird geholt
        [Fact]
        public void Restore_All_DriveNotInSnapshot_SkippedWithHint()
        {
            Make(docs, "a.txt", "eins");
            BackupJobDefinition j = NewJob(docs);
            Run(j);
            string id = ResticRestore.Snapshots(Core(j), Bt(Core(j)), Pw, new Progress()).First().Id;
            j.Sources.Add(new JobSource { Path = @"Z:\Spaeter", Name = "Spaeter" });
            BackupJob core = Core(j);
            calls.Clear();

            var warnings = new List<string>();
            Assert.Equal(1, ResticRestore.Restore(core, Bt(core), Pw, id, null, Out(), new Progress(), warnings));
            string w = Assert.Single(warnings);
            Assert.Contains("„Z:“", w);
            Assert.Contains("später", w);
            Assert.DoesNotContain(CallLines(), l => l.Contains(":/Z"));
        }

        // Fix-Runde 2: scheitert der Aufruf eines Laufwerks, das im Stand vorkommt, aus einem anderen Grund, steht der Text von restic im Hinweis –
        // nie „kam später dazu“; die übrigen Laufwerke werden geholt. Gesperrt (und andere erkannte Fehlerarten): sofort die Ausnahme.
        [Fact]
        public void Restore_All_DriveCallFails_RealCauseNotLaterHint()
        {
            Make(docs, "a.txt", "eins");
            BackupJobDefinition j = NewJob(docs);
            Run(j);
            string id = ResticRestore.Snapshots(Core(j), Bt(Core(j)), Pw, new Progress()).First().Id;
            j.Sources.Add(new JobSource { Path = @"Z:\Spaeter", Name = "Spaeter" });
            BackupJob core = Core(j);
            // der Stand nennt (vorgetäuscht) auch einen Pfad auf Z: – der Aufruf für Z: scheitert dann echt („path Z: not found“)
            ResticRepo.Created = r =>
            {
                lock (calls) calls.Add(r);
                r.AfterRun = res =>
                {
                    if (res.Args.Count == 2 && res.Args[0] == "snapshots") res.StdOut = res.StdOut.Replace("\"paths\":[", "\"paths\":[\"Z:\\\\Spaeter\\\\x.txt\",");
                    return res;
                };
            };

            var warnings = new List<string>();
            Assert.Equal(1, ResticRestore.Restore(core, Bt(core), Pw, id, null, Out(), new Progress(), warnings));
            string w = Assert.Single(warnings);
            Assert.Contains("„Z:“ wurde nicht wiederhergestellt", w);
            Assert.Contains("restic meldet einen Fehler", w);
            Assert.DoesNotContain("später", w);
            Assert.Contains(CallLines(), l => l.StartsWith("restore " + id + ":/Z", StringComparison.Ordinal));

            // gesperrt beim Laufwerk C: – keine Umdeutung zum Hinweis, die Ausnahme mit ihrer Fehlerart
            ResticRepo.Created = r =>
            {
                lock (calls) calls.Add(r);
                r.AfterRun = res =>
                {
                    if (res.Args.Count == 2 && res.Args[0] == "snapshots") res.StdOut = res.StdOut.Replace("\"paths\":[", "\"paths\":[\"Z:\\\\Spaeter\\\\x.txt\",");
                    if (res.Args.Count > 1 && res.Args[0] == "restore" && res.Args[1].EndsWith(":/C", StringComparison.Ordinal)) res.ExitCode = 11;
                    return res;
                };
            };
            warnings.Clear();
            var ex = Assert.Throws<ResticException>(() => ResticRestore.Restore(core, Bt(core), Pw, id, null, Out("zurueck2"), new Progress(), warnings));
            Assert.Equal(ResticProblem.Locked, ex.Problem);
            Assert.Empty(warnings);
        }

        // 0.8.1 (Nachprüfung T11): alles holen, aber keines der Laufwerke des Jobs kommt im Stand vor – kein „fertig“ mit 0 Dateien und nur
        // Hinweisen, sondern eine klare Ablehnung; restic holt nichts
        [Fact]
        public void Restore_All_NoDriveInSnapshot_NotSuccess()
        {
            Make(docs, "a.txt", "eins");
            BackupJobDefinition j = NewJob(docs);
            Run(j);
            string id = ResticRestore.Snapshots(Core(j), Bt(Core(j)), Pw, new Progress()).First().Id;
            j.Sources.Clear();
            j.Sources.Add(new JobSource { Path = @"Z:\Spaeter", Name = "Spaeter" });
            j.Sources.Add(new JobSource { Path = @"Y:\Auch", Name = "Auch" });
            BackupJob core = Core(j);
            calls.Clear();

            var warnings = new List<string>();
            var ex = Assert.Throws<TargetException>(() => ResticRestore.Restore(core, Bt(core), Pw, id, null, Out(), new Progress(), warnings));
            Assert.Contains("nichts von den Quellen dieses Jobs", ex.Message);
            Assert.False(RestoreCalled());
            Assert.Empty(Files(Out()));
        }

        // 0.8.1 (Review T11 M2): Fehler einzelner Einträge und dazu ein Abbruch von restic (exit_error außer „There were N errors“, z. B.
        // Laufwerk abgezogen) – gescheitert, nicht „bis auf einige Einträge fertig“
        [Fact]
        public void Restore_ItemErrorsPlusFatal_Failed()
        {
            Make(docs, "a.txt", "eins");
            BackupJobDefinition j = NewJob(docs);
            Run(j);
            BackupJob core = Core(j);
            string id = ResticRestore.Snapshots(core, Bt(core), Pw, new Progress()).First().Id;
            ResticRepo.Created = r =>
            {
                lock (calls) calls.Add(r);
                r.AfterRun = res =>
                {
                    if (res.Args.Count > 0 && res.Args[0] == "restore")
                    {
                        res.ExitCode = 1;
                        res.FailedPaths.Add(@"\Daten\x.txt");
                        res.Errors.Add(@"\Daten\x.txt: write failed");
                        res.Errors.Add("Fatal: unable to write: The device is not ready.");
                        res.ExitErrors.Add("Fatal: unable to write: The device is not ready.");
                    }
                    return res;
                };
            };
            var warnings = new List<string>();
            var ex = Assert.Throws<ResticException>(() => ResticRestore.Restore(core, Bt(core), Pw, id, null, Out(), new Progress(), warnings));
            Assert.Contains("device is not ready", ex.Message);

            Assert.False(ResticRestore.Fatal(new ResticResult { ExitCode = 1, ExitErrors = { "Fatal: There were 2 errors" } }));
            Assert.False(ResticRestore.Fatal(new ResticResult { ExitCode = 1 }));
            Assert.True(ResticRestore.Fatal(new ResticResult { ExitCode = 1, ExitErrors = { "Fatal: There were 1 errors", "Fatal: context canceled" } }));
        }

        // 0.8.1 (Review T11 M5): gezählt werden nur die Dateien der geholten Quellen – nicht, was jemand währenddessen in den Ordner legt
        [Fact]
        public void Restore_CountsOnlyRestoredSources()
        {
            Make(docs, "a.txt", "eins");
            Make(docs, "b.txt", "zwei");
            BackupJobDefinition j = NewJob(docs);
            Run(j);
            BackupJob core = Core(j);
            string id = ResticRestore.Snapshots(core, Bt(core), Pw, new Progress()).First().Id;
            string to = Out();
            ResticRestore.TestBeforeRestore = () => Make(to, "fremd.txt", "kam dazu");
            Assert.Equal(2, ResticRestore.Restore(core, Bt(core), Pw, id, null, to, new Progress()));
            Assert.Equal(3, Files(to).Count);
        }

        // Laufwerk und Netzfreigabe wie restic 0.20.0 sie in einem Stand führt ("restic ls": "/C/…" bzw. "/\\server\freigabe/…")
        [Fact]
        public void Locate_DriveAndShare_LikeRestic()
        {
            SourceVolume d = ResticRestore.Locate(@"d:\Daten\Fotos [2020]\");
            Assert.Equal((@"/D", "D", "/Daten/Fotos [2020]"), (d.Subtree, d.Folder, d.Rel));
            SourceVolume root = ResticRestore.Locate(@"E:\");
            Assert.Equal((@"/E", "E", ""), (root.Subtree, root.Folder, root.Rel));
            SourceVolume s = ResticRestore.Locate(@"\\server\freigabe\Docs\x");
            Assert.Equal((@"/\\server\freigabe", Path.Combine("server", "freigabe"), "/Docs/x"), (s.Subtree, s.Folder, s.Rel));
            Assert.Equal(@"/Daten/Fotos [[]2020]/[*][?]", ResticRestore.Escape("/Daten/Fotos [2020]/*?"));
            Assert.Equal(Path.Combine(@"C:\z", "server", "freigabe", "Docs", "x"), ResticRestore.RestoredPath(@"C:\z", @"\\server\freigabe\Docs\x"));
            Assert.Equal(Path.Combine(@"C:\z", "D", "Daten"), ResticRestore.RestoredPath(@"C:\z\", @"D:\Daten"));
        }

        // Review 3: ein Ordner mit einer Datei wird abgelehnt (mit Grund), restic startet nicht, die Datei bleibt unverändert
        [Fact]
        public void Restore_NonEmptyFolder_Refused()
        {
            Make(docs, "a.txt", "eins");
            BackupJobDefinition j = NewJob();
            Run(j);
            BackupJob core = Core(j);
            string id = ResticRestore.Snapshots(core, Bt(core), Pw, new Progress()).First().Id;
            string to = Out();
            string mine = Make(to, "meins.txt", "bleibt");
            calls.Clear();

            string why = ResticRestore.CheckDestination(core, Bt(core), to);
            Assert.NotNull(why);
            Assert.Contains("nicht leer", why);
            var ex = Assert.Throws<TargetException>(() => ResticRestore.Restore(core, Bt(core), Pw, id, null, to, new Progress()));
            Assert.Equal(why, ex.Message);
            Assert.False(RestoreCalled());
            Assert.Empty(CallLines());
            Assert.Equal("bleibt", File.ReadAllText(mine));
            Assert.Equal(new[] { "meins.txt" }, Files(to));

            // ein leerer vorhandener Ordner ist in Ordnung; eine Datei an der Stelle des Ordners nicht
            Directory.CreateDirectory(Out("leer"));
            Assert.Null(ResticRestore.CheckDestination(core, Bt(core), Out("leer")));
            Make(dir.Path, "datei", "x");
            Assert.NotNull(ResticRestore.CheckDestination(core, Bt(core), Path.Combine(dir.Path, "datei")));
            Assert.Equal("Bitte einen vollständigen Ordnerpfad wählen.", ResticRestore.CheckDestination(core, Bt(core), "relativ"));
        }

        // Review 3: die Prüfung war in Ordnung, dann füllt sich der Ordner – Restore prüft erneut: TargetException, kein restic-Aufruf
        [Fact]
        public void Restore_FolderFilledBeforeStart_Refused()
        {
            Make(docs, "a.txt", "eins");
            BackupJobDefinition j = NewJob();
            Run(j);
            BackupJob core = Core(j);
            string id = ResticRestore.Snapshots(core, Bt(core), Pw, new Progress()).First().Id;
            string to = Out();
            Assert.Null(ResticRestore.CheckDestination(core, Bt(core), to));
            string late = Make(to, "inzwischen.txt", "bleibt");
            calls.Clear();

            Assert.Throws<TargetException>(() => ResticRestore.Restore(core, Bt(core), Pw, id, null, to, new Progress()));
            Assert.Empty(CallLines());
            Assert.Equal("bleibt", File.ReadAllText(late));
        }

        // F4: füllt sich der Ordner noch nach der letzten Prüfung (unmittelbar vor dem Start von restic), überschreibt restic nichts
        [Fact]
        public void Restore_FileAppearsAfterCheck_NeverOverwritten()
        {
            Make(docs, "a.txt", "aus der Sicherung");
            Make(docs, "b.txt", "zwei");
            BackupJobDefinition j = NewJob();
            Run(j);
            BackupJob core = Core(j);
            string id = ResticRestore.Snapshots(core, Bt(core), Pw, new Progress()).First().Id;
            string to = Out();
            string there = Path.Combine(ResticRestore.RestoredPath(to, docs), "a.txt");
            ResticRestore.TestBeforeRestore = () => Make(Path.GetDirectoryName(there), "a.txt", "war schon da");

            ResticRestore.Restore(core, Bt(core), Pw, id, null, to, new Progress());
            Assert.Equal("war schon da", File.ReadAllText(there));
            Assert.Equal("zwei", File.ReadAllText(Path.Combine(ResticRestore.RestoredPath(to, docs), "b.txt")));
            Assert.Contains("--overwrite never", CallLines().Single(l => l.StartsWith("restore ", StringComparison.Ordinal)));
        }

        // Nie in eine Quelle, nie ins Ziel, auch nicht in einen Ordner, der eine von beiden enthält – restic startet nicht
        [Fact]
        public void Restore_InsideSourceOrTarget_Refused()
        {
            Make(docs, "a.txt", "eins");
            BackupJobDefinition j = NewJob();
            Run(j);
            BackupJob core = Core(j);
            string id = ResticRestore.Snapshots(core, Bt(core), Pw, new Progress()).First().Id;
            calls.Clear();
            foreach (string bad in new[] { Path.Combine(docs, "zurueck"), docs, Path.Combine(zielDir, "zurueck"), zielDir, Path.Combine(dir.Path, "quelle") })
            {
                string why = ResticRestore.CheckDestination(core, Bt(core), bad);
                Assert.True(why != null, bad);
                Assert.Throws<TargetException>(() => ResticRestore.Restore(core, Bt(core), Pw, id, null, bad, new Progress()));
            }
            Assert.Contains("Quelle", ResticRestore.CheckDestination(core, Bt(core), Path.Combine(docs, "zurueck")));
            Assert.Contains("Ziel", ResticRestore.CheckDestination(core, Bt(core), Path.Combine(zielDir, "zurueck")));
            Assert.Empty(CallLines());
            Assert.False(Directory.Exists(Path.Combine(docs, "zurueck")));
            Assert.False(Directory.Exists(Path.Combine(zielDir, "zurueck")));
        }

        // Abbruch mitten im Holen: OperationCanceledException, restic beendet, schon Geholtes bleibt liegen
        [Fact]
        public void Restore_Cancel_PartialStays()
        {
            Make(docs, "a.txt", "eins");
            var big = new byte[3 * 1024 * 1024];
            new Random(7).NextBytes(big);
            File.WriteAllBytes(Path.Combine(docs, "gross.bin"), big);
            BackupJobDefinition j = NewJob();
            Run(j);
            BackupJob core = Core(j);
            string id = ResticRestore.Snapshots(core, Bt(core), Pw, new Progress()).First().Id;
            string to = Out();
            ResticRestore.TestRestoreArgs = new[] { "--limit-download", "64" };   // KiB/s: das Holen dauert lange genug für den Abbruch

            var p = new Progress();
            Task<int> run = Task.Run(() => ResticRestore.Restore(core, Bt(core), Pw, id, null, to, p));
            var until = DateTime.UtcNow.AddSeconds(60);
            while (DateTime.UtcNow < until && !run.IsCompleted && !(Directory.Exists(to) && Directory.EnumerateFileSystemEntries(to).Any())) Thread.Sleep(50);
            Assert.False(run.IsCompleted, "restic war schon fertig");
            Thread.Sleep(500);
            p.Cancel = true;
            var ex = Assert.ThrowsAny<OperationCanceledException>(() => run.GetAwaiter().GetResult());
            Assert.NotNull(ex);
            Assert.True(Directory.Exists(to));
            Assert.NotEmpty(Directory.EnumerateFileSystemEntries(to, "*", SearchOption.AllDirectories));
            Assert.True(ResticRestore.CheckDestination(core, Bt(core), to) != null);   // nicht leer: ein zweiter Versuch braucht einen neuen Ordner
        }

        // Kein Stand dieser Kennung / falsches Kennwort: verständlicher Text, nichts geschrieben
        [Fact]
        public void Restore_WrongPassword_ClearMessage()
        {
            Make(docs, "a.txt", "eins");
            BackupJobDefinition j = NewJob();
            Run(j);
            BackupJob core = Core(j);
            string id = ResticRestore.Snapshots(core, Bt(core), Pw, new Progress()).First().Id;
            var ex = Assert.Throws<ResticException>(() => ResticRestore.Restore(core, Bt(core), "falsch", id, null, Out(), new Progress()));
            Assert.Equal(ResticProblem.WrongPassword, ex.Problem);
            Assert.Throws<ResticException>(() => ResticRestore.Snapshots(core, Bt(core), "falsch", new Progress()));
            // Kennung ohne Hex-Zeichen (z. B. ein Schalter): nie an restic
            calls.Clear();
            Assert.Throws<ArgumentException>(() => ResticRestore.Restore(core, Bt(core), Pw, "--delete", null, Out("z3"), new Progress()));
            Assert.Empty(CallLines());
        }
    }
}
