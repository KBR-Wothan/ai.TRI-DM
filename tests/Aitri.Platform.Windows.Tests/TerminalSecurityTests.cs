using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Xunit;

namespace Aitri.Platform.Windows.Tests
{
    /// <summary>
    /// „In Terminal öffnen“: Ordnernamen aus dem Dateisystem werden nie als Befehl ausgeführt – weder von wt.exe (Unterbefehle an „;“)
    /// noch von cmd (&amp;, |, %, ^ …), PowerShell (auch typografische Hochkommas) oder bash. Die Aufrufe werden hier so zerlegt, wie es
    /// wt, cmd, PowerShell und bash tun, und mit dem erwarteten Ergebnis verglichen; gestartet wird dabei nichts.
    /// </summary>
    public class TerminalSecurityTests
    {
        const string Wt = @"C:\wt\wt.exe";
        const string Pwsh = @"C:\Program Files\PowerShell\7\pwsh.exe";
        const string Bash = @"C:\Program Files\Git\bin\bash.exe";
        static readonly string CmdExe = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        static readonly string PowerShellExe = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

        public static readonly TheoryData<string> Names = new()
        {
            "x&calc", "Fotos; calc", ";calc", "a|b", "a^b", "100%", "%USERNAME%", "a%PATH%b%", "a!b!c", "it's", "x\u2019;calc;\u2019",
            "(x) & (y)", "a`b", "$(calc)", "${env:x}", "a b  c", "-x", "a,b=c", "@echo",
        };

