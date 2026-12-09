using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace ToxArchiv
{
    public enum RcloneProblem { None, AuthExpired, QuotaFull, Blocked, Unreachable }

    /// <summary>Ordnet Fehlermeldungen von rclone einer Fehlerart zu und liefert den Text dafür.</summary>
    public static class RcloneErrors
    {
        // Technische Muster (nicht übersetzen), Groß-/Kleinschreibung egal.
        static readonly string[] Auth = { "invalid_grant", "token expired", "expired_access_token", "invalid_access_token", "couldn't fetch token", "InvalidAuthenticationToken" };
        static readonly string[] Quota = { "insufficient_space", "insufficientStorage", "storageQuotaExceeded", "quotaLimitReached" };
        static readonly string[] Block = { "AADSTS65001", "AADSTS50105", "AADSTS53003", "admin consent", "admin_consent" };
        static readonly string[] Unreach = { "no such host", "connection refused", "network is unreachable", "i/o timeout" };

        /// <summary>
        /// Die Meldungen sind reine rclone-Meldungen (ohne Objektpfad, siehe RcloneResult.ErrorEntries); sie werden
        /// vollständig durchsucht. Mehrere Fehlerarten: AuthExpired vor QuotaFull vor Blocked vor Unreachable.
        /// </summary>
        public static RcloneProblem Classify(RcloneResult r)
        {
            var msgs = new List<string>();
            if (r != null) foreach (var e in r.ErrorEntries) msgs.Add(e.Value);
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
                    if (Has(m, Block)) block = true;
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

        /// <summary>Text für ein Cloud-Ziel, dessen Anmeldedaten nicht lesbar sind (RunResult.AuthMissing).</summary>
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
                case RcloneProblem.QuotaFull: return L.F("Der Speicher bei {0} ist voll.", prov);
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
