using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Aitri.Platform.Windows
{
    [SupportedOSPlatform("windows")]
    public sealed class WinSystemIntegration : ISystemIntegration
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Mpr = @"mpr.dll", K32 = @"kernel32.dll";
        const int UNIVERSAL_NAME_INFO_LEVEL = 1, ERROR_MORE_DATA = 234;
        const uint ATTACH_PARENT_PROCESS = 0xFFFFFFFF;
        const int STD_INPUT_HANDLE = -10, STD_OUTPUT_HANDLE = -11, STD_ERROR_HANDLE = -12;
        const uint HANDLE_FLAG_INHERIT = 1;

        [DllImport(Mpr, CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int WNetGetUniversalNameW(string localPath, int infoLevel, IntPtr buffer, ref int bufferSize);
        [DllImport(K32, SetLastError = true)]
        static extern bool AttachConsole(uint processId);
        [DllImport(K32)]
        static extern IntPtr GetStdHandle(int which);
        [DllImport(K32, SetLastError = true)]
        static extern bool SetStdHandle(int which, IntPtr handle);
        [DllImport(K32, SetLastError = true)]
        static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);
        [DllImport(K32, CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);
        [DllImport("user32.dll")]
        static extern uint GetDoubleClickTime();

        /// <summary>Doppelklickzeit aus der Mauseinstellung von Windows (jedes Mal neu gelesen: der Nutzer kann sie ändern).</summary>
        public TimeSpan DoubleClickTime => GetDoubleClickTime() is var ms and > 0 ? TimeSpan.FromMilliseconds(ms) : TimeSpan.FromMilliseconds(500);

        public string ToUncPath(string path)
        {
            // nur "X:\…" kommt in Frage; UNC, relative und lange Pfade bleiben unverändert
            if (path.Length < 3 || path[1] != ':' || path[2] != '\\' || !char.IsAsciiLetter(path[0])) return path;
            int size = 1024;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    int s = size;
                    int rc = WNetGetUniversalNameW(path, UNIVERSAL_NAME_INFO_LEVEL, buf, ref s);
                    if (rc == 0)
                    {
                        string? unc = Marshal.PtrToStringUni(Marshal.ReadIntPtr(buf));
                        return string.IsNullOrEmpty(unc) ? path : unc;
                    }
                    if (rc != ERROR_MORE_DATA) return path;   // z. B. 2250: kein verbundenes Laufwerk
                    size = Math.Max(s, size * 2);
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            return path;
        }

        public bool GetAutostart(string entryName)
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(RunKey);
                return k?.GetValue(entryName) != null;
            }
            catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                throw new FsException(FsError.AccessDenied, RunKey, WinErrors.Message(5));   // wie SetAutostart: der Aufrufer meldet es
            }
        }

        /// <summary>
        /// Ohne Shell (<see cref="ProcessStartInfo.ArgumentList"/>: jedes Argument einzeln, richtig maskiert), ohne Konsolenfenster, im Ordner des
        /// Programms. <see cref="Process.Start(ProcessStartInfo)"/> ohne Shell vererbt alle vererbbaren Griffe – deshalb unter
        /// <see cref="WinProcessLauncher.StartLock"/>: solange die Leitungen eines Hilfsprozesses vererbbar sind, startet nichts anderes (sonst
        /// hielte das neue Programm sie offen, und der Lauf, der auf das Ende der Ausgabe wartet, hinge, bis es endet). Die eigenen
        /// Standardleitungen (stdin, stdout, stderr) werden dabei nie vererbt: die MCP-Brücke (<c>--mcp</c>) hält die Leitungen des KI-Programms;
        /// erbte der Infobereich, den sie startet, sie, sähe das KI-Programm das Ende der Brücke nie.
        /// </summary>
        public void StartProgram(string program, IReadOnlyList<string> arguments)
        {
            ArgumentException.ThrowIfNullOrEmpty(program);
            ArgumentNullException.ThrowIfNull(arguments);
            var psi = new ProcessStartInfo(program)
            {
                UseShellExecute = false,
                CreateNoWindow = true,   // nur für Konsolenprogramme von Bedeutung (ai.TRI selbst hat keine Konsole)
                WorkingDirectory = Path.GetDirectoryName(program) ?? "",
            };
            foreach (string a in arguments) psi.ArgumentList.Add(a);
            try
            {
                lock (WinProcessLauncher.StartLock)
                {
                    foreach (int which in new[] { STD_INPUT_HANDLE, STD_OUTPUT_HANDLE, STD_ERROR_HANDLE }) NotInherited(GetStdHandle(which));
                    using Process? p = Process.Start(psi);
                }
            }
            catch (Win32Exception e)
            {
                throw WinErrors.Make(e.NativeErrorCode, program);
            }
        }

        /// <summary>Nimmt einem eigenen Griff die Vererbbarkeit (ohne Griff oder wenn das System es ablehnt: nichts).</summary>
        static void NotInherited(IntPtr handle)
        {
            if (handle == IntPtr.Zero || handle == new IntPtr(-1)) return;
            SetHandleInformation(handle, HANDLE_FLAG_INHERIT, 0);
        }

        public void SetAutostart(string entryName, string? commandLine)
        {
            try
            {
                if (commandLine == null)
                {
                    using var k = Registry.CurrentUser.OpenSubKey(RunKey, true);
                    k?.DeleteValue(entryName, false);
                }
                else
                {
                    using var k = Registry.CurrentUser.CreateSubKey(RunKey, true);
                    k.SetValue(entryName, commandLine, RegistryValueKind.String);
                }
            }
            catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                throw new FsException(FsError.AccessDenied, RunKey, WinErrors.Message(5));
            }
        }

        public void AttachParentConsole()
        {
            // Ohne aufrufende Konsole (Start per Doppelklick, Aufgabenplanung) scheitert AttachConsole; dann bleibt alles wie es ist.
            if (!AttachConsole(ATTACH_PARENT_PROCESS)) return;
            Rebind(STD_OUTPUT_HANDLE, true);
            Rebind(STD_ERROR_HANDLE, false);
        }

        static void Rebind(int which, bool isOut)
        {
            IntPtr cur = GetStdHandle(which);
            // ein mitgegebenes Handle (z. B. PowerShell Start-Process -RedirectStandardOutput) bleibt bestehen; nur ein fehlendes wird mit der
            // Konsole belegt. cmd gibt einem Fensterprogramm seine Umleitung (> datei, |) nicht mit – dann geht die Ausgabe in die Konsole
            // (gemessen mit dem Release-Paket 0.3.0; README „Kommandozeile“)
            if (cur == IntPtr.Zero || cur == new IntPtr(-1))
            {
                SafeFileHandle h = CreateFileW(@"CONOUT$", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (h.IsInvalid) return;
                SetStdHandle(which, h.DangerousGetHandle());   // Handle bleibt bis Prozessende offen
                GC.SuppressFinalize(h);
            }
            var w = new StreamWriter(isOut ? Console.OpenStandardOutput() : Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true };
            if (isOut) Console.SetOut(w); else Console.SetError(w);
        }
    }
}
