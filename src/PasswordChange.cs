using System;
using System.Collections.Generic;
using System.Linq;

namespace ToxArchiv
{
    /// <summary>
    /// Das Kennwort eines Auftrags ändern, an allen seinen verschlüsselten Zielen, ohne dass ein Ziel je mit einem unbekannten
    /// Kennwort zurückbleibt: erst an jedem Ziel einen Schlüssel mit dem neuen Kennwort ergänzen (das alte gilt weiter), dann
    /// das neue Kennwort ablegen, dann die alten Schlüssel entfernen. Scheitert etwas vor dem Ablegen, bleibt alles beim Alten.
    /// Nach dem Ablegen gilt das neue Kennwort; ein nicht entfernter alter Schlüssel steht in OldKeyId, der nächste Lauf holt es
    /// nach. Ohne Oberfläche; die Oberfläche fragt vorher <see cref="Blocker"/>.
    /// </summary>
    public static class PasswordChange
    {
        /// <summary>Nur für Tests: wird vor jedem Zielschritt (Schritt 1 bis 4) aufgerufen und darf werfen.</summary>
        internal static Action<int, BackupTarget> TestHook;

        static void Hook(int step, BackupTarget t)
        {
            var h = TestHook;
            if (h != null) h(step, t);
        }

        static string LockText()
        {
            return L.T("Gerade läuft eine Sicherung. Das Kennwort lässt sich ändern, sobald sie beendet ist.");
        }

        /// <summary>Warum sich das Kennwort jetzt nicht ändern lässt: ein Lauf dieses Auftrags läuft oder wartet, oder ein Lauf
        /// (auch außerhalb dieses Fensters) hält die Sperre. Sonst null.</summary>
        public static string Blocker(BackupJob stored, IEnumerable<QueueItem> queue)
        {
            if (queue != null)
                foreach (var i in queue)
                    if (string.Equals(i.JobId, stored.Id, StringComparison.OrdinalIgnoreCase))
                        return L.F("Ein Lauf des Auftrags „{0}“ läuft oder wartet noch. Das Kennwort lässt sich ändern, sobald er beendet ist.", stored.Name);
            return RunLock.IsHeld() ? LockText() : null;
        }

        sealed class Step
        {
            public BackupTarget Target;
            public string OldKey = "", NewKey = "";
        }

        /// <summary>Ändert das Kennwort des gespeicherten Auftrags an allen seinen verschlüsselten Zielen, die schon einmal
        /// gelaufen sind (Ziele ohne gemerkte Sicherung haben noch kein Repository und nehmen später das neue Kennwort). Hält
        /// dabei die Sperre des Programms. Fehler und Abbruch vor dem Ablegen: Ausnahme, nichts geändert. Danach ist das neue
        /// Kennwort abgelegt, die Notfallblätter aller verschlüsselten Ziele sind unbestätigt; ein nicht entfernter alter
        /// Schlüssel bleibt in OldKeyId stehen (keine Ausnahme).</summary>
        public static void Run(string jobId, string newPassword, Progress p)
        {
            string err = JobSecret.EntryError(newPassword);
            if (err != null) throw new ArgumentException(err, "newPassword");
            if (p == null) p = new Progress();
            var gate = RunLock.TryAcquire();
            if (gate == null) throw new InvalidOperationException(LockText());
            try { RunLocked(jobId, newPassword, p); }
            finally { gate.Dispose(); }
        }

