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

        /// <summary>Höchstlänge eines Namens, den <see cref="SafeName"/> liefert (wie das Dateisystem: 255).</summary>
        const int MaxNameLength = 255;

        /// <summary>
        /// Ein Name eines Archiveintrags (ein Teil seines Pfads), wie er auf dem Datenträger bzw. als Teil eines Pfads stehen darf: unverändert,
        /// wenn <see cref="Reject"/> nichts einwendet; sonst Steuerzeichen, Trennzeichen und die Zeichen, die Windows nicht erlaubt, als „_“,
        /// Punkte und Leerzeichen am Ende als „_“ („..“ → „__“, „.“ → „_“), reservierte Namen mit „_“ davor, zu lange gekürzt (die Endung bleibt).
        /// Nie leer, nie „.“ oder „..“ – aus dem Ergebnis lässt sich kein Pfad bauen, der aus seinem Ordner hinausführt.
        /// </summary>
        public static string SafeName(string name, IFileSystem fs)
        {
            ArgumentNullException.ThrowIfNull(fs);
            name ??= "";
            if (name.Length > 0 && name.IndexOfAny(['/', '\\']) < 0 && Reject(name, fs) == null) return name;
            var sb = new System.Text.StringBuilder(name.Length + 1);
            foreach (char c in name) sb.Append(c < 0x20 || c == 0x7F || c == '/' || c == '\\' || BadChars.IndexOf(c) >= 0 ? '_' : c);
            for (int end = sb.Length; end > 0 && (sb[end - 1] == '.' || sb[end - 1] == ' '); end--) sb[end - 1] = '_';
            string safe = sb.Length == 0 ? "_" : sb.ToString();
            if (IsReserved(safe)) safe = "_" + safe;
            if (safe.Length > MaxNameLength)
            {
                string ext = System.IO.Path.GetExtension(safe);
                if (ext.Length > 16) ext = "";
                safe = safe.Substring(0, MaxNameLength - ext.Length) + ext;
            }
            return Reject(safe, fs) == null ? safe : "_";
        }
    }
}
