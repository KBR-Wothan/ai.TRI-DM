using System.Collections.Generic;

namespace Aitri.Resilienz
{
    /// <summary>Fehlerart eines restic-Aufrufs, nach dem Rückgabewert. Neue Werte nur am Ende.</summary>
    public enum ResticProblem { None, WrongPassword, NoRepository, Locked, Incomplete, Cancelled, NotStarted, TimedOut }

    /// <summary>Ordnet das Ergebnis eines restic-Aufrufs einer Fehlerart zu und liefert den Text dafür. Übernommen aus
    /// ArchiveManager v1.9.0, ergänzt um die Zeitgrenze (TimedOut).</summary>
    public static class ResticErrors
    {
        /// <summary>Rückgabewerte von restic (0.20.0): 12 falsches Kennwort, 10 Repository fehlt, 11 gesperrt, 3 Sicherung
        /// unvollständig (Stand wurde angelegt, einige Dateien nicht lesbar); -1: abgebrochen; -2: nicht gestartet;
        /// -3: Zeitgrenze überschritten.</summary>
        public static ResticProblem Classify(ResticResult r)
        {
            if (r == null) return ResticProblem.None;
            switch (r.ExitCode)
            {
                case -1: return ResticProblem.Cancelled;
                case -2: return ResticProblem.NotStarted;
                case -3: return ResticProblem.TimedOut;
                case 12: return ResticProblem.WrongPassword;
                case 10: return ResticProblem.NoRepository;
                case 11: return ResticProblem.Locked;
                case 3: return ResticProblem.Incomplete;
                default: return ResticProblem.None;
            }
        }

        /// <summary>Fehlerart des Übertragungswegs (Anmeldung abgelaufen, Speicher voll, gesperrt, nicht erreichbar) aus den
        /// Fehlertexten; restic reicht die Meldungen von rclone durch.</summary>
        public static RcloneProblem Transport(ResticResult r)
        {
            return r == null ? RcloneProblem.None : RcloneErrors.Classify((IEnumerable<string>)r.Errors);
        }

        public static string Text(ResticProblem p)
        {
            switch (p)
            {
                case ResticProblem.WrongPassword: return L.T("Das Kennwort passt nicht zur Sicherung am Ziel.");
                case ResticProblem.NoRepository: return L.T("Am Ziel gibt es keine verschlüsselte Sicherung.");
                case ResticProblem.Locked: return L.T("Die Sicherung am Ziel ist gesperrt: Dort arbeitet noch ein anderer Lauf, oder ein Lauf wurde abgebrochen.");
                case ResticProblem.Incomplete: return L.T("Einige Dateien konnten nicht gesichert werden.");
                case ResticProblem.Cancelled: return L.T("Abgebrochen.");
                case ResticProblem.NotStarted: return L.T("Die Verschlüsselung (restic) konnte nicht gestartet werden.");
                case ResticProblem.TimedOut: return L.T("Die Verschlüsselung (restic) hat zu lange nicht geantwortet und wurde beendet.");
                default: return "";
            }
        }

        /// <summary>Die Fehlermeldungen eines Aufrufs mit " | " verbunden; keine: „ohne Meldung“.</summary>
        public static string Detail(ResticResult r)
        {
            return r != null && r.Errors.Count > 0 ? string.Join(@" | ", r.Errors) : L.T("ohne Meldung");
        }
    }
}