        static void RunLocked(string jobId, string newPw, Progress p)
        {
            var jobs = JobStore.Load();
            var job = jobs.Find(j => string.Equals(j.Id, jobId, StringComparison.OrdinalIgnoreCase));
            if (job == null) throw new InvalidOperationException(L.T("Diesen Auftrag gibt es nicht mehr."));
            string oldPw = JobSecret.Read(job.Id);
            if (oldPw == null)
                throw new InvalidOperationException(L.T("Das bisherige Kennwort dieses Auftrags ist auf diesem Rechner nicht verfügbar. Es lässt sich nicht ändern."));
            if (newPw == oldPw) throw new ArgumentException(L.T("Das neue Kennwort ist das bisherige."), "newPassword");

            // Schritt 1: Ziele, die schon gelaufen sind, müssen mit dem alten Kennwort erreichbar sein und das gemerkte Repository sein
            var steps = new List<Step>();
            foreach (var t in job.Targets.Where(x => x.Mode == StoreMode.Encrypted))
            {
                RepoBinding b;
                try { b = ResticRepo.ReadBinding(job.Id, t.Id); }
                catch (BindingDamagedException ex) { throw new InvalidOperationException(L.F("Ziel „{0}“: {1}", t.Name, ex.Message), ex); }
                if (b == null) continue;
                Check(p);
                Hook(1, t);
                p.Text = L.F("Prüfe das Ziel „{0}“ …", t.Name);
                string id;
                try { id = ResticRepo.Open(t, oldPw, p); }
                catch (ResticException ex)
                {
                    if (ex.Problem == ResticProblem.Cancelled) throw new OperationCanceledException();
                    throw new InvalidOperationException(L.F("Das Ziel „{0}“ ist nicht erreichbar oder das Kennwort passt nicht, nichts wurde geändert: {1}", t.Name, ex.Message), ex);
                }
                if (!string.Equals(id, b.RepoId, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(L.F("Am Ziel „{0}“ liegt nicht mehr die gemerkte Sicherung, nichts wurde geändert.", t.Name));
                steps.Add(new Step { Target = t });
            }

            // Schritt 2: an jedem Ziel einen Schlüssel mit dem neuen Kennwort ergänzen
            var added = new List<Step>();
            BackupTarget at = null;
            try
            {
                foreach (var s in steps)
                {
                    at = s.Target;
                    Check(p);
                    Hook(2, at);
                    p.Text = L.F("Füge dem Ziel „{0}“ das neue Kennwort hinzu …", at.Name);
                    s.OldKey = ResticRepo.CurrentKey(at, oldPw, p);
                    s.NewKey = ResticRepo.AddKey(at, oldPw, newPw, p);
                    added.Add(s);
                }
                at = null;
                Check(p);
                // Schritt 3: das neue Kennwort ablegen, Notfallblätter unbestätigt, alte Schlüssel merken
                StoreNewPassword(job.Id, oldPw, newPw, added);
            }
            catch (Exception ex)
            {
                string stray = Rollback(job.Id, added, oldPw, newPw);
                if (ex is ResticException re)
                {
                    if (re.Problem == ResticProblem.Cancelled) throw new OperationCanceledException();
                    string head = at == null
                        ? L.F("Das neue Kennwort konnte nicht abgelegt werden, nichts wurde geändert: {0}", re.Message)
                        : L.F("Das Ziel „{0}“ nahm das neue Kennwort nicht an, nichts wurde geändert: {1}", at.Name, re.Message);
                    throw new InvalidOperationException(head + stray, re);
                }
                if (stray.Length > 0 && !(ex is OperationCanceledException)) throw new InvalidOperationException(ex.Message + stray, ex);
                throw;
            }

            // Schritt 4: die alten Schlüssel entfernen; was nicht klappt, bleibt in OldKeyId für den nächsten Lauf
            bool cancelled = false;
            foreach (var s in added)
            {
                if (p.Cancel) { cancelled = true; break; }
                try
                {
                    Hook(4, s.Target);
                    p.Text = L.F("Entferne am Ziel „{0}“ das alte Kennwort …", s.Target.Name);
                    ResticRepo.RemoveKey(s.Target, newPw, s.OldKey, p);
                    ClearOldKey(job.Id, s.Target.Id, s.OldKey);
                }
                catch (ResticException ex) when (ex.Problem == ResticProblem.Cancelled) { cancelled = true; break; }
                catch (Exception) { /* OldKeyId bleibt stehen, der nächste Lauf holt es nach */ }
            }
            if (cancelled) throw new OperationCanceledException();
        }

        static void Check(Progress p)
        {
            if (p.Cancel) throw new OperationCanceledException();
        }

        // Schritt 3. Scheitert das Speichern der Aufträge, wird das alte Kennwort wiederhergestellt (der Aufrufer rollt dann die
        // Schlüssel zurück): Es gilt entweder alles Neue oder alles Alte.
        static void StoreNewPassword(string jobId, string oldPw, string newPw, List<Step> added)
        {
            JobSecret.Write(jobId, newPw);
            try
            {
                var jobs = JobStore.Load();
                var j = jobs.Find(x => string.Equals(x.Id, jobId, StringComparison.OrdinalIgnoreCase));
                if (j == null) throw new InvalidOperationException(L.T("Diesen Auftrag gibt es nicht mehr."));
                foreach (var t in j.Targets.Where(x => x.Mode == StoreMode.Encrypted))
                {
                    t.SheetConfirmed = false;
                    var s = added.Find(x => x.Target.Id == t.Id);
                    if (s != null) t.OldKeyId = s.OldKey;
                }
                JobStore.Save(jobs);
            }
            catch (Exception)
            {
                try { JobSecret.Write(jobId, oldPw); } catch (Exception) { }
                throw;
            }
        }

        // Entfernt die neuen Schlüssel der schon erweiterten Ziele wieder (mit dem alten Kennwort, unabhängig vom Abbruch).
        // Geht das an einem Ziel nicht, ist der Schlüssel dort harmlos, soll aber nicht ewig bleiben: Er kommt als OldKeyId in
        // den gespeicherten Auftrag, der nächste Lauf entfernt ihn. Liefert den Zusatz für die Meldung (leer: alles zurückgenommen).
        static string Rollback(string jobId, List<Step> added, string oldPw, string newPw)
        {
            var left = new List<Step>();
            var quiet = new Progress();
            foreach (var s in added)
            {
                try { ResticRepo.RemoveKey(s.Target, oldPw, s.NewKey, quiet); }
                catch (Exception) { left.Add(s); }
            }
            if (left.Count == 0) return "";
            try
            {
                var jobs = JobStore.Load();
                var j = jobs.Find(x => string.Equals(x.Id, jobId, StringComparison.OrdinalIgnoreCase));
                if (j != null)
                {
                    foreach (var s in left)
                    {
                        var t = j.Targets.Find(x => x.Id == s.Target.Id);
                        if (t != null) t.OldKeyId = s.NewKey;
                    }
                    JobStore.Save(jobs);
                }
            }
            catch (Exception) { }
            return " " + L.F("Am Ziel {0} blieb ein zusätzlicher Schlüssel zurück; er schadet nicht und wird beim nächsten Lauf entfernt.",
                string.Join(", ", left.Select(s => "„" + s.Target.Name + "“")));
        }

        // Leert OldKeyId im gespeicherten Auftrag (laden, ändern, speichern). Scheitert das Speichern, bleibt der Eintrag stehen;
        // der nächste Lauf findet den Schlüssel dann nicht mehr und gilt ihn als erledigt (ResticRun.RemoveOldKey).
        static void ClearOldKey(string jobId, string targetId, string keyId)
        {
            var jobs = JobStore.Load();
            var j = jobs.Find(x => string.Equals(x.Id, jobId, StringComparison.OrdinalIgnoreCase));
            var t = j == null ? null : j.Targets.Find(x => x.Id == targetId);
            if (t != null && t.OldKeyId == keyId)
            {
                t.OldKeyId = "";
                JobStore.Save(jobs);
            }
        }
    }
}
