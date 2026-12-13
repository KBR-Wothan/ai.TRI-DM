using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Text;

namespace ToxArchiv
{
    /// <summary>Art eines Laufs: regulär, vollständiger Abgleich (Full) oder Probelauf.</summary>
    public enum RunKind { Regular, Full, DryRun }

    /// <summary>Eine Zeile des Verlaufs eines Ziels.</summary>
    public sealed class RunEntry
    {
        public DateTime Start, End;
        public RunKind Kind;
        public RunResult Result;
        public int New, Changed, Versioned, Deleted, Skipped, Corrected, Warnings, Errors;
        public string LogPath;
        /// <summary>Der Lauf wurde abgebrochen (RunReport.Cancelled).</summary>
        public bool Cancelled;
    }

    /// <summary>
    /// Verlauf je Auftrag und Ziel: &lt;DataDir&gt;\stand\&lt;Auftrag&gt;\&lt;Ziel&gt;\verlauf.tsv. Erste Zeile „#CSAM-VERLAUF 1“, danach
    /// je Lauf eine Tab-getrennte Zeile (Start, Ende als ISO 8601, Art und Ergebnis als Namen, die acht Zähler, Protokollpfad,
    /// danach „abgebrochen“ oder leer). Das letzte Feld kam nachträglich dazu: Zeilen ohne es gelten als nicht abgebrochen,
    /// und ältere Programme lesen nur die ersten 13 Felder.
    /// Angehängt wird unter der Sperre „ein Lauf je Benutzer“; trotzdem sind Zugriffe innerhalb des Prozesses gesperrt.
    /// </summary>
    public static class RunHistory
    {
        const string Header = "#CSAM-VERLAUF 1";
        // sprachunabhängig, wie Art und Ergebnis
        const string CancelledMark = @"abgebrochen";
        static readonly object Gate = new object();

        static string StateDir(string jobId, string targetId)
        {
            // nicht BackupPaths.TargetState: das legt den Ordner an – nur Append darf das
            return Path.Combine(BackupPaths.DataDir, "stand", jobId, targetId);
        }

        static string Iso(DateTime d) { return d.ToString("o", CultureInfo.InvariantCulture); }
        static string Num(int n) { return n.ToString(CultureInfo.InvariantCulture); }

        /// <summary>Öffnet die Datei mit FileShare.ReadWrite (ein anderer Prozess darf sie gleichzeitig lesen oder anhängen) und
        /// versucht es bei einer Sperrverletzung kurz erneut, wie RunLock.</summary>
        static FileStream Open(string path, FileMode mode, FileAccess access)
        {
            for (int i = 0; ; i++)
            {
                try { return new FileStream(path, mode, access, FileShare.ReadWrite); }
                catch (IOException ex) when (i < 5 && ((ex.HResult & 0xFFFF) == 32 || (ex.HResult & 0xFFFF) == 33))
                {
                    Thread.Sleep(100);
                }
            }
        }

