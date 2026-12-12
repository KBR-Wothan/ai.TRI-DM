using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Platform.Windows.Tests
{
    /// <summary>Allein (nie parallel zu anderen Tests): gemessen wird, wie viel der ganze Testprozess anlegt.</summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class ProcessLauncherCollection
    {
        public const string Name = "Hilfsprozesse (Speichermessung)";
    }

    /// <summary>
    /// Hilfsprozesse mit Grenzen (<see cref="WinProcessLauncher"/>): echte Kindprozesse (cmd.exe, für die Zwischenablage Windows PowerShell),
    /// abgeschottet mit niedriger Integritätsstufe und Job Object. Jede Sperre wird mit einer Gegenprobe ohne Abschottung geprüft, damit ein
    /// Test nicht aus einem anderen Grund besteht.
    /// </summary>
    [Collection(ProcessLauncherCollection.Name)]
    public class ProcessLauncherTests
    {
        const long Memory = 256L << 20;

        /// <summary>Umgebungsvariable: nur mit dem Wert 1 läuft der Test, der die echte Zwischenablage benutzt.</summary>
        const string ClipboardOptIn = "AITRI_TEST_CLIPBOARD";

        static readonly string Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");

        static CancellationToken Ct => TestContext.Current.CancellationToken;

        /// <summary>Ein Launcher, der seine Arbeitsordner unter <paramref name="t"/> anlegt.</summary>
        static WinProcessLauncher Launcher(TempDir t)
        {
            Directory.CreateDirectory(t.P("temp"));
            return new WinProcessLauncher(t.P("temp"));
        }

        /// <summary>Startet, schließt die Eingabe, liest die Ausgabe und wartet auf das Ende (höchstens 60 s).</summary>
        static async Task<(int Exit, string Output)> RunAsync(WinProcessLauncher launcher, string program, ProcessLimits limits, params string[] args)
        {
            using ILimitedProcess p = launcher.Start(program, args, limits);
            p.Input.Dispose();
            string output = await new StreamReader(p.Output).ReadToEndAsync(Ct).WaitAsync(TimeSpan.FromSeconds(60), Ct);
            int exit = await p.WaitForExitAsync(Ct).WaitAsync(TimeSpan.FromSeconds(60), Ct);
            return (exit, output);
        }

        /// <summary>
        /// Ein Kindprozess schreibt 64 MB Fehlerausgabe ohne Zeilenumbruch: sie wird verworfen (das Kind läuft durch, statt an einer vollen
        /// Leitung zu hängen), ohne dass ai.TRI sie im Speicher sammelt (zeilenweise gelesen wären es ≥ 128 MB als Text).
        /// </summary>
        [Fact]
        public async Task StandardError_HugeLineWithoutBreak_DrainedWithoutGrowing()
        {
            using var t = new TempDir();
            string big = t.P("ohne-umbruch.txt");
            using (FileStream f = File.Create(big))
            {
                byte[] block = new byte[1 << 20];
                Array.Fill(block, (byte)'x');
                for (int i = 0; i < 64; i++) f.Write(block);
            }
            long before = GC.GetTotalAllocatedBytes(precise: true);

            // „type Datei 1>&2“: die ganze Datei auf die Fehlerausgabe (die Argumente einzeln, damit cmd keine Anführungszeichen umdeuten muss)
            using ILimitedProcess p = new WinProcessLauncher().Start(Cmd, ["/d", "/c", "type", big, "1>&2"], new ProcessLimits(Memory));
            p.Input.Dispose();
            int exit = await p.WaitForExitAsync(Ct).WaitAsync(TimeSpan.FromSeconds(60), Ct);

            long allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
            Assert.Equal(0, exit);
            Assert.True(allocated < 16L << 20, $"angelegt: {allocated >> 20} MB");
        }

        // ---------- Abschottung ----------

        /// <summary>
        /// Niedrige Integritätsstufe: außerhalb des Arbeitsordners entsteht keine Datei und eine vorhandene wird nicht verändert; im
        /// Arbeitsordner schon. Gegenprobe: ohne Abschottung schreibt derselbe Aufruf dort.
        /// </summary>
        [Fact]
        public async Task Sandboxed_LowIntegrity_CannotWriteOutsideWorkDir()
        {
            using var t = new TempDir();
            WinProcessLauncher launcher = Launcher(t);
            string work = launcher.CreateWorkDir();
            string outside = t.P("draussen.txt"), inside = Path.Combine(work, "drinnen.txt");
            var limits = new ProcessLimits(Memory, WorkDir: work);

            await RunAsync(launcher, Cmd, limits, "/d", "/c", "echo", "x", ">", outside);
            await RunAsync(launcher, Cmd, limits, "/d", "/c", "echo", "x", ">", inside);

            Assert.False(File.Exists(outside), "außerhalb geschrieben");
            Assert.True(File.Exists(inside), "im Arbeitsordner nicht geschrieben");

            await RunAsync(launcher, Cmd, limits with { Sandboxed = false }, "/d", "/c", "echo", "x", ">", outside);
            Assert.True(File.Exists(outside), "Gegenprobe ohne Abschottung");
            long length = new FileInfo(outside).Length;
            await RunAsync(launcher, Cmd, limits, "/d", "/c", "echo", "mehr", ">>", outside);
            Assert.Equal(length, new FileInfo(outside).Length);
        }

        /// <summary>Im Arbeitsordner (Arbeitsverzeichnis, relative Namen, Unterordner) darf er schreiben; TEMP und TMP zeigen dorthin.</summary>
        [Fact]
        public async Task Sandboxed_CanWriteInWorkDir()
        {
            using var t = new TempDir();
            WinProcessLauncher launcher = Launcher(t);
            string work = launcher.CreateWorkDir();

            (int exit, _) = await RunAsync(launcher, Cmd, new ProcessLimits(Memory, WorkDir: work), "/d", "/c",
                "mkdir", "unter", "&&", "echo", "x", ">", @"unter\a.txt", "&&", "echo", "%TEMP%;%TMP%", ">", "temp.txt");

            Assert.Equal(0, exit);
            Assert.True(File.Exists(Path.Combine(work, "unter", "a.txt")));
            Assert.Equal(work + ";" + work, File.ReadAllText(Path.Combine(work, "temp.txt")).Trim());
        }

        /// <summary>
        /// Minor 10: Ein abgeschotteter Prozess bekommt nur eine kleine, feste Umgebung (Systemordner, TEMP/TMP im Arbeitsordner, was .NET
        /// braucht) – keine Variablen von ai.TRI, in denen Geheimes stehen kann (Schlüssel in Umgebungsvariablen). Gegenprobe: ohne Abschottung
        /// sieht derselbe Aufruf die Variable.
        /// </summary>
        [Fact]
        public async Task Sandboxed_MinimalEnvironment_ParentVariableAbsent()
        {
            using var t = new TempDir();
            WinProcessLauncher launcher = Launcher(t);
            string work = launcher.CreateWorkDir();
            string marker = "AITRI_TEST_GEHEIM_" + Guid.NewGuid().ToString("N");
            Environment.SetEnvironmentVariable(marker, "streng-geheim");
            try
            {
                (int exit, _) = await RunAsync(launcher, Cmd, new ProcessLimits(Memory, WorkDir: work), "/d", "/c", "set", ">", "umgebung.txt");
                Assert.Equal(0, exit);
                string env = File.ReadAllText(Path.Combine(work, "umgebung.txt"));
                Assert.DoesNotContain(marker, env, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("streng-geheim", env, StringComparison.Ordinal);
                Assert.Contains("SystemRoot=" + Environment.GetEnvironmentVariable("SystemRoot"), env, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("TEMP=" + work, env, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("TMP=" + work, env, StringComparison.OrdinalIgnoreCase);

                (exit, _) = await RunAsync(launcher, Cmd, new ProcessLimits(Memory, Sandboxed: false, WorkDir: work), "/d", "/c", "set", ">", "ohne.txt");
                Assert.Equal(0, exit);
                Assert.Contains(marker + "=streng-geheim", File.ReadAllText(Path.Combine(work, "ohne.txt")), StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                Environment.SetEnvironmentVariable(marker, null);
            }
        }

        /// <summary>Er startet keine weiteren Programme (Job Object: ein Prozess). Gegenprobe: ohne Abschottung startet das zweite cmd.</summary>
        [Fact]
        public async Task Sandboxed_CannotStartChildProcess()
        {
            using var t = new TempDir();
            WinProcessLauncher launcher = Launcher(t);
            string work = launcher.CreateWorkDir();
            string first = Path.Combine(work, "a.txt"), child = Path.Combine(work, "kind.txt");
            // die Umleitung „> kind.txt“ legt das erste cmd an; „kind“ schreibt nur das zweite hinein
            string[] args = ["/d", "/c", "echo", "start", ">", "a.txt", "&", Cmd, "/d", "/c", "echo", "kind", ">", "kind.txt"];

            await RunAsync(launcher, Cmd, new ProcessLimits(Memory, WorkDir: work), args);

            Assert.True(File.Exists(first), "das erste cmd lief");
            Assert.DoesNotContain("kind", File.Exists(child) ? File.ReadAllText(child) : "");

            File.Delete(child);
            await RunAsync(launcher, Cmd, new ProcessLimits(Memory, Sandboxed: false, WorkDir: work), args);
            Assert.Contains("kind", File.ReadAllText(child));
        }

        /// <summary>
        /// Zwischenablage (Job Object, UI-Grenzen): ein abgeschotteter Prozess liest keinen Text daraus und legt keinen hinein. Dafür legt
        /// ein Prozess ohne Abschottung einen bekannten Text hinein (und bestätigt, dass er ihn liest) und stellt danach den vorigen Inhalt
        /// wieder her (alle lesbaren Formate). Hinweis: Leeren kann ein abgeschotteter Prozess die Zwischenablage trotzdem (Windows zählt
        /// EmptyClipboard nicht zum Schreiben) – deshalb die Wiederherstellung.
        /// <para>Nur auf Wunsch (S4-R16): Der Test benutzt die echte Zwischenablage des angemeldeten Nutzers. Je nach deren Inhalt scheitert er,
        /// und die Wiederherstellung kann misslingen. Deshalb läuft er nur mit der Umgebungsvariable <c>AITRI_TEST_CLIPBOARD=1</c>.</para>
        /// </summary>
        [Fact]
        public async Task Sandboxed_NoClipboardAccess()
        {
            if (Environment.GetEnvironmentVariable(ClipboardOptIn) != "1")
                Assert.Skip($"Benutzt die echte Zwischenablage (überschreibt sie und stellt sie danach wieder her). Einschalten: Umgebungsvariable {ClipboardOptIn}=1 setzen.");
            string ps = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            if (!File.Exists(ps)) Assert.Skip("Windows PowerShell fehlt");
            using var t = new TempDir();
            WinProcessLauncher launcher = Launcher(t);
            string work = launcher.CreateWorkDir();
            string probe = "aitri-probe-" + Guid.NewGuid().ToString("N");
            const string Load = "Add-Type -AssemblyName System.Windows.Forms; ";
            // ohne Abschottung: vorigen Inhalt merken, Text setzen, auf eine Zeile der Eingabe warten, nachsehen, wiederherstellen
            string guard = Load
                + "$old = [System.Windows.Forms.Clipboard]::GetDataObject(); $copy = New-Object System.Windows.Forms.DataObject; "
                + "if ($old -ne $null) { foreach ($f in $old.GetFormats($false)) { try { $v = $old.GetData($f); if ($v -ne $null) { $copy.SetData($f, $v) } } catch { } } }; "
                + $"[System.Windows.Forms.Clipboard]::SetText('{probe}'); "
                + $"if ([System.Windows.Forms.Clipboard]::GetText() -eq '{probe}') {{ 'bereit' }} else {{ 'nicht gesetzt' }}; "
                + "$null = [Console]::In.ReadLine(); "
                + "'danach=' + [System.Windows.Forms.Clipboard]::GetText(); "
                + "if (@($copy.GetFormats()).Count -gt 0) { [System.Windows.Forms.Clipboard]::SetDataObject($copy, $true) } else { [System.Windows.Forms.Clipboard]::Clear() }; "
                + "'wiederhergestellt'";
            string sandboxedScript = Load
                + $"try {{ if ([System.Windows.Forms.Clipboard]::GetText() -eq '{probe}') {{ 'lesen=ja' }} else {{ 'lesen=nein' }} }} catch {{ 'lesen=nein' }}; "
                + "try { [System.Windows.Forms.Clipboard]::SetText('aitri-fremd'); 'schreiben=ja' } catch { 'schreiben=nein' }";

            using ILimitedProcess holder = launcher.Start(ps, ["-NoProfile", "-NonInteractive", "-Command", guard],
                new ProcessLimits(1L << 30, Sandboxed: false, WorkDir: work));
            var output = new StreamReader(holder.Output);
            string? ready = await output.ReadLineAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(60), Ct);
            string sandboxed;
            try
            {
                Assert.Equal("bereit", ready);
                (_, sandboxed) = await RunAsync(launcher, ps, new ProcessLimits(1L << 30, WorkDir: work), "-NoProfile", "-NonInteractive", "-Command",
                    sandboxedScript);
            }
            finally
            {
                holder.Input.Write("\r\n"u8);
                holder.Input.Flush();
            }
            string rest = await output.ReadToEndAsync(Ct).WaitAsync(TimeSpan.FromSeconds(60), Ct);
            await holder.WaitForExitAsync(Ct).WaitAsync(TimeSpan.FromSeconds(60), Ct);

            TestContext.Current.TestOutputHelper?.WriteLine($"abgeschottet: {sandboxed.Trim()} | ohne: {rest.Trim()}");
            Assert.Contains("lesen=nein", sandboxed);
            Assert.Contains("schreiben=nein", sandboxed);
            Assert.DoesNotContain("aitri-fremd", rest);
            Assert.Contains("wiederhergestellt", rest);
        }

        /// <summary>
        /// Mit <see cref="ProcessLimits.LowPriority"/> läuft er mit niedrigerer Priorität als ai.TRI (BELOW_NORMAL_PRIORITY_CLASS über das Job
        /// Object), abgeschottet wie offen. Gegenprobe: ohne läuft er – auch abgeschottet – mit normaler Priorität (bzw. der von ai.TRI, falls
        /// die schon niedriger ist), so kann eine Suche, auf die der Nutzer wartet, schneller lesen als der Index im Hintergrund.
        /// </summary>
        [Fact]
        public async Task Launcher_LowPriority_BelowNormal()
        {
            using var t = new TempDir();
            WinProcessLauncher launcher = Launcher(t);
            async Task<ProcessPriorityClass> PriorityAsync(ProcessLimits limits)
            {
                // „set /p“ wartet auf eine Zeile der Eingabe: der Prozess läuft, bis sie geschlossen wird
                using ILimitedProcess p = launcher.Start(Cmd, ["/d", "/c", "set", "/p", "x="], limits);
                ProcessPriorityClass priority;
                using (Process q = Process.GetProcessById(p.Id)) priority = q.PriorityClass;
                p.Input.Dispose();
                await p.WaitForExitAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);
                return priority;
            }
            ProcessPriorityClass own;
            using (Process self = Process.GetCurrentProcess()) own = self.PriorityClass;
            ProcessPriorityClass normal = own is ProcessPriorityClass.Idle or ProcessPriorityClass.BelowNormal ? own : ProcessPriorityClass.Normal;

            Assert.Equal(ProcessPriorityClass.BelowNormal, await PriorityAsync(new ProcessLimits(Memory, LowPriority: true)));
            Assert.Equal(ProcessPriorityClass.BelowNormal, await PriorityAsync(new ProcessLimits(Memory, Sandboxed: false, LowPriority: true)));
            Assert.Equal(normal, await PriorityAsync(new ProcessLimits(Memory)));
            Assert.Equal(normal, await PriorityAsync(new ProcessLimits(Memory, Sandboxed: false)));
        }

        /// <summary>Die Zeitgrenze (Wanduhr ab dem Start) beendet einen hängenden Prozess; wer rechtzeitig fertig ist, hat sie nicht erreicht.</summary>
        [Fact]
        public async Task MaxRunTime_KilledAndTimeLimitHit()
        {
            using var t = new TempDir();
            WinProcessLauncher launcher = Launcher(t);
            var sw = Stopwatch.StartNew();

            using ILimitedProcess p = launcher.Start(Cmd, ["/d", "/c", "set", "/p", "x="], new ProcessLimits(Memory, MaxRunTime: TimeSpan.FromSeconds(1)));
            int exit = await p.WaitForExitAsync(Ct).WaitAsync(TimeSpan.FromSeconds(20), Ct);

            sw.Stop();
            Assert.True(p.TimeLimitHit);
            Assert.False(p.MemoryLimitHit);
            Assert.NotEqual(0, exit);
            Assert.InRange(sw.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(10));

            using ILimitedProcess q = launcher.Start(Cmd, ["/d", "/c", "echo", "fertig"], new ProcessLimits(Memory, MaxRunTime: TimeSpan.FromSeconds(30)));
            q.Input.Dispose();
            Assert.Contains("fertig", await new StreamReader(q.Output).ReadToEndAsync(Ct));
            Assert.Equal(0, await q.WaitForExitAsync(Ct).WaitAsync(TimeSpan.FromSeconds(20), Ct));
            Assert.False(q.TimeLimitHit);
        }

        /// <summary>
        /// Der Arbeitsordner: neu, leer, <c>aitri-&lt;guid&gt;</c> im Temp-Ordner des Launchers. Was der abgeschottete Prozess darin anlegt
        /// (Unterordner, Dateien, auch schreibgeschützt), entfernt der Aufrufer vollständig.
        /// </summary>
        [Fact]
        public async Task WorkDir_LowLabel_RemovableByCaller()
        {
            using var t = new TempDir();
            WinProcessLauncher launcher = Launcher(t);

            string work = launcher.CreateWorkDir();

            Assert.Equal(t.P("temp"), Path.GetDirectoryName(work));
            Assert.Matches(new Regex("^aitri-[0-9a-f]{32}$"), Path.GetFileName(work));
            Assert.Empty(Directory.EnumerateFileSystemEntries(work));
            Assert.NotEqual(work, launcher.CreateWorkDir());

            (int exit, _) = await RunAsync(launcher, Cmd, new ProcessLimits(Memory, WorkDir: work), "/d", "/c",
                "mkdir", @"a\b", "&&", "echo", "x", ">", @"a\b\c.txt", "&&", "echo", "y", ">", "r.txt");
            Assert.Equal(0, exit);
            File.SetAttributes(Path.Combine(work, "r.txt"), FileAttributes.ReadOnly);   // so könnte es auch der Prozess hinterlassen

            Assert.True(WorkDirs.Delete(work));
            Assert.False(Directory.Exists(work));
        }

        /// <summary>
        /// Lässt sich die Abschottung nicht einrichten (hier ein nachgebauter Fehler je Schritt, wie bei einer Richtlinie oder fehlenden
        /// Rechten): <see cref="FsException"/> mit dem Grund, und es läuft nichts – auch nicht ohne Abschottung.
        /// </summary>
        [Theory]
        [InlineData("token")]
        [InlineData("integrity")]
        [InlineData("job")]
        [InlineData("create")]
        [InlineData("assign")]
        public async Task SandboxStartFails_FsException_NoUnsandboxedFallback(string step)
        {
            using var t = new TempDir();
            Directory.CreateDirectory(t.P("temp"));
            var launcher = new WinProcessLauncher(t.P("temp")) { SandboxFault = s => s == step ? 5 : 0 };   // 5: Zugriff verweigert
            string work = launcher.CreateWorkDir();
            string outside = t.P("ohne-abschottung.txt"), inside = Path.Combine(work, "gestartet.txt");

            var e = Assert.Throws<FsException>(() => launcher.Start(Cmd,
                ["/d", "/c", "echo", "x", ">", outside, "&", "echo", "x", ">", inside], new ProcessLimits(Memory, WorkDir: work)));

            Assert.Equal(Cmd, e.Path);
            Assert.False(string.IsNullOrWhiteSpace(e.Message));
            await Task.Delay(500, Ct);   // ein (falsch) gestarteter Prozess hätte die Dateien inzwischen angelegt
            Assert.False(File.Exists(outside));
            Assert.False(File.Exists(inside));
        }

        // ---------- Arbeitsordner ----------

        /// <summary>
        /// CreateWorkDir räumt liegengebliebene Arbeitsordner (<c>aitri-&lt;guid&gt;</c>, auch <c>aitri-ocr-&lt;guid&gt;</c>) auf, die älter als
        /// 24 h sind – nichts anderes: keine jüngeren, keine Dateien, keine Ordner mit anderem Namen (auch nicht <c>aitri-build…</c>). Was sich
        /// nicht löschen lässt, bleibt liegen, ohne dass CreateWorkDir scheitert.
        /// </summary>
        [Fact]
        public void CreateWorkDir_RemovesStaleWorkDirs_Only()
        {
            using var t = new TempDir();
            WinProcessLauncher launcher = Launcher(t);
            DateTime old = DateTime.UtcNow.AddHours(-25);
            string Dir(string name, bool stale, bool readOnly = false)
            {
                string d = t.P(Path.Combine("temp", name));
                Directory.CreateDirectory(Path.Combine(d, "unter"));
                File.WriteAllText(Path.Combine(d, "unter", "x.txt"), "x");
                File.WriteAllText(Path.Combine(d, "r.txt"), "r");
                // schreibgeschützt nur, wo es gelöscht werden soll (sonst scheiterte das Aufräumen des Tests)
                if (readOnly) File.SetAttributes(Path.Combine(d, "r.txt"), FileAttributes.ReadOnly);
                if (stale)
                {
                    Directory.SetCreationTimeUtc(d, old);
                    Directory.SetLastWriteTimeUtc(d, old);
                }
                return d;
            }
            string stale = Dir("aitri-" + Guid.NewGuid().ToString("N"), true, readOnly: true);
            string staleOcr = Dir("aitri-ocr-" + Guid.NewGuid().ToString("N"), true, readOnly: true);
            string fresh = Dir("aitri-" + Guid.NewGuid().ToString("N"), false);
            string build = Dir("aitri-build-stand3", true);
            string other = Dir("anders-" + Guid.NewGuid().ToString("N"), true);
            string file = t.P(Path.Combine("temp", "aitri-" + Guid.NewGuid().ToString("N")));
            File.WriteAllText(file, "eine Datei");
            File.SetLastWriteTimeUtc(file, old);
            File.SetCreationTimeUtc(file, old);
            string locked = Dir("aitri-" + Guid.NewGuid().ToString("N"), false);
            using var hold = new FileStream(Path.Combine(locked, "offen.txt"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            Directory.SetCreationTimeUtc(locked, old);
            Directory.SetLastWriteTimeUtc(locked, old);

            string work = launcher.CreateWorkDir();

            Assert.True(Directory.Exists(work));
            Assert.False(Directory.Exists(stale));
            Assert.False(Directory.Exists(staleOcr));
            Assert.True(Directory.Exists(fresh));
            Assert.True(File.Exists(Path.Combine(fresh, "unter", "x.txt")));
            Assert.True(Directory.Exists(build));
            Assert.True(File.Exists(Path.Combine(build, "r.txt")));
            Assert.True(Directory.Exists(other));
            Assert.True(File.Exists(file));
            Assert.True(File.Exists(Path.Combine(locked, "offen.txt")));   // gesperrt: bleibt, kein Fehler
        }
    }
}
