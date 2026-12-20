using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace Aitri.Resilienz
{
    /// <summary>Ergebnis eines restic-Aufrufs. ExitCode -1: abgebrochen; -2: gar nicht gestartet (restic.exe fehlt, ist kein voller
    /// Pfad oder lässt sich nicht starten, oder der Prozess ließ sich nicht an ChildJob.Tree binden) – dann steht der Grund in
    /// Errors; -3: Zeitgrenze überschritten, restic wurde beendet (<see cref="Restic.Timeout"/>, <see cref="Restic.IdleTimeout"/>).</summary>
    public sealed class ResticResult
    {
        public int ExitCode;
        /// <summary>Alles, was restic auf der Standardausgabe schreibt und was nicht Fortschritt, Fehler oder Zusammenfassung des
        /// Sicherns ist (z. B. die Ausgabe von "cat config" oder "snapshots --json"), Zeile für Zeile.</summary>
        public string StdOut = "";
        /// <summary>Fehlermeldungen, Namen von Remotes durch den Kontonamen ersetzt: JSON-Fehler von restic immer; Klartext von
        /// Standardfehler und die Meldung "exit_error" nur bei Rückgabewert ungleich 0; bei -2 der Grund des Nichtstartens.</summary>
        public List<string> Errors = new List<string>();
        /// <summary>Pfade der Dateien, die restic nicht lesen konnte (Rückgabewert 3).</summary>
        public List<string> FailedPaths = new List<string>();
        /// <summary>Die Meldungen "exit_error" (nur bei Rückgabewert ungleich 0), auch in <see cref="Errors"/>.</summary>
        public List<string> ExitErrors = new List<string>();
        public long DataAdded;
        public string SnapshotId;
        /// <summary>Die Argumente des Aufrufs wie in CallLog (ohne die festen Zusätze und ohne die Standardeingabe).</summary>
        public List<string> Args = new List<string>();
    }

    /// <summary>Startet restic.exe für ein verschlüsseltes Ziel und wertet das JSON der Ausgabe aus. Übernommen aus ArchiveManager
    /// v1.9.0. Das Kennwort geht nur über die Umgebung des Kindprozesses (RESTIC_PASSWORD), nie als Argument; geerbte RESTIC_*-
    /// und RCLONE_*-Variablen werden entfernt. Cloud-Ziele erreicht restic über das mitgelieferte rclone mit der verschlüsselten
    /// Konfiguration des Programms. restic startet dieses rclone selbst und gibt ihm seine Umgebung mit: RESTIC_PASSWORD ist darum auch in
    /// der Umgebung des rclone-Prozesses sichtbar (restic braucht die Variable, ein enger Weg ist nicht möglich). Hingenommen, weil rclone
    /// mitgeliefert ist und seine Umgebung nicht protokolliert (Schlussprüfung A-M7).
    /// Gestartet wird nur <see cref="BackupPaths.Restic"/> als voller Pfad (keine Suche über PATH).
    /// Jeder Aufruf ist abbrechbar (Progress.Cancel) und zeitlich begrenzt (<see cref="Timeout"/>, <see cref="IdleTimeout"/>);
    /// beendet wird immer der ganze Prozessbaum (restic und sein rclone).</summary>
    public sealed class Restic
    {
        readonly string exe;
        readonly BackupTarget target;
        readonly string password;
        readonly string rcloneProgram, rcloneConfig, rcloneConfigPass;
        readonly object logLock = new object();

        /// <summary>Zusätzliche Umgebungsvariablen nur für den Kindprozess; sie gelten zuletzt und dürfen alles überschreiben.</summary>
        public readonly Dictionary<string, string> ExtraEnv = new Dictionary<string, string>();

        /// <summary>Für Tests: je Aufruf eine Zeile, die Argumente des Aufrufers mit Leerzeichen verbunden – auch für einen Aufruf,
        /// der nicht gestartet werden konnte (ExitCode -2).</summary>
        public readonly List<string> CallLog = new List<string>();

        /// <summary>Höchste Gesamtdauer eines Aufrufs; null (Vorgabe): <see cref="DefaultTimeout"/> des Befehls.</summary>
        public TimeSpan? Timeout;

        /// <summary>Höchste Dauer ohne jede Zeile von restic (Standardausgabe oder -fehler). Mit RESTIC_PROGRESS_FPS meldet restic
        /// beim Sichern und Holen mehrmals je Sekunde den Stand; bleibt das so lange aus, hängt der Aufruf.</summary>
        public TimeSpan IdleTimeout = DefaultIdleTimeout;

        /// <summary>Vorgabe für <see cref="IdleTimeout"/>.</summary>
        public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromMinutes(30);

        /// <summary>Nur für Tests: wird auf das Ergebnis jedes Aufrufs angewendet und darf es ersetzen.</summary>
        internal Func<ResticResult, ResticResult> AfterRun;

        /// <summary>Nur für Tests: bindet den gestarteten Prozess an das Job-Objekt (false: gescheitert). Vorgabe: ChildJob.Tree.</summary>
        internal Func<Process, bool> BindToJob = p => ChildJob.Tree.Add(p);

        /// <summary>Nur für Tests: sieht die fertige Startinfo (Argumente, Umgebung) unmittelbar vor dem Start.</summary>
        internal Action<ProcessStartInfo> Starting;

        /// <summary>Bildwiederholrate der Statuszeilen; ohne sie meldet restic ohne Terminal keinen Fortschritt.</summary>
        const string ProgressFps = "2";

        // Befehle, die mit der Datenmenge wachsen: nur durch die Zeit ohne Ausgabe begrenzt (und eine Woche insgesamt)
        static readonly HashSet<string> LongCommands = new HashSet<string>(
            new[] { @"backup", @"restore", @"forget", @"prune", @"check", @"copy", @"rewrite", @"ls", @"find", @"dump", @"stats" }, StringComparer.Ordinal);

        /// <summary>Gesamtdauer, die ein Aufruf höchstens brauchen darf, nach dem Befehl (erstes Argument): Verwaltung (init, cat,
        /// snapshots, key, unlock …) 15 Minuten, Sichern, Holen und Ähnliches eine Woche.</summary>
        public static TimeSpan DefaultTimeout(IList<string> args)
        {
            string cmd = args != null && args.Count > 0 ? args[0] ?? "" : "";
            return LongCommands.Contains(cmd) ? TimeSpan.FromDays(7) : TimeSpan.FromMinutes(15);
        }

        Restic(BackupTarget t, string password)
        {
            if (t == null) throw new ArgumentNullException("t");
            exe = BackupPaths.Restic;
            target = t;
            this.password = password;
            if (t.IsCloud)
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
            if (t.IsCloud) return @"rclone:" + (t.Remote ?? "") + @":" + (t.Path ?? "").Trim('/');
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
            lock (logLock) CallLog.Add(string.Join(@" ", args));
            // Nur der volle Pfad aus BackupPaths.Restic: ein bloßer Name oder ein relativer Pfad würde über PATH bzw. das
            // Arbeitsverzeichnis gesucht und könnte ein fremdes Programm mit dem Kennwort in der Umgebung starten.
            if (string.IsNullOrEmpty(exe) || !Path.IsPathFullyQualified(exe) || !File.Exists(exe))
            {
                res.ExitCode = -2;
                res.Errors.Add(L.F("restic fehlt: {0}", exe ?? ""));
                return res;
            }
            if (p != null && p.Cancel) { res.ExitCode = -1; return res; }      // schon abgebrochen: gar nicht erst starten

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
            foreach (string a in args) psi.ArgumentList.Add(a);
            psi.ArgumentList.Add(@"--json");
            psi.ArgumentList.Add(@"--cache-dir"); psi.ArgumentList.Add(BackupPaths.ResticCache);
            psi.ArgumentList.Add(@"-r"); psi.ArgumentList.Add(RepoAddress(target));
            if (target.IsCloud) { psi.ArgumentList.Add(@"-o"); psi.ArgumentList.Add(ProgramOption(rcloneProgram)); }

            // Fremde restic- und rclone-Einstellungen des Benutzers dürfen nie hineinwirken.
            var env = psi.Environment;
            var drop = new List<string>();
            foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
            {
                string k = (string)e.Key;
                if (k.StartsWith(@"RESTIC_", StringComparison.OrdinalIgnoreCase) || k.StartsWith(@"RCLONE_", StringComparison.OrdinalIgnoreCase)) drop.Add(k);
            }
            foreach (string k in drop) env.Remove(k);
            if (!string.IsNullOrEmpty(password)) env[@"RESTIC_PASSWORD"] = password;
            env[@"RESTIC_PROGRESS_FPS"] = ProgressFps;
            if (target.IsCloud)
            {
                env[@"RCLONE_CONFIG"] = rcloneConfig;
                if (!string.IsNullOrEmpty(rcloneConfigPass)) env[@"RCLONE_CONFIG_PASS"] = rcloneConfigPass;
            }
            foreach (var kv in ExtraEnv) env[kv.Key] = kv.Value;

            var other = new List<string>();      // Zeilen auf Standardfehler, die kein JSON waren
            var exitMessages = new List<string>();
            var stdout = new StringBuilder();
            TimeSpan total = Timeout ?? DefaultTimeout(args);
            TimeSpan idle = IdleTimeout;
            var clock = Stopwatch.StartNew();
            long lastLine = 0;                   // Zeitpunkt der letzten Zeile (Ticks der Stoppuhr)

            var starting = Starting;
            if (starting != null) starting(psi);

            using (var proc = new Process { StartInfo = psi })
            {
                try { proc.Start(); }
                catch (Exception ex)
                {
                    // restic.exe lässt sich nicht starten: kein Ausnahmefall für den Aufrufer
                    res.ExitCode = -2;
                    res.Errors.Add(L.F("restic konnte nicht gestartet werden ({0}): {1}", exe, ex.Message));
                    return res;
                }
                // Endet das Programm hart, beendet Windows restic und das von ihm gestartete rclone mit. Zwischen Process.Start und
                // der Zuordnung liegt ein kurzes Fenster; ein in dieser Zeit gestarteter Prozess gehörte nicht zum Job-Objekt.
                // restic startet rclone aber erst, nachdem es seine Optionen gelesen und das Repository geöffnet hat (Millisekunden
                // später); die Zuordnung ist bis dahin längst erfolgt. Misslingt sie, darf der Lauf nicht weitergehen: sonst ließe
                // sich restic nach hartem Ende des Programms nicht mehr mit beenden und schriebe weiter ins Ziel.
                if (!BindToJob(proc) && OperatingSystem.IsWindows() && !proc.HasExited)
                {
                    try { proc.Kill(true); proc.WaitForExit(5000); } catch (Exception) { /* schon beendet: nichts mehr zu tun */ }
                    res.ExitCode = -2;
                    res.Errors.Add(L.T("restic ließ sich nicht an die Verwaltung der Kindprozesse binden und wurde beendet."));
                    return res;
                }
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
                            Interlocked.Exchange(ref lastLine, clock.ElapsedTicks);
                            if (line.Length == 0) continue;
                            if (!HandleLine(line, res, p, exitMessages, true)) lock (stdout) stdout.Append(line).Append('\n');
                        }
                    }
                    catch (Exception) { /* Strom geschlossen (Prozess beendet oder abgebrochen): Rest fehlt, der Rückgabewert zählt */ }
                });
                var errTask = System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        string line;
                        while ((line = proc.StandardError.ReadLine()) != null)
                        {
                            Interlocked.Exchange(ref lastLine, clock.ElapsedTicks);
                            if (line.Length == 0) continue;
                            if (!HandleLine(line, res, p, exitMessages, false)) lock (other) other.Add(line);
                        }
                    }
                    catch (Exception) { /* wie Standardausgabe */ }
                });

                bool cancelled = false, timedOut = false;
                while (!proc.WaitForExit(200))
                {
                    bool cancel = p != null && p.Cancel;
                    long last = Interlocked.Read(ref lastLine);
                    var quiet = TimeSpan.FromSeconds((clock.ElapsedTicks - last) / (double)Stopwatch.Frequency);
                    bool late = clock.Elapsed > total || quiet > idle;
                    if (!cancel && !late) continue;
                    // -1 bzw. -3 nur, wenn Abbruch oder Zeitgrenze einen noch laufenden Prozess traf; Kill(true) beendet auch rclone
                    bool hit;
                    try
                    {
                        hit = !proc.HasExited;
                        if (hit) proc.Kill(true);
                    }
                    catch (Exception) { hit = !proc.HasExited; }
                    if (hit) { if (cancel) cancelled = true; else timedOut = true; }
                    break;
                }
                // nach Kill(true) endet der Prozess sofort; begrenzt warten, damit nichts hängen bleibt
                bool exited = proc.WaitForExit(15000);
                try { System.Threading.Tasks.Task.WaitAll(new[] { outTask, errTask }, 5000); } catch (Exception) { /* die Leser fangen selbst; nur die Wartezeit begrenzen */ }

                if (cancelled) res.ExitCode = -1;
                else if (timedOut || !exited) res.ExitCode = -3;
                else res.ExitCode = proc.ExitCode;
            }
            lock (stdout) res.StdOut = stdout.ToString();
            if (res.ExitCode == -3) res.Errors.Add(ResticErrors.Text(ResticProblem.TimedOut));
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
                res.ExitErrors.AddRange(exitMessages);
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
            return @"""rclone.program=""""" + program.Replace('\\', '/') + @"""""""";
        }

        // "<Pfad> does not exist, skipping", "<Pfad> cannot be accessed, skipping" u. ä.: so nennt restic auf Standardfehler die
        // Dateien der Liste, die es nicht lesen konnte (Rückgabewert 3)
        static readonly Regex SkippedFile = new Regex(@"^(?<p>.+?) (?:does not exist|cannot be accessed|is not accessible|could not be read)\b.*, skipping\s*$",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        void MaskRemote(ResticResult res)
        {
            if (!target.IsCloud || res.Errors.Count == 0 || string.IsNullOrEmpty(target.Remote)) return;
            string label = null;
            try { var f = Rclone.RemoteLabel; label = f == null ? null : f(target.Remote); } catch (Exception) { /* Kontoname nicht lesbar: allgemeiner Name */ }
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
                    string type = Str(root, @"message_type");
                    switch (type)
                    {
                        case @"status":
                            // Sichern meldet bytes_done/files_done, Wiederherstellen (restore) bytes_restored/files_restored
                            if (p != null)
                                p.Stats(Long(root, @"bytes_done") + Long(root, @"bytes_restored"), Long(root, @"total_bytes"),
                                    Long(root, @"files_done") + Long(root, @"files_restored"));
                            return true;
                        case @"verbose_status":
                            return true;
                        case @"error":
                            {
                                string msg = "";
                                if (root.TryGetProperty(@"error", out var er))
                                    msg = er.ValueKind == JsonValueKind.Object ? Str(er, @"message") : er.ValueKind == JsonValueKind.String ? er.GetString() : er.ToString();
                                string item = Str(root, @"item");
                                lock (res)
                                {
                                    res.Errors.Add(string.IsNullOrEmpty(item) ? msg : item + @": " + msg);
                                    if (!string.IsNullOrEmpty(item)) res.FailedPaths.Add(item);
                                }
                                return true;
                            }
                        case @"summary":
                            res.DataAdded = Long(root, @"data_added");
                            res.SnapshotId = Str(root, @"snapshot_id");
                            return true;
                        case @"exit_error":
                            {
                                string msg = Str(root, @"message");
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
