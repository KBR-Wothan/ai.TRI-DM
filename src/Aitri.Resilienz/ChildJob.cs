using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Aitri.Resilienz
{
    /// <summary>
    /// Bindet Kindprozesse (rclone) an das Leben dieses Programms: Endet das Programm – auch hart, über „Sofort beenden“,
    /// den Task-Manager oder einen Absturz –, beendet Windows die gebundenen Prozesse mit. Ohne das konnte rclone das
    /// Programm kurz überleben und weiter ins Ziel schreiben.
    /// Technik: ein Windows-Job-Objekt mit KILL_ON_JOB_CLOSE; das einzige Handle darauf hält dieser Prozess, Windows schließt
    /// es mit ihm. SILENT_BREAKAWAY_OK: Prozesse, die ein gebundener Prozess selbst startet (ein Browser, ein Befehl für
    /// --password-command), gehören nicht dazu und laufen weiter.
    /// Außerhalb von Windows (spätere Portierung) tut die Klasse nichts; dort ist ein anderer Weg nötig.
    /// </summary>
    public sealed class ChildJob : IDisposable
    {
        /// <summary>Das Job-Objekt des Programms; lebt bis zum Prozessende.</summary>
        public static readonly ChildJob Shared = new ChildJob();

        /// <summary>Zweites Job-Objekt für restic: Auch die Prozesse, die ein gebundener Prozess selbst startet (restic startet
        /// rclone), gehören dazu und enden mit ihm – ohne SILENT_BREAKAWAY_OK.</summary>
        public static readonly ChildJob Tree = new ChildJob(true);

        IntPtr handle;

        /// <param name="includeChildren">true: Enkel gehören zum Job (nur KILL_ON_JOB_CLOSE); false (Vorgabe, wie bisher):
        /// zusätzlich SILENT_BREAKAWAY_OK, Prozesse eines gebundenen Prozesses bleiben außerhalb.</param>
        public ChildJob(bool includeChildren = false)
        {
            if (!OperatingSystem.IsWindows()) return;
            handle = CreateJobObjectW(IntPtr.Zero, null);
            if (handle == IntPtr.Zero) return;
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = includeChildren ? KillOnJobClose : KillOnJobClose | SilentBreakawayOk;
            int size = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
            IntPtr mem = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, mem, false);
                if (!SetInformationJobObject(handle, ExtendedLimitInformation, mem, (uint)size))
                {
                    CloseHandle(handle);
                    handle = IntPtr.Zero;
                }
            }
            finally { Marshal.FreeHGlobal(mem); }
        }

        /// <summary>Bindet den laufenden Prozess. false, wenn es nicht ging (Prozess schon beendet, kein Job-Objekt) – der
        /// Aufrufer arbeitet dann wie bisher weiter; das Binden ist eine zusätzliche Sicherung, keine Voraussetzung.</summary>
        public bool Add(Process p)
        {
            if (handle == IntPtr.Zero || p == null) return false;
            try { return AssignProcessToJobObject(handle, p.Handle); }
            catch (Exception) { return false; }
        }

        /// <summary>Gehört der Prozess zu diesem Job-Objekt?</summary>
        public bool Contains(Process p)
        {
            if (handle == IntPtr.Zero || p == null) return false;
            try
            {
                bool inJob;
                return IsProcessInJob(p.Handle, handle, out inJob) && inJob;
            }
            catch (Exception) { return false; }
        }

        /// <summary>Schließt das Job-Objekt: Windows beendet alle gebundenen Prozesse.</summary>
        public void Dispose()
        {
            if (handle == IntPtr.Zero) return;
            CloseHandle(handle);
            handle = IntPtr.Zero;
        }

        const int ExtendedLimitInformation = 9;
        const uint KillOnJobClose = 0x2000, SilentBreakawayOk = 0x1000;

        [StructLayout(LayoutKind.Sequential)]
        struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct IO_COUNTERS
        {
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateJobObjectW(IntPtr attributes, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr handle);
    }
}
