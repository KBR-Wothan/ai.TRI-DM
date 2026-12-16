using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Aitri.Resilienz
{
    /// <summary>Protokoll eines Sicherungslaufs: Text, lokale Ablage und Kopie am Ziel.</summary>
    public static class BackupLog
    {
        const int MaxPlanned = 1000;
        // Mit Byte-Order-Mark, damit der Editor von Windows die Umlaute sicher erkennt
        static readonly Encoding Utf8 = new UTF8Encoding(true);

        /// <summary>Der Protokolltext in der aktuellen Sprache der Oberfläche.</summary>
        public static string Format(RunReport r)
        {
            var sb = new StringBuilder();
            Action<string> line = s => sb.Append(s).Append("\r\n");
            string kind = r.Full ? L.T("Abgleich") : L.T("regulär");
            if (r.DryRun) kind = L.T("Probelauf") + " (" + kind + ")";
            TimeSpan dur = r.End >= r.Start ? r.End - r.Start : TimeSpan.Zero;

            line(L.T("ai.TRI – Sicherungsprotokoll"));
            line(L.F("Job: {0}", r.JobName));
            line(L.F("Ziel: {0}", r.TargetName));
            line(L.F("Beginn: {0}", r.Start.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
            line(L.F("Ende: {0}", r.End.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
            line(L.F("Dauer: {0}", ((int)dur.TotalHours).ToString("00") + dur.ToString("\\:mm\\:ss")));
            line(L.F("Art: {0}", kind));
            line("");
            line(L.F("neu: {0}", r.New));
            line(L.F("geändert: {0}", r.Changed));
            line(L.F("versioniert: {0}", r.Versioned));
            line(L.F("gelöscht: {0}", r.Deleted));
            line(L.F("übersprungen: {0}", r.Skipped));
            line(L.F("nur online: {0}", r.Online));
            line(L.F("Datenmenge: {0}", Fmt.Size(r.Bytes)));
            if (r.Corrected > 0) line(L.F("am Ziel korrigiert: {0}", r.Corrected));
            // verschlüsseltes Ziel: der angelegte Stand (Kennung, wie restic sie kurz zeigt) und die Anzahl der Stände
            if (!string.IsNullOrEmpty(r.Snapshot)) line(L.F("Stand: {0}", r.Snapshot.Length > 8 ? r.Snapshot.Substring(0, 8) : r.Snapshot));
            if (r.Snapshots > 0) line(L.F("Stände am Ziel: {0}", r.Snapshots));

            if (r.Planned.Count > 0)
            {
                line("");
                line(L.T("Geplante Änderungen:"));
                foreach (string s in r.Planned.Take(MaxPlanned)) line("  " + s);
                if (r.Planned.Count > MaxPlanned) line(L.F("  … und {0} weitere", r.Planned.Count - MaxPlanned));
            }
            // Spiegel, Abgleichlauf: was am Ziel vom letzten Stand abwich und auf den Stand der Quelle gebracht wurde
            if (r.CorrectedRels.Count > 0)
            {
                line("");
                line(L.T("Am Ziel korrigiert:"));
                foreach (string s in r.CorrectedRels.Take(MaxPlanned)) line("  " + s);
                if (r.CorrectedRels.Count > MaxPlanned) line(L.F("  … und {0} weitere", r.CorrectedRels.Count - MaxPlanned));
            }
            if (r.Warnings.Count > 0)
            {
                line("");
                line(L.F("Warnungen ({0}):", r.Warnings.Count));
                foreach (string s in r.Warnings) line("  " + s);
            }
            if (r.Errors.Count > 0)
            {
                line("");
                line(L.F("Fehler ({0}):", r.Errors.Count));
                foreach (string s in r.Errors) line("  " + s);
            }
            line("");
            line(L.F("Ergebnis: {0}", ResultText(r.Result)));
            return sb.ToString();
        }

        public static string ResultText(BackupResult res)
        {
            switch (res)
            {
                case BackupResult.Ok: return L.T("Fehlerfrei");
                case BackupResult.Warnings: return L.T("Mit Warnungen");
                case BackupResult.TargetUnreachable: return L.T("Ziel nicht erreichbar");
                case BackupResult.AuthExpired: return L.T("Anmeldung abgelaufen");
                case BackupResult.AuthMissing: return L.T("Nicht angemeldet");
                case BackupResult.QuotaFull: return L.T("Speicher voll");
                case BackupResult.Blocked: return L.T("Vom Unternehmen gesperrt");
                case BackupResult.AlreadyRunning: return L.T("Lauf läuft bereits");
                case BackupResult.PasswordMissing: return L.T("Kennwort fehlt oder passt nicht");
                case BackupResult.RepoMismatch: return L.T("Sicherung am Ziel fehlt oder ist eine andere");
                default: return L.T("Fehlgeschlagen");
            }
        }

        /// <summary>Schreibt das Protokoll nach &lt;DataDir&gt;\protokolle\&lt;jobId&gt;\&lt;Stempel&gt;.txt und gibt den Pfad zurück.</summary>
        public static string WriteLocal(RunReport r)
        {
            string dir = Path.Combine(BackupPaths.DataDir, "protokolle", Safe(r.JobId, "job"));
            return Write(dir, StampOf(r), r);
        }

        /// <summary>Kopie am Ziel (_archivemanager/protokolle/&lt;Stempel&gt;.txt) über den Zielzugriff (rclone). Null, wenn nichts
        /// zu schreiben ist: Spiegel (Protokolle nur lokal, damit der Spiegel eine genaue Kopie bleibt), Probelauf, kein
        /// Stempel (z. B. fremder Zielordner) oder ein Ergebnis, bei dem das Ziel nicht nutzbar ist (nicht erreichbar,
        /// Anmeldung abgelaufen oder fehlt, Speicher voll, gesperrt, Lauf läuft bereits). Ebenso bei einem abgebrochenen
        /// Lauf: Abbrechen soll sofort wirken, dieser rclone-Aufruf ließe sich nicht abbrechen (das Protokoll liegt lokal).
        /// Rückgabe: Pfad zur Anzeige – bei Cloud-Zielen der Ordner beim Anbieter, ohne Remote-Namen.</summary>
        public static string WriteTarget(RunReport r, BackupTarget t)
        {
            // nur Zeitreise: ein Spiegel bleibt eine genaue Kopie, und an ein verschlüsseltes Ziel kommt nie etwas Lesbares (F8)
            switch (t.Mode)
            {
                case StoreMode.Mirror: return null;
                case StoreMode.Encrypted: return null;
                case StoreMode.TimeTravel: break;
                default: throw new NotSupportedException(@"StoreMode " + t.Mode);
            }
            if (r.DryRun || r.Cancelled || string.IsNullOrEmpty(r.Stamp) || !TargetUsable(r.Result)) return null;
            var fs = new TargetFs(t, Rclone.For(t));
            const string dir = TargetLayout.Meta + "/" + TargetLayout.Logs;
            // Ein früheres Protokoll gleichen Stempels (fortgesetzter Lauf, zwei Ziele) wird nie überschrieben.
            var taken = fs.List(dir, false);
            string name = r.Stamp + ".txt";
            for (int n = 2; taken.ContainsKey(name); n++) name = r.Stamp + "_" + n + ".txt";
            byte[] data;
            using (var m = new MemoryStream())
            {
                using (var w = new StreamWriter(m, Utf8)) w.Write(Format(r));
                data = m.ToArray();
            }
            fs.WriteAtomic(dir + "/" + name, data);
            return fs.Display(dir + "/" + name);
        }

        /// <summary>
        /// Meldung „Ziel voll“ für ein lokales oder Netz-Ziel (U17): bei Zeitreise mit dem Hinweis, dass ältere Fassungen in „versionen“ liegen
        /// und sich dort von Hand löschen lassen; sonst (Spiegel, verschlüsselt) nur der erste Satz.
        /// </summary>
        public static string TargetFullText(StoreMode mode)
        {
            switch (mode)
            {
                case StoreMode.TimeTravel: return L.T("Am Ziel ist kein Platz mehr frei. Ältere Fassungen liegen in „versionen“ und lassen sich dort von Hand löschen.");
                case StoreMode.Mirror:
                case StoreMode.Encrypted: return L.T("Am Ziel ist kein Platz mehr frei.");
                default: throw new NotSupportedException(@"StoreMode " + mode);
            }
        }

        static bool TargetUsable(BackupResult res)
        {
            switch (res)
            {
                case BackupResult.TargetUnreachable:
                case BackupResult.AuthExpired:
                case BackupResult.AuthMissing:
                case BackupResult.QuotaFull:
                case BackupResult.Blocked:
                case BackupResult.AlreadyRunning:
                case BackupResult.PasswordMissing:
                case BackupResult.RepoMismatch: return false;
                default: return true;
            }
        }

        static string StampOf(RunReport r)
        {
            return string.IsNullOrEmpty(r.Stamp) ? r.Start.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture) : r.Stamp;
        }

        // Dateiname ohne Pfadzeichen
        static string Safe(string s, string fallback)
        {
            if (string.IsNullOrEmpty(s)) return fallback;
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s;
        }

        // Ein früheres Protokoll gleichen Stempels (fortgesetzter Lauf, zwei Ziele) wird nie überschrieben.
        static string Write(string dir, string stamp, RunReport r)
        {
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, stamp + ".txt");
            for (int n = 2; File.Exists(path); n++) path = Path.Combine(dir, stamp + "_" + n + ".txt");
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, Format(r), Utf8);
            File.Move(tmp, path);
            return path;
        }
    }

    /// <summary>
    /// Kommandozeile: --cli job &lt;Name|Id&gt; [ziel=…] [full=1] [dryrun=1] für Aufträge alter Art (jobs.json). Rückgabe 0 / 3 / 4 / 5 /
    /// 13-21 (siehe ExitCode). Einen Zielordner ohne Job-Kennung übernimmt dieser Weg nie (F1, ohne Fenster). Spiegelziele haben hier keine Erstlauf-Bestätigung (R4): Ein echter Lauf lehnt sie ab (19), ein Probelauf geht.
    /// </summary>
    public static class BackupCli
    {
        public static int Run(string jobName, IDictionary<string, string> kv)
        {
            Func<string, string> get = k => { string v; return kv.TryGetValue(k, out v) ? v : null; };
            string data = get("data");
            if (!string.IsNullOrEmpty(data)) BackupPaths.DataDirOverride = data;

            BackupJob job;
            try { job = BackupJobStore.Find(jobName); }
            catch (Exception ex)
            {
                // kaputte jobs.json (JsonException u. a.) verständlich melden
                Console.Error.WriteLine(L.F("Die Jobdatei ist nicht lesbar: {0} ({1})", Path.Combine(BackupPaths.DataDir, "jobs.json"), ex.Message));
                return 5;
            }
            if (job == null)
            {
                Console.Error.WriteLine(L.F("Job nicht gefunden: {0}", jobName));
                return 3;
            }

            var targets = job.Targets;
            string only = get("ziel");
            if (!string.IsNullOrEmpty(only))
            {
                targets = job.Targets.Where(t => string.Equals(t.Id, only, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(t.Name, only, StringComparison.OrdinalIgnoreCase)).ToList();
                if (targets.Count == 0)
                {
                    Console.Error.WriteLine(L.F("Ziel nicht gefunden: {0}", only));
                    return 3;
                }
            }
            if (!File.Exists(BackupPaths.Rclone))
            {
                Console.Error.WriteLine(L.F("rclone fehlt: {0}", BackupPaths.Rclone));
                return 4;
            }

            bool full = get("full") == "1", dry = get("dryrun") == "1";
            var results = new List<BackupResult>();
            bool refused = false;
            // Läufe und Protokolle unter einer Sperre (ein Lauf je Benutzer): Kein anderer Lauf schreibt dazwischen ins
            // Ziel. Hält sie ein anderer, holt Run sie selbst erneut und meldet „Lauf läuft bereits“.
            IDisposable held = null;
            try { held = BackupRunLock.TryAcquire(); }
            catch (Exception) { }   // Run meldet den Fehler beim eigenen Versuch
            try
            {
                foreach (var t in targets)
                {
                    if (!dry && t.Mode == StoreMode.Mirror)
                    {
                        // Ein Spiegel löscht am Ziel; bestätigt wird nur ein Spiegel-Job von ai.TRI (Fenster „Spiegeln“)
                        Console.WriteLine(L.F("{0} -> {1}: {2}", job.Name, t.Name, L.T("nicht bestätigt")));
                        Console.WriteLine(L.F("Das Ziel „{0}“ ist ein Spiegel aus jobs.json und lässt sich nicht bestätigen – nur ein Probelauf (dryrun=1) ist möglich. Zum Spiegeln einen Spiegel-Job in ai.TRI anlegen.", t.Name));
                        refused = true;
                        continue;
                    }
                    // F1: ein Lauf über die Kommandozeile hat kein Fenster – er übernimmt nie einen Zielordner ohne Job-Kennung
                    var rep = BackupRunner.Run(job, t, new RunOptions { Full = full, DryRun = dry, MayClaim = false }, new Progress(), held);
                    string local = null;
                    try { local = BackupLog.WriteLocal(rep); }
                    catch (Exception ex) { Console.Error.WriteLine(L.F("Protokoll nicht geschrieben: {0}", ex.Message)); }
                    string remote = null;
                    try { remote = BackupLog.WriteTarget(rep, t); }
                    catch (Exception ex) { Console.Error.WriteLine(L.F("Protokoll am Ziel nicht geschrieben: {0}", ex.Message)); }

                    try { RunHistory.Append(job.Id, t.Id, dry ? RunKind.DryRun : full ? RunKind.Full : RunKind.Regular, rep, local); }
                    catch (Exception ex) { Console.Error.WriteLine(L.F("Verlauf nicht geschrieben: {0}", ex.Message)); }

                    Console.WriteLine(L.F("{0} -> {1}: {2}", job.Name, t.Name, BackupLog.ResultText(rep.Result)));
                    if (local != null) Console.WriteLine(local);
                    if (remote != null) Console.WriteLine(remote);
                    if (rep.Unclaimed) Console.WriteLine(rep.Errors[0]);

                    results.Add(rep.Result);
                }
            }
            finally { if (held != null) held.Dispose(); }
            return ExitCode(results, refused);
        }

        /// <summary>
        /// Rückgabewert über alle Ziele: 16 &gt; 17 &gt; 18 &gt; 20 &gt; 21 &gt; 19 &gt; 14 &gt; 15 &gt; 13 &gt; 0 – 19, wenn ein Ziel nicht bestätigt war
        /// (<paramref name="notConfirmed"/>, R4).
        /// </summary>
        public static int ExitCode(IEnumerable<BackupResult> results, bool notConfirmed)
        {
            int code = ExitCode(results);
            return notConfirmed && code is not (16 or 17 or 18 or 20 or 21) ? 19 : code;
        }

        /// <summary>Rückgabewert über alle Ziele: 16 &gt; 17 &gt; 18 &gt; 20 &gt; 21 &gt; 14 &gt; 15 &gt; 13 &gt; 0 (20 Kennwort fehlt, ist nicht lesbar
        /// oder passt nicht; 21 Sicherung am Ziel fehlt oder ist eine andere – nur verschlüsselte Ziele).</summary>
        public static int ExitCode(IEnumerable<BackupResult> results)
        {
            bool auth = false, quota = false, blocked = false, unreach = false, running = false, other = false;
            bool password = false, repo = false;
            foreach (var r in results)
                switch (r)
                {
                    case BackupResult.Ok: break;
                    case BackupResult.AuthExpired:
                    case BackupResult.AuthMissing: auth = true; break;
                    case BackupResult.QuotaFull: quota = true; break;
                    case BackupResult.Blocked: blocked = true; break;
                    case BackupResult.TargetUnreachable: unreach = true; break;
                    case BackupResult.AlreadyRunning: running = true; break;
                    case BackupResult.PasswordMissing: password = true; break;
                    case BackupResult.RepoMismatch: repo = true; break;
                    default: other = true; break;
                }
            if (auth) return 16;
            if (quota) return 17;
            if (blocked) return 18;
            if (password) return 20;
            if (repo) return 21;
            if (unreach) return 14;
            if (running) return 15;
            return other ? 13 : 0;
        }
    }
}
