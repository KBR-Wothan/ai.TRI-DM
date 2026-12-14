using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

namespace Aitri.Resilienz
{
    // Mehrsprachigkeit: seit U1 die gemeinsame Klasse Aitri.L (Sprachdateien in src\Aitri.Core\lang).

    /// <summary>
    /// Einstellungen des Resilienz-Kerns in resilienz.ini im Einstellungsordner von ai.TRI (Schlüssel=Wert je Zeile). Mehrere Programmfenster aus demselben Ordner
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

        /// <summary>Name der Datei im Einstellungsordner.</summary>
        public const string FileName = "resilienz.ini";

        /// <summary>Liest resilienz.ini aus <see cref="ResilienzPaths.Root"/>.</summary>
        public static void Load() { Load(ResilienzPaths.Root); }

        /// <summary>Liest resilienz.ini aus <paramref name="dir"/> (Einstellungsordner; Tests: eigener Ordner).</summary>
        public static void Load(string dir)
        {
            lock (sync)
            {
                file = Path.Combine(dir, FileName);
                changed.Clear();
                d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    if (File.Exists(file)) d = Read(file);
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
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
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
