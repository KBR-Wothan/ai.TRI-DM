using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ToxArchiv
{
    /// <summary>
    /// Sicherungslauf in ein verschlüsseltes Ziel (Ablageart „verschlüsselt“): Alle Quellen des Auftrags gehen als ein Stand
    /// in das restic-Repository am Ziel, gekennzeichnet mit der Marke des Auftrags. Was gesichert wird, bestimmt wie bei den
    /// anderen Ablagearten BackupRunner.ScanSources (Ausschlüsse, Datenmüll, Nur-online-Platzhalter); restic bekommt die
    /// fertige Dateiliste (--files-from-raw, wörtlich). Zähler, Probelauf und „gelöscht“ kommen aus dem lokalen Stand
    /// (letzter.tsv.gz, ChangeSet.Diff), nicht aus der Ausgabe von restic.
    ///
    /// Am Ziel liegt nur das Repository: kein Protokoll, keine Verwaltungsdatei. Die Bindung des Ziels an sein Repository
    /// (Kennung und Marke) liegt im Datenordner (ResticRepo.ReadBinding); ein Repository wird nur in einem leeren Zielordner
    /// ohne gemerkte Kennung angelegt, sonst nie still neu. Das Kennwort geht nur über die Umgebung des Kindprozesses.
    ///
    /// Lokaler Zustand je Auftrag und Ziel: letzter.tsv.gz (wie bei den anderen Ablagearten), liste.bin (Dateiliste, nur
    /// während des Aufrufs), staende.txt (Anzahl und Zeit des letzten Stands, für die Anzeige ohne restic-Aufruf).
    /// </summary>
    internal static class ResticRunner
    {
        const string ListFile = "liste.bin", InfoFile = "staende.txt";
        // Erste Zeile von staende.txt (Format, Version) und Schlüssel der Zeilen
        const string InfoHeader = "#CSAM-STAENDE 1", CountKey = "anzahl=", LastKey = "letzter=";

        /// <summary>Nur für Tests: wird unmittelbar vor dem Sichern aufgerufen (Dateiliste geschrieben, restic noch nicht
        /// gestartet). Statisch wie BackupRunner.TestLister.</summary>
        internal static Action TestBeforeBackup;

        /// <summary>Nur für Tests: zusätzliche Argumente für "backup" (z. B. --limit-upload, damit ein Lauf lange genug dauert).</summary>
        internal static string[] TestBackupArgs;

        /// <summary>Was vor jedem Blick aufs Ziel feststehen muss: Notfallblatt bestätigt (sonst SheetMissing) und Kennwort des
        /// Auftrags lesbar (sonst PasswordMissing, als BackupRunner.RunStopped). Liefert das Kennwort. Ein Lesefehler der
        /// Kennwortdatei (gesperrt, Zugriff verweigert) geht als Ausnahme an den Aufrufer.</summary>
        internal static string Ready(BackupJob job, BackupTarget target)
        {
            if (!target.SheetConfirmed)
                throw new BackupRunner.RunStopped(RunResult.SheetMissing,
                    L.T("Das Notfallblatt dieses Ziels ist noch nicht bestätigt. Ohne bestätigtes Notfallblatt wird nicht verschlüsselt gesichert."));
            string pw = JobSecret.Read(job.Id);
            if (pw == null)
                throw new BackupRunner.RunStopped(RunResult.PasswordMissing, JobSecret.Lost(job.Id)
                    ? L.T("Das Kennwort der verschlüsselten Sicherung ist auf diesem Rechner nicht lesbar (anderer Benutzer oder Rechner). Bitte das Kennwort vom Notfallblatt neu eingeben.")
                    : L.T("Für diesen Auftrag ist kein Kennwort der verschlüsselten Sicherung gespeichert."));
            return pw;
        }

        static string WrongPasswordText { get { return L.T("Das gespeicherte Kennwort passt nicht zur verschlüsselten Sicherung am Ziel."); } }

        // Rückgabewert 11 beim Sichern, ebenso eine Sperre bei Unlock, Öffnen oder Schlüsseln
        static string InUseText { get { return L.T("Die Sicherung am Ziel wird gerade von einem anderen Programm oder Rechner benutzt. Bitte später erneut versuchen."); } }

        static string MismatchText { get { return L.T("Am Ziel fehlt die verschlüsselte Sicherung dieses Auftrags, oder dort liegt eine andere. Es wird keine neue angelegt."); } }

        static string SeveralTagsText { get { return L.T("Die verschlüsselte Sicherung am Ziel enthält Stände mehrerer Aufträge, und dieses Ziel hat sich nicht gemerkt, welche zu ihm gehören. Bitte das Ziel entfernen und die vorhandene Sicherung neu verbinden; dabei lässt sich wählen, welche Stände fortgesetzt werden."); } }

        /// <summary>Führt den Lauf aus, nachdem BackupRunner Quellnamen, Notfallblatt und Kennwort (Ready) und das Ziel (Check)
        /// geprüft und die Sperren geholt hat. Fehler werfen eine Ausnahme (BackupRunner.RunStopped, RunFailed …), die
        /// BackupRunner auswertet. restic erreicht das Ziel selbst (Probe öffnet einen eigenen Zugriff).</summary>
        internal static void Run(BackupJob job, BackupTarget target, string state, RunOptions o, Progress p, RunReport rep)
        {
            // 1. Notfallblatt und Kennwort
            string pw = Ready(job, target);

            // 2. Quellen lesen. Ein verschlüsselter Stand ist immer vollständig: Fehlt eine ganze Quelle, enthielte er sie nicht
            // – also gar nicht sichern. Nicht lesbare Unterordner bleiben Warnungen.
            string lastPath = Path.Combine(state, BackupRunner.LastFile);
            StateIndex last = BackupRunner.ReadLast(lastPath);
            var lastFiles = last != null ? last.Files : new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase);
            var sc = BackupRunner.ScanSources(job, lastFiles, p, rep.Warnings, false);
            foreach (var src in sc.Sources)
                if (!src.Readable || src.Unreadable.Contains(""))
                    throw new BackupRunner.RunFailed(L.F("Quelle nicht erreichbar: {0}. Ein verschlüsselter Stand muss vollständig sein – die Quelle wieder erreichbar machen oder in einen eigenen Auftrag legen.", src.Root));

            // 3. Vergleich mit dem lokalen Stand
            var cs = ChangeSet.Diff(sc.LastForDiff, sc.Now);

            // 4. Bindung an das Repository am Ziel; Zähler erst danach (ein Lauf, der am Ziel scheitert, meldet kein „neu: N“)
            bool created;
            string tag = Bind(job, target, pw, o.DryRun, p, rep, out created);
            BackupRunner.Count(cs, sc, rep);
            if (o.DryRun) BackupRunner.Plan(cs, rep);
            rep.Stamp = o.Now.ToString(BackupRunner.StampFormat, CultureInfo.InvariantCulture);

            // 5. Probelauf: nichts schreiben, auch letzter.tsv.gz nicht
            if (o.DryRun) return;
            if (p.Cancel) throw new OperationCanceledException();

            // 6. Eine Sperre eines hart beendeten Laufs räumt unlock ab, die eines lebenden restic bleibt. Vor dem Entfernen des
            // alten Schlüssels: "key remove" braucht eine exklusive Sperre und scheiterte sonst an der Sperre eines Abbruchs.
            p.Text = L.T("Prüfe die verschlüsselte Sicherung am Ziel …");
            Repo(() => ResticRepo.Unlock(target, pw, p));

            // 7. Schlüssel nach einem Kennwortwechsel entfernen
            if (!string.IsNullOrEmpty(target.OldKeyId)) RemoveOldKey(job, target, pw, p, rep);

            // 8. Sichern
            var sources = new Dictionary<string, BackupRunner.Source>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in sc.Sources) sources[s.Name] = s;
            var files = new List<string>();
            var byPath = new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            int online = 0;
            foreach (var n in sc.Now)
            {
                // Platzhalter: nicht lesen (das lüde ihn herunter), wie bei den anderen Ablagearten
                if (n.Online) { online++; continue; }
                string full = BackupRunner.Full(sources[BackupRunner.Prefix(n.Rel)].Root, BackupRunner.Strip(n.Rel));
                files.Add(full);
                byPath[full] = n;
                total += n.Size;
            }
            // Anders als Zeitreise und Spiegel behält ein Stand keine frühere Fassung: Was nur online liegt, fehlt im neuen Stand
            if (online > 0)
                rep.Warnings.Add(L.F("{0} Dateien sind nur online vorhanden und fehlen in diesem Stand. Ältere Stände enthalten sie weiter, soweit sie früher gesichert wurden.", online));
            var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool unmapped = false;
            if (files.Count == 0) rep.Warnings.Add(L.T("Keine Dateien zu sichern – es wurde kein Stand angelegt."));
            else
            {
                var r = Backup(target, pw, Path.Combine(state, ListFile), files, tag, o.Full, total, p);
                unmapped = Settle(r, target, byPath, failed, rep);
            }

            // 9. Lokaler Stand: was jetzt im Stand steht (ohne nicht lesbare Dateien – der nächste Lauf versucht sie erneut),
            // dazu die Platzhalter wie gelesen. Unveränderte Einträge behalten ihre Prüfsumme. Ließ sich nicht zuordnen, welche
            // Dateien fehlen, bleibt der bisherige lokale Stand: Der nächste Lauf meldet die Änderungen erneut.
            if (unmapped)
                rep.Warnings.Add(L.T("Einige Dateien konnten nicht gelesen werden; welche, ließ sich nicht zuordnen. Der nächste Lauf versucht es erneut."));
            else
            {
                var idx = new StateIndex { Stamp = rep.Stamp };
                foreach (var n in sc.Now)
                {
                    if (failed.Contains(n.Rel)) continue;
                    var lo = cs.LastOf(n.Rel);
                    bool same = !n.Online && lo != null && !lo.Online && string.Equals(lo.Rel, n.Rel, StringComparison.Ordinal)
                        && lo.Size == n.Size && lo.WriteTime == n.WriteTime;
                    idx.Files[n.Rel] = same ? lo : n;
                }
                BackupRunner.WriteLocalAtomic(lastPath, s => idx.Write(s));
            }

            // 10. Anzahl der Stände: lokal weitergezählt. snapshots --json wächst mit Dateien × Ständen (jeder Stand nennt alle
            // Dateien der Liste) – gefragt wird nur, wenn es keine lokale Zahl gibt und das Repository nicht eben angelegt wurde
            // (erster Lauf nach dem Verbinden mit einer vorhandenen Sicherung oder nach Verlust des Datenordners).
            if (!string.IsNullOrEmpty(rep.Snapshot)) Tally(job, target, pw, tag, state, created, p, rep);
        }

        static void Tally(BackupJob job, BackupTarget target, string pw, string tag, string state, bool created, Progress p, RunReport rep)
        {
            var prev = LastInfo(job.Id, target.Id);
            int count;
            if (prev != null) count = prev.Snapshots + 1;
            else if (created) count = 1;
            else
            {
                try { count = Math.Max(1, ResticRepo.Info(target, pw, tag, p).Snapshots); }
                catch (ResticException ex)
                {
                    count = 1;
                    rep.Warnings.Add(L.F("Die Anzahl der Stände am Ziel ist nicht abrufbar: {0}", ex.Message));
                }
            }
            rep.Snapshots = count;
            try { WriteInfo(state, new RepoInfo { Snapshots = count, Last = DateTime.Now }); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                rep.Warnings.Add(L.F("Die Anzahl der Stände ließ sich nicht speichern: {0}", ex.Message));
            }
        }

        // Kennung und Marke des Repositorys am Ziel prüfen bzw. festlegen; liefert die Marke der Stände dieses Auftrags.
        // created: dieser Lauf hat das Repository angelegt.
        static string Bind(BackupJob job, BackupTarget target, string pw, bool dryRun, Progress p, RunReport rep, out bool created)
        {
            created = false;
            RepoBinding b;
            // beschädigt ist nicht „keine Bindung“: das legte sonst still ein neues Repository an
            try { b = ResticRepo.ReadBinding(job.Id, target.Id); }
            catch (BindingDamagedException ex) { throw new BackupRunner.RunStopped(RunResult.RepoMismatch, ex.Message); }

            p.Text = L.T("Prüfe die verschlüsselte Sicherung am Ziel …");
            string message;
            var place = ResticRepo.Probe(target, p, out message);
            if (p.Cancel) throw new OperationCanceledException();
            if (place == RepoPlace.Unreachable) throw new BackupRunner.RunFailed(message, RcloneProblem.Unreachable);

            if (b != null)
            {
                // gemerkte Kennung: genau dieses Repository, sonst nichts anfassen
                if (place != RepoPlace.Repository) throw new BackupRunner.RunStopped(RunResult.RepoMismatch, MismatchText);
                string id = Repo(() => ResticRepo.Open(target, pw, p));
                if (!string.Equals(id, b.RepoId, StringComparison.OrdinalIgnoreCase)) throw new BackupRunner.RunStopped(RunResult.RepoMismatch, MismatchText);
                return b.Tag;
            }

            switch (place)
            {
                case RepoPlace.Empty:
                    {
                        // leerer Zielordner, keine gemerkte Kennung: anlegen (im Probelauf nicht)
                        string tag = ResticRepo.DefaultTag(job);
                        if (!dryRun)
                        {
                            p.Text = L.T("Lege die verschlüsselte Sicherung am Ziel an …");
                            string warning = null;
                            string id = Repo(() => ResticRepo.Init(target, pw, p, out warning));
                            if (warning != null) rep.Warnings.Add(warning);
                            created = true;
                            ResticRepo.WriteBinding(job.Id, target.Id, new RepoBinding { RepoId = id, Tag = tag });
                        }
                        return tag;
                    }
                case RepoPlace.Repository:
                    {
                        // Repository ohne gemerkte Kennung: ein erster Lauf brach nach dem Anlegen ab, oder die gemerkte Bindung
                        // ging verloren. Öffnet das Kennwort des Auftrags es, gehört es zu ihm; fortgesetzt wird unter der Marke,
                        // die dort steht (wie beim Verbinden: TargetSetup.ConnectTag). Mehrere Marken: nicht raten.
                        string id = Repo(() => ResticRepo.Open(target, pw, p));
                        string tag = TargetSetup.ConnectTag(job, Repo(() => ResticRepo.Tags(target, pw, p)));
                        if (tag == null) throw new BackupRunner.RunStopped(RunResult.RepoMismatch, SeveralTagsText);
                        if (!dryRun) ResticRepo.WriteBinding(job.Id, target.Id, new RepoBinding { RepoId = id, Tag = tag });
                        return tag;
                    }
                case RepoPlace.Foreign: throw new BackupRunner.RunFailed(message);
                default: throw new NotSupportedException("RepoPlace " + place);
            }
        }

        // Entfernt den Schlüssel des alten Kennworts und leert OldKeyId im gespeicherten Auftrag (laden, ändern, speichern –
        // nie das übergebene Objekt speichern). Scheitert eins davon, bleibt OldKeyId und der nächste Lauf versucht es erneut.
        // Gibt es den Schlüssel im Repository schon nicht mehr (z. B. entfernt, aber das Speichern scheiterte), gilt das als
        // erledigt.
        static void RemoveOldKey(BackupJob job, BackupTarget target, string pw, Progress p, RunReport rep)
        {
            string old = target.OldKeyId;
            p.Text = L.T("Entferne den Schlüssel des alten Kennworts …");
            try { ResticRepo.RemoveKey(target, pw, old, p); }
            catch (ResticException ex)
            {
                if (ex.Problem == ResticProblem.Cancelled) throw new OperationCanceledException();
                bool gone;
                try { gone = !ResticRepo.HasKey(target, pw, old, p); }
                catch (ResticException ex2)
                {
                    if (ex2.Problem == ResticProblem.Cancelled) throw new OperationCanceledException();
                    gone = false;
                }
                if (!gone)
                {
                    rep.Warnings.Add(L.F("Der Schlüssel des alten Kennworts wurde nicht entfernt, der nächste Lauf versucht es erneut: {0}", ex.Message));
                    return;
                }
            }
            try
            {
                var jobs = JobStore.Load();
                var j = jobs.Find(x => string.Equals(x.Id, job.Id, StringComparison.OrdinalIgnoreCase));
                var t = j == null ? null : j.Targets.Find(x => string.Equals(x.Id, target.Id, StringComparison.OrdinalIgnoreCase));
                if (t != null && t.OldKeyId == old)
                {
                    t.OldKeyId = "";
                    JobStore.Save(jobs);
                }
                target.OldKeyId = "";
            }
            catch (Exception ex)
            {
                rep.Warnings.Add(L.F("Der Schlüssel des alten Kennworts ist entfernt, der Auftrag ließ sich aber nicht speichern: {0}", ex.Message));
            }
        }

        // restic backup mit der Dateiliste (absolute Pfade, NUL-getrennt, UTF-8 ohne BOM); die Liste wird danach gelöscht.
        // --group-by host,tags: Grundlage (parent) ist der letzte Stand dieses Auftrags auf diesem Rechner. Die Vorgabe
        // host,paths fände keinen, sobald sich die Liste ändert, und läse dann jede Datei neu.
        static ResticResult Backup(BackupTarget target, string pw, string listPath, List<string> files, string tag, bool full, long total, Progress p)
        {
            try
            {
                var sb = new StringBuilder();
                foreach (var f in files) sb.Append(f).Append('\0');
                File.WriteAllBytes(listPath, new UTF8Encoding(false).GetBytes(sb.ToString()));
                var hook = TestBeforeBackup;
                if (hook != null) hook();
                var args = new List<string> { "backup", "--files-from-raw", listPath, "--tag", tag, "--group-by", "host,tags" };
                if (full) args.Add("--force");
                var extra = TestBackupArgs;
                if (extra != null) args.AddRange(extra);
                p.Text = L.T("Verschlüssele und übertrage Dateien …");
                p.BeginAmounts(total);
                p.BeginCall(total, false);
                var r = ResticRepo.New(target, pw).Run(args, p);
                p.EndCall();
                p.EndAmounts(L.T("Schreibe Stand …"));
                return r;
            }
            finally { try { File.Delete(listPath); } catch (Exception) { /* der nächste Lauf überschreibt sie */ } }
        }

        // Rückgabewert des Sicherns auswerten: 0 fertig, 3 Stand mit Warnungen je nicht lesbarer Datei (failed: deren Rel),
        // sonst Ausnahme. Nach 0 oder 3: Stand und Datenmenge in den Bericht. Rückgabe true: Rückgabewert 3, aber nicht jede
        // fehlende Datei ließ sich einem Eintrag der Liste zuordnen (oder restic nannte keine).
        static bool Settle(ResticResult r, BackupTarget target, Dictionary<string, IndexEntry> byPath, HashSet<string> failed, RunReport rep)
        {
            bool unmapped = false;
            switch (r.ExitCode)
            {
                case 0: break;
                case 3:
                    foreach (var path in r.FailedPaths)
                    {
                        IndexEntry n;
                        if (byPath.TryGetValue(path, out n)) failed.Add(n.Rel);
                        else unmapped = true;
                        string rel = n != null ? n.Rel : path;
                        rep.Warnings.Add(BackupRunner.OddPath(path)
                            ? L.F("Datei nicht gesichert – restic kann Namen mit Leerzeichen oder Punkt am Ende nicht lesen: {0}", rel)
                            : L.F("Datei nicht gesichert: {0}", rel));
                    }
                    if (r.FailedPaths.Count == 0) unmapped = true;
                    break;
                case -1: throw new OperationCanceledException();
                case -2: throw new BackupRunner.RunFailed(ResticErrors.Text(ResticProblem.NotStarted) + " " + ResticErrors.Detail(r));
                case 12: throw new BackupRunner.RunStopped(RunResult.PasswordMissing, WrongPasswordText);
                case 11: throw new BackupRunner.RunFailed(InUseText);
                default:
                    {
                        var transport = ResticErrors.Transport(r);
                        if (transport != RcloneProblem.None)
                            throw new BackupRunner.RunFailed(RcloneErrors.Text(transport, target.Kind) + " " + ResticErrors.Detail(r), transport);
                        throw new BackupRunner.RunFailed(L.F("restic meldet einen Fehler ({0}): {1}", r.ExitCode, ResticErrors.Detail(r)));
                    }
            }
            rep.Snapshot = r.SnapshotId ?? "";
            rep.Bytes = r.DataAdded;
            return unmapped;
        }

        // Ein Aufruf über ResticRepo; dessen Fehler werden zu Ergebnissen des Laufs
        static T Repo<T>(Func<T> f)
        {
            try { return f(); }
            catch (ResticException ex) { throw Stop(ex); }
        }

        static void Repo(Action f)
        {
            try { f(); }
            catch (ResticException ex) { throw Stop(ex); }
        }

        static Exception Stop(ResticException ex)
        {
            switch (ex.Problem)
            {
                case ResticProblem.Cancelled: return new OperationCanceledException();
                case ResticProblem.WrongPassword: return new BackupRunner.RunStopped(RunResult.PasswordMissing, WrongPasswordText);
                case ResticProblem.NoRepository: return new BackupRunner.RunStopped(RunResult.RepoMismatch, MismatchText);
                case ResticProblem.Locked: return new BackupRunner.RunFailed(InUseText);
                default: return new BackupRunner.RunFailed(ex.Message, ex.Transport);
            }
        }

        // ---------- staende.txt ----------

        /// <summary>Anzahl und Zeit des letzten Stands, wie sie der letzte erfolgreiche Lauf vorfand (ohne restic-Aufruf); null,
        /// wenn es noch keinen gab oder die Datei nicht lesbar ist.</summary>
        internal static RepoInfo LastInfo(string jobId, string targetId)
        {
            string f = Path.Combine(BackupPaths.TargetStatePath(jobId, targetId), InfoFile);
            string[] lines;
            try { lines = File.ReadAllLines(f, Encoding.UTF8); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return null; }
            if (lines.Length < 3 || lines[0] != InfoHeader || !lines[1].StartsWith(CountKey, StringComparison.Ordinal)
                || !lines[2].StartsWith(LastKey, StringComparison.Ordinal)) return null;
            var info = new RepoInfo();
            if (!int.TryParse(lines[1].Substring(CountKey.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out info.Snapshots)) return null;
            string t = lines[2].Substring(LastKey.Length);
            DateTime dt;
            if (t.Length > 0 && DateTime.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out dt)) info.Last = dt;
            return info;
        }

        static void WriteInfo(string state, RepoInfo info)
        {
            string text = InfoHeader + "\n" + CountKey + info.Snapshots.ToString(CultureInfo.InvariantCulture) + "\n"
                + LastKey + (info.Last.HasValue ? info.Last.Value.ToString("o", CultureInfo.InvariantCulture) : "") + "\n";
            BackupRunner.WriteLocalAtomic(Path.Combine(state, InfoFile), s => { var b = new UTF8Encoding(false).GetBytes(text); s.Write(b, 0, b.Length); });
        }
    }
}
