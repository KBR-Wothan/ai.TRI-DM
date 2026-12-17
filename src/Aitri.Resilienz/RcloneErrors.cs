using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Aitri.Resilienz
{
    public enum RcloneProblem { None, AuthExpired, QuotaFull, Blocked, Unreachable }

    /// <summary>Ordnet Fehlermeldungen von rclone einer Fehlerart zu und liefert den Text dafür.</summary>
    public static class RcloneErrors
    {
        // Technische Muster (nicht übersetzen), Groß-/Kleinschreibung egal.
        static readonly string[] Auth = { "invalid_grant", "token expired", "expired_access_token", "invalid_access_token", "couldn't fetch token", "InvalidAuthenticationToken" };
        static readonly string[] Quota = { "insufficient_space", "insufficientStorage", "storageQuotaExceeded", "quotaLimitReached",
            // U17: voller lokaler oder Netz-Datenträger – Windows-Fehlertext (englisch; je nach System auch übersetzt), unter Unix ENOSPC
            @"not enough space on the disk", @"nicht genügend Speicherplatz", @"no space left on device" };
        // Gesperrt: nur Fehlercodes von Microsoft Entra (AADSTS…); „admin consent“ allein kann in einem Dateinamen stehen
        static readonly string[] Block = { "AADSTS65001", "AADSTS50105", "AADSTS53003" };
        static readonly string[] Consent = { "admin consent", "admin_consent" };
        static readonly string[] Unreach = { "no such host", "connection refused", "network is unreachable", "i/o timeout" };

        /// <summary>
        /// Die Meldungen aus RcloneResult.ErrorEntries (Objekt getrennt, R9) werden vollständig durchsucht. Gehört ein Fehler
        /// zu einer Datei, kommen vorher alle Namen aus ihrem Pfad aus der Meldung (ganzer Pfad, jeder Ordner- und
        /// Dateiname; rclone schreibt z. B. "open \\?\C:\…\Docs\token expired.docx: …"), ebenso die Namen der lokalen
        /// Pfade aus den Argumenten des Aufrufs (Quellordner); bei rclones Zusammenfassung "Attempt n/m failed … and: …"
        /// (ohne Objekt, wiederholt eine Meldung) die Namen aller Dateien des Aufrufs. Sonst machte eine Datei namens
        /// „token expired.docx“ aus einem Lesefehler „Anmeldung abgelaufen“. Mehrere Fehlerarten: AuthExpired vor
        /// QuotaFull vor Blocked vor Unreachable.
        /// </summary>
        public static RcloneProblem Classify(RcloneResult r)
        {
            var msgs = new List<string>();
            if (r != null)
            {
                List<string> local = null, all = null;
                foreach (var e in r.ErrorEntries)
                {
                    string obj = e.Key ?? "", msg = e.Value ?? "";
                    if (obj.Length > 0 || IsAttemptLine(msg))
                    {
                        if (local == null)
                        {
                            local = LocalNames(r.Args);
                            all = new List<string>();
                            foreach (var o in r.ErrorEntries) if (!string.IsNullOrEmpty(o.Key)) all.Add(o.Key);
                        }
                        msg = WithoutNames(msg, obj.Length > 0 ? new List<string> { obj } : all, local);
                    }
                    msgs.Add(msg);
                }
            }
            return Classify(msgs);
        }

        public static RcloneProblem Classify(IEnumerable<string> messages)
        {
            bool auth = false, quota = false, block = false, unreach = false;
            if (messages != null)
                foreach (var raw in messages)
                {
                    if (string.IsNullOrEmpty(raw)) continue;
                    string m = raw;
                    if (Has(m, Auth)) auth = true;
                    if (Has(m, Quota)) quota = true;
                    if (Has(m, Block) || Has(m, Consent) && m.IndexOf("AADSTS", StringComparison.OrdinalIgnoreCase) >= 0) block = true;
                    if (Has(m, Unreach)) unreach = true;
                }
            if (auth) return RcloneProblem.AuthExpired;
            if (quota) return RcloneProblem.QuotaFull;
            if (block) return RcloneProblem.Blocked;
            if (unreach) return RcloneProblem.Unreachable;
            return RcloneProblem.None;
        }

        static bool Has(string m, string[] patterns)
        {
            foreach (var p in patterns)
                if (m.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        /// <summary>Die Meldung ohne die Namen aus den Objektpfaden (ganzer Pfad mit '/' und mit '\', jeder Ordner- und
        /// Dateiname) und ohne die weiteren Namen extra – jedes Vorkommen, ohne Groß-/Kleinschreibung, ersetzt durch "*".
        /// Nur ganze Namen: Ein Name, der Teil eines längeren Worts ist (Buchstabe, Ziffer oder '_' daneben), bleibt – sonst
        /// zerstörte eine Datei „e“ jede Meldung.</summary>
        internal static string WithoutNames(string msg, IEnumerable<string> objects, IEnumerable<string> extra)
        {
            var names = new List<string>();
            foreach (var obj in objects)
            {
                string o = (obj ?? "").Replace('\\', '/').Trim('/');
                if (o.Length == 0) continue;
                names.Add(o);
                names.Add(o.Replace('/', '\\'));
                foreach (var s in o.Split('/')) if (s.Length > 0) names.Add(s);
            }
            if (extra != null) names.AddRange(extra);
            // längere zuerst: der ganze Pfad vor seinen Teilen
            names.Sort((a, b) => b.Length.CompareTo(a.Length));
            foreach (var n in names)
                msg = Regex.Replace(msg, @"(?<!\w)" + Regex.Escape(n) + @"(?!\w)", "*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return msg;
        }

        // Ordner- und Dateinamen der lokalen Pfade unter den Argumenten eines Aufrufs (Quelle, Dateilisten …)
        static List<string> LocalNames(IEnumerable<string> args)
        {
            var l = new List<string>();
            if (args == null) return l;
            foreach (var a in args)
            {
                if (string.IsNullOrEmpty(a) || a.StartsWith("-")) continue;
                bool local;
                try { local = System.IO.Path.IsPathFullyQualified(a); }
                catch (ArgumentException) { local = false; }
                if (!local) continue;
                foreach (var s in a.Split('\\', '/')) if (s.Length > 0 && s != "?" && s != ".") l.Add(s);
            }
            return l;
        }

        // rclones Zusammenfassung "Attempt 1/3 failed with 2 errors and: …" wiederholt nur eine andere Meldung
        static readonly Regex AttemptLine = new Regex(@"^Attempt \d+/\d+ failed with \d+ errors", RegexOptions.CultureInvariant);

        /// <summary>Ist die Meldung rclones Zusammenfassung "Attempt n/m failed with k errors …" (ohne eigenen Inhalt)?</summary>
        public static bool IsAttemptLine(string message)
        {
            return message != null && AttemptLine.IsMatch(message);
        }

        /// <summary>Die Fehlermeldungen eines Aufrufs (Errors) ohne die Attempt-Zeilen, mit " | " verbunden; keine: „ohne Meldung“.</summary>
        public static string Detail(RcloneResult r)
        {
            var msgs = new List<string>();
            if (r != null) foreach (var e in r.Errors) if (!IsAttemptLine(e)) msgs.Add(e);
            return msgs.Count > 0 ? string.Join(" | ", msgs) : L.T("ohne Meldung");
        }

        /// <summary>Meldung zu einem gescheiterten Aufruf: „rclone meldet einen Fehler (Rückgabewert): …“, bei einer erkannten
        /// Fehlerart deren Text vorneweg. Gemeinsam für TargetFs und BackupRunner.</summary>
        public static string Describe(RcloneResult r, RcloneProblem p, TargetKind k)
        {
            string msg = L.F("rclone meldet einen Fehler ({0}): {1}", r.ExitCode, Detail(r));
            return p == RcloneProblem.None ? msg : Text(p, k) + " " + msg;
        }

        /// <summary>Text für ein Cloud-Ziel, dessen Anmeldedaten nicht lesbar sind (BackupResult.AuthMissing).</summary>
        public static string MissingText(TargetKind k)
        {
            return L.F("Anmeldung bei {0} fehlt – bitte neu anmelden.", Provider(k));
        }

        public static string Text(RcloneProblem p, TargetKind k)
        {
            string prov = Provider(k);
            switch (p)
            {
                case RcloneProblem.AuthExpired: return L.F("Anmeldung bei {0} abgelaufen – bitte neu anmelden.", prov);
                case RcloneProblem.QuotaFull:
                    // lokal und im Netz: der Datenträger (den Hinweis auf „versionen“ ergänzt der Lauf mit Zeitreise, BackupLog.TargetFullText)
                    if (k == TargetKind.Local || k == TargetKind.Network) return BackupLog.TargetFullText(StoreMode.Mirror);
                    return L.F("Der Speicher bei {0} ist voll.", prov);
                case RcloneProblem.Blocked: return L.F("{0} ist vom Unternehmen gesperrt oder braucht die Freigabe durch einen Administrator.", prov);
                case RcloneProblem.Unreachable: return L.F("{0} ist nicht erreichbar.", prov);
                default: return "";
            }
        }

        static string Provider(TargetKind k)
        {
            switch (k)
            {
                case TargetKind.Dropbox: return "Dropbox";
                case TargetKind.OneDrive: return "OneDrive";
                case TargetKind.GoogleDrive: return "Google Drive";
                case TargetKind.Network: return L.T("Netzlaufwerk");
                default: return L.T("Ziel");
            }
        }
    }
}
