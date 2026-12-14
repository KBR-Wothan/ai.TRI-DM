using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using ComTypes = System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Platform.Windows
{
    /// <summary>
    /// Das Eigenschaftenfenster des Explorers: für einen Pfad über ShellExecuteEx mit dem Verb „properties“, für mehrere (Einträge eines
    /// Ordners) ein gemeinsames über SHMultiFileProperties. Angefordert wird auf einem eigenen STA-Faden mit Nachrichtenschleife, der lebt, bis
    /// das Fenster zu ist (die Shell öffnet es teils auf diesem Faden, teils auf einem eigenen – die Auswahl des gemeinsamen Fensters gehört
    /// aber diesem Faden und muss so lange erreichbar bleiben). Der Aufrufer wartet nur auf das Anfordern, höchstens 5 s.
    /// </summary>
    [SupportedOSPlatform("windows")]
    static class WinProperties
    {
        /// <summary>So lange wartet <see cref="Show"/> auf das Anfordern (Netzlaufwerk, Erweiterung).</summary>
        static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

        /// <summary>So lange wartet der Faden auf das Erscheinen des Fensters, bevor er endet.</summary>
        static readonly TimeSpan SheetGrace = TimeSpan.FromSeconds(10);

        static readonly Guid IidDataObject = new("0000010e-0000-0000-C000-000000000046");

        const uint SEE_MASK_INVOKEIDLIST = 0x0000000C, SEE_MASK_NOASYNC = 0x00000100, SEE_MASK_FLAG_NO_UI = 0x00000400;
        const int SW_SHOW = 5;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHELLEXECUTEINFO
        {
            public int cbSize;
            public uint fMask;
            public IntPtr hwnd;
            public string? lpVerb;
            public string? lpFile;
            public string? lpParameters;
            public string? lpDirectory;
            public int nShow;
            public IntPtr hInstApp;
            public IntPtr lpIDList;
            public string? lpClass;
            public IntPtr hkeyClass;
            public uint dwHotKey;
            public IntPtr hIconOrMonitor;
            public IntPtr hProcess;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO info);
        [DllImport("shell32.dll")]
        // als IDataObject gereicht (nicht als IUnknown): die Funktion ruft die Methoden über diesen Zeiger auf
        static extern int SHMultiFileProperties([MarshalAs(UnmanagedType.Interface)] ComTypes.IDataObject dataObject, uint flags);

        /// <summary>Haken für Tests; jeder läuft auf dem STA-Faden.</summary>
        internal sealed class TestHooks
        {
            /// <summary>Vor dem Auflösen der Pfade (Test: eine Shell, die nicht antwortet).</summary>
            public Action? BeforeRequest;
            /// <summary>
            /// Gesetzt: statt das Fenster anzufordern – bekommt bei mehreren Pfaden die Auswahl als IDataObject (bei einem null). Der Faden
            /// endet danach gleich.
            /// </summary>
            public Action<ComTypes.IDataObject?>? Request;
            /// <summary>Am Ende des Fadens, nachdem alles freigegeben ist.</summary>
            public Action? Exited;
        }

        /// <summary>
        /// Fordert das Fenster an und kehrt zurück, sobald das geschehen ist (das Fenster bleibt offen). Fehler (Pfad fehlt …):
        /// <see cref="FsException"/>; antwortet die Shell nicht binnen 5 s, ebenso – der Faden ist dann aufgegeben: er fordert nichts mehr an
        /// (hing er schon im Anfordern, kann das Fenster noch erscheinen), ein späterer Fehler kommt nur ins Protokoll; er räumt selbst auf.
        /// </summary>
        public static void Show(IReadOnlyList<string> paths) => Show(paths, hooks: null);

        internal static void Show(IReadOnlyList<string> paths, TestHooks? hooks)
        {
            if (paths.Count == 0) return;
            string[] items = paths.ToArray();
            var requested = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
            int abandoned = 0;
            ShellNative.StartSta(@"ai.TRI Eigenschaften", () =>
            {
                HashSet<IntPtr> before = ShellNative.ShellWindows();
                ShellSelection? selection = null;
                object? data = null;
                try
                {
                    hooks?.BeforeRequest?.Invoke();
                    if (Volatile.Read(ref abandoned) != 0) return;   // aufgegeben: nichts mehr anfordern
                    if (items.Length == 1)
                    {
                        if (hooks?.Request is { } request) request(null);
                        else ShowOne(items[0]);
                    }
                    else
                    {
                        selection = ShellSelection.Create(items);
                        data = selection.UiObject(IntPtr.Zero, IidDataObject);
                        if (data is not ComTypes.IDataObject dataObject) throw Error(data == null ? selection.Error : unchecked((int)0x80004002), items[0]);
                        if (Volatile.Read(ref abandoned) != 0) return;
                        if (hooks?.Request is { } request) request(dataObject);
                        else
                        {
                            int hr = SHMultiFileProperties(dataObject, 0);
                            if (hr < 0) throw Error(hr, items[0]);
                        }
                    }
                    requested.TrySetResult(null);
                    if (hooks?.Request == null) ShellNative.PumpWhileShellWindows(before, SheetGrace);
                }
                catch (Exception e)
                {
                    if (!requested.TrySetResult(e) || Volatile.Read(ref abandoned) != 0) throw;   // niemand wartet mehr: ins Protokoll
                }
                finally
                {
                    if (data != null) Marshal.FinalReleaseComObject(data);
                    selection?.Dispose();
                    hooks?.Exited?.Invoke();
                }
            });
            if (!requested.Task.Wait(RequestTimeout))
            {
                Volatile.Write(ref abandoned, 1);
                throw new FsException(FsError.Other, items[0], L.T("Das Eigenschaftenfenster antwortet nicht (z. B. Netzlaufwerk) – später erneut versuchen."));
            }
            if (requested.Task.Result is { } error) ExceptionDispatchInfo.Throw(error);
        }

        static void ShowOne(string path)
        {
            var info = new SHELLEXECUTEINFO
            {
                cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
                fMask = SEE_MASK_INVOKEIDLIST | SEE_MASK_NOASYNC | SEE_MASK_FLAG_NO_UI,
                lpVerb = @"properties",
                lpFile = path,
                nShow = SW_SHOW,
            };
            if (!ShellExecuteEx(ref info)) throw WinErrors.Make(Marshal.GetLastWin32Error(), path);
        }

        static FsException Error(int hresult, string path)
        {
            int win32 = ShellNative.Win32From(hresult);
            return win32 != 0 ? WinErrors.Make(win32, path) : new FsException(FsError.Other, path, Marshal.GetExceptionForHR(hresult)?.Message ?? hresult.ToString(@"X8", System.Globalization.CultureInfo.InvariantCulture));
        }
    }
}
