using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Platform.Windows
{
    // Reihenfolge wie in der vtable; abgeleitete Schnittstellen wiederholen die Methoden der Basis (klassisches COM-Interop)
    [ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, uint index, uint firstId, uint lastId, uint flags);
        [PreserveSig] int InvokeCommand(ref WinContextMenu.InvokeInfo info);
        [PreserveSig] int GetCommandString(UIntPtr id, uint type, IntPtr reserved, IntPtr name, uint max);
    }

    [ComImport, Guid("000214f4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu2
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, uint index, uint firstId, uint lastId, uint flags);
        [PreserveSig] int InvokeCommand(ref WinContextMenu.InvokeInfo info);
        [PreserveSig] int GetCommandString(UIntPtr id, uint type, IntPtr reserved, IntPtr name, uint max);
        [PreserveSig] int HandleMenuMsg(uint msg, IntPtr wParam, IntPtr lParam);
    }

    [ComImport, Guid("bcfce0a0-ec17-11d0-8d10-00a0c90f2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu3
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, uint index, uint firstId, uint lastId, uint flags);
        [PreserveSig] int InvokeCommand(ref WinContextMenu.InvokeInfo info);
        [PreserveSig] int GetCommandString(UIntPtr id, uint type, IntPtr reserved, IntPtr name, uint max);
        [PreserveSig] int HandleMenuMsg(uint msg, IntPtr wParam, IntPtr lParam);
        [PreserveSig] int HandleMenuMsg2(uint msg, IntPtr wParam, IntPtr lParam, out IntPtr result);
    }

    /// <summary>
    /// „Weitere Optionen (Windows)“ (Festlegung 7): das Kontextmenü des Explorers für Einträge eines Ordners. Je Aufruf ein eigener STA-Faden mit
    /// verborgenem Fenster, dessen Fensterprozedur die Menünachrichten an IContextMenu2/3 weiterreicht (Untermenüs wie „Senden an“, „Öffnen
    /// mit“). Aufbau: SHParseDisplayName → SHBindToParent → IShellFolder.GetUIObjectOf(IContextMenu) (freie Fläche: SHBindToObject des Ordners →
    /// CreateViewObject(IContextMenu)) → QueryContextMenu(CMF_NORMAL | CMF_EXPLORE, mit Umschalt+Rechtsklick dazu CMF_EXTENDEDVERBS)
    /// mit 5 s Zeitgrenze – danach <see cref="SystemMenuResult.TimedOut"/>, und der Faden wird aufgegeben (nicht abgewartet); ein
    /// aufgegebener Faden zeigt nichts mehr und führt nichts aus, er räumt nur noch auf. Dann TrackPopupMenuEx(TPM_RETURNCMD) und
    /// InvokeCommand; das Ergebnis steht fest, sobald das Menü zu ist (die Ausführung selbst läuft danach weiter auf dem Faden). Alle
    /// COM-Objekte entstehen und sterben auf diesem Faden; der Aufrufer wartet nie (nur über die Aufgabe).
    /// <para>
    /// Das verborgene Fenster hat keinen Besitzer: ein Besitzer auf einem anderen Faden (dem UI-Thread) verbände die Eingabewarteschlangen,
    /// und eine hängende Erweiterung legte dann die Oberfläche lahm. Das Hauptfenster (<c>owner</c>) wird nach dem Menü nur wieder aktiv gemacht
    /// – und nur, wenn der Nutzer nicht inzwischen in ein anderes Programm gewechselt ist (<see cref="ShouldReactivate"/>).
    /// </para>
    /// </summary>
    [SupportedOSPlatform("windows")]
    static class WinContextMenu
    {
        /// <summary>So lange darf der Aufbau des Menüs dauern.</summary>
        internal static readonly TimeSpan BuildTimeout = TimeSpan.FromSeconds(5);

        /// <summary>So lange bleibt der Faden nach dem Ausführen mindestens, falls ein Befehl noch ein Fenster öffnet.</summary>
        static readonly TimeSpan AfterInvokeGrace = TimeSpan.FromSeconds(3);

        const uint FirstId = 1, LastId = 0x7FFF;
        internal const uint CMF_NORMAL = 0, CMF_EXPLORE = 0x4, CMF_EXTENDEDVERBS = 0x100;
        const uint TPM_RETURNCMD = 0x0100, TPM_RIGHTBUTTON = 0x0002;
        const uint CMIC_MASK_UNICODE = 0x4000, CMIC_MASK_PTINVOKE = 0x20000000;
        const int SW_SHOWNORMAL = 1;
        const uint WM_NULL = 0, WM_INITMENUPOPUP = 0x0117, WM_DRAWITEM = 0x002B, WM_MEASUREITEM = 0x002C, WM_MENUCHAR = 0x0120;
        /// <summary>Eigene Nachricht: Menü schließen (Abbruch über den Token).</summary>
        const uint WM_CLOSEMENU = 0x8000 + 0x51;   // WM_APP + …

        static readonly Guid IidContextMenu = new("000214e4-0000-0000-c000-000000000046");

        /// <summary>CMINVOKECOMMANDINFOEX.</summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct InvokeInfo
        {
            public int cbSize;
            public uint fMask;
            public IntPtr hwnd;
            public IntPtr lpVerb;
            public IntPtr lpParameters;
            public IntPtr lpDirectory;
            public int nShow;
            public uint dwHotKey;
            public IntPtr hIcon;
            public IntPtr lpTitle;
            public IntPtr lpVerbW;
            public IntPtr lpParametersW;
            public IntPtr lpDirectoryW;
            public IntPtr lpTitleW;
            public int ptX, ptY;
        }

        /// <summary>Was aufgebaut wurde: Zahl der Einträge, Menü der freien Fläche eines Ordners, Flags von QueryContextMenu.</summary>
        internal readonly record struct BuildInfo(int Items, bool Background, uint Flags);

        /// <summary>Haken für Tests; jeder läuft auf dem STA-Faden.</summary>
        internal sealed class TestHooks
        {
            /// <summary>Vor dem Aufbau (Test: ein hängender Aufbau).</summary>
            public Action? BeforeBuild;
            /// <summary>Gesetzt: statt der Anzeige – bekommt, was aufgebaut wurde; danach wartet der Faden auf den Abbruch (Ergebnis Dismissed).</summary>
            public Action<BuildInfo>? Built;
            /// <summary>Unmittelbar vor der Anzeige (ein aufgegebener Faden kommt nie hierher).</summary>
            public Action? Showing;
            /// <summary>Am Ende des Fadens, nachdem alles freigegeben ist.</summary>
            public Action? Exited;
        }

        /// <param name="options">
        /// <see cref="SystemMenuOptions.Background"/>: <paramref name="paths"/> ist genau ein Ordner; gebaut wird das Menü seiner freien Fläche
        /// (IShellFolder.CreateViewObject(IContextMenu) des Ordners selbst), nie das des Ordners als Eintrag. <see cref="SystemMenuOptions.ExtendedVerbs"/>:
        /// zusätzlich CMF_EXTENDEDVERBS.
        /// </param>
        public static Task<SystemMenuResult> ShowAsync(IReadOnlyList<string> paths, nint owner, int x, int y, SystemMenuOptions options, CancellationToken ct)
            => ShowAsync(paths, owner, x, y, options, ct, hooks: null);

        internal static async Task<SystemMenuResult> ShowAsync(IReadOnlyList<string> paths, nint owner, int x, int y, SystemMenuOptions options,
            CancellationToken ct, TestHooks? hooks)
        {
            if (paths.Count == 0) return SystemMenuResult.Unavailable;
            if (ct.IsCancellationRequested) return SystemMenuResult.Dismissed;
            bool background = (options & SystemMenuOptions.Background) != 0;
            uint flags = CMF_NORMAL | CMF_EXPLORE | ((options & SystemMenuOptions.ExtendedVerbs) != 0 ? CMF_EXTENDEDVERBS : 0);
            var call = new Call(background ? [paths[0]] : paths.ToArray(), background, flags, owner, x, y, hooks);
            ShellNative.StartSta(@"ai.TRI Windows-Menü", call.Run);
            using (var stopWait = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                Task wait = Task.Delay(BuildTimeout, stopWait.Token);
                if (await Task.WhenAny(call.Built, wait).ConfigureAwait(false) != call.Built && call.Abandon())
                    return ct.IsCancellationRequested ? SystemMenuResult.Dismissed : SystemMenuResult.TimedOut;
                stopWait.Cancel();
            }
            using (ct.Register(call.Cancel))
                return await call.Result.ConfigureAwait(false);
        }

        /// <summary>Ein Aufruf: Zustand zwischen dem STA-Faden und dem Aufrufer.</summary>
        sealed class Call(string[] paths, bool background, uint flags, nint owner, int x, int y, TestHooks? hooks)
        {
            const int Building = 0, Showing = 1, Abandoned = 2;
            int _state;
            volatile bool _cancelled;
            IntPtr _hwnd;
            readonly TaskCompletionSource _built = new(TaskCreationOptions.RunContinuationsAsynchronously);
            readonly TaskCompletionSource<SystemMenuResult> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public Task Built => _built.Task;
            public Task<SystemMenuResult> Result => _result.Task;

            /// <summary>Der Aufbau dauert zu lange: aufgeben. False, wenn er gerade fertig wurde (dann gilt das Menü).</summary>
            public bool Abandon() => Interlocked.CompareExchange(ref _state, Abandoned, Building) == Building;

            /// <summary>Abbruch (Token): ein offenes Menü schließen, nichts ausführen.</summary>
            public void Cancel()
            {
                _cancelled = true;
                IntPtr h = Volatile.Read(ref _hwnd);
                if (h != IntPtr.Zero) PostMessage(h, WM_CLOSEMENU, IntPtr.Zero, IntPtr.Zero);
            }

            bool Gone => _cancelled || Volatile.Read(ref _state) == Abandoned;

            /// <summary>Auf dem STA-Faden: aufbauen, zeigen, ausführen; zuletzt alles freigeben – auch, wenn der Faden aufgegeben wurde.</summary>
            public void Run()
            {
                IntPtr hwnd = IntPtr.Zero, menu = IntPtr.Zero;
                ShellSelection? selection = null;
                object? cm = null;
                try
                {
                    hooks?.BeforeBuild?.Invoke();
                    IContextMenu? icm = null;
                    if (!Gone)
                    {
                        hwnd = MenuWindow.Create();
                        Volatile.Write(ref _hwnd, hwnd);
                        // freie Fläche: die Ansicht des Ordners selbst; sonst die Einträge über ihren Ordner
                        selection = background ? ShellSelection.ForFolder(paths[0]) : ShellSelection.Create(paths);
                        cm = Gone ? null : background ? selection.ViewObject(hwnd, IidContextMenu) : selection.UiObject(hwnd, IidContextMenu);
                        menu = CreatePopupMenu();
                        if (cm is IContextMenu built && !Gone && menu != IntPtr.Zero
                            && built.QueryContextMenu(menu, 0, FirstId, LastId, flags) >= 0 && GetMenuItemCount(menu) > 0)
                            icm = built;
                    }
                    // wer zuerst kommt: fertig gebaut oder vom Aufrufer aufgegeben (dann nichts zeigen, nur aufräumen)
                    if (Interlocked.CompareExchange(ref _state, Showing, Building) != Building) return;
                    _built.TrySetResult();
                    if (icm == null)
                    {
                        _result.TrySetResult(SystemMenuResult.Unavailable);
                        return;
                    }
                    MenuWindow.Current = cm;
                    if (hooks?.Built is { } onBuilt)
                    {
                        onBuilt(new BuildInfo(GetMenuItemCount(menu), background, flags));
                        ShellNative.PumpUntil(() => _cancelled);
                        _result.TrySetResult(SystemMenuResult.Dismissed);
                        return;
                    }
                    if (Gone)
                    {
                        _result.TrySetResult(SystemMenuResult.Dismissed);
                        return;
                    }
                    hooks?.Showing?.Invoke();
                    SetForegroundWindow(hwnd);   // sonst schließt ein Klick daneben das Menü nicht
                    uint id = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, x, y, hwnd, IntPtr.Zero);
                    PostMessage(hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
                    if (ShouldReactivate(owner, GetForegroundWindow(), hwnd)) SetForegroundWindow(owner);
                    if (id < FirstId || Gone)
                    {
                        _result.TrySetResult(SystemMenuResult.Dismissed);
                        return;
                    }
                    HashSet<IntPtr> before = ShellNative.ShellWindows();
                    _result.TrySetResult(SystemMenuResult.Done);
                    Invoke(icm, id - FirstId, hwnd);
                    ShellNative.PumpWhileShellWindows(before, AfterInvokeGrace);
                }
                catch (Exception)
                {
                    _result.TrySetResult(SystemMenuResult.Unavailable);   // im Aufbau gescheitert; später ist das Ergebnis schon gesetzt
                    throw;   // ins Protokoll (ShellNative.StartSta)
                }
                finally
                {
                    MenuWindow.Current = null;
                    Volatile.Write(ref _hwnd, IntPtr.Zero);
                    if (cm != null) Marshal.FinalReleaseComObject(cm);
                    selection?.Dispose();
                    if (menu != IntPtr.Zero) DestroyMenu(menu);
                    if (hwnd != IntPtr.Zero) DestroyWindow(hwnd);
                    _built.TrySetResult();
                    _result.TrySetResult(SystemMenuResult.Dismissed);   // nach einer Ausnahme: der Aufrufer wartet nie ewig
                    hooks?.Exited?.Invoke();
                }
            }

            /// <summary>
            /// Führt den gewählten Eintrag aus (Verb als Nummer, als Arbeitsordner der Ordner der Einträge bzw. bei der freien Fläche der Ordner
            /// selbst, Stelle des Menüs).
            /// </summary>
            void Invoke(IContextMenu cm, uint offset, IntPtr hwnd)
            {
                string dir = background ? paths[0] : System.IO.Path.GetDirectoryName(paths[0]) ?? paths[0];
                IntPtr dirA = Marshal.StringToHGlobalAnsi(dir), dirW = Marshal.StringToHGlobalUni(dir);
                try
                {
                    var info = new InvokeInfo
                    {
                        cbSize = Marshal.SizeOf<InvokeInfo>(),
                        fMask = CMIC_MASK_UNICODE | CMIC_MASK_PTINVOKE,
                        hwnd = hwnd,
                        lpVerb = (IntPtr)offset,
                        lpVerbW = (IntPtr)offset,
                        lpDirectory = dirA,
                        lpDirectoryW = dirW,
                        nShow = SW_SHOWNORMAL,
                        ptX = x,
                        ptY = y,
                    };
                    int hr = cm.InvokeCommand(ref info);
                    if (hr < 0) System.Diagnostics.Trace.TraceWarning(@"InvokeCommand: 0x" + hr.ToString(@"X8", System.Globalization.CultureInfo.InvariantCulture));
                }
                finally
                {
                    Marshal.FreeHGlobal(dirA);
                    Marshal.FreeHGlobal(dirW);
                }
            }
        }

        /// <summary>Das verborgene Fenster je Faden; seine Prozedur reicht die Menünachrichten an das Kontextmenü dieses Fadens weiter.</summary>
        static class MenuWindow
        {
            const string ClassName = @"aitri.ShellMenu";
            const uint WS_POPUP = 0x80000000, WS_EX_TOOLWINDOW = 0x00000080;

            delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            struct WNDCLASSEX
            {
                public int cbSize;
                public uint style;
                public IntPtr lpfnWndProc;
                public int cbClsExtra, cbWndExtra;
                public IntPtr hInstance, hIcon, hCursor, hbrBackground;
                public string? lpszMenuName;
                public string lpszClassName;
                public IntPtr hIconSm;
            }

            [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
            [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int w, int h,
                IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
            [DllImport("user32.dll")]
            static extern bool EndMenu();
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
            static extern IntPtr GetModuleHandle(string? name);

            static readonly WndProcDelegate Proc = WndProc;   // bleibt am Leben, solange es die Klasse gibt
            static readonly object Lock = new();
            static bool _registered;

            /// <summary>Das Kontextmenü dieses Fadens (IContextMenu2/3), solange das Menü offen ist.</summary>
            [ThreadStatic] public static object? Current;

            public static IntPtr Create()
            {
                IntPtr instance = GetModuleHandle(null);
                lock (Lock)
                {
                    if (!_registered)
                    {
                        var wc = new WNDCLASSEX
                        {
                            cbSize = Marshal.SizeOf<WNDCLASSEX>(),
                            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(Proc),
                            hInstance = instance,
                            lpszClassName = ClassName,
                        };
                        if (RegisterClassEx(ref wc) == 0) throw new System.ComponentModel.Win32Exception();
                        _registered = true;
                    }
                }
                IntPtr hwnd = CreateWindowEx(WS_EX_TOOLWINDOW, ClassName, string.Empty, WS_POPUP, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
                return hwnd != IntPtr.Zero ? hwnd : throw new System.ComponentModel.Win32Exception();
            }

            static IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
            {
                try
                {
                    if (msg == WM_CLOSEMENU)
                    {
                        EndMenu();
                        return IntPtr.Zero;
                    }
                    if (msg is WM_INITMENUPOPUP or WM_DRAWITEM or WM_MEASUREITEM or WM_MENUCHAR)
                    {
                        if (Current is IContextMenu3 cm3)
                        {
                            if (cm3.HandleMenuMsg2(msg, wParam, lParam, out IntPtr result) >= 0) return result;
                        }
                        else if (Current is IContextMenu2 cm2 && msg != WM_MENUCHAR && cm2.HandleMenuMsg(msg, wParam, lParam) >= 0)
                            return msg == WM_INITMENUPOPUP ? IntPtr.Zero : (IntPtr)1;
                    }
                }
                catch (Exception e)
                {
                    // eine Ausnahme darf nie in den Code des Systems laufen
                    System.Diagnostics.Trace.TraceWarning(@"Windows-Menü: " + e.Message);
                }
                return DefWindowProc(hwnd, msg, wParam, lParam);
            }
        }

        /// <summary>
        /// Nach dem Menü das Hauptfenster wieder aktiv machen? Nur, wenn der Nutzer nicht inzwischen in ein anderes Programm gewechselt ist:
        /// vorn ist niemand, das verborgene Menüfenster oder ein Fenster dieses Prozesses.
        /// </summary>
        internal static bool ShouldReactivate(nint owner, IntPtr foreground, IntPtr menuWindow)
            => owner != 0 && (foreground == IntPtr.Zero || foreground == menuWindow || ShellNative.IsOwnProcessWindow(foreground));

        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll")]
        static extern bool DestroyMenu(IntPtr menu);
        [DllImport("user32.dll")]
        static extern int GetMenuItemCount(IntPtr menu);
        [DllImport("user32.dll")]
        static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        static extern bool DestroyWindow(IntPtr hwnd);
    }
}
