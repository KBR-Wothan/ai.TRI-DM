using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ToxArchiv
{
    /// <summary>Kennwortschritt des Zielassistenten bei der Ablageart „verschlüsselt“: keiner (der Auftrag hat schon ein
    /// Kennwort), ein neues festlegen, eine vorhandene Sicherung verbinden – oder gesperrt: Das Kennwort des Auftrags ist auf
    /// diesem Rechner nicht lesbar, seine verschlüsselten Ziele brauchen es (erst „Kennwort eingeben …“).</summary>
    public enum SecretStep { None, Create, Connect, Blocked }

    /// <summary>
    /// Logik des Zielassistenten und der Kontoanmeldung ohne Oberfläche: Verbindungstest, Antworten auf rclones
    /// Einrichtungsfragen, Beginn einer Anmeldung (neu oder „Neu anmelden“), Ordner beim Anbieter, Webadresse, Namen.
    /// Die Fenster (TargetWizard, LoginForm, AccountsForm) stellen nur dar und leiten weiter.
    /// </summary>
    public static class TargetSetup
    {
        const string ProbePrefix = @"_csam-test-";

        /// <summary>Nur für Tests: wird auf das Ergebnis jedes rclone-Aufrufs von Test angewendet (wie BackupRunner.TestAfterCall).</summary>
        internal static Func<RcloneResult, RcloneResult> TestAfterCall;

        // ---------- Verbindungstest ----------

        /// <summary>Verbindungstest wie Test(t, p) ohne Abbruchmöglichkeit.</summary>
        public static TargetCheck Test(BackupTarget t)
        {
            return Test(t, new Progress());
        }

        /// <summary>
        /// Verbindungstest des Assistenten (R12 – der einzige Schreibtest; TargetFs.Check schreibt nie): Zielordner anlegen,
        /// falls er fehlt; eine Testdatei „_csam-test-&lt;guid&gt;.tmp“ atomar schreiben (hochladen und umbenennen, wie die
        /// Verwaltungsdateien), zurücklesen und löschen. Gelöscht wird im finally auch nach Fehler oder Abbruch (p.Cancel),
        /// dann mit eigenem Fortschritt. Kein job.txt – die Bindung an den Auftrag entsteht erst beim ersten echten Lauf.
        /// Ok nur, wenn alles geklappt hat, auch das Löschen.
        /// </summary>
        public static TargetCheck Test(BackupTarget t, Progress p)
        {
            return WithRclone(t, rc => Test(t, p, rc));
        }

        /// <summary>
        /// rclone für die Arbeit des Zielassistenten (Verbindungstest, Ordner auflisten und anlegen): mit einem Konto auf einer
        /// vorübergehenden Kopie der Konfiguration (RcloneConfig.TempCopy) – so schreibt der Assistent nie in die gemeinsame
        /// rclone.conf und darf auch arbeiten, während eine Sicherung läuft. Lokal und Netz wie bisher (Rclone.ForLocal).
        /// </summary>
        static T WithRclone<T>(BackupTarget t, Func<Rclone, T> work)
        {
            if (!t.IsCloud) return work(Rclone.ForLocal());
            using (var c = RcloneConfig.TempCopy()) return work(c.Rclone);
        }

        static TargetCheck Test(BackupTarget t, Progress p, Rclone rc)
        {
            rc.AfterRun = TestAfterCall;
            var fs = new TargetFs(t, rc) { Progress = p ?? new Progress() };
            string probe = ProbePrefix + Guid.NewGuid().ToString("N") + @".tmp";
            string[] probeFiles = { probe, probe + @".tmp" };   // .tmp: Zwischenstand von WriteAtomic
            bool written = false, deleted = false;
            try
            {
                var c = fs.Check();
                if (!c.Ok)
                {
                    // fehlt der Ordner, wird er angelegt; Anmelde-, Speicher- und Sperrfehler bleiben, wie sie sind
                    if (c.Problem != RcloneProblem.Unreachable) return c;
                    try { fs.Mkdir(""); }
                    catch (TargetException ex)
                    {
                        string msg = ex.Message == c.Message ? c.Message : c.Message + " " + ex.Message;
                        return NotOk(ex.Problem == RcloneProblem.None ? RcloneProblem.Unreachable : ex.Problem, msg);
                    }
                    c = fs.Check();
                    if (!c.Ok) return c;
                }
                byte[] data = Encoding.UTF8.GetBytes(@"CSS ArchiveManager " + DateTime.UtcNow.ToString("o") + " " + probe);
                written = true;   // ab hier aufräumen, auch nach einem abgebrochenen Hochladen
                fs.WriteAtomic(probe, data);
                byte[] back = fs.Read(probe);
                if (back == null || !back.SequenceEqual(data))
                    return NotOk(RcloneProblem.None, L.F("Die Testdatei ließ sich nicht unverändert zurücklesen: {0}", fs.Display(probe)));
                fs.Delete(probeFiles);
                deleted = true;
                return new TargetCheck { Ok = true, Problem = RcloneProblem.None, Message = "" };
            }
            catch (OperationCanceledException) { return NotOk(RcloneProblem.None, L.T("Verbindungstest abgebrochen.")); }
            catch (TargetException ex) { return NotOk(ex.Problem, ex.Message); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is InvalidOperationException)
            {
                return NotOk(RcloneProblem.None, ex.Message);
            }
            finally
            {
                if (written && !deleted)
                {
                    // eigener Fortschritt: ein Abbruch soll das Aufräumen nicht mit abbrechen
                    fs.Progress = new Progress();
                    try { fs.Delete(probeFiles); } catch (Exception) { }
                }
            }
        }

        static TargetCheck NotOk(RcloneProblem p, string msg)
        {
            return new TargetCheck { Ok = false, Problem = p, Message = msg ?? "" };
        }

        // ---------- Verschlüsselt: Ablageart, Kennwort, Verbinden ----------

        /// <summary>Darf am geprüften Zielordner (ResticRepo.Probe) mit dieser Ablageart gesichert werden? null, wenn ja; sonst
        /// der Grund. Verschlüsselt braucht einen leeren Ordner oder eine vorhandene verschlüsselte Sicherung; Zeitreise und
        /// Spiegel nie in eine verschlüsselte Sicherung (sie legten ihre Ordner neben das Repository). Eine Sicherung ohne
        /// Verschlüsselung bleibt für Zeitreise und Spiegel wählbar wie bisher; die Erreichbarkeit prüft dort der Verbindungstest.</summary>
        public static string ModeBlocker(RepoPlace place, StoreMode mode, string probeMessage)
        {
            switch (mode)
            {
                case StoreMode.Encrypted:
                    switch (place)
                    {
                        case RepoPlace.Empty:
                        case RepoPlace.Repository: return null;
                        case RepoPlace.Foreign:
                            return string.IsNullOrEmpty(probeMessage) ? L.T("Der Zielordner ist nicht leer. Bitte einen leeren Ordner wählen.") : probeMessage;
                        case RepoPlace.Unreachable:
                            return string.IsNullOrEmpty(probeMessage) ? L.T("Der Zielordner ist nicht erreichbar.") : probeMessage;
                        default: throw new NotSupportedException(@"RepoPlace " + place);
                    }
                case StoreMode.TimeTravel:
                case StoreMode.Mirror:
                    return place == RepoPlace.Repository
                        ? L.T("Im Zielordner liegt eine verschlüsselte Sicherung. Bitte einen anderen Ordner wählen – oder die Ablageart „Verschlüsselt“, um sie fortzusetzen.")
                        : null;
                default: throw new NotSupportedException(@"StoreMode " + mode);
            }
        }

        /// <summary>Das Kennwort des Auftrags: das vorgemerkte (PendingPassword), sonst das gespeicherte; null, wenn er keins hat
        /// (oder das gespeicherte nicht mehr lesbar ist). Lesefehler wie bei JobSecret.Read.</summary>
        public static string JobPassword(BackupJob job)
        {
            if (!string.IsNullOrEmpty(job.PendingPassword)) return job.PendingPassword;
            return JobSecret.Read(job.Id);
        }

        /// <summary>Welcher Kennwortschritt folgt auf den Verbindungstest? Leerer Ordner: ein neues Kennwort (Create), außer der
        /// Auftrag hat schon eins (None, das Ziel nutzt es mit); vorhandene verschlüsselte Sicherung: Connect. Fremder oder nicht
        /// erreichbarer Ordner: None (ModeBlocker hält den Assistenten dort schon an). Blocked statt Create und Connect, wenn
        /// der Auftrag (ohne das neue Ziel) schon ein verschlüsseltes Ziel hat, kein Kennwort vorgemerkt und keins lesbar ist,
        /// und dazu das abgelegte nicht entschlüsselbar ist (JobSecret.Lost) oder ganz fehlt, während ein verschlüsseltes Ziel
        /// schon eine Sicherung hat (HasBoundEncrypted): Ein neues oder ein anderes Kennwort überschriebe beim Speichern das der
        /// vorhandenen Ziele und sperrte sie aus. Ziele, die noch nie gelaufen sind, sperrt ein neues Kennwort nicht aus.</summary>
        public static SecretStep SecretNeeded(BackupJob job, RepoPlace place)
        {
            if ((place == RepoPlace.Empty || place == RepoPlace.Repository) && job.HasEncrypted
                && string.IsNullOrEmpty(job.PendingPassword) && JobSecret.Read(job.Id) == null
                && (JobSecret.Lost(job.Id) || HasBoundEncrypted(job)))
                return SecretStep.Blocked;
            switch (place)
            {
                case RepoPlace.Empty: return JobPassword(job) != null ? SecretStep.None : SecretStep.Create;
                case RepoPlace.Repository: return SecretStep.Connect;
                case RepoPlace.Foreign:
                case RepoPlace.Unreachable: return SecretStep.None;
                default: throw new NotSupportedException(@"RepoPlace " + place);
            }
        }

        /// <summary>
        /// „Vorhandene Sicherung verbinden“: Öffnet das Repository am Ziel t und liest seine Marken. Hat der Auftrag schon ein
        /// Kennwort (JobPassword), wird nur dieses versucht – eine Sicherung mit anderem Kennwort gehört nicht in diesen Auftrag;
        /// sonst das eingegebene (jedes, auch eines, das EntryError ablehnte). Erfolg: null, t.PendingRepoId gesetzt und – nur
        /// wenn der Auftrag noch keins hatte – job.PendingPassword = typedPassword. Sonst ein Text; dann ist nichts gesetzt.
        /// Schreibt nichts in den Datenordner und nichts ans Ziel. Ruft restic auf: nicht im Oberflächen-Thread.
        /// </summary>
        public static string ConnectCheck(BackupJob job, BackupTarget t, string typedPassword, Progress p, out List<string> tags)
        {
            tags = new List<string>();
            string busy = CloudBusy(t);
            if (busy != null) return busy;
            string own = JobPassword(job);
            string pw = own ?? typedPassword;
            if (string.IsNullOrEmpty(pw)) return L.T("Bitte das Kennwort der Sicherung eingeben.");
            string id;
            List<string> found;
            try
            {
                id = ResticRepo.Open(t, pw, p);
                found = ResticRepo.Tags(t, pw, p);
            }
            catch (ResticException ex)
            {
                if (ex.Problem == ResticProblem.WrongPassword)
                    return own != null
                        ? L.T("Diese Sicherung hat ein anderes Kennwort als der Auftrag. Bitte einen eigenen Auftrag für sie anlegen.")
                        : L.T("Das Kennwort passt nicht zu dieser Sicherung.");
                if (ex.Problem == ResticProblem.Cancelled) throw new OperationCanceledException();
                return ex.Message;
            }
            tags = found;
            t.PendingRepoId = id;
            if (own == null) job.PendingPassword = typedPassword;
            return null;
        }

        /// <summary>Text, wenn ein Cloud-Ziel jetzt nicht über die gemeinsame rclone-Konfiguration geöffnet werden darf: Ein Lauf
        /// hält die Sperre, und ein Token, das rclone beim Öffnen erneuert, könnte mit ihm kollidieren. Sonst null.</summary>
        public static string CloudBusy(BackupTarget t)
        {
            if (t == null || !t.IsCloud || !RunLock.IsHeld()) return null;
            return L.T("Eine Sicherung läuft. Cloud-Ziele lassen sich erst prüfen, wenn sie fertig ist oder abgebrochen wurde.");
        }

        /// <summary>Was liegt am Ziel (ResticRepo.Probe)? Für den Assistenten wie Test auf einer Kopie der rclone-Konfiguration:
        /// geht auch während einer Sicherung und schreibt nie in die gemeinsame rclone.conf. Nur Lesen.</summary>
        public static RepoPlace Probe(BackupTarget t, Progress p, out string message)
        {
            string msg = "";
            var place = WithRclone(t, rc => ResticRepo.Probe(new TargetFs(t, rc) { Progress = p ?? new Progress() }, out msg));
            message = msg;
            return place;
        }

        /// <summary>Der Auftrag für das Notfallblatt im Assistenten: eine Kopie von job mit dem neuen Ziel added (das noch nicht
        /// zum Auftrag gehört). Ziele ohne vorgemerkte Marke, für die es noch keinen Zustandsordner gibt (also auch keine
        /// gemerkte Bindung), bekommen in der Kopie die Marke des Auftrags – so liest das Blatt keine Bindung, deren Ordner es
        /// dafür erst anlegen müsste: Der Assistent schreibt nichts in den Datenordner.</summary>
        public static BackupJob SheetJob(BackupJob job, BackupTarget added)
        {
            var c = job.Clone();
            c.Targets.Add(new BackupTarget
            {
                Id = added.Id, Name = added.Name, Path = added.Path, Kind = added.Kind, Remote = added.Remote, Mode = added.Mode,
                PendingRepoId = added.PendingRepoId, PendingTag = added.PendingTag,
            });
            foreach (var t in c.Targets)
                if (string.IsNullOrEmpty(t.PendingTag) && !Directory.Exists(BackupPaths.TargetStatePath(c.Id, t.Id)))
                    t.PendingTag = ResticRepo.DefaultTag(c);
            return c;
        }

        /// <summary>Vorgabe für den Dateinamen des Notfallblatts: „Notfallblatt &lt;Auftragsname&gt;.html“, Zeichen, die in
        /// Dateinamen nicht gehen, durch „_“ ersetzt; ohne Namen „Notfallblatt.html“.</summary>
        public static string SheetFileName(string jobName)
        {
            string n = (jobName ?? "").Trim();
            foreach (char c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
            n = n.Trim().TrimEnd('.');
            return n.Length == 0 ? L.T("Notfallblatt") + @".html" : L.F("Notfallblatt {0}", n) + @".html";
        }

        /// <summary>Marke, unter der der Auftrag eine verbundene Sicherung fortsetzt: bei genau einer Marke im Repository diese,
        /// bei keiner die des Auftrags (ResticRepo.DefaultTag); bei mehreren null – dann fragt der Assistent.</summary>
        public static string ConnectTag(BackupJob job, List<string> tags)
        {
            if (tags == null || tags.Count == 0) return ResticRepo.DefaultTag(job);
            return tags.Count == 1 ? tags[0] : null;
        }

        // ---------- Verschlüsselt: Auftragsfenster ----------

        /// <summary>Text des Assistenten bei SecretStep.Blocked.</summary>
        public static string BlockedText
        {
            get { return L.T("Das Kennwort dieses Auftrags ist auf diesem Rechner nicht lesbar. Bitte zuerst im Auftragsfenster „Kennwort eingeben …“ wählen und das Kennwort vom Notfallblatt eintragen."); }
        }

        /// <summary>Die gemerkte Bindung des Ziels wie ResticRepo.ReadBinding, ohne einen Zustandsordner anzulegen: Gibt es
        /// keinen, hat das Ziel auch keine Bindung (null). Wirft wie ReadBinding (beschädigt, Lesefehler).</summary>
        public static RepoBinding StoredBinding(string jobId, string targetId)
        {
            if (!Directory.Exists(BackupPaths.TargetStatePath(jobId, targetId))) return null;
            return ResticRepo.ReadBinding(jobId, targetId);
        }

        /// <summary>Hat ein verschlüsseltes Ziel des Auftrags schon eine gemerkte Sicherung (StoredBinding)? Eine beschädigte
        /// Bindung zählt mit: Dort lag schon etwas. Legt keinen Zustandsordner an.</summary>
        public static bool HasBoundEncrypted(BackupJob job)
        {
            foreach (var t in job.Targets.Where(x => x.Mode == StoreMode.Encrypted))
            {
                try { if (StoredBinding(job.Id, t.Id) != null) return true; }
                catch (BindingDamagedException) { return true; }
            }
            return false;
        }

        /// <summary>Der Auftrag für ein Notfallblatt aus dem Auftragsfenster: eine Kopie von job; Ziele ohne vorgemerkte Marke
        /// und ohne Zustandsordner bekommen die Marke des Auftrags (wie SheetJob(job, added), ohne neues Ziel).</summary>
        public static BackupJob SheetJob(BackupJob job)
        {
            var c = job.Clone();
            foreach (var t in c.Targets)
                if (string.IsNullOrEmpty(t.PendingTag) && !Directory.Exists(BackupPaths.TargetStatePath(c.Id, t.Id)))
                    t.PendingTag = ResticRepo.DefaultTag(c);
            return c;
        }

        /// <summary>
        /// „Kennwort eingeben …“ (das Kennwort des Auftrags ist auf diesem Rechner nicht lesbar): Öffnet mit dem getippten
        /// Kennwort jedes verschlüsselte Ziel, das eine gemerkte Sicherung hat, und vergleicht deren Kennung. Passt es bei
        /// allen erreichbaren und ist mindestens eines erreichbar, wird es abgelegt (JobSecret.Write) und null geliefert; sonst
        /// ein Text, und nichts ist abgelegt – nie ein ungeprüftes Kennwort. Jedes Kennwort gilt (EntryError nicht: es ist das
        /// vorhandene vom Notfallblatt). Ruft restic auf: nicht im Oberflächen-Thread; Abbruch als OperationCanceledException.
        /// </summary>
        public static string EnterPassword(BackupJob job, string typed, Progress p)
        {
            if (string.IsNullOrEmpty(typed)) return L.T("Bitte das Kennwort eingeben.");
            if (p == null) p = new Progress();
            int verified = 0;
            foreach (var t in job.Targets.Where(x => x.Mode == StoreMode.Encrypted))
            {
                RepoBinding b;
                try { b = StoredBinding(job.Id, t.Id); }
                catch (BindingDamagedException ex) { return L.F("Ziel „{0}“: {1}", t.Name, ex.Message); }
                if (b == null) continue;   // noch nie gelaufen: keine Sicherung, gegen die sich prüfen ließe
                if (p.Cancel) throw new OperationCanceledException();
                string busy = CloudBusy(t);
                if (busy != null) return busy;
                p.Text = L.F("Prüfe das Ziel „{0}“ …", t.Name);
                string id;
                try { id = ResticRepo.Open(t, typed, p); }
                catch (ResticException ex)
                {
                    if (ex.Problem == ResticProblem.Cancelled) throw new OperationCanceledException();
                    if (ex.Problem == ResticProblem.WrongPassword) return L.F("Das Kennwort passt nicht zur Sicherung am Ziel „{0}“.", t.Name);
                    continue;   // nicht erreichbar (Laufwerk getrennt, keine Verbindung): zählt nicht
                }
                if (!string.Equals(id, b.RepoId, StringComparison.OrdinalIgnoreCase))
                    return L.F("Am Ziel „{0}“ liegt nicht die gemerkte Sicherung. Gespeichert wurde nichts.", t.Name);
                verified++;
            }
            if (verified == 0) return L.T("Das Kennwort ließ sich nicht prüfen: Keine Sicherung dieses Auftrags ist gerade erreichbar. Gespeichert wurde nichts.");
            JobSecret.Write(job.Id, typed);
            return null;
        }

        /// <summary>
        /// „Ort ändern …“ eines verschlüsselten Ziels (die Sicherung wurde umgezogen): null, wenn am neuen Ort newPlace (Kind,
        /// Remote, Path) ein Repository mit der Kennung liegt, die das Ziel gemerkt (oder beim Verbinden vorgemerkt) hat, und das
        /// Kennwort des Auftrags es öffnet – dann übernimmt t Ort, Art und Konto, und sein Notfallblatt gilt als unbestätigt (es
        /// nennt den alten Ort). Sonst ein Text, und t bleibt unverändert; ein anderer Ort ist ein neues Ziel. Nur Lesen am Ziel.
        /// Ruft restic auf: nicht im Oberflächen-Thread; Abbruch als OperationCanceledException.
        /// </summary>
        public static string MoveCheck(BackupJob job, BackupTarget t, BackupTarget newPlace, Progress p)
        {
            string refused = L.T("Dort liegt nicht diese Sicherung. Für einen anderen Ort bitte ein neues Ziel anlegen.");
            if (SameTarget(t, newPlace) && t.Kind == newPlace.Kind) return null;   // derselbe Ort: nichts zu ändern
            if (p == null) p = new Progress();
            string known = t.PendingRepoId;
            if (string.IsNullOrEmpty(known))
            {
                RepoBinding b;
                try { b = StoredBinding(job.Id, t.Id); }
                catch (BindingDamagedException ex) { return ex.Message; }
                if (b == null) return L.T("Dieses Ziel hat noch keine Sicherung. Für einen anderen Ort bitte das Ziel entfernen und neu anlegen.");
                known = b.RepoId;
            }
            string pw = JobPassword(job);
            if (pw == null) return L.T("Das Kennwort des Auftrags ist nicht lesbar.");
            var at = new BackupTarget { Id = t.Id, Name = t.Name, Kind = newPlace.Kind, Remote = newPlace.Remote ?? "", Path = newPlace.Path ?? "", Mode = StoreMode.Encrypted };
            string busy = CloudBusy(at);
            if (busy != null) return busy;
            string id;
            try { id = ResticRepo.Open(at, pw, p); }
            catch (ResticException ex)
            {
                if (ex.Problem == ResticProblem.Cancelled) throw new OperationCanceledException();
                if (ex.Problem == ResticProblem.WrongPassword || ex.Problem == ResticProblem.NoRepository) return refused;
                return ex.Message;
            }
            if (!string.Equals(id, known, StringComparison.OrdinalIgnoreCase)) return refused;
            t.Kind = at.Kind;
            t.Remote = at.Remote;
            t.Path = at.Path;
            t.SheetConfirmed = false;
            return null;
        }

        // ---------- Ordner beim Anbieter ----------

        /// <summary>Namen der Unterordner von rel (relativ zur Zielwurzel von t, '/' als Trenner), sortiert. Ein rclone-Aufruf;
        /// Fehler als TargetException, Abbruch über p.Cancel als OperationCanceledException.</summary>
        public static List<string> Folders(BackupTarget t, string rel, Progress p)
        {
            return WithRclone(t, rc => Folders(t, rel, p, rc));
        }

        static List<string> Folders(BackupTarget t, string rel, Progress p, Rclone rc)
        {
            var fs = new TargetFs(t, rc) { Progress = p ?? new Progress() };
            var l = new List<string>();
            foreach (var e in fs.List(rel, false).Values)
                if (e.IsDir && e.Rel.IndexOf('/') < 0) l.Add(e.Rel);
            l.Sort(StringComparer.CurrentCultureIgnoreCase);
            return l;
        }

        /// <summary>Legt den Ordner rel unterhalb der Zielwurzel von t an (samt fehlender übergeordneter).</summary>
        public static void MakeFolder(BackupTarget t, string rel, Progress p)
        {
            WithRclone(t, rc => { new TargetFs(t, rc) { Progress = p ?? new Progress() }.Mkdir(rel); return true; });
        }

        /// <summary>
        /// „Neuer Ordner …“ im Ordnerbaum: Liest zuerst die Unterordner von parent beim Anbieter. Gibt es name dort schon
        /// (ohne Groß-/Kleinschreibung, Umlaute gleich kodiert), wird nichts angelegt: existed = true, created ist der
        /// vorhandene Name. Sonst wird der Ordner angelegt und parent neu gelesen – die Liste zeigt dann den echten Stand beim
        /// Anbieter (fehlt der neue Ordner darin noch, wird er ergänzt). Liefert die Unterordner von parent, sortiert wie Folders.
        /// name muss FolderNameError bestanden haben. Fehler als TargetException, Abbruch als OperationCanceledException.
        /// </summary>
        public static List<string> NewFolder(BackupTarget t, string parent, string name, Progress p, out string created, out bool existed)
        {
            string n = (name ?? "").Trim();
            parent = parent ?? "";
            string made = null;
            bool had = false;
            var list = WithRclone(t, rc =>
            {
                var before = Folders(t, parent, p, rc);
                made = FindName(before, n);
                if (made != null) { had = true; return before; }
                new TargetFs(t, rc) { Progress = p ?? new Progress() }.Mkdir(parent.Length == 0 ? n : parent + "/" + n);
                var after = Folders(t, parent, p, rc);
                made = FindName(after, n);
                if (made == null)
                {
                    after.Add(n);
                    after.Sort(StringComparer.CurrentCultureIgnoreCase);
                    made = n;
                }
                return after;
            });
            created = made;
            existed = had;
            return list;
        }

        /// <summary>Der Name aus names, der name entspricht (ohne Groß-/Kleinschreibung, Umlaute gleich kodiert), oder null.</summary>
        public static string FindName(IEnumerable<string> names, string name)
        {
            string k = Rules.Key((name ?? "").Trim());
            if (names != null)
                foreach (string s in names)
                    if (s != null && Rules.Key(s) == k) return s;
            return null;
        }

        /// <summary>Höchstlänge eines neuen Ordnernamens beim Anbieter (Dropbox, OneDrive und Google Drive erlauben je 255 Zeichen).</summary>
        public const int MaxFolderName = 255;

        /// <summary>Fehlermeldung zu einem neuen Ordnernamen oder null, wenn er passt. Geprüft wird nach den Regeln des Audits
        /// (Rules.NameProblems): unzulässige Zeichen (" * : &lt; &gt; ? / \ |, Steuerzeichen), Punkt am Ende, von Windows
        /// reservierte Namen (CON, NUL, COM1 …) und von OneDrive blockierte Namen – so lässt sich der Ordner bei jedem Anbieter
        /// anlegen und später auf einen Windows-Rechner zurückholen. Dazu die Länge (MaxFolderName).</summary>
        public static string FolderNameError(string name)
        {
            string n = (name ?? "").Trim();
            if (n.Length == 0) return L.T("Bitte einen Namen eingeben.");
            if (n == "." || n == ".." || n.IndexOfAny(new[] { '/', '\\' }) >= 0) return L.T("Der Name darf weder / noch \\ enthalten und nicht . oder .. sein.");
            if (n.Length > MaxFolderName) return L.F("Der Name ist zu lang: {0} Zeichen, erlaubt sind höchstens {1}.", n.Length, MaxFolderName);
            var problems = new List<KeyValuePair<string, string>>();
            Rules.NameProblems(n, true, problems);
            foreach (var pr in problems)
            {
                if (pr.Key == "Umlaut-Kodierung (Mac/NFD)") continue;   // getippte Namen sind gleich kodiert; rclone legt sie richtig an
                string detail = string.IsNullOrEmpty(pr.Value) ? "" : " (" + L.T(pr.Value) + ")";
                return L.F("Dieser Name ist nicht zulässig: {0}", L.T(pr.Key) + detail);
            }
            return null;
        }

        // ---------- Antworten auf rclones Einrichtungsfragen ----------

        /// <summary>
        /// Antwort, die das Programm selbst gibt, oder null (= den Nutzer fragen): config_is_local → true (Anmeldung im
        /// Browser dieses Rechners); OneDrive config_type → onedrive; Google scope → drive (voller Zugriff: drive.file sähe
        /// nur Dateien, die über dieselbe Client-ID angelegt wurden – vorhandene Ordner nicht, nach einem Wechsel der
        /// Client-ID die eigene Sicherung nicht mehr); Google Team-Drive-Fragen → false; config_fs_advanced → false.
        /// Optionen, die rclone nur wegen der eigenen Client-ID fragt (Begin mit --all, Zustand „*all-set…“), bekommen ihre
        /// Vorgabe – außer client_id und client_secret, die nur der Aufrufer kennt (siehe Answer). Die Frage nach der
        /// gemeinsamen Client-ID bei Google (config_shared_client_id) beantwortet nie das Programm (R6).
        /// </summary>
        public static string AutoAnswer(TargetKind k, ConfigStep s)
        {
            if (s == null || s.Done || string.IsNullOrEmpty(s.Name)) return null;
            string n = s.Name;
            if (n == @"config_is_local") return @"true";
            if (n == @"config_type" && k == TargetKind.OneDrive) return @"onedrive";
            if (k == TargetKind.GoogleDrive && n == @"scope") return @"drive";
            if (k == TargetKind.GoogleDrive && n.IndexOf(@"team_drive", StringComparison.OrdinalIgnoreCase) >= 0 && HasExample(s, @"false")) return @"false";
            if (n == @"config_fs_advanced") return @"false";
            if (n == @"client_id" || n == @"client_secret" || n == @"config_shared_client_id") return null;
            if ((s.State ?? "").StartsWith(@"*all-set", StringComparison.Ordinal)) return s.Default ?? "";
            return null;
        }

        /// <summary>Wie AutoAnswer, nur beantwortet eine eigene Client-ID (clientId nicht leer) auch die Fragen client_id und
        /// client_secret. Das Geheimnis geht danach nur über RcloneConfig.Continue an rclone (Umgebung, nie Kommandozeile).</summary>
        public static string Answer(TargetKind k, ConfigStep s, string clientId, string clientSecret)
        {
            if (s != null && !s.Done && !string.IsNullOrWhiteSpace(clientId))
            {
                if (s.Name == @"client_id") return clientId.Trim();
                if (s.Name == @"client_secret") return (clientSecret ?? "").Trim();
            }
            return AutoAnswer(k, s);
        }

        static bool HasExample(ConfigStep s, string value)
        {
            foreach (var e in s.Examples) if (e.Key == value) return true;
            return false;
        }

        /// <summary>Startet rclone mit dieser Antwort die Anmeldung im Browser (und wartet, bis sie fertig ist)?</summary>
        public static bool OpensBrowser(ConfigStep s, string answer)
        {
            return s != null && s.Name == @"config_is_local" && answer == @"true";
        }

        /// <summary>Ist die Antwort auf diese Frage geheim (verdeckte Eingabe)?</summary>
        public static bool IsSecret(ConfigStep s)
        {
            if (s == null) return false;
            if (s.IsPassword) return true;
            string n = s.Name ?? "";
            foreach (var w in new[] { @"secret", @"password", @"token" })
                if (n.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        // ---------- Anmeldung ----------

        /// <summary>
        /// Beginnt die Anmeldung eines Kontos und liefert rclones erste Frage. Neues Konto (relogin false): Begin mit
        /// a.Remote und dem Typ der Art; mit eigener Client-ID als Preset client_id und mit --all, damit rclone das
        /// Geheimnis als Frage stellt (R8). „Neu anmelden“ (relogin true): Ist das Kennwort der Konfiguration verloren,
        /// wird sie einmal beiseitegelegt (ResetLost; danach ist es nicht mehr verloren). Fehlt das Remote in der
        /// Konfiguration, beginnt eine neue Einrichtung mit demselben Remote-Namen und derselben Art; sonst Reconnect.
        /// isNew: Das Remote entsteht neu – bei Abbruch oder Fehler RcloneConfig.Delete (R5); bei Reconnect nie.
        /// Ruft rclone auf: nicht im Oberflächen-Thread.
        /// </summary>
        public static ConfigStep StartLogin(Account a, bool relogin, string clientId, Progress p, out bool isNew)
        {
            isNew = false;
            string type = RcloneType(a.Kind);
            if (relogin)
            {
                if (RcloneConfig.PasswordLost()) RcloneConfig.ResetLost();
                var remotes = RcloneConfig.TryRemotes();
                if (remotes == null) return ConfigStep.Fail(L.T("Die rclone-Konfiguration ist nicht lesbar."));
                if (remotes.Contains(a.Remote, StringComparer.OrdinalIgnoreCase)) return RcloneConfig.Reconnect(a.Remote, p);
            }
            isNew = true;
            bool own = !string.IsNullOrWhiteSpace(clientId);
            var preset = own ? new Dictionary<string, string> { { @"client_id", clientId.Trim() } } : null;
            return RcloneConfig.Begin(a.Remote, type, preset, p, own);
        }

        /// <summary>rclone-Typ einer Cloud-Art.</summary>
        public static string RcloneType(TargetKind k)
        {
            switch (k)
            {
                case TargetKind.Dropbox: return @"dropbox";
                case TargetKind.OneDrive: return @"onedrive";
                case TargetKind.GoogleDrive: return @"drive";
                default: throw new ArgumentException("Kein Cloud-Ziel: " + k);
            }
        }

        public static bool IsCloud(TargetKind k)
        {
            return k == TargetKind.Dropbox || k == TargetKind.OneDrive || k == TargetKind.GoogleDrive;
        }

        /// <summary>Anzeigename einer Art: „Lokales Laufwerk oder Ordner“, „Netzlaufwerk“, „Dropbox“, „OneDrive“, „Google Drive“.</summary>
        public static string KindText(TargetKind k)
        {
            switch (k)
            {
                case TargetKind.Network: return L.T("Netzlaufwerk");
                case TargetKind.Dropbox: return "Dropbox";
                case TargetKind.OneDrive: return "OneDrive";
                case TargetKind.GoogleDrive: return "Google Drive";
                default: return L.T("Lokales Laufwerk oder Ordner");
            }
        }

        // ---------- Webadresse ----------

        /// <summary>Adresse für „Ziel öffnen“ im Browser: lokal/Netz null (Explorer); Dropbox der Ordner
        /// (https://www.dropbox.com/home/… je Pfadteil URL-kodiert); OneDrive und Google Drive die Startseite.</summary>
        public static string WebUrl(BackupTarget t)
        {
            if (t == null) return null;
            switch (t.Kind)
            {
                case TargetKind.Dropbox:
                    var sb = new StringBuilder(@"https://www.dropbox.com/home");
                    foreach (var seg in (t.Path ?? "").Replace('\\', '/').Split('/'))
                        if (seg.Length > 0) sb.Append('/').Append(Uri.EscapeDataString(seg));
                    return sb.ToString();
                case TargetKind.OneDrive: return @"https://onedrive.live.com/";
                case TargetKind.GoogleDrive: return @"https://drive.google.com/drive/my-drive";
                default: return null;
            }
        }

        // ---------- Namen und Konten ----------

        /// <summary>Vorschlag für den Namen eines neuen Kontos: der Anbieter, bei Bedarf mit Nummer („Dropbox“, „OneDrive 2“).</summary>
        public static string AccountName(TargetKind k, IEnumerable<Account> existing)
        {
            var taken = new List<string>();
            if (existing != null) foreach (var a in existing) taken.Add(a.Name);
            return UniqueName(KindText(k), taken);
        }

        /// <summary>Vorschlag für den Namen eines Ziels: Cloud der Kontoname, sonst der letzte Ordnername (bzw. „E:“ für ein
        /// Laufwerk); eindeutig gegenüber taken (ohne Groß-/Kleinschreibung).</summary>
        public static string SuggestName(BackupTarget t, string accountName, IEnumerable<string> taken)
        {
            string name;
            if (t.IsCloud) name = string.IsNullOrWhiteSpace(accountName) ? KindText(t.Kind) : accountName.Trim();
            else
            {
                string p = (t.Path ?? "").TrimEnd('\\', '/');
                int i = p.LastIndexOfAny(new[] { '\\', '/' });
                name = i >= 0 ? p.Substring(i + 1) : p;
                if (name.Length == 0) name = KindText(t.Kind);
            }
            return UniqueName(name, taken);
        }

        /// <summary>wanted, sonst „wanted 2“, „wanted 3“ … – der erste Name, der nicht in taken steht (ohne Groß-/Kleinschreibung).</summary>
        public static string UniqueName(string wanted, IEnumerable<string> taken)
        {
            var set = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
            if (taken != null) foreach (var s in taken) if (s != null) set.Add(s.Trim());
            if (!set.Contains(wanted)) return wanted;
            for (int n = 2; ; n++)
            {
                string c = wanted + " " + n;
                if (!set.Contains(c)) return c;
            }
        }

        /// <summary>Dieselbe Zieladresse? Lokal/Netz: Pfade über NetPath.ToUnc, ohne abschließenden Trenner; Cloud: gleiche
        /// Art, gleiches Remote, gleicher Ordner (ohne „/“ außen). Ohne Groß-/Kleinschreibung.</summary>
        public static bool SameTarget(BackupTarget a, BackupTarget b)
        {
            if (a == null || b == null || a.IsCloud != b.IsCloud) return false;
            if (a.IsCloud)
                return a.Kind == b.Kind && string.Equals(a.Remote ?? "", b.Remote ?? "", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(CloudDir(a.Path), CloudDir(b.Path), StringComparison.OrdinalIgnoreCase);
            return string.Equals(LocalDir(a.Path), LocalDir(b.Path), StringComparison.OrdinalIgnoreCase);
        }

        static string CloudDir(string p) { return (p ?? "").Replace('\\', '/').Trim('/'); }

        static string LocalDir(string p)
        {
            string s = NetPath.ToUnc((p ?? "").Trim().Replace('/', '\\'));
            return s.Length > 3 ? s.TrimEnd('\\') : s;
        }

        // ---------- Angaben im Assistenten ----------

        /// <summary>Lokaler oder Netzpfad, wie ein neues Ziel ihn speichert: vollständiger Pfad, Netzlaufwerk-Buchstabe als
        /// UNC-Pfad (NetPath.ToUnc), ohne abschließenden Trenner (außer „E:\“); null, wenn der Pfad unvollständig ist.
        /// kind: Netz bei UNC-Pfad oder Netzlaufwerk, sonst Lokal – die Art folgt dem Pfad.</summary>
        public static string LocalPlace(string typed, out TargetKind kind)
        {
            kind = TargetKind.Local;
            string p = (typed ?? "").Trim().Replace('/', '\\');
            if (p.Length == 0) return null;
            bool full;
            try { full = Path.IsPathFullyQualified(p); } catch (ArgumentException) { full = false; }
            if (!full) return null;
            p = NetPath.ToUnc(p);
            if (p.Length > 3) p = p.TrimEnd('\\');
            kind = NetPath.IsNetwork(p) ? TargetKind.Network : TargetKind.Local;
            return p;
        }

        /// <summary>Gehört ein Ziel mit derselben Adresse (SameTarget) schon zum Auftrag?</summary>
        public static bool InJob(BackupJob job, BackupTarget t)
        {
            if (job == null) return false;
            foreach (var x in job.Targets) if (SameTarget(x, t)) return true;
            return false;
        }

        /// <summary>Fehlermeldung zum Namen eines neuen Ziels (leer oder im Auftrag schon vergeben, ohne Groß-/Kleinschreibung)
        /// oder null.</summary>
        public static string TargetNameError(string name, BackupJob job)
        {
            string n = (name ?? "").Trim();
            if (n.Length == 0) return L.T("Bitte einen Namen eingeben.");
            if (job != null)
                foreach (var x in job.Targets)
                    if (string.Equals((x.Name ?? "").Trim(), n, StringComparison.CurrentCultureIgnoreCase)) return L.T("Diesen Namen hat schon ein anderes Ziel des Auftrags.");
            return null;
        }

        /// <summary>Ort eines Ziels für Anzeigen: lokal/Netz der Pfad; Cloud „Dropbox: /Ordner“, mit anderem Kontonamen
        /// „Dropbox (Konto): /Ordner“ – ohne Remote-Namen.</summary>
        public static string Where(BackupTarget t, string accountName)
        {
            if (!t.IsCloud) return t.Path ?? "";
            string prov = KindText(t.Kind);
            string acc = string.IsNullOrWhiteSpace(accountName) || accountName.Trim() == prov ? prov : prov + " (" + accountName.Trim() + ")";
            return acc + ": /" + CloudDir(t.Path);
        }

        /// <summary>Hinweis vor der Anmeldung (Dropbox, OneDrive mit der eingebauten Kennung): warum der Anbieter im Browser
        /// fragt, ob „rclone“ zugreifen darf.</summary>
        public static string RcloneHint(TargetKind k)
        {
            return L.F("Im Browser fragt {0}, ob „rclone“ auf Ihre Dateien zugreifen darf. rclone ist das Übertragungsprogramm, das CSS ArchiveManager für Cloud-Ziele mitbringt – die Freigabe gilt also diesem Programm. Die Anmeldedaten bleiben verschlüsselt auf diesem Rechner. Den Zugriff können Sie jederzeit in den Kontoeinstellungen von {0} widerrufen.", KindText(k));
        }

        /// <summary>Kurzanleitung für eine eigene Google-Client-ID (übersetzt), Zeilen mit CRLF.</summary>
        public static string GoogleGuide()
        {
            return L.T("Google: Die gemeinsame Client-ID von rclone wird 2026 eingestellt und ist gedrosselt. Mit einer eigenen Client-ID (einmalig, etwa 10 Minuten):") + "\r\n" +
                "1. " + L.T("In der Google Cloud Console ein Projekt anlegen.") + "\r\n" +
                "2. " + L.T("Die „Google Drive API“ aktivieren.") + "\r\n" +
                "3. " + L.T("Den OAuth-Zustimmungsbildschirm einrichten: Nutzertyp „Extern“.") + "\r\n" +
                "4. " + L.T("Den Status auf „In Produktion“ setzen – im Status „Testen“ laufen Anmeldungen nach 7 Tagen still ab.") + "\r\n" +
                "5. " + L.T("Unter „Anmeldedaten“ eine OAuth-Client-ID vom Typ „Desktop-App“ erstellen; Client-ID und Clientschlüssel (Client-Geheimnis) hier eintragen.");
        }

        /// <summary>Ausführliche englische Anleitung von rclone zur eigenen Google-Client-ID.</summary>
        public const string GoogleGuideUrl = @"https://rclone.org/drive/#making-your-own-client-id";

        /// <summary>
        /// „Abmelden“ eines Kontos: nur, wenn kein Ziel es nutzt (sonst InvalidOperationException, nichts geändert). Löscht das
        /// Remote samt Anmeldedaten (RcloneConfig.Delete) und dann den Eintrag in konten.json. Ist die Konfiguration nicht
        /// mehr lesbar (Kennwort verloren), ist auch die Anmeldung darin nicht nutzbar: dann nur der Eintrag. Ruft rclone auf.
        /// </summary>
        public static void SignOut(Account a, IEnumerable<BackupJob> jobs)
        {
            if (jobs == null) throw new ArgumentNullException(@"jobs");
            int n = UsedBy(a, jobs).Count;
            if (n > 0) throw new InvalidOperationException(L.F("„{0}“ wird von {1} Ziel(en) genutzt. Zum Abmelden erst diese Ziele aus ihren Aufträgen entfernen.", a.Name, n));
            if (!RcloneConfig.PasswordLost()) RcloneConfig.Delete(a.Remote);
            var list = AccountStore.Load();
            list.RemoveAll(x => string.Equals(x.Remote, a.Remote, StringComparison.OrdinalIgnoreCase));
            AccountStore.Save(list);
        }

        /// <summary>Ziele, die das Konto nutzen, über alle Aufträge: „Auftrag → Ziel“.</summary>
        public static List<string> UsedBy(Account a, IEnumerable<BackupJob> jobs)
        {
            var l = new List<string>();
            if (a == null || jobs == null) return l;
            foreach (var j in jobs)
                foreach (var t in j.Targets)
                    if (t.IsCloud && string.Equals(t.Remote, a.Remote, StringComparison.OrdinalIgnoreCase)) l.Add(j.Name + " → " + t.Name);
            return l;
        }
    }
}
