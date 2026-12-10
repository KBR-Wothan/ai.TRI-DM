using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Aitri.Platform.Windows
{
    /// <summary>
    /// Startet Hilfsprogramme in einem eigenen Job Object: Speichergrenze je Prozess (JOB_OBJECT_LIMIT_PROCESS_MEMORY), beim Schließen des
    /// Jobs beendet (KILL_ON_JOB_CLOSE – auch wenn ai.TRI selbst abstürzt), ohne Fehlerdialog bei einem Absturz
    /// (DIE_ON_UNHANDLED_EXCEPTION). Erreicht der Prozess die Speichergrenze, meldet das System es über einen Completion Port; der Prozess
    /// wird dann sofort beendet. Der Prozess wird zuerst normal gestartet und gleich danach dem Job zugeordnet – bis dahin hat er noch
    /// keine Arbeit (die kommt erst über die Eingabe, siehe <see cref="IProcessLauncher.Start"/>).
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class WinProcessLauncher : IProcessLauncher
    {
        public ILimitedProcess Start(string program, IReadOnlyList<string> arguments, ProcessLimits limits)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(limits.MaxMemoryBytes, 1);
            var job = Job.Create(limits.MaxMemoryBytes);
            Process? p = null;
            try
            {
                var psi = new ProcessStartInfo(program)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = Path.GetDirectoryName(program) ?? "",
                };
                foreach (string a in arguments) psi.ArgumentList.Add(a);
                p = Process.Start(psi) ?? throw new IOException(program);
                if (!AssignProcessToJobObject(job.Handle, p.SafeHandle))
                {
                    int error = Marshal.GetLastWin32Error();
                    try { p.Kill(); } catch (InvalidOperationException) { } catch (Win32Exception) { }
                    throw new Win32Exception(error);
                }
                // die Fehlerausgabe wird gelesen (sonst bliebe der Prozess hängen, wenn sie voll ist) und als Rohbytes verworfen – zeilenweise
                // gelesen (BeginErrorReadLine) wüchse eine Zeile ohne Umbruch unbegrenzt im Speicher von ai.TRI
                _ = DiscardAsync(p.StandardError.BaseStream);
                var running = new Running(p, job);
                running.Watched = job.Watch(running);
                return running;
            }
            catch
            {
                p?.Dispose();
                job.Dispose();
                throw;
            }
        }

        /// <summary>Liest einen Strom bis zum Ende und verwirft alles (fester Puffer); endet still, wenn der Prozess ihn schließt oder freigegeben wird.</summary>
        static async Task DiscardAsync(Stream s)
        {
            try { await s.CopyToAsync(Stream.Null).ConfigureAwait(false); }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        }

        sealed class Running(Process process, Job job) : ILimitedProcess
        {
            int _memoryLimitHit;

            public int Id => process.Id;
            public Stream Input => process.StandardInput.BaseStream;
            public Stream Output => process.StandardOutput.BaseStream;
            public bool MemoryLimitHit => Volatile.Read(ref _memoryLimitHit) != 0;

            public void OnMemoryLimit()
            {
                Volatile.Write(ref _memoryLimitHit, 1);
                Kill();
            }

            /// <summary>Endet, wenn der Job keine Meldungen mehr bringt (siehe <see cref="Job.Watch"/>).</summary>
            public Task Watched { get; set; } = Task.CompletedTask;

            public async Task<int> WaitForExitAsync(CancellationToken ct)
            {
                await process.WaitForExitAsync(ct).ConfigureAwait(false);
                // die Meldung „Speichergrenze“ kommt vor „kein Prozess mehr“: erst danach ist MemoryLimitHit sicher (die Meldungen sind laut
                // System nicht garantiert – länger als 2 s wird nicht gewartet)
                try { await Watched.WaitAsync(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false); }
                catch (TimeoutException) { }
                return process.ExitCode;
            }

            public void Kill() => job.Terminate();

            public void Dispose()
            {
                job.Dispose();   // beendet den Prozess, falls er noch läuft (KILL_ON_JOB_CLOSE)
                // schließt auch die umgeleiteten Ströme; eine nicht mehr schreibbare Eingabe (Prozess schon beendet) ist hier kein Fehler
                try { process.Dispose(); }
                catch (IOException) { }
            }
        }

        /// <summary>Job Object mit Grenzen und Completion Port für die Meldung „Speichergrenze erreicht“.</summary>
        sealed class Job : IDisposable
        {
            readonly SafeKernelHandle _job;
            readonly SafeKernelHandle _port;

            Job(SafeKernelHandle job, SafeKernelHandle port)
            {
                _job = job;
                _port = port;
            }

            public SafeHandle Handle => _job;

            public static Job Create(long maxMemory)
            {
                SafeKernelHandle job = CreateJobObject(IntPtr.Zero, null);
                if (job.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                SafeKernelHandle port = CreateIoCompletionPort(new IntPtr(-1), IntPtr.Zero, UIntPtr.Zero, 1);
                if (port.IsInvalid)
                {
                    int error = Marshal.GetLastWin32Error();
                    job.Dispose();
                    throw new Win32Exception(error);
                }
                try
                {
                    var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
                    {
                        BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
                        {
                            LimitFlags = JOB_OBJECT_LIMIT_PROCESS_MEMORY | JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE | JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION,
                        },
                        ProcessMemoryLimit = (UIntPtr)(ulong)maxMemory,
                    };
                    if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref limits, (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    var assoc = new JOBOBJECT_ASSOCIATE_COMPLETION_PORT { CompletionKey = IntPtr.Zero, CompletionPort = port.DangerousGetHandle() };
                    if (!SetInformationJobObject(job, JobObjectAssociateCompletionPortInformation, ref assoc, (uint)Marshal.SizeOf<JOBOBJECT_ASSOCIATE_COMPLETION_PORT>()))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    return new Job(job, port);
                }
                catch
                {
                    port.Dispose();
                    job.Dispose();
                    throw;
                }
            }

            /// <summary>
            /// Wartet in einem eigenen Thread auf die Meldungen des Jobs, bis kein Prozess mehr läuft oder <see cref="Dispose"/> ihn weckt;
            /// die Aufgabe endet mit dem Thread. (Die Meldungen sind laut System nicht garantiert; bleibt eine aus, scheitert die
            /// Speicheranforderung im Prozess trotzdem an der Grenze.)
            /// </summary>
            public Task Watch(Running process)
            {
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var t = new Thread(() =>
                {
                    try
                    {
                        while (GetQueuedCompletionStatus(_port, out uint message, out UIntPtr key, out _, uint.MaxValue))
                        {
                            if (key == WakeKey || message == JOB_OBJECT_MSG_ACTIVE_PROCESS_ZERO) return;
                            if (message == JOB_OBJECT_MSG_PROCESS_MEMORY_LIMIT) process.OnMemoryLimit();
                        }
                    }
                    catch (ObjectDisposedException) { }   // Port schon geschlossen
                    finally { done.TrySetResult(); }
                }) { IsBackground = true, Name = @"aitri job watch" };
                t.Start();
                return done.Task;
            }

            public void Terminate()
            {
                try { TerminateJobObject(_job, ExitKilled); }
                catch (ObjectDisposedException) { }   // schon freigegeben: der Prozess ist beendet
            }

            public void Dispose()
            {
                try { PostQueuedCompletionStatus(_port, 0, WakeKey, IntPtr.Zero); }
                catch (ObjectDisposedException) { }
                _job.Dispose();
                _port.Dispose();   // geschlossen, sobald der wartende Thread zurück ist
            }
        }

        /// <summary>Schlüssel des Pakets, mit dem <see cref="Job.Dispose"/> den wartenden Thread weckt (Meldungen des Jobs kommen mit 0).</summary>
        static readonly UIntPtr WakeKey = 1;

        /// <summary>Exit-Code eines Prozesses, den <see cref="ILimitedProcess.Kill"/> beendet hat.</summary>
        const uint ExitKilled = 0xA17E;

        // ---------- Win32 ----------

        const int JobObjectAssociateCompletionPortInformation = 7;
        const int JobObjectExtendedLimitInformation = 9;
        const uint JOB_OBJECT_LIMIT_PROCESS_MEMORY = 0x100;
        const uint JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION = 0x400;
        const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;
        const uint JOB_OBJECT_MSG_ACTIVE_PROCESS_ZERO = 4;
        const uint JOB_OBJECT_MSG_PROCESS_MEMORY_LIMIT = 9;

        [StructLayout(LayoutKind.Sequential)]
        struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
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
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct JOBOBJECT_ASSOCIATE_COMPLETION_PORT
        {
            public IntPtr CompletionKey;
            public IntPtr CompletionPort;
        }

        sealed class SafeKernelHandle() : SafeHandleZeroOrMinusOneIsInvalid(true)
        {
            protected override bool ReleaseHandle() => CloseHandle(handle);
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeKernelHandle CreateJobObject(IntPtr attributes, string? name);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(SafeHandle job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(SafeHandle job, int infoClass, ref JOBOBJECT_ASSOCIATE_COMPLETION_PORT info, uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AssignProcessToJobObject(SafeHandle job, SafeProcessHandle process);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool TerminateJobObject(SafeHandle job, uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern SafeKernelHandle CreateIoCompletionPort(IntPtr fileHandle, IntPtr existingPort, UIntPtr key, uint threads);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetQueuedCompletionStatus(SafeHandle port, out uint bytes, out UIntPtr key, out IntPtr overlapped, uint milliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool PostQueuedCompletionStatus(SafeHandle port, uint bytes, UIntPtr key, IntPtr overlapped);
    }
}
