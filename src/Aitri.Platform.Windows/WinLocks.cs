using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Aitri.Platform.Windows
{
    /// <summary>Fragt den Restart-Manager, welche Programme eine Datei gerade halten.</summary>
    [SupportedOSPlatform("windows")]
    static class WinLocks
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct RM_PROCESS_INFO
        {
            public int dwProcessId;
            public uint StartTimeLow, StartTimeHigh;   // FILETIME: zwei DWORD, daher nur 4-Byte-Ausrichtung
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAppName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string strServiceShortName;
            public int ApplicationType;
            public uint AppStatus;
            public uint TSSessionId;
            [MarshalAs(UnmanagedType.Bool)] public bool bRestartable;
        }

        const string Rm = "rstrtmgr.dll";
        const int ErrorMoreData = 234;

        [DllImport(Rm, CharSet = CharSet.Unicode)]
        static extern int RmStartSession(out uint session, int flags, StringBuilder key);
        [DllImport(Rm)]
        static extern int RmEndSession(uint session);
        [DllImport(Rm, CharSet = CharSet.Unicode)]
        static extern int RmRegisterResources(uint session, uint nFiles, string[] files, uint nApps, IntPtr apps, uint nServices, IntPtr services);
        [DllImport(Rm)]
        static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] RM_PROCESS_INFO[]? info, out uint reasons);

        public static IReadOnlyList<string> WhoLocks(string path)
        {
            var names = new List<string>();
            var key = new StringBuilder(33);
            if (RmStartSession(out uint session, 0, key) != 0) return names;
            try
            {
                if (RmRegisterResources(session, 1, new[] { path }, 0, IntPtr.Zero, 0, IntPtr.Zero) != 0) return names;
                uint count = 0;
                RM_PROCESS_INFO[]? info = null;
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    int r = RmGetList(session, out uint needed, ref count, info, out _);
                    if (r == 0)
                    {
                        for (int i = 0; i < count; i++)
                        {
                            string n = info![i].strAppName;
                            if (!string.IsNullOrWhiteSpace(n) && !names.Contains(n)) names.Add(n);
                        }
                        break;
                    }
                    if (r != ErrorMoreData) break;
                    info = new RM_PROCESS_INFO[needed];   // zwischen den Aufrufen können Programme dazukommen: erneut versuchen
                    count = needed;
                }
            }
            finally { RmEndSession(session); }
            return names;
        }
    }
}
