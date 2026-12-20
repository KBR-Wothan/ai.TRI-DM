#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Aitri.Resilienz
{
    /// <summary>
    /// Das neue Kennwort ist abgelegt und gilt (neuer Kennwortstand, alle Notfallblätter unbestätigt), aber der alte Schlüssel ließ sich an
    /// mindestens einem Ziel nicht im lokalen Stand vermerken: er bleibt dort gültig (das bisherige Blatt öffnet weiter), kein Lauf entfernt ihn
    /// von selbst; die Meldung nennt die Ziele und den Befehl. Die einzige Ausnahme von <see cref="PasswordChange.Run"/>, nach der das Kennwort
    /// geändert ist.
    /// </summary>
    public sealed class PasswordStoredException : InvalidOperationException
    {
        public PasswordStoredException(string message) : base(message) { }
    }

    /// <summary>
    /// Das Kennwort eines Jobs „sichern“ ändern (Spec 4.3, „Kennwort ändern …“), an allen seinen verschlüsselten Zielen mit Bindung, ohne dass
    /// ein Ziel je mit einem Kennwort zurückbleibt, das sein Repository nicht kennt – und ohne dass ein alter Schlüssel verschwindet, bevor das
    /// neue Notfallblatt bestätigt ist (Controller-Entscheidung zu Review I1: das Papier, das der Benutzer besitzt, öffnet bis dahin weiter).
    /// Übernommen aus ArchiveManager v1.9.0 (dort entfernte der Wechsel die alten Schlüssel sofort), Schritte:
    /// <list type="number">
    /// <item>Schritt 0: jedes gebundene Ziel mit dem bisherigen Kennwort öffnen (gemerktes Repository?), Sperren abgebrochener Läufe abräumen.
    /// Noch vermerkte Schlüssel früherer Kennwörter (<see cref="ResticRunner.OldKeyFile"/>) werden nur entfernt, wenn das Notfallblatt des
    /// Ziels zum jetzigen Kennwort bestätigt ist; sonst bleiben sie vermerkt – entfernt erst, wenn alle Ziele offen sind. Ziele ohne Bindung
    /// nehmen beim ersten Lauf das neue Kennwort; liegt dort aber schon eine Sicherung oder ist das Ziel nicht erreichbar, lehnt der Wechsel ab
    /// (die Sicherung dort öffnete sonst nur mit dem bisherigen Kennwort).</item>
    /// <item>Schritt 1: an jedem Ziel einen Schlüssel mit dem neuen Kennwort ergänzen (das bisherige gilt weiter).</item>
    /// <item>Schritt 2 (Ruling F2): erst den neuen Kennwortstand (<see cref="BackupJobDefinition.SecretStamp"/>, <see cref="JobStore.Update"/>)
    /// speichern – damit ist jedes Notfallblatt unbestätigt –, dann das Kennwort ablegen (<see cref="IJobSecrets.Write"/>). Scheitert eines,
    /// werden die neuen Schlüssel entfernt und der bisherige Stand zurückgeschrieben; gelingt das nicht, bleibt der neue Stand: das bisherige
    /// Blatt gilt weiter, ist aber unbestätigt (der sichere Fehlerzustand).</item>
    /// <item>Schritt 3: die alten Schlüssel je Ziel in <see cref="ResticRunner.OldKeyFile"/> vermerken – nicht entfernen. Der erste gelungene
    /// Lauf entfernt sie (ResticRunner), und ein Lauf beginnt erst, wenn das neue Notfallblatt bestätigt ist (der neue Kennwortstand steht im
    /// Fingerabdruck). Bis dahin öffnen altes und neues Kennwort.</item>
    /// </list>
    /// Wirft <see cref="Run"/> eine Ausnahme außer <see cref="PasswordStoredException"/>, ist das bisherige Kennwort noch das abgelegte und
    /// öffnet jedes Ziel. Kehrt Run zurück, gilt das neue, und das bisherige öffnet weiter, bis das neue Blatt bestätigt ist und ein Lauf
    /// gelang. Kein Weg entfernt in Run einen Schlüssel eines unbestätigten Blatts. Hält dabei die Laufsperre des Jobs und die Sperre je Benutzer (kein Lauf dieses oder
    /// eines anderen Jobs gleichzeitig). Das Kennwort steht in keiner Meldung, keinem Argument und keinem Protokoll. Ohne Oberfläche; die
    /// Oberfläche fragt vorher <see cref="Blocker"/>. Dateien und restic: nicht auf dem UI-Thread.
    /// </summary>
    public static class PasswordChange
    {
        /// <summary>
        /// Nur für Tests: wird vor jedem Zielschritt (Schritt 0 und 1, mit dem Ziel) und mit 11 nach dem Hinzufügen des neuen Schlüssels
        /// an einem Ziel aufgerufen und darf werfen. Außerdem ohne Ziel: 2 vor dem
        /// Speichern des Kennwortstands, 21 nach ihm (vor dem Ablegen des Kennworts), 22 nach dem Ablegen (vor dem Vermerken der alten
        /// Schlüssel). Statisch: Tests, die ihn setzen, gehören zur Sammlung „BackupPaths“.
        /// </summary>
        internal static Action<int, BackupTarget?>? TestHook;

        static void Hook(int step, BackupTarget? t) => TestHook?.Invoke(step, t);

        static string JobBusyText => L.T("Gerade läuft dieser Job oder wartet auf seinen Lauf. Das Kennwort lässt sich ändern, sobald er beendet ist.");

        static string LockText => L.T("Gerade läuft eine Sicherung. Das Kennwort lässt sich ändern, sobald sie beendet ist.");

        static string NothingChanged => L.T("Es wurde nichts geändert.");

        /// <summary>
        /// Warum sich das Kennwort jetzt nicht ändern lässt (Review 4): ein Lauf dieses Jobs läuft oder wartet (<paramref name="jobBusy"/>), oder
        /// ein anderer Lauf hält die Sperre je Benutzer (<paramref name="userLock"/> liefert null; eine erhaltene Sperre wird sofort wieder
        /// freigegeben). Sonst null. Nur eine Momentaufnahme – <see cref="Run"/> prüft beides noch einmal.
        /// </summary>
        public static string? Blocker(bool jobBusy, Func<IDisposable?> userLock)
        {
            ArgumentNullException.ThrowIfNull(userLock);
            if (jobBusy) return JobBusyText;
            IDisposable? held;
            try { held = userLock(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return L.F("Die Sperre der Sicherungsläufe ließ sich nicht prüfen: {0}", e.Message);
            }
            if (held == null) return LockText;
            held.Dispose();
            return null;
        }

        sealed class Step
        {
            public BackupTarget Target = null!;
            public List<string> Before = [];   // Schlüssel des Ziels vor dem Hinzufügen
            public string OldKey = "", NewKey = "";
        }

        /// <summary>
        /// Ändert das Kennwort des gespeicherten Jobs <paramref name="jobId"/> (siehe Klasse). Ungültiges oder unverändertes neues Kennwort:
        /// <see cref="ArgumentException"/>. Job läuft, Sperre belegt, bisheriges Kennwort nicht verfügbar, Ziel nicht erreichbar oder anderes
        /// Repository, Speichern gescheitert: <see cref="InvalidOperationException"/> mit Grund (nennt das Ziel), nichts geändert. Abbruch vor dem
        /// Ablegen: <see cref="OperationCanceledException"/>, nichts geändert. Nach dem Ablegen nur noch <see cref="PasswordStoredException"/>
        /// (alter Schlüssel nicht vermerkbar – er bleibt gültig).
        /// </summary>
        public static void Run(JobStore store, IJobSecrets secrets, Guid jobId, string newPassword, Progress p)
        {
            ArgumentNullException.ThrowIfNull(store);
            ArgumentNullException.ThrowIfNull(secrets);
            if (JobPasswords.EntryError(newPassword) is { } err) throw new ArgumentException(err, nameof(newPassword));
            p ??= new Progress();
            BackupJobDefinition job = Load(store, jobId);
            IDisposable? runLock;
            try { runLock = RunLock.TryAcquire(store.DirOf(job.Name)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException(L.F("Das Kennwort ließ sich nicht ändern, nichts wurde geändert: {0}", e.Message), e);
            }
            if (runLock == null) throw new InvalidOperationException(JobBusyText);
            using (runLock)
            {
                IDisposable? user;
                try { user = TargetJobRunner.AcquireUserLock(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException(L.F("Das Kennwort ließ sich nicht ändern, nichts wurde geändert: {0}", e.Message), e);
                }
                if (user == null) throw new InvalidOperationException(LockText);
                using (user)
                {
                    // unter der Laufsperre neu lesen: umbenannt wird ein Job mit belegter Laufsperre nicht mehr
                    BackupJobDefinition now = Load(store, jobId);
                    if (!string.Equals(now.Name, job.Name, StringComparison.Ordinal))
                        throw new InvalidOperationException(L.T("Der Job wurde gerade umbenannt. Bitte das Kennwort noch einmal ändern."));
                    RunLocked(store, secrets, now, newPassword, p);
                }
            }
        }

        static BackupJobDefinition Load(JobStore store, Guid jobId)
        {
            IReadOnlyList<JobDefinition> all;
            try { all = store.All(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException(L.F("Das Kennwort ließ sich nicht ändern, nichts wurde geändert: {0}", e.Message), e);
            }
            return all.OfType<BackupJobDefinition>().FirstOrDefault(j => j.Id == jobId)
                ?? throw new InvalidOperationException(L.T("Diesen Job gibt es nicht mehr."));
        }

        static void RunLocked(JobStore store, IJobSecrets secrets, BackupJobDefinition j, string newPw, Progress p)
        {
            JobSecret old;
            try { old = secrets.Read(j.Id); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException(L.F("Das bisherige Kennwort ließ sich gerade nicht lesen, nichts wurde geändert: {0}", e.Message), e);
            }
            if (old.State != SecretState.Ok || string.IsNullOrEmpty(old.Value))
                throw new InvalidOperationException(L.T("Das bisherige Kennwort dieses Jobs ist auf diesem Rechner nicht verfügbar. Bitte zuerst im Fenster „Daten sichern“ mit „Kennwort eingeben …“ das Kennwort vom Notfallblatt eingeben."));
            string oldPw = old.Value;
            if (newPw == oldPw) throw new ArgumentException(L.T("Das neue Kennwort ist das bisherige."), nameof(newPw));
            string oldStamp = j.SecretStamp ?? "";
            BackupJob core = TargetJobRunner.ToBackupJob(j);

            // Schritt 0: gebundene Ziele öffnen, Sperren abräumen – erst wenn alle offen sind, Schlüssel früherer Wechsel entfernen (scheitert ein
            // Ziel beim Öffnen, ist dann wirklich nichts geändert, Review T8 M3). Ungebundene Ziele: nachsehen, ob dort schon eine Sicherung liegt.
            var steps = new List<Step>();
            var drop = new List<BackupTarget>();
            foreach (BackupTarget t in core.Targets.Where(x => x.Mode == StoreMode.Encrypted))
            {
                RepoBinding? b;
                try { b = ResticRepo.ReadBinding(core.Id, t.Id); }
                catch (Exception e) when (e is BindingDamagedException or IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException(L.F("Ziel „{0}“: {1}", Shown(t), e.Message) + " " + NothingChanged, e);
                }
                Check(p);
                Hook(0, t);
                if (b == null)
                {
                    Unbound(t, p);
                    continue;
                }
                p.Text = L.F("Prüfe das Ziel „{0}“ …", Shown(t));
                string repoId;
                try
                {
                    repoId = ResticRepo.Open(t, oldPw, p);
                    if (!string.Equals(repoId, b.RepoId, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(L.F("Am Ziel „{0}“ liegt nicht mehr die gemerkte Sicherung, nichts wurde geändert.", Shown(t)));
                    // Sperre eines abgebrochenen Laufs abräumen (beide Sperren sind gehalten, kein eigener Lauf ist aktiv): "key add" und
                    // "key remove" scheiterten sonst daran
                    ResticRepo.Unlock(t, oldPw, p);
                }
                catch (ResticException e)
                {
                    if (e.Problem == ResticProblem.Cancelled) throw new OperationCanceledException();
                    throw new InvalidOperationException(L.F("Das Ziel „{0}“ ist nicht erreichbar oder das Kennwort passt nicht, nichts wurde geändert: {1}", Shown(t), e.Message), e);
                }
                // vermerkte Schlüssel früherer Kennwörter nur entfernen, wenn das Blatt zum jetzigen Kennwort bestätigt ist – sonst kann das
                // Papier des Benutzers noch eines dieser früheren Kennwörter sein
                JobTarget? jt = j.Targets.FirstOrDefault(x => string.Equals(x.Id, t.Id, StringComparison.OrdinalIgnoreCase));
                if (jt != null && j.IsConfirmed(jt)) drop.Add(t);
                steps.Add(new Step { Target = t });
            }
            bool dropped = false;
            foreach (BackupTarget t in drop) dropped |= DropPendingKeys(core.Id, t, oldPw, p, dropped);
            string droppedNote = dropped ? " " + DroppedText : "";

            // Schritt 1: an jedem Ziel einen Schlüssel mit dem neuen Kennwort ergänzen; Schritt 2: Kennwortstand, dann Kennwort
            var attempted = new List<Step>();
            var added = new List<Step>();
            BackupTarget? at = null;
            bool stamped = false;
            string newStamp = BackupJobDefinition.NewSecretStamp();
            try
            {
                foreach (Step s in steps)
                {
                    at = s.Target;
                    Check(p);
                    Hook(1, at);
                    p.Text = L.F("Füge dem Ziel „{0}“ das neue Kennwort hinzu …", Shown(at));
                    s.Before = ResticRepo.KeyIds(at, oldPw, p);
                    attempted.Add(s);                            // ab hier kann ein Schlüssel entstanden sein
                    s.OldKey = ResticRepo.CurrentKey(at, oldPw, p);
                    s.NewKey = ResticRepo.AddKey(at, oldPw, newPw, p);
                    added.Add(s);
                    Hook(11, at);
                }
                at = null;
                Check(p);
                Hook(2, null);
                p.Text = L.T("Lege das neue Kennwort ab …");
                SaveStamp(store, j.Id, oldStamp, newStamp);
                stamped = true;
                Hook(21, null);
                StorePassword(secrets, j.Id, oldPw, newPw);
            }
            catch (Exception e)
            {
                // Review T8 M2: ob das neue oder das bisherige Kennwort abgelegt ist, ist unbekannt – dann nichts zurücknehmen: die neuen Schlüssel
                // bleiben (beide Kennwörter öffnen jedes Ziel) und der neue Kennwortstand auch (das bisherige Blatt gilt weiter, ist aber
                // unbestätigt). Das ist der sichere Fehlerzustand; ein Rückbau ließe sonst womöglich ein Kennwort abgelegt, das nichts mehr öffnet.
                if (e is SecretUnknownException)
                {
                    // die alten Schlüssel trotzdem vermerken (Review 0.8.1 M4): ist das neue abgelegt, entfernt sonst kein Lauf den alten Schlüssel; ist
                    // das bisherige abgelegt, nimmt „Kennwort eingeben …“ (früheres Kennwort, „Trotzdem“) den Vermerk wieder heraus
                    foreach (Step s in added) NoteOldKey(core.Id, s.Target.Id, s.OldKey);
                    throw new InvalidOperationException(e.Message + droppedNote, e);
                }
                // neue Schlüssel zurücknehmen, bisherigen Kennwortstand zurückschreiben; was davon nicht gelingt, sagt der Zusatz
                string extra = Rollback(core.Id, attempted, oldPw) + (stamped ? RestoreStamp(store, j.Id, oldStamp, newStamp) : "");
                bool cancel = e is OperationCanceledException || e is ResticException { Problem: ResticProblem.Cancelled };
                if (cancel && extra.Length == 0) throw new OperationCanceledException();
                string why;
                if (cancel) why = L.T("Abgebrochen.") + " " + NothingChanged;
                else if (at != null && e is ResticException re)
                    why = L.F("Das Ziel „{0}“ nahm das neue Kennwort nicht an, nichts wurde geändert: {1}", Shown(at), re.Message);
                else if (at != null) why = L.F("Ziel „{0}“: {1}", Shown(at), e.Message) + " " + NothingChanged;
                else if (e is SaveFailedException) why = e.Message;
                else why = SaveFailed(e);
                throw new InvalidOperationException(why + droppedNote + extra, e);
            }

            // Schritt 3 – ab hier gilt das neue Kennwort: die alten Schlüssel nur vermerken, nie entfernen (Review I1). Der erste gelungene Lauf
            // nach der Bestätigung des neuen Notfallblatts entfernt sie. Lässt sich einer nicht vermerken, bleibt er trotzdem gültig.
            Hook(22, null);
            var unnoted = added.Where(s => !NoteOldKey(core.Id, s.Target.Id, s.OldKey)).ToList();
            if (unnoted.Count > 0) throw new PasswordStoredException(UnnotedText(unnoted));
        }

        static string Shown(BackupTarget t) => TargetJob.DisplayName(t.Name ?? "", t.Path ?? "");

        static void Check(Progress p)
        {
            if (p.Cancel) throw new OperationCanceledException();
        }

        static string SaveFailed(Exception e) => L.F("Das neue Kennwort konnte nicht abgelegt werden, nichts wurde geändert: {0}", e.Message);

        // Schritt 2a: neuer Kennwortstand im gespeicherten Job – nur, wenn dort noch der bisherige steht (sonst hat ihn inzwischen jemand
        // geändert). Scheitert es, ist nichts gespeichert.
        static void SaveStamp(JobStore store, Guid jobId, string oldStamp, string newStamp)
        {
            bool changed = store.Update(jobId, x =>
            {
                if (x is not BackupJobDefinition b || !string.Equals(b.SecretStamp ?? "", oldStamp, StringComparison.Ordinal))
                    throw new InvalidOperationException(L.T("Der Job wurde inzwischen geändert."));
                b.SecretStamp = newStamp;
                return true;
            });
            if (!changed) throw new InvalidOperationException(L.T("Der Job ließ sich nicht speichern."));
        }

        // Nach einem Fehler in Schritt 1/2: den bisherigen Kennwortstand zurückschreiben (nur, wenn noch der neue dort steht). Gelingt es nicht,
        // bleibt der neue: das bisherige Notfallblatt gilt weiter, ist aber unbestätigt – der Zusatz für die Meldung sagt es.
        static string RestoreStamp(JobStore store, Guid jobId, string oldStamp, string newStamp)
        {
            try
            {
                store.Update(jobId, x =>
                {
                    if (x is not BackupJobDefinition b || !string.Equals(b.SecretStamp ?? "", newStamp, StringComparison.Ordinal)) return false;
                    b.SecretStamp = oldStamp;
                    return true;
                });
                BackupJobDefinition? now = store.All().OfType<BackupJobDefinition>().FirstOrDefault(j => j.Id == jobId);
                if (now == null || !string.Equals(now.SecretStamp ?? "", newStamp, StringComparison.Ordinal)) return "";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
            return " " + L.T("Das bisherige Kennwort und das bisherige Notfallblatt gelten weiter; das Notfallblatt muss aber neu bestätigt werden.");
        }

        // Schritt 2b: das neue Kennwort ablegen. Meldet Write einen Fehler, wird nachgesehen, was abgelegt ist: steht dort schon das neue, gilt
        // es; sonst wird – falls nötig – das bisherige zurückgeschrieben und der Fehler gemeldet (der Aufrufer nimmt die Schlüssel zurück).
        static void StorePassword(IJobSecrets secrets, Guid jobId, string oldPw, string newPw)
        {
            try
            {
                secrets.Write(jobId, newPw);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                JobSecret? now = null;
                try { now = secrets.Read(jobId); }
                catch (Exception r) when (r is IOException or UnauthorizedAccessException) { }
                if (now is { State: SecretState.Ok } && now.Value == newPw) return;
                if (!(now is { State: SecretState.Ok } && now.Value == oldPw))
                {
                    try { secrets.Write(jobId, oldPw); }
                    catch (Exception w) when (w is IOException or UnauthorizedAccessException)
                    {
                        // weder gelesen noch das bisherige zurückgeschrieben: was abgelegt ist, ist unbekannt (Review T8 M2; mit WinJobSecrets
                        // ausgeschlossen – dort ist das Ablegen ein atomares Verschieben –, mit einer anderen Fassung, z. B. für macOS, möglich)
                        throw new SecretUnknownException(L.F("Das neue Kennwort ließ sich nicht sicher ablegen, und es ließ sich nicht feststellen, welches Kennwort jetzt abgelegt ist: {0} Beide Kennwörter öffnen die Sicherung an allen Zielen; das bisherige Notfallblatt gilt weiter, muss aber neu bestätigt werden. Bitte im Fenster „Daten sichern“ mit „Kennwort eingeben …“ das bisherige Kennwort ablegen.", e.Message), e);
                    }
                }
                throw new SaveFailedException(SaveFailed(e), e);
            }
        }

        // Das Ablegen des Kennworts scheiterte; die Meldung ist schon fertig
        sealed class SaveFailedException(string message, Exception inner) : InvalidOperationException(message, inner);

        // Das Ablegen scheiterte, und welches Kennwort abgelegt ist, ist unbekannt; die Meldung ist schon fertig
        sealed class SecretUnknownException(string message, Exception inner) : InvalidOperationException(message, inner);

        // Review T8 M3: Schritt 0 hatte schon Schlüssel früherer Kennwörter entfernt, als ein späterer Schritt scheiterte
        static string DroppedText => L.T("Entfernt wurden dabei nur Schlüssel früherer Kennwörter, deren Notfallblatt nicht mehr gilt.");

        // Schlussprüfung A-M3: ein verschlüsseltes Ziel ohne gemerkte Sicherung. Liegt dort schon eine (Bindung verloren, Zustand ohne repo.txt
        // zurückgeholt), öffnet sie nur das bisherige Kennwort – der Wechsel lehnt ab, statt danach „das alte gilt nicht mehr“ zu melden. Nicht
        // erreichbar: unbekannt, ebenso abgelehnt. Leer oder etwas anderes: das Ziel nimmt beim ersten Lauf das neue Kennwort.
        static void Unbound(BackupTarget t, Progress p)
        {
            p.Text = L.F("Prüfe das Ziel „{0}“ …", Shown(t));
            RepoPlace place;
            string message;
            // rclone (Cloud-Ziel) lässt sich nicht starten, z. B. vom Virenschutz blockiert: wie nicht erreichbar (Review 0.8.1 M2)
            try { place = ResticRepo.Probe(t, p, out message); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException(L.F("Das Ziel „{0}“ ist nicht erreichbar oder das Kennwort passt nicht, nichts wurde geändert: {1}", Shown(t), e.Message), e);
            }
            Check(p);
            if (place == RepoPlace.Repository)
                throw new InvalidOperationException(L.F("Am Ziel „{0}“ liegt eine verschlüsselte Sicherung, die dieser Job noch nicht wiedererkannt hat; sie öffnet nur mit dem bisherigen Kennwort. Bitte erst im Fenster „Daten sichern“ einen Lauf von Hand starten (er verbindet die Sicherung) oder das Ziel aus dem Job entfernen und dann das Kennwort ändern. Es wurde nichts geändert.", Shown(t)));
            if (place == RepoPlace.Unreachable)
                throw new InvalidOperationException(L.F("Das Ziel „{0}“ ist nicht erreichbar oder das Kennwort passt nicht, nichts wurde geändert: {1}", Shown(t), message));
        }

        // Ein noch vermerkter alter Schlüssel (alter-schluessel.txt) eines früheren Wechsels oder Rückbaus: mit dem bisherigen Kennwort entfernen
        // und den Vermerk löschen. Ist er schon weg, genügt das Löschen. Der Schlüssel, mit dem gerade geöffnet wurde, bleibt (er ließe sich nicht
        // entfernen und würde das Ziel aussperren). Scheitert etwas: Fehler am Ziel, nichts Wesentliches geändert.
        // Rückgabe: true, wenn ein Schlüssel entfernt wurde; <paramref name="already"/>: an einem anderen Ziel wurde schon einer entfernt (dann
        // sagt die Meldung eines Fehlers das).
        static bool DropPendingKeys(string jobId, BackupTarget t, string oldPw, Progress p, bool already)
        {
            bool removed = false;
            string file = Path.Combine(BackupPaths.TargetStatePath(jobId, t.Id), ResticRunner.OldKeyFile);
            try
            {
                List<string> pending = ResticRunner.ReadOldKeys(file);
                if (pending.Count == 0) return false;
                p.Text = L.F("Entferne am Ziel „{0}“ den Schlüssel eines früheren Kennworts …", Shown(t));
                string current = ResticRepo.CurrentKey(t, oldPw, p);
                foreach (string k in pending)
                {
                    if (current.StartsWith(k, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!ResticRepo.HasKey(t, oldPw, k, p)) continue;
                    ResticRepo.RemoveKey(t, oldPw, k, p);
                    removed = true;
                }
                File.Delete(file);
                return removed;
            }
            catch (ResticException e)
            {
                if (e.Problem == ResticProblem.Cancelled) throw new OperationCanceledException();
                throw new InvalidOperationException(L.F("Am Ziel „{0}“ ließ sich der Schlüssel eines früheren Kennworts nicht entfernen, nichts wurde geändert: {1}", Shown(t), e.Message) + (already || removed ? " " + DroppedText : ""), e);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException(L.F("Am Ziel „{0}“ ließ sich der Schlüssel eines früheren Kennworts nicht entfernen, nichts wurde geändert: {1}", Shown(t), e.Message) + (already || removed ? " " + DroppedText : ""), e);
            }
        }

        // Fügt eine Schlüsselkennung zu alter-schluessel.txt hinzu (atomar). false, wenn das nicht gelingt.
        static bool NoteOldKey(string jobId, string targetId, string keyId)
        {
            try
            {
                string file = Path.Combine(BackupPaths.TargetState(jobId, targetId), ResticRunner.OldKeyFile);
                List<string> keys = ResticRunner.ReadOldKeys(file);
                if (!keys.Contains(keyId)) keys.Add(keyId);
                WriteKeys(file, keys);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        static void WriteKeys(string file, List<string> keys) =>
            BackupRunner.WriteLocalAtomic(file, s =>
            {
                byte[] b = new UTF8Encoding(false).GetBytes(string.Join("\n", keys) + "\n");
                s.Write(b, 0, b.Length);
            });

        // Entfernt an den Zielen, an denen ein Schlüssel hinzugefügt wurde oder worden sein könnte, alle Schlüssel, die vorher nicht da waren
        // (mit dem bisherigen Kennwort, unabhängig vom Abbruch). Geht das nicht, ist der Schlüssel dort harmlos, soll aber nicht ewig bleiben: er
        // kommt nach alter-schluessel.txt, der nächste Lauf entfernt ihn. Liefert den Zusatz für die Meldung (leer: alles zurückgenommen).
        static string Rollback(string jobId, List<Step> attempted, string oldPw)
        {
            var quiet = new Progress();
            var unknown = new List<Step>();
            var noted = new List<Step>();
            var unnoted = new List<(Step Step, string Key)>();
            foreach (Step s in attempted)
            {
                List<string> extra;
                try { extra = ResticRepo.KeyIds(s.Target, oldPw, quiet).Where(k => !s.Before.Contains(k)).ToList(); }
                catch (Exception) { unknown.Add(s); continue; }
                bool anyNoted = false;
                foreach (string k in extra)
                {
                    try
                    {
                        ResticRepo.RemoveKey(s.Target, oldPw, k, quiet);
                        continue;
                    }
                    catch (Exception) { /* unten vermerken */ }
                    if (NoteOldKey(jobId, s.Target.Id, k)) anyNoted = true;
                    else unnoted.Add((s, k));
                }
                if (anyNoted) noted.Add(s);
            }
            string text = "";
            if (noted.Count > 0)
                text += " " + L.F("Am Ziel {0} blieb ein zusätzlicher Schlüssel zurück; er schadet nicht und wird beim nächsten Lauf entfernt.",
                    string.Join(", ", noted.Select(s => "„" + Shown(s.Target) + "“")));
            foreach ((Step s, string k) in unnoted)
                text += " " + L.F("Am Ziel „{0}“ blieb ein zusätzlicher Schlüssel zurück (Kennung {1}); mit ihm öffnet auch das verworfene neue Kennwort die Sicherung. Er wird nicht von selbst entfernt; entfernen lässt er sich mit „restic key remove {1}“.",
                    Shown(s.Target), ShortKey(k));
            if (unknown.Count > 0)
                text += " " + L.F("Am Ziel {0} ließ sich nicht prüfen, ob ein Schlüssel mit dem verworfenen neuen Kennwort zurückblieb; „restic key list“ zeigt die Schlüssel.",
                    string.Join(", ", unknown.Select(s => "„" + Shown(s.Target) + "“")));
            return text;
        }

        // Meldung, wenn das neue Kennwort gilt, ein alter Schlüssel sich aber nicht vermerken ließ (er bleibt gültig, kein Lauf entfernt ihn)
        static string UnnotedText(List<Step> left) =>
            L.F("Das neue Kennwort ist abgelegt. An {0} öffnet das alte Kennwort die Sicherung weiter, und das ließ sich nicht vermerken – kein Lauf entfernt es von selbst. Sobald das neue Notfallblatt gespeichert und bestätigt ist, lässt es sich mit restic und dem neuen Kennwort entfernen (Befehle wie auf dem Notfallblatt): {1}.",
                string.Join(", ", left.Select(s => "„" + Shown(s.Target) + "“")),
                string.Join("; ", left.Select(s => "„" + Shown(s.Target) + "“: " + @"restic key remove " + ShortKey(s.OldKey))));

        // Anfang einer Schlüsselkennung, wie restic ihn in "key list" zeigt und in "key remove" annimmt
        static string ShortKey(string? id) => id != null && id.Length > 8 ? id.Substring(0, 8) : id ?? "";

        /// <summary>
        /// Namen der verschlüsselten Ziele von <paramref name="job"/>, an denen noch ein alter Schlüssel vermerkt ist
        /// (<see cref="ResticRunner.OldKeyFile"/> im lokalen Stand): dort öffnet das alte Kennwort die Sicherung, bis das neue Notfallblatt
        /// bestätigt ist und ein Lauf gelang, der den Schlüssel entfernt. Ein nicht lesbarer Vermerk zählt mit (nie fälschlich „das alte gilt
        /// nicht mehr“).
        /// </summary>
        public static IReadOnlyList<string> PendingTargets(Guid jobId, BackupJobDefinition job)
        {
            ArgumentNullException.ThrowIfNull(job);
            string id = jobId.ToString(@"N");
            var names = new List<string>();
            foreach (JobTarget t in job.Targets.Where(x => x.Store == TargetStore.Encrypted))
            {
                bool pending;
                try { pending = ResticRunner.ReadOldKeys(Path.Combine(BackupPaths.TargetStatePath(id, t.Id), ResticRunner.OldKeyFile)).Count > 0; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { pending = true; }
                if (pending) names.Add(TargetJob.DisplayName(t));
            }
            return names;
        }

        /// <summary>
        /// Meldung nach einem Wechsel, bei dem das neue Kennwort abgelegt wurde: <paramref name="pending"/> = <see cref="PendingTargets"/> (null:
        /// unbekannt); <paramref name="error"/> = die <see cref="PasswordStoredException"/> von <see cref="Run"/> oder null. Sagt nur dann „das
        /// alte gilt nicht mehr“, wenn an keinem Ziel ein alter Schlüssel aussteht (z. B. kein Ziel hatte schon eine Sicherung), und immer, dass
        /// jetzt das neue Notfallblatt zu speichern und zu bestätigen ist.
        /// </summary>
        public static string DoneText(IReadOnlyList<string>? pending, Exception? error)
        {
            string sheet = L.T("Bitte jetzt das neue Notfallblatt speichern und bestätigen.");
            if (error is PasswordStoredException) return L.T("Das Kennwort ist geändert.") + " " + sheet + "\r\n\r\n" + error.Message;
            if (pending == null) return L.T("Das Kennwort ist geändert.") + " " + sheet;
            if (pending.Count > 0)
                return L.F("Das Kennwort ist geändert. Am Ziel {0} öffnet auch das alte Kennwort die Sicherung weiter, bis das neue Notfallblatt bestätigt ist und der nächste Lauf dort den alten Schlüssel entfernt.",
                    string.Join(", ", pending.Select(n => "„" + n + "“"))) + " " + sheet;
            return L.T("Das Kennwort ist geändert. Bitte jetzt das neue Notfallblatt speichern und bestätigen – das alte gilt nicht mehr.");
        }
    }
}
