using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Xunit;

namespace ToxArchiv.Tests
{
    /// <summary>Punkte aus „Offene Punkte nach Stufe 2“, Abschnitt „Vor Stufe 3 erledigen“.</summary>
    [Collection("BackupPaths")]
    public class BeforeStage3Tests : IDisposable
    {
        readonly TestDir dir = new TestDir();
        readonly string rcloneExe = Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");

        public BeforeStage3Tests()
        {
            BackupPaths.DataDirOverride = Path.Combine(dir.Path, "daten");
            BackupPaths.RcloneOverride = rcloneExe;
        }

        public void Dispose()
        {
            BackupPaths.DataDirOverride = TestData.Default;
            BackupPaths.RcloneOverride = null;
            dir.Dispose();
        }

        // ---------- Job Object: rclone endet mit dem Programm ----------

        static Process Sleeper()
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ping.exe"), "-n 120 127.0.0.1")
            {
                UseShellExecute = false, CreateNoWindow = true,
            };
            return Process.Start(psi);
        }

        [Fact]
        public void ChildJob_ClosingTheJob_KillsBoundProcess()
        {
            using (var p = Sleeper())
            {
                var job = new ChildJob();
                try
                {
                    Assert.True(job.Add(p));
                    Assert.True(job.Contains(p));
                    Assert.False(p.HasExited);
                }
                finally { job.Dispose(); }     // wie das Ende des Programms: Windows schließt das Handle
                Assert.True(p.WaitForExit(10000), "gebundener Prozess lief nach dem Schließen des Job-Objekts weiter");
            }
        }

        [Fact]
        public void ChildJob_UnboundProcess_SurvivesClosingTheJob()
        {
            using (var p = Sleeper())
            {
                try
                {
                    var job = new ChildJob();
                    Assert.False(job.Contains(p));
                    job.Dispose();
                    Assert.False(p.WaitForExit(700));
                }
                finally { try { p.Kill(); } catch (Exception) { } }
            }
        }

