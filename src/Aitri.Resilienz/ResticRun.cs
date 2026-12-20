using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace Aitri.Resilienz
{
    /// <summary>
    /// Sicherungslauf in ein verschlüsseltes Ziel (Ablageart „verschlüsselt“, übernommen aus ArchiveManager v1.9.0): Alle Quellen des Jobs gehen
    /// als ein Stand in das restic-Repository am Ziel, gekennzeichnet mit der Marke des Jobs. Was gesichert wird, bestimmt wie bei den anderen
    /// Ablagearten BackupRunner.ScanSources (Ausschlüsse, Datenmüll, Nur-online-Platzhalter); restic bekommt die fertige Dateiliste
    /// (--files-from-raw, wörtlich). Zähler, Probelauf und „gelöscht“ kommen aus dem lokalen Stand (letzter.tsv.gz, ChangeSet.Diff), nicht aus
    /// der Ausgabe von restic.
    /// <para>Am Ziel liegt nur das Repository: kein Protokoll, keine Verwaltungsdatei. Die Bindung des Ziels an sein Repository (Kennung und
    /// Marke) liegt im lokalen Stand (ResticRepo.ReadBinding); ein Repository wird nur in einem leeren Zielordner ohne gemerkte Kennung angelegt,
    /// nie still neu – und (F1) nur von einem Lauf, der einen Zielordner übernehmen darf (<see cref="RunOptions.MayClaim"/>, ein Lauf von Hand).
    /// Das Kennwort kommt vom Aufrufer (<see cref="RunOptions.Password"/>) und geht nur über die Umgebung an den Kindprozess.</para>
    /// <para>Lokaler Zustand je Job und Ziel: letzter.tsv.gz (wie bei den anderen Ablagearten), liste.bin (Dateiliste, nur während des
    /// Aufrufs), staende.txt (Anzahl und Zeit des letzten Stands, für die Anzeige ohne restic-Aufruf), alter-schluessel.txt (Schlüssel, die
    /// nach einem Kennwortwechsel noch zu entfernen sind; der nächste gelungene Lauf entfernt sie).</para>
    /// </summary>
    public static class ResticRunner
    {
        const string ListFile = @"liste.bin", InfoFile = @"staende.txt";

        /// <summary>Im lokalen Stand des Ziels: Kennungen von Schlüsseln, die nach einem Kennwortwechsel noch aus dem Repository zu entfernen
        /// sind, eine je Zeile (Kennwortwechsel schreibt sie, der nächste gelungene Lauf entfernt die Schlüssel und die Datei).</summary>
        public const string OldKeyFile = @"alter-schluessel.txt";

        // Erste Zeile von staende.txt (Format, Version) und Schlüssel der Zeilen (wie v1.9.0: eine Datei des ArchiveManagers bleibt lesbar)
        const string InfoHeader = @"#CSAM-STAENDE 1", CountKey = @"anzahl=", LastKey = @"letzter=";

        /// <summary>Nur für Tests: wird unmittelbar vor dem Sichern aufgerufen (Dateiliste geschrieben, restic noch nicht gestartet). Statisch:
        /// Tests, die ihn setzen, gehören zur Sammlung „BackupPaths“.</summary>
        internal static Action TestBeforeBackup;

        /// <summary>Nur für Tests: zusätzliche Argumente für "backup" (z. B. --limit-upload, damit ein Lauf lange genug dauert).</summary>
        internal static string[] TestBackupArgs;

        /// <summary>
        /// Wie oft und in welchem Abstand das Sichern erneut versucht wird, wenn die Sicherung am Ziel gesperrt ist (Rückgabewert 11). Unter
        /// Windows räumt "restic unlock" die Sperre eines eben beendeten (abgebrochenen) restic erst ab, wenn kein Handle mehr auf diesen Prozess
        /// offen ist – kurz nach einem Abbruch also noch nicht. Tests: kürzer.
        /// </summary>
        internal static int LockRetries = 3;
        internal static TimeSpan LockRetryWait = TimeSpan.FromSeconds(2);

        /// <summary>Text für „Kennwort passt nicht“ (restic öffnet die Sicherung mit dem gespeicherten Kennwort nicht).</summary>
        internal static string WrongPasswordText => L.T("Das gespeicherte Kennwort passt nicht zur verschlüsselten Sicherung am Ziel. Im Fenster „Daten sichern“ mit „Kennwort eingeben …“ das Kennwort vom Notfallblatt eingeben.");

        /// <summary>Text für „Kennwort fehlt“ (auf diesem Rechner nicht abgelegt).</summary>
        public static string PasswordMissingText => L.T("Das Kennwort des Jobs fehlt auf diesem Rechner. Im Fenster „Daten sichern“ mit „Kennwort eingeben …“ das Kennwort vom Notfallblatt eingeben.");

        /// <summary>Text für „Kennwort nicht lesbar“ (abgelegt, aber nicht zu entschlüsseln: anderer Benutzer oder Rechner) – kein „fehlt“.</summary>
        public static string PasswordUnreadableText => L.T("Das Kennwort des Jobs ist auf diesem Rechner nicht lesbar (anderer Benutzer oder Rechner). Im Fenster „Daten sichern“ mit „Kennwort eingeben …“ das Kennwort vom Notfallblatt eingeben.");

        // Rückgabewert 11 beim Sichern, ebenso eine Sperre bei Unlock, Öffnen oder Schlüsseln
        static string LockedText => ResticErrors.Text(ResticProblem.Locked) + " " + L.T("Bitte in einer Minute erneut versuchen.");

        // Schlussprüfung A-M5: restic meldet „kein Platz“, das Ziel hat aber genug – voll ist ein Laufwerk dieses Rechners
        internal static string LocalDiskFullText => L.T("Auf einem Laufwerk dieses Rechners ist kein Platz mehr frei (z. B. für den Zwischenspeicher von restic oder den lokalen Stand); am Ziel ist genug Platz. Bitte auf dem Systemlaufwerk Platz schaffen und erneut sichern.");

        static string MismatchText => L.T("Am Ziel fehlt die verschlüsselte Sicherung dieses Jobs, oder dort liegt eine andere. Es wird keine neue angelegt.");

        static string SeveralTagsText => L.T("Die verschlüsselte Sicherung am Ziel enthält Stände mehrerer Jobs, und dieses Ziel hat sich nicht gemerkt, welche zu ihm gehören. Bitte das Ziel entfernen und die vorhandene Sicherung neu verbinden; dabei lässt sich wählen, welche Stände fortgesetzt werden.");

        /// <summary>
        /// Führt den Lauf aus, nachdem BackupRunner Quellnamen, Kennwort und das Ziel (Check) geprüft und die Sperren geholt hat. Fehler werfen
        /// eine Ausnahme (BackupRunner.RunStopped, RunFailed, NotClaimed …), die BackupRunner auswertet. restic erreicht das Ziel selbst.
        /// </summary>
        internal static void Run(BackupJob job, BackupTarget target, string state, RunOptions o, Progress p, RunReport rep)
        {
            // 1. Kennwort (der Aufrufer hat es gelesen; ohne läuft nichts)
            string pw = o.Password;
            if (string.IsNullOrEmpty(pw)) throw new BackupRunner.RunStopped(BackupResult.PasswordMissing, PasswordMissingText);

            // 2. Quellen lesen. Ein verschlüsselter Stand ist immer vollständig: Fehlt eine ganze Quelle, enthielte er sie nicht – also gar
            // nicht sichern. Nicht lesbare Unterordner bleiben Warnungen.
            string lastPath = Path.Combine(state, BackupRunner.LastFile);
            StateIndex last = BackupRunner.ReadLast(lastPath);
            var lastFiles = last != null ? last.Files : new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase);
            var sc = BackupRunner.ScanSources(job, lastFiles, p, rep.Warnings, false);
            foreach (var src in sc.Sources)
                if (!src.Readable || src.Unreadable.Contains(""))
                    throw new BackupRunner.RunFailed(L.F("Quelle nicht erreichbar: {0}. Ein verschlüsselter Stand muss vollständig sein – die Quelle wieder erreichbar machen oder in einen eigenen Job legen.", src.Root));

            // 3. Vergleich mit dem lokalen Stand
            var cs = ChangeSet.Diff(sc.LastForDiff, sc.Now);

            // 4. Bindung an das Repository am Ziel; Zähler erst danach (ein Lauf, der am Ziel scheitert, meldet kein „neu: N“)
            bool created;
            string tag = Bind(job, target, pw, o, p, rep, out created);
            BackupRunner.Count(cs, sc, rep);
            if (o.DryRun) BackupRunner.Plan(cs, rep);
            rep.Stamp = o.Now.ToString(BackupRunner.StampFormat, CultureInfo.InvariantCulture);

            // 5. Probelauf: nichts schreiben, auch letzter.tsv.gz nicht
            if (o.DryRun) return;
            if (p.Cancel) throw new OperationCanceledException();

            // 6. Eine Sperre eines hart beendeten Laufs räumt unlock ab, die eines lebenden restic bleibt
            p.Text = L.T("Prüfe die verschlüsselte Sicherung am Ziel …");
            Repo(() => ResticRepo.Unlock(target, pw, p));

            // 7. Sichern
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

            // 8. Lokaler Stand: was jetzt im Stand steht (ohne nicht lesbare Dateien – der nächste Lauf versucht sie erneut), dazu die
            // Platzhalter wie gelesen. Unveränderte Einträge behalten ihre Prüfsumme. Ließ sich nicht zuordnen, welche Dateien fehlen, bleibt der
            // bisherige lokale Stand: Der nächste Lauf meldet die Änderungen erneut.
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

            // 9. Anzahl der Stände: lokal weitergezählt (snapshots --json wächst mit Dateien × Ständen) – gefragt wird nur, wenn es keine
            // lokale Zahl gibt und das Repository nicht eben angelegt wurde
            if (!string.IsNullOrEmpty(rep.Snapshot)) Tally(job, target, pw, tag, state, created, p, rep);

            // 10. Nach einem Kennwortwechsel übrig gebliebene Schlüssel entfernen – erst nach dem gelungenen Sichern
            RemoveOldKeys(target, pw, state, p, rep);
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
                    if (ex.Problem == ResticProblem.Cancelled) throw new OperationCanceledException();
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

        // Kennung und Marke des Repositorys am Ziel prüfen bzw. festlegen; liefert die Marke der Stände dieses Jobs. created: dieser Lauf hat
        // das Repository angelegt.
        static string Bind(BackupJob job, BackupTarget target, string pw, RunOptions o, Progress p, RunReport rep, out bool created)
        {
            created = false;
            RepoBinding b;
            // beschädigt ist nicht „keine Bindung“: das legte sonst still ein neues Repository an
            try { b = ResticRepo.ReadBinding(job.Id, target.Id); }
            catch (BindingDamagedException ex) { throw new BackupRunner.RunStopped(BackupResult.RepoMismatch, ex.Message); }

            p.Text = L.T("Prüfe die verschlüsselte Sicherung am Ziel …");
            string message;
            var place = ResticRepo.Probe(target, p, out message);
            if (p.Cancel) throw new OperationCanceledException();
            if (place == RepoPlace.Unreachable) throw new BackupRunner.RunFailed(message, RcloneProblem.Unreachable);

            if (b != null)
            {
                // gemerkte Kennung: genau dieses Repository, sonst nichts anfassen
                if (place != RepoPlace.Repository) throw new BackupRunner.RunStopped(BackupResult.RepoMismatch, MismatchText);
                string id = Repo(() => ResticRepo.Open(target, pw, p));
                if (!string.Equals(id, b.RepoId, StringComparison.OrdinalIgnoreCase)) throw new BackupRunner.RunStopped(BackupResult.RepoMismatch, MismatchText);
                return b.Tag;
            }

            // F1: ohne gemerkte Bindung übernimmt (anlegen oder fortsetzen) nur ein Lauf, der das darf – ein Lauf ohne Fenster nie, so landet
            // nichts auf einem fremden Laufwerk mit demselben Buchstaben. Ein Probelauf schreibt nichts und darf immer.
            if (!o.DryRun && !o.MayClaim && (place == RepoPlace.Empty || place == RepoPlace.Repository))
                throw new BackupRunner.NotClaimed(L.T("Das Ziel ist noch nicht eingerichtet oder nicht wiedererkannt – ein Lauf ohne Fenster legt dort keine Sicherung an."));

            switch (place)
            {
                case RepoPlace.Empty:
                    {
                        // leerer Zielordner, keine gemerkte Kennung: anlegen (im Probelauf nicht)
                        string tag = ResticRepo.DefaultTag(job);
                        if (!o.DryRun)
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
                        // Repository ohne gemerkte Kennung: ein erster Lauf brach nach dem Anlegen ab, oder die gemerkte Bindung ging verloren.
                        // Öffnet das Kennwort des Jobs es, gehört es zu ihm; fortgesetzt wird unter der Marke, die dort steht. Mehrere Marken:
                        // nicht raten.
                        string id = Repo(() => ResticRepo.Open(target, pw, p));
                        string tag = ConnectTag(job, Repo(() => ResticRepo.Tags(target, pw, p)));
                        if (tag == null) throw new BackupRunner.RunStopped(BackupResult.RepoMismatch, SeveralTagsText);
                        if (!o.DryRun) ResticRepo.WriteBinding(job.Id, target.Id, new RepoBinding { RepoId = id, Tag = tag });
                        return tag;
                    }
                case RepoPlace.Foreign: throw new BackupRunner.RunFailed(message);
                default: throw new NotSupportedException(@"RepoPlace " + place);
            }
        }

        /// <summary>Die Marke, unter der ein Job eine vorhandene Sicherung fortsetzt: keine Stände – seine eigene
        /// (<see cref="ResticRepo.DefaultTag"/>); genau eine Marke – diese; mehrere – null (nicht raten).</summary>
        internal static string ConnectTag(BackupJob job, List<string> tags)
        {
            if (tags == null || tags.Count == 0) return ResticRepo.DefaultTag(job);
            return tags.Count == 1 ? tags[0] : null;
        }

        // Schlüssel aus alter-schluessel.txt entfernen (nach einem Kennwortwechsel übrig geblieben). Gibt es einen schon nicht mehr, gilt er als
        // erledigt. Was nicht gelingt, bleibt in der Datei (Warnung); der nächste Lauf versucht es erneut.
        static void RemoveOldKeys(BackupTarget target, string pw, string state, Progress p, RunReport rep)
        {
            string file = Path.Combine(state, OldKeyFile);
            List<string> keys;
            try { keys = ReadOldKeys(file); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                rep.Warnings.Add(L.F("Der Schlüssel des alten Kennworts wurde nicht entfernt, der nächste Lauf versucht es erneut: {0}", ex.Message));
                return;
            }
            if (keys.Count == 0) return;
            p.Text = L.T("Entferne den Schlüssel des alten Kennworts …");
            var left = new List<string>();
            foreach (string old in keys)
            {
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
                        left.Add(old);
                        rep.Warnings.Add(L.F("Der Schlüssel des alten Kennworts wurde nicht entfernt, der nächste Lauf versucht es erneut: {0}", ex.Message));
                    }
                }
            }
            try
            {
                if (left.Count == 0) File.Delete(file);
                else BackupRunner.WriteLocalAtomic(file, s => { var b = new UTF8Encoding(false).GetBytes(string.Join("\n", left) + "\n"); s.Write(b, 0, b.Length); });
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                rep.Warnings.Add(L.F("Der Schlüssel des alten Kennworts ist entfernt, der lokale Stand ließ sich aber nicht anpassen: {0}", ex.Message));
            }
        }

        /// <summary>Die Kennungen in alter-schluessel.txt (leere Zeilen übersprungen); fehlt die Datei: keine.</summary>
        internal static List<string> ReadOldKeys(string file)
        {
            var l = new List<string>();
            string text;
            try { text = File.ReadAllText(file, Encoding.UTF8); }
            catch (FileNotFoundException) { return l; }
            catch (DirectoryNotFoundException) { return l; }
            foreach (string line in text.Split('\n'))
            {
                string k = line.Trim();
                if (k.Length > 0 && !l.Contains(k)) l.Add(k);
            }
            return l;
        }

        // restic backup mit der Dateiliste (absolute Pfade, NUL-getrennt, UTF-8 ohne BOM); die Liste wird danach gelöscht. --group-by
        // host,tags: Grundlage (parent) ist der letzte Stand dieses Jobs auf diesem Rechner. Gesperrt (11): bis zu LockRetries-mal nach einer
        // Pause erneut entsperren und sichern – die Sperre eines eben abgebrochenen eigenen Laufs gibt Windows erst kurz danach frei.
        static ResticResult Backup(BackupTarget target, string pw, string listPath, List<string> files, string tag, bool full, long total, Progress p)
        {
            try
            {
                var sb = new StringBuilder();
                foreach (var f in files) sb.Append(f).Append('\0');
                File.WriteAllBytes(listPath, new UTF8Encoding(false).GetBytes(sb.ToString()));
                TestBeforeBackup?.Invoke();
                var args = new List<string> { @"backup", @"--files-from-raw", listPath, @"--tag", tag, @"--group-by", @"host,tags" };
                if (full) args.Add(@"--force");
                var extra = TestBackupArgs;
                if (extra != null) args.AddRange(extra);
                ResticResult r;
                for (int attempt = 0; ; attempt++)
                {
                    p.Text = L.T("Verschlüssele und übertrage Dateien …");
                    p.BeginAmounts(total);
                    p.BeginCall(total, false);
                    r = ResticRepo.New(target, pw).Run(args, p);
                    p.EndCall();
                    if (r.ExitCode != 11 || attempt >= LockRetries || p.Cancel) break;
                    p.EndAmounts(L.T("Die Sicherung am Ziel ist gesperrt – neuer Versuch …"));
                    if (!Pause(p)) { r.ExitCode = -1; break; }
                    try { ResticRepo.Unlock(target, pw, p); }
                    catch (ResticException ex) when (ex.Problem != ResticProblem.Cancelled) { /* bleibt gesperrt: der nächste Versuch meldet es */ }
                    catch (ResticException) { r.ExitCode = -1; break; }
                }
                p.EndAmounts(L.T("Schreibe Stand …"));
                return r;
            }
            finally { try { File.Delete(listPath); } catch (Exception) { /* der nächste Lauf überschreibt sie */ } }
        }

        // Pause vor einem neuen Versuch: Handles auf beendete Kindprozesse schließen (Speicherbereinigung), dann warten; false = abgebrochen
        static bool Pause(Progress p)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            var end = DateTime.UtcNow + LockRetryWait;
            while (DateTime.UtcNow < end)
            {
                if (p.Cancel) return false;
                Thread.Sleep(50);
            }
            return !p.Cancel;
        }

        // Rückgabewert des Sicherns auswerten: 0 fertig, 3 Stand mit Warnungen je nicht lesbarer Datei (failed: deren Rel), sonst Ausnahme. Nach
        // 0 oder 3: Stand und Datenmenge in den Bericht. Rückgabe true: Rückgabewert 3, aber nicht jede fehlende Datei ließ sich einem Eintrag
        // der Liste zuordnen (oder restic nannte keine).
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
                case -3: throw new BackupRunner.RunFailed(ResticErrors.Text(ResticProblem.TimedOut));
                case 10: throw new BackupRunner.RunStopped(BackupResult.RepoMismatch, MismatchText);
                case 12: throw new BackupRunner.RunStopped(BackupResult.PasswordMissing, WrongPasswordText);
                case 11: throw new BackupRunner.RunFailed(LockedText);
                default:
                    {
                        var transport = ResticErrors.Transport(r);
                        // Schlussprüfung A-M5: „kein Platz“ an einem lokalen oder Netz-Ziel, das noch Platz hat – voll ist dann ein Laufwerk
                        // dieses Rechners (Zwischenspeicher von restic, lokaler Stand), nicht das Ziel
                        if (transport == RcloneProblem.QuotaFull && !target.IsCloud && BackupRunner.FreeBytes(target.Path) is long free
                            && free >= BackupRunner.FreeReserve)
                            throw new BackupRunner.RunFailed(LocalDiskFullText + " " + ResticErrors.Detail(r));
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
                case ResticProblem.WrongPassword: return new BackupRunner.RunStopped(BackupResult.PasswordMissing, WrongPasswordText);
                case ResticProblem.NoRepository: return new BackupRunner.RunStopped(BackupResult.RepoMismatch, MismatchText);
                case ResticProblem.Locked: return new BackupRunner.RunFailed(LockedText);
                // nicht gestartet, Zeitgrenze: ResticRepo liefert den fertigen Text (mit dem Grund)
                default: return new BackupRunner.RunFailed(ex.Message, ex.Transport);
            }
        }

        // ---------- staende.txt ----------

        /// <summary>Anzahl und Zeit des letzten Stands, wie sie der letzte erfolgreiche Lauf vorfand (ohne restic-Aufruf, für die Anzeige im
        /// Fenster); null, wenn es noch keinen gab oder die Datei nicht lesbar ist. <paramref name="jobId"/>: Id des Jobs wie im Sicherungskern
        /// (ohne Bindestriche).</summary>
        public static RepoInfo LastInfo(string jobId, string targetId) => ReadInfo(jobId, targetId);

        /// <summary>
        /// „Marke der Stände …“ (Jobs immer änderbar, Schlussprüfung B-M10): das Ziel setzt künftig die Stände der Marke <paramref name="tag"/> in
        /// derselben gemerkten Sicherung fort (Kennung bleibt). Die lokal gezählten Stände (staende.txt) gehören zur alten Marke und werden
        /// verworfen – der nächste Lauf fragt die Sicherung. Ohne Bindung: <see cref="InvalidOperationException"/>; beschädigt:
        /// <see cref="BindingDamagedException"/>. Ändert nichts am Ziel. <paramref name="jobId"/>: wie im Sicherungskern (ohne Bindestriche).
        /// </summary>
        public static void Retag(string jobId, string targetId, string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) throw new ArgumentException(@"Marke fehlt", nameof(tag));
            RepoBinding b = ResticRepo.ReadBinding(jobId, targetId)
                ?? throw new InvalidOperationException(L.T("Dieses Ziel hat noch keine verbundene Sicherung – die Marke legt der erste Lauf fest."));
            if (string.Equals(b.Tag, tag, StringComparison.Ordinal)) return;
            ResticRepo.WriteBinding(jobId, targetId, new RepoBinding { RepoId = b.RepoId, Tag = tag });
            string info = Path.Combine(BackupPaths.TargetStatePath(jobId, targetId), InfoFile);
            try { File.Delete(info); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // bleibt sie, zählt die Anzeige von der alten Marke weiter, bis ein Lauf sie neu schreibt – nichts geht verloren
                System.Diagnostics.Trace.TraceWarning(@"Retag: staende.txt " + e.GetType().Name);
            }
        }

        static RepoInfo ReadInfo(string jobId, string targetId)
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
