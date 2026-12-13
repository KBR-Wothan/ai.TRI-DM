using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace Aitri.Resilienz
{
    /// <summary>Netzlaufwerke: Laufwerksbuchstabe → Netzwerkpfad der Freigabe (\\Server\Freigabe).</summary>
    public static class NetPath
    {
        const int ERROR_CONNECTION_UNAVAIL = 1201;

        /// <summary>Laufwerksbuchstabe („Z:“) → Netzwerkpfad der Freigabe oder null; für Tests austauschbar. Fragt Windows jedes
        /// Mal (eine gerade verbundene Freigabe soll gelten) und nennt auch die Freigabe eines gemerkten, gerade nicht
        /// verbundenen Laufwerks – gerade dann soll ein neues Ziel nicht am Buchstaben hängen.</summary>
        internal static Func<string, string> DriveToUnc = d => Lookup(d, true);

        static readonly Dictionary<string, string> cache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
        static extern int WNetGetConnection(string localName, StringBuilder remoteName, ref int length);

        /// <summary>Verbundenes Netzlaufwerk („V:“) → \\Server\Freigabe oder null, je Programmlauf und Buchstabe nur einmal
        /// nachgesehen (für häufige Abfragen, z. B. den Ideenspeicher).</summary>
        public static string CachedDrive(string drive)
        {
            lock (cache)
            {
                string v;
                if (cache.TryGetValue(drive, out v)) return v;
                v = Lookup(drive, false);
                cache[drive] = v;
                return v;
            }
        }

        // remembered: auch ein gemerktes, gerade nicht verbundenes Laufwerk (ERROR_CONNECTION_UNAVAIL) liefert seine Freigabe
        static string Lookup(string drive, bool remembered)
        {
            if (string.IsNullOrEmpty(drive)) return null;
            var sb = new StringBuilder(1024);
            int len = sb.Capacity;
            try
            {
                int r = WNetGetConnection(drive, sb, ref len);
                if (r != 0 && !(remembered && r == ERROR_CONNECTION_UNAVAIL)) return null;
                string unc = sb.ToString();
                if (!remembered) return unc;
                return unc.StartsWith(@"\\", StringComparison.Ordinal) ? unc : null;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Pfad auf einem Netzlaufwerk-Buchstaben („Z:\Sicherung“) → „\\Server\Freigabe\Sicherung“; jeder andere
        /// Pfad (lokal, schon UNC, leer) bleibt unverändert. Der Buchstabe ist nicht immer verbunden, die Freigabe schon.</summary>
        public static string ToUnc(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length < 2 || path[1] != ':' || !IsLetter(path[0])) return path;
            if (path.Length > 2 && path[2] != '\\' && path[2] != '/') return path;   // „Z:Ordner“ (relativ zum Laufwerk) nicht umschreiben
            string unc = null;
            try { unc = DriveToUnc(path.Substring(0, 2)); } catch (Exception) { }
            if (string.IsNullOrEmpty(unc)) return path;
            string rest = path.Substring(2).Replace('/', '\\');
            if (rest == "\\") rest = "";
            return unc.TrimEnd('\\') + rest;
        }

        /// <summary>Liegt der Pfad im Netz? UNC-Pfad, oder ein Laufwerksbuchstabe, den Windows als Netzlaufwerk führt
        /// (auch wenn sich die Freigabe nicht ermitteln lässt).</summary>
        public static bool IsNetwork(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return true;
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path.Substring(4);
            if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)) return true;
            if (path.Length < 2 || path[1] != ':' || !IsLetter(path[0])) return false;
            if (ToUnc(path.Substring(0, 2) + "\\").StartsWith(@"\\", StringComparison.Ordinal)) return true;
            try { return new System.IO.DriveInfo(path.Substring(0, 1)).DriveType == System.IO.DriveType.Network; }
            catch (Exception) { return false; }
        }

        static bool IsLetter(char c)
        {
            return c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z';
        }
    }
}