        static IEnumerable<string> Dirs(string name) => new[] { @"C:\T\" + name, @"C:\T\" + name + @"\", @"\\server\share\" + name };

        [Theory]
        [MemberData(nameof(Names))]
        public void FolderNames_NeverParsedAsCommand(string name)
        {
            string other = @"D:\O\" + name;
            foreach (string dir in Dirs(name))
                foreach (TerminalShell shell in Enum.GetValues<TerminalShell>())
                    foreach (string? wt in new[] { null, Wt })
                        foreach (bool admin in new[] { false, true })
                            foreach (string? command in admin ? new string?[] { null } : new string?[] { null, "dir \"a b\" & echo x" })
                                Verify(dir, other, shell, wt, admin, command);
        }

        static void Verify(string dir, string other, TerminalShell shell, string? wt, bool admin, string? command)
        {
            // die Anführungszeichen eines Befehls setzt wt beim Zusammensetzen für bash nicht wieder (Sache des Nutzers, hier nicht geprüft)
            if (shell == TerminalShell.GitBash && wt != null && command != null) command = "echo x";
            string ctx = $"[{dir} | {shell} | wt={wt != null} | admin={admin} | {command}]";
            var options = new TerminalOptions(shell, wt != null, admin) { OtherDir = other };
            ProcessStartInfo psi = WinShell.BuildTerminalStart(command, dir, wt, options, Pwsh, Bash);
            Check(Path.IsPathFullyQualified(psi.FileName), ctx, "Programm ohne vollen Pfad: " + psi.FileName);

            if (admin)
            {
                Check(psi.UseShellExecute && psi.Verb == "runas", ctx, "als Administrator über runas");
                Check(psi.WorkingDirectory == Environment.SystemDirectory, ctx, "erhöht gilt der Arbeitsordner nicht: Systemordner");
            }
            else
            {
                Check(!psi.UseShellExecute, ctx, "ohne Shell gestartet (Umgebung, kein Suchpfad)");
                Check(psi.WorkingDirectory == dir, ctx, "Ordner als Arbeitsordner: " + psi.WorkingDirectory);
                Check(psi.Environment.TryGetValue("AITRI_OTHER", out string? env) && env == other, ctx, "AITRI_OTHER über die Umgebung");
                Check(!psi.Arguments.Contains(other, StringComparison.Ordinal), ctx, "anderer Ordner nie in der Befehlszeile: " + psi.Arguments);
            }

            string shellLine;   // was die Shell als Befehlszeile bekommt
            bool viaWt = psi.FileName == Wt;
            if (wt != null && admin && (dir.Contains(';') || other.Contains(';')))
                Check(!viaWt, ctx, "erhöht mit ';' im Pfad nicht über wt");
            if (viaWt)
            {
                var call = ParseWt(psi.Arguments, ctx);
                Check(call.Dir == (admin ? dir : "."), ctx, "wt -d: " + call.Dir);
                if (call.Commandline.Length == 0)
                {
                    Check(shell == TerminalShell.Auto && command == null, ctx, "Profil des Terminals nur bei Automatisch ohne Befehl");
                    return;
                }
                Check(Path.IsPathFullyQualified(call.Commandline[0]), ctx, "Shell im Terminal ohne vollen Pfad: " + call.Commandline[0]);
                shellLine = Rejoin(call.Commandline);
            }
            else
            {
                Check(wt == null || (admin && (dir.Contains(';') || other.Contains(';'))), ctx, "Windows Terminal gewählt, aber nicht benutzt");
                shellLine = Quote(psi.FileName) + " " + psi.Arguments;
            }

            string exe = Argv(shellLine)[0];
            bool unc = dir.StartsWith(@"\\", StringComparison.Ordinal);
            // Automatisch ohne Windows Terminal: ohne Befehl PowerShell, mit Befehl cmd; im Terminal mit Befehl cmd
            switch (Path.GetFileName(exe).ToLowerInvariant())
            {
                case "cmd.exe":
                    {
                        Check(exe.Equals(CmdExe, StringComparison.OrdinalIgnoreCase), ctx, "cmd aus dem Systemordner: " + exe);
                        var expected = new List<string>();
                        if (admin) expected.Add("set AITRI_OTHER=" + other);
                        if (admin || unc) expected.Add("pushd " + dir);
                        if (command != null) expected.AddRange(new[] { "dir \"a b\" ", " echo x" });
                        var actual = CmdCommands(shellLine, ctx);
                        Check(actual.SequenceEqual(expected), ctx, "cmd führt aus: " + string.Join(" ¦ ", actual) + " – erwartet: " + string.Join(" ¦ ", expected));
                        break;
                    }
                case "powershell.exe":
                case "pwsh.exe":
                    {
                        Check(exe == (shell == TerminalShell.PowerShell ? Pwsh : PowerShellExe), ctx, "PowerShell mit vollem Pfad: " + exe);
                        var lines = PowerShellLines(shellLine);
                        var expected = new List<string>();
                        if (admin) expected.Add("$env:AITRI_OTHER = " + other);
                        if (admin) expected.Add("Set-Location -LiteralPath " + dir);
                        if (command != null) expected.Add(command);
                        Check(lines.SequenceEqual(expected), ctx, "PowerShell führt aus: " + string.Join(" ¦ ", lines));
                        break;
                    }
                case "bash.exe":
                    {
                        Check(exe == Bash, ctx, "bash mit vollem Pfad: " + exe);
                        var parts = BashParts(shellLine, ctx);
                        var expected = new List<string> { "export CHERE_INVOKING=1" };
                        if (admin) { expected.Add("export AITRI_OTHER=" + other); expected.Add("cd " + dir); }
                        if (command != null) expected.Add(command);
                        expected.Add("exec bash --login -i");
                        Check(parts.SequenceEqual(expected), ctx, "bash führt aus: " + string.Join(" ¦ ", parts));
                        break;
                    }
                default:
                    Check(false, ctx, "unerwartete Shell " + exe);
                    break;
            }
        }

        static void Check(bool ok, string ctx, string what)
        {
            if (!ok) Assert.Fail(ctx + " " + what);
        }

        // ---- Windows Terminal: Argumente wie CommandLineToArgvW, Unterbefehle an jedem nicht mit '\' geschützten ';' ----

        sealed record WtCall(string? Profile, string Dir, string[] Commandline);

        static WtCall ParseWt(string args, string ctx)
        {
            var argv = Argv("wt.exe " + args).Skip(1).ToArray();
            foreach (string a in argv)
                for (int i = a.IndexOf(';'); i >= 0; i = a.IndexOf(';', i + 1))
                    Check(i > 0 && a[i - 1] == '\\', ctx, "wt trennt hier einen weiteren Befehl ab: " + a);
            argv = argv.Select(a => a.Replace("\\;", ";")).ToArray();
            string? profile = null, dir = null;
            int k = 0;
            while (k < argv.Length && argv[k].StartsWith('-'))
            {
                Check(k + 1 < argv.Length, ctx, "wt-Option ohne Wert");
                if (argv[k] == "-p") profile = argv[k + 1];
                else if (argv[k] == "-d") dir = argv[k + 1];
                else Check(false, ctx, "unbekannte wt-Option " + argv[k]);
                k += 2;
            }
            Check(dir != null, ctx, "wt ohne -d");
            return new WtCall(profile, dir!, argv[k..]);
        }

        /// <summary>Befehlszeile der neuen Registerkarte: wt setzt die Argumente wieder zusammen, nur solche mit Leerzeichen in Anführungszeichen.</summary>
        static string Rejoin(string[] args) => string.Join(" ", args.Select(a => a.Contains(' ') || a.Contains('\t') ? "\"" + a + "\"" : a));

        // ---- cmd: /k-Anführungszeichen, %-Ersetzung (Befehlszeilenmodus), dann ^, Anführungszeichen und Befehlstrenner ----

        static List<string> CmdCommands(string line, string ctx)
        {
            int k = line.IndexOf(" /k ", StringComparison.OrdinalIgnoreCase);
            if (k < 0) return new List<string>();
            string rest = line[(k + 4)..];
            if (rest.StartsWith('"'))
            {
                int last = rest.LastIndexOf('"');
                rest = rest[1..last] + rest[(last + 1)..];
            }
            rest = ExpandPercent(rest);
            var commands = new List<string>();
            var sb = new StringBuilder();
            bool quoted = false;
            for (int i = 0; i < rest.Length; i++)
            {
                char c = rest[i];
                if (c == '"') { quoted = !quoted; sb.Append(c); continue; }
                if (!quoted && c == '^') { if (i + 1 < rest.Length) sb.Append(rest[++i]); continue; }
                if (!quoted && (c == '<' || c == '>')) Check(false, ctx, "cmd leitet um: " + rest);
                if (!quoted && (c == '&' || c == '|'))
                {
                    Check(c == '&', ctx, "cmd startet eine Pipe: " + rest);
                    commands.Add(sb.ToString());
                    sb.Clear();
                    if (i + 1 < rest.Length && rest[i + 1] == c) i++;
                    continue;
                }
                sb.Append(c);
            }
            commands.Add(sb.ToString());
            return commands;
        }

        /// <summary>%NAME% wird ersetzt, wenn es die Variable gibt; sonst bleibt der Text (Befehlszeile, keine Stapeldatei).</summary>
        static string ExpandPercent(string s)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '%')
                {
                    int end = s.IndexOf('%', i + 1);
                    if (end > i + 1 && Environment.GetEnvironmentVariable(s[(i + 1)..end]) is { } value)
                    {
                        sb.Append(value);
                        i = end;
                        continue;
                    }
                }
                sb.Append(s[i]);
            }
            return sb.ToString();
        }

        // ---- PowerShell: -EncodedCommand, Zeichenketten in einfachen (auch typografischen) Hochkommas ----

        static bool IsPsQuote(char c) => c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B';

        static List<string> PowerShellLines(string line)
        {
            var argv = Argv(line);
            int i = Array.IndexOf(argv, "-EncodedCommand");
            if (i < 0) return new List<string>();
            string script = Encoding.Unicode.GetString(Convert.FromBase64String(argv[i + 1]));
            // Literale wie PowerShell lesen: ein Hochkomma beendet, zwei hintereinander stehen für eines
            return script.Split('\n').Select(l =>
            {
                int start = l.IndexOfAny(new[] { '\'', '\u2018', '\u2019', '\u201A', '\u201B' });
                if (start < 0) return l;
                var sb = new StringBuilder(l[..start]);
                int j = start + 1;
                for (; j < l.Length; j++)
                {
                    if (IsPsQuote(l[j]))
                    {
                        if (j + 1 < l.Length && IsPsQuote(l[j + 1])) { sb.Append(l[j]); j++; continue; }
                        break;
                    }
                    sb.Append(l[j]);
                }
                return j == l.Length - 1 ? sb.ToString() : j >= l.Length ? sb + "<<offen>>" : sb + "<<Rest: " + l[(j + 1)..] + ">>";
            }).ToList();
        }

        // ---- bash: -c-Skript, Wörter aus '…' und \' ----

        static List<string> BashParts(string line, string ctx)
        {
            var argv = Argv(line);
            int i = Array.IndexOf(argv, "-c");
            Check(i >= 0 && i + 1 < argv.Length, ctx, "bash ohne -c");
            string script = argv[i + 1];
            var parts = new List<string>();
            var sb = new StringBuilder();
            for (int j = 0; j < script.Length; j++)
            {
                char c = script[j];
                if (c == '\'')
                {
                    int end = script.IndexOf('\'', j + 1);
                    Check(end > 0, ctx, "offenes Hochkomma in bash");
                    sb.Append(script, j + 1, end - j - 1);
                    j = end;
                }
                else if (c == '\\' && j + 1 < script.Length) sb.Append(script[++j]);
                else if (c == ';' && j + 1 < script.Length && script[j + 1] == ' ') { parts.Add(sb.ToString()); sb.Clear(); j++; }
                else if (c is '$' or '`' or ';' or '&' or '|' or '(' or ')') { Check(parts.Count > 0 && sb.ToString().StartsWith("dir"), ctx, "bash wertet aus: " + script); sb.Append(c); }
                else sb.Append(c);
            }
            parts.Add(sb.ToString());
            return parts;
        }

        // ---- Hilfen ----

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CommandLineToArgvW(string cmdLine, out int numArgs);

        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr mem);

        static string[] Argv(string commandLine)
        {
            IntPtr p = CommandLineToArgvW(commandLine, out int n);
            try { return Enumerable.Range(0, n).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(p, i * IntPtr.Size))!).ToArray(); }
            finally { LocalFree(p); }
        }

        static string Quote(string s) => "\"" + s + "\"";

        // ---- weitere Fälle ----

        /// <summary>Strg+K: ein Befehl mit Anführungszeichen kommt im Windows Terminal und ohne unverändert bei cmd an.</summary>
        [Fact]
        public void Command_WithQuotes_ArrivesIntact()
        {
            string command = "dir \"a b\" & echo \"x;y\"";
            foreach (TerminalShell shell in new[] { TerminalShell.Auto, TerminalShell.Cmd })
                foreach (string? wt in new[] { null, Wt })
                {
                    var psi = WinShell.BuildTerminalStart(command, @"C:\T\a&b", wt, new TerminalOptions(shell, wt != null) { OtherDir = @"D:\O\x&calc" });
                    string line;
                    if (wt != null)
                    {
                        var call = ParseWt(psi.Arguments, shell.ToString());
                        Assert.Equal(new[] { CmdExe, "/k", command }, call.Commandline);
                        line = Rejoin(call.Commandline);
                    }
                    else line = Quote(psi.FileName) + " " + psi.Arguments;
                    Assert.Equal(new[] { "dir \"a b\" ", " echo \"x;y\"" }, CmdCommands(line, shell.ToString()));
                }
        }

        /// <summary>Profil des Windows Terminals mit ';' bleibt ein Profilname.</summary>
        [Fact]
        public void WtProfile_Semicolon_Escaped()
        {
            var psi = WinShell.BuildTerminalStart(null, @"C:\T", Wt, new TerminalOptions { Profile = "Dev; calc" });
            var call = ParseWt(psi.Arguments, "Profil");
            Assert.Equal("Dev; calc", call.Profile);
            Assert.Empty(call.Commandline);
        }

        /// <summary>Alle gestarteten Programme mit vollem Pfad aus dem Systemordner bzw. den festen Orten – nie aus dem Ordner des Panels.</summary>
        [Fact]
        public void Executables_AbsoluteSystemPaths()
        {
            foreach (bool admin in new[] { false, true })
            {
                var cmd = WinShell.BuildTerminalStart("dir", @"C:\T", null, new TerminalOptions(TerminalShell.Cmd, false, admin));
                Assert.Equal(CmdExe, cmd.FileName, ignoreCase: true);
                var ps = WinShell.BuildTerminalStart(null, @"C:\T", null, new TerminalOptions(TerminalShell.WindowsPowerShell, false, admin));
                Assert.Equal(PowerShellExe, ps.FileName, ignoreCase: true);
                var auto = WinShell.BuildTerminalStart(null, @"C:\T", null, new TerminalOptions(TerminalShell.Auto, false, admin));
                Assert.Equal(PowerShellExe, auto.FileName, ignoreCase: true);
                var autoCmd = WinShell.BuildTerminalStart(admin ? null : "dir", @"C:\T", null, new TerminalOptions(TerminalShell.Cmd, false, admin));
                Assert.Equal(CmdExe, autoCmd.FileName, ignoreCase: true);
            }
            Assert.Throws<ArgumentNullException>(() => WinShell.BuildTerminalStart(null, @"C:\T", null, new TerminalOptions(TerminalShell.PowerShell, false)));
            Assert.Throws<ArgumentNullException>(() => WinShell.BuildTerminalStart(null, @"C:\T", null, new TerminalOptions(TerminalShell.GitBash, false)));
        }

        /// <summary>subst-Laufwerke und getrennte Netzlaufwerke: als Administrator der echte Pfad.</summary>
        [Theory]
        [InlineData(@"\??\C:\Daten", @"X:\Ordner\Sub", @"C:\Daten\Ordner\Sub")]
        [InlineData(@"\??\C:\", @"X:\Ordner", @"C:\Ordner")]
        [InlineData(@"\??\C:\Daten", @"X:\", @"C:\Daten\")]
        [InlineData(@"\??\UNC\server\share\a", @"X:\b", @"\\server\share\a\b")]
        [InlineData(@"\Device\HarddiskVolume3", @"X:\b", null)]
        [InlineData(@"\Device\LanmanRedirector\;X:0000000000012345\server\share", @"X:\b", null)]
        public void SubstTarget_Resolved(string device, string path, string? expected)
            => Assert.Equal(expected, WinShell.SubstPath(device, path));

        // ---- echter Lauf von cmd und PowerShell (ohne Fenster, nicht erhöht, ohne Windows Terminal) ----

        static (string Output, bool Pwned) RunHidden(string fileName, string arguments, string workingDir, string root, string? stdin = null,
            IDictionary<string, string>? env = null)
        {
            var psi = new ProcessStartInfo(fileName, arguments)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workingDir,
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            if (env != null) foreach (var (k, v) in env) psi.Environment[k] = v;
            using var p = Process.Start(psi)!;
            p.StandardInput.Write(stdin ?? "");
            p.StandardInput.Close();
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            Assert.True(p.WaitForExit(60_000), "Shell endet nicht");
            bool pwned = Directory.EnumerateFileSystemEntries(root, "PWNED*", SearchOption.AllDirectories).Any()
                || Directory.Exists(Path.Combine(Environment.SystemDirectory, "PWNED"));
            return (output, pwned);
        }

        static string NewRoot()
        {
            string root = Path.Combine(Path.GetTempPath(), "aitri-term-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(root);
            return root;
        }

        /// <summary>cmd mit den Pfaden in der Befehlszeile (so wie als Administrator): kein Befehl aus dem Namen, Ordner und AITRI_OTHER stimmen.</summary>
        [Theory]
        [InlineData("a&mkdir PWNED")]
        [InlineData("a b&mkdir PWNED1 & mkdir PWNED2")]
        [InlineData("x^&mkdir PWNED3")]
        [InlineData("%TEMP%&mkdir PWNED4")]
        [InlineData("100%")]
        [InlineData("(a)!b!;c,d=e")]
        public void RealCmd_InBandPaths_NotExecuted(string name)
        {
            string root = NewRoot();
            try
            {
                string dir = Path.Combine(root, name);
                string other = Path.Combine(root, "o " + name);
                Directory.CreateDirectory(dir);
                // die Befehlszeile für „als Administrator“ bauen, aber nicht erhöht und mit /c statt /k ausführen
                var psi = WinShell.BuildTerminalStart(null, dir, null, new TerminalOptions(TerminalShell.Cmd, false, Admin: true) { OtherDir = other });
                Assert.StartsWith("/k \"", psi.Arguments);
                Assert.EndsWith("\"", psi.Arguments);
                string args = "/c \"" + psi.Arguments[4..^1] + "&cd&set AITRI_OTHER\"";
                var (output, pwned) = RunHidden(CmdExe, args, root, root);
                Assert.False(pwned, output);
                var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
                Assert.Contains(dir, lines);
                Assert.Contains("AITRI_OTHER=" + other, lines);
            }
            finally { Directory.Delete(root, true); }
        }

        /// <summary>cmd ohne Administrator: wie gebaut gestartet (ohne Fenster), Ordner und AITRI_OTHER kommen an, nichts wird ausgeführt.</summary>
        [Fact]
        public void RealCmd_NotElevated_EnvAndWorkingDir()
        {
            string root = NewRoot();
            try
            {
                string dir = Path.Combine(root, "a&mkdir PWNED");
                string other = Path.Combine(root, "b&mkdir PWNED5");
                Directory.CreateDirectory(dir);
                var psi = WinShell.BuildTerminalStart(null, dir, null, new TerminalOptions(TerminalShell.Cmd, false) { OtherDir = other });
                Assert.False(psi.UseShellExecute);
                var (output, pwned) = RunHidden(psi.FileName, psi.Arguments, psi.WorkingDirectory, root, "cd\r\nset AITRI_OTHER\r\nexit\r\n",
                    psi.Environment.Where(e => e.Key == "AITRI_OTHER").ToDictionary(e => e.Key, e => e.Value!));
                Assert.False(pwned, output);
                Assert.Contains(dir, output);
                Assert.Contains("AITRI_OTHER=" + other, output);
            }
            finally { Directory.Delete(root, true); }
        }

        /// <summary>PowerShell als Administrator: Set-Location und AITRI_OTHER mit typografischem Hochkomma im Namen führen nichts aus.</summary>
        [Fact]
        public void RealPowerShell_InBandPaths_NotExecuted()
        {
            if (!File.Exists(PowerShellExe)) Assert.Skip("Windows PowerShell fehlt");
            string root = NewRoot();
            try
            {
                string dir = Path.Combine(root, "x\u2019;mkdir PWNED;\u2019");
                string other = Path.Combine(root, "y';mkdir PWNED6;'");
                Directory.CreateDirectory(dir);
                var psi = WinShell.BuildTerminalStart(null, dir, null, new TerminalOptions(TerminalShell.WindowsPowerShell, false, Admin: true) { OtherDir = other });
                var argv = Argv(Quote(psi.FileName) + " " + psi.Arguments);
                string script = Encoding.Unicode.GetString(Convert.FromBase64String(argv[Array.IndexOf(argv, "-EncodedCommand") + 1]));
                script = "[Console]::OutputEncoding = [Text.Encoding]::UTF8\n" + script
                    + "\n(Get-Location).ProviderPath\n'OTHER=' + $env:AITRI_OTHER";
                string args = "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
                var (output, pwned) = RunHidden(PowerShellExe, args, root, root);
                Assert.False(pwned, output);
                var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
                Assert.Contains(dir, lines);
                Assert.Contains("OTHER=" + other, lines);
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
