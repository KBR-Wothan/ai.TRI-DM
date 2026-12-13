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
    /// nach. Unter allen Umständen öffnet das abgelegte Kennwort jedes Ziel. Ohne Oberfläche; die Oberfläche fragt vorher
    /// <see cref="Blocker"/>.
    /// </summary>
    public static class PasswordChange
    {
        /// <summary>Nur für Tests: wird vor jedem Zielschritt (Schritt 1, 2 und 4) aufgerufen und darf werfen. Außerdem mit
        /// Ziel null vor dem Ablegen des Kennworts (Schritt 3) und, mit Schritt 33, gleich nach dem Ablegen, vor dem Speichern
        /// der Aufträge.</summary>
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
            public List<string> Before = new List<string>();   // Schlüssel des Ziels vor dem Hinzufügen
            public string OldKey = "", NewKey = "";
        }

        // Das neue Kennwort ist abgelegt, aber das Speichern der Aufträge und das Zurückschreiben des alten Kennworts sind
        // gescheitert: Die Schlüssel bleiben an allen Zielen, es gibt nichts zurückzunehmen.
        sealed class NewPasswordOnlyException : InvalidOperationException
        {
            public NewPasswordOnlyException(string message, Exception inner) : base(message, inner) { }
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

            // Schritt 1: Ziele, die schon gelaufen sind, müssen mit dem alten Kennwort erreichbar sein und das gemerkte Repository sein;
            // ein noch vermerkter Schlüssel eines früheren Kennworts wird zuerst entfernt (sonst bliebe er für immer)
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
                // Sperre eines abgebrochenen Laufs abräumen (die Sperre des Programms ist gehalten, kein eigener Lauf ist aktiv):
                // "key remove" in Schritt 4 braucht eine exklusive Sperre und scheiterte sonst daran
                try { ResticRepo.Unlock(t, oldPw, p); }
                catch (ResticException ex)
                {
                    if (ex.Problem == ResticProblem.Cancelled) throw new OperationCanceledException();
                    throw new InvalidOperationException(L.F("Das Ziel „{0}“ ist nicht erreichbar oder das Kennwort passt nicht, nichts wurde geändert: {1}", t.Name, ex.Message), ex);
                }
                if (!string.IsNullOrEmpty(t.OldKeyId)) DropPendingKey(job.Id, t, oldPw, p);
                steps.Add(new Step { Target = t });
            }

            // Schritt 2: an jedem Ziel einen Schlüssel mit dem neuen Kennwort ergänzen
            var attempted = new List<Step>();
            var added = new List<Step>();
            BackupTarget at = null;
            NewPasswordOnlyException unsaved = null;
            try
            {
                foreach (var s in steps)
                {
                    at = s.Target;
                    Check(p);
                    Hook(2, at);
                    p.Text = L.F("Füge dem Ziel „{0}“ das neue Kennwort hinzu …", at.Name);
                    s.Before = ResticRepo.KeyIds(at, oldPw, p);
                    attempted.Add(s);                            // ab hier kann ein Schlüssel entstanden sein
                    s.OldKey = ResticRepo.CurrentKey(at, oldPw, p);
                    s.NewKey = ResticRepo.AddKey(at, oldPw, newPw, p);
                    added.Add(s);
                }
                at = null;
                Check(p);
                // Schritt 3: das neue Kennwort ablegen, Notfallblätter unbestätigt, alte Schlüssel merken
                StoreNewPassword(job.Id, oldPw, newPw, added);
            }
            catch (NewPasswordOnlyException ex) { unsaved = ex; }   // das neue Kennwort gilt: Schritt 4 trotzdem
            catch (Exception ex)
            {
                string stray = Rollback(job.Id, attempted, oldPw);
                if (ex is ResticException re)
                {
                    if (re.Problem == ResticProblem.Cancelled) throw new OperationCanceledException();
                    throw new InvalidOperationException(L.F("Das Ziel „{0}“ nahm das neue Kennwort nicht an, nichts wurde geändert: {1}", at == null ? "" : at.Name, re.Message) + stray, re);
                }
                if (stray.Length > 0 && !(ex is OperationCanceledException)) throw new InvalidOperationException(ex.Message + stray, ex);
                throw;
            }

            // Schritt 4: die alten Schlüssel entfernen (mit dem neuen Kennwort: öffnet es nicht, wird nichts entfernt). Was nicht
            // klappt, bleibt in OldKeyId für den nächsten Lauf – außer die Aufträge ließen sich nicht speichern (unsaved): Dann
            // ist nichts vermerkt, und die Meldung nennt die Ziele, an denen das alte Kennwort weiter öffnet.
            bool cancelled = false;
            var left = new List<Step>();
            foreach (var s in added)
            {
                if (cancelled || p.Cancel) { cancelled = true; left.Add(s); continue; }
                bool removed = false;
                try
                {
                    Hook(4, s.Target);
                    p.Text = L.F("Entferne am Ziel „{0}“ das alte Kennwort …", s.Target.Name);
                    ResticRepo.RemoveKey(s.Target, newPw, s.OldKey, p);
                    removed = true;
                }
                catch (ResticException ex) when (ex.Problem == ResticProblem.Cancelled) { cancelled = true; }
                catch (Exception) { /* OldKeyId bleibt stehen, der nächste Lauf holt es nach */ }
                if (!removed) { left.Add(s); continue; }
                if (unsaved != null) continue;
                try { ClearOldKey(job.Id, s.Target.Id, s.OldKey); }
                catch (Exception) { /* Vermerk bleibt; der nächste Lauf findet den Schlüssel nicht mehr und löscht ihn */ }
            }
            if (unsaved != null) throw new NewPasswordOnlyException(UnsavedText(left, unsaved.InnerException), unsaved.InnerException);
            if (cancelled) throw new OperationCanceledException();
        }

        // Meldung, wenn das neue Kennwort gilt, die Aufträge sich aber nicht speichern ließen (NewPasswordOnlyException)
        static string UnsavedText(List<Step> left, Exception cause)
        {
            string why = cause == null ? "" : cause.Message;
            if (left.Count == 0)
                return L.F("Das neue Kennwort ist abgelegt und das alte an allen Zielen entfernt. Der Auftrag ließ sich aber nicht speichern: {0}", why);
            return L.F("Das neue Kennwort ist abgelegt. Der Auftrag ließ sich aber nicht speichern ({0}), darum ist nicht vermerkt, wo das alte Kennwort noch gilt: Es öffnet die Sicherung weiter an {1}, und das behebt kein Lauf von selbst. Entfernen lässt es sich mit restic und dem neuen Kennwort (Befehle wie auf dem Notfallblatt): {2}.",
                why,
                string.Join(", ", left.Select(s => "„" + s.Target.Name + "“")),
                string.Join("; ", left.Select(s => "„" + s.Target.Name + @"“: restic key remove " + ShortKey(s.OldKey))));
        }

        /// <summary>Namen der verschlüsselten Ziele des gespeicherten Auftrags, an denen noch ein alter Schlüssel vermerkt ist
        /// (OldKeyId): Dort öffnet das alte Kennwort die Sicherung, bis der nächste Lauf den Schlüssel entfernt. null, wenn die
        /// Aufträge nicht lesbar sind.</summary>
        public static List<string> PendingTargets(string jobId)
        {
            try
            {
                var j = JobStore.Load().Find(x => string.Equals(x.Id, jobId, StringComparison.OrdinalIgnoreCase));
                if (j == null) return null;
                return j.Targets.Where(t => t.Mode == StoreMode.Encrypted && !string.IsNullOrEmpty(t.OldKeyId)).Select(t => t.Name).ToList();
            }
            catch (Exception) { return null; }
        }

        /// <summary>Meldung nach einem Wechsel, bei dem das neue Kennwort abgelegt wurde. pending: PendingTargets (null:
        /// unbekannt); error: die Ausnahme von Run (null, Abbruch beim Entfernen oder „Auftrag nicht gespeichert“). Sagt nur
        /// dann „das alte gilt nicht mehr“, wenn das an allen Zielen stimmt.</summary>
        public static string DoneText(List<string> pending, Exception error)
        {
            string sheet = L.T("Bitte jetzt das neue Notfallblatt speichern und bestätigen.");
            if (error is NewPasswordOnlyException) return L.T("Das Kennwort ist geändert.") + " " + sheet + "\r\n\r\n" + error.Message;
            if (pending == null) return L.T("Das Kennwort ist geändert.") + " " + sheet;
            if (pending.Count > 0)
                return L.F("Das Kennwort ist geändert. Am Ziel {0} öffnet das alte Kennwort die Sicherung noch, bis der nächste Lauf dort den alten Schlüssel entfernt.",
                    string.Join(", ", pending.Select(n => "„" + n + "“"))) + " " + sheet;
            return L.T("Das Kennwort ist geändert. Bitte jetzt das neue Notfallblatt speichern und bestätigen – das alte gilt nicht mehr.");
        }

        static void Check(Progress p)
        {
            if (p.Cancel) throw new OperationCanceledException();
        }

        // Ein noch vermerkter alter Schlüssel (OldKeyId) eines früheren Wechsels: mit dem alten Kennwort entfernen und den
        // Vermerk löschen. Ist er schon weg, genügt das Löschen. Der Schlüssel, mit dem gerade geöffnet wurde, bleibt (er ließe sich
        // nicht entfernen und würde das Ziel aussperren). Scheitert etwas: Fehler am Ziel, es ist nichts Wesentliches geändert.
        static void DropPendingKey(string jobId, BackupTarget t, string oldPw, Progress p)
        {
            string pending = t.OldKeyId;
            try
            {
                if (pending != ResticRepo.CurrentKey(t, oldPw, p) && ResticRepo.HasKey(t, oldPw, pending, p))
                    ResticRepo.RemoveKey(t, oldPw, pending, p);
                ClearOldKey(jobId, t.Id, pending);
                t.OldKeyId = "";
            }
            catch (ResticException ex)
            {
                if (ex.Problem == ResticProblem.Cancelled) throw new OperationCanceledException();
                throw new InvalidOperationException(L.F("Am Ziel „{0}“ ließ sich der Schlüssel eines früheren Kennworts nicht entfernen, nichts wurde geändert: {1}", t.Name, ex.Message), ex);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                throw new InvalidOperationException(L.F("Am Ziel „{0}“ ließ sich der Schlüssel eines früheren Kennworts nicht entfernen, nichts wurde geändert: {1}", t.Name, ex.Message), ex);
            }
        }

        static string SaveFailed(Exception ex)
        {
            return L.F("Das neue Kennwort konnte nicht abgelegt werden, nichts wurde geändert: {0}", ex.Message);
        }

        // Schritt 3. Danach gilt immer: das abgelegte Kennwort öffnet jedes Ziel.
        //  - Ablegen scheitert: nichts geändert (Ausnahme, der Aufrufer rollt die Schlüssel zurück).
        //  - Speichern der Aufträge scheitert, das alte Kennwort lässt sich zurückschreiben: Ausnahme, der Aufrufer rollt zurück.
        //  - Beides scheitert: Das neue Kennwort bleibt abgelegt, die Schlüssel bleiben (NewPasswordOnlyException); ein letzter
        //    Versuch, die Aufträge zu speichern, kann es noch zum Normalfall machen.
        static void StoreNewPassword(string jobId, string oldPw, string newPw, List<Step> added)
        {
            Hook(3, null);
            try { JobSecret.Write(jobId, newPw); }
            catch (Exception ex) { throw new InvalidOperationException(SaveFailed(ex), ex); }
            try
            {
                Hook(33, null);
                SaveBookkeeping(jobId, added);
                return;
            }
            catch (Exception ex)
            {
                bool restored;
                try { JobSecret.Write(jobId, oldPw); restored = true; }
                catch (Exception) { restored = false; }
                if (restored) throw new InvalidOperationException(SaveFailed(ex), ex);
                try { SaveBookkeeping(jobId, added); return; }
                catch (Exception) { /* auch der letzte Versuch scheiterte: siehe unten */ }
                // Text erst nach Schritt 4 (UnsavedText): dann steht fest, wo das alte Kennwort noch öffnet
                throw new NewPasswordOnlyException(ex.Message, ex);
            }
        }

        // Notfallblätter unbestätigt, je erweitertem Ziel den alten Schlüssel merken (laden, ändern, speichern)
        static void SaveBookkeeping(string jobId, List<Step> added)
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

        // Entfernt an den Zielen, an denen ein Schlüssel hinzugefügt wurde oder worden sein könnte, alle Schlüssel, die vorher nicht
        // da waren (mit dem alten Kennwort, unabhängig vom Abbruch). Geht das nicht, ist der Schlüssel dort harmlos, soll aber nicht
        // ewig bleiben: Er kommt als OldKeyId in den gespeicherten Auftrag, der nächste Lauf entfernt ihn (ein schon vermerkter
        // Schlüssel wird nie überschrieben; weitere nur genannt). Liefert den Zusatz für die Meldung (leer: alles zurückgenommen).
        static string Rollback(string jobId, List<Step> attempted, string oldPw)
        {
            var quiet = new Progress();
            var unknown = new List<Step>();                                    // ob ein Schlüssel blieb, ist unbekannt
            var left = new List<KeyValuePair<Step, List<string>>>();             // Schlüssel, die blieben
            foreach (var s in attempted)
            {
                List<string> extra;
                try { extra = ResticRepo.KeyIds(s.Target, oldPw, quiet).Where(k => !s.Before.Contains(k)).ToList(); }
                catch (Exception) { unknown.Add(s); continue; }
                var stuck = new List<string>();
                foreach (string k in extra)
                {
                    try { ResticRepo.RemoveKey(s.Target, oldPw, k, quiet); }
                    catch (Exception) { stuck.Add(k); }
                }
                if (stuck.Count > 0) left.Add(new KeyValuePair<Step, List<string>>(s, stuck));
            }
            if (left.Count == 0 && unknown.Count == 0) return "";
            // je Ziel den ersten Schlüssel vermerken (OldKeyId, nie einen schon vermerkten überschreiben); was nicht vermerkt
            // werden kann, entfernt kein Lauf – das sagt die Meldung
            var noted = new List<Step>();
            var unnoted = new List<KeyValuePair<Step, string>>();
            try
            {
                var jobs = JobStore.Load();
                var j = jobs.Find(x => string.Equals(x.Id, jobId, StringComparison.OrdinalIgnoreCase));
                var marked = new List<Step>();
                foreach (var kv in left)
                {
                    var t = j == null ? null : j.Targets.Find(x => x.Id == kv.Key.Target.Id);
                    for (int i = 0; i < kv.Value.Count; i++)
                    {
                        if (i == 0 && t != null && string.IsNullOrEmpty(t.OldKeyId)) { t.OldKeyId = kv.Value[0]; marked.Add(kv.Key); }
                        else unnoted.Add(new KeyValuePair<Step, string>(kv.Key, kv.Value[i]));
                    }
                }
                if (marked.Count > 0) JobStore.Save(jobs);
                noted.AddRange(marked);
            }
            catch (Exception)
            {
                // nicht gespeichert: kein Schlüssel ist vermerkt
                unnoted.Clear();
                foreach (var kv in left) foreach (string k in kv.Value) unnoted.Add(new KeyValuePair<Step, string>(kv.Key, k));
            }
            string text = "";
            if (noted.Count > 0)
                text += " " + L.F("Am Ziel {0} blieb ein zusätzlicher Schlüssel zurück; er schadet nicht und wird beim nächsten Lauf entfernt.",
                    string.Join(", ", noted.Select(s => "„" + s.Target.Name + "“")));
            foreach (var kv in unnoted)
                text += " " + L.F("Am Ziel „{0}“ blieb ein zusätzlicher Schlüssel zurück (Kennung {1}); mit ihm öffnet auch das verworfene neue Kennwort die Sicherung. Er wird nicht von selbst entfernt; entfernen lässt er sich mit „restic key remove {1}“.",
                    kv.Key.Target.Name, ShortKey(kv.Value));
            if (unknown.Count > 0)
                text += " " + L.F("Am Ziel {0} ließ sich nicht prüfen, ob ein Schlüssel mit dem verworfenen neuen Kennwort zurückblieb; „restic key list“ zeigt die Schlüssel.",
                    string.Join(", ", unknown.Select(s => "„" + s.Target.Name + "“")));
            return text;
        }

        // Anfang einer Schlüsselkennung, wie restic ihn in "key list" zeigt und in "key remove" annimmt
        static string ShortKey(string id)
        {
            return id != null && id.Length > 8 ? id.Substring(0, 8) : id ?? "";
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
