using System;
using System.Collections.Generic;
using System.Linq;

namespace Aitri
{
    /// <summary>Die bekannten Tastennamen und ihre Anzeige – die einzige Stelle mit dieser Zuordnung.</summary>
    public static class KeyNames
    {
        // Name im Dateiformat, Anzeige (deutscher Text, über L.T übersetzt; reine Zeichen bleiben, wie sie sind), Anzeige auf dem Mac
        static readonly (string Name, string Text, string Mac)[] Special =
        {
            ("Enter", "Eingabe", "↩"),
            ("Back", "Rücktaste", "⌫"),
            ("Tab", "Tab", "⇥"),
            ("Space", "Leertaste", "Space"),
            ("Insert", "Einfg", "Ins"),
            ("Delete", "Entf", "⌦"),
            ("Left", "←", "←"),
            ("Right", "→", "→"),
            ("Up", "↑", "↑"),
            ("Down", "↓", "↓"),
            ("PageUp", "Bild↑", "⇞"),
            ("PageDown", "Bild↓", "⇟"),
            ("Home", "Pos1", "↖"),
            ("End", "Ende", "↘"),
            ("Add", "Num +", "Num +"),
            ("Subtract", "Num -", "Num -"),
            ("Multiply", "Num *", "Num *"),
            ("OemPipe", "\\", "\\"),
            ("OemComma", ",", ","),
            ("OemPeriod", ".", "."),
            ("OemPlus", "+", "+"),
            ("OemMinus", "-", "-"),
            ("OemOpenBrackets", "[", "["),
            ("OemCloseBrackets", "]", "]"),
            ("Escape", "Esc", "⎋"),
            ("Apps", "Menütaste", "Menu"),
        };

        static readonly Dictionary<string, (string Name, string Text, string Mac)> ByName = Build();

        static Dictionary<string, (string Name, string Text, string Mac)> Build()
        {
            var d = new Dictionary<string, (string Name, string Text, string Mac)>(StringComparer.OrdinalIgnoreCase);
            for (char c = 'A'; c <= 'Z'; c++) d[c.ToString()] = (c.ToString(), c.ToString(), c.ToString());
            for (int i = 0; i <= 9; i++) d["D" + i] = ("D" + i, i.ToString(), i.ToString());
            for (int i = 1; i <= 12; i++) d["F" + i] = ("F" + i, "F" + i, "F" + i);
            foreach (var s in Special) d[s.Name] = s;
            return d;
        }

        /// <summary>Alle Tastennamen in kanonischer Schreibweise.</summary>
        public static IEnumerable<string> All => ByName.Values.Select(v => v.Name);

        /// <summary>Kanonische Schreibweise eines Tastennamens (Groß-/Kleinschreibung egal); null, wenn unbekannt.</summary>
        public static string? Canonical(string name) => ByName.TryGetValue(name, out var v) ? v.Name : null;

        /// <summary>Anzeige einer Taste (ohne Umschalttasten) in der eingestellten Sprache bzw. als Mac-Symbol.</summary>
        public static string Display(string key, bool mac)
        {
            if (!ByName.TryGetValue(key, out var v)) return key;
            return mac ? v.Mac : L.T(v.Text);
        }
    }
}
