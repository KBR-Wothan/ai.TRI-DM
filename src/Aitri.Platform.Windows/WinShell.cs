using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Platform.Windows
{
    [SupportedOSPlatform("windows")]
    public sealed class WinShell : IShell
    {
        readonly WinIcons icons = new();

        public bool CanRecycle(string path) => WinRecycleBin.CanRecycle(path);

        public IReadOnlyList<RecycleFailure> Recycle(IReadOnlyList<string> paths) => WinRecycleBin.Recycle(paths);

        public RecycleFailure? RestoreFromRecycleBin(string originalPath, DateTime recycledAfterUtc) => WinRecycleBin.Restore(originalPath, recycledAfterUtc);

        public bool CanRestoreFromRecycleBin(string originalPath, DateTime recycledAfterUtc) => WinRecycleBin.CanRestore(originalPath, recycledAfterUtc);

        public void OpenWithDefault(string path) => Start(new ProcessStartInfo(path) { UseShellExecute = true }, path);

        const int ErrorNoAssociation = 1155;

        public bool EditWithDefault(string path)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "edit" });
                return true;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorNoAssociation) { return false; }   // Typ ohne „Bearbeiten“: nichts gestartet
            catch (Win32Exception ex) { throw WinErrors.Make(ex.NativeErrorCode, path); }
        }

        public void OpenWith(string program, string arguments, string path, string workingDir)
            => Start(BuildOpenWith(program, arguments, path, workingDir), program);

        /// <summary>
        /// Die Liste des Kerns (<see cref="ViewCommands.IsActiveType"/>, auch Typen anderer Systeme) oder was Windows selbst für gefährlich
        /// hält (AssocIsDangerous: die Liste der Anlagenverwaltung und Typen mit „immer unsicher“). Ohne Endung: nein (Windows nennt die
        /// leere Endung gefährlich, startet eine Datei ohne Endung aber nicht).
        /// </summary>
        public bool IsDangerousType(string path)
        {
            if (ViewCommands.IsActiveType(path)) return true;
            string extension = ViewCommands.TypeExtension(path);
            return extension.Length > 1 && AssocIsDangerous(extension);
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern bool AssocIsDangerous(string type);

        /// <summary>
        /// Aufruf eines externen Programms: mit Ordner angegeben direkt (kein Umweg über die Shell, kein zusätzliches Fenster), nur als
        /// Name über die Shell, die es dann auch unter "App Paths" findet. Umschließende Leerzeichen und Anführungszeichen (etwa aus
        /// einer kopierten Befehlszeile) gehören nicht zum Programmpfad.
        /// </summary>
        internal static ProcessStartInfo BuildOpenWith(string program, string arguments, string path, string workingDir)
        {
            program = program.Trim();
            if (program.Length >= 2 && program[0] == '"' && program[^1] == '"') program = program[1..^1].Trim();
            return new ProcessStartInfo(program, BuildArguments(arguments, path))
            {
                UseShellExecute = !Path.IsPathFullyQualified(program),
                WorkingDirectory = workingDir,
            };
        }

        static readonly System.Text.RegularExpressions.Regex PathPlaceholder = new("\"%1\"|%1");

        /// <summary>
        /// Setzt den Pfad (in Anführungszeichen, siehe <see cref="Quote"/>) für jedes <c>%1</c> ein – ein schon in Anführungszeichen
        /// stehendes <c>"%1"</c> bekommt keine zweiten. Ohne <c>%1</c> wird er angehängt. Eingesetzte Pfade werden nicht erneut durchsucht.
        /// </summary>
        internal static string BuildArguments(string arguments, string path)
        {
            string quoted = Quote(path);
            if (arguments.Contains("%1", StringComparison.Ordinal)) return PathPlaceholder.Replace(arguments, _ => quoted);
            arguments = arguments.TrimEnd();
            return arguments.Length == 0 ? quoted : arguments + " " + quoted;
        }

        public void RunInTerminal(string? command, string workingDir) => RunInTerminal(command, workingDir, TerminalOptions.Default);

        public bool CanRunAsAdmin => true;

        const int ErrorCancelled = 1223;   // Rückfrage der Benutzerkontensteuerung abgelehnt

        public void RunInTerminal(string? command, string workingDir, TerminalOptions options)
        {
            string? wt = options.WindowsTerminal ? WindowsTerminalPath() : null;
            string? pwsh = null, bash = null;
            if (options.Shell == TerminalShell.PowerShell && (pwsh = PwshPath()) == null)
                throw new FsException(FsError.NotFound, @"pwsh.exe",
                    L.T("PowerShell 7 (pwsh.exe) ist nicht installiert – in den Einstellungen unter „Terminal“ eine andere Shell wählen."));
            if (options.Shell == TerminalShell.GitBash && (bash = GitBashPath()) == null)
                throw new FsException(FsError.NotFound, @"bash.exe",
                    L.T("Git Bash ist nicht installiert – in den Einstellungen unter „Terminal“ eine andere Shell wählen."));
            // als Administrator gibt es die Laufwerksbuchstaben der Netzlaufwerke nicht (eigene Anmeldung): dort der Netzwerkpfad
            string dir = options.Admin ? ToUnc(workingDir) : workingDir;
            if (options.Admin && options.OtherDir != null) options = options with { OtherDir = ToUnc(options.OtherDir) };
            ProcessStartInfo psi = BuildTerminalStart(command, dir, wt, options, pwsh, bash);
            try { Start(psi, workingDir); }
            catch (FsException) when (options.Admin && lastStartError == ErrorCancelled) { }   // abgelehnt: nichts gestartet, kein Fehler
        }

        [ThreadStatic] static int lastStartError;

        public TerminalInfo DetectTerminals()
        {
            var shells = new List<TerminalChoice>();
            if (File.Exists(WindowsPowerShellPath())) shells.Add(new TerminalChoice(TerminalShell.WindowsPowerShell, "5.1"));
            if (PwshPath() is { } pwsh) shells.Add(new TerminalChoice(TerminalShell.PowerShell, ProductVersion(pwsh)));
            shells.Add(new TerminalChoice(TerminalShell.Cmd));
            if (GitBashPath() != null) shells.Add(new TerminalChoice(TerminalShell.GitBash));
            return new TerminalInfo(shells, WindowsTerminalPath() != null);
        }

        static string? WindowsTerminalPath()
        {
            string wt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe");
            return File.Exists(wt) ? wt : null;
        }

        static string WindowsPowerShellPath() => Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell", "v1.0", @"powershell.exe");

        /// <summary>PowerShell 7: installiert unter Programme (auch Vorschau) oder aus dem Store; nur feste, lokale Orte (kein Suchpfad).</summary>
        static string? PwshPath()
        {
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            foreach (string p in new[]
            {
                Path.Combine(pf, @"PowerShell", "7", @"pwsh.exe"),
                Path.Combine(pf, @"PowerShell", @"7-preview", @"pwsh.exe"),
                Path.Combine(local, "Microsoft", "WindowsApps", @"pwsh.exe"),
            })
                if (File.Exists(p)) return p;
            return null;
        }

        static string? GitBashPath()
        {
            foreach (Environment.SpecialFolder f in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                string p = Path.Combine(Environment.GetFolderPath(f), @"Git", @"bin", @"bash.exe");
                if (File.Exists(p)) return p;
            }
            string user = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs", @"Git", @"bin", @"bash.exe");
            return File.Exists(user) ? user : null;
        }

        /// <summary>„7.5.4“ aus der Produktversion (ohne Zusätze wie „SHA: …“ oder „+…“); unlesbar (etwa der Store-Verweis): null.</summary>
        internal static string? ProductVersion(string path)
        {
            try
            {
                string? v = FileVersionInfo.GetVersionInfo(path).ProductVersion;
                if (string.IsNullOrWhiteSpace(v)) return null;
                v = v.Trim().Split(' ')[0].Split('+')[0];
                return v.Length > 0 ? v : null;
            }
            catch (Exception) { return null; }
        }

        [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
        static extern int WNetGetConnection(string localName, System.Text.StringBuilder remoteName, ref int length);

        /// <summary>„V:\Ordner“ auf einem Netzlaufwerk → „\\Server\Freigabe\Ordner“; jeder andere Pfad bleibt.</summary>
        static string ToUnc(string path)
        {
            if (path.Length < 3 || path[1] != ':' || path[2] != '\\' || !char.IsAsciiLetter(path[0])) return path;
            var sb = new System.Text.StringBuilder(1024);
            int len = sb.Capacity;
            try
            {
                if (WNetGetConnection(path[..2], sb, ref len) != 0) return path;
            }
            catch (Exception) { return path; }
            string unc = sb.ToString().TrimEnd('\\');
            return unc.StartsWith(@"\\", StringComparison.Ordinal) ? unc + (path.Length > 3 ? path[2..] : @"\") : path;
        }

        /// <summary>
        /// Baut den Aufruf. <see cref="TerminalShell.Auto"/> wie bisher: mit Windows Terminal (<paramref name="wtPath"/> gesetzt) dessen
        /// Standardprofil (bzw. das gewählte), mit Befehl darin <c>cmd /k</c>; ohne Windows Terminal ohne Befehl („Terminal hier“,
        /// Festlegung 6) <c>powershell.exe -NoExit</c>, mit Befehl <c>cmd /k</c>. Eine gewählte Shell läuft im Windows Terminal (mit dem
        /// gewählten Profil) oder in einer eigenen Konsole, mit den zusätzlichen Parametern; den Ordner als Administrator und
        /// <c>AITRI_OTHER</c> setzt sie selbst (als Administrator gilt der Arbeitsordner des Aufrufs nicht verlässlich).
        /// </summary>
        internal static ProcessStartInfo BuildTerminalStart(string? command, string workingDir, string? wtPath, TerminalOptions? options = null,
            string? pwshPath = null, string? bashPath = null)
        {
            options ??= TerminalOptions.Default;
            string? cmd = string.IsNullOrWhiteSpace(command) ? null : command;
            string? profile = string.IsNullOrWhiteSpace(options.Profile) ? null : options.Profile.Trim();
            TerminalShell shell = options.Shell;
            if (shell == TerminalShell.Auto)
            {
                // wt trennt Befehle an ';'
                if (wtPath != null) return Wt(wtPath, profile, workingDir, cmd != null ? @"cmd /k " + Quote(cmd.Replace(";", "\\;")) : null, options.Admin);
                shell = cmd == null ? TerminalShell.WindowsPowerShell : TerminalShell.Cmd;
            }
            string extra = (options.ExtraArgs ?? "").Trim();
            string? other = string.IsNullOrEmpty(options.OtherDir) ? null : options.OtherDir;
            bool admin = options.Admin;
            (string exe, string args) = shell switch
            {
                TerminalShell.PowerShell => (pwshPath ?? @"pwsh.exe", PowerShellArgs(extra, cmd, workingDir, admin, other)),
                TerminalShell.Cmd => ("cmd.exe", CmdArgs(extra, cmd, workingDir, admin, other)),
                TerminalShell.GitBash => (bashPath ?? @"bash.exe", BashArgs(extra, cmd, workingDir, admin, other)),
                _ => (@"powershell.exe", PowerShellArgs(extra, cmd, workingDir, admin, other)),
            };
            if (wtPath != null)
            {
                string exeArg = exe.Contains(' ') || exe.Contains('\\') ? Quote(exe) : exe;
                return Wt(wtPath, profile, workingDir, (exeArg + (args.Length > 0 ? " " + args : "")).Replace(";", "\\;"), admin);
            }
            return new ProcessStartInfo(exe, args) { UseShellExecute = true, WorkingDirectory = workingDir, Verb = admin ? @"runas" : "" };
        }

        static ProcessStartInfo Wt(string wtPath, string? profile, string dir, string? inner, bool admin)
        {
            string args = (profile != null ? "-p " + Quote(profile) + " " : "") + "-d " + Quote(dir) + (inner != null ? " " + inner : "");
            return new ProcessStartInfo(wtPath, args) { UseShellExecute = true, WorkingDirectory = dir, Verb = admin ? @"runas" : "" };
        }

        static string Join(string extra, string rest) => extra.Length == 0 ? rest : rest.Length == 0 ? extra : extra + " " + rest;

        static string PsLiteral(string s) => "'" + s.Replace("'", "''") + "'";

        /// <summary>PowerShell: offen bleiben; was vorab zu tun ist (Ordner, AITRI_OTHER, Befehl), als -EncodedCommand – ohne Ärger mit Anführungszeichen.</summary>
        static string PowerShellArgs(string extra, string? cmd, string dir, bool admin, string? other)
        {
            var lines = new List<string>();
            if (other != null) lines.Add(@"$env:AITRI_OTHER = " + PsLiteral(other));
            if (admin) lines.Add(@"Set-Location -LiteralPath " + PsLiteral(dir));
            if (cmd != null) lines.Add(cmd);
            string rest = @"-NoExit";
            if (lines.Count > 0) rest += @" -EncodedCommand " + Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(string.Join("\n", lines)));
            return Join(extra, rest);
        }

        /// <summary>cmd: <c>/k "…"</c> (cmd entfernt genau das äußere Anführungszeichenpaar); Netzwerkpfade über pushd (cmd kennt sie nicht als Ordner).</summary>
        static string CmdArgs(string extra, string? cmd, string dir, bool admin, string? other)
        {
            var parts = new List<string>();
            if (other != null) parts.Add(@"set ""AITRI_OTHER=" + other + "\"");
            if (admin || dir.StartsWith(@"\\", StringComparison.Ordinal)) parts.Add(@"pushd """ + dir + "\"");
            if (cmd != null) parts.Add(cmd);
            return Join(extra, parts.Count == 0 ? "" : "/k \"" + string.Join(" & ", parts) + "\"");
        }

        static string BashLiteral(string s) => "'" + s.Replace("'", "'\\''") + "'";

        /// <summary>Git Bash: als Anmelde-Shell im Ordner (CHERE_INVOKING: das Profil wechselt nicht nach ~), vorab AITRI_OTHER und Befehl.</summary>
        static string BashArgs(string extra, string? cmd, string dir, bool admin, string? other)
        {
            var parts = new List<string> { @"export CHERE_INVOKING=1" };
            if (other != null) parts.Add(@"export AITRI_OTHER=" + BashLiteral(other));
            if (admin) parts.Add(@"cd " + BashLiteral(dir));
            if (cmd != null) parts.Add(cmd);
            parts.Add(@"exec bash --login -i");
            return Join(extra, "-c " + Quote(string.Join("; ", parts)));
        }

        // ---- Eigenschaften und Kontextmenü (eigene STA-Fäden, nie auf dem UI-Thread) ----

        public bool CanShowProperties => true;

        public void ShowProperties(IReadOnlyList<string> paths) => WinProperties.Show(paths);

        public bool HasSystemContextMenu => true;

        public Task<SystemMenuResult> ShowSystemContextMenuAsync(IReadOnlyList<string> paths, nint ownerWindow, int screenX, int screenY, CancellationToken ct)
            => WinContextMenu.ShowAsync(paths, ownerWindow, screenX, screenY, SystemMenuOptions.None, ct);

        public Task<SystemMenuResult> ShowSystemContextMenuAsync(IReadOnlyList<string> paths, nint ownerWindow, int screenX, int screenY,
            SystemMenuOptions options, CancellationToken ct)
            => WinContextMenu.ShowAsync(paths, ownerWindow, screenX, screenY, options, ct);

        /// <summary>Argument im Stil von CommandLineToArgvW: Backslashes vor einem Anführungszeichen (auch dem schließenden) werden verdoppelt.</summary>
        internal static string Quote(string s)
        {
            var sb = new System.Text.StringBuilder("\"");
            int slashes = 0;
            foreach (char c in s)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') sb.Append('\\', slashes * 2 + 1); else sb.Append('\\', slashes);
                slashes = 0;
                sb.Append(c);
            }
            sb.Append('\\', slashes * 2).Append('"');
            return sb.ToString();
        }

        static void Start(ProcessStartInfo psi, string path)
        {
            try
            {
                // ohne Shell vererbt Process.Start alle vererbbaren Griffe: nicht, während ein Hilfsprozess gerade seine Leitungen bekommt
                if (psi.UseShellExecute) { using var p = Process.Start(psi); }
                else lock (WinProcessLauncher.StartLock) { using var p = Process.Start(psi); }
            }
            catch (Win32Exception ex)
            {
                lastStartError = ex.NativeErrorCode;
                throw WinErrors.Make(ex.NativeErrorCode, path);
            }
        }

        public bool HasSystemDialogs => true;

        public void ShowOpenWith(string path) => WinSystemDialogs.OpenWith(path);

        public byte[]? IconPng(string path, bool isDir, int size) => icons.IconPng(path, isDir, size);

        public IReadOnlyList<string> WhoLocks(string path) => WinLocks.WhoLocks(path);

        public IDirWatcher Watch(string dir) => new WinDirWatcher(dir);

        public IDirWatcher WatchTree(string dir) => new WinDirWatcher(dir, recursive: true);
    }
}
