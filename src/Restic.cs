using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ToxArchiv
{
    /// <summary>Ergebnis eines restic-Aufrufs. ExitCode -1: abgebrochen.</summary>
    public sealed class ResticResult
    {
        public int ExitCode;
        /// <summary>Alles, was restic auf der Standardausgabe schreibt und was nicht Fortschritt, Fehler oder Zusammenfassung des
        /// Sicherns ist (z. B. die Ausgabe von "cat config" oder "snapshots --json"), Zeile für Zeile.</summary>
        public string StdOut = "";
        /// <summary>Fehlermeldungen (bei Rückgabewert ungleich 0), Namen von Remotes durch den Kontonamen ersetzt.</summary>
        public List<string> Errors = new List<string>();
        /// <summary>Pfade der Dateien, die restic nicht lesen konnte (Rückgabewert 3).</summary>
        public List<string> FailedPaths = new List<string>();
        public long DataAdded;
        public string SnapshotId;
        /// <summary>Die Argumente des Aufrufs wie in CallLog (ohne die festen Zusätze und ohne die Standardeingabe).</summary>
        public List<string> Args = new List<string>();
    }

    /// <summary>Startet restic.exe für ein verschlüsseltes Ziel und wertet das JSON der Ausgabe aus. Das Kennwort geht nur über
    /// die Umgebung des Kindprozesses (RESTIC_PASSWORD), nie als Argument. Cloud-Ziele erreicht restic über das mitgelieferte
    /// rclone mit der verschlüsselten Konfiguration des Programms.</summary>
    public sealed class Restic
    {
        readonly string exe;
        readonly BackupTarget target;
        readonly string password;
        readonly string rcloneProgram, rcloneConfig, rcloneConfigPass;
        readonly object logLock = new object();

        /// <summary>Zusätzliche Umgebungsvariablen nur für den Kindprozess; sie gelten zuletzt und dürfen alles überschreiben.</summary>
        public readonly Dictionary<string, string> ExtraEnv = new Dictionary<string, string>();

        /// <summary>Für Tests: je Aufruf eine Zeile, die Argumente des Aufrufers mit Leerzeichen verbunden.</summary>
        public readonly List<string> CallLog = new List<string>();

        /// <summary>Nur für Tests: wird auf das Ergebnis jedes Aufrufs angewendet und darf es ersetzen.</summary>
        internal Func<ResticResult, ResticResult> AfterRun;

        /// <summary>Bildwiederholrate der Statuszeilen; ohne sie meldet restic ohne Terminal keinen Fortschritt.</summary>
        const string ProgressFps = "2";

        Restic(BackupTarget t, string password)
        {
            exe = BackupPaths.Restic;
            target = t;
            this.password = password;
            if (t != null && t.IsCloud)
            {
                rcloneProgram = BackupPaths.Rclone;
                rcloneConfig = RcloneConfig.FilePath;
                rcloneConfigPass = RcloneConfig.Password();
            }
        }

        /// <summary>restic für das Ziel mit dem Kennwort des Auftrags.</summary>
        public static Restic For(BackupTarget t, string password)
        {
            return new Restic(t, password);
        }

        /// <summary>Adresse des Repositorys: lokal und Netz der Pfad, Cloud "rclone:&lt;Remote&gt;:&lt;Pfad&gt;".</summary>
        public static string RepoAddress(BackupTarget t)
        {
            if (t.IsCloud) return "rclone:" + (t.Remote ?? "") + ":" + (t.Path ?? "").Trim('/');
            return t.Path ?? "";
        }

        /// <param name="stdin">Text, der auf die Standardeingabe des Kindprozesses geschrieben wird (danach geschlossen), z. B.
        /// das neue Kennwort bei "key add". Er erscheint nie in CallLog, Args, Errors oder StdOut.</param>
        public ResticResult Run(IList<string> args, Progress p, string stdin = null)
        {
            var res = RunProcess(args, p, stdin);
            var hook = AfterRun;
            return hook != null ? hook(res) ?? res : res;
        }

        ResticResult RunProcess(IList<string> args, Progress p, string stdin)
        {
            var res = new ResticResult();
            res.Args.AddRange(args);
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,      // immer: restic fragt nie auf einer Konsole nach, fehlende Eingabe ist ein Fehler
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            lock (logLock) CallLog.Add(string.Join(" ", args));
            foreach (string a in args) psi.ArgumentList.Add(a);
            psi.ArgumentList.Add("--json");
            psi.ArgumentList.Add("--cache-dir"); psi.ArgumentList.Add(BackupPaths.ResticCache);
            psi.ArgumentList.Add("-r"); psi.ArgumentList.Add(RepoAddress(target));
            if (target.IsCloud) { psi.ArgumentList.Add("-o"); psi.ArgumentList.Add(ProgramOption(rcloneProgram)); }

            // Fremde restic- und rclone-Einstellungen des Benutzers dürfen nie hineinwirken.
            var env = psi.Environment;
            var drop = new List<string>();
            foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
            {
                string k = (string)e.Key;
                if (k.StartsWith("RESTIC_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("RCLONE_", StringComparison.OrdinalIgnoreCase)) drop.Add(k);
            }
            foreach (string k in drop) env.Remove(k);
            if (!string.IsNullOrEmpty(password)) env["RESTIC_PASSWORD"] = password;
            env["RESTIC_PROGRESS_FPS"] = ProgressFps;
            if (target.IsCloud)
            {
                env["RCLONE_CONFIG"] = rcloneConfig;
                if (!string.IsNullOrEmpty(rcloneConfigPass)) env["RCLONE_CONFIG_PASS"] = rcloneConfigPass;
            }
            foreach (var kv in ExtraEnv) env[kv.Key] = kv.Value;

            var other = new List<string>();      // Zeilen auf Standardfehler, die kein JSON waren
            var exitMessages = new List<string>();
            var stdout = new StringBuilder();

            using (var proc = new Process { StartInfo = psi })
            {
                proc.Start();
                // Endet das Programm hart, beendet Windows restic und das von ihm gestartete rclone mit
                ChildJob.Tree.Add(proc);
                try
                {
                    if (stdin != null)
                    {
                        var bytes = new UTF8Encoding(false).GetBytes(stdin);
                        proc.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                        proc.StandardInput.BaseStream.Flush();
                    }
                    proc.StandardInput.Close();
                }
                catch (Exception) { }            // Prozess schon beendet

                var outTask = System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        string line;
                        while ((line = proc.StandardOutput.ReadLine()) != null)
                        {
                            if (line.Length == 0) continue;
                            if (!HandleLine(line, res, p, exitMessages, true)) stdout.Append(line).Append('\n');
                        }
                    }
                    catch (Exception) { }
                });
                var errTask = System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        string line;
                        while ((line = proc.StandardError.ReadLine()) != null)
                        {
                            if (line.Length == 0) continue;
                            if (!HandleLine(line, res, p, exitMessages, false)) lock (other) other.Add(line);
                        }
                    }
                    catch (Exception) { }
                });

                bool cancelled = false;
                while (!proc.WaitForExit(200))
                {
                    if (p != null && p.Cancel)
                    {
                        // -1 nur, wenn der Abbruch einen noch laufenden Prozess traf; Kill(true) beendet auch rclone
                        try
                        {
                            if (!proc.HasExited) { proc.Kill(true); cancelled = true; }
                        }
                        catch (Exception) { cancelled = !proc.HasExited; }
                        break;
                    }
                }
                proc.WaitForExit();
                try { System.Threading.Tasks.Task.WaitAll(new[] { outTask, errTask }, 5000); } catch (Exception) { }

                res.ExitCode = cancelled ? -1 : proc.ExitCode;
            }
            res.StdOut = stdout.ToString();
            if (res.ExitCode != 0)
            {
                lock (other)
                    foreach (var line in other)
                    {
                        res.Errors.Add(line);
                        var m = SkippedFile.Match(line);
                        if (m.Success) res.FailedPaths.Add(m.Groups["p"].Value);
                    }
                res.Errors.AddRange(exitMessages);
            }
            MaskRemote(res);
            return res;
        }

        /// <summary>Wert für "-o" mit dem Programm, das restic für Cloud-Ziele startet. restic liest den Wert als CSV-Feld und
        /// zerlegt das Programm dann wie eine Shell-Zeile: Rückwärts-Schrägstriche gingen verloren ("C:\…" → "C:"), Leerzeichen
        /// trennten den Pfad. Darum Schrägstriche vorwärts und der Pfad in Anführungszeichen (im CSV-Feld verdoppelt); ein
        /// Windows-Pfad enthält selbst nie Anführungszeichen.</summary>
        internal static string ProgramOption(string program)
        {
            return "\"rclone.program=\"\"" + program.Replace('\\', '/') + "\"\"\"";
        }

        // "<Pfad> does not exist, skipping", "<Pfad> cannot be accessed, skipping" u. ä.: so nennt restic auf Standardfehler die
        // Dateien der Liste, die es nicht lesen konnte (Rückgabewert 3)
        static readonly Regex SkippedFile = new Regex(@"^(?<p>.+?) (?:does not exist|cannot be accessed|is not accessible|could not be read)\b.*, skipping\s*$",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        void MaskRemote(ResticResult res)
        {
            if (!target.IsCloud || res.Errors.Count == 0 || string.IsNullOrEmpty(target.Remote)) return;
            string label = null;
            try { var f = Rclone.RemoteLabel; label = f == null ? null : f(target.Remote); } catch (Exception) { }
            if (string.IsNullOrWhiteSpace(label)) label = L.T("Cloud-Konto");
            for (int i = 0; i < res.Errors.Count; i++) res.Errors[i] = Rclone.Mask(res.Errors[i], target.Remote, label);
        }

        // Wertet eine Zeile aus; false, wenn sie kein JSON-Objekt war oder nicht zu den Meldungen des Sicherns gehört (dann gehört sie
        // in StdOut bzw. unter die Zeilen ohne JSON). Von Standardfehler gilt jede JSON-Zeile als verbraucht.
        static bool HandleLine(string line, ResticResult res, Progress p, List<string> exitMessages, bool fromStdout)
        {
            try
            {
                using (var doc = JsonDocument.Parse(line))
                {
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) return false;
                    string type = Str(root, "message_type");
                    switch (type)
                    {
                        case "status":
                            if (p != null)
                                p.Stats(Long(root, "bytes_done"), Long(root, "total_bytes"), Long(root, "files_done"));
                            return true;
                        case "verbose_status":
                            return true;
                        case "error":
                            {
                                string msg = "";
                                if (root.TryGetProperty("error", out var er))
                                    msg = er.ValueKind == JsonValueKind.Object ? Str(er, "message") : er.ValueKind == JsonValueKind.String ? er.GetString() : er.ToString();
                                string item = Str(root, "item");
                                lock (res)
                                {
                                    res.Errors.Add(string.IsNullOrEmpty(item) ? msg : item + ": " + msg);
                                    if (!string.IsNullOrEmpty(item)) res.FailedPaths.Add(item);
                                }
                                return true;
                            }
                        case "summary":
                            res.DataAdded = Long(root, "data_added");
                            res.SnapshotId = Str(root, "snapshot_id");
                            return true;
                        case "exit_error":
                            {
                                string msg = Str(root, "message");
                                if (msg.Length > 0) lock (exitMessages) exitMessages.Add(msg);
                                return true;
                            }
                        default:
                            return !fromStdout;
                    }
                }
            }
            catch (JsonException) { return false; }
        }

        static string Str(JsonElement e, string name)
        {
            return e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
        }

        static long Long(JsonElement e, string name)
        {
            return e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long l) ? l : 0;
        }
    }
}
