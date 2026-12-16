using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Xunit;

namespace Aitri.Platform.Windows.Tests
{
    public class ShellTests
    {
        readonly WinShell shell = new();

        [Fact]
        public void Recycle_FileIsGoneFromFolder()
        {
            using var t = new TempDir();
            // Landet im echten Papierkorb des Benutzers; der Name macht die Testdatei dort erkennbar.
            string f = t.P("aitri-test-" + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(f, "x");
            Assert.Empty(shell.Recycle(new[] { f }));
            Assert.False(File.Exists(f));
        }

        [Fact]
        public void Recycle_MissingFile_CountsAsDone()
        {
            using var t = new TempDir();
            Assert.Empty(shell.Recycle(new[] { t.P("aitri-test-" + Guid.NewGuid().ToString("N") + ".txt") }));
        }

        [Fact]
        public void Recycle_BlockWithLockedFile_ReportsOnlyThatFile_AndRetryIsHarmless()
        {
            using var t = new TempDir();
            string ok = t.P("aitri-test-" + Guid.NewGuid().ToString("N") + ".txt");
            string locked = t.P("locked-" + Guid.NewGuid().ToString("N") + ".txt");
            string missing = t.P("missing.txt");
            File.WriteAllText(ok, "x");
            using (var hold = new FileStream(locked, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                var block = new[] { ok, locked, missing };
                var failures = shell.Recycle(block);
                var f = Assert.Single(failures);
                Assert.Equal(locked, f.Path);
                Assert.Equal(FsError.InUse, f.Error);
                Assert.False(string.IsNullOrEmpty(f.Message));
                Assert.False(File.Exists(ok));
                Assert.True(File.Exists(locked));
                // Wiederholung des ganzen Blocks: das schon Erledigte macht keinen Fehler
                var again = Assert.Single(shell.Recycle(block));
                Assert.Equal(locked, again.Path);
            }
        }

        [Fact]
        public void Recycle_NotRecyclable_IsReportedAndLeftInPlace()
        {
            using var t = new TempDir();
            string dir = t.Path;
            while (Path.Combine(dir, "x").Length <= 270) dir = Path.Combine(dir, new string('d', 50));
            string file = Path.Combine(dir, "aitri-test-lang.txt");
            Directory.CreateDirectory(TempDir.Raw(dir));
            File.WriteAllText(TempDir.Raw(file), "x");
            var f = Assert.Single(shell.Recycle(new[] { file }));
            Assert.Equal(FsError.PathTooLong, f.Error);
            Assert.True(File.Exists(TempDir.Raw(file)));
        }

        [Theory]
        [InlineData(null, false, false)]
        [InlineData(0u, false, false)]
        [InlineData(1u, false, true)]
        [InlineData(null, true, true)]
        public void IsDisabled_FollowsNukeOnDeleteAndPolicy(uint? nuke, bool policy, bool expected)
            => Assert.Equal(expected, WinRecycleBin.IsDisabled(nuke, policy));
        // Mit eingestelltem Höchstwert (MB) zählt dieser, ohne Wert 5 % des Laufwerks; ohne beides wird verweigert.
        [Theory]
        [InlineData(0L, 1u, null, true)]
        [InlineData(1048576L, 1u, null, true)]
        [InlineData(1048577L, 1u, null, false)]
        [InlineData(100L, null, 2000L, true)]        // 5 % von 2000 = 100: genau passend
        [InlineData(101L, null, 2000L, false)]       // darüber: verweigern
        [InlineData(long.MaxValue, null, 2000L, false)]
        [InlineData(0L, null, null, false)]          // Laufwerksgröße unbekannt: verweigern, nicht durchlassen
        [InlineData(0L, null, 0L, false)]
        public void FitsBin_UsesConfiguredOrFivePercentCapacity(long size, uint? maxMb, long? volumeTotal, bool expected)
            => Assert.Equal(expected, WinRecycleBin.FitsBin(size, WinRecycleBin.CapacityBytes(maxMb, volumeTotal)));

        [Theory]
        [InlineData(@"\?\Volume{12345678-1234-1234-1234-123456789abc}\", "{12345678-1234-1234-1234-123456789abc}")]
        [InlineData(null, null)]
        [InlineData("", null)]
        [InlineData(@"\?\Volume\", null)]
        [InlineData("{}", null)]
        public void ParseVolumeGuid_UnresolvableName_IsNull(string? name, string? expected)
            => Assert.Equal(expected, WinRecycleBin.ParseVolumeGuid(name));

        [Fact]
        public void CanRecycle_LocalFile_True()
        {
            using var t = new TempDir();
            Assert.True(shell.CanRecycle(t.P("a.txt")));
        }

        [Fact]
        public void CanRecycle_LongPath_False()
        {
            Assert.False(shell.CanRecycle(Path.Combine(Path.GetTempPath(), new string('a', 300))));
        }

        [Fact]
        public void CanRecycle_UncPath_False()
        {
            Assert.False(shell.CanRecycle(@"\\server\share\a.txt"));
        }

        [Fact]
        public void WhoLocks_FileOpenedByTest_ContainsCurrentProcessName()
        {
            using var t = new TempDir();
            string f = t.P("locked.txt");
            using var fs = new FileStream(f, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            string me = Process.GetCurrentProcess().ProcessName;
            var names = shell.WhoLocks(f);
            Assert.Contains(names, n => n.Contains(me, StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void WhoLocks_FreeFile_Empty()
        {
            using var t = new TempDir();
            string f = t.P("free.txt");
            File.WriteAllText(f, "x");
            Assert.Empty(shell.WhoLocks(f));
        }

        [Fact]
        public void IconPng_TxtExtension_IsPng()
        {
            using var t = new TempDir();
            string f = t.P("a.txt");
            File.WriteAllText(f, "x");
            byte[]? png = shell.IconPng(f, false, 32);
            Assert.NotNull(png);
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png!.Take(4).ToArray());
        }

        [Fact]
        public void IconPng_Directory_IsPng_AndSecondCallIsCached()
        {
            using var t = new TempDir();
            byte[]? a = shell.IconPng(t.Path, true, 16);
            Assert.NotNull(a);
            Assert.Same(a, shell.IconPng(t.Path, true, 16));
        }

        [Fact]
        public void IconPng_MissingPath_Null()
        {
            using var t = new TempDir();
            Assert.Null(shell.IconPng(t.P("nope.txt"), false, 32));
        }

        [Fact]
        public void PngEncoder_ProducesValidHeaderAndEnd()
        {
            byte[] png = PngEncoder.Encode(2, 1, new byte[] { 255, 0, 0, 255, 0, 255, 0, 128 });
            Assert.Equal(new byte[] { 0, 0, 0, 2, 0, 0, 0, 1, 8, 6 }, png.Skip(16).Take(10).ToArray());   // IHDR: Breite 2, Höhe 1, 8 Bit, RGBA
            Assert.Equal(new byte[] { 0xAE, 0x42, 0x60, 0x82 }, png.TakeLast(4).ToArray());              // CRC von IEND
        }

        [Fact]
        public void Watch_CreateFile_RaisesCreatedWithin1s()
        {
            using var t = new TempDir();
            using var w = shell.Watch(t.Path);
            using var got = new ManualResetEventSlim();
            var seen = new List<DirChange>();
            w.Changed += list => { lock (seen) seen.AddRange(list); if (list.Any(c => c.Kind == DirChangeKind.Created && c.Name == "neu.txt")) got.Set(); };
            File.WriteAllText(t.P("neu.txt"), "x");
            Assert.True(got.Wait(1000, TestContext.Current.CancellationToken), "kein Created-Ereignis");
        }

        [Fact]
        public void Watch_Rename_ReportsOldName()
        {
            using var t = new TempDir();
            File.WriteAllText(t.P("alt.txt"), "x");
            using var w = shell.Watch(t.Path);
            using var got = new ManualResetEventSlim();
            DirChange? rename = null;
            w.Changed += list => { var r = list.FirstOrDefault(c => c.Kind == DirChangeKind.Renamed); if (r != null) { rename = r; got.Set(); } };
            File.Move(t.P("alt.txt"), t.P("neu.txt"));
            Assert.True(got.Wait(1000, TestContext.Current.CancellationToken));
            Assert.Equal("neu.txt", rename!.Name);
            Assert.Equal("alt.txt", rename.OldName);
        }

        [Fact]
        public void Watch_ManyChanges_AreBatched()
        {
            using var t = new TempDir();
            using var w = shell.Watch(t.Path);
            int calls = 0, created = 0;
            w.Changed += list => { Interlocked.Increment(ref calls); Interlocked.Add(ref created, list.Count(c => c.Kind == DirChangeKind.Created)); };
            for (int i = 0; i < 100; i++) File.WriteAllText(t.P("f" + i + ".txt"), "x");
            Thread.Sleep(1000);   // alles ausliefern lassen
            Assert.InRange(calls, 1, 10);
            Assert.Equal(100, created);
        }

        [Fact]
        public void Watch_AfterDispose_RaisesNothing()
        {
            using var t = new TempDir();
            var w = shell.Watch(t.Path);
            int calls = 0;
            w.Changed += _ => Interlocked.Increment(ref calls);
            w.Dispose();
            File.WriteAllText(t.P("x.txt"), "x");
            Thread.Sleep(500);
            Assert.Equal(0, calls);
        }

        /// <summary>Überwachung samt Unterordnern (Suchindex): Änderungen tief unten kommen mit dem Pfad relativ zum Ordner, mit Trennzeichen.</summary>
        [Fact]
        public void WatchTree_Windows_ReportsNestedRelativeNames()
        {
            using var t = new TempDir();
            Directory.CreateDirectory(t.P(Path.Combine("A", "B")));
            File.WriteAllText(t.P(Path.Combine("A", "alt.txt")), "x");
            using var w = shell.WatchTree(t.Path);
            var seen = new List<DirChange>();
            using var created = new ManualResetEventSlim();
            using var renamed = new ManualResetEventSlim();
            w.Changed += list =>
            {
                lock (seen) seen.AddRange(list);
                if (list.Any(c => c.Kind == DirChangeKind.Created && c.Name == Path.Combine("A", "B", "neu.pdf"))) created.Set();
                if (list.Any(c => c.Kind == DirChangeKind.Renamed && c.Name == Path.Combine("A", "neu.txt"))) renamed.Set();
            };
            File.WriteAllText(t.P(Path.Combine("A", "B", "neu.pdf")), "x");
            File.Move(t.P(Path.Combine("A", "alt.txt")), t.P(Path.Combine("A", "neu.txt")));

            Assert.True(created.Wait(2000, TestContext.Current.CancellationToken), "kein Created für A\\B\\neu.pdf: " + Describe(seen));
            Assert.True(renamed.Wait(2000, TestContext.Current.CancellationToken), "kein Renamed für A\\neu.txt: " + Describe(seen));
            lock (seen) Assert.Equal(Path.Combine("A", "alt.txt"), seen.First(c => c.Kind == DirChangeKind.Renamed).OldName);

            // der einfache Watch bleibt bei einem Ordner
            using var flat = shell.Watch(t.Path);
            int nested = 0;
            flat.Changed += list => Interlocked.Add(ref nested, list.Count(c => c.Name.Contains(Path.DirectorySeparatorChar)));
            File.WriteAllText(t.P(Path.Combine("A", "B", "zwei.pdf")), "x");
            Thread.Sleep(500);
            Assert.Equal(0, nested);
        }

        static string Describe(List<DirChange> seen)
        {
            lock (seen) return string.Join("; ", seen.Select(c => c.Kind + " " + c.Name));
        }

        [Fact]
        public void Watch_MissingFolder_ThrowsNotFound()
        {
            using var t = new TempDir();
            var ex = Assert.Throws<FsException>(() => shell.Watch(t.P("gibt-es-nicht")));
            Assert.Equal(FsError.NotFound, ex.Error);
        }

        /// <summary>
        /// Gefährlich ist, was die Liste des Kerns nennt (auch Typen von macOS, die Windows nicht kennt) oder Windows selbst dafür hält
        /// (AssocIsDangerous, z. B. .inf); ein Name ohne Endung und harmlose Typen nicht. Es zählt die Endung wie bei Windows.
        /// </summary>
        [Theory]
        [InlineData("programm.exe", true)]
        [InlineData("Skript.PS1", true)]
        [InlineData("Rechner.app", true)]
        [InlineData("start.command", true)]
        [InlineData("treiber.inf", true)]
        [InlineData("verknuepfung.scf", true)]
        [InlineData("programm.exe.", true)]
        [InlineData("rechnung.pdf", false)]
        [InlineData("notiz.txt", false)]
        [InlineData("brief.docx", false)]
        [InlineData("liesmich", false)]
        [InlineData("programm.exe.txt", false)]
        public void IsDangerousType_CoreListAndWindows(string name, bool dangerous)
            => Assert.Equal(dangerous, shell.IsDangerousType(Path.Combine(Path.GetTempPath(), "ordner.exe", name)));

        static readonly string Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        static readonly string WinPs = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        static string Q(string s) => "\"" + s + "\"";

        [Fact]
        public void BuildTerminalStart_WithWindowsTerminal_UsesWtAndCmdK()
        {
            var psi = WinShell.BuildTerminalStart("dir /b & echo \"x\"; pause", @"C:\Work Dir", @"C:\wt.exe");
            Assert.Equal(@"C:\wt.exe", psi.FileName);
            Assert.Equal("-d . " + Q(Cmd) + " /k \"dir /b & echo \\\"x\\\"\\; pause\"", psi.Arguments);
            Assert.Equal(@"C:\Work Dir", psi.WorkingDirectory);
            Assert.False(psi.UseShellExecute);
        }

        [Fact]
        public void BuildTerminalStart_WithoutWindowsTerminal_UsesCmdK()
        {
            var psi = WinShell.BuildTerminalStart("dir \"a b\"", @"C:\Work", null);
            Assert.Equal(Cmd, psi.FileName);
            Assert.Equal("/k \"dir \"a b\"\"", psi.Arguments);
            Assert.Equal(@"C:\Work", psi.WorkingDirectory);
        }

        /// <summary>„Terminal hier“ ohne Befehl und ohne Windows Terminal: PowerShell, die offen bleibt (Festlegung 6), im Ordner.</summary>
        [Fact]
        public void TerminalStart_NoCommandNoWt_PowerShellNoExit()
        {
            foreach (string? command in new[] { null, "", " " })
            {
                var psi = WinShell.BuildTerminalStart(command, @"C:\Work Dir", null);
                Assert.Equal(WinPs, psi.FileName);
                Assert.Equal("-NoExit", psi.Arguments);
                Assert.Equal(@"C:\Work Dir", psi.WorkingDirectory);
                Assert.False(psi.UseShellExecute);   // direkt gestartet: eigene Konsole, Umgebung über den Prozess
            }
            // mit Windows Terminal: nur der Ordner (als Arbeitsordner; das Profil des Terminals entscheidet)
            Assert.Equal("-d .", WinShell.BuildTerminalStart(" ", @"C:\Work", @"C:\wt.exe").Arguments);
        }

        /// <summary>Mit Befehl (Befehlszeile) bleibt es bei cmd /k – mit und ohne Windows Terminal.</summary>
        [Fact]
        public void TerminalStart_WithCommand_CmdK_Unchanged()
        {
            var psi = WinShell.BuildTerminalStart("dir /b", @"C:\Work", null);
            Assert.Equal(Cmd, psi.FileName);
            Assert.Equal("/k \"dir /b\"", psi.Arguments);
            Assert.Equal(@"C:\Work", psi.WorkingDirectory);
            Assert.Equal("-d . " + Q(Cmd) + " /k \"dir /b\"", WinShell.BuildTerminalStart("dir /b", @"C:\Work", @"C:\wt.exe").Arguments);
        }

        static string Decoded(string args)
        {
            string b64 = args[(args.IndexOf("-EncodedCommand ", StringComparison.Ordinal) + "-EncodedCommand ".Length)..];
            return System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(b64));
        }

        /// <summary>Gewählte Shell ohne Windows Terminal: eigene Konsole; nur was nötig ist, steht im Aufruf.</summary>
        [Fact]
        public void TerminalStart_ChosenShell_OwnConsole()
        {
            var ps = WinShell.BuildTerminalStart(null, @"C:\Work", null, new TerminalOptions(TerminalShell.WindowsPowerShell, false));
            Assert.Equal(WinPs, ps.FileName);
            Assert.Equal("-NoExit", ps.Arguments);
            Assert.Equal(@"C:\Work", ps.WorkingDirectory);
            Assert.Equal("", ps.Verb);

            var pwsh = WinShell.BuildTerminalStart(null, @"C:\Work", null, new TerminalOptions(TerminalShell.PowerShell, false) { ExtraArgs = " -NoLogo " },
                @"C:\Program Files\PowerShell\7\pwsh.exe");
            Assert.Equal(@"C:\Program Files\PowerShell\7\pwsh.exe", pwsh.FileName);
            Assert.Equal("-NoLogo -NoExit", pwsh.Arguments);

            var cmd = WinShell.BuildTerminalStart(null, @"C:\Work", null, new TerminalOptions(TerminalShell.Cmd, false));
            Assert.Equal(Cmd, cmd.FileName);
            Assert.Equal("", cmd.Arguments);

            var bash = WinShell.BuildTerminalStart(null, @"C:\Work", null, new TerminalOptions(TerminalShell.GitBash, false), bashPath: @"C:\Program Files\Git\bin\bash.exe");
            Assert.Equal(@"C:\Program Files\Git\bin\bash.exe", bash.FileName);
            Assert.Equal("-c \"export CHERE_INVOKING=1; exec bash --login -i\"", bash.Arguments);
        }

        /// <summary>AITRI_OTHER: ohne Administrator über die Umgebung des Prozesses (nie in der Befehlszeile), bei jeder Shell und im Windows Terminal.</summary>
        [Fact]
        public void TerminalStart_OtherDir_InEnvironment()
        {
            string other = @"D:\Ziel's Ordner";
            foreach (TerminalShell shell in Enum.GetValues<TerminalShell>())
                foreach (string? wt in new[] { null, @"C:\wt.exe" })
                {
                    var psi = WinShell.BuildTerminalStart("dir", @"C:\Work", wt, new TerminalOptions(shell, wt != null) { OtherDir = other },
                        @"C:\pwsh.exe", @"C:\bash.exe");
                    Assert.False(psi.UseShellExecute);
                    Assert.Equal(other, psi.Environment["AITRI_OTHER"]);
                    Assert.DoesNotContain("Ziel", psi.Arguments);
                }
            // ohne anderen Ordner: auch keiner aus der eigenen Umgebung
            Assert.False(WinShell.BuildTerminalStart(null, @"C:\Work", null).Environment.ContainsKey("AITRI_OTHER"));
        }

        /// <summary>Als Administrator: „runas“, und den Ordner und AITRI_OTHER setzt die Shell selbst (runas übergibt weder Umgebung noch verlässlich den Arbeitsordner).</summary>
        [Fact]
        public void TerminalStart_Admin_RunasAndOwnLocation()
        {
            string other = @"D:\Ziel's Ordner";
            var ps = WinShell.BuildTerminalStart(null, @"\\server\share\Akten", null, new TerminalOptions(TerminalShell.WindowsPowerShell, false, Admin: true) { OtherDir = other });
            Assert.Equal("runas", ps.Verb);
            Assert.True(ps.UseShellExecute);
            Assert.Equal(Environment.SystemDirectory, ps.WorkingDirectory);
            Assert.Equal("$env:AITRI_OTHER = 'D:\\Ziel''s Ordner'\nSet-Location -LiteralPath '\\\\server\\share\\Akten'", Decoded(ps.Arguments));

            var cmd = WinShell.BuildTerminalStart(null, @"C:\Work Dir", null, new TerminalOptions(TerminalShell.Cmd, false, Admin: true) { OtherDir = other });
            Assert.Equal("runas", cmd.Verb);
            Assert.Equal("/k \"set AITRI_OTHER=D:\\Ziel's^ Ordner&pushd C:\\Work^ Dir\"", cmd.Arguments);

            var bash = WinShell.BuildTerminalStart(null, @"C:\Work", null, new TerminalOptions(TerminalShell.GitBash, false, Admin: true) { OtherDir = other }, bashPath: @"C:\bash.exe");
            Assert.Contains("export AITRI_OTHER='D:\\Ziel'\\''s Ordner'; cd 'C:\\Work'", bash.Arguments);

            // Automatisch ohne Windows Terminal: Windows PowerShell mit eigenem Ordnerwechsel
            var auto = WinShell.BuildTerminalStart(null, @"C:\Work", null, new TerminalOptions(Admin: true));
            Assert.Equal(WinPs, auto.FileName);
            Assert.Equal("Set-Location -LiteralPath 'C:\\Work'", Decoded(auto.Arguments));

            // im Windows Terminal: der Ordner mit -d
            var wt = WinShell.BuildTerminalStart(null, @"C:\Work", @"C:\wt.exe", new TerminalOptions(Admin: true));
            Assert.Equal(@"C:\wt.exe", wt.FileName);
            Assert.Equal("runas", wt.Verb);
            Assert.Equal("-d \"C:\\Work\"", wt.Arguments);
            // ';' im Pfad: als Administrator ohne Windows Terminal
            Assert.Equal(WinPs, WinShell.BuildTerminalStart(null, @"C:\a;b", @"C:\wt.exe", new TerminalOptions(Admin: true)).FileName);
        }

        /// <summary>cmd kennt Netzwerkpfade nicht als Ordner: pushd (verbindet einen freien Buchstaben) – mit ^ geschützt, nicht in Anführungszeichen.</summary>
        [Fact]
        public void TerminalStart_Cmd_UncPushd()
        {
            Assert.Equal("/k \"pushd \\\\server\\share\\a^&b\"",
                WinShell.BuildTerminalStart(null, @"\\server\share\a&b", null, new TerminalOptions(TerminalShell.Cmd, false)).Arguments);
            Assert.Equal("-d . " + Q(Cmd) + " /k \"pushd \\\\server\\share&dir\"",
                WinShell.BuildTerminalStart("dir", @"\\server\share", @"C:\wt.exe").Arguments);
        }

        [Theory]
        [InlineData("a&b", "a^&b")]
        [InlineData("a b", "a^ b")]
        [InlineData("x^y", "x^^y")]
        [InlineData("%USERNAME%", "%^USERNAME%")]
        [InlineData("a%%b", "a%^%^b")]
        [InlineData("a%&b", "a%^&b")]
        [InlineData("100%", "100%")]
        [InlineData("(1)!;,=@", "^(1^)^!^;^,^=^@")]
        public void CmdEscape_EverySpecialCharacter(string raw, string escaped) => Assert.Equal(escaped, WinShell.CmdEscape(raw));

        [Fact]
        public void PsLiteral_AllSingleQuotes() => Assert.Equal("'a''b\u2019\u2019c\u2018\u2018'", WinShell.PsLiteral("a'b\u2019c\u2018"));

        /// <summary>Im Windows Terminal: Profil (-p), Ordner (-d), dann die Shell mit vollem Pfad; ';' geschützt (wt trennt dort Befehle).</summary>
        [Fact]
        public void TerminalStart_WindowsTerminal_ProfileAndShell()
        {
            var ps = WinShell.BuildTerminalStart(null, @"C:\Work", @"C:\wt.exe", new TerminalOptions(TerminalShell.WindowsPowerShell) { Profile = " Mein Profil " });
            Assert.Equal("-p \"Mein Profil\" -d . " + Q(WinPs) + " -NoExit", ps.Arguments);

            var pwsh = WinShell.BuildTerminalStart(null, @"C:\Work", @"C:\wt.exe", new TerminalOptions(TerminalShell.PowerShell), @"C:\Program Files\PowerShell\7\pwsh.exe");
            Assert.Equal("-d . \"C:\\Program Files\\PowerShell\\7\\pwsh.exe\" -NoExit", pwsh.Arguments);

            var cmd = WinShell.BuildTerminalStart("echo a; echo b", @"C:\Work", @"C:\wt.exe", new TerminalOptions(TerminalShell.Cmd));
            Assert.Equal("-d . " + Q(Cmd) + " /k \"echo a\\; echo b\"", cmd.Arguments);

            // Automatisch mit Profil: nur Profil und Ordner; ';' im Profilnamen geschützt
            Assert.Equal("-p \"Dev\" -d .", WinShell.BuildTerminalStart(null, @"C:\Work", @"C:\wt.exe", new TerminalOptions { Profile = "Dev" }).Arguments);
            Assert.Equal("-p \"a\\; b\" -d .", WinShell.BuildTerminalStart(null, @"C:\Work", @"C:\wt.exe", new TerminalOptions { Profile = "a; b" }).Arguments);
        }

        [Theory]
        [InlineData("7.5.4 SHA: 1234abcd", "7.5.4")]
        [InlineData("7.6.0-preview.4+abc", "7.6.0-preview.4")]
        public void TerminalVersion_Trimmed(string raw, string expected)
            => Assert.Equal(expected, raw.Trim().Split(' ')[0].Split('+')[0]);

        [Fact]
        public void Shell_HasPropertiesAndSystemMenu()
        {
            IShell s = shell;
            Assert.True(s.CanShowProperties);
            Assert.True(s.HasSystemContextMenu);
        }

        [Fact]
        public void BuildTerminalStart_DriveRoot_KeepsClosingQuote()
        {
            Assert.Equal("\"C:\\\\\"", WinShell.Quote(@"C:\"));
            Assert.Equal(@"""C:\Dir\\""", WinShell.Quote(@"C:\Dir\"));
            Assert.Equal("\"a\\\\\\\"b\"", WinShell.Quote("a\\\"b"));
            Assert.Equal("-d \"C:\\\\\"", WinShell.BuildTerminalStart(null, @"C:\", @"C:\wt.exe", new TerminalOptions(Admin: true)).Arguments);
        }

        // %1 wird durch den Pfad in Anführungszeichen ersetzt (auch mehrfach, auch wenn es schon in Anführungszeichen steht); ohne %1 angehängt
        [Theory]
        [InlineData("%1", @"C:\a b\x.pdf", "\"C:\\a b\\x.pdf\"")]
        [InlineData("/view %1 /nosplash", @"C:\a b\x.pdf", "/view \"C:\\a b\\x.pdf\" /nosplash")]
        [InlineData("\"%1\" -n", @"C:\a b\x.pdf", "\"C:\\a b\\x.pdf\" -n")]
        [InlineData("-a %1 -b %1", @"C:\x.txt", "-a \"C:\\x.txt\" -b \"C:\\x.txt\"")]
        [InlineData("-n", @"C:\a b\x.pdf", "-n \"C:\\a b\\x.pdf\"")]
        [InlineData("-n ", @"C:\x.pdf", "-n \"C:\\x.pdf\"")]
        [InlineData("", @"C:\a b\x.pdf", "\"C:\\a b\\x.pdf\"")]
        [InlineData("%1", @"C:\Ordner\", "\"C:\\Ordner\\\\\"")]
        public void OpenWith_ArgumentBuilding(string arguments, string path, string expected)
            => Assert.Equal(expected, WinShell.BuildArguments(arguments, path));

        [Fact]
        public void OpenWith_Start_RunsProgramDirectly_InWorkingDir()
        {
            var psi = WinShell.BuildOpenWith(@"C:\Programme\Betrachter\view.exe", "-r %1", @"C:\a b\x.pdf", @"C:\a b");
            Assert.Equal(@"C:\Programme\Betrachter\view.exe", psi.FileName);
            Assert.Equal("-r \"C:\\a b\\x.pdf\"", psi.Arguments);
            Assert.Equal(@"C:\a b", psi.WorkingDirectory);
            Assert.False(psi.UseShellExecute);    // kein Umweg über die Shell, kein zusätzliches Fenster
            Assert.False(psi.CreateNoWindow);     // das Programm selbst bleibt sichtbar
            // nur ein Name ohne Ordner: die Shell sucht das Programm (auch unter "App Paths")
            Assert.True(WinShell.BuildOpenWith("notepad.exe", "", @"C:\x.txt", @"C:\").UseShellExecute);
        }

        // umschließende Anführungszeichen (z. B. aus einer Befehlszeile kopiert) gehören nicht zum Programmpfad
        [Theory]
        [InlineData("\"C:\\Programme\\Betrachter\\view.exe\"", @"C:\Programme\Betrachter\view.exe", false)]
        [InlineData(" \"C:\\Programme\\Betrachter\\view.exe\" ", @"C:\Programme\Betrachter\view.exe", false)]
        [InlineData("C:\\Programme\\Betrachter\\view.exe ", @"C:\Programme\Betrachter\view.exe", false)]
        [InlineData("\"notepad.exe\"", "notepad.exe", true)]
        public void OpenWith_QuotedProgramPath_QuotesRemoved(string program, string fileName, bool viaShell)
        {
            var psi = WinShell.BuildOpenWith(program, "%1", @"C:\x.txt", @"C:\");
            Assert.Equal(fileName, psi.FileName);
            Assert.Equal(viaShell, psi.UseShellExecute);
            Assert.Equal("\"C:\\x.txt\"", psi.Arguments);
        }

        [Fact]
        public void Watch_SlowHandler_NeverOverlaps_AndKeepsOrder()
        {
            using var t = new TempDir();
            using var w = shell.Watch(t.Path);
            int running = 0, maxRunning = 0;
            var order = new List<string>();
            w.Changed += list =>
            {
                int r = Interlocked.Increment(ref running);
                lock (order) { maxRunning = Math.Max(maxRunning, r); order.AddRange(list.Where(c => c.Kind == DirChangeKind.Created).Select(c => c.Name)); }
                Thread.Sleep(350);   // länger als der Takt
                Interlocked.Decrement(ref running);
            };
            for (int i = 0; i < 10; i++) { File.WriteAllText(t.P("f" + i + ".txt"), "x"); Thread.Sleep(120); }
            Thread.Sleep(1500);
            lock (order)
            {
                Assert.Equal(1, maxRunning);
                Assert.Equal(Enumerable.Range(0, 10).Select(i => "f" + i + ".txt"), order);
            }
        }

        [Fact]
        public void Watch_HandlerThrows_LaterHandlersAndBatchesStillArrive()
        {
            using var t = new TempDir();
            using var w = shell.Watch(t.Path);
            int good = 0;
            w.Changed += _ => throw new InvalidOperationException("Abonnent kaputt");
            w.Changed += _ => Interlocked.Increment(ref good);
            File.WriteAllText(t.P("a.txt"), "x");
            Thread.Sleep(700);
            File.WriteAllText(t.P("b.txt"), "x");
            Thread.Sleep(700);
            Assert.True(good >= 2, "gut=" + good);
        }

        [Fact]
        public void Watch_DisposedInsideHandler_NoFurtherDelivery()
        {
            using var t = new TempDir();
            var w = shell.Watch(t.Path);
            int later = 0;
            w.Changed += _ => w.Dispose();
            w.Changed += _ => Interlocked.Increment(ref later);
            File.WriteAllText(t.P("a.txt"), "x");
            Thread.Sleep(600);
            File.WriteAllText(t.P("b.txt"), "x");
            Thread.Sleep(600);
            Assert.Equal(0, later);
        }
    }
}
