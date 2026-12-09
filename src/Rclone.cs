using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace ToxArchiv
{
    /// <summary>Ergebnis eines rclone-Aufrufs.</summary>
    public sealed class RcloneResult
    {
        public int ExitCode;
        public List<string> Errors = new List<string>();
        public List<string> FailedRel = new List<string>();   // Pfade (object-Feld) der fehlgeschlagenen Dateien
        public long Bytes;
        public long Transfers;
        public string StdOut = "";                             // vollständige Standardausgabe (z. B. für lsjson)
    }

    /// <summary>Startet rclone.exe mit eigener, leerer Konfiguration und wertet das JSON-Protokoll aus.</summary>
    public sealed class Rclone
    {
        readonly string exe;
        readonly string configFile;

        public Rclone(string exe, string configFile)
        {
            this.exe = exe;
            this.configFile = configFile;
            string d = Path.GetDirectoryName(configFile);
            if (!string.IsNullOrEmpty(d)) Directory.CreateDirectory(d);
            if (!File.Exists(configFile)) File.WriteAllText(configFile, "");
        }

        public RcloneResult Run(IList<string> args, Progress p)
        {
            var res = new RcloneResult();
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (string a in args) psi.ArgumentList.Add(a);
            psi.ArgumentList.Add("--config"); psi.ArgumentList.Add(configFile);
            psi.ArgumentList.Add("--use-json-log");
            psi.ArgumentList.Add("--log-level"); psi.ArgumentList.Add("INFO");
            psi.ArgumentList.Add("--stats"); psi.ArgumentList.Add("2s");
            psi.ArgumentList.Add("--stats-log-level"); psi.ArgumentList.Add("NOTICE");
            // Dateinamen unverändert übernehmen. Die Standardkodierung unter Windows scheitert an Namen mit
            // Leerzeichen oder Punkt am Ende (ein solcher Fehler verhindert im Abgleich alle Löschungen) und
            // übergeht Namen mit Vollbreite-Zeichen (＊ ？ ＜) in Dateilisten und Filtern stillschweigend.
            // Gilt nur, solange alle Quellen und Ziele lokal oder UNC sind: Cloud-Ziele (Stufe 3)
            // brauchen ihre eigene Kodierung.
            psi.ArgumentList.Add("--local-encoding"); psi.ArgumentList.Add("None");

            // Fremde rclone-Einstellungen des Benutzers dürfen nie hineinwirken.
            var env = psi.Environment;
            var drop = new List<string>();
            foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
            {
                string k = (string)e.Key;
                if (k.StartsWith("RCLONE_", StringComparison.OrdinalIgnoreCase)) drop.Add(k);
            }
            foreach (string k in drop) env.Remove(k);
            env["RCLONE_CONFIG"] = configFile;

            var other = new List<string>();      // Zeilen, die kein JSON waren
            var sb = new StringBuilder();
            long total = 0;

            using (var proc = new Process { StartInfo = psi })
            {
                proc.Start();
                var outTask = System.Threading.Tasks.Task.Run(() =>
                {
                    try { sb.Append(proc.StandardOutput.ReadToEnd()); } catch (Exception) { }
                });
                var errTask = System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        string line;
                        while ((line = proc.StandardError.ReadLine()) != null)
                        {
                            if (line.Length == 0) continue;
                            if (!HandleLine(line, res, p, ref total)) other.Add(line);
                        }
                    }
                    catch (Exception) { }
                });

                bool cancelled = false;
                while (!proc.WaitForExit(200))
                {
                    if (p != null && p.Cancel)
                    {
                        // -1 nur, wenn der Abbruch einen noch laufenden Prozess traf
                        try
                        {
                            if (!proc.HasExited) { proc.Kill(true); cancelled = true; }
                        }
                        catch (Exception) { cancelled = !proc.HasExited; }
                        break;
                    }
                }
                proc.WaitForExit();
                try { Task_WaitAll(outTask, errTask); } catch (Exception) { }

                res.ExitCode = cancelled ? -1 : proc.ExitCode;
            }
            res.StdOut = sb.ToString();
            if (res.ExitCode != 0) res.Errors.AddRange(other);
            return res;
        }

        static void Task_WaitAll(System.Threading.Tasks.Task a, System.Threading.Tasks.Task b)
        {
            System.Threading.Tasks.Task.WaitAll(new[] { a, b }, 5000);
        }

        // Wertet eine Protokollzeile aus; false, wenn sie kein JSON-Objekt war.
        static bool HandleLine(string line, RcloneResult res, Progress p, ref long total)
        {
            try
            {
                using (var doc = JsonDocument.Parse(line))
                {
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) return false;
                    string level = Str(root, "level");
                    if (level == "error" || level == "critical" || level == "alert" || level == "emerg")
                    {
                        string msg = Str(root, "msg");
                        string obj = Str(root, "object");
                        res.Errors.Add(string.IsNullOrEmpty(obj) ? msg : obj + ": " + msg);
                        if (!string.IsNullOrEmpty(obj)) res.FailedRel.Add(obj);
                    }
                    if (root.TryGetProperty("stats", out var st) && st.ValueKind == JsonValueKind.Object)
                    {
                        if (st.TryGetProperty("bytes", out var b) && b.TryGetInt64(out long bv)) res.Bytes = bv;
                        if (st.TryGetProperty("transfers", out var t) && t.TryGetInt64(out long tv)) res.Transfers = tv;
                        if (st.TryGetProperty("totalBytes", out var tb) && tb.TryGetInt64(out long tbv)) total = tbv;
                        if (p != null) p.Text = L.F("{0} von {1} übertragen", Fmt.Size(res.Bytes), Fmt.Size(Math.Max(total, res.Bytes)));
                    }
                    return true;
                }
            }
            catch (JsonException) { return false; }
        }

        static string Str(JsonElement e, string name)
        {
            return e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
        }
    }
}
