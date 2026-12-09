using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
    }

    /// <summary>
    /// Verlauf je Auftrag und Ziel: &lt;DataDir&gt;\stand\&lt;Auftrag&gt;\&lt;Ziel&gt;\verlauf.tsv. Erste Zeile „#CSAM-VERLAUF 1“, danach
    /// je Lauf eine Tab-getrennte Zeile (Start, Ende als ISO 8601, Art und Ergebnis als Namen, die acht Zähler, Protokollpfad).
    /// Angehängt wird unter der Sperre „ein Lauf je Benutzer“; trotzdem sind Zugriffe innerhalb des Prozesses gesperrt.
    /// </summary>
    public static class RunHistory
    {
        const string Header = "#CSAM-VERLAUF 1";
        static readonly object Gate = new object();

        static string FilePath(string jobId, string targetId)
        {
            return Path.Combine(BackupPaths.TargetState(jobId, targetId), "verlauf.tsv");
        }

        static string Iso(DateTime d) { return d.ToString("o", CultureInfo.InvariantCulture); }
        static string Num(int n) { return n.ToString(CultureInfo.InvariantCulture); }

        public static void Append(string jobId, string targetId, RunKind kind, RunReport r, string logPath)
        {
            var sb = new StringBuilder();
            string[] f =
            {
                Iso(r.Start), Iso(r.End), kind.ToString(), r.Result.ToString(),
                Num(r.New), Num(r.Changed), Num(r.Versioned), Num(r.Deleted), Num(r.Skipped), Num(r.Corrected),
                Num(r.Warnings == null ? 0 : r.Warnings.Count), Num(r.Errors == null ? 0 : r.Errors.Count),
                (logPath ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '),
            };
            string path = FilePath(jobId, targetId);
            lock (Gate)
            {
                bool fresh = !File.Exists(path) || new FileInfo(path).Length == 0;
                if (fresh) sb.Append(Header).Append('\n');
                sb.Append(string.Join("\t", f)).Append('\n');
                File.AppendAllText(path, sb.ToString(), new UTF8Encoding(false));
            }
        }

        /// <summary>Alle Läufe, ältester zuerst. Fehlende Datei = leere Liste; unlesbare Zeilen werden übersprungen.</summary>
        public static List<RunEntry> Read(string jobId, string targetId)
        {
            var res = new List<RunEntry>();
            string[] lines;
            try
            {
                lock (Gate)
                {
                    string path = FilePath(jobId, targetId);
                    if (!File.Exists(path)) return res;
                    lines = File.ReadAllLines(path, Encoding.UTF8);
                }
            }
            catch (IOException) { return res; }
            catch (UnauthorizedAccessException) { return res; }
            foreach (string line in lines)
            {
                if (line.Length == 0 || line[0] == '#') continue;
                var e = Parse(line);
                if (e != null) res.Add(e);
            }
            return res;
        }

        /// <summary>Der letzte Lauf, der weder Probelauf noch „läuft bereits“ war; null, wenn es keinen gibt.</summary>
        public static RunEntry LastReal(string jobId, string targetId)
        {
            var all = Read(jobId, targetId);
            for (int i = all.Count - 1; i >= 0; i--)
                if (all[i].Kind != RunKind.DryRun && all[i].Result != RunResult.AlreadyRunning) return all[i];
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
            return e;
        }
    }
}
