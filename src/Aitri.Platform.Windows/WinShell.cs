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

        public void RunInTerminal(string? command, string workingDir)
        {
            string wt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe");
            Start(BuildTerminalStart(command, workingDir, File.Exists(wt) ? wt : null), workingDir);
        }

        /// <summary>
        /// Baut den Aufruf: mit Windows Terminal (<paramref name="wtPath"/> gesetzt) ein neues Fenster, sonst in einer eigenen Konsole – mit
        /// Befehl <c>cmd /k</c>, ohne („Terminal hier“, Festlegung 6) <c>powershell.exe -NoExit</c>.
        /// </summary>
        internal static ProcessStartInfo BuildTerminalStart(string? command, string workingDir, string? wtPath)
        {
            string? cmd = string.IsNullOrWhiteSpace(command) ? null : command;
            if (wtPath != null)
            {
                // wt trennt Befehle an ';'\'
                string args = "-d " + Quote(workingDir) + (cmd != null ? " cmd /k " + Quote(cmd.Replace(";", "\\;")) : "");
                return new ProcessStartInfo(wtPath, args) { UseShellExecute = true, WorkingDirectory = workingDir };
            }
            // cmd entfernt bei /k "..." genau das äußere Anführungszeichenpaar; innere bleiben erhalten
            if (cmd != null) return new ProcessStartInfo("cmd.exe", "/k \"" + cmd + "\"") { UseShellExecute = true, WorkingDirectory = workingDir };
            return new ProcessStartInfo(@"powershell.exe", @"-NoExit") { UseShellExecute = true, WorkingDirectory = workingDir };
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
            catch (Win32Exception ex) { throw WinErrors.Make(ex.NativeErrorCode, path); }
        }

        public bool HasSystemDialogs => true;

        public void ShowOpenWith(string path) => WinSystemDialogs.OpenWith(path);

        public byte[]? IconPng(string path, bool isDir, int size) => icons.IconPng(path, isDir, size);

        public IReadOnlyList<string> WhoLocks(string path) => WinLocks.WhoLocks(path);

        public IDirWatcher Watch(string dir) => new WinDirWatcher(dir);

        public IDirWatcher WatchTree(string dir) => new WinDirWatcher(dir, recursive: true);
    }
}
