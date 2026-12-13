using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

namespace Aitri.Resilienz
{
    /// <summary>
    /// Mehrsprachigkeit. Schlüssel ist der deutsche Text, wie er im Quelltext steht. Die Sprachdateien (lang\*.txt)
    /// sind als Ressourcen eingebettet; jede Zeile lautet "Nummer TAB Text". Die Nummern vergibt tools\lang.ps1
    /// anhand von lang\de.txt. Fehlt eine Übersetzung, wird der deutsche Text angezeigt.
    /// Seit Version 1.4 nur noch Deutsch und Englisch; lang\legacy.txt hält die Wörter der früheren Sprachen,
    /// die „Rückgängig“ zum Lesen alter Ergebnisdateien braucht.
    /// </summary>
    public static class L
    {
        public static readonly string[] Codes = { "de", "en" };
        public static readonly string[] Names = { "Deutsch", "English" };
        public static string Current = "de";

        static Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
        static Dictionary<string, string> canon;

        /// <summary>Sprache von Windows, sofern angeboten – sonst Englisch.</summary>
        public static string Detect()
        {
            string c = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return Array.IndexOf(Codes, c) >= 0 ? c : "en";
        }

        public static void Init(string code)
        {
            // nicht (mehr) angebotene Sprache, z. B. eine bis Version 1.3.1 gespeicherte: wie beim ersten Start nach Windows richten
            if (Array.IndexOf(Codes, code) < 0) code = Detect();
            Current = code;
            var m = new Dictionary<string, string>(StringComparer.Ordinal);
            if (code != "de")
            {
                Dictionary<int, string> de = Load("de"), tr = Load(code);
                foreach (var kv in de)
                {
                    string t;
                    if (tr.TryGetValue(kv.Key, out t) && t.Length > 0) m[kv.Value] = t;
                }
            }
            map = m;
        }

