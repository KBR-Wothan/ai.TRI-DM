using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Aitri.Platform.Windows
{
    /// <summary>
    /// Bezeichnung (Mandatory Label) eines Kernobjekts über sein Handle setzen und lesen. .NET kann sie nicht abbilden:
    /// PipeSecurity verwirft die Label-ACE beim Einlesen einer SDDL, und eine leere SACL beim Anlegen verlangt ein Recht, das
    /// ein normaler Benutzer nicht hat. Gebraucht für die Kennwort-Pipe der Cloud-Anmeldung (Aitri.Resilienz.PasswordPipe).
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static class WinIntegrityLabel
    {
        /// <summary>Mittlere Integrität; Prozesse darunter dürfen weder lesen noch schreiben noch ausführen.</summary>
        public const string MediumNoReadUp = @"S:(ML;;NWNRNX;;;ME)";

        const int SeKernelObject = 6;
        const int LabelSecurityInformation = 0x10;
        const int SddlRevision1 = 1;

        /// <summary>Setzt die Bezeichnung (SDDL nur mit S:-Teil, z. B. <see cref="MediumNoReadUp"/>). Das Handle braucht
        /// WRITE_OWNER. Wirft <see cref="Win32Exception"/>, wenn es nicht geht.</summary>
        public static void Apply(SafeHandle handle, string labelSddl)
        {
            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(labelSddl, SddlRevision1, out IntPtr sd, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                if (!GetSecurityDescriptorSacl(sd, out bool present, out IntPtr sacl, out _) || !present)
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                int err = SetSecurityInfo(handle, SeKernelObject, LabelSecurityInformation, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, sacl);
                if (err != 0) throw new Win32Exception(err);
            }
            finally { LocalFree(sd); }
        }

        /// <summary>Die Bezeichnung des Objekts als SDDL (z. B. "S:(ML;;NWNRNX;;;ME)"); leer ohne Bezeichnung. Das Handle braucht
        /// READ_CONTROL.</summary>
        public static string Read(SafeHandle handle)
        {
            int err = GetSecurityInfo(handle, SeKernelObject, LabelSecurityInformation, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out IntPtr sd);
            if (err != 0) throw new Win32Exception(err);
            try
            {
                if (!ConvertSecurityDescriptorToStringSecurityDescriptorW(sd, SddlRevision1, LabelSecurityInformation, out IntPtr str, IntPtr.Zero))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                try { return Marshal.PtrToStringUni(str) ?? ""; }
                finally { LocalFree(str); }
            }
            finally { LocalFree(sd); }
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, int revision, out IntPtr sd, IntPtr size);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool ConvertSecurityDescriptorToStringSecurityDescriptorW(IntPtr sd, int revision, int info, out IntPtr sddl, IntPtr len);

        [DllImport("advapi32.dll", SetLastError = true, ExactSpelling = true)]
        static extern bool GetSecurityDescriptorSacl(IntPtr sd, out bool present, out IntPtr sacl, out bool defaulted);

        [DllImport("advapi32.dll", ExactSpelling = true)]
        static extern int SetSecurityInfo(SafeHandle handle, int type, int info, IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl);

        [DllImport("advapi32.dll", ExactSpelling = true)]
        static extern int GetSecurityInfo(SafeHandle handle, int type, int info, IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl, out IntPtr sd);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern IntPtr LocalFree(IntPtr mem);
    }
}
