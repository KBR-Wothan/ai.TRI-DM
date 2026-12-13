using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Aitri
{
    /// <summary>
    /// Mehrsprachigkeit. Schlüssel ist der deutsche Text, wie er im Quelltext steht. Die Sprachdateien (lang\*.txt)
    /// sind als Ressourcen eingebettet (lang.&lt;code&gt;.txt); jede Zeile lautet "Nummer TAB Text". Die Nummern vergibt
    /// tools\lang.ps1 anhand von lang\de.txt. Fehlt eine Übersetzung, wird der deutsche Text angezeigt.
    /// </summary>
    public static class L
    {
        public static readonly string[] Codes = { "de", "en" };
        public static readonly string[] Names = { "Deutsch", "English" };
        public static string Current = "de";

        static Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
        static Dictionary<string, string>? canon;

        /// <summary>Sprache des Systems, sofern angeboten – sonst Englisch.</summary>
        public static string Detect()
        {
            string c = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return Array.IndexOf(Codes, c) >= 0 ? c : "en";
        }

        public static void Init(string code)
        {
            // nicht angebotene Sprache: wie beim ersten Start nach dem System richten
            if (Array.IndexOf(Codes, code) < 0) code = Detect();
            Current = code;
            var m = new Dictionary<string, string>(StringComparer.Ordinal);
            if (code != "de")
            {
                Dictionary<int, string> de = Load("de"), tr = Load(code);
                foreach (var kv in de)
                {
                    if (tr.TryGetValue(kv.Key, out string? t) && t.Length > 0) m[kv.Value] = t;
                }
            }
            map = m;
        }

        static Dictionary<int, string> Load(string code)
        {
            var d = new Dictionary<int, string>();
            try
            {
                using Stream? s = typeof(L).Assembly.GetManifestResourceStream("lang." + code + ".txt");
                if (s == null) return d;
                using var r = new StreamReader(s, Encoding.UTF8);
                string? line;
                while ((line = r.ReadLine()) != null)
                {
                    // Nummer, genau ein Trennzeichen (Tab oder Leerzeichen), dann der Text
                    int i = 0;
                    while (i < line.Length && char.IsDigit(line[i])) i++;
                    if (i == 0 || i >= line.Length || (line[i] != '\t' && line[i] != ' ')) continue;
                    if (!int.TryParse(line.AsSpan(0, i), NumberStyles.None, CultureInfo.InvariantCulture, out int id)) continue;
                    d[id] = Unescape(line.Substring(i + 1));
                }
            }
            catch (Exception) { }
            return d;
        }

        static string Unescape(string s)
        {
            if (s.IndexOf('\\') < 0) return s;
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c != '\\' || i == s.Length - 1) { sb.Append(c); continue; }
                char n = s[++i];
                switch (n)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    default: sb.Append(n); break;
                }
            }
            return sb.ToString();
        }

        /// <summary>Übersetzt einen deutschen Text in die eingestellte Sprache.</summary>
        public static string T(string de)
        {
            if (string.IsNullOrEmpty(de)) return de;
            return map.TryGetValue(de, out string? t) ? t : de;
        }

        /// <summary>Wie T, mit Platzhaltern {0}, {1} …</summary>
        public static string F(string de, params object[] a)
        {
            return string.Format(CultureInfo.CurrentCulture, T(de), a);
        }

        /// <summary>
        /// Führt einen Text aus einer beliebigen angebotenen Sprache auf den deutschen Schlüssel zurück – für das Einlesen
        /// eigener Ergebnisdateien, die in einer anderen Sprache geschrieben wurden (Prüfen: „Zurücknehmen“ aus der Ergebnisliste).
        /// Unbekannte Texte kommen unverändert zurück.
        /// </summary>
        public static string Canon(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            Dictionary<string, string>? c = canon;
            if (c == null)
            {
                c = new Dictionary<string, string>(StringComparer.Ordinal);
                Dictionary<int, string> de = Load("de");
                foreach (string code in Codes)
                {
                    if (code == "de") continue;
                    foreach (var kv in Load(code))
                    {
                        if (kv.Value.Length > 0 && de.TryGetValue(kv.Key, out string? g)) c.TryAdd(kv.Value, g);
                    }
                }
                foreach (var kv in de) c[kv.Value] = kv.Value;
                canon = c;
            }
            return c.TryGetValue(text, out string? r) ? r : text;
        }
    }
}
