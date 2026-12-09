using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ToxArchiv
{
    /// <summary>Einstellungen eines Sicherungslaufs.</summary>
    public sealed class RunOptions
    {
        public bool Full;
        public bool DryRun;
        public DateTime Now = DateTime.Now;
        /// <summary>Nur für Tests: "move" bricht nach dem Versionieren ab, "copy" nach dem Kopieren.</summary>
        public string FailAfter;
    }

    public enum RunResult { Ok, Warnings, Failed, TargetUnreachable }

    /// <summary>Bericht eines Sicherungslaufs.</summary>
    public sealed class RunReport
    {
        public string JobId, JobName, TargetId, TargetName, Stamp;
        public DateTime Start, End;
        public int New, Changed, Versioned, Deleted, Skipped, Online;
        public long Bytes;
        public List<string> Warnings = new List<string>();
        public List<string> Errors = new List<string>();
        /// <summary>Probelauf: geplante Änderungen ("+ " neu, "* " geändert, "- " gelöscht).</summary>
        public List<string> Planned = new List<string>();
        public bool Full, DryRun;
        public RunResult Result;
    }

    /// <summary>Feste, sprachunabhängige Ordnernamen im Ziel.</summary>
    public static class TargetLayout
    {
        public const string Current = "aktuell", Versions = "versionen", Meta = "_archivemanager";
        public const string States = "staende", Moved = "verschoben", Readme = "LIESMICH.txt", Logs = "protokolle";
        /// <summary>In _archivemanager: zu welchem Job der Zielordner gehört.</summary>
        public const string JobMarker = "job.txt";
    }

    /// <summary>Führt einen Sicherungslauf ins normale Format aus (aktuell / versionen / _archivemanager).</summary>
    public static class BackupRunner
    {
        const string LastFile = "letzter.tsv.gz", OpenFile = "offen.tsv", ListFile = "liste.txt";
        // FullMark: Stempel eines begonnenen, noch nicht abgeschlossenen Abgleichlaufs
        const string FullMark = "abgleich.txt", FilterFile = "filter.txt", LockFile = "lauf.lock";
        const string StampFormat = "yyyy-MM-dd_HHmmss";
        // Erste Zeile von _archivemanager/job.txt (Format, Version)
        const string JobMarkerHeader = "#CSAM-JOB 1";

        // Bewusst nicht übersetzt: muss unabhängig von der Sprache der Oberfläche gleich sein.
        const string ReadmeText =
"CSS ArchiveManager – Sicherung\r\n" +
"==============================\r\n" +
"\r\n" +
"Aufbau dieses Ordners:\r\n" +
"  aktuell\\<Quelle>\\…                 der aktuelle Stand aller gesicherten Dateien\r\n" +
"  versionen\\<Datum>\\<Quelle>\\…       ältere Fassungen geänderter und gelöschter Dateien;\r\n" +
"                                     <Datum> (JJJJ-MM-TT_HHMMSS) ist der Lauf, der sie dorthin verschoben hat\r\n" +
"  _archivemanager\\staende            welche Datei zu welchem Stand gehörte (eine Liste je Lauf)\r\n" +
"  _archivemanager\\verschoben         welche Dateien ein Lauf nach versionen verschoben hat\r\n" +
"  _archivemanager\\job.txt            zu welchem Job dieser Ordner gehört; jeder Job braucht einen eigenen Zielordner\r\n" +
"\r\n" +
"Wiederherstellen ohne Programm (z. B. im Explorer):\r\n" +
"  Den aktuellen Stand einfach aus „aktuell“ kopieren.\r\n" +
"  Ältere Versionen liegen in „versionen\\<Datum>“: Eine Datei, die am Datum X geändert oder\r\n" +
"  gelöscht wurde, findet sich dort in ihrer Fassung von vor diesem Lauf.\r\n" +
"  Welche Datei zu welchem Stand gehörte, steht in „_archivemanager\\staende“.\r\n" +
"\r\n" +
"Bitte in diesem Ordner nichts von Hand ändern.\r\n" +
"\r\n" +
"\r\n" +
"CSS ArchiveManager – Backup\r\n" +
"===========================\r\n" +
"\r\n" +
"Layout of this folder:\r\n" +
"  aktuell\\<source>\\…                 the current state of all backed-up files\r\n" +
"  versionen\\<date>\\<source>\\…       older versions of changed and deleted files;\r\n" +
"                                     <date> (YYYY-MM-DD_HHMMSS) is the run that moved them there\r\n" +
"  _archivemanager\\staende            which file belonged to which state (one list per run)\r\n" +
"  _archivemanager\\verschoben         which files a run moved to versionen\r\n" +
"  _archivemanager\\job.txt            which job this folder belongs to; each job needs its own target folder\r\n" +
"\r\n" +
"Restoring without the program (e.g. in Explorer):\r\n" +
"  Simply copy the current state from \"aktuell\".\r\n" +
"  Older versions are in \"versionen\\<date>\": a file that was changed or deleted on date X\r\n" +
"  can be found there as it was before that run.\r\n" +
"  Which file belonged to which state is listed in \"_archivemanager\\staende\".\r\n" +
"\r\n" +
"Please do not change anything in this folder by hand.\r\n";

        /// <summary>Schwerer Fehler: Lauf endet mit Failed, nichts wird abgeschlossen.</summary>
        sealed class RunFailed : Exception
        {
            public RunFailed(string msg) : base(msg) { }
        }

        sealed class Source
        {
            public string Root, Name;
            public bool Readable;
            // relativ zur Quelle, Ordner mit '/' am Ende ("" = die Quelle selbst)
            public List<string> Skipped = new List<string>(), Unreadable = new List<string>();
        }

        // Ergebnis des Einlesens aller Quellen
        sealed class Scanned
        {
            public ExcludeRules Rules;
            public List<Source> Sources = new List<Source>();
            public List<IndexEntry> Now = new List<IndexEntry>();
            // letzter Stand ohne die Einträge nicht lesbarer Quellen und Ordner
            public Dictionary<string, IndexEntry> LastForDiff;
            // Einträge nicht lesbarer Quellen und Ordner: bleiben wie sie sind
            public List<IndexEntry> Carried = new List<IndexEntry>();
            public int Skipped;
        }

        public static RunReport Run(BackupJob job, BackupTarget target, RunOptions o, Progress p)
        {
            if (o == null) o = new RunOptions();
            if (p == null) p = new Progress();
            var rep = new RunReport
            {
                JobId = job.Id,
                JobName = job.Name,
                TargetId = target.Id,
                TargetName = target.Name,
                Start = DateTime.Now,
                Full = o.Full,
                DryRun = o.DryRun,
                Stamp = o.Now.ToString(StampFormat, CultureInfo.InvariantCulture),
            };

            // 1. Ziel prüfen – bei Misserfolg nichts anfassen, auch lokal nicht
            string root = null;
            int err = 0;
            try
            {
                if (!string.IsNullOrWhiteSpace(target.Path))
                {
                    root = Path.GetFullPath(target.Path);
                    if (!Native.CanWriteDir(root, out err)) root = null;
                }
            }
            catch (Exception) { root = null; }
            if (root == null)
            {
                rep.Errors.Add(L.F("Ziel nicht erreichbar: {0} ({1})", target.Path, err != 0 ? Native.ErrText(err) : L.T("ungültiger Pfad")));
                rep.Result = RunResult.TargetUnreachable;
                rep.End = DateTime.Now;
                return rep;
            }

            FileStream runLock = null;
            try
            {
                string state = BackupPaths.TargetState(job.Id, target.Id);
                // Nur ein Lauf je Auftrag und Ziel: liste.txt, filter.txt, offen.tsv und abgleich.txt
                // haben feste Namen. Die Sperre gilt bis zum Ende des Laufs.
                runLock = LockRun(state);

                // Gehört der Zielordner diesem Job? Vor jedem Blick auf die Stände und vor jeder Änderung.
                // Scheitert die Prüfung, bleibt der Stempel leer: dann schreibt auch das Protokoll nichts ins Ziel.
                string stamp = rep.Stamp;
                rep.Stamp = null;
                CheckOwner(job, root, state, o.DryRun);
                rep.Stamp = stamp;

                StateIndex last = ReadLast(Path.Combine(state, LastFile));
                // Abgleichlauf: angefordert, kein lokaler Stand (erster Lauf, Datenordner geleert)
                // oder ein abgebrochener Abgleichlauf wartet auf seine Fortsetzung.
                rep.Full = o.Full || last == null || File.Exists(Path.Combine(state, FullMark));
                // Der reguläre Lauf vertraut dem lokalen Stand und schaut nicht ins Ziel. Kennt das Ziel
                // diesen Stand nicht (geleert, neu aufgebaut, anderer Datenträger) oder hat es einen
                // neueren (lokaler Datenordner aus einer alten Sicherung), passt beides nicht zusammen.
                if (last != null && !TargetKnows(root, last.Stamp))
                {
                    rep.Warnings.Add(L.T("Ziel passt nicht zum lokalen Stand – Abgleichlauf"));
                    rep.Full = true;
                }
                if (rep.Full) RunFull(job, root, state, last, o, p, rep);
                else RunRegular(job, root, state, last, o, p, rep);
            }
            catch (RunFailed ex) { rep.Errors.Add(ex.Message); }
            catch (OperationCanceledException) { rep.Errors.Add(L.T("Abgebrochen.")); }
            catch (Exception ex) { rep.Errors.Add(ex.Message); }
            finally { if (runLock != null) runLock.Dispose(); }

            rep.End = DateTime.Now;
            rep.Result = rep.Errors.Count > 0 ? RunResult.Failed
                : rep.Warnings.Count > 0 ? RunResult.Warnings : RunResult.Ok;
            return rep;
        }

        // Regulärer Lauf. Fehler werfen eine Ausnahme; dann bleiben Ziel-Metadaten, letzter.tsv.gz
        // und offen.tsv unberührt, so dass der nächste Lauf dort weitermacht.
        static void RunRegular(BackupJob job, string root, string state, StateIndex last, RunOptions o, Progress p, RunReport rep)
        {
            string openPath = Path.Combine(state, OpenFile);
            string akt = Path.Combine(root, TargetLayout.Current);

            // 2. letzter Stand (fehlt er, ist Run schon auf den Abgleichlauf ausgewichen)
            var lastFiles = last != null ? last.Files : new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase);

            // 3. abgebrochener Lauf? Dessen Stempel und Verschiebeliste übernehmen.
            List<MoveRecord> open = ReadOpen(openPath, last);
            rep.Stamp = open != null ? open[0].Stamp : NextStamp(o.Now, last, root);
            var openRels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (open != null) foreach (var m in open) openRels.Add(m.Rel);
            string ver = Path.Combine(root, TargetLayout.Versions, rep.Stamp);

            // 4. Quellen einlesen und mit dem letzten Stand vergleichen
            var sc = ScanSources(job, lastFiles, p, rep);
            var sources = sc.Sources;
            var carried = sc.Carried;
            var cs = ChangeSet.Diff(sc.LastForDiff, sc.Now);

            // Geänderte Datei, die in der Quelle gesperrt ist: Würde die alte Fassung verschoben und das
            // Kopieren scheiterte, fehlte die Datei in aktuell, solange die Sperre dauert. Deshalb weder
            // verschieben noch kopieren; der alte Eintrag bleibt gültig, der nächste Lauf holt es nach.
            var locked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in cs.Changed)
            {
                var src = sources.Find(x => x.Name == Prefix(n.Rel));
                if (CanOpen(Full(src.Root, Strip(n.Rel)))) continue;
                locked.Add(n.Rel);
                rep.Warnings.Add(L.F("Datei gesperrt, die bisherige Fassung bleibt gesichert: {0}", n.Rel));
            }

            // Nach einem Abbruch: unveränderte Dateien (z. B. Quelle zurückgesetzt), deren Fassung schon
            // verschoben wurde, fehlen in aktuell oder dort liegt die neuere Fassung des abgebrochenen
            // Laufs. Sie müssen neu kopiert werden.
            var redo = new List<IndexEntry>();
            if (open != null)
                foreach (var n in cs.Unchanged)
                    if (openRels.Contains(n.Rel) && !Matches(Full(akt, n.Rel), n.Size, n.WriteTime)) redo.Add(n);

            // Verschiebeliste: Changed + Deleted in der alten Schreibweise, dazu die des abgebrochenen Laufs
            var planned = new List<MoveRecord>();
            var plannedRels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string, long, long> plan = (rel, size, wt) =>
            {
                if (plannedRels.Add(rel)) planned.Add(new MoveRecord { Stamp = rep.Stamp, Rel = rel, Size = size, WriteTime = wt });
            };
            if (open != null) foreach (var m in open) plan(m.Rel, m.Size, m.WriteTime);
            foreach (var n in cs.Changed)
            {
                if (locked.Contains(n.Rel)) continue;
                var old = cs.LastOf(n.Rel);
                plan(old.Rel, old.Size, old.WriteTime);
            }
            foreach (var d in cs.Deleted)
                if (!d.Online) plan(d.Rel, d.Size, d.WriteTime);   // Platzhalter lag nie in aktuell

            // Neue Datei, deren Pfad in aktuell schon belegt ist (Löschung eines Abgleichs ausstehend,
            // Datei von Hand abgelegt …): die vorhandene Datei erst versionieren, nie überschreiben –
            // sonst zeigte ein älterer Stand auf einmal auf den neuen Inhalt.
            var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in cs.New)
            {
                uint attr; long size, wt; int e;
                if (plannedRels.Contains(n.Rel)) continue;
                if (!Native.GetInfo(Full(akt, n.Rel), out attr, out size, out wt, out e) || (attr & 0x10) != 0) continue;
                if (SameVersion(size, wt, n.Size, n.WriteTime)) continue;   // genau diese Fassung liegt schon dort
                // Platz in versionen/<Stempel> schon belegt (fortgesetzter Lauf): diesmal nicht kopieren
                if (Native.Exists(Full(ver, n.Rel))) { blocked.Add(n.Rel); continue; }
                plan(n.Rel, size, wt);
            }

            Count(cs, sc, rep);

            // 9. Probelauf: nur berichten
            if (o.DryRun)
            {
                rep.Versioned = planned.Count;
                Plan(cs, rep);
                return;
            }

            var rc = new Rclone(BackupPaths.Rclone, Path.Combine(BackupPaths.DataDir, "rclone.conf"));
            string listPath = Path.Combine(state, ListFile);

            // 5. Verschiebeliste sichern, dann versionieren
            if (planned.Count > 0) WriteAtomic(openPath, s => MoveJournal.Write(s, planned));
            var moveFailed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            p.Text = L.T("Versioniere geänderte und gelöschte Dateien …");
            var journal = MoveToVersions(rc, p, listPath, akt, ver, planned, moveFailed, rep);
            rep.Versioned = journal.Count;
            if (o.FailAfter == "move") throw new RunFailed("FailAfter=move");

            // 6. Neue und geänderte Dateien kopieren
            var newIdx = new StateIndex { Stamp = rep.Stamp };
            var toCopy = new List<IndexEntry>();
            foreach (var n in cs.New)
            {
                // Pfad noch von einer nicht versionierten Datei belegt: nicht überschreiben, nächster Lauf
                if (blocked.Contains(n.Rel)) rep.Warnings.Add(L.F("Datei nicht übertragen: {0}", n.Rel));
                else if (!moveFailed.Contains(n.Rel)) toCopy.Add(n);
            }
            foreach (var n in cs.Changed)
            {
                var old = cs.LastOf(n.Rel);
                if (locked.Contains(n.Rel))
                {
                    // Gesperrt: nicht kopiert. Alter Eintrag bleibt, solange die alte Fassung noch in
                    // aktuell liegt – hat ein abgebrochener Lauf sie schon verschoben, fehlt die Datei
                    // im neuen Stand und der nächste Lauf sieht sie als neu.
                    if (!plannedRels.Contains(old.Rel) || moveFailed.Contains(old.Rel)) newIdx.Files[old.Rel] = old;
                    else rep.Warnings.Add(L.F("Datei nicht übertragen: {0}", n.Rel));
                }
                // Alte Fassung liegt noch in aktuell: nicht überschreiben, alter Eintrag bleibt gültig.
                else if (moveFailed.Contains(old.Rel)) newIdx.Files[old.Rel] = old;
                else toCopy.Add(n);
            }
            toCopy.AddRange(redo);
            var copied = new HashSet<IndexEntry>();
            p.Text = L.T("Übertrage Dateien …");
            foreach (var grp in ByPrefix(toCopy, n => n.Rel))
            {
                var src = sources.Find(x => x.Name == grp.Key);
                var lines = new List<string>();
                foreach (var n in grp.Value) lines.Add(Strip(n.Rel));
                var r = RunRclone(rc, p, listPath, lines, "copy", src.Root, Path.Combine(akt, grp.Key), rep);
                var failed = new HashSet<string>(r.FailedRel, StringComparer.OrdinalIgnoreCase);
                foreach (var n in grp.Value)
                {
                    // Erfolg nur, wenn in aktuell genau die erwartete Fassung liegt (Größe und Zeit)
                    if (!failed.Contains(Strip(n.Rel)) && Matches(Full(akt, n.Rel), n.Size, n.WriteTime)) copied.Add(n);
                    // Nicht übertragen: Eine neue Datei hatte nie einen Eintrag; bei einer geänderten
                    // wurde die alte Fassung schon nach versionen verschoben und liegt nicht mehr in
                    // aktuell. In beiden Fällen fehlt die Datei im neuen Stand; der nächste Lauf sieht
                    // sie als neu und versucht es erneut.
                    else rep.Warnings.Add(L.F("Datei nicht übertragen: {0}", n.Rel));
                }
                if (job.Hash)
                {
                    p.Text = L.T("Berechne Prüfsummen …");
                    foreach (var n in grp.Value)
                    {
                        if (!copied.Contains(n)) continue;
                        if (p.Cancel) throw new OperationCanceledException();
                        try { n.Hash = "sha256:" + Engine.Sha256Hex(Full(src.Root, Strip(n.Rel))); }
                        catch (Exception ex)
                        {
                            n.Hash = "";
                            rep.Warnings.Add(L.F("Prüfsumme nicht berechnet: {0} ({1})", n.Rel, ex.Message));
                        }
                    }
                }
            }
            if (o.FailAfter == "copy") throw new RunFailed("FailAfter=copy");

            // 7. Neuer Stand
            var redoSet = new HashSet<IndexEntry>(redo);
            foreach (var n in cs.Unchanged)
                if (!redoSet.Contains(n)) newIdx.Files[n.Rel] = cs.LastOf(n.Rel) ?? n;   // alter Eintrag mit Prüfsumme
            var journalRels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in journal) journalRels.Add(m.Rel);
            foreach (var n in cs.Online)
            {
                // Nur aufnehmen, wenn die Sicherung eine echte Fassung in aktuell hat; ein Platzhalter
                // ohne solche wird nur gezählt (sonst gälte er nach dem Herunterladen als unverändert).
                // Hat dieser Lauf (bzw. der fortgesetzte) die Fassung schon verschoben, liegt sie
                // nicht mehr in aktuell.
                var lo = cs.LastOf(n.Rel);
                if (lo != null && !lo.Online && !journalRels.Contains(lo.Rel)) newIdx.Files[lo.Rel] = lo;
            }
            foreach (var c in carried)
                if (!journalRels.Contains(c.Rel)) newIdx.Files[c.Rel] = c;   // schon verschoben: nicht mehr in aktuell
            foreach (var d in cs.Deleted)
                if (moveFailed.Contains(d.Rel)) newIdx.Files[d.Rel] = d;    // liegt noch in aktuell
            foreach (var n in copied) newIdx.Files[n.Rel] = n;

            // 8. Erst das Ziel, dann lokal abschließen
            Finish(root, state, newIdx, journal, p, rep);
        }

        // Abgleichlauf: je Quelle „rclone sync“ nach aktuell/<Q>, verdrängte Fassungen nach
        // versionen/<Stempel>/<Q>. Findet auch Abweichungen im Ziel (von Hand gelöscht oder
        // geändert), die der reguläre Lauf nicht sieht. Fehler werfen eine Ausnahme; dann bleiben
        // Ziel-Metadaten und letzter.tsv.gz unberührt, abgleich.txt bleibt liegen und der nächste
        // Lauf setzt den Abgleich mit demselben Stempel fort.
        static void RunFull(BackupJob job, string root, string state, StateIndex last, RunOptions o, Progress p, RunReport rep)
        {
            string openPath = Path.Combine(state, OpenFile);
            string markPath = Path.Combine(state, FullMark);
            string akt = Path.Combine(root, TargetLayout.Current);

            // letzter Stand: der neuere aus lokalem Stand und neuestem Stand im Ziel – für die Untergrenze
            // des Stempels, Prüfsummen, Journalzeiten und Zählung. Fehlt er lokal (Datenordner geleert)
            // oder ist er älter (lokaler Datenordner aus einer alten Sicherung), gilt der im Ziel.
            // Fehlen beide: erster Lauf.
            StateIndex inTarget = ReadNewestTargetStand(root, rep);
            if (inTarget != null && (last == null || string.CompareOrdinal(inTarget.Stamp, last.Stamp) > 0)) last = inTarget;
            var lastFiles = last != null ? last.Files : new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase);

            // Stempel: abgebrochener Abgleichlauf, sonst abgebrochener regulärer Lauf (dessen schon
            // verschobene Dateien liegen dann in versionen/<Stempel> und kommen so ins Journal), sonst neu.
            rep.Stamp = null;
            if (File.Exists(markPath))
            {
                string s = File.ReadAllText(markPath).Trim();
                DateTime dt;
                // veraltet, wenn der Lauf schon abgeschlossen wurde (nur die Marke blieb liegen)
                if (DateTime.TryParseExact(s, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)
                    && (last == null || string.CompareOrdinal(s, last.Stamp) > 0)) rep.Stamp = s;
            }
            if (rep.Stamp == null)
            {
                var open = ReadOpen(openPath, last);
                rep.Stamp = open != null ? open[0].Stamp : NextStamp(o.Now, last, root);
            }
            string ver = Path.Combine(root, TargetLayout.Versions, rep.Stamp);

            var sc = ScanSources(job, lastFiles, p, rep);
            var cs = ChangeSet.Diff(sc.LastForDiff, sc.Now);
            Count(cs, sc, rep);

            // Probelauf: nur berichten
            if (o.DryRun)
            {
                rep.Versioned = cs.Changed.Count;
                foreach (var d in cs.Deleted) if (!d.Online) rep.Versioned++;
                Plan(cs, rep);
                return;
            }

            // Vor der ersten Änderung im Ziel: Stempel sichern, damit ein Abbruch fortgesetzt wird
            WriteAtomic(markPath, s => { var b = Encoding.UTF8.GetBytes(rep.Stamp); s.Write(b, 0, b.Length); });

            var nowFiles = new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase);
            var nowAll = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in sc.Now)
            {
                nowAll.Add(n.Rel);
                if (!n.Online) nowFiles[n.Rel] = n;
            }

            // Fasst der Abgleich diesen Pfad in aktuell an? Nein bei Quellen ohne Abgleich und bei allem,
            // was die Filterdatei ausschließt: Muster (Datenmüll steht dort nicht als Muster), Platzhalter,
            // übersprungene Dateien/Ordner und nicht lesbare Ordner.
            var synced = new Dictionary<string, Source>(StringComparer.OrdinalIgnoreCase);
            foreach (var src in sc.Sources) if (src.Readable && !src.Unreadable.Contains("")) synced[src.Name] = src;
            var patterns = new ExcludeRules(job.Excludes, false, null);
            Func<string, bool> touchedBySync = rel =>
            {
                Source src;
                if (!synced.TryGetValue(Prefix(rel), out src)) return false;
                if (nowAll.Contains(rel) && !nowFiles.ContainsKey(rel)) return false;    // Platzhalter
                string r = Strip(rel);
                if (patterns.Matches(r, false, null)) return false;
                foreach (var x in src.Skipped)
                    if (x.EndsWith("/") ? r.StartsWith(x, StringComparison.OrdinalIgnoreCase) : string.Equals(r, x, StringComparison.OrdinalIgnoreCase)) return false;
                foreach (var x in src.Unreadable)
                    if (r.StartsWith(x, StringComparison.OrdinalIgnoreCase)) return false;
                return true;
            };

            // Fortsetzung: Was schon in versionen/<Stempel> liegt, ist die gesicherte Fassung des
            // letzten Stands. Liegt unter demselben Pfad in aktuell eine andere Datei (Fassung des
            // abgebrochenen Laufs, nie in einem Stand) und fasst der Abgleich sie an, würde rclone sie auf
            // die gesicherte Fassung verschieben und diese überschreiben. Nur solche Dateien vorher
            // entfernen; was genau der jetzigen Quelle entspricht oder vom Abgleich ausgenommen ist
            // (Platzhalter, nicht lesbarer Ordner …), bleibt – es kann die einzige lesbare Kopie sein.
            if (Native.Exists(ver))
                foreach (var v in ListFiles(ver))
                {
                    string a = Full(akt, v.Key);
                    uint attr; long size, wt; int e;
                    if (!Native.GetInfo(a, out attr, out size, out wt, out e) || (attr & 0x10) != 0) continue;
                    IndexEntry n;
                    // Gleiche Fassung wie die Quelle: Zeit genau gleich, oder nur bis auf TimeTolerance (Ziel mit
                    // grober Zeitauflösung) – dann aber nur bei gleichem Inhalt. Eine andere Datei gleicher
                    // Größe und fast gleicher Zeit ersetzte rclone sonst und schöbe sie dabei über die
                    // gesicherte Fassung.
                    if (nowFiles.TryGetValue(v.Key, out n) && (n.Size == size && n.WriteTime == wt
                        || SameVersion(n.Size, n.WriteTime, size, wt) && SameContent(a, Full(sc.Sources.Find(x => x.Name == Prefix(n.Rel)).Root, Strip(n.Rel)))))
                        continue;
                    if (!touchedBySync(v.Key)) continue;
                    if (!Native.DeleteFile(a, out e))
                        throw new RunFailed(L.F("Datei in „aktuell“ nicht entfernbar, Abgleich abgebrochen: {0} ({1})", v.Key, Native.ErrText(e)));
                }

            var rc = new Rclone(BackupPaths.Rclone, Path.Combine(BackupPaths.DataDir, "rclone.conf"));

            // Quellen, die nicht mehr zum Auftrag gehören: ihre Fassungen wie gelöschte Dateien versionieren
            // (der Abgleich fasst aktuell/<Q> solcher Quellen nicht an)
            var removed = new List<MoveRecord>();
            foreach (var lo in lastFiles.Values)
            {
                bool known = false;
                foreach (var src in sc.Sources) if (string.Equals(src.Name, Prefix(lo.Rel), StringComparison.OrdinalIgnoreCase)) { known = true; break; }
                if (!known && !lo.Online) removed.Add(new MoveRecord { Stamp = rep.Stamp, Rel = lo.Rel, Size = lo.Size, WriteTime = lo.WriteTime });
            }
            if (removed.Count > 0)
            {
                p.Text = L.T("Versioniere geänderte und gelöschte Dateien …");
                // Ergebnis zählt über das Auflisten von versionen/<Stempel> unten; Fehlschläge bleiben in aktuell
                MoveToVersions(rc, p, Path.Combine(state, ListFile), akt, ver, removed, new HashSet<string>(StringComparer.OrdinalIgnoreCase), rep);
            }

            // Abgleich je Quelle
            string filterPath = Path.Combine(state, FilterFile);
            var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            p.Text = L.T("Gleiche Ziel mit der Quelle ab …");
            foreach (var src in sc.Sources)
            {
                // Nicht lesbare Quelle: kein Abgleich, sonst gälte ihr ganzer Inhalt als gelöscht
                if (!src.Readable || src.Unreadable.Contains("")) continue;
                // Ausgeschlossen (bleibt im Ziel unberührt, da ohne --delete-excluded): Platzhalter,
                // beim Einlesen übersprungene Dateien/Ordner und nicht lesbare Ordner.
                var exact = new List<string>();
                foreach (var n in sc.Now)
                    if (n.Online && Prefix(n.Rel) == src.Name) exact.Add(Strip(n.Rel));
                exact.AddRange(src.Skipped);
                exact.AddRange(src.Unreadable);
                var sb = new StringBuilder();
                foreach (var l in sc.Rules.ToRcloneFilter(exact)) sb.Append(l).Append('\n');
                File.WriteAllText(filterPath, sb.ToString(), new UTF8Encoding(false));
                RcloneResult r;
                try
                {
                    // --retries 1: ein Dateifehler wiederholte sonst den ganzen Abgleich dreimal; der
                    // nächste Lauf versucht es ohnehin erneut
                    r = Call(rc, p, new List<string> { "sync", src.Root, Path.Combine(akt, src.Name),
                        "--backup-dir", Path.Combine(ver, src.Name), "--filter-from", filterPath,
                        "--ignore-case", "--fix-case", "--retries", "1" }, rep);
                }
                finally { try { File.Delete(filterPath); } catch (Exception) { } }
                foreach (var f in r.FailedRel) failed.Add(src.Name + "/" + f);
                if (r.ExitCode != 0)
                {
                    // z. B. „not deleting files as there were IO errors“: Löschungen holt der nächste Abgleich nach
                    var msgs = new List<string>();
                    foreach (var e in r.Errors) if (!AttemptLine.IsMatch(e)) msgs.Add(e);
                    rep.Warnings.Add(L.F("rclone meldet Fehler beim Abgleich von „{0}“: {1}", src.Name, string.Join(" | ", msgs)));
                }
            }
            if (o.FailAfter == "sync") throw new RunFailed("FailAfter=sync");

            // Journal: alles, was jetzt in versionen/<Stempel> liegt (eigenes Auflisten statt rclone lsjson:
            // genau die Namen auf dem Datenträger, wie beim Einlesen, und die genaue Änderungszeit)
            var journal = new List<MoveRecord>();
            if (Native.Exists(ver))
                foreach (var v in ListFiles(ver))
                {
                    var m = new MoveRecord { Stamp = rep.Stamp, Rel = v.Key, Size = v.Value.Size, WriteTime = v.Value.WriteTime };
                    // Ziel mit gröberer Zeitauflösung: Zeit wie im letzten Stand, damit die Zeitreise sie findet
                    IndexEntry lo;
                    if (lastFiles.TryGetValue(m.Rel, out lo) && SameVersion(m.Size, m.WriteTime, lo.Size, lo.WriteTime)) m.WriteTime = lo.WriteTime;
                    journal.Add(m);
                }
            rep.Versioned = journal.Count;
            var journalRels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in journal) journalRels.Add(m.Rel);

            // Neuer Stand: Einlesen der Quelle; Platzhalter und nicht lesbare Ordner wie im regulären Lauf
            var cand = new List<IndexEntry>();
            foreach (var n in sc.Now)
            {
                if (n.Online)
                {
                    // nur mit echter Fassung in aktuell, die dieser Lauf nicht verschoben hat
                    IndexEntry lo;
                    if (lastFiles.TryGetValue(n.Rel, out lo) && !lo.Online && !journalRels.Contains(lo.Rel)) cand.Add(lo);
                    continue;
                }
                // Nicht übertragen: fehlt im neuen Stand, der nächste Lauf versucht es erneut
                if (failed.Contains(n.Rel)) { rep.Warnings.Add(L.F("Datei nicht übertragen: {0}", n.Rel)); continue; }
                cand.Add(n);
            }
            foreach (var c in sc.Carried)
                if (!journalRels.Contains(c.Rel)) cand.Add(c);

            // Erfolg am Dateisystem prüfen: Im Stand steht nur, was genau so in aktuell liegt
            var dirs = new Dictionary<string, Dictionary<string, FsEntry>>(StringComparer.OrdinalIgnoreCase);
            // Liegt genau diese Fassung in aktuell? (Native.List je Ordner, zwischengespeichert)
            Func<IndexEntry, bool> inAkt = c =>
            {
                int i = c.Rel.LastIndexOf('/');
                string d = c.Rel.Substring(0, i), name = c.Rel.Substring(i + 1);
                Dictionary<string, FsEntry> map;
                if (!dirs.TryGetValue(d, out map))
                {
                    map = new Dictionary<string, FsEntry>(StringComparer.OrdinalIgnoreCase);
                    int e;
                    foreach (var fe in Native.List(Full(akt, d), out e)) map[fe.Name] = fe;
                    dirs[d] = map;
                }
                FsEntry a;
                return map.TryGetValue(name, out a) && !a.IsDir && SameVersion(a.Size, a.WriteTime, c.Size, c.WriteTime);
            };
            var newIdx = new StateIndex { Stamp = rep.Stamp };
            foreach (var c in cand)
            {
                if (p.Cancel) throw new OperationCanceledException();
                if (inAkt(c)) newIdx.Files[c.Rel] = c;
                else if (!failed.Contains(c.Rel))
                    rep.Warnings.Add(L.F("In „aktuell“ fehlt die erwartete Fassung, sie steht nicht im Stand: {0}", c.Rel));
            }

            // Fassungen des letzten Stands, die dieser Lauf weder ersetzt noch versioniert hat, die aber
            // noch genau so in aktuell liegen (rclone löscht nach einem Dateifehler gar nichts; nicht
            // verschiebbare Dateien entfernter Quellen; geänderte Datei, deren Übertragung scheiterte):
            // bleiben im Stand, wie die nicht verschobenen im regulären Lauf. Sonst zeigte kein Stand mehr
            // auf sie, und eine spätere neue Datei unter demselben Pfad überschriebe sie unversioniert.
            // Der nächste Lauf versioniert sie.
            foreach (var lo in lastFiles.Values)
            {
                if (lo.Online || newIdx.Files.ContainsKey(lo.Rel) || journalRels.Contains(lo.Rel) || !inAkt(lo)) continue;
                newIdx.Files[lo.Rel] = lo;
                if (!nowAll.Contains(lo.Rel))
                    rep.Warnings.Add(L.F("Löschung steht aus, die Datei bleibt bis zum nächsten Lauf in „aktuell“: {0}", lo.Rel));
            }

            // Prüfsummen: aus dem letzten Stand, wenn Größe und Zeit gleich sind, sonst aus der Quelle
            p.Text = L.T("Berechne Prüfsummen …");
            foreach (var n in sc.Now)
            {
                IndexEntry e;
                if (n.Online || !newIdx.Files.TryGetValue(n.Rel, out e) || !ReferenceEquals(e, n)) continue;
                IndexEntry lo;
                if (lastFiles.TryGetValue(n.Rel, out lo) && !string.IsNullOrEmpty(lo.Hash) && lo.Size == n.Size && lo.WriteTime == n.WriteTime)
                {
                    n.Hash = lo.Hash;
                    continue;
                }
                if (!job.Hash) continue;
                if (p.Cancel) throw new OperationCanceledException();
                var src = sc.Sources.Find(x => x.Name == Prefix(n.Rel));
                try { n.Hash = "sha256:" + Engine.Sha256Hex(Full(src.Root, Strip(n.Rel))); }
                catch (Exception ex)
                {
                    n.Hash = "";
                    rep.Warnings.Add(L.F("Prüfsumme nicht berechnet: {0} ({1})", n.Rel, ex.Message));
                }
            }

            Finish(root, state, newIdx, journal, p, rep);
            if (File.Exists(markPath)) File.Delete(markPath);
        }

        static StateIndex ReadLast(string lastPath)
        {
            if (!File.Exists(lastPath)) return null;
            using (var f = File.OpenRead(lastPath)) return StateIndex.Read(f);
        }

        // Verschiebeliste eines abgebrochenen regulären Laufs; null = keine oder veraltet
        // (leer, oder der Lauf wurde schon abgeschlossen und nur offen.tsv blieb liegen).
        static List<MoveRecord> ReadOpen(string openPath, StateIndex last)
        {
            if (!File.Exists(openPath)) return null;
            List<MoveRecord> open;
            using (var f = File.OpenRead(openPath)) open = MoveJournal.Read(f);
            if (open.Count == 0 || (last != null && string.CompareOrdinal(open[0].Stamp, last.Stamp) <= 0)) return null;
            return open;
        }

        // Quellen einlesen. Einträge nicht lesbarer Quellen und Ordner bleiben wie sie sind – sie
        // dürfen nicht als „gelöscht“ gelten und aus aktuell verschoben werden.
        static Scanned ScanSources(BackupJob job, Dictionary<string, IndexEntry> lastFiles, Progress p, RunReport rep)
        {
            p.Text = L.T("Lese Quelle …");
            var sc = new Scanned
            {
                Rules = new ExcludeRules(job.Excludes, job.ExcludeJunk, null),
                LastForDiff = new Dictionary<string, IndexEntry>(lastFiles, StringComparer.OrdinalIgnoreCase),
            };
            var taken = new List<string>();
            foreach (var s in job.Sources)
            {
                var src = new Source { Root = Path.GetFullPath(s), Name = SourceScan.SourceName(s, taken) };
                taken.Add(src.Name);
                sc.Sources.Add(src);
            }
            Action<string> carry = pre =>
            {
                foreach (var kv in lastFiles)
                    if (kv.Key.StartsWith(pre, StringComparison.OrdinalIgnoreCase) && sc.LastForDiff.Remove(kv.Key)) sc.Carried.Add(kv.Value);
            };
            foreach (var src in sc.Sources)
            {
                int e;
                if (!Native.CanList(src.Root, out e))
                {
                    rep.Warnings.Add(L.F("Quelle nicht lesbar, ihr bisheriger Stand bleibt erhalten: {0} ({1})", src.Root, Native.ErrText(e)));
                    carry(src.Name + "/");
                    continue;
                }
                src.Readable = true;
                sc.Now.AddRange(SourceScan.Scan(src.Root, src.Name, sc.Rules, job.DownloadOnline, p, rep.Warnings, src.Skipped, TestLister, src.Unreadable));
                foreach (var u in src.Unreadable) carry(src.Name + "/" + u);
                sc.Skipped += src.Skipped.Count;
            }
            return sc;
        }

        static void Count(ChangeSet cs, Scanned sc, RunReport rep)
        {
            rep.New = cs.New.Count;
            rep.Changed = cs.Changed.Count;
            rep.Deleted = cs.Deleted.Count;
            rep.Online = cs.Online.Count;
            rep.Skipped = sc.Skipped;
        }

        // Probelauf: geplante Änderungen
        static void Plan(ChangeSet cs, RunReport rep)
        {
            foreach (var n in cs.New) rep.Planned.Add("+ " + n.Rel);
            foreach (var n in cs.Changed) rep.Planned.Add("* " + n.Rel);
            foreach (var d in cs.Deleted) rep.Planned.Add("- " + d.Rel);
        }

        // Verschiebt die geplanten Fassungen aus aktuell nach versionen/<Stempel> (je Quelle ein
        // rclone move) und prüft das Ergebnis am Dateisystem. Rückgabe: tatsächlich verschoben
        // (auch schon von einem abgebrochenen Lauf); nicht verschobene stehen in moveFailed.
        static List<MoveRecord> MoveToVersions(Rclone rc, Progress p, string listPath, string akt, string ver,
            List<MoveRecord> planned, HashSet<string> moveFailed, RunReport rep)
        {
            var journal = new List<MoveRecord>();
            // Ins Journal kommt die Fassung, die wirklich verschoben wurde. Lag in aktuell eine andere als
            // erwartet (Ziel von Hand geändert …), fände die Zeitreise sonst unter dem Eintrag des Stands, der
            // wirklich auf diese Datei zeigte, nichts – und unter dem erwarteten die falsche Fassung.
            Action<MoveRecord, MoveRecord> add = (m, rec) =>
            {
                journal.Add(rec);
                if (!ReferenceEquals(rec, m))
                    rep.Warnings.Add(L.F("In „aktuell“ lag eine andere Fassung als erwartet; versioniert wurde diese: {0}", m.Rel));
            };
            foreach (var grp in ByPrefix(planned, m => m.Rel))
            {
                // geplanter Eintrag → tatsächlich vorgefundene Fassung (Größe, Zeit)
                var toMove = new List<KeyValuePair<MoveRecord, MoveRecord>>();
                foreach (var m in grp.Value)
                {
                    string a = Full(akt, m.Rel), v = Full(ver, m.Rel);
                    uint attr; long size, wt; int e;
                    bool inAkt = Native.GetInfo(a, out attr, out size, out wt, out e);
                    uint vattr; long vsize, vwt;
                    bool inVer = Native.GetInfo(v, out vattr, out vsize, out vwt, out e);
                    if (inAkt && (!inVer || SameVersion(size, wt, m.Size, m.WriteTime)))
                        // liegt noch in aktuell (ggf. halb verschoben: rclone räumt auf)
                        toMove.Add(new KeyValuePair<MoveRecord, MoveRecord>(m, Actual(m, size, wt)));
                    else if (inVer)
                        // schon verschoben (abgebrochener Lauf); in aktuell liegt höchstens die neue Fassung
                        add(m, Actual(m, vsize, vwt));
                    else
                        rep.Warnings.Add(L.F("Im Ziel fehlt die bisherige Fassung, sie kann nicht versioniert werden: {0}", m.Rel));
                }
                if (toMove.Count == 0) continue;
                var lines = new List<string>();
                foreach (var kv in toMove) lines.Add(Strip(kv.Key.Rel));
                RunRclone(rc, p, listPath, lines, "move", Path.Combine(akt, grp.Key), Path.Combine(ver, grp.Key), rep);
                // Ergebnis am Dateisystem prüfen, nicht nur an der Meldung von rclone
                foreach (var kv in toMove)
                {
                    var m = kv.Key;
                    if (!Native.Exists(Full(akt, m.Rel)) && Native.Exists(Full(ver, m.Rel))) add(m, kv.Value);
                    else
                    {
                        moveFailed.Add(m.Rel);
                        rep.Warnings.Add(L.F("Bisherige Fassung nicht versioniert, sie bleibt in „aktuell“: {0}", m.Rel));
                    }
                }
            }
            return journal;
        }

        // Eintrag für die tatsächlich vorgefundene Fassung: m selbst, wenn sie die erwartete ist (Zeit bis auf
        // TimeTolerance – dann zählt die Zeit des Stands, damit die Zeitreise sie findet), sonst ein neuer.
        static MoveRecord Actual(MoveRecord m, long size, long writeTime)
        {
            if (SameVersion(size, writeTime, m.Size, m.WriteTime)) return m;
            return new MoveRecord { Stamp = m.Stamp, Rel = m.Rel, Size = size, WriteTime = writeTime };
        }

        // Stempel der Stände im Ziel (_archivemanager/staende), aufsteigend.
        static List<string> TargetStands(string root)
        {
            string dir = Path.Combine(root, TargetLayout.Meta, TargetLayout.States);
            var stamps = new List<string>();
            if (!Directory.Exists(dir)) return stamps;
            foreach (var f in Directory.GetFiles(dir))
            {
                string n = Path.GetFileName(f);
                DateTime dt;
                if (n.EndsWith(".tsv.gz", StringComparison.OrdinalIgnoreCase)
                    && DateTime.TryParseExact(n.Substring(0, n.Length - 7), StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                    stamps.Add(n.Substring(0, n.Length - 7));
            }
            stamps.Sort(StringComparer.Ordinal);
            return stamps;
        }

        // Passt das Ziel zum lokalen Stand? Ja, wenn es genau diesen Stand hat und keinen neueren.
        static bool TargetKnows(string root, string stamp)
        {
            var stamps = TargetStands(root);
            return stamps.Count > 0 && stamps[stamps.Count - 1] == stamp;
        }

        // Neuester Stand im Ziel (_archivemanager/staende); null = keiner lesbar.
        static StateIndex ReadNewestTargetStand(string root, RunReport rep)
        {
            string dir = Path.Combine(root, TargetLayout.Meta, TargetLayout.States);
            var stamps = TargetStands(root);
            for (int i = stamps.Count - 1; i >= 0; i--)
            {
                string name = stamps[i] + ".tsv.gz";
                try
                {
                    using (var f = File.OpenRead(Path.Combine(dir, name))) return StateIndex.Read(f);
                }
                catch (Exception ex)
                {
                    rep.Warnings.Add(L.F("Stand im Ziel nicht lesbar: {0} ({1})", name, ex.Message));
                }
            }
            return null;
        }

        // Gehört der Zielordner diesem Job (_archivemanager/job.txt)? Sonst RunFailed, ohne etwas zu ändern.
        // Fehlt die Kennung, wird sie geschrieben (nicht im Probelauf): bei einem neuen Ziel (noch kein
        // Stand) und bei einem Ziel aus der Zeit vor der Kennung, wenn der lokale Stand dort liegt.
        static void CheckOwner(BackupJob job, string root, string state, bool dryRun)
        {
            string path = Path.Combine(root, TargetLayout.Meta, TargetLayout.JobMarker);
            if (File.Exists(path))
            {
                string[] lines;
                try { lines = File.ReadAllText(path, Encoding.UTF8).Replace("\r", "").Split('\n'); }
                catch (Exception ex)
                {
                    throw new RunFailed(L.F("Die Job-Kennung im Zielordner ist nicht lesbar: {0} ({1})", path, ex.Message));
                }
                // Nie überschreiben: eine kaputte Kennung muss der Benutzer ansehen
                if (lines.Length < 2 || lines[0].Trim() != JobMarkerHeader || lines[1].Trim().Length == 0)
                    throw new RunFailed(L.F("Die Job-Kennung im Zielordner ist nicht lesbar: {0} ({1})", path, L.T("unbekanntes Format")));
                string id = lines[1].Trim();
                if (id == job.Id) return;
                string name = lines.Length > 2 ? lines[2].Trim() : "";
                throw new RunFailed(L.F("Der Zielordner gehört zum Job „{0}“ ({1}) – bitte einen eigenen Zielordner wählen.", name, id));
            }

            var stands = TargetStands(root);
            if (stands.Count > 0)
            {
                // Ziel aus der Zeit vor der Kennung: Beweis, dass es diesem Job gehört, ist sein lokaler Stand im Ziel
                StateIndex last = ReadLast(Path.Combine(state, LastFile));
                if (last == null || !stands.Contains(last.Stamp))
                    throw new RunFailed(L.T("Im Zielordner liegt eine Sicherung ohne Job-Kennung – bitte einen eigenen Zielordner wählen."));
            }
            if (dryRun) return;
            // Name nur zur Information (eine Zeile)
            string text = JobMarkerHeader + "\r\n" + job.Id + "\r\n" + (job.Name ?? "").Replace('\r', ' ').Replace('\n', ' ') + "\r\n";
            WriteAtomic(path, s => { var b = new UTF8Encoding(false).GetBytes(text); s.Write(b, 0, b.Length); });
        }

        // Sperrt den Zustandsordner für die Dauer des Laufs; ein zweiter Lauf scheitert sofort.
        static FileStream LockRun(string state)
        {
            try
            {
                return new FileStream(Path.Combine(state, LockFile), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) == 32 || (ex.HResult & 0xFFFF) == 33)
            {
                // ERROR_SHARING_VIOLATION / ERROR_LOCK_VIOLATION: ein anderer Lauf hält die Sperre
                throw new RunFailed(L.T("Lauf läuft bereits"));
            }
        }

        // Lässt sich die Quelldatei jetzt lesen (nicht von einem anderen Programm gesperrt)?
        static bool CanOpen(string path)
        {
            try
            {
                using (new FileStream(Native.Lp(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1)) return true;
            }
            catch (Exception) { return false; }
        }

        // Gleicher Inhalt (byteweise)? Nicht lesbar zählt als verschieden.
        static bool SameContent(string a, string b)
        {
            try
            {
                using (var fa = Native.OpenRead(a))
                using (var fb = Native.OpenRead(b))
                {
                    var ba = new byte[1 << 16];
                    var bb = new byte[1 << 16];
                    while (true)
                    {
                        int na = ReadFull(fa, ba), nb = ReadFull(fb, bb);
                        if (na != nb) return false;
                        if (na == 0) return true;
                        if (!ba.AsSpan(0, na).SequenceEqual(bb.AsSpan(0, na))) return false;
                    }
                }
            }
            catch (Exception) { return false; }
        }

        static int ReadFull(Stream s, byte[] buf)
        {
            int n = 0, r;
            while (n < buf.Length && (r = s.Read(buf, n, buf.Length - n)) > 0) n += r;
            return n;
        }

        // Abschluss: erst das Ziel (Journal, Stand, LIESMICH), dann lokal (letzter.tsv.gz, offen.tsv).
        // Das Journal vor dem Stand: Gibt es im Ziel einen Stand, gibt es auch sein Journal – ein Abbruch
        // dazwischen ließe sonst verschobene Fassungen ohne Eintrag zurück (der nächste Lauf vergibt nach
        // einem schon geschriebenen Stand einen neuen Stempel und schriebe das Journal nicht nach).
        static void Finish(string root, string state, StateIndex newIdx, List<MoveRecord> journal, Progress p, RunReport rep)
        {
            p.Text = L.T("Schreibe Stand …");
            string meta = Path.Combine(root, TargetLayout.Meta);
            if (journal.Count > 0)
                WriteAtomic(Path.Combine(meta, TargetLayout.Moved, rep.Stamp + ".tsv"), s => MoveJournal.Write(s, journal));
            WriteAtomic(Path.Combine(meta, TargetLayout.States, rep.Stamp + ".tsv.gz"), s => newIdx.Write(s));
            string readme = Path.Combine(root, TargetLayout.Readme);
            if (!File.Exists(readme))
                WriteAtomic(readme, s => { var b = new UTF8Encoding(true).GetPreamble(); s.Write(b, 0, b.Length); var t = Encoding.UTF8.GetBytes(ReadmeText); s.Write(t, 0, t.Length); });
            WriteAtomic(Path.Combine(state, LastFile), s => newIdx.Write(s));
            string openPath = Path.Combine(state, OpenFile);
            if (File.Exists(openPath)) File.Delete(openPath);
        }

        // Alle Dateien unterhalb von dir: Rel ('/' als Trenner) → Eintrag. Verknüpfungen werden nicht verfolgt.
        static List<KeyValuePair<string, FsEntry>> ListFiles(string dir)
        {
            var res = new List<KeyValuePair<string, FsEntry>>();
            var todo = new Stack<string>();
            todo.Push("");
            while (todo.Count > 0)
            {
                string rel = todo.Pop();
                int e;
                var list = Native.List(rel.Length == 0 ? dir : Full(dir, rel), out e);
                if (e != 0) throw new RunFailed(L.F("Ordner nicht lesbar: {0} ({1})", Full(dir, rel), Native.ErrText(e)));
                foreach (var fe in list)
                {
                    string r = rel.Length == 0 ? fe.Name : rel + "/" + fe.Name;
                    if (fe.IsLink) continue;
                    if (fe.IsDir) todo.Push(r);
                    else res.Add(new KeyValuePair<string, FsEntry>(r, fe));
                }
            }
            return res;
        }

        static readonly Regex AttemptLine = new Regex(@"^Attempt \d+/\d+ failed with \d+ errors", RegexOptions.CultureInvariant);

        // Startet rclone mit einer Dateiliste. Abbruch oder nicht zuzuordnende Fehler beenden den Lauf.
        static RcloneResult RunRclone(Rclone rc, Progress p, string listPath, List<string> lines,
            string verb, string from, string to, RunReport rep)
        {
            if (p.Cancel) throw new OperationCanceledException();
            var sb = new StringBuilder();
            foreach (var l in lines) sb.Append(l).Append('\n');
            File.WriteAllText(listPath, sb.ToString(), new UTF8Encoding(false));
            try
            {
                return Call(rc, p, new List<string> { verb, from, to, "--files-from-raw", listPath, "--no-traverse" }, rep);
            }
            finally { try { File.Delete(listPath); } catch (Exception) { } }
        }

        // Startet rclone. Abbruch oder nicht zuzuordnende Fehler beenden den Lauf.
        static RcloneResult Call(Rclone rc, Progress p, List<string> args, RunReport rep)
        {
            if (p.Cancel) throw new OperationCanceledException();
            var r = rc.Run(args, p);
            rep.Bytes += r.Bytes;
            if (r.ExitCode == -1) throw new OperationCanceledException();
            if (r.ExitCode != 0)
            {
                // Fehler einzelner Dateien (object gesetzt) sind Warnungen; alles andere ist ein schwerer Fehler.
                bool unexplained = r.FailedRel.Count == 0;
                foreach (var e in r.Errors)
                {
                    if (AttemptLine.IsMatch(e)) continue;
                    bool own = false;
                    foreach (var f in r.FailedRel) if (e.StartsWith(f + ": ", StringComparison.Ordinal)) { own = true; break; }
                    if (!own) { unexplained = true; break; }
                }
                if (unexplained)
                    throw new RunFailed(L.F("rclone meldet einen Fehler ({0}): {1}", r.ExitCode,
                        r.Errors.Count > 0 ? string.Join(" | ", r.Errors) : L.T("ohne Meldung")));
            }
            return r;
        }

        // Gruppiert nach Quellname (erstes Segment von Rel), Reihenfolge wie vorgefunden.
        static List<KeyValuePair<string, List<T>>> ByPrefix<T>(IEnumerable<T> items, Func<T, string> rel)
        {
            var res = new List<KeyValuePair<string, List<T>>>();
            var map = new Dictionary<string, List<T>>(StringComparer.Ordinal);
            foreach (var it in items)
            {
                string r = rel(it);
                string q = r.Substring(0, r.IndexOf('/'));
                List<T> l;
                if (!map.TryGetValue(q, out l)) { l = new List<T>(); map[q] = l; res.Add(new KeyValuePair<string, List<T>>(q, l)); }
                l.Add(it);
            }
            return res;
        }

        /// <summary>Nur für Tests: ersetzt das Auflisten der Quellordner (null = Dateisystem).
        /// Statisch: Tests, die BackupRunner.Run aufrufen, müssen zur xUnit-Collection "BackupPaths" gehören.</summary>
        internal static Func<string, List<FsEntry>> TestLister;

        // Stempel eines neuen Laufs: nie gleich oder kleiner als der letzte (zwei Läufe in derselben
        // Sekunde, Uhr zurückgestellt) und nie einer, den das Ziel schon kennt – sonst würden
        // versionen/<Stempel>, staende und verschoben eines früheren Laufs überschrieben.
        static string NextStamp(DateTime now, StateIndex last, string root)
        {
            var t = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second);
            DateTime lt;
            if (last != null && DateTime.TryParseExact(last.Stamp, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out lt)
                && t <= lt) t = lt.AddSeconds(1);
            string states = Path.Combine(root, TargetLayout.Meta, TargetLayout.States);
            string versions = Path.Combine(root, TargetLayout.Versions);
            while (true)
            {
                string s = t.ToString(StampFormat, CultureInfo.InvariantCulture);
                if (!File.Exists(Path.Combine(states, s + ".tsv.gz")) && !Directory.Exists(Path.Combine(versions, s))) return s;
                t = t.AddSeconds(1);
            }
        }

        // Zulässige Abweichung der Änderungszeit im Ziel (FILETIME, 100 ns): FAT32 speichert nur
        // 2-Sekunden-Schritte, manche NAS/SMB-Freigaben runden ähnlich grob. Die Größe muss genau stimmen.
        const long TimeTolerance = 2 * 10000000L;

        // Gleiche Fassung? Größe genau, Zeit bis auf TimeTolerance.
        internal static bool SameVersion(long sizeA, long timeA, long sizeB, long timeB)
        {
            return sizeA == sizeB && Math.Abs(timeA - timeB) <= TimeTolerance;
        }

        // Liegt unter path eine Datei mit dieser Größe und (bis auf TimeTolerance) dieser Änderungszeit?
        static bool Matches(string path, long size, long writeTime)
        {
            uint attr; long s, wt; int e;
            return Native.GetInfo(path, out attr, out s, out wt, out e) && (attr & 0x10) == 0 && SameVersion(s, wt, size, writeTime);
        }

        // "Q/a/b.txt" → "a/b.txt"
        static string Strip(string rel) { return rel.Substring(rel.IndexOf('/') + 1); }

        // "Q/a/b.txt" → "Q"
        static string Prefix(string rel) { return rel.Substring(0, rel.IndexOf('/')); }

        static string Full(string dir, string rel) { return Native.Join(dir, rel.Replace('/', '\\')); }

        // Schreibt über eine temporäre Datei im selben Ordner; die endgültige Datei ist nie halb geschrieben.
        static void WriteAtomic(string path, Action<Stream> write)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp";
            using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                write(f);
                f.Flush(true);
            }
            File.Move(tmp, path, true);
        }
    }
}
