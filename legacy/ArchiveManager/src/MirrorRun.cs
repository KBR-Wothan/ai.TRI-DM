using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ToxArchiv
{
    /// <summary>
    /// Sicherungslauf in der Ablageart „Spiegel“ (Spec 5.2a). Das Ziel ist eine genaue Lesekopie der Quellen: jede Quelle
    /// als Ordner mit ihrem festen Namen direkt im Zielordner (&lt;Ziel&gt;/&lt;Quellname&gt;/…), dazu genau eine
    /// Verwaltungsdatei (TargetLayout.MirrorMarker) mit der Bindung an den Auftrag, dem Stempel des letzten abgeschlossenen
    /// Laufs und einem Lesetext. Keine Versionen, keine Stände und keine Protokolle am Ziel; der lokale Zustand
    /// (letzter.tsv.gz, abgleich.txt) liegt wie bei der Zeitreise im Datenordner. Jeder Zugriff aufs Ziel geht über TargetFs
    /// bzw. dessen rclone, nie ein Aufruf je Datei.
    ///
    /// Regulärer Lauf: Vergleich der Quellen mit dem lokalen Stand, ohne das Ziel aufzulisten – erst löschen (in der Quelle
    /// gelöschte Dateien, alte Schreibweise umbenannter), dann neue und geänderte kopieren (je ein Aufruf mit Dateiliste) und
    /// den Erfolg mit einer gebündelten Abfrage prüfen. Abgleichlauf: rclone sync je Quelle ohne Versionsordner; was rclone
    /// dabei an Dateien tut, die sich laut lokalem Stand nicht geändert haben, wich am Ziel ab („am Ziel korrigiert“).
    ///
    /// Ausgeschlossenes (Muster, beim Einlesen übersprungen, Nur-online-Platzhalter, nicht lesbare Ordner) wird am Ziel nie
    /// gelöscht – im regulären Lauf wie im Abgleich (dort über dieselbe Filterdatei wie bei der Zeitreise).
    ///
    /// Der Stand (letzter.tsv.gz) führt, was nach dem Wissen des Laufs am Ziel liegt. Konnte eine Datei nicht übertragen
    /// werden, steht dort die Fassung, die tatsächlich am Ziel liegt (oder keine): Der nächste Lauf überträgt sie erneut,
    /// und verschwindet sie in der Quelle, löscht er sie auch am Ziel.
    /// </summary>
    internal static class MirrorRunner
    {
        // Erste Zeile der Verwaltungsdatei (Format, Version) und Schlüssel der Stempelzeile
        const string Header = "#CSAM-MIRROR 1", StandKey = "stand=";

        // Lesetext, fest und bewusst nicht übersetzt (jeder Leser am Ziel sieht dasselbe). {0} Auftrag, {1} Stand
        const string ReaderDe = "Automatisch erstellte Kopie (CSS ArchiveManager, Auftrag „{0}“), Stand {1}. Nur lesen – Änderungen in diesem Ordner werden beim nächsten Abgleich überschrieben.";
        const string ReaderEn = "Automatically created copy (CSS ArchiveManager, job \"{0}\"), as of {1}. Read only – changes in this folder are overwritten by the next full run.";

        /// <summary>Führt den Lauf aus, nachdem BackupRunner das Ziel geprüft (Check) und die Sperren geholt hat. Fehler
        /// werfen eine Ausnahme (BackupRunner.RunFailed, TargetException …), die BackupRunner auswertet. rep.Stamp bleibt
        /// leer, bis die Bindung geprüft ist.</summary>
        internal static void Run(BackupJob job, TargetFs fs, string state, RunOptions o, Progress p, RunReport rep)
        {
            var d = new BackupRunner.Dest(fs, fs.Rc, fs.Kind, rep);

            // 1. Gehört der Zielordner diesem Auftrag? Vor jeder Änderung.
            string stand = CheckOwner(job, d, o);

            // 2. Abgleich: angefordert, kein lokaler Stand (erster Lauf, Datenordner geleert) oder ein abgebrochener
            // Abgleich wartet. Der reguläre Lauf vertraut dem lokalen Stand und schaut nicht ins Ziel – trägt die
            // Verwaltungsdatei einen anderen Stempel (Ziel geleert oder neu gebunden, lokaler Datenordner aus einer alten
            // Sicherung, abgebrochener erster Lauf …), passt beides nicht zusammen.
            StateIndex last = BackupRunner.ReadLast(Path.Combine(state, BackupRunner.LastFile));
            rep.Full = o.Full || last == null || File.Exists(Path.Combine(state, BackupRunner.FullMark));
            if (last != null && stand != last.Stamp)
            {
                rep.Warnings.Add(L.T("Ziel passt nicht zum lokalen Stand – Abgleichlauf"));
                rep.Full = true;
            }
            rep.Stamp = NextStamp(o.Now, last, stand);
            if (rep.Full) RunFull(job, d, state, last, o, p, rep);
            else RunRegular(job, d, state, last, o, p, rep);
        }

        // Regulärer Lauf. Fehler werfen eine Ausnahme; dann bleiben Verwaltungsdatei und letzter.tsv.gz unverändert, und der
        // nächste Lauf wiederholt, was fehlt (Kopieren und Löschen lassen sich gefahrlos wiederholen).
        static void RunRegular(BackupJob job, BackupRunner.Dest d, string state, StateIndex last, RunOptions o, Progress p, RunReport rep)
        {
            var sc = BackupRunner.ScanSources(job, last.Files, p, rep);
            var cs = ChangeSet.Diff(sc.LastForDiff, sc.Now);
            var kept = KeepExcluded(cs, sc, BackupRunner.SyncScope(job, sc));
            BackupRunner.Count(cs, sc, rep);
            if (o.DryRun)
            {
                BackupRunner.Plan(cs, rep);
                return;
            }
            string listPath = Path.Combine(state, BackupRunner.ListFile);

            // 1. Erst löschen: in der Quelle gelöschte Dateien (auch die entfernter Quellen) und die alte Schreibweise
            // umbenannter. Sonst behielte ein Ziel ohne Unterscheidung der Schreibweise (Windows, Dropbox, OneDrive) beim
            // Kopieren den alten Namen, und Google Drive hätte beide.
            var del = new List<string>();
            foreach (var lo in cs.Deleted) if (!lo.Online) del.Add(lo.Rel);
            foreach (var n in cs.Changed)
            {
                var old = cs.LastOf(n.Rel);
                if (!string.Equals(old.Rel, n.Rel, StringComparison.Ordinal)) del.Add(old.Rel);
            }
            var notDeleted = Delete(d, p, listPath, del, rep);
            RemoveSourceFolders(d, p, sc, last.Files, rep);

            // 2. Neue und geänderte Dateien kopieren, Erfolg am Ziel prüfen
            var files = new List<IndexEntry>(cs.New);
            files.AddRange(cs.Changed);
            var at = Copy(d, p, listPath, sc, files, rep);
            if (o.FailAfter == "copy") throw new BackupRunner.RunFailed("FailAfter=copy");

            // 3. Neuer Stand
            var newIdx = new StateIndex { Stamp = rep.Stamp };
            foreach (var n in cs.Unchanged) newIdx.Files[n.Rel] = cs.LastOf(n.Rel) ?? n;    // alter Eintrag mit Prüfsumme
            foreach (var n in cs.Online)
            {
                // Platzhalter: die bisherige Fassung bleibt am Ziel und im Stand
                var lo = cs.LastOf(n.Rel);
                if (lo != null && !lo.Online) newIdx.Files[lo.Rel] = lo;
            }
            foreach (var c in sc.Carried) newIdx.Files[c.Rel] = c;      // nicht lesbare Quellen und Ordner: unverändert
            foreach (var lo in kept) newIdx.Files[lo.Rel] = lo;          // nur ausgeschlossen: bleibt am Ziel
            foreach (var lo in cs.Deleted)
                if (notDeleted.Contains(lo.Rel)) newIdx.Files[lo.Rel] = lo;     // liegt noch am Ziel: nächster Lauf
            var sent = Settle(files, cs, at, newIdx, rep);
            Hash(job, sc, sent, last.Files, p, rep);

            // 4. Erst das Ziel, dann lokal abschließen
            Finish(d, job, state, newIdx, p, rep);
        }

        // Abgleichlauf: rclone sync je Quelle in ihren Ordner am Ziel, ohne Versionsordner. Fehler werfen eine Ausnahme;
        // dann bleiben Verwaltungsdatei und letzter.tsv.gz unverändert, abgleich.txt bleibt liegen, und der nächste Lauf ist
        // wieder ein Abgleich.
        static void RunFull(BackupJob job, BackupRunner.Dest d, string state, StateIndex last, RunOptions o, Progress p, RunReport rep)
        {
            var lastFiles = last != null ? last.Files : new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase);
            var sc = BackupRunner.ScanSources(job, lastFiles, p, rep);
            var cs = ChangeSet.Diff(sc.LastForDiff, sc.Now);
            var kept = KeepExcluded(cs, sc, BackupRunner.SyncScope(job, sc));
            BackupRunner.Count(cs, sc, rep);
            if (o.DryRun)
            {
                BackupRunner.Plan(cs, rep);
                return;
            }

            // Vor der ersten Änderung am Ziel: Bricht der Lauf ab, ist auch der nächste ein Abgleich
            string markPath = Path.Combine(state, BackupRunner.FullMark);
            BackupRunner.WriteLocalAtomic(markPath, s => { var b = Encoding.UTF8.GetBytes(rep.Stamp); s.Write(b, 0, b.Length); });

            // Quellen, die nicht mehr zum Auftrag gehören (der Abgleich fasst ihren Ordner nicht an): nur die Dateien aus dem
            // letzten Stand entfernen, dann den Ordner, wenn darin nichts anderes liegt
            var names = Names(sc);
            var removed = new List<string>();
            foreach (var lo in cs.Deleted)
                if (!lo.Online && !names.Contains(BackupRunner.Prefix(lo.Rel))) removed.Add(lo.Rel);
            var notDeleted = Delete(d, p, Path.Combine(state, BackupRunner.ListFile), removed, rep);
            RemoveSourceFolders(d, p, sc, lastFiles, rep);

            // Was sich laut lokalem Stand geändert hat; jede andere Datei, die rclone anfasst, wich am Ziel ab
            var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in cs.New) expected.Add(n.Rel);
            foreach (var n in cs.Changed)
            {
                expected.Add(n.Rel);
                expected.Add(cs.LastOf(n.Rel).Rel);
            }
            foreach (var lo in cs.Deleted) expected.Add(lo.Rel);

            // Abgleich je Quelle
            string filterPath = Path.Combine(state, BackupRunner.FilterFile);
            var synced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var corrected = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            p.Text = L.T("Gleiche Ziel mit der Quelle ab …");
            foreach (var src in sc.Sources)
            {
                // Nicht lesbare Quelle: kein Abgleich, sonst gälte ihr ganzer Inhalt als gelöscht
                if (!src.Readable || src.Unreadable.Contains("")) continue;
                File.WriteAllText(filterPath, BackupRunner.SyncFilter(sc, src), new UTF8Encoding(false));
                RcloneResult r;
                try
                {
                    // --retries 1: ein Dateifehler wiederholte sonst den ganzen Abgleich dreimal; der nächste Lauf versucht
                    // es ohnehin erneut
                    r = BackupRunner.Call(d, p, new List<string> { "sync", src.Root, d.Fs.Address(src.Name),
                        "--filter-from", filterPath, "--ignore-case", "--fix-case", "--retries", "1" }, rep);
                }
                finally { try { File.Delete(filterPath); } catch (Exception) { } }
                synced.Add(src.Name);
                // z. B. „not deleting files as there were IO errors“: Löschungen holt der nächste Lauf nach
                if (r.ExitCode != 0)
                    rep.Warnings.Add(L.F("rclone meldet Fehler beim Abgleich von „{0}“: {1}", src.Name, RcloneErrors.Detail(r)));
                foreach (var a in r.Actions)
                {
                    string rel = src.Name + "/" + a.Key;
                    if (IsFileAction(a.Value) && !expected.Contains(rel) && seen.Add(rel)) corrected.Add(rel);
                }
            }
            corrected.Sort(StringComparer.Ordinal);
            rep.CorrectedRels.AddRange(corrected);
            rep.Corrected = corrected.Count;
            if (o.FailAfter == "sync") throw new BackupRunner.RunFailed("FailAfter=sync");

            // Neuer Stand, am Ziel geprüft: je abgeglichener Quelle eine Auflistung ihres Ordners (der Abgleich hat ihn
            // ohnehin ganz gelesen). Liegt eine Fassung des letzten Stands noch genau so dort? Ordner ohne Abgleich (nicht
            // lesbare Quelle): unverändert.
            var at = new Dictionary<string, TargetEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var q in synced)
                foreach (var kv in d.List(q, true))
                    if (!kv.Value.IsDir) at[q + "/" + kv.Key] = kv.Value;
            Func<IndexEntry, bool> there = e => !synced.Contains(BackupRunner.Prefix(e.Rel)) || BackupRunner.Matches(at, e.Rel, e.Size, e.WriteTime);

            var newIdx = new StateIndex { Stamp = rep.Stamp };
            var files = new List<IndexEntry>();
            foreach (var n in sc.Now)
            {
                if (!n.Online)
                {
                    files.Add(n);
                    continue;
                }
                // Platzhalter: die bisherige Fassung bleibt am Ziel (Filterdatei) und im Stand
                var lo = cs.LastOf(n.Rel);
                if (lo != null && !lo.Online && there(lo)) newIdx.Files[lo.Rel] = lo;
            }
            foreach (var c in sc.Carried) if (there(c)) newIdx.Files[c.Rel] = c;
            foreach (var lo in kept) if (there(lo)) newIdx.Files[lo.Rel] = lo;
            foreach (var lo in cs.Deleted)
            {
                if (lo.Online) continue;
                // Datei einer entfernten Quelle, nicht gelöscht: nächster Lauf
                if (notDeleted.Contains(lo.Rel)) newIdx.Files[lo.Rel] = lo;
                // rclone löscht nach einem Dateifehler gar nichts: Liegt die Datei noch am Ziel, bleibt sie im Stand, und der
                // nächste Lauf entfernt sie
                else if (synced.Contains(BackupRunner.Prefix(lo.Rel)) && BackupRunner.Matches(at, lo.Rel, lo.Size, lo.WriteTime))
                {
                    newIdx.Files[lo.Rel] = lo;
                    rep.Warnings.Add(L.F("Löschung steht aus, die Datei bleibt bis zum nächsten Lauf am Ziel: {0}", lo.Rel));
                }
            }
            var sent = Settle(files, cs, at, newIdx, rep);
            Hash(job, sc, sent, lastFiles, p, rep);

            Finish(d, job, state, newIdx, p, rep);
            if (File.Exists(markPath)) File.Delete(markPath);
        }

        // Gehört der Zielordner diesem Auftrag (Verwaltungsdatei)? Rückgabe: Stempel aus "stand=" ("" = noch kein Lauf
        // abgeschlossen); null = es gab keine Verwaltungsdatei – dann ist sie jetzt geschrieben (Probelauf: das Ziel gilt
        // als frei). Sonst RunFailed, ohne etwas zu ändern: fremder Auftrag; nicht lesbare Datei (nie überschreiben – der
        // Benutzer muss sie ansehen); beim ersten Lauf ein nicht leerer Ordner mit dem Namen einer Quelle (R23).
        static string CheckOwner(BackupJob job, BackupRunner.Dest d, RunOptions o)
        {
            const string rel = TargetLayout.MirrorMarker;
            string path = d.Fs.Display(rel);
            byte[] raw;
            // Fehlt die Datei, gilt "<rel>.tmp" (Abbruch beim Ersetzen zwischen Löschen und Umbenennen, R13). Anmeldung
            // abgelaufen u. ä. (erkannte Fehlerart) beendet den Lauf mit diesem Ergebnis.
            try { raw = d.Fs.Read(rel); }
            catch (TargetException ex) when (ex.Problem == RcloneProblem.None)
            {
                throw new BackupRunner.RunFailed(L.F("Die Verwaltungsdatei im Zielordner ist nicht lesbar: {0} ({1})", path, ex.Message));
            }
            if (raw != null)
            {
                string[] lines = BackupRunner.Decode(raw).Replace("\r", "").Split('\n');
                if (lines.Length < 4 || lines[0].Trim() != Header || lines[1].Trim().Length == 0
                    || !lines[3].Trim().StartsWith(StandKey, StringComparison.Ordinal))
                    throw new BackupRunner.RunFailed(L.F("Die Verwaltungsdatei im Zielordner ist nicht lesbar: {0} ({1})", path, L.T("unbekanntes Format")));
                string id = lines[1].Trim();
                if (id != job.Id)
                    throw new BackupRunner.RunFailed(L.F("Der Zielordner gehört zum Job „{0}“ ({1}) – bitte einen eigenen Zielordner wählen.", lines[2].Trim(), id));
                return lines[3].Trim().Substring(StandKey.Length).Trim();
            }

            // Erster Lauf auf dieses Ziel (R23): Ein Ordner mit dem Namen einer Quelle, in dem schon etwas liegt, gehört
            // jemand anderem – der Abgleich löschte dort alles, was nicht in der Quelle ist. Andere Namen in der Zielwurzel
            // fasst der Spiegel nie an. (Eine Auflistung der Zielwurzel ohne Unterordner, je gleichnamigem Ordner eine
            // seiner obersten Ebene.)
            var root = d.List("", false);
            var taken = new List<string>();
            foreach (var s in job.Sources)
            {
                TargetEntry e;
                if (root.TryGetValue(s.Name, out e) && e.IsDir && d.List(s.Name, false).Count > 0) taken.Add(s.Name);
            }
            if (taken.Count > 0)
                throw new BackupRunner.RunFailed(L.F("Im Zielordner gibt es schon einen Ordner mit dem Namen einer Quelle, und er ist nicht leer: {0} – bitte ihn leeren oder einen anderen Zielordner wählen.", string.Join(", ", taken)));
            if (!o.DryRun) WriteMarker(d, job, "", o.Now);
            return null;
        }

        // Schreibt die Verwaltungsdatei (UTF-8 mit BOM wie LIESMICH.txt, damit der Editor von Windows die Umlaute des
        // Lesetexts sicher erkennt; gelesen wird mit und ohne BOM; CRLF). stand: Stempel des abgeschlossenen Laufs oder "".
        static void WriteMarker(BackupRunner.Dest d, BackupJob job, string stand, DateTime asOf)
        {
            // Name nur zur Information (eine Zeile)
            string name = (job.Name ?? "").Replace('\r', ' ').Replace('\n', ' ');
            const string nl = "\r\n";
            string text = Header + nl + job.Id + nl + name + nl + StandKey + stand + nl + nl
                + string.Format(CultureInfo.InvariantCulture, ReaderDe, name, asOf.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)) + nl + nl
                + string.Format(CultureInfo.InvariantCulture, ReaderEn, name, asOf.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)) + nl;
            var enc = new UTF8Encoding(true);
            d.Fs.WriteAtomic(TargetLayout.MirrorMarker, BackupRunner.Bytes(s =>
            {
                var b = enc.GetPreamble();
                s.Write(b, 0, b.Length);
                b = enc.GetBytes(text);
                s.Write(b, 0, b.Length);
            }));
        }

        // Abschluss: erst die Verwaltungsdatei am Ziel (neuer Stempel), dann lokal letzter.tsv.gz. Bricht es dazwischen ab,
        // passen beide nicht zusammen, und der nächste Lauf gleicht ab.
        static void Finish(BackupRunner.Dest d, BackupJob job, string state, StateIndex newIdx, Progress p, RunReport rep)
        {
            p.Text = L.T("Schreibe Stand …");
            DateTime asOf = DateTime.ParseExact(rep.Stamp, BackupRunner.StampFormat, CultureInfo.InvariantCulture);
            WriteMarker(d, job, rep.Stamp, asOf);
            BackupRunner.WriteLocalAtomic(Path.Combine(state, BackupRunner.LastFile), s => newIdx.Write(s));
        }

        // Stempel des Laufs (lokaler Stand, Protokoll, Verwaltungsdatei): nie gleich oder kleiner als der letzte lokale oder
        // der am Ziel (zwei Läufe in derselben Sekunde, Uhr zurückgestellt).
        static string NextStamp(DateTime now, StateIndex last, string stand)
        {
            var t = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second);
            foreach (var s in new[] { last != null ? last.Stamp : null, stand })
            {
                DateTime lt;
                if (s != null && DateTime.TryParseExact(s, BackupRunner.StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out lt)
                    && t <= lt) t = lt.AddSeconds(1);
            }
            return t.ToString(BackupRunner.StampFormat, CultureInfo.InvariantCulture);
        }

        static HashSet<string> Names(BackupRunner.Scanned sc)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in sc.Sources) names.Add(s.Name);
            return names;
        }

        // In der Quelle nicht mehr eingelesen, aber nur ausgeschlossen (Muster; übersprungen, z. B. Datenmüll, der noch in
        // der Quelle liegt): Die Datei bleibt am Ziel und im Stand – wie im Abgleich, dessen Filterdatei sie ausnimmt
        // (AN-06). Sie zählt nicht als gelöscht; Rückgabe: diese Einträge. Dateien entfernter Quellen werden gelöscht.
        static List<IndexEntry> KeepExcluded(ChangeSet cs, BackupRunner.Scanned sc, Func<string, bool> touchedBySync)
        {
            var names = Names(sc);
            var kept = new List<IndexEntry>();
            cs.Deleted.RemoveAll(lo =>
            {
                if (!names.Contains(BackupRunner.Prefix(lo.Rel)) || touchedBySync(lo.Rel)) return false;
                kept.Add(lo);
                return true;
            });
            return kept;
        }

        // Entfernt Dateien am Ziel (ein rclone delete mit Dateiliste von der Zielwurzel aus, wie TargetFs.Delete, aber über
        // den gemeinsamen Call: Fehler einzelner Dateien sind Warnungen, Kontofehler beenden den Lauf; fehlende werden
        // übergangen) und prüft das Ergebnis am Ziel (eine Abfrage). Rückgabe: was noch daliegt – bleibt im Stand, der
        // nächste Lauf versucht es erneut.
        static HashSet<string> Delete(BackupRunner.Dest d, Progress p, string listPath, List<string> rels, RunReport rep)
        {
            var left = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (rels.Count == 0) return left;
            p.Text = L.T("Entferne gelöschte Dateien am Ziel …");
            var r = BackupRunner.RunWithList(d, p, listPath, rels, new List<string> { "delete", d.Fs.Address("") }, rep);
            foreach (var f in r.FailedRel) left.Add(f);
            var still = d.Stat("", rels.FindAll(rel => !left.Contains(rel)));
            foreach (var rel in rels)
            {
                TargetEntry e;
                if (still.TryGetValue(rel, out e) && !e.IsDir) left.Add(rel);
                if (left.Contains(rel)) rep.Warnings.Add(L.F("Datei am Ziel nicht gelöscht: {0}", rel));
            }
            return left;
        }

        // Quellen, die nicht mehr zum Auftrag gehören: Ihre Dateien aus dem letzten Stand hat der Lauf eben entfernt. Ihr
        // Ordner kommt weg, wenn darin sonst nichts liegt (leere Unterordner zählen nicht); fremde Dateien bleiben samt ihren
        // Ordnern. Nur wenn es solche Quellen gibt: eine Auflistung der Zielwurzel (ohne Unterordner), je Ordner ein rmdirs.
        static void RemoveSourceFolders(BackupRunner.Dest d, Progress p, BackupRunner.Scanned sc, Dictionary<string, IndexEntry> lastFiles, RunReport rep)
        {
            var names = Names(sc);
            var gone = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var lo in lastFiles.Values)
            {
                string q = BackupRunner.Prefix(lo.Rel);
                if (!names.Contains(q) && seen.Add(q)) gone.Add(q);
            }
            if (gone.Count == 0) return;
            var root = d.List("", false);
            foreach (var q in gone)
            {
                TargetEntry e;
                if (!root.TryGetValue(q, out e) || !e.IsDir) continue;
                if (p.Cancel) throw new OperationCanceledException();
                var r = d.Rc.Run(new List<string> { "rmdirs", d.Fs.Address(q), "--retries", "1" }, p);
                if (r.ExitCode == -1) throw new OperationCanceledException();
                if (r.ExitCode == 0) continue;
                // Anmeldung abgelaufen, nicht erreichbar u. ä. beendet den Lauf; sonst bleibt nur ein leerer Ordner zurück
                var problem = RcloneErrors.Classify(r);
                if (problem != RcloneProblem.None) throw new BackupRunner.RunFailed(RcloneErrors.Describe(r, problem, d.Kind), problem);
                rep.Warnings.Add(L.F("Ordner am Ziel nicht entfernt: {0} ({1})", q, RcloneErrors.Detail(r)));
            }
        }

        // Kopiert Dateien in den Ordner ihrer Quelle am Ziel (je Quelle ein rclone copy mit Dateiliste) und holt danach Größe
        // und Zeit aller dieser Pfade am Ziel (eine Abfrage). Fehler einzelner Dateien zeigt das Ergebnis der Abfrage.
        static Dictionary<string, TargetEntry> Copy(BackupRunner.Dest d, Progress p, string listPath, BackupRunner.Scanned sc,
            List<IndexEntry> files, RunReport rep)
        {
            if (files.Count == 0) return new Dictionary<string, TargetEntry>(StringComparer.OrdinalIgnoreCase);
            p.Text = L.T("Übertrage Dateien …");
            foreach (var grp in BackupRunner.ByPrefix(files, n => n.Rel))
            {
                var src = sc.Sources.Find(x => x.Name == grp.Key);
                var lines = grp.Value.ConvertAll(n => BackupRunner.Strip(n.Rel));
                BackupRunner.RunWithList(d, p, listPath, lines, new List<string> { "copy", src.Root, d.Fs.Address(src.Name) }, rep);
            }
            return d.Stat("", files.ConvertAll(n => n.Rel));
        }

        // Nimmt übertragene Dateien in den neuen Stand auf – nur, was genau so am Ziel liegt (Größe, Zeit bis auf die
        // Toleranz). Sonst „nicht übertragen“, und im Stand steht, was tatsächlich dort liegt: die bisherige Fassung (ihr
        // Eintrag mit Prüfsumme), eine andere Datei (Größe und Zeit vom Ziel, ohne Prüfsumme) oder nichts. Rückgabe: die
        // übertragenen Einträge (für die Prüfsummen).
        static List<IndexEntry> Settle(List<IndexEntry> files, ChangeSet cs, Dictionary<string, TargetEntry> at, StateIndex newIdx, RunReport rep)
        {
            var sent = new List<IndexEntry>();
            foreach (var n in files)
            {
                if (BackupRunner.Matches(at, n.Rel, n.Size, n.WriteTime))
                {
                    newIdx.Files[n.Rel] = n;
                    sent.Add(n);
                    continue;
                }
                rep.Warnings.Add(L.F("Datei nicht übertragen: {0}", n.Rel));
                TargetEntry e;
                if (!at.TryGetValue(n.Rel, out e) || e.IsDir) continue;
                var old = cs.LastOf(n.Rel);
                if (old != null && !old.Online && BackupRunner.SameVersion(e.Size, e.WriteTime, old.Size, old.WriteTime)) newIdx.Files[n.Rel] = old;
                else newIdx.Files[n.Rel] = new IndexEntry { Rel = n.Rel, Size = e.Size, WriteTime = e.WriteTime, Hash = "" };
            }
            return sent;
        }

        // Prüfsummen der übertragenen Dateien: aus dem letzten Stand, wenn Größe und Zeit gleich sind, sonst (job.Hash)
        // aus der Quelle
        static void Hash(BackupJob job, BackupRunner.Scanned sc, List<IndexEntry> sent, Dictionary<string, IndexEntry> lastFiles, Progress p, RunReport rep)
        {
            if (sent.Count == 0) return;
            p.Text = L.T("Berechne Prüfsummen …");
            foreach (var n in sent)
            {
                IndexEntry lo;
                if (lastFiles.TryGetValue(n.Rel, out lo) && !string.IsNullOrEmpty(lo.Hash) && lo.Size == n.Size && lo.WriteTime == n.WriteTime)
                {
                    n.Hash = lo.Hash;
                    continue;
                }
                if (!job.Hash) continue;
                if (p.Cancel) throw new OperationCanceledException();
                var src = sc.Sources.Find(x => x.Name == BackupRunner.Prefix(n.Rel));
                try { n.Hash = "sha256:" + Engine.Sha256Hex(BackupRunner.Full(src.Root, BackupRunner.Strip(n.Rel))); }
                catch (Exception ex)
                {
                    n.Hash = "";
                    rep.Warnings.Add(L.F("Prüfsumme nicht berechnet: {0} ({1})", n.Rel, ex.Message));
                }
            }
        }

        // Info-Meldungen von rclone, mit denen der Abgleich eine Datei am Ziel ändert (mit rclone 1.76.0 geprüft):
        // "Copied (new)", "Copied (replaced existing)", "Deleted", "Updated modification time in destination",
        // "Fixed case by renaming to: …". Nicht: Ordner ("Set directory modification time …", "Removing directory") und die
        // Zwischenschritte von --fix-case ("Moved (server-side) to: …").
        static bool IsFileAction(string msg)
        {
            msg = msg ?? "";
            return msg.StartsWith("Copied", StringComparison.Ordinal) || msg == "Deleted"
                || msg.StartsWith("Updated modification time", StringComparison.Ordinal)
                || msg.StartsWith("Fixed case", StringComparison.Ordinal);
        }
    }
}
