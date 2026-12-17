using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>
    /// Halten das wirkliche Verhalten von tools\restic.exe fest, auf das sich die verschlüsselten Ziele von „sichern“ stützen
    /// (Rückgabewerte, JSON-Felder, Weg für das neue Kennwort, echter Rechnername in den Ständen). Übernommen aus
    /// ArchiveManager v1.9.0. Kennwort nur über die Umgebung bzw. die Standardeingabe des Kindprozesses, nie als Argument.
    /// </summary>
    public class ResticProbeTests : IDisposable
    {
        const string Pw = "alt wort";

        readonly TestDir dir = new TestDir();
        readonly string exe = Path.Combine(TestEnv.RepoRoot, "tools", "restic.exe");
        readonly List<Process> started = new List<Process>();

        string Repo { get { return Path.Combine(dir.Path, "repo"); } }

        public void Dispose()
        {
            foreach (var p in started) { try { if (!p.HasExited) p.Kill(true); p.Dispose(); } catch { } }
            dir.Dispose();
        }

        ProcessStartInfo Start(IEnumerable<string> args, string password, bool redirectIn, Dictionary<string, string> env)
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = redirectIn,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            // fremde RESTIC_*/RCLONE_*-Variablen des Benutzers dürfen die Tests nicht beeinflussen
            foreach (string k in psi.Environment.Keys.Cast<string>().ToList())
                if (k.StartsWith("RESTIC_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("RCLONE_", StringComparison.OrdinalIgnoreCase))
                    psi.Environment.Remove(k);
            psi.Environment["RESTIC_CACHE_DIR"] = Path.Combine(dir.Path, "cache");
            if (password != null) psi.Environment["RESTIC_PASSWORD"] = password;
            if (env != null) foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;
            return psi;
        }

        (int ExitCode, string StdOut, string StdErr) RunEx(string password, string stdin, Dictionary<string, string> env, params string[] args)
        {
            using var p = Process.Start(Start(args, password, stdin != null, env));
            var err = p.StandardError.ReadToEndAsync();
            var o = p.StandardOutput.ReadToEndAsync();
            if (stdin != null)
            {
                // UTF-8 ohne Bom
                var bytes = new UTF8Encoding(false).GetBytes(stdin);
                p.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                p.StandardInput.Close();
            }
            if (!p.WaitForExit(120000))
            {
                // nie hängen bleiben: beenden, dann scheitern
                try { p.Kill(true); p.WaitForExit(10000); } catch (Exception) { }
                Assert.Fail("restic läuft zu lange: " + string.Join(" ", args));
            }
            return (p.ExitCode, o.Result, err.Result);
        }

        (int ExitCode, string StdOut, string StdErr) Run(string password, params string[] args)
        {
            return RunEx(password, null, null, args);
        }

        void Init(string password = Pw)
        {
            var r = Run(password, "init", "-r", Repo);
            Assert.True(r.ExitCode == 0, r.StdErr + r.StdOut);
        }

        /// <summary>Schreibt die Dateiliste NUL-getrennt in UTF-8 (--files-from-raw).</summary>
        string WriteList(params string[] files)
        {
            string path = Path.Combine(dir.Path, "liste-" + Guid.NewGuid().ToString("N") + ".bin");
            var bytes = new UTF8Encoding(false).GetBytes(string.Concat(files.Select(f => f + "\0")));
            File.WriteAllBytes(path, bytes);
            return path;
        }

        static List<JsonElement> JsonLines(string text)
        {
            var l = new List<JsonElement>();
            foreach (string line in text.Split('\n'))
            {
                string t = line.Trim();
                if (t.Length == 0 || t[0] != '{') continue;
                l.Add(JsonDocument.Parse(t).RootElement.Clone());
            }
            return l;
        }

        static string Msg(JsonElement e)
        {
            return e.TryGetProperty("message_type", out var m) ? m.GetString() : null;
        }

        [Fact]
        public void Init_ThenCatConfig_ReturnsId()
        {
            Init();
            var r = Run(Pw, "cat", "config", "-r", Repo);
            Assert.Equal(0, r.ExitCode);
            using var doc = JsonDocument.Parse(r.StdOut);
            string id = doc.RootElement.GetProperty("id").GetString();
            Assert.False(string.IsNullOrEmpty(id));
            Assert.Equal(64, id.Length);
        }

        [Fact]
        public void WrongPassword_ExitCode12()
        {
            Init();
            var r = Run("falsch", "cat", "config", "-r", Repo);
            Assert.Equal(12, r.ExitCode);
        }

        [Fact]
        public void MissingRepo_ExitCode10()
        {
            var r = Run(Pw, "cat", "config", "-r", Path.Combine(dir.Path, "gibt-es-nicht"));
            Assert.Equal(10, r.ExitCode);
        }

        [Fact]
        public void Backup_FilesFromRaw_TakesNamesLiterally()
        {
            Init();
            // "*" ist unter Windows kein Dateiname; das Vollbreite-Zeichen (U+FF0A) sieht so aus, ist aber einer
            string a = dir.Make("q\\[a]\uFF0A.txt", "eins");
            string b = dir.Make(@"q\b .txt", "zwei");
            string c = dir.Make(@"q\Übung äöü.txt", "drei");
            string notListed = dir.Make(@"q\nicht-in-der-liste.txt", "vier");
            var r = Run(Pw, "backup", "--files-from-raw", WriteList(a, b, c), "--json", "-r", Repo);
            Assert.Equal(0, r.ExitCode);
            var ls = Run(Pw, "ls", "latest", "--json", "-r", Repo);
            Assert.Equal(0, ls.ExitCode);
            var names = JsonLines(ls.StdOut)
                .Where(e => e.TryGetProperty("type", out var t) && t.GetString() == "file")
                .Select(e => e.GetProperty("name").GetString()).ToList();
            Assert.Contains("[a]\uFF0A.txt", names);
            Assert.Contains("b .txt", names);
            Assert.Contains("Übung äöü.txt", names);
            Assert.Equal(3, names.Count);
            Assert.DoesNotContain("nicht-in-der-liste.txt", names);
        }

        [Fact]
        public void Backup_MissingListedFile_ExitCode3_SnapshotCreated()
        {
            Init();
            string a = dir.Make(@"q\da.txt", "da");
            string weg = Path.Combine(dir.Path, "q", "weg.txt");
            var r = Run(Pw, "backup", "--files-from-raw", WriteList(a, weg), "--json", "-r", Repo);
            Assert.Equal(3, r.ExitCode);
            Assert.Contains("weg.txt", r.StdErr + r.StdOut);
            var lines = JsonLines(r.StdOut);
            Assert.Contains(lines, e => Msg(e) == "summary" && !string.IsNullOrEmpty(e.GetProperty("snapshot_id").GetString()));
            var snaps = Run(Pw, "snapshots", "--json", "-r", Repo);
            using var doc = JsonDocument.Parse(snaps.StdOut);
            Assert.Equal(1, doc.RootElement.GetArrayLength());
        }

        [Fact]
        public void Backup_Json_SummaryHasSnapshotIdAndDataAdded()
        {
            Init();
            string a = dir.Make(@"q\a.txt", "inhalt");
            var r = Run(Pw, "backup", "--files-from-raw", WriteList(a), "--json", "-r", Repo);
            Assert.Equal(0, r.ExitCode);
            var lines = JsonLines(r.StdOut);
            var last = lines[lines.Count - 1];
            Assert.Equal("summary", Msg(last));
            Assert.Equal(64, last.GetProperty("snapshot_id").GetString().Length);
            Assert.True(last.GetProperty("data_added").GetInt64() > 0);
            Assert.Equal(1, last.GetProperty("files_new").GetInt64());
            Assert.Equal(1, last.GetProperty("total_files_processed").GetInt64());
            Assert.Equal(6, last.GetProperty("total_bytes_processed").GetInt64());
        }

        [Fact]
        public void Backup_Json_StatusHasBytesDoneTotalBytes()
        {
            Init();
            string big = Path.Combine(dir.Path, "q", "gross.bin");
            Directory.CreateDirectory(Path.GetDirectoryName(big));
            var buf = new byte[4 * 1024 * 1024];
            new Random(7).NextBytes(buf);
            using (var fs = File.Create(big)) for (int i = 0; i < 32; i++) fs.Write(buf, 0, buf.Length);   // 128 MB, nicht komprimierbar
            // Ohne Terminal meldet restic den Fortschritt nur, wenn die Rate ausdrücklich gesetzt ist
            var env = new Dictionary<string, string> { { "RESTIC_PROGRESS_FPS", "50" } };
            var r = RunEx(Pw, null, env, "backup", "--files-from-raw", WriteList(big), "--json", "-r", Repo);
            Assert.Equal(0, r.ExitCode);
            var status = JsonLines(r.StdOut).Where(e => Msg(e) == "status").ToList();
            Assert.NotEmpty(status);
            var s = status[status.Count - 1];
            Assert.Equal(128L * 1024 * 1024, s.GetProperty("total_bytes").GetInt64());
            Assert.True(s.GetProperty("bytes_done").GetInt64() > 0);
            Assert.True(s.GetProperty("percent_done").GetDouble() > 0);
        }

        [Fact]
        public void KeyAdd_NewPasswordFromSecondSource_BothOpen()
        {
            Init();
            string neu = "n\u00FCu \"$%PATH%\" x";
            // Das neue Kennwort kommt als eine Zeile über die Standardeingabe: weder Datei noch Argument. Ohne Terminal fragt restic
            // nicht nach einer Wiederholung und liest nur die erste Zeile.
            var add = RunEx(Pw, neu + "\n", null, "key", "add", "-r", Repo);
            Assert.True(add.ExitCode == 0, add.StdErr);
            Assert.Equal(0, Run(Pw, "cat", "config", "-r", Repo).ExitCode);
            Assert.Equal(0, Run(neu, "cat", "config", "-r", Repo).ExitCode);
            Assert.Equal(12, Run("neu", "cat", "config", "-r", Repo).ExitCode);
        }

        [Fact]
        public void KeyRemove_OldNoLongerOpens()
        {
            Init();
            string neu = "n\u00FCu \"$%PATH%\" x";
            Assert.Equal(0, RunEx(Pw, neu + "\n", null, "key", "add", "-r", Repo).ExitCode);
            // Kennung des alten Schlüssels: der, der mit dem alten Kennwort "current" ist
            var list = Run(Pw, "key", "list", "--json", "-r", Repo);
            Assert.Equal(0, list.ExitCode);
            string oldId;
            using (var doc = JsonDocument.Parse(list.StdOut))
                oldId = doc.RootElement.EnumerateArray().Single(k => k.GetProperty("current").GetBoolean()).GetProperty("id").GetString();
            var rm = Run(neu, "key", "remove", oldId, "-r", Repo);
            Assert.True(rm.ExitCode == 0, rm.StdErr);
            Assert.Equal(12, Run(Pw, "cat", "config", "-r", Repo).ExitCode);
            Assert.Equal(0, Run(neu, "cat", "config", "-r", Repo).ExitCode);
        }

        [Fact]
        public void Snapshots_Json_FilterByTag()
        {
            Init();
            string a = dir.Make(@"q\a.txt", "a");
            string b = dir.Make(@"q\b.txt", "b");
            Assert.Equal(0, Run(Pw, "backup", "--files-from-raw", WriteList(a), "--tag", "aitri-eins", "--json", "-r", Repo).ExitCode);
            Assert.Equal(0, Run(Pw, "backup", "--files-from-raw", WriteList(b), "--tag", "aitri-zwei", "--json", "-r", Repo).ExitCode);
            var r = Run(Pw, "snapshots", "--json", "--tag", "aitri-eins", "-r", Repo);
            Assert.Equal(0, r.ExitCode);
            using var doc = JsonDocument.Parse(r.StdOut);
            Assert.Equal(1, doc.RootElement.GetArrayLength());
            var s = doc.RootElement[0];
            Assert.Equal("aitri-eins", s.GetProperty("tags")[0].GetString());
            Assert.Equal(64, s.GetProperty("id").GetString().Length);
            // ohne --host: der echte Rechnername (restic schreibt ihn in der Schreibweise des Systems)
            Assert.Equal(Environment.MachineName, s.GetProperty("hostname").GetString(), ignoreCase: true);
            // keine Treffer: leere Liste, kein Fehler
            var none = Run(Pw, "snapshots", "--json", "--tag", "aitri-gibt-es-nicht", "-r", Repo);
            Assert.Equal(0, none.ExitCode);
            using var doc2 = JsonDocument.Parse(none.StdOut);
            Assert.Equal(0, doc2.RootElement.GetArrayLength());
        }

        [Fact]
        public void Unlock_RemovesOnlyStale()
        {
            Init();
            string big = Path.Combine(dir.Path, "q", "gross.bin");
            Directory.CreateDirectory(Path.GetDirectoryName(big));
            var buf = new byte[1024 * 1024];
            new Random(11).NextBytes(buf);
            using (var fs = File.Create(big)) for (int i = 0; i < 20; i++) fs.Write(buf, 0, buf.Length);
            string locks = Path.Combine(Repo, "locks");

            // Ein Lauf, der durch die Begrenzung lange dauert und seine Sperre hält
            var psi = Start(new[] { "backup", "--files-from-raw", WriteList(big), "--limit-upload", "50", "-r", Repo }, Pw, false, null);
            var p = Process.Start(psi);
            started.Add(p);
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();

            Assert.True(Wait(() => Directory.Exists(locks) && Directory.GetFiles(locks).Length == 1, 30000), "Sperre wurde nicht angelegt");

            // 1. Die Sperre eines laufenden Laufs dieses Rechners bleibt, unlock meldet trotzdem Erfolg
            var u1 = Run(Pw, "unlock", "-r", Repo);
            Assert.Equal(0, u1.ExitCode);
            Assert.Single(Directory.GetFiles(locks));

            // 2. Auch nach hartem Abbruch (Prozess weg, Sperre noch da) bleibt eine frische Sperre: beobachtet unter Windows: unlock prüft
            //    nicht, ob der Prozess noch lebt, sondern nur das Alter (veraltet erst nach 30 Minuten ohne Auffrischung)
            p.Kill(true);
            p.WaitForExit();
            Assert.Equal(0, Run(Pw, "unlock", "-r", Repo).ExitCode);
            Assert.Single(Directory.GetFiles(locks));

            // 3. Nur --remove-all räumt sie weg (löscht auch die Sperren laufender Läufe; nie ohne Not verwenden)
            Assert.Equal(0, Run(Pw, "unlock", "--remove-all", "-r", Repo).ExitCode);
            Assert.Empty(Directory.GetFiles(locks));
        }

        public static bool Wait(Func<bool> cond, int ms)
        {
            var end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end) { if (cond()) return true; Thread.Sleep(100); }
            return cond();
        }
    }
}
