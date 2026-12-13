using System;

namespace Aitri
{
    /// <summary>
    /// Prüft Namen aus fremden Archiven, bevor etwas entpackt wird: nichts außerhalb des Zielordners, nichts, was Windows nicht
    /// (oder anders) anlegt. Die Prüfung gilt unabhängig vom Dateisystem des Ziels – ein zip soll überall sicher entpackbar sein.
    /// </summary>
    public static class ZipSafety
    {
        public const long BombBytes = 10L * 1024 * 1024 * 1024;
        public const int BombRatio = 100;

        static readonly string[] Reserved = [@"CON", @"PRN", @"AUX", @"NUL", @"CONIN$", @"CONOUT$"];
        const string BadChars = "<>:\"|?*";

        /// <summary>Übersetzter Grund, warum der Eintrag nicht entpackt werden darf, sonst null.</summary>
        public static string? Reject(string entryName, IFileSystem fs)
        {
            if (string.IsNullOrWhiteSpace(entryName)) return L.T("Der Name darf nicht leer sein");
            if (entryName[0] == '/' || entryName[0] == '\\') return L.T("Der Eintrag hat einen absoluten Pfad");
            if (entryName.Length >= 2 && entryName[1] == ':' && char.IsAsciiLetter(entryName[0])) return L.T("Der Eintrag nennt ein Laufwerk");

            int segments = 0;
            foreach (string seg in entryName.Split('/', '\\'))
            {
                if (seg.Length == 0) continue;   // "a//b" und der Schrägstrich am Ende eines Ordners
                segments++;
                if (seg == "." || seg == "..") return L.F("Der Pfad enthält den Teil „{0}“", seg);
                foreach (char c in seg)
                {
                    if (c < 0x20 || c == 0x7F) return L.T("Der Name darf keine Steuerzeichen enthalten");
                    if (BadChars.IndexOf(c) >= 0) return L.F("Der Name darf das Zeichen {0} nicht enthalten", c);
                }
                if (seg[^1] == '.' || seg[^1] == ' ') return L.T("Der Name darf nicht mit einem Leerzeichen oder Punkt enden");
                if (IsReserved(seg)) return L.F("„{0}“ ist ein reservierter Name von Windows", seg);
                if (fs.ValidateName(seg) is { } why) return why;
            }
            return segments == 0 ? L.T("Der Name darf nicht leer sein") : null;
        }

        static bool IsReserved(string seg)
        {
            int dot = seg.IndexOf('.');
            string b = (dot >= 0 ? seg[..dot] : seg).TrimEnd(' ').ToUpperInvariant();
            if (Array.IndexOf(Reserved, b) >= 0) return true;
            // COM1–9 und LPT1–9, auch mit hochgestellter Ziffer (¹ ² ³)
            if (b.Length == 4 && (b.StartsWith("COM", StringComparison.Ordinal) || b.StartsWith("LPT", StringComparison.Ordinal)))
            {
                char d = b[3];
                return d is >= '1' and <= '9' or '¹' or '²' or '³';
            }
            return false;
        }

        /// <summary>Größer als 100 × gepackt und größer als 10 GB.</summary>
        public static bool IsBomb(long size, long packed)
        {
            if (size <= BombBytes) return false;
            if (packed > long.MaxValue / BombRatio) return false;
            return size > packed * BombRatio;
        }
    }
}
