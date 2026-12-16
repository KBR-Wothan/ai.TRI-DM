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
            // als Administrator gibt es die Laufwerksbuchstaben der Netz- und subst-Laufwerke nicht (eigene Anmeldung): dort der echte Pfad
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

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern int QueryDosDevice(string deviceName, char[] targetPath, int max);

        const int ErrorConnectionUnavail = 1201;   // gespeicherte, aber getrennte Zuordnung: der Netzwerkname kommt trotzdem

        /// <summary>
        /// Für einen erhöhten Start (eigene Anmeldung ohne die Laufwerksbuchstaben des Nutzers): „X:\Ordner“ auf einem Netzlaufwerk (auch
        /// getrennt) → „\\Server\Freigabe\Ordner“, auf einem subst-Laufwerk → der echte Pfad; jeder andere Pfad bleibt.
        /// </summary>
        static string ToUnc(string path, int depth = 0)
        {
            if (depth > 4 || path.Length < 3 || path[1] != ':' || path[2] != '\\' || !char.IsAsciiLetter(path[0])) return path;
            try
            {
                var sb = new System.Text.StringBuilder(1024);
                int len = sb.Capacity;
                int r = WNetGetConnection(path[..2], sb, ref len);
                string unc = sb.ToString();
                if ((r == 0 || r == ErrorConnectionUnavail) && unc.StartsWith(@"\\", StringComparison.Ordinal)) return Rebase(unc, path);
                var target = new char[1024];
                if (QueryDosDevice(path[..2], target, target.Length) > 0 && SubstPath(new string(target).Split('\0')[0], path) is { } real)
                    return ToUnc(real, depth + 1);   // subst auf ein Netz- oder weiteres subst-Laufwerk
            }
            catch (Exception) { }
            return path;
        }

        static string Rebase(string root, string path) => root.TrimEnd('\\') + (path.Length > 3 ? path[2..] : @"\");

        /// <summary>
        /// Ziel eines subst-Laufwerks („\??\C:\Daten“ bzw. „\??\UNC\Server\Freigabe“) auf <paramref name="path"/> angewandt; null bei einem
        /// echten Laufwerk („\Device\…“).
        /// </summary>
        internal static string? SubstPath(string device, string path)
        {
            if (!device.StartsWith(@"\??\", StringComparison.Ordinal)) return null;
            string t = device[4..];
            if (t.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase)) return Rebase(@"\\" + t[4..], path);
            return t.Length >= 2 && t[1] == ':' && char.IsAsciiLetter(t[0]) ? Rebase(t, path) : null;
        }


        static string CmdPath() => Path.Combine(Environment.SystemDirectory, @"cmd.exe");

        /// <summary>
        /// Baut den Aufruf. <see cref="TerminalShell.Auto"/> wie bisher: mit Windows Terminal (<paramref name="wtPath"/> gesetzt) dessen
        /// Standardprofil (bzw. das gewählte), mit Befehl darin <c>cmd /k</c>; ohne Windows Terminal ohne Befehl („Terminal hier“,
        /// Festlegung 6) Windows PowerShell mit <c>-NoExit</c>, mit Befehl <c>cmd /k</c>. Eine gewählte Shell läuft im Windows Terminal (mit
        /// dem gewählten Profil) oder in einer eigenen Konsole, mit den zusätzlichen Parametern.
        /// <para>
        /// Ordnernamen werden nie als Befehl gelesen: Programme immer mit vollem Pfad (nichts aus dem Ordner selbst). Ohne Administrator
        /// startet ai.TRI direkt (ohne Shell): der Ordner ist nur der Arbeitsordner (wt: <c>-d .</c>), <c>AITRI_OTHER</c> steht in der
        /// Umgebung des Prozesses. Als Administrator (runas: weder Umgebung noch verlässlicher Arbeitsordner) setzt die Shell beides selbst,
        /// mit Pfaden, die sie nur als Text liest (PowerShell: Literal, bash: '…', cmd: jedes Sonderzeichen mit ^); wt bekommt den Ordner
        /// mit geschütztem ';' – enthält ein Pfad ';', öffnet die Shell dann ohne Windows Terminal. Bei „Automatisch“ im Windows Terminal
        /// als Administrator fehlt <c>AITRI_OTHER</c> (die Shell des Profils ist unbekannt).
        /// </para>
        /// </summary>
        internal static ProcessStartInfo BuildTerminalStart(string? command, string workingDir, string? wtPath, TerminalOptions? options = null,
            string? pwshPath = null, string? bashPath = null)
        {
            options ??= TerminalOptions.Default;
            string? cmd = string.IsNullOrWhiteSpace(command) ? null : command;
            string? profile = string.IsNullOrWhiteSpace(options.Profile) ? null : options.Profile.Trim();
            string? other = string.IsNullOrEmpty(options.OtherDir) ? null : options.OtherDir;
            bool admin = options.Admin;
            // erhöht steht der Ordner in der wt-Befehlszeile; ein ';' darin (auch geschützt mehrdeutig nach '\') nicht riskieren
            if (admin && wtPath != null && (workingDir.Contains(';') || (other?.Contains(';') ?? false))) wtPath = null;
            string? inBandOther = admin ? other : null;
            TerminalShell shell = options.Shell;
            if (shell == TerminalShell.Auto)
            {
                if (wtPath != null)
                    return Wt(wtPath, profile, workingDir, cmd != null ? Quote(CmdPath()) + " " + CmdArgs("", cmd, workingDir, admin, null, forWt: true) : null,
                        admin, other);
                shell = cmd == null ? TerminalShell.WindowsPowerShell : TerminalShell.Cmd;
            }
            string extra = (options.ExtraArgs ?? "").Trim();
            (string exe, string args) = shell switch
            {
                TerminalShell.PowerShell => (pwshPath ?? throw new ArgumentNullException(nameof(pwshPath)),
                    PowerShellArgs(extra, cmd, workingDir, admin, inBandOther)),
                TerminalShell.Cmd => (CmdPath(), CmdArgs(extra, cmd, workingDir, admin, inBandOther, forWt: wtPath != null)),
                TerminalShell.GitBash => (bashPath ?? throw new ArgumentNullException(nameof(bashPath)),
                    BashArgs(extra, cmd, workingDir, admin, inBandOther)),
                _ => (WindowsPowerShellPath(), PowerShellArgs(extra, cmd, workingDir, admin, inBandOther)),
            };
            if (wtPath != null) return Wt(wtPath, profile, workingDir, Quote(exe) + (args.Length > 0 ? " " + args : ""), admin, other);
            return Launch(exe, args, workingDir, admin, other);
        }

        /// <summary>
        /// Windows Terminal: Profil (-p), Ordner (-d), dann die Befehlszeile der Shell. wt trennt Unterbefehle an jedem ';' (auch in
        /// Anführungszeichen), ein '\;' ist ein ';' – deshalb überall geschützt. Ohne Administrator steht der Ordner gar nicht darin.
        /// </summary>
        static ProcessStartInfo Wt(string wtPath, string? profile, string dir, string? inner, bool admin, string? other)
        {
            string args = (profile != null ? "-p " + WtArg(profile) + " " : "") + "-d " + (admin ? WtArg(dir) : ".")
                + (inner != null ? " " + inner.Replace(";", @"\;") : "");
            return Launch(wtPath, args, dir, admin, other);
        }

        static string WtArg(string s) => Quote(s).Replace(";", @"\;");

        /// <summary>
        /// Ohne Administrator direkt (CreateProcess): Arbeitsordner und <c>AITRI_OTHER</c> über den Prozess, kein Suchpfad. Als Administrator
        /// über runas im Systemordner (Ordner und AITRI_OTHER setzt dann die Shell selbst).
        /// </summary>
        static ProcessStartInfo Launch(string exe, string args, string dir, bool admin, string? other)
        {
            if (admin) return new ProcessStartInfo(exe, args) { UseShellExecute = true, Verb = @"runas", WorkingDirectory = Environment.SystemDirectory };
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, WorkingDirectory = dir };
            if (other != null) psi.Environment[@"AITRI_OTHER"] = other;
            else psi.Environment.Remove(@"AITRI_OTHER");
            return psi;
        }

        static string Join(string extra, string rest) => extra.Length == 0 ? rest : rest.Length == 0 ? extra : extra + " " + rest;

        /// <summary>PowerShell-Literal: einfache Hochkommas – PowerShell liest auch ‘ ’ ‚ ‛ als solche, jedes wird verdoppelt.</summary>
        internal static string PsLiteral(string s)
        {
            var sb = new System.Text.StringBuilder("'");
            foreach (char c in s)
            {
                if (c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B') sb.Append(c);
                sb.Append(c);
            }
            return sb.Append('\'').ToString();
        }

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

        /// <summary>
        /// cmd: <c>/k "…"</c> (cmd entfernt das erste und das letzte Anführungszeichen); im Windows Terminal als ein Argument. Pfade stehen
        /// nur als Administrator (AITRI_OTHER, Ordner) und für Netzwerkpfade (pushd, cmd kennt sie nicht als Ordner) darin – nie in
        /// Anführungszeichen (dort ersetzt cmd %…%, und wt nimmt sie weg), sondern mit ^ vor jedem Sonderzeichen (<see cref="CmdEscape"/>).
        /// </summary>
        static string CmdArgs(string extra, string? cmd, string dir, bool admin, string? other, bool forWt)
        {
            var parts = new List<string>();
            if (other != null) parts.Add(@"set AITRI_OTHER=" + CmdEscape(other));
            if (admin || dir.StartsWith(@"\\", StringComparison.Ordinal)) parts.Add(@"pushd " + CmdEscape(dir));
            if (cmd != null) parts.Add(cmd);
            if (parts.Count == 0) return extra;
            string line = string.Join("&", parts);   // ohne Leerzeichen: „set“ nähme es in den Wert
            return Join(extra, "/k " + (forWt ? Quote(line) : "\"" + line + "\""));
        }

        /// <summary>
        /// Text für die Befehlszeile von cmd, der nur als Text gelesen wird: ^ vor jedem Sonderzeichen (auch Leerzeichen). Hinter jedes %
        /// (außer am Ende) kommt ein ^, das zugleich das folgende Zeichen schützt – so beginnt jeder Name zwischen zwei % mit ^, und cmd
        /// findet keine Variable (das % ersetzt cmd vor dem ^). Steuerzeichen kann ein Pfad nicht enthalten.
        /// </summary>
        internal static string CmdEscape(string s)
        {
            var sb = new System.Text.StringBuilder();
            bool escaped = false;   // das vorige ^ schützt dieses Zeichen schon
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c < ' ') throw new ArgumentException(@"Steuerzeichen im Pfad", nameof(s));
                if (c == '%')
                {
                    sb.Append('%');
                    escaped = i + 1 < s.Length;
                    if (escaped) sb.Append('^');
                    continue;
                }
                if (!escaped && "&|<>^()\"!;,= \t@".IndexOf(c) >= 0) sb.Append('^');
                escaped = false;
                sb.Append(c);
            }
            return sb.ToString();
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
