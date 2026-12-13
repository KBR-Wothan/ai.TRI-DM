using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ToxArchiv
{
    /// <summary>
    /// Prüfungen beim Speichern eines Sicherungsauftrags – reine Logik ohne Oberflächenbezug (Meldungen übersetzt, Pfade
    /// kanonisch über NetPath.ToUnc, ohne Groß-/Kleinschreibung). Die Namensregeln der Quellen (R26/R27) kommen aus
    /// BackupRunner.InvalidSourceName, damit Speichern und Lauf dieselbe Regel anwenden; die Regeln für Ziele prüft der
    /// Lauf vor jedem Zugriff aufs Ziel noch einmal (RunConflict).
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

            // Ziele: nicht doppelt im Auftrag, nicht in/über einer Quelle, nicht schon in einem anderen Auftrag, und kein Ziel
            // liegt in einem anderen oder enthält eines (I1: ein Spiegel- oder Zeitreise-Abgleich des äußeren löschte bzw.
            // versionierte die Sicherung des inneren)
            for (int i = 0; i < job.Targets.Count; i++)
            {
                var t = job.Targets[i];
                for (int k = 0; k < i; k++)
                {
                    string own = OwnTargetConflict(t, job.Targets[k]);
                    if (own != null) { m.Add(own); break; }
                }
                string src = SourceConflict(t, srcDirs);
                if (src != null) m.Add(src);
                string other = OtherJobConflict(t, otherJobs);
                if (other != null) m.Add(other);
            }

            string mode = ModeChanged(job, others);
            if (mode != null) m.Add(mode);
            return m;
        }

        /// <summary>Die Ablageart eines gespeicherten Ziels (gleiche Id) lässt sich nicht ändern – Schutz gegen von Hand
        /// geänderte Dateien und künftige Oberflächen. Der gespeicherte Auftrag kommt aus others (Eintrag mit derselben Id),
        /// sonst aus jobs.json; ist die nicht lesbar, entfällt diese eine Prüfung (der Lauf prüft das Ziel weiter selbst).</summary>
        static string ModeChanged(BackupJob job, IEnumerable<BackupJob> others)
        {
            if (job.Targets.Count == 0) return null;
            BackupJob stored = null;
            if (others != null)
                foreach (var o in others)
                    if (o != null && string.Equals(o.Id, job.Id, StringComparison.OrdinalIgnoreCase)) { stored = o; break; }
            if (stored == null)
            {
                try { stored = JobStore.Load().Find(o => string.Equals(o.Id, job.Id, StringComparison.OrdinalIgnoreCase)); }
                catch (Exception) { return null; }
            }
            if (stored == null) return null;
            foreach (var t in job.Targets)
            {
                var st = stored.Targets.Find(x => string.Equals(x.Id, t.Id, StringComparison.OrdinalIgnoreCase));
                if (st != null && st.Mode != t.Mode) return L.T("Die Ablageart eines Ziels lässt sich nicht ändern.");
            }
            return null;
        }

        /// <summary>
        /// M10 – zweite Verteidigungslinie im Lauf (auch für --cli job und von Hand geschriebene jobs.json): Darf target des
        /// Auftrags job laufen? Rückgabe: die erste Meldung wie beim Speichern oder null – Ziel in einer Quelle oder eine
        /// Quelle im Ziel; Ziel doppelt bzw. ineinander mit einem anderen Ziel desselben Auftrags (die Bindung job.txt bzw.
        /// Verwaltungsdatei nennt nur den Auftrag und unterscheidet seine Ziele nicht); Ziel ineinander mit einem Ziel eines
        /// anderen Auftrags (I1: dessen Abgleich löschte bzw. versionierte diese Sicherung oder umgekehrt). Derselbe Ordner wie
        /// das Ziel eines anderen Auftrags hält den Lauf hier nicht auf: Das regelt die Bindung, der Besitzer läuft weiter,
        /// der andere scheitert dort ohne Änderung. others: die gespeicherten Aufträge (der mit derselben Id gilt als der
        /// Auftrag selbst und wird übergangen; null = nicht bekannt, dann nur der Auftrag selbst).
        /// </summary>
        public static string RunConflict(BackupJob job, BackupTarget target, IEnumerable<BackupJob> others)
        {
            var srcDirs = new List<string>();
            foreach (var s in job.Sources) srcDirs.Add(Canon(s.Path));
            string m = SourceConflict(target, srcDirs);
            if (m != null) return m;
            foreach (var t in job.Targets)
            {
                if (ReferenceEquals(t, target) || string.Equals(t.Id, target.Id, StringComparison.OrdinalIgnoreCase)) continue;
                m = OwnTargetConflict(target, t);
                if (m != null) return m;
            }
            if (others != null)
                foreach (var o in others)
                {
                    if (o == null || string.Equals(o.Id, job.Id, StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (var ot in o.Targets)
                        if (Overlap(ot, target) && !SameFolder(ot, target))
                            return L.F("Das Ziel „{0}“ und das Ziel „{1}“ des Auftrags „{2}“ liegen ineinander. Jedes Ziel braucht einen eigenen Ordner, der weder in einem anderen Ziel liegt noch eines enthält.", TargetName(target), TargetName(ot), o.Name);
                }
            return null;
        }

        // Derselbe Ordner (kanonisch, ohne Groß-/Kleinschreibung; Cloud: dasselbe Remote)?
        static bool SameFolder(BackupTarget a, BackupTarget b)
        {
            if (a.IsCloud != b.IsCloud) return false;
            if (a.IsCloud)
                return string.Equals((a.Remote ?? "").Trim(), (b.Remote ?? "").Trim(), StringComparison.OrdinalIgnoreCase)
                    && string.Equals(CloudDir(a.Path), CloudDir(b.Path), StringComparison.OrdinalIgnoreCase);
            return string.Equals(Canon(a.Path), Canon(b.Path), StringComparison.OrdinalIgnoreCase);
        }

        static string TargetName(BackupTarget t)
        {
            return string.IsNullOrWhiteSpace(t.Name) ? (t.Path ?? "") : t.Name;
        }

        // Lokales/Netz-Ziel in einer Quelle des Auftrags oder eine Quelle darin (srcDirs kanonisch)
        static string SourceConflict(BackupTarget t, List<string> srcDirs)
        {
            if (t.IsCloud) return null;
            string td = Canon(t.Path);
            if (td.Length == 0) return null;
            foreach (var sd in srcDirs)
            {
                if (sd.Length == 0) continue;
                if (Inside(td, sd))
                    return L.F("Das Ziel „{0}“ liegt in einer Quelle des Auftrags. Dort würde die Sicherung sich selbst mitsichern – bitte einen Ordner außerhalb der Quellen wählen.", TargetName(t));
                if (Inside(sd, td))
                    return L.F("Eine Quelle des Auftrags liegt im Ziel „{0}“. Bitte einen anderen Zielordner wählen.", TargetName(t));
            }
            return null;
        }

        // Ein anderes Ziel desselben Auftrags: dieselbe Adresse oder ineinander
        static string OwnTargetConflict(BackupTarget t, BackupTarget o)
        {
            if (TargetSetup.SameTarget(o, t)) return L.F("Das Ziel „{0}“ ist im Auftrag doppelt eingetragen.", TargetName(t));
            if (Overlap(o, t))
                return L.F("Die Ziele „{0}“ und „{1}“ liegen ineinander. Jedes Ziel braucht einen eigenen Ordner, der weder in einem anderen Ziel liegt noch eines enthält.", TargetName(t), TargetName(o));
            return null;
        }

        // Ein Ziel eines anderen Auftrags: dieselbe Adresse oder ineinander (erster Treffer)
        static string OtherJobConflict(BackupTarget t, List<BackupJob> otherJobs)
        {
            foreach (var o in otherJobs)
                foreach (var ot in o.Targets)
                    if (TargetSetup.SameTarget(ot, t))
                        return L.F("Das Ziel „{0}“ wird schon vom Auftrag „{1}“ verwendet. Ein Zielordner gehört genau einem Auftrag.", TargetName(t), o.Name);
            foreach (var o in otherJobs)
                foreach (var ot in o.Targets)
                    if (Overlap(ot, t))
                        return L.F("Das Ziel „{0}“ und das Ziel „{1}“ des Auftrags „{2}“ liegen ineinander. Jedes Ziel braucht einen eigenen Ordner, der weder in einem anderen Ziel liegt noch eines enthält.", TargetName(t), TargetName(ot), o.Name);
            return null;
        }

        /// <summary>Liegen zwei Ziele ineinander (auch: gleich)? Lokal/Netz: kanonische Pfade (Canon/Inside), ein Ordner im
        /// anderen. Cloud: dasselbe Remote und ein Ordner beim Anbieter ist – ordnerweise, ohne Groß-/Kleinschreibung – Anfang
        /// des anderen (die Wurzel "" enthält alles). Lokal und Cloud liegen nie ineinander.</summary>
        internal static bool Overlap(BackupTarget a, BackupTarget b)
        {
            if (a == null || b == null || a.IsCloud != b.IsCloud) return false;
            if (a.IsCloud)
            {
                if (!string.Equals((a.Remote ?? "").Trim(), (b.Remote ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) return false;
                string pa = CloudDir(a.Path), pb = CloudDir(b.Path);
                return CloudInside(pa, pb) || CloudInside(pb, pa);
            }
            string da = Canon(a.Path), db = Canon(b.Path);
            if (da.Length == 0 || db.Length == 0) return false;
            return Inside(da, db) || Inside(db, da);
        }

        static string CloudDir(string p) { return (p ?? "").Trim().Replace('\\', '/').Trim('/'); }

        // Liegt der Ordner dir beim Anbieter in parent oder ist er es? ("" = Wurzel)
        static bool CloudInside(string dir, string parent)
        {
            if (parent.Length == 0) return true;
            return (dir + "/").StartsWith(parent + "/", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Gibt es mindestens ein Ziel mit Zeitreise? Sonst hält der Auftrag keine älteren Fassungen vor. Ein
        /// verschlüsseltes Ziel zählt nicht (Stufe 3 hat keine Aufbewahrung und kein Wiederherstellen in der Oberfläche).</summary>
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
