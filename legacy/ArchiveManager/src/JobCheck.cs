using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ToxArchiv
{
    /// <summary>
    /// Prüfungen beim Speichern eines Sicherungsauftrags – reine Logik ohne Oberflächenbezug (Meldungen übersetzt, Pfade
    /// kanonisch über NetPath.ToUnc, ohne Groß-/Kleinschreibung). Die Namensregeln der Quellen (R26/R27) kommen aus
    /// BackupRunner.InvalidSourceName, damit Speichern und Lauf dieselbe Regel anwenden.
    /// </summary>
    public static class JobCheck
    {
        /// <summary>Alle Gründe, aus denen der Auftrag so nicht gespeichert werden darf (leer = in Ordnung).
        /// others: die anderen Aufträge (ein Eintrag mit derselben Id gilt als der Auftrag selbst und wird übergangen).</summary>
        public static List<string> Validate(BackupJob job, IEnumerable<BackupJob> others)
        {
            var m = new List<string>();
            var otherJobs = new List<BackupJob>();
            if (others != null)
                foreach (var o in others)
                    if (o != null && !string.Equals(o.Id, job.Id, StringComparison.OrdinalIgnoreCase)) otherJobs.Add(o);

            string name = (job.Name ?? "").Trim();
            if (name.Length == 0) m.Add(L.T("Bitte einen Namen für den Auftrag eingeben."));
            else
                foreach (var o in otherJobs)
                    if (string.Equals((o.Name ?? "").Trim(), name, StringComparison.CurrentCultureIgnoreCase))
                    {
                        m.Add(L.F("Der Name „{0}“ ist schon für einen anderen Auftrag vergeben.", name));
                        break;
                    }

            if (job.Sources.Count == 0) m.Add(L.T("Der Auftrag braucht mindestens eine Quelle."));
            if (job.Targets.Count == 0) m.Add(L.T("Der Auftrag braucht mindestens ein Ziel."));

            // Quellen: vorhanden, keine doppelt
            var srcDirs = new List<string>();
            for (int i = 0; i < job.Sources.Count; i++)
            {
                string path = job.Sources[i].Path ?? "";
                string dir = Canon(path);
                if (path.Trim().Length == 0 || !SafeExists(path)) m.Add(L.F("Die Quelle „{0}“ gibt es nicht.", path));
                if (dir.Length > 0 && srcDirs.Contains(dir, StringComparer.OrdinalIgnoreCase))
                    m.Add(L.F("Die Quelle „{0}“ ist doppelt eingetragen.", path));
                srcDirs.Add(dir);
            }
            string bad = BackupRunner.InvalidSourceName(job);
            if (bad != null) m.Add(bad);

            // Ziele: nicht doppelt im Auftrag, nicht in/über einer Quelle, nicht schon in einem anderen Auftrag
            for (int i = 0; i < job.Targets.Count; i++)
            {
                var t = job.Targets[i];
                string tname = string.IsNullOrWhiteSpace(t.Name) ? (t.Path ?? "") : t.Name;
                for (int k = 0; k < i; k++)
                    if (TargetSetup.SameTarget(job.Targets[k], t))
                    {
                        m.Add(L.F("Das Ziel „{0}“ ist im Auftrag doppelt eingetragen.", tname));
                        break;
                    }
                if (!t.IsCloud)
                {
                    string td = Canon(t.Path);
                    foreach (var sd in srcDirs)
                    {
                        if (sd.Length == 0 || td.Length == 0) continue;
                        if (Inside(td, sd))
                        {
                            m.Add(L.F("Das Ziel „{0}“ liegt in einer Quelle des Auftrags. Dort würde die Sicherung sich selbst mitsichern – bitte einen Ordner außerhalb der Quellen wählen.", tname));
                            break;
                        }
                        if (Inside(sd, td))
                        {
                            m.Add(L.F("Eine Quelle des Auftrags liegt im Ziel „{0}“. Bitte einen anderen Zielordner wählen.", tname));
                            break;
                        }
                    }
                }
                foreach (var o in otherJobs)
                {
                    bool hit = false;
                    foreach (var ot in o.Targets) if (TargetSetup.SameTarget(ot, t)) { hit = true; break; }
                    if (hit)
                    {
                        m.Add(L.F("Das Ziel „{0}“ wird schon vom Auftrag „{1}“ verwendet. Ein Zielordner gehört genau einem Auftrag.", tname, o.Name));
                        break;
                    }
                }
            }
            return m;
        }

        /// <summary>Gibt es mindestens ein Ziel mit Zeitreise? Sonst hält der Auftrag keine älteren Fassungen vor.</summary>
        public static bool HasTimeTravel(BackupJob job)
        {
            foreach (var t in job.Targets) if (t.Mode == StoreMode.TimeTravel) return true;
            return false;
        }

        // Kanonischer Ordnerpfad zum Vergleichen: Netzlaufwerk als UNC, vollständig aufgelöst, ohne abschließenden Trenner
        // (auch für TargetCompare.CheckFetchDir)
        internal static string Canon(string path)
        {
            string p = (path ?? "").Trim().Replace('/', '\\');
            if (p.Length == 0) return "";
            p = NetPath.ToUnc(p);
            try { p = Path.GetFullPath(p); } catch (Exception) { }
            return p.Length > 3 ? p.TrimEnd('\\') : p;
        }

        // Liegt dir (kanonisch) in oder auf parent? Mit abschließendem Trenner verglichen: „Daten2“ liegt nicht in „Daten“.
        internal static bool Inside(string dir, string parent)
        {
            string d = dir.TrimEnd('\\') + "\\", p = parent.TrimEnd('\\') + "\\";
            return d.StartsWith(p, StringComparison.OrdinalIgnoreCase);
        }

        static bool SafeExists(string path)
        {
            try { return Directory.Exists(path); } catch (Exception) { return false; }
        }
    }
}
