using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Aitri.Platform.Windows
{
    /// <summary>
    /// Startet Hilfsprogramme in einem eigenen Job Object: Speichergrenze je Prozess (JOB_OBJECT_LIMIT_PROCESS_MEMORY), beim Schließen des
    /// Jobs beendet (KILL_ON_JOB_CLOSE – auch wenn ai.TRI selbst abstürzt), ohne Fehlerdialog bei einem Absturz
    /// (DIE_ON_UNHANDLED_EXCEPTION). Erreicht der Prozess die Speichergrenze, meldet das System es über einen Completion Port; der Prozess
    /// wird dann sofort beendet. Der Prozess entsteht angehalten, kommt in den Job und läuft erst danach los – die Grenzen gelten also vom
    /// ersten Befehl an. Nach <see cref="ProcessLimits.MaxRunTime"/> (Wanduhr ab dem Start) beendet ihn ein Zeitgeber. Mit
    /// <see cref="ProcessLimits.LowPriority"/> gibt der Job allen seinen Prozessen die Prioritätsklasse „niedriger als normal“
    /// (JOB_OBJECT_LIMIT_PRIORITY_CLASS; der Prozess kann sie nicht anheben), sonst laufen sie mit normaler Priorität.
    /// <para>
    /// Abgeschottet (<see cref="ProcessLimits.Sandboxed"/>, Muster „Designing Applications to Run at a Low Integrity Level“): gestartet mit
    /// einer Kopie des eigenen Tokens ohne Privilegien auf niedriger Integritätsstufe (S-1-16-4096) – er kann nur in Ordner mit dieser
    /// Stufe schreiben (<see cref="CreateWorkDir"/>), nicht in Prozesse oder Fenster von ai.TRI; im Job höchstens ein Prozess (keine
    /// Kindprozesse) und die UI-Grenzen (Desktop, Anzeige, Abmelden, globale Atome, fremde Fenster-Griffe, Zwischenablage lesen und schreiben,
    /// Systemeinstellungen). Scheitert ein Schritt davon, startet nichts (<see cref="FsException"/>) – nie ohne Abschottung. Das Netz lässt
    /// sich so nicht sperren (README).
    /// </para>
    /// Ein- und Ausgabe sind anonyme Leitungen; vererbt werden nur genau diese Griffe (PROC_THREAD_ATTRIBUTE_HANDLE_LIST), die Fehlerausgabe
    /// geht nach NUL. Umgebung: abgeschottet nur eine kleine, feste Auswahl (Systemordner, Programmordner, .NET – keine Variablen, in denen
    /// Geheimes stehen kann), sonst die von ai.TRI; dazu <c>DOTNET_EnableDiagnostics=0</c> und mit Arbeitsordner TEMP/TMP dorthin.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class WinProcessLauncher : IProcessLauncher
    {
        readonly string _workRoot;

        /// <param name="workRoot">hier legt <see cref="CreateWorkDir"/> die Arbeitsordner an; null = der Temp-Ordner des Benutzers</param>
        public WinProcessLauncher(string? workRoot = null) => _workRoot = workRoot ?? Path.GetTempPath();

        /// <summary>
        /// Testhaken: liefert für einen Schritt des abgeschotteten Starts (<c>token</c>, <c>integrity</c>, <c>job</c>, <c>create</c>,
        /// <c>assign</c>) einen Win32-Fehlercode, der dort einen Fehler nachbaut (0 = kein Fehler).
        /// </summary>
        internal Func<string, int>? SandboxFault { get; init; }

        /// <summary>
        /// Gemeinsame Sperre aller Starts mit vererbbaren Griffen in diesem Prozess (auch <see cref="WinShell"/>, das Programme über
        /// <see cref="System.Diagnostics.Process.Start(System.Diagnostics.ProcessStartInfo)"/> startet): solange die Leitungen eines
        /// Hilfsprozesses vererbbar sind, startet nichts anderes, sonst bekäme ein fremdes Programm sie mit, und die Ausgabe des Hilfsprozesses
        /// endete erst mit ihm.
        /// </summary>
        internal static readonly object StartLock = new();

        public string CreateWorkDir()
        {
            WorkDirs.RemoveStale(_workRoot, DateTime.UtcNow);
            string dir = Path.Combine(_workRoot, WorkDirs.NewName());
            try
            {
                Directory.CreateDirectory(dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new FsException(FsError.Other, dir, e.Message);
            }
            int error = SetLowLabel(dir);
            if (error != 0)
            {
                WorkDirs.Delete(dir);
                throw new FsException(FsError.Other, dir,
                    L.F("Der Arbeitsordner für Hilfsprogramme lässt sich nicht einrichten: {0}", WinErrors.Message(error)));
            }
            return dir;
        }

        /// <summary>
        /// Bezeichnung „niedrige Integrität“ (SDDL <c>S:(ML;OICI;NW;;;LW)</c>, an Unterordner und Dateien vererbt): abgeschottete Prozesse
        /// dürfen dort schreiben. Liefert den Win32-Fehler (0 = gesetzt).
        /// </summary>
        static int SetLowLabel(string dir)
        {
            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(@"S:(ML;OICI;NW;;;LW)", SDDL_REVISION_1, out IntPtr sd, IntPtr.Zero))
                return Marshal.GetLastWin32Error();
            try
            {
                if (!GetSecurityDescriptorSacl(sd, out bool present, out IntPtr sacl, out _)) return Marshal.GetLastWin32Error();
                if (!present) return ERROR_INVALID_PARAMETER;
                return (int)SetNamedSecurityInfoW(dir, SE_FILE_OBJECT, LABEL_SECURITY_INFORMATION, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, sacl);
            }
            finally
            {
                LocalFree(sd);
            }
        }

        public ILimitedProcess Start(string program, IReadOnlyList<string> arguments, ProcessLimits limits)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(limits.MaxMemoryBytes, 1);
            if (limits.MaxRunTime is { } time) ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(time, TimeSpan.Zero);
            bool sandboxed = limits.Sandboxed;
            Job? job = null;
            SafeKernelHandle? token = null, thread = null;
            var pipes = new Pipes();
            SafeWaitHandle? process = null;
            try
            {
                job = Job.Create(limits.MaxMemoryBytes, sandboxed, limits.LowPriority, Fault, program);
                if (sandboxed) token = LowIntegrityToken(program);
                (process, thread, int id) = CreateSuspended(token, program, arguments, limits, pipes);
                // erst in den Job (mit allen Grenzen), dann los
                int error = Fault(@"assign");
                if (error == 0 && !AssignProcessToJobObject(job.Handle, process)) error = Marshal.GetLastWin32Error();
                if (error == 0 && ResumeThread(thread) == uint.MaxValue) error = Marshal.GetLastWin32Error();
                if (error != 0) throw Failed(program, error, sandboxed);
                var running = new Running(process, id, job, pipes, limits.MaxRunTime);
                process = null;
                job = null;
                return running;
            }
            catch (Exception e)
            {
                if (process != null)
                {
                    TerminateProcess(process, ExitKilled);   // angehalten, nie gelaufen
                    process.Dispose();
                }
                pipes.Dispose();
                job?.Dispose();
                // Fehler beim Anlegen der Leitungen o. Ä.: wie jeder andere als FsException
                if (e is (IOException or Win32Exception or UnauthorizedAccessException) and not FsException)
                    throw new FsException(FsError.Other, program, e.Message);
                throw;
            }
            finally
            {
                thread?.Dispose();
                token?.Dispose();
            }
        }

        int Fault(string step) => SandboxFault?.Invoke(step) ?? 0;

        /// <summary>Ein Start scheitert: fehlt das Programm, wie im Dateisystem; sonst mit dem Grund (abgeschottet: „lässt sich nicht abgeschottet starten“).</summary>
        static FsException Failed(string program, int error, bool sandboxed)
            => sandboxed && WinErrors.ToFsError(error) != FsError.NotFound
                ? new FsException(FsError.Other, program, L.F("Abschottung nicht möglich ({0})", WinErrors.Message(error)))
                : WinErrors.Make(error, program);

        /// <summary>
        /// Eine Kopie des eigenen Tokens (Primärtoken) ohne Privilegien außer dem Durchqueren von Ordnern (DISABLE_MAX_PRIVILEGE), mit
        /// niedriger Integritätsstufe. Eine eingeschränkte Kopie des eigenen Tokens darf jeder Prozess für CreateProcessAsUser benutzen.
        /// </summary>
        SafeKernelHandle LowIntegrityToken(string program)
        {
            int error = Fault(@"token");
            if (error != 0) throw Failed(program, error, true);
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_DUPLICATE | TOKEN_QUERY | TOKEN_ADJUST_DEFAULT | TOKEN_ASSIGN_PRIMARY, out SafeKernelHandle own))
                throw Failed(program, Marshal.GetLastWin32Error(), true);
            SafeKernelHandle low;
            using (own)
            {
                if (!CreateRestrictedToken(own, DISABLE_MAX_PRIVILEGE, 0, IntPtr.Zero, 0, IntPtr.Zero, 0, IntPtr.Zero, out low))
                {
                    error = Marshal.GetLastWin32Error();
                    low.Dispose();
                    throw Failed(program, error, true);
                }
            }
            try
            {
                error = Fault(@"integrity");
                if (error != 0) throw Failed(program, error, true);
                if (!ConvertStringSidToSidW(@"S-1-16-4096", out IntPtr sid)) throw Failed(program, Marshal.GetLastWin32Error(), true);
                try
                {
                    var label = new TOKEN_MANDATORY_LABEL { Label = new SID_AND_ATTRIBUTES { Sid = sid, Attributes = SE_GROUP_INTEGRITY } };
                    uint size = (uint)Marshal.SizeOf<TOKEN_MANDATORY_LABEL>() + GetLengthSid(sid);
                    if (!SetTokenInformation(low, TokenIntegrityLevel, ref label, size)) throw Failed(program, Marshal.GetLastWin32Error(), true);
                }
                finally
                {
                    LocalFree(sid);
                }
                return low;
            }
            catch
            {
                low.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Legt den Prozess angehalten an (abgeschottet mit <paramref name="token"/>, sonst mit dem eigenen): ohne Fenster (eine unsichtbare
        /// Konsole wie bei <see cref="System.Diagnostics.ProcessStartInfo.CreateNoWindow"/>; ohne jede Konsole bekämen Kindprozesse einer
        /// Konsolenanwendung ein eigenes Fenster), Ein-/Ausgabe über <paramref name="pipes"/> (nur diese Griffe werden vererbt), Umgebung und
        /// Arbeitsverzeichnis nach <paramref name="limits"/>. Liefert Prozess, Hauptthread (zum Loslaufen) und Nummer.
        /// </summary>
        (SafeWaitHandle Process, SafeKernelHandle Thread, int Id) CreateSuspended(SafeKernelHandle? token, string program, IReadOnlyList<string> arguments,
            ProcessLimits limits, Pipes pipes)
        {
            var commandLine = new StringBuilder(CommandLine(program, arguments));
            string? dir = limits.WorkDir ?? Path.GetDirectoryName(program);
            if (string.IsNullOrEmpty(dir)) dir = null;
            uint flags = CREATE_SUSPENDED | CREATE_UNICODE_ENVIRONMENT | EXTENDED_STARTUPINFO_PRESENT | CREATE_NO_WINDOW | CREATE_DEFAULT_ERROR_MODE;
            IntPtr environment = Marshal.StringToHGlobalUni(EnvironmentBlock(limits.WorkDir, minimal: token != null));
            IntPtr attributes = IntPtr.Zero, handles = IntPtr.Zero;
            bool attributesReady = false;
            try
            {
                lock (StartLock)
                {
                    pipes.CreateChildEnds();
                    try
                    {
                        // nur die drei Griffe der Ein- und Ausgabe vererben, nichts sonst aus ai.TRI
                        IntPtr size = IntPtr.Zero;
                        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
                        attributes = Marshal.AllocHGlobal(size);
                        if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size)) throw Failed(program, Marshal.GetLastWin32Error(), token != null);
                        attributesReady = true;
                        IntPtr[] list = pipes.ChildHandles;
                        handles = Marshal.AllocHGlobal(IntPtr.Size * list.Length);
                        Marshal.Copy(list, 0, handles, list.Length);
                        if (!UpdateProcThreadAttribute(attributes, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, handles, IntPtr.Size * list.Length, IntPtr.Zero, IntPtr.Zero))
                            throw Failed(program, Marshal.GetLastWin32Error(), token != null);
                        var si = new STARTUPINFOEX { lpAttributeList = attributes };
                        si.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEX>();
                        si.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
                        si.StartupInfo.hStdInput = list[0];
                        si.StartupInfo.hStdOutput = list[1];
                        si.StartupInfo.hStdError = list[2];
                        PROCESS_INFORMATION pi;
                        int error = token != null ? Fault(@"create") : 0;
                        if (error == 0)
                        {
                            bool ok = token != null
                                ? CreateProcessAsUserW(token, program, commandLine, IntPtr.Zero, IntPtr.Zero, true, flags, environment, dir, ref si, out pi)
                                : CreateProcessW(program, commandLine, IntPtr.Zero, IntPtr.Zero, true, flags, environment, dir, ref si, out pi);
                            if (!ok) error = Marshal.GetLastWin32Error();
                        }
                        else pi = default;
                        if (error != 0) throw Failed(program, error, token != null);
                        return (new SafeWaitHandle(pi.hProcess, ownsHandle: true), new SafeKernelHandle(pi.hThread), pi.dwProcessId);
                    }
                    finally
                    {
                        pipes.CloseChildEnds();   // die Kopien hat jetzt der Prozess (oder es gibt keinen)
                    }
                }
            }
            finally
            {
                if (attributesReady) DeleteProcThreadAttributeList(attributes);
                if (attributes != IntPtr.Zero) Marshal.FreeHGlobal(attributes);
                if (handles != IntPtr.Zero) Marshal.FreeHGlobal(handles);
                Marshal.FreeHGlobal(environment);
            }
        }

        /// <summary>
        /// Was ein abgeschotteter Hilfsprozess aus der Umgebung von ai.TRI bekommt (Minor 10): Systemordner, Prozessor, die Programmordner und
        /// wo .NET liegt – sonst nichts. Eine Variable, in der Geheimes steht (ein Schlüssel, ein Kennwort), sähe ein übernommener Hilfsprozess
        /// sonst und könnte sie über das Netz schicken (das Netz sperrt die Abschottung nicht).
        /// </summary>
        static readonly string[] SandboxVariables =
        [
            @"SystemRoot", @"windir", @"SystemDrive", @"ComSpec", @"PATHEXT", @"OS", @"NUMBER_OF_PROCESSORS", @"PROCESSOR_ARCHITECTURE",
            @"PROCESSOR_IDENTIFIER", @"PROCESSOR_LEVEL", @"PROCESSOR_REVISION", @"ProgramFiles", @"ProgramFiles(x86)", @"ProgramW6432",
            @"CommonProgramFiles", @"CommonProgramFiles(x86)", @"CommonProgramW6432", @"ProgramData", @"ALLUSERSPROFILE",
            @"DOTNET_ROOT", @"DOTNET_ROOT(x86)", @"DOTNET_ROOT_X64", @"DOTNET_ROOT_X86", @"DOTNET_ROOT_ARM64", @"TEMP", @"TMP",
        ];

        /// <summary>
        /// Umgebung des Kindprozesses: abgeschottet (<paramref name="minimal"/>) nur <see cref="SandboxVariables"/>, sonst die von ai.TRI; dazu
        /// DOTNET_EnableDiagnostics=0, mit Arbeitsordner TEMP und TMP dorthin.
        /// </summary>
        internal static string EnvironmentBlock(string? workDir, bool minimal)
        {
            var vars = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
            {
                string key = (string)e.Key;
                if (!minimal || SandboxVariables.Contains(key, StringComparer.OrdinalIgnoreCase)) vars[key] = e.Value as string ?? "";
            }
            vars[@"DOTNET_EnableDiagnostics"] = @"0";
            if (workDir != null)
            {
                vars[@"TEMP"] = workDir;
                vars[@"TMP"] = workDir;
            }
            var sb = new StringBuilder();
            foreach (KeyValuePair<string, string> v in vars) sb.Append(v.Key).Append('=').Append(v.Value).Append('\0');
            return sb.Append('\0').ToString();
        }

        /// <summary>
        /// Befehlszeile wie bei <see cref="System.Diagnostics.ProcessStartInfo.ArgumentList"/>: das Programm in Anführungszeichen, jedes
        /// Argument nur bei Bedarf (leer, Leerraum, Anführungszeichen) in Anführungszeichen, Backslashes davor verdoppelt (CommandLineToArgvW).
        /// </summary>
        internal static string CommandLine(string program, IReadOnlyList<string> arguments)
        {
            var sb = new StringBuilder();
            sb.Append('"').Append(program).Append('"');
            foreach (string a in arguments)
            {
                sb.Append(' ');
                bool quote = a.Length == 0;
                foreach (char c in a) if (char.IsWhiteSpace(c) || c == '"') { quote = true; break; }
                if (!quote)
                {
                    sb.Append(a);
                    continue;
                }
                sb.Append('"');
                int slashes = 0;
                foreach (char c in a)
                {
                    if (c == '\\') { slashes++; continue; }
                    sb.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
                    slashes = 0;
                    sb.Append(c);
                }
                sb.Append('\\', slashes * 2).Append('"');
            }
            return sb.ToString();
        }

        /// <summary>
        /// Ein- und Ausgabe: zwei anonyme Leitungen (das Ende von ai.TRI ist nicht vererbbar) und NUL für die Fehlerausgabe. Die Enden des
        /// Kindes entstehen erst unter <see cref="StartLock"/> und werden gleich nach dem Start geschlossen.
        /// </summary>
        sealed class Pipes : IDisposable
        {
            AnonymousPipeServerStream? _input, _output;
            SafeFileHandle? _null;

            public Stream Input => _input ?? throw new ObjectDisposedException(nameof(Pipes));

            public Stream Output => _output ?? throw new ObjectDisposedException(nameof(Pipes));

            /// <summary>Griffe für das Kind: Eingabe, Ausgabe, Fehlerausgabe.</summary>
            public IntPtr[] ChildHandles =>
            [
                _input!.ClientSafePipeHandle.DangerousGetHandle(),
                _output!.ClientSafePipeHandle.DangerousGetHandle(),
                _null!.DangerousGetHandle(),
            ];

            public void CreateChildEnds()
            {
                _input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable, PipeBuffer);
                _output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable, PipeBuffer);
                var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), bInheritHandle = 1 };
                _null = CreateFileW(@"NUL", GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, ref sa, OPEN_EXISTING, 0, IntPtr.Zero);
                if (_null.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());   // in Start zur FsException
            }

            public void CloseChildEnds()
            {
                _input?.DisposeLocalCopyOfClientHandle();
                _output?.DisposeLocalCopyOfClientHandle();
                _null?.Dispose();
                _null = null;
            }

            public void Dispose()
            {
                CloseChildEnds();
                // eine nicht mehr schreibbare Eingabe (Prozess schon beendet) ist hier kein Fehler
                try { _input?.Dispose(); }
                catch (IOException) { }
                _output?.Dispose();
                _input = null;
                _output = null;
            }
        }

        /// <summary>Puffer der Leitungen (64 KB): große Anfragen gehen in wenigen Schritten durch.</summary>
        const int PipeBuffer = 64 << 10;

        sealed class Running : ILimitedProcess
        {
            readonly ProcessWait _wait;
            readonly RegisteredWaitHandle _registration;
            readonly Task _exited;
            readonly Job _job;
            readonly Pipes _pipes;
            readonly Timer? _timer;
            int _memoryLimitHit, _timeLimitHit;

            public Running(SafeWaitHandle process, int id, Job job, Pipes pipes, TimeSpan? maxRunTime)
            {
                _job = job;
                _pipes = pipes;
                Id = id;
                _wait = new ProcessWait(process);
                var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _registration = ThreadPool.RegisterWaitForSingleObject(_wait, (_, _) => exited.TrySetResult(), null, Timeout.Infinite, executeOnlyOnce: true);
                _exited = exited.Task;
                Watched = job.Watch(this);
                if (maxRunTime is { } time) _timer = new Timer(_ => OnTimeLimit(), null, time, Timeout.InfiniteTimeSpan);
            }

            public int Id { get; }
            public Stream Input => _pipes.Input;
            public Stream Output => _pipes.Output;
            public bool MemoryLimitHit => Volatile.Read(ref _memoryLimitHit) != 0;
            public bool TimeLimitHit => Volatile.Read(ref _timeLimitHit) != 0;

            /// <summary>Endet, wenn der Job keine Meldungen mehr bringt (siehe <see cref="Job.Watch"/>).</summary>
            public Task Watched { get; }

            public void OnMemoryLimit()
            {
                Volatile.Write(ref _memoryLimitHit, 1);
                Kill();
            }

            /// <summary>Zeitgrenze abgelaufen: beendet, falls er noch läuft (wer schon fertig ist, hat sie nicht erreicht).</summary>
            void OnTimeLimit()
            {
                try
                {
                    if (_wait.WaitOne(0)) return;
                }
                catch (ObjectDisposedException) { return; }
                Volatile.Write(ref _timeLimitHit, 1);
                Kill();
            }

            public async Task<int> WaitForExitAsync(CancellationToken ct)
            {
                await _exited.WaitAsync(ct).ConfigureAwait(false);
                // die Meldung „Speichergrenze“ kommt vor „kein Prozess mehr“: erst danach ist MemoryLimitHit sicher (die Meldungen sind laut
                // System nicht garantiert – länger als 2 s wird nicht gewartet)
                try { await Watched.WaitAsync(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false); }
                catch (TimeoutException) { }
                return GetExitCodeProcess(_wait.SafeWaitHandle, out uint code) ? unchecked((int)code) : -1;
            }

            public void Kill() => _job.Terminate();

            public void Dispose()
            {
                _timer?.Dispose();
                _job.Dispose();   // beendet den Prozess, falls er noch läuft (KILL_ON_JOB_CLOSE)
                _registration.Unregister(null);
                _pipes.Dispose();
                _wait.Dispose();   // schließt den Prozessgriff (erst, wenn auch die Wartestelle ihn freigegeben hat)
            }
        }

        /// <summary>Wartegriff auf das Ende des Prozesses; besitzt den Prozessgriff (signalisiert, wenn der Prozess beendet ist).</summary>
        sealed class ProcessWait : WaitHandle
        {
            public ProcessWait(SafeWaitHandle process) => SafeWaitHandle = process;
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

            /// <summary>
            /// Legt den Job an: Speichergrenze, Beenden beim Schließen, kein Fehlerdialog; <paramref name="sandboxed"/> zusätzlich höchstens ein
            /// Prozess und die UI-Grenzen; <paramref name="lowPriority"/> die Prioritätsklasse „niedriger als normal“ für jeden Prozess im Job
            /// (er kann sie nicht selbst ändern). Fehler: <see cref="FsException"/>.
            /// </summary>
            public static Job Create(long maxMemory, bool sandboxed, bool lowPriority, Func<string, int> fault, string program)
            {
                SafeKernelHandle job = CreateJobObject(IntPtr.Zero, null);
                if (job.IsInvalid)
                {
                    int error = Marshal.GetLastWin32Error();
                    job.Dispose();
                    throw Failed(program, error, false);
                }
                SafeKernelHandle port = CreateIoCompletionPort(new IntPtr(-1), IntPtr.Zero, UIntPtr.Zero, 1);
                if (port.IsInvalid)
                {
                    int error = Marshal.GetLastWin32Error();
                    port.Dispose();
                    job.Dispose();
                    throw Failed(program, error, false);
                }
                try
                {
                    var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
                    {
                        BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
                        {
                            LimitFlags = JOB_OBJECT_LIMIT_PROCESS_MEMORY | JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE | JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION
                                | (sandboxed ? JOB_OBJECT_LIMIT_ACTIVE_PROCESS : 0) | (lowPriority ? JOB_OBJECT_LIMIT_PRIORITY_CLASS : 0),
                            ActiveProcessLimit = sandboxed ? 1u : 0u,
                            PriorityClass = lowPriority ? BELOW_NORMAL_PRIORITY_CLASS : 0,
                        },
                        ProcessMemoryLimit = (UIntPtr)(ulong)maxMemory,
                    };
                    if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref limits, (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
                        throw Failed(program, Marshal.GetLastWin32Error(), sandboxed);
                    if (sandboxed)
                    {
                        var ui = new JOBOBJECT_BASIC_UI_RESTRICTIONS
                        {
                            UIRestrictionsClass = JOB_OBJECT_UILIMIT_DESKTOP | JOB_OBJECT_UILIMIT_DISPLAYSETTINGS | JOB_OBJECT_UILIMIT_EXITWINDOWS
                                | JOB_OBJECT_UILIMIT_GLOBALATOMS | JOB_OBJECT_UILIMIT_HANDLES | JOB_OBJECT_UILIMIT_READCLIPBOARD
                                | JOB_OBJECT_UILIMIT_WRITECLIPBOARD | JOB_OBJECT_UILIMIT_SYSTEMPARAMETERS,
                        };
                        int error = fault(@"job");
                        if (error == 0 && !SetInformationJobObject(job, JobObjectBasicUIRestrictions, ref ui, (uint)Marshal.SizeOf<JOBOBJECT_BASIC_UI_RESTRICTIONS>()))
                            error = Marshal.GetLastWin32Error();
                        if (error != 0) throw Failed(program, error, true);
                    }
                    var assoc = new JOBOBJECT_ASSOCIATE_COMPLETION_PORT { CompletionKey = IntPtr.Zero, CompletionPort = port.DangerousGetHandle() };
                    if (!SetInformationJobObject(job, JobObjectAssociateCompletionPortInformation, ref assoc, (uint)Marshal.SizeOf<JOBOBJECT_ASSOCIATE_COMPLETION_PORT>()))
                        throw Failed(program, Marshal.GetLastWin32Error(), sandboxed);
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

        const int JobObjectBasicUIRestrictions = 4;
        const int JobObjectAssociateCompletionPortInformation = 7;
        const int JobObjectExtendedLimitInformation = 9;
        const uint JOB_OBJECT_LIMIT_ACTIVE_PROCESS = 0x8;
        const uint JOB_OBJECT_LIMIT_PRIORITY_CLASS = 0x20;   // LimitFlags (nicht JOB_OBJECT_UILIMIT_GLOBALATOMS, das gehört zu den UI-Grenzen)
        const uint JOB_OBJECT_LIMIT_PROCESS_MEMORY = 0x100;
        const uint JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION = 0x400;
        const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;
        const uint JOB_OBJECT_UILIMIT_HANDLES = 0x1;
        const uint JOB_OBJECT_UILIMIT_READCLIPBOARD = 0x2;
        const uint JOB_OBJECT_UILIMIT_WRITECLIPBOARD = 0x4;
        const uint JOB_OBJECT_UILIMIT_SYSTEMPARAMETERS = 0x8;
        const uint JOB_OBJECT_UILIMIT_DISPLAYSETTINGS = 0x10;
        const uint JOB_OBJECT_UILIMIT_GLOBALATOMS = 0x20;
        const uint JOB_OBJECT_UILIMIT_DESKTOP = 0x40;
        const uint JOB_OBJECT_UILIMIT_EXITWINDOWS = 0x80;
        const uint JOB_OBJECT_MSG_ACTIVE_PROCESS_ZERO = 4;
        const uint JOB_OBJECT_MSG_PROCESS_MEMORY_LIMIT = 9;

        const uint TOKEN_ASSIGN_PRIMARY = 0x1, TOKEN_DUPLICATE = 0x2, TOKEN_QUERY = 0x8, TOKEN_ADJUST_DEFAULT = 0x80;
        const uint DISABLE_MAX_PRIVILEGE = 0x1;
        const int TokenIntegrityLevel = 25;
        const uint SE_GROUP_INTEGRITY = 0x20;

        const uint CREATE_SUSPENDED = 0x4, CREATE_NO_WINDOW = 0x8000000, BELOW_NORMAL_PRIORITY_CLASS = 0x4000, CREATE_UNICODE_ENVIRONMENT = 0x400,
            EXTENDED_STARTUPINFO_PRESENT = 0x80000, CREATE_DEFAULT_ERROR_MODE = 0x4000000;
        const int STARTF_USESTDHANDLES = 0x100;
        static readonly IntPtr PROC_THREAD_ATTRIBUTE_HANDLE_LIST = new(0x20002);

        const uint GENERIC_WRITE = 0x40000000, FILE_SHARE_READ = 0x1, FILE_SHARE_WRITE = 0x2, OPEN_EXISTING = 3;

        const uint SDDL_REVISION_1 = 1;
        const int SE_FILE_OBJECT = 1;
        const uint LABEL_SECURITY_INFORMATION = 0x10;
        const int ERROR_INVALID_PARAMETER = 87;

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
        struct JOBOBJECT_BASIC_UI_RESTRICTIONS
        {
            public uint UIRestrictionsClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct JOBOBJECT_ASSOCIATE_COMPLETION_PORT
        {
            public IntPtr CompletionKey;
            public IntPtr CompletionPort;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SID_AND_ATTRIBUTES
        {
            public IntPtr Sid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct TOKEN_MANDATORY_LABEL
        {
            public SID_AND_ATTRIBUTES Label;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct STARTUPINFO
        {
            public int cb;
            public IntPtr lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct STARTUPINFOEX
        {
            public STARTUPINFO StartupInfo;
            public IntPtr lpAttributeList;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SECURITY_ATTRIBUTES
        {
            public int nLength;
            public IntPtr lpSecurityDescriptor;
            public int bInheritHandle;
        }

        sealed class SafeKernelHandle() : SafeHandleZeroOrMinusOneIsInvalid(true)
        {
            public SafeKernelHandle(IntPtr handle) : this() => SetHandle(handle);

            protected override bool ReleaseHandle() => CloseHandle(handle);
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeKernelHandle CreateJobObject(IntPtr attributes, string? name);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(SafeHandle job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(SafeHandle job, int infoClass, ref JOBOBJECT_BASIC_UI_RESTRICTIONS info, uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(SafeHandle job, int infoClass, ref JOBOBJECT_ASSOCIATE_COMPLETION_PORT info, uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AssignProcessToJobObject(SafeHandle job, SafeHandle process);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool TerminateJobObject(SafeHandle job, uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern SafeKernelHandle CreateIoCompletionPort(IntPtr fileHandle, IntPtr existingPort, UIntPtr key, uint threads);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetQueuedCompletionStatus(SafeHandle port, out uint bytes, out UIntPtr key, out IntPtr overlapped, uint milliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool PostQueuedCompletionStatus(SafeHandle port, uint bytes, UIntPtr key, IntPtr overlapped);

        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr LocalFree(IntPtr mem);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool OpenProcessToken(IntPtr process, uint access, out SafeKernelHandle token);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool CreateRestrictedToken(SafeHandle existing, uint flags, uint disableSidCount, IntPtr sidsToDisable, uint deletePrivilegeCount,
            IntPtr privilegesToDelete, uint restrictedSidCount, IntPtr sidsToRestrict, out SafeKernelHandle newToken);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool ConvertStringSidToSidW(string sid, out IntPtr psid);

        [DllImport("advapi32.dll")]
        static extern uint GetLengthSid(IntPtr sid);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool SetTokenInformation(SafeHandle token, int infoClass, ref TOKEN_MANDATORY_LABEL info, uint length);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool CreateProcessAsUserW(SafeHandle token, string application, StringBuilder commandLine, IntPtr processAttributes,
            IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string? currentDirectory, ref STARTUPINFOEX startupInfo,
            out PROCESS_INFORMATION processInformation);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool CreateProcessW(string application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
            bool inheritHandles, uint flags, IntPtr environment, string? currentDirectory, ref STARTUPINFOEX startupInfo,
            out PROCESS_INFORMATION processInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous,
            IntPtr returnSize);

        [DllImport("kernel32.dll")]
        static extern void DeleteProcThreadAttributeList(IntPtr list);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern uint ResumeThread(SafeHandle thread);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool TerminateProcess(SafeHandle process, uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetExitCodeProcess(SafeHandle process, out uint exitCode);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, ref SECURITY_ATTRIBUTES sa, uint creation, uint flags, IntPtr template);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, uint revision, out IntPtr sd, IntPtr size);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool GetSecurityDescriptorSacl(IntPtr sd, out bool present, out IntPtr sacl, out bool defaulted);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern uint SetNamedSecurityInfoW(string name, int objectType, uint securityInfo, IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl);
    }
}
