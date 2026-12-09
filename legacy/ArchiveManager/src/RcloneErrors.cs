using System;
using System.Collections.Generic;

namespace ToxArchiv
{
    public enum RcloneProblem { None, AuthExpired, QuotaFull, Blocked, Unreachable }

    /// <summary>Ordnet Fehlermeldungen von rclone einer Fehlerart zu und liefert den Text dafür.</summary>
    public static class RcloneErrors
    {
        // Technische Muster (nicht übersetzen), Groß-/Kleinschreibung egal.
        static readonly string[] Auth = { "invalid_grant", "token expired", "expired_access_token", "invalid_access_token", "couldn't fetch token", "InvalidAuthenticationToken" };
        static readonly string[] Quota = { "insufficient_space", "insufficientStorage", "storageQuotaExceeded", "quotaExceeded", "quota exceeded" };
        static readonly string[] Block = { "AADSTS65001", "AADSTS50105", "AADSTS53003", "admin consent", "admin_consent" };
        static readonly string[] Unreach = { "no such host", "connection refused", "network is unreachable", "i/o timeout", "directory not found" };

        /// <summary>
        /// Die Meldungen sind die Strings aus RcloneResult.Errors ("&lt;Objekt&gt;: &lt;Meldung&gt;" oder "&lt;Meldung&gt;").
        /// Es wird nur der Teil nach dem ersten ": " geprüft, damit Dateinamen (z. B. "401.pdf") nichts auslösen.
        /// Enthält ein Objektpfad selbst ": " (unter Windows kaum möglich), bleibt dessen Rest im geprüften Teil.
        /// Mehrere Fehlerarten: AuthExpired vor QuotaFull vor Blocked vor Unreachable.
        /// </summary>
        public static RcloneProblem Classify(IEnumerable<string> messages)
        {
            bool auth = false, quota = false, block = false, unreach = false;
            if (messages != null)
                foreach (var raw in messages)
                {
                    if (string.IsNullOrEmpty(raw)) continue;
                    int i = raw.IndexOf(": ", StringComparison.Ordinal);
                    string m = i >= 0 ? raw.Substring(i + 2) : raw;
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
