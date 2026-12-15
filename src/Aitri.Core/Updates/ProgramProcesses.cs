using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Aitri.Updates
{
    /// <summary>Ein laufender Prozess aus dem Programmordner.</summary>
    public sealed record ProgramProcess(int Id, string Image, bool IsMcpBridge);

    /// <summary>
    /// Welche Prozesse laufen aus dem Programmordner (Fenster, Infobereich, <c>--job</c>, MCP-Brücke)? Nur Windows; sonst leer. Gelesen werden
    /// Pfad der Programmdatei und – für die MCP-Brücke – die Befehlszeile, nur von Prozessen desselben Benutzers (andere lassen sich nicht
    /// öffnen und zählen nicht). Die MCP-Brücke (<c>ai.TRI.exe --mcp</c>, gestartet von einem KI-Programm) leitet nur weiter und darf
    /// weiterlaufen: Windows erlaubt das Umbenennen ihrer Dateien, sie verbindet sich danach mit dem neuen Infobereich.
    /// </summary>
    public static class ProgramProcesses
    {
        public static List<ProgramProcess> InFolder(string programDir, int exceptId)
        {
            var list = new List<ProgramProcess>();
            if (!OperatingSystem.IsWindows()) return list;
            string prefix = Path.GetFullPath(programDir);
            if (!Path.EndsInDirectorySeparator(prefix)) prefix += Path.DirectorySeparatorChar;
            foreach (Process p in Process.GetProcesses())
            {
                using (p)
                {
                    if (p.Id == exceptId || p.Id == Environment.ProcessId) continue;
                    if (Image(p.Id) is not { } image || !image.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    // nur Dateien direkt im Programmordner oder darunter (auch tools\rclone.exe eines laufenden Jobs)
                    string? cmd = CommandLine(p.Id);
                    bool bridge = cmd != null && Path.GetFileName(image).Equals(@"ai.TRI.exe", StringComparison.OrdinalIgnoreCase)
                        && cmd.Contains(@" --mcp", StringComparison.Ordinal);
                    list.Add(new ProgramProcess(p.Id, image, bridge));
                }
            }
            return list;
        }

        const uint QueryLimited = 0x1000;

        [SupportedOSPlatform("windows")]
        static string? Image(int pid)
        {
            IntPtr h = OpenProcess(QueryLimited, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
            }
            finally { CloseHandle(h); }
        }

        /// <summary>Befehlszeile über NtQueryInformationProcess (ProcessCommandLineInformation, ab Windows 8.1); null, wenn nicht lesbar.</summary>
        [SupportedOSPlatform("windows")]
        static string? CommandLine(int pid)
        {
            IntPtr h = OpenProcess(QueryLimited, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                int len = 4096;
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    IntPtr buf = Marshal.AllocHGlobal(len);
                    try
                    {
                        int status = NtQueryInformationProcess(h, 60, buf, len, out int needed);
                        if (status == unchecked((int)0xC0000004) && needed > len) { len = needed; continue; }   // STATUS_INFO_LENGTH_MISMATCH
                        if (status != 0) return null;
                        // UNICODE_STRING: Length (USHORT), MaximumLength (USHORT), Buffer (Zeiger)
                        int bytes = (ushort)Marshal.ReadInt16(buf);
                        IntPtr text = Marshal.ReadIntPtr(buf, IntPtr.Size);
                        return text == IntPtr.Zero ? null : Marshal.PtrToStringUni(text, bytes / 2);
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
                return null;
            }
            finally { CloseHandle(h); }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, StringBuilder name, ref int size);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        [DllImport(@"ntdll.dll")]
        static extern int NtQueryInformationProcess(IntPtr process, int infoClass, IntPtr info, int length, out int returnLength);
    }
}
