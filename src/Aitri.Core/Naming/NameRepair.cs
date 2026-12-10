using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Aitri
{
    /// <summary>
    /// Zeichenreparatur für Namen (aus dem ArchiveManager, Konzept 5.9): ersetzt, was Windows oder OneDrive in einem Namen nicht zulassen,
    /// statt den Namen abzulehnen. Reine Textarbeit, kein Dateisystem. Gekürzt wird nie.
    /// </summary>
    public static class NameRepair
    {
        /// <summary>Gerätenamen, die Windows nicht als Dateinamen zulässt, samt den hochgestellten Formen COM¹–³ und LPT¹–³.</summary>
        static readonly HashSet<string> Reserved = MakeReserved();

        static HashSet<string> MakeReserved()
        {
            var h = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"CON", @"PRN", @"AUX", @"NUL", "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³" };
            for (int i = 0; i <= 9; i++) { h.Add(@"COM" + i); h.Add(@"LPT" + i); }
            return h;
        }

        /// <summary>Gerätename, auch mit Endung („NUL.txt“, „con“, „COM1 .txt“).</summary>
        public static bool IsReserved(string name)
        {
            ArgumentNullException.ThrowIfNull(name);
            int i = name.IndexOf('.');
            return Reserved.Contains((i < 0 ? name : name.Substring(0, i)).TrimEnd(' '));
        }

        /// <summary>
        /// Der Name, wie ihn Windows und OneDrive annehmen: <c>: | / \</c> → <c>-</c>, <c>"</c> → <c>'</c>, <c>* ?</c> → <c>_</c>, <c>&lt;</c> → <c>(</c>,
        /// <c>&gt;</c> → <c>)</c>, Steuerzeichen entfernt, Mac-Ersatzzeichen (U+F000–U+F0FF) auf das Zeichen zurückgeführt, NFC, führende
        /// Leerzeichen und endende Leerzeichen/Punkte entfernt, bei Ordnern ein führendes <c>~$</c> entfernt, <c>_vti_</c> → <c>-vti-</c>, leer →
        /// „unbenannt“, ein Gerätename bekommt <c>_</c> vor der ersten Endung.
        /// </summary>
        public static string Repair(string name, bool isDir)
        {
            ArgumentNullException.ThrowIfNull(name);
            var sb = new StringBuilder();
            foreach (char c0 in name)
            {
                char c = c0;
                if (c >= 0xF000 && c <= 0xF0FF) { c = MapPua(c); if (c == '\0') continue; }
                if (c < 0x20 || c == 0x7F) continue;
                switch (c)
                {
                    case ':': case '|': case '/': case '\\': sb.Append('-'); break;
                    case '"': sb.Append('\''); break;
                    case '*': case '?': sb.Append('_'); break;
                    case '<': sb.Append('('); break;
                    case '>': sb.Append(')'); break;
                    default: sb.Append(c); break;
                }
            }
            string s = Nfc(sb.ToString());
            s = s.TrimStart(' ').TrimEnd(' ', '.');
            if (isDir && s.StartsWith(@"~$", StringComparison.Ordinal)) s = s.Substring(2);
            s = Regex.Replace(s, @"_vti_", @"-vti-", RegexOptions.IgnoreCase);
            if (s.Length == 0) s = @"unbenannt";
            if (IsReserved(s))
            {
                int i = s.IndexOf('.');
                s = i < 0 ? s + "_" : s.Substring(0, i).TrimEnd(' ') + "_" + s.Substring(i);
            }
            return s;
        }

        /// <summary>Mac-Ersatzzeichen (Private-Use-Bereich U+F000–U+F0FF, Dienst für Services for Mac) → das ursprüngliche Zeichen; Steuerzeichen → <c>'\0'</c>.</summary>
        static char MapPua(char c)
        {
            switch ((int)c)
            {
                case 0xF020: return '"';
                case 0xF021: return '*';
                case 0xF022: return ':';
                case 0xF023: return '<';
                case 0xF024: return '>';
                case 0xF025: return '?';
                case 0xF026: return '\\';
                case 0xF027: return '|';
                case 0xF028: return ' ';
                case 0xF029: return '.';
            }
            int a = c - 0xF000;
            if (a < 0x20) return '\0';
            if (a <= 0x7E) return (char)a;
            return '_';
        }

        static string Nfc(string name)
        {
            try { return name.Normalize(NormalizationForm.FormC); } catch (ArgumentException) { return name; }
        }
    }
}