        // cmd wartet auf eine Eingabe, wird an das Job-Objekt gebunden und startet erst dann ping (ein Enkel des Tests).
        // grandchildBound: ob der Enkel zum Job gehört. Danach wird das Job-Objekt geschlossen; liefert, ob der Enkel noch lebt.
        // Der Enkel ist das ping, dessen Elternprozess dieses cmd ist (nicht irgendein neues ping: andere Tests oder Programme
        // starten womöglich gleichzeitig eins). Prozesse, die währenddessen enden, stören die Suche nicht.
        static bool GrandchildSurvivesClosingJob(bool includeChildren, out bool grandchildBound)
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c set /p x= & ping -n 60 127.0.0.1")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
            using (var cmd = Process.Start(psi))
            {
                var job = new ChildJob(includeChildren);
                Process ping = null;
                try
                {
                    Assert.True(job.Add(cmd), "cmd ließ sich nicht an das Job-Objekt binden");
                    cmd.StandardInput.WriteLine("weiter");
                    cmd.StandardInput.Flush();
                    var until = DateTime.UtcNow.AddSeconds(30);
                    while (ping == null && DateTime.UtcNow < until)
                    {
                        ping = ChildOf(cmd.Id, "ping.exe");
                        if (ping == null) System.Threading.Thread.Sleep(50);
                    }
                    Assert.True(ping != null, "ping (Kind von cmd) wurde nicht gestartet");
                    grandchildBound = job.Contains(ping);
                }
                finally { job.Dispose(); }
                using (ping)
                {
                    Assert.True(cmd.WaitForExit(10000), "der gebundene Prozess lief nach dem Schließen des Job-Objekts weiter");
                    bool survives = !ping.WaitForExit(includeChildren ? 10000 : 2000);
                    if (survives) { try { ping.Kill(); } catch (Exception) { } }
                    return survives;
                }
            }
        }

        // Ein laufender Prozess mit diesem Programmnamen, dessen Elternprozess parent ist; null, wenn es keinen gibt
        static Process ChildOf(int parent, string exe)
        {
            IntPtr snap = CreateToolhelp32Snapshot(2 /* TH32CS_SNAPPROCESS */, 0);
            if (snap == new IntPtr(-1)) return null;
            try
            {
                var e = new ProcessEntry32 { dwSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(ProcessEntry32)) };
                for (bool ok = Process32First(snap, ref e); ok; ok = Process32Next(snap, ref e))
                {
                    if (e.th32ParentProcessID != parent || !string.Equals(e.szExeFile, exe, StringComparison.OrdinalIgnoreCase)) continue;
                    try { return Process.GetProcessById((int)e.th32ProcessID); }
                    catch (ArgumentException) { }            // schon beendet
                    catch (InvalidOperationException) { }
                }
                return null;
            }
            finally { CloseHandle(snap); }
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        struct ProcessEntry32
        {
            public uint dwSize, cntUsage, th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID, cntThreads, th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "Process32FirstW")]
        static extern bool Process32First(IntPtr snapshot, ref ProcessEntry32 entry);
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "Process32NextW")]
        static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry32 entry);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        [Fact]
        public void ChildJob_Tree_KillsGrandchild()
        {
            Assert.False(GrandchildSurvivesClosingJob(true, out bool bound), "der Enkel lief nach dem Schließen des Job-Objekts weiter");
            Assert.True(bound, "der Enkel gehört nicht zum Job-Objekt");
        }

        [Fact]
        public void ChildJob_WithoutTree_GrandchildSurvives()
        {
            Assert.True(GrandchildSurvivesClosingJob(false, out bool bound), "der Enkel wurde mit beendet");
            Assert.False(bound, "der Enkel gehört zum Job-Objekt, obwohl Kindprozesse ausgenommen sind");
        }

        [Fact]
        public void Rclone_RunningProcess_IsBoundToSharedJob()
        {
            // Ein laufender rclone-Aufruf gehört zum Job-Objekt des Programms. "authorize" wartet auf eine Anmeldung und
            // läuft deshalb, bis der Test abbricht; --auth-no-open-browser: kein Browserfenster.
            string conf = Path.Combine(dir.Path, "leer.conf");
            var rc = new Rclone(rcloneExe, conf);
            var p = new Progress();
            bool bound = false;
            var watcher = System.Threading.Tasks.Task.Run(() =>
            {
                var until = DateTime.UtcNow.AddSeconds(20);
                while (!bound && DateTime.UtcNow < until)
                {
                    foreach (var proc in Process.GetProcessesByName("rclone"))
                        using (proc)
                        {
                            try { if (ChildJob.Shared.Contains(proc)) bound = true; } catch (Exception) { }
                        }
                    if (!bound) System.Threading.Thread.Sleep(100);
                }
                p.Cancel = true;
            });
            var r = rc.Run(new List<string> { "authorize", "dropbox", "--auth-no-open-browser" }, p);
            watcher.Wait();
            Assert.Equal(-1, r.ExitCode);
            Assert.True(bound, "rclone gehört nicht zum Job-Objekt");
        }

        // ---------- Remote-Namen in Meldungen ----------

        [Fact]
        public void RemoteNames_FromArgs()
        {
            Assert.Equal(new[] { "dropbox-1a2b3c4d" },
                Rclone.RemoteNames(new List<string> { "copy", @"C:\Quelle\Docs", "dropbox-1a2b3c4d:Sicherung/aktuell/Docs", "--files-from-raw", @"D:\x\liste.txt" }).ToArray());
            Assert.Equal(new[] { "drive-00ff00ff" }, Rclone.RemoteNames(new List<string> { "config", "update", "drive-00ff00ff", "config_refresh_token=true" }).ToArray());
            Assert.Empty(Rclone.RemoteNames(new List<string> { "lsjson", @"C:\Ziel", "--include", "/a/**", @"\\nas\freigabe\x", "http://127.0.0.1:1/x" }));
            Assert.Empty(Rclone.RemoteNames(new List<string> { "listremotes" }));
        }

        [Fact]
        public void Mask_ReplacesRemoteWithAccountName()
        {
            const string remote = "dropbox-1a2b3c4d";
            Assert.Equal("Failed to create file system for „Privat $1“:Sicherung: token expired",
                Rclone.Mask("Failed to create file system for dropbox-1a2b3c4d:Sicherung: token expired", remote, "Privat $1"));
            Assert.Equal("didn't find section in config file („Privat“)",
                Rclone.Mask("didn't find section in config file (\"dropbox-1a2b3c4d\")", remote, "Privat"));
            // nur ganze Namen mit Doppelpunkt bzw. in Anführungszeichen: ein Dateiname bleibt, wie er ist
            Assert.Equal("Docs/dropbox-1a2b3c4d.txt: locked", Rclone.Mask("Docs/dropbox-1a2b3c4d.txt: locked", remote, "Privat"));
            Assert.Equal("my-dropbox-1a2b3c4d:x", Rclone.Mask("my-dropbox-1a2b3c4d:x", remote, "Privat"));
        }

        [Fact]
        public void FailedCall_ErrorsNameTheAccount_NotTheRemote()
        {
            // alias-Remote auf einen Ordner, den es nicht gibt: rclone nennt in der Meldung "name:pfad"
            TestRemote.Add("dropbox-1a2b3c4d", Path.Combine(dir.Path, "gibt-es-nicht"));
            AccountStore.Save(new List<Account> { new Account { Remote = "dropbox-1a2b3c4d", Name = "Privat", Kind = TargetKind.Dropbox } });
            var r = Rclone.ForUser().Run(new List<string> { "lsjson", "dropbox-1a2b3c4d:unter/ordner" }, new Progress());
            Assert.NotEqual(0, r.ExitCode);
            Assert.NotEmpty(r.Errors);
            string all = string.Join(" | ", r.Errors) + " | " + string.Join(" | ", r.ErrorEntries.Select(e => e.Value));
            Assert.DoesNotContain("dropbox-1a2b3c4d", all);
            Assert.Contains("dropbox-1a2b3c4d:unter/ordner", r.Args);      // Argumente bleiben unverändert
        }

        // ---------- teildateien.txt: nur Regeln in der erwarteten Form ----------

        [Theory]
        [InlineData("+ /aktuell/Docs/*.csam-partial", true)]
        [InlineData("+ /aktuell/Docs/**.csam-partial", true)]
        [InlineData(@"+ /aktuell/a\{b\}/Ende[ ]/*.csam-partial", true)]
        [InlineData("+ /aktuell/**", false)]
        [InlineData("+ /aktuell/Docs/*", false)]
        [InlineData("+ /aktuell/Docs/*.csam-partial ", false)]
        [InlineData("+ /aktuell/Docs/x.csam-partial", false)]
        [InlineData("+ /aktuell/{Docs/*,x}/*.csam-partial", false)]
        [InlineData("- /aktuell/Docs/*.csam-partial", false)]
        [InlineData("+ aktuell/Docs/*.csam-partial", false)]
        [InlineData("+ /*.csam-partial\n+ /**", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void IsPartialRule_OnlyTheWrittenForm(string line, bool ok)
        {
            Assert.Equal(ok, BackupRunner.IsPartialRule(line));
        }

        [Fact]
        public void PartialRules_AlwaysPassTheCheck()
        {
            var rels = new List<string> { "a.txt", "sub/b.txt", "Ende /c.txt", "x{y}/[z]*/d.txt", "tief/er/noch/e.txt" };
            foreach (var rule in BackupRunner.PartialRules("aktuell/Docs", rels)) Assert.True(BackupRunner.IsPartialRule(rule), rule);
            foreach (var rule in BackupRunner.PartialRules("aktuell/Do{c}s ", null)) Assert.True(BackupRunner.IsPartialRule(rule), rule);
            var many = Enumerable.Range(0, 300).Select(i => "o" + i + "/f.txt");
            foreach (var rule in BackupRunner.PartialRules("Docs", many)) Assert.True(BackupRunner.IsPartialRule(rule), rule);
        }

        [Fact]
        public void CleanPartial_TamperedNote_NeverDeletesRealFiles()
        {
            string ziel = Path.Combine(dir.Path, "ziel");
            dir.Make(@"ziel\aktuell\Docs\echt.txt", "echt");
            dir.Make(@"ziel\aktuell\Docs\halb.bin.1a2b3c4d.csam-partial", "halb");
            dir.Make(@"ziel\aktuell\Andere\wichtig.docx", "wichtig");
            var t = new BackupTarget { Name = "Lokal", Path = ziel };
            var rc = Rclone.For(t);
            var d = new BackupRunner.Dest(new TargetFs(t, rc), rc, t.Kind, new RunReport());
            string state = Path.Combine(dir.Path, "stand");
            Directory.CreateDirectory(state);
            string mark = Path.Combine(state, "teildateien.txt");
            File.WriteAllText(mark, "+ /aktuell/**\n+ /aktuell/Andere/*\n+ /**\n+ /aktuell/Docs/*.csam-partial\n", new UTF8Encoding(false));

            BackupRunner.CleanPartial(d, state);

            Assert.True(File.Exists(Path.Combine(ziel, @"aktuell\Docs\echt.txt")));
            Assert.True(File.Exists(Path.Combine(ziel, @"aktuell\Andere\wichtig.docx")));
            Assert.False(File.Exists(Path.Combine(ziel, @"aktuell\Docs\halb.bin.1a2b3c4d.csam-partial")));
            Assert.False(File.Exists(mark));

            // nur verfälschte Zeilen: nichts wird gelöscht, die Notiz verschwindet
            dir.Make(@"ziel\aktuell\Docs\noch.csam-partial", "halb");
            File.WriteAllText(mark, "+ /aktuell/**\n", new UTF8Encoding(false));
            BackupRunner.CleanPartial(d, state);
            Assert.True(File.Exists(Path.Combine(ziel, @"aktuell\Docs\echt.txt")));
            Assert.True(File.Exists(Path.Combine(ziel, @"aktuell\Docs\noch.csam-partial")));
            Assert.False(File.Exists(mark));
        }

        // ---------- BackupJob.Clone: kein Feld geht verloren ----------

        static int counter;

        // Belegt jedes öffentliche Feld mit einem Wert, der nicht die Vorgabe ist. Unbekannter Feldtyp: Fehler – dann ist dieser
        // Test und (bei einem neuen Feld) BackupJob.Clone zu ergänzen.
        static void Fill(object o)
        {
            foreach (var f in o.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public))
            {
                Type t = f.FieldType;
                if (t == typeof(string)) f.SetValue(o, "wert-" + (++counter));
                else if (t == typeof(bool)) f.SetValue(o, !(bool)f.GetValue(o));
                else if (t == typeof(int)) f.SetValue(o, 1000 + (++counter));
                else if (t == typeof(long)) f.SetValue(o, 100000L + (++counter));
                else if (t.IsEnum)
                {
                    var values = Enum.GetValues(t);
                    object cur = f.GetValue(o), pick = cur;
                    foreach (var v in values) if (!v.Equals(cur)) pick = v;
                    f.SetValue(o, pick);       // Enum mit nur einem Wert (BackupDirection) bleibt
                }
                else if (t == typeof(List<string>)) f.SetValue(o, new List<string> { "a-" + (++counter), "b-" + (++counter) });
                else if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>) && t.GetGenericArguments()[0].IsClass)
                {
                    var list = (IList)Activator.CreateInstance(t);
                    for (int i = 0; i < 2; i++)
                    {
                        object item = Activator.CreateInstance(t.GetGenericArguments()[0]);
                        Fill(item);
                        list.Add(item);
                    }
                    f.SetValue(o, list);
                }
                else throw new InvalidOperationException("Feldtyp ohne Testwert: " + o.GetType().Name + "." + f.Name + " (" + t.Name + ")");
            }
        }

        static void AssertSame(object a, object b, string path)
        {
            Assert.True(a != null && b != null, path + ": null");
            Assert.Equal(a.GetType(), b.GetType());
            foreach (var f in a.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public))
            {
                object x = f.GetValue(a), y = f.GetValue(b);
                string here = path + "." + f.Name;
                if (x is string || x is ValueType || x == null) Assert.True(Equals(x, y), here + ": " + x + " ≠ " + y);
                else if (x is IList lx)
                {
                    var ly = y as IList;
                    Assert.True(ly != null && lx.Count == ly.Count, here + ": Anzahl");
                    Assert.False(ReferenceEquals(lx, ly), here + ": dieselbe Liste");
                    for (int i = 0; i < lx.Count; i++)
                    {
                        if (lx[i] is string) Assert.True(Equals(lx[i], ly[i]), here + "[" + i + "]");
                        else
                        {
                            Assert.False(ReferenceEquals(lx[i], ly[i]), here + "[" + i + "]: dasselbe Objekt");
                            AssertSame(lx[i], ly[i], here + "[" + i + "]");
                        }
                    }
                }
                else throw new InvalidOperationException("Feldtyp ohne Vergleich: " + here);
            }
        }

        [Fact]
        public void Clone_CopiesEveryField_Deeply()
        {
            var job = new BackupJob();
            Fill(job);
            Assert.Equal(2, job.Sources.Count);
            Assert.Equal(2, job.Targets.Count);
            var c = job.Clone();
            Assert.False(ReferenceEquals(job, c));
            AssertSame(job, c, "job");
            // Die Felder mit [JsonIgnore] (Pending…) sind öffentliche Felder und werden von Fill/AssertSame mitgeprüft; hier
            // zusätzlich ausdrücklich, damit ein späteres Filtern nach JSON-Feldern sie nicht aus dem Test fallen lässt.
            Assert.False(string.IsNullOrEmpty(job.PendingPassword));
            Assert.Equal(job.PendingPassword, c.PendingPassword);
            for (int i = 0; i < job.Targets.Count; i++)
            {
                Assert.False(string.IsNullOrEmpty(job.Targets[i].PendingRepoId));
                Assert.Equal(job.Targets[i].PendingRepoId, c.Targets[i].PendingRepoId);
                Assert.Equal(job.Targets[i].PendingTag, c.Targets[i].PendingTag);
                Assert.Equal(job.Targets[i].SheetConfirmed, c.Targets[i].SheetConfirmed);
                Assert.Equal(job.Targets[i].OldKeyId, c.Targets[i].OldKeyId);
            }
        }

        // ---------- Quellordner mit Leerzeichen oder Punkt am Ende: ehrlicher Hinweis ----------

        [Theory]
        [InlineData(@"C:\Daten\Fotos", false)]
        [InlineData(@"C:\Daten\Fotos\", false)]
        [InlineData(@"C:\Daten\.\Fotos\..", false)]
        [InlineData(@"\\?\C:\Daten\Fotos", false)]
        [InlineData(@"\\nas.fritz.box\freigabe\v1.2\x", false)]
        [InlineData(@"C:\Daten\Fotos.", true)]
        [InlineData(@"C:\Daten\Fotos ", true)]
        [InlineData(@"C:\Daten \Fotos", true)]
        [InlineData(@"C:\Alt.\Fotos\2024", true)]
        [InlineData("C:/Alt./Fotos", true)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void OddPath_SegmentEndingWithSpaceOrDot(string path, bool odd)
        {
            Assert.Equal(odd, BackupRunner.OddPath(path));
        }

        [Fact]
        public void SourceFolderEndingWithDot_GetsTheHonestMessage()
        {
            string path = Path.Combine(dir.Path, "Fotos.");
            var job = new BackupJob { Name = "Test" };
            job.AddSource(path);
            string msg = BackupRunner.InvalidSourceName(job);
            Assert.Equal(L.F("Der Quellordner „{0}“ kann nicht gesichert werden: Ein Ordnername in seinem Pfad endet mit einem Leerzeichen oder Punkt. Bitte diesen Ordner umbenennen oder den Ordner darüber als Quelle wählen.", path), msg);

            // der Lauf scheitert damit, ohne das Ziel anzufassen
            string ziel = Path.Combine(dir.Path, "ziel");
            Directory.CreateDirectory(ziel);
            var t = new BackupTarget { Name = "Lokal", Path = ziel };
            job.Targets.Add(t);
            var r = BackupRunner.Run(job, t, new RunOptions { Now = new DateTime(2026, 7, 1, 10, 0, 0) }, new Progress());
            Assert.Equal(RunResult.Failed, r.Result);
            Assert.Equal(new[] { msg }, r.Errors.ToArray());
            Assert.Empty(Directory.GetFileSystemEntries(ziel));
        }

        // ---------- Lauf und Vergleichsansicht: ein gemeinsamer Zugang zum Ziel ----------

        [Fact]
        public void OpenTarget_CloudTargetWithoutAccount_IsNull_LocalIsOpen()
        {
            Rclone rc;
            var cloud = new BackupTarget { Name = "Wolke", Kind = TargetKind.Dropbox, Remote = "dropbox-fehlt000", Path = "x" };
            Assert.Null(BackupRunner.OpenTarget(cloud, new Progress(), out rc));
            Assert.Null(rc);
            var local = new BackupTarget { Name = "Lokal", Path = Path.Combine(dir.Path, "ziel") };
            Assert.NotNull(BackupRunner.OpenTarget(local, new Progress(), out rc));
            Assert.NotNull(rc);
        }
    }
}