        static Dictionary<int, string> Load(string code)
        {
            var d = new Dictionary<int, string>();
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("lang." + code + ".txt"))
                {
                    if (s == null) return d;
                    using (var r = new StreamReader(s, Encoding.UTF8))
                    {
                        string line;
                        while ((line = r.ReadLine()) != null)
                        {
                            // Nummer, genau ein Trennzeichen (Tab oder Leerzeichen), dann der Text
                            int i = 0, id;
                            while (i < line.Length && char.IsDigit(line[i])) i++;
                            if (i == 0 || i >= line.Length || (line[i] != '\t' && line[i] != ' ')) continue;
                            if (!int.TryParse(line.Substring(0, i), out id)) continue;
                            d[id] = Unescape(line.Substring(i + 1));
                        }
                    }
                }
            }
            catch (Exception) { }
            return d;
        }

        static List<string> Lines(string resource)
        {
            var l = new List<string>();
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
                {
                    if (s == null) return l;
                    using (var r = new StreamReader(s, Encoding.UTF8))
                    {
                        string line;
                        while ((line = r.ReadLine()) != null) l.Add(line);
                    }
                }
            }
            catch (Exception) { }
            return l;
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
            string t;
            return map.TryGetValue(de, out t) ? t : de;
        }

        /// <summary>Wie T, mit Platzhaltern {0}, {1} …</summary>
        public static string F(string de, params object[] args)
        {
            return string.Format(T(de), args);
        }

        /// <summary>Führt einen Text aus einer beliebigen Sprache auf den deutschen Schlüssel zurück (für das Einlesen von Ergebnisdateien).</summary>
        public static string Canon(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            if (canon == null)
            {
                var c = new Dictionary<string, string>(StringComparer.Ordinal);
                Dictionary<int, string> de = Load("de");
                foreach (string code in Codes)
                {
                    if (code == "de") continue;
                    foreach (var kv in Load(code))
                    {
                        string g;
                        if (kv.Value.Length > 0 && de.TryGetValue(kv.Key, out g) && !c.ContainsKey(kv.Value)) c[kv.Value] = g;
                    }
                }
                // Ergebnisdateien früherer Programmsprachen (fr, uk, pl, sr, es, it): Zeilen "fremder Text TAB deutscher Schlüssel"
                foreach (string line in Lines("lang.legacy.txt"))
                {
                    int t = line.IndexOf('\t');
                    if (t > 0 && !line.StartsWith("#") && !c.ContainsKey(line.Substring(0, t))) c[line.Substring(0, t)] = line.Substring(t + 1);
                }
                foreach (var kv in de) c[kv.Value] = kv.Value;
                canon = c;
            }
            string r;
            return canon.TryGetValue(text, out r) ? r : text;
        }
    }

    /// <summary>
    /// Einstellungen in der ini-Datei neben dem Programm (Schlüssel=Wert je Zeile). Mehrere Programmfenster aus demselben Ordner
    /// teilen sich die Datei: Speichern trägt nur die in diesem Fenster geänderten Schlüssel in den aktuellen Stand der Datei ein.
    /// Die Werte liegen in einem Wörterbuch, das bei jeder Änderung ersetzt wird – Lesen aus Hintergrund-Threads ist damit sicher.
    /// </summary>
    public static class Settings
    {
        static Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Seit dem letzten Speichern in diesem Programm gesetzte oder entfernte Schlüssel.</summary>
        static readonly HashSet<string> changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static readonly object sync = new object();
        static string file;
        /// <summary>true = nichts auf die Platte schreiben (automatische Testläufe).</summary>
        public static bool ReadOnly;

        static Dictionary<string, string> Read(string f)
        {
            var r = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in File.ReadAllLines(f, Encoding.UTF8))
            {
                int i = line.IndexOf('=');
                if (i > 0) r[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
            }
            return r;
        }

        public static void Load(string exeDir)
        {
            lock (sync)
            {
                file = Path.Combine(exeDir, "CSS ArchiveManager.ini");
                changed.Clear();
                d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    // Einstellungen aus der Zeit vor der Umbenennung werden beim ersten Start übernommen
                    string f = file;
                    if (!File.Exists(f)) f = Path.Combine(exeDir, "CSS Archivschleuse.ini");
                    if (!File.Exists(f)) f = Path.Combine(exeDir, "ToxischesArchiv.ini");
                    if (File.Exists(f)) d = Read(f);
                }
                catch (Exception) { }
            }
        }

        // eigene, noch nicht gespeicherte Änderungen auf einen Stand von der Platte anwenden
        static void ApplyPending(Dictionary<string, string> target)
        {
            foreach (string k in changed)
            {
                string v;
                if (d.TryGetValue(k, out v)) target[k] = v; else target.Remove(k);
            }
        }

        public static string Get(string key, string fallback)
        {
            string v;
            return d.TryGetValue(key, out v) && v.Length > 0 ? v : fallback;
        }

        public static bool GetBool(string key, bool fallback)
        {
            string v = Get(key, null);
            return v == null ? fallback : v == "1";
        }

        public static void Set(string key, string value)
        {
            lock (sync)
            {
                var n = new Dictionary<string, string>(d, StringComparer.OrdinalIgnoreCase);
                n[key] = value ?? "";
                d = n;
                changed.Add(key);
            }
        }

        public static void Set(string key, bool value) { Set(key, value ? "1" : "0"); }

        public static void Remove(string key)
        {
            lock (sync)
            {
                var n = new Dictionary<string, string>(d, StringComparer.OrdinalIgnoreCase);
                n.Remove(key);
                d = n;
                changed.Add(key);
            }
        }

        /// <summary>Liest die ini neu (z. B. was ein anderes Programmfenster inzwischen gespeichert hat); eigene ungespeicherte Änderungen gehen vor.</summary>
        public static void Refresh()
        {
            lock (sync)
            {
                try
                {
                    if (file == null || !File.Exists(file)) return;
                    Dictionary<string, string> disk = Read(file);
                    ApplyPending(disk);
                    d = disk;
                }
                catch (Exception) { }
            }
        }

        /// <summary>
        /// Schreibt die ini: der aktuelle Stand der Datei plus die in diesem Programm geänderten Schlüssel.
        /// false = nicht geschrieben (Testlauf ohne Schreiben oder Datei nicht schreibbar).
        /// </summary>
        public static bool Save()
        {
            if (ReadOnly || file == null) return false;
            lock (sync)
            {
                try
                {
                    // gibt es die Datei noch nicht (erster Start, alte ini übernommen), wird alles geschrieben
                    Dictionary<string, string> disk = File.Exists(file) ? Read(file) : new Dictionary<string, string>(d, StringComparer.OrdinalIgnoreCase);
                    ApplyPending(disk);
                    var sb = new StringBuilder();
                    foreach (var kv in disk) sb.Append(kv.Key).Append('=').Append(kv.Value).Append("\r\n");
                    File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));
                    d = disk;
                    changed.Clear();
                    return true;
                }
                catch (Exception) { return false; }
            }
        }

        /// <summary>Ordnerangabe als vollständiger Pfad; relative Angaben gelten ab dem Programmordner. null = ungültig.</summary>
        public static string ResolveDir(string text, string exeDir, string fallbackName)
        {
            string s = (text ?? "").Trim().Trim('"').Trim().Replace('/', '\\');
            if (s.Length == 0) s = fallbackName;
            try
            {
                if (s.IndexOfAny(new[] { '<', '>', '|', '?', '*', '"' }) >= 0) return null;
                if (!Path.IsPathRooted(s) || (s.Length >= 1 && s[0] == '\\' && !s.StartsWith(@"\\"))) s = Path.Combine(exeDir, s.TrimStart('\\'));
                s = Path.GetFullPath(s);
            }
            catch (Exception) { return null; }
            while (s.Length > 3 && s.EndsWith("\\")) s = s.Substring(0, s.Length - 1);
            return s;
        }
    }
}
