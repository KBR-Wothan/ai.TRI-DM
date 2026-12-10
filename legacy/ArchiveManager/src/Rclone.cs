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
        /// <summary>Fehler getrennt als (Objekt, Meldung); Objekt leer, wenn es keines gibt. Für RcloneErrors.Classify.</summary>
        public List<KeyValuePair<string, string>> ErrorEntries = new List<KeyValuePair<string, string>>();
        public List<string> FailedRel = new List<string>();   // Pfade (object-Feld) der fehlgeschlagenen Dateien
        public long Bytes;
        public long Transfers;
        public string StdOut = "";                             // vollständige Standardausgabe (z. B. für lsjson)
        /// <summary>Info-Zeilen mit Objekt: (Objekt, Meldung), z. B. ("a.txt", "Copied (new)") oder ("a.txt", "Deleted"). Nur,
        /// wenn der Aufruf sie anfordert (Rclone.Run mit actions = true) – sonst leer (M11: je Datei ein Eintrag).</summary>
        public List<KeyValuePair<string, string>> Actions = new List<KeyValuePair<string, string>>();
        /// <summary>Die Argumente des Aufrufs wie in CallLog (ohne die festen Zusätze --config, --use-json-log …).</summary>
        public List<string> Args = new List<string>();
    }

    /// <summary>Startet rclone.exe mit eigener, leerer Konfiguration und wertet das JSON-Protokoll aus.</summary>
    public sealed class Rclone
    {
        readonly string exe;
        readonly string configFile;
        readonly string configPass;
        readonly object logLock = new object();

        /// <summary>Zusätzliche Umgebungsvariablen nur für den rclone-Kindprozess (z. B. ein Kennwort für --password-command).</summary>
        public readonly Dictionary<string, string> ExtraEnv = new Dictionary<string, string>();

        /// <summary>Für Tests: je Aufruf eine Zeile, die Argumente des Aufrufers mit Leerzeichen verbunden.</summary>
        public readonly List<string> CallLog = new List<string>();
        public int Calls { get { lock (logLock) return CallLog.Count; } }

        /// <summary>Nur für Tests: wird auf das Ergebnis jedes Aufrufs angewendet und darf es ersetzen
        /// (BackupRunner setzt hier BackupRunner.TestAfterCall ein).</summary>
        internal Func<RcloneResult, RcloneResult> AfterRun;

        /// <summary>rclone mit der Konfiguration des angemeldeten Benutzers (verschlüsselt, Kennwort aus DPAPI).</summary>
        public static Rclone ForUser()
        {
            return new Rclone(BackupPaths.Rclone, RcloneConfig.FilePath, RcloneConfig.Password());
        }

        /// <summary>rclone für lokale und Netzziele: leere, unverschlüsselte Konfiguration ohne Kennwort. Läuft daher
        /// auch, wenn die verschlüsselte Cloud-Konfiguration nicht mehr lesbar ist.</summary>
        public static Rclone ForLocal()
        {
            return new Rclone(BackupPaths.Rclone, RcloneConfig.LocalFilePath, null);
        }

        public static Rclone For(BackupTarget t)
        {
            return t != null && t.IsCloud ? ForUser() : ForLocal();
        }

        /// <summary>configPass: Kennwort einer verschlüsselten Konfiguration; es geht nur als Umgebungsvariable
        /// RCLONE_CONFIG_PASS an den Prozess, nie als Argument.</summary>
        public Rclone(string exe, string configFile, string configPass = null)
        {
            this.exe = exe;
            this.configFile = configFile;
            this.configPass = string.IsNullOrEmpty(configPass) ? null : configPass;
            string d = Path.GetDirectoryName(configFile);
            if (!string.IsNullOrEmpty(d)) Directory.CreateDirectory(d);
            if (!File.Exists(configFile)) File.WriteAllText(configFile, "");
        }

        public RcloneResult Run(IList<string> args, Progress p)
        {
            return Run(args, p, false);
        }

        /// <summary>Wie Run(args, p); actions: die Info-Zeilen mit Objekt in RcloneResult.Actions sammeln (nur auf Anforderung –
        /// der Abgleich eines Spiegels braucht sie, jeder andere Aufruf nicht; bei großen Läufen wäre es je Datei ein Eintrag).</summary>
        public RcloneResult Run(IList<string> args, Progress p, bool actions)
        {
            var res = RunProcess(args, p, actions);
            var hook = AfterRun;
            return hook != null ? hook(res) ?? res : res;
        }

        RcloneResult RunProcess(IList<string> args, Progress p, bool actions)
        {
            var res = new RcloneResult();
            res.Args.AddRange(args);
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            lock (logLock) CallLog.Add(string.Join(" ", args));
            foreach (string a in args) psi.ArgumentList.Add(a);
            psi.ArgumentList.Add("--config"); psi.ArgumentList.Add(configFile);
            // nie nach einem Kennwort fragen (kein Warten auf Eingabe): fehlt es, scheitert der Aufruf
            psi.ArgumentList.Add("--ask-password=false");
            psi.ArgumentList.Add("--use-json-log");
            psi.ArgumentList.Add("--log-level"); psi.ArgumentList.Add("INFO");
            psi.ArgumentList.Add("--stats"); psi.ArgumentList.Add("2s");
            psi.ArgumentList.Add("--stats-log-level"); psi.ArgumentList.Add("NOTICE");
            // Dateinamen unverändert übernehmen. Die Standardkodierung unter Windows scheitert an Namen mit
            // Leerzeichen oder Punkt am Ende (ein solcher Fehler verhindert im Abgleich alle Löschungen) und
            // übergeht Namen mit Vollbreite-Zeichen (＊ ？ ＜) in Dateilisten und Filtern stillschweigend.
            // --local-encoding wirkt nur auf rclones lokales Backend (Quellen sowie lokale und UNC-Ziele);
            // Cloud-Ziele (Dropbox, OneDrive, Google Drive) behalten die Standardkodierung ihres Backends.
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
            if (configPass != null) env["RCLONE_CONFIG_PASS"] = configPass;
            foreach (var kv in ExtraEnv) env[kv.Key] = kv.Value;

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
                            if (!HandleLine(line, res, p, ref total, actions)) other.Add(line);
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
            if (res.ExitCode != 0)
            {
                res.Errors.AddRange(other);
                foreach (var o in other) res.ErrorEntries.Add(new KeyValuePair<string, string>("", o));
            }
            return res;
        }

        static void Task_WaitAll(System.Threading.Tasks.Task a, System.Threading.Tasks.Task b)
        {
            System.Threading.Tasks.Task.WaitAll(new[] { a, b }, 5000);
        }

        /// <summary>Info-Meldung von rclone mit --check-first: Die Prüfungen sind fertig, die Übertragung beginnt (mit rclone
        /// 1.76.0 geprüft; ab dann bleibt totalBytes fest). Fehlt sie in einer späteren Fassung, gilt die Übertragung mit den
        /// ersten übertragenen Bytes als begonnen (Progress.Stats).</summary>
        internal const string ChecksFinishedMsg = "Checks finished, now starting transfers";

        // Wertet eine Protokollzeile aus; false, wenn sie kein JSON-Objekt war. actions: Info-Zeilen mit Objekt sammeln.
        // Statistikzeilen gehen an p.Stats (Mengen bzw. Text), das Ende der Prüfungen (--check-first) an p.ChecksFinished.
        internal static bool HandleLine(string line, RcloneResult res, Progress p, ref long total, bool actions = false)
        {
            try
            {
                using (var doc = JsonDocument.Parse(line))
                {
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) return false;
                    string level = Str(root, "level");
                    if (actions && level == "info" && !root.TryGetProperty("stats", out _))
                    {
                        string aobj = Str(root, "object");
                        if (!string.IsNullOrEmpty(aobj)) res.Actions.Add(new KeyValuePair<string, string>(aobj, Str(root, "msg")));
                    }
                    if (level == "error" || level == "critical" || level == "alert" || level == "emerg")
                    {
                        string msg = Str(root, "msg");
                        string obj = Str(root, "object");
                        res.Errors.Add(string.IsNullOrEmpty(obj) ? msg : obj + ": " + msg);
                        res.ErrorEntries.Add(new KeyValuePair<string, string>(obj ?? "", msg ?? ""));
                        if (!string.IsNullOrEmpty(obj)) res.FailedRel.Add(obj);
                    }
                    if (p != null && level == "info" && Str(root, "msg") == ChecksFinishedMsg) p.ChecksFinished();
                    if (root.TryGetProperty("stats", out var st) && st.ValueKind == JsonValueKind.Object)
                    {
                        if (st.TryGetProperty("bytes", out var b) && b.TryGetInt64(out long bv)) res.Bytes = bv;
                        if (st.TryGetProperty("transfers", out var t) && t.TryGetInt64(out long tv)) res.Transfers = tv;
                        if (st.TryGetProperty("totalBytes", out var tb) && tb.TryGetInt64(out long tbv)) total = tbv;
                        if (p != null) p.Stats(res.Bytes, total, res.Transfers);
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