        public static void Append(string jobId, string targetId, RunKind kind, RunReport r, string logPath)
        {
            string[] f =
            {
                Iso(r.Start), Iso(r.End), kind.ToString(), r.Result.ToString(),
                Num(r.New), Num(r.Changed), Num(r.Versioned), Num(r.Deleted), Num(r.Skipped), Num(r.Corrected),
                Num(r.Warnings == null ? 0 : r.Warnings.Count), Num(r.Errors == null ? 0 : r.Errors.Count),
                (logPath ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '),
                r.Cancelled ? CancelledMark : "",
            };
            string dir = StateDir(jobId, targetId);
            lock (Gate)
            {
                Directory.CreateDirectory(dir);
                using (var fs = Open(Path.Combine(dir, "verlauf.tsv"), FileMode.OpenOrCreate, FileAccess.ReadWrite))
                {
                    var sb = new StringBuilder();
                    long len = fs.Length;
                    if (len == 0) sb.Append(Header).Append('\n');
                    else
                    {
                        // abgerissene letzte Zeile (Absturz mitten im Schreiben): nicht mit dem neuen Eintrag verschmelzen
                        fs.Seek(len - 1, SeekOrigin.Begin);
                        if (fs.ReadByte() != '\n') sb.Append('\n');
                    }
                    sb.Append(string.Join("\t", f)).Append('\n');
                    byte[] b = new UTF8Encoding(false).GetBytes(sb.ToString());
                    fs.Seek(0, SeekOrigin.End);
                    fs.Write(b, 0, b.Length);
                }
            }
        }

        /// <summary>Alle Läufe, ältester zuerst. Fehlende Datei = leere Liste (und kein Ordner wird angelegt); unlesbare Zeilen
        /// werden übersprungen.</summary>
        public static List<RunEntry> Read(string jobId, string targetId)
        {
            var res = new List<RunEntry>();
            string text;
            try
            {
                string path = Path.Combine(StateDir(jobId, targetId), "verlauf.tsv");
                lock (Gate)
                {
                    if (!File.Exists(path)) return res;
                    using (var fs = Open(path, FileMode.Open, FileAccess.Read))
                    using (var sr = new StreamReader(fs, Encoding.UTF8)) text = sr.ReadToEnd();
                }
            }
            catch (IOException) { return res; }
            catch (UnauthorizedAccessException) { return res; }
            foreach (string line in text.Split('\n'))
            {
                string l = line.TrimEnd('\r');
                if (l.Length == 0 || l[0] == '#') continue;
                var e = Parse(l);
                if (e != null) res.Add(e);
            }
            return res;
        }

        /// <summary>Der letzte Lauf, der weder Probelauf noch „läuft bereits“ war; null, wenn es keinen gibt.</summary>
        public static RunEntry LastReal(string jobId, string targetId)
        {
            return LastReal(jobId, targetId, null);
        }

        /// <summary>Wie <see cref="LastReal(string, string)"/>, überspringt dazu die Läufe, für die skip true liefert (z. B. einen
        /// Lauf, der an einer inzwischen behobenen Voraussetzung scheiterte: BackupStatus.Resolved).</summary>
        public static RunEntry LastReal(string jobId, string targetId, Func<RunEntry, bool> skip)
        {
            var all = Read(jobId, targetId);
            for (int i = all.Count - 1; i >= 0; i--)
                if (all[i].Kind != RunKind.DryRun && all[i].Result != RunResult.AlreadyRunning && (skip == null || !skip(all[i]))) return all[i];
            return null;
        }

        static RunEntry Parse(string line)
        {
            string[] f = line.Split('\t');
            if (f.Length < 12) return null;
            var e = new RunEntry();
            var inv = CultureInfo.InvariantCulture;
            RunKind kind; RunResult res;
            if (!DateTime.TryParse(f[0], inv, DateTimeStyles.RoundtripKind, out e.Start)) return null;
            if (!DateTime.TryParse(f[1], inv, DateTimeStyles.RoundtripKind, out e.End)) return null;
            if (!Enum.TryParse(f[2], out kind) || !Enum.IsDefined(typeof(RunKind), kind)) return null;
            if (!Enum.TryParse(f[3], out res) || !Enum.IsDefined(typeof(RunResult), res)) return null;
            e.Kind = kind; e.Result = res;
            int[] n = new int[8];
            for (int i = 0; i < 8; i++)
                if (!int.TryParse(f[4 + i], NumberStyles.Integer, inv, out n[i])) return null;
            e.New = n[0]; e.Changed = n[1]; e.Versioned = n[2]; e.Deleted = n[3];
            e.Skipped = n[4]; e.Corrected = n[5]; e.Warnings = n[6]; e.Errors = n[7];
            e.LogPath = f.Length > 12 && f[12].Length > 0 ? f[12] : null;
            e.Cancelled = f.Length > 13 && f[13] == CancelledMark;
            return e;
        }
    }
}
