using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Aitri.Resilienz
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
    ///
    /// Verwaltungsdatei (UTF-8 mit BOM, CRLF; Format des Plans, dazu nach R24 die Zeile "quellen="):
    /// <code>
    /// #CSAM-MIRROR 1
    /// &lt;jobId&gt;
    /// &lt;Auftragsname&gt;
    /// stand=&lt;Stempel des letzten abgeschlossenen Laufs oder leer&gt;
    /// quellen=&lt;Name&gt;|&lt;Name&gt;   (beanspruchte Quellordner; fehlt die Zeile: ältere Datei)
    ///
    /// &lt;Lesetext Deutsch&gt;
    ///
    /// &lt;Lesetext Englisch&gt;
    /// </code>
    /// Zielbindung: fremder Auftrag oder unlesbare Datei → Lauf scheitert ohne Änderung; eine Sicherung mit Zeitreise im
    /// selben Ordner (_archivemanager/job.txt) ebenso (R25). In den Ordner einer Quelle schreibt der Lauf erst, wenn er ihn
    /// beansprucht hat (R24, siehe Claim).
    /// </summary>
    internal static class MirrorRunner
    {
        // Erste Zeile der Verwaltungsdatei (Format, Version) und Schlüssel der Stempel- und der Quellenzeile
        const string Header = "#CSAM-MIRROR 1", StandKey = "stand=", SourcesKey = "quellen=";

        // Lesetext, fest und bewusst nicht übersetzt (jeder Leser am Ziel sieht dasselbe). {0} Auftrag, {1} Stand
        const string ReaderDe = "Automatisch erstellte Kopie (ai.TRI, Auftrag „{0}“), Stand {1}. Nur lesen – Änderungen in diesem Ordner werden beim nächsten Abgleich überschrieben.";
        const string ReaderEn = "Automatically created copy (ai.TRI, job \"{0}\"), as of {1}. Read only – changes in this folder are overwritten by the next full run.";

        // Was die Verwaltungsdatei über das Ziel sagt
        sealed class Marker
        {
            // Stempel aus "stand=": null = es gibt keine Verwaltungsdatei, "" = noch kein Lauf abgeschlossen
            public string Stand;
            // beanspruchte Quellordner (ohne Groß-/Kleinschreibung); null = ältere Datei ohne "quellen=": dann gelten
            // Ordner, die es am Ziel schon gibt, als beansprucht
            public HashSet<string> Sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Nur ohne Verwaltungsdatei: die Auflistung der Zielwurzel aus CheckOwner samt doppelter Namen, für Claim
            public Dictionary<string, TargetEntry> Root;
            public List<string> RootDuplicates;
        }

        /// <summary>Führt den Lauf aus, nachdem BackupRunner Quellnamen (R26) und Ziel geprüft (Check) und die Sperren
        /// geholt hat. Fehler werfen eine Ausnahme (BackupRunner.RunFailed, TargetException …), die BackupRunner auswertet.
        /// rep.Stamp bleibt leer, bis die Bindung geprüft ist.</summary>
        internal static void Run(BackupJob job, TargetFs fs, string state, RunOptions o, Progress p, RunReport rep)
        {
            var d = new BackupRunner.Dest(fs, fs.Rc, fs.Kind, rep);

            // 1. Gehört der Zielordner diesem Auftrag? Vor jeder Änderung. (Schreibt nichts; die Verwaltungsdatei entsteht
            // bzw. ändert sich erst, wenn der Lauf einen Quellordner beansprucht, und am Ende.)
            var m = CheckOwner(job, d);
            string stand = m.Stand;
            // Halbe Dateien eines hart beendeten Laufs (I5) – vor allem anderen, nicht im Probelauf
            if (!o.DryRun) BackupRunner.CleanPartial(d, state);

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
            // Den Stempel setzen RunRegular/RunFull erst, wenn auch die Quellordner beansprucht sind (Claim gehört zur Bindung)
            string stamp = NextStamp(o.Now, last, stand);
            if (rep.Full) RunFull(job, d, state, last, m, stamp, o, p, rep);
            else RunRegular(job, d, state, last, m, stamp, o, p, rep);
        }

        // Regulärer Lauf. Fehler werfen eine Ausnahme; dann bleiben Verwaltungsdatei und letzter.tsv.gz unverändert, und der
        // nächste Lauf wiederholt, was fehlt (Kopieren und Löschen lassen sich gefahrlos wiederholen).
        static void RunRegular(BackupJob job, BackupRunner.Dest d, string state, StateIndex last, Marker m, string stamp, RunOptions o, Progress p, RunReport rep)
        {
            var sc = BackupRunner.ScanSources(job, last.Files, p, rep);
            var cs = ChangeSet.Diff(sc.LastForDiff, sc.Now);
            var kept = KeepExcluded(cs, sc, BackupRunner.SyncScope(job, sc));
            BackupRunner.Count(cs, sc, rep);
            Claim(job, d, sc, m, o);
            rep.Stamp = stamp;
            if (o.DryRun)
            {
                Plan(cs, Deletes(cs), rep);
                return;
            }
            string listPath = Path.Combine(state, BackupRunner.ListFile);

            // 1. Erst löschen: in der Quelle gelöschte Dateien (auch die entfernter Quellen) und die alte Schreibweise
            // umbenannter. Sonst behielte ein Ziel ohne Unterscheidung der Schreibweise (Windows, Dropbox, OneDrive) beim
            // Kopieren den alten Namen, und Google Drive hätte beide.
            var notDeleted = Delete(d, p, listPath, Deletes(cs), rep);
            RemoveSourceFolders(d, p, sc, last.Files, rep);

            // 2. Neue und geänderte Dateien kopieren, Erfolg am Ziel prüfen
            var files = new List<IndexEntry>(cs.New);
            files.AddRange(cs.Changed);
            var at = Copy(d, p, state, sc, files, rep);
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
            Finish(d, job, state, newIdx, m, p, rep);
        }

        // Abgleichlauf: rclone sync je Quelle in ihren Ordner am Ziel, ohne Versionsordner. Fehler werfen eine Ausnahme;
        // dann bleiben Verwaltungsdatei und letzter.tsv.gz unverändert, abgleich.txt bleibt liegen, und der nächste Lauf ist
        // wieder ein Abgleich.
        static void RunFull(BackupJob job, BackupRunner.Dest d, string state, StateIndex last, Marker m, string stamp, RunOptions o, Progress p, RunReport rep)
        {
            var lastFiles = last != null ? last.Files : new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase);
            var sc = BackupRunner.ScanSources(job, lastFiles, p, rep);
            var cs = ChangeSet.Diff(sc.LastForDiff, sc.Now);
            var kept = KeepExcluded(cs, sc, BackupRunner.SyncScope(job, sc));
            BackupRunner.Count(cs, sc, rep);
            Claim(job, d, sc, m, o);
            rep.Stamp = stamp;
            if (o.DryRun)
            {
                Plan(cs, FullDeletes(job, d, sc, cs), rep);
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

            // Abgleich je Quelle. Die Korrekturen kommen je Quelle sofort in den Bericht: Scheitert eine spätere Quelle, stehen
            // die schon gemachten trotzdem im Protokoll dieses Laufs (der nächste Abgleich sähe sie nicht mehr). Scheitert der
            // Abgleich einer Quelle selbst, bringt RunFailed das Ergebnis des Aufrufs mit – auch dessen Korrekturen bis zum
            // Fehler zählen. Nur bei einem Abbruch durch den Benutzer (rclone beendet) gehen die Korrekturen dieser einen
            // Quelle verloren: Call meldet dann nur OperationCanceledException.
            string filterPath = Path.Combine(state, BackupRunner.FilterFile);
            var synced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            p.Text = L.T("Gleiche Ziel mit der Quelle ab …");
            // Gesamtmenge vor dem ersten Abgleich, je Quelle geschätzt; beim ersten Lauf (leerer Zielordner) genau. rclone prüft
            // mit --check-first erst alles und überträgt dann – ab da gilt je Quelle seine feste Summe.
            var estimate = BackupRunner.SyncEstimate(sc, cs);
            long planned = 0;
            foreach (var kv in estimate) planned += kv.Value;
            p.BeginAmounts(planned);
            foreach (var src in sc.Sources)
            {
                // Nicht lesbare Quelle: kein Abgleich, sonst gälte ihr ganzer Inhalt als gelöscht
                if (!src.Readable || src.Unreadable.Contains("")) continue;
                File.WriteAllText(filterPath, BackupRunner.SyncFilter(sc, src, d.Fs.IsLocal), new UTF8Encoding(false));
                RcloneResult r;
                try
                {
                    // --retries 1: ein Dateifehler wiederholte sonst den ganzen Abgleich dreimal; der nächste Lauf versucht
                    // es ohnehin erneut. Die Aktionen von rclone (je Datei) braucht nur dieser Abgleich (Corrections).
                    // --check-first: erst alle Prüfungen, dann die Übertragung – sonst wüchse rclones Gesamtmenge während
                    // der Übertragung (Fortschrittsanzeige).
                    var args = new List<string> { "sync", src.Root, d.Fs.Address(src.Name),
                        "--filter-from", filterPath, "--ignore-case", "--fix-case", "--retries", "1", "--check-first" };
                    args.AddRange(BackupRunner.PartialArgs(d));
                    r = BackupRunner.Transfer(d, state, BackupRunner.PartialRules(src.Name, null),
                        () => BackupRunner.Counted(p, estimate[src.Name], true, () => BackupRunner.Call(d, p, args, rep, true)));
                }
                catch (BackupRunner.RunFailed ex) when (ex.Result != null)
                {
                    Corrections(src.Name, ex.Result, expected, rep);
                    throw;
                }
                finally { try { File.Delete(filterPath); } catch (Exception) { } }
                synced.Add(src.Name);
                Corrections(src.Name, r, expected, rep);
                // z. B. „not deleting files as there were IO errors“: Löschungen holt der nächste Lauf nach
                if (r.ExitCode != 0)
                    rep.Warnings.Add(L.F("rclone meldet Fehler beim Abgleich von „{0}“: {1}", src.Name, RcloneErrors.Detail(r)));
            }
            p.EndAmounts(L.T("Lese den Stand am Ziel …"));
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

            Finish(d, job, state, newIdx, m, p, rep);
            if (File.Exists(markPath)) File.Delete(markPath);
        }

        // Probelauf: geplante Änderungen ("+ " neu, "* " geändert, "- " gelöscht). Gelöscht wird, was der echte Lauf löschte
        // (Deletes bzw. FullDeletes) – die Erstlauf-Bestätigung zeigt diese Zahl, sie darf nicht zu klein sein. rep.Deleted
        // zählt im Probelauf genau diese Pfade.
        static void Plan(ChangeSet cs, List<string> deletes, RunReport rep)
        {
            foreach (var n in cs.New) rep.Planned.Add("+ " + n.Rel);
            foreach (var n in cs.Changed) rep.Planned.Add("* " + n.Rel);
            foreach (var rel in deletes) rep.Planned.Add("- " + rel);
            rep.Deleted = deletes.Count;
        }

        // Was der reguläre Lauf am Ziel löscht: in der Quelle gelöschte Dateien (ohne frühere Platzhalter, die nie am Ziel
        // lagen) und die alte Schreibweise umbenannter Dateien.
        static List<string> Deletes(ChangeSet cs)
        {
            var del = new List<string>();
            foreach (var lo in cs.Deleted) if (!lo.Online) del.Add(lo.Rel);
            foreach (var n in cs.Changed)
            {
                var old = cs.LastOf(n.Rel);
                if (!string.Equals(old.Rel, n.Rel, StringComparison.Ordinal)) del.Add(old.Rel);
            }
            return del;
        }

        // Was der Abgleich am Ziel löscht: die Dateien entfernter Quellen aus dem letzten Stand und je abgeglichener Quelle
        // jede Datei in ihrem Ordner am Ziel, die es in der Quelle nicht gibt (auch nicht in anderer Schreibweise – die passt
        // rclone mit --fix-case an) und die die Filterdatei nicht schützt (SyncScope; halbe Dateien räumt der Lauf ohnehin
        // weg). Liest dafür je Quelle ihren Ordner am Ziel (fehlt er, ist dort nichts zu löschen) – wie rclone sync auch.
        static List<string> FullDeletes(BackupJob job, BackupRunner.Dest d, BackupRunner.Scanned sc, ChangeSet cs)
        {
            var names = Names(sc);
            var del = new List<string>();
            foreach (var lo in cs.Deleted)
                if (!lo.Online && !names.Contains(BackupRunner.Prefix(lo.Rel))) del.Add(lo.Rel);
            // Wie rclone die Namen vergleicht, hängt vom Ziel ab: ohne Groß-/Kleinschreibung (lokal, Netz, OneDrive, Dropbox – eine
            // andere Schreibweise passt --fix-case an) oder genau (Google Drive – die andere Schreibweise wird gelöscht)
            bool ci = d.Fs.CaseInsensitive();
            var now = new HashSet<string>(ci ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (var n in sc.Now) now.Add(n.Rel);
            var scope = BackupRunner.SyncScope(job, sc);
            foreach (var src in sc.Sources)
            {
                if (!src.Readable || src.Unreadable.Contains("")) continue;
                var found = new List<string>();
                var listed = new List<string>();
                foreach (var kv in d.List(src.Name, true))
                    if (!kv.Value.IsDir) listed.Add(string.IsNullOrEmpty(kv.Value.Rel) ? kv.Key : kv.Value.Rel);
                // Die Auflistung führt Namen ohne Groß-/Kleinschreibung; Einträge, die sich nur darin unterscheiden, stehen in
                // Duplicates – bei einem genau vergleichenden Ziel sind auch sie Kandidaten (im Zweifel eher zu viel gezählt)
                if (!ci) listed.AddRange(d.Fs.Duplicates);
                foreach (var key in listed)
                {
                    string rel = src.Name + "/" + key;
                    if (d.Fs.IsLocal && rel.EndsWith(BackupRunner.PartialSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!now.Contains(rel) && scope(rel) && !found.Contains(rel)) found.Add(rel);
                }
                found.Sort(StringComparer.Ordinal);
                del.AddRange(found);
            }
            return del;
        }

        // Korrekturen eines Abgleichs (einer Quelle) in den Bericht: Dateien, die rclone ändert, obwohl sie laut lokalem Stand
        // gleich geblieben sind (expected: alles, was sich geändert hat). Je Quelle sortiert, ohne Doppelte.
        static void Corrections(string source, RcloneResult r, HashSet<string> expected, RunReport rep)
        {
            var seen = new HashSet<string>(rep.CorrectedRels, StringComparer.OrdinalIgnoreCase);
            var add = new List<string>();
            foreach (var a in r.Actions)
            {
                string rel = source + "/" + a.Key;
                if (IsFileAction(a.Value) && !expected.Contains(rel) && seen.Add(rel)) add.Add(rel);
            }
            add.Sort(StringComparer.Ordinal);
            rep.CorrectedRels.AddRange(add);
            rep.Corrected = rep.CorrectedRels.Count;
        }

        // Gehört der Zielordner diesem Auftrag? Liest nur. RunFailed, ohne etwas zu ändern: Sicherung mit Zeitreise im selben
        // Ordner (_archivemanager/job.txt oder ihre .tmp, R25), Verwaltungsdatei eines fremden Auftrags, nicht lesbare
        // Verwaltungsdatei (nie überschreiben – der Benutzer muss sie ansehen). Rückgabe: was die Verwaltungsdatei sagt; gibt
        // es keine, ist Stand null und kein Quellordner beansprucht (der Lauf schreibt sie mit dem ersten Beanspruchen).
        static Marker CheckOwner(BackupJob job, BackupRunner.Dest d)
        {
            const string jobTxt = TargetLayout.Meta + "/" + TargetLayout.JobMarker;
            if (d.Fs.Exists(jobTxt))
                throw new BackupRunner.RunFailed(L.F("Im Zielordner liegt eine Sicherung mit Zeitreise ({0}) – bitte einen eigenen Zielordner wählen.", d.Fs.Display(jobTxt)));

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
                var m = new Marker { Stand = lines[3].Trim().Substring(StandKey.Length).Trim() };
                // "quellen=" direkt nach "stand="; fehlt die Zeile, ist es eine ältere Datei
                if (lines.Length > 4 && lines[4].StartsWith(SourcesKey, StringComparison.Ordinal))
                {
                    foreach (var q in lines[4].Substring(SourcesKey.Length).Split('|'))
                        if (q.Length > 0) m.Sources.Add(q);
                }
                else m.Sources = null;
                return m;
            }
            // Noch keine Verwaltungsdatei: Der Ordner ist für diesen Auftrag neu. Liegt dort eine Sicherung mit Zeitreise ohne
            // job.txt (ein Lauf der Stufe 1, der vor dem Schreiben der Bindung endete, oder eine von Hand entfernte job.txt),
            // erkennt man sie an ihren Ordnern: _archivemanager, oder aktuell und versionen zusammen. Ein Spiegel dürfte sie
            // sonst beanspruchen, und der ursprüngliche Auftrag scheiterte danach.
            var root = d.List("", false);
            TargetEntry e;
            bool meta = root.TryGetValue(TargetLayout.Meta, out e) && e.IsDir;
            bool cur = root.TryGetValue(TargetLayout.Current, out e) && e.IsDir;
            bool ver = root.TryGetValue(TargetLayout.Versions, out e) && e.IsDir;
            if (meta || cur && ver)
                throw new BackupRunner.RunFailed(L.F("Im Zielordner liegt eine Sicherung mit Zeitreise ({0}) – bitte einen eigenen Zielordner wählen.",
                    d.Fs.Display(meta ? TargetLayout.Meta : TargetLayout.Current)));
            // Claim braucht dieselbe Auflistung gleich danach: mitgeben statt ein zweites Mal aufzulisten
            return new Marker { Root = root, RootDuplicates = new List<string>(d.Fs.Duplicates) };
        }

        // R24 (schließt R23 ein): Bevor der Lauf zum ersten Mal in den Ordner einer Quelle schreibt, beansprucht er ihn in der
        // Verwaltungsdatei ("quellen="). Liegt am Ziel unter dem Namen (ohne Groß-/Kleinschreibung) nichts oder ein leerer
        // Ordner, wird der Name eingetragen – vor jeder Änderung am Ziel (WriteAtomic, Stempel unverändert). Sonst scheitert
        // der Lauf ohne Änderung: Der Ordner gehört jemand anderem – das Kopieren überschriebe dort gleichnamige Dateien, der
        // Abgleich löschte alles andere. Beanspruchte Ordner prüft kein Lauf mehr; deshalb lehnt ein Lauf nach einem Abbruch
        // den eigenen, halb gefüllten Ordner nie ab. Ältere Verwaltungsdatei ohne "quellen=": Ordner, die es schon gibt,
        // gelten als beansprucht. Liefert die Auflistung den Namen mehrfach (Google Drive, I2), scheitert der Lauf ebenso. Nur
        // lesbare Quellen (in andere schreibt dieser Lauf nicht); andere Namen in der Zielwurzel fasst der Spiegel nie an.
        // Probelauf: nur prüfen. Kosten nur bei noch nicht beanspruchten Quellen: eine Auflistung
        // der Zielwurzel ohne Unterordner, je gleichnamigem Ordner eine seiner obersten Ebene, das Schreiben der Datei.
        static void Claim(BackupJob job, BackupRunner.Dest d, BackupRunner.Scanned sc, Marker m, RunOptions o)
        {
            var todo = new List<string>();
            foreach (var src in sc.Sources)
                if (src.Readable && !src.Unreadable.Contains("") && (m.Sources == null || !m.Sources.Contains(src.Name)))
                    todo.Add(src.Name);
            if (todo.Count == 0) return;
            // Auflistung der Zielwurzel: die aus CheckOwner (Ordner ohne Verwaltungsdatei, einmal verwendbar), sonst eine neue
            var root = m.Root;
            List<string> dups = m.RootDuplicates;
            m.Root = null; m.RootDuplicates = null;
            if (root == null)
            {
                root = d.List("", false);
                dups = new List<string>(d.Fs.Duplicates);
            }
            // I2: Liefert die Auflistung einen Namen mehrfach (Google Drive: auch nur in der Schreibweise verschieden), gilt nur
            // der erste Eintrag – wäre das ein leerer Ordner, gälte der Name als frei, und rclone gliche danach in den anderen,
            // fremden ab. Ein solcher Name ist deshalb belegt (vor jedem weiteren Aufruf festhalten: der überschreibt Duplicates).
            var twice = new List<string>();
            foreach (var q in todo)
                foreach (var dup in dups)
                    if (string.Equals(dup, q, StringComparison.OrdinalIgnoreCase)) { twice.Add(q); break; }
            if (twice.Count > 0)
                throw new BackupRunner.RunFailed(L.F("Im Zielordner gibt es mehrere Ordner mit dem Namen einer Quelle, nur in der Schreibweise verschieden: {0} – bitte sie zusammenführen oder einen anderen Zielordner wählen.", string.Join(", ", twice)));
            var taken = new List<string>();
            foreach (var q in todo)
            {
                TargetEntry e;
                if (!root.TryGetValue(q, out e)) continue;                          // fehlt
                // älter: vorhanden genügt; sonst leer (unter dem Namen, den das Ziel nennt – Google Drive unterscheidet)
                if (e.IsDir && (m.Sources == null || d.List(string.IsNullOrEmpty(e.Rel) ? q : e.Rel, false).Count == 0)) continue;
                taken.Add(q);
            }
            if (taken.Count > 0)
                throw new BackupRunner.RunFailed(L.F("Im Zielordner gibt es schon einen Ordner mit dem Namen einer Quelle, und er ist nicht leer: {0} – bitte ihn leeren oder einen anderen Zielordner wählen.", string.Join(", ", taken)));
            if (o.DryRun) return;
            if (m.Sources == null) m.Sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var q in todo) m.Sources.Add(q);
            WriteMarker(d, job, m.Stand ?? "", o.Now, m.Sources);
            if (o.FailAfter == "claim") throw new BackupRunner.RunFailed("FailAfter=claim");
        }

        // Schreibt die Verwaltungsdatei (UTF-8 mit BOM wie LIESMICH.txt, damit der Editor von Windows die Umlaute des
        // Lesetexts sicher erkennt; gelesen wird mit und ohne BOM; CRLF). stand: Stempel des abgeschlossenen Laufs oder "".
        // sources: beanspruchte Quellordner – eingetragen in der Reihenfolge der Quellen des Auftrags, entfernte Quellen
        // fallen weg; null = ältere Datei ohne "quellen=" (bleibt so, bis der Lauf etwas beansprucht).
        static void WriteMarker(BackupRunner.Dest d, BackupJob job, string stand, DateTime asOf, HashSet<string> sources)
        {
            // Name nur zur Information (eine Zeile)
            string name = (job.Name ?? "").Replace('\r', ' ').Replace('\n', ' ');
            const string nl = "\r\n";
            string text = Header + nl + job.Id + nl + name + nl + StandKey + stand + nl;
            if (sources != null)
            {
                var names = new List<string>();
                foreach (var s in job.Sources) if (sources.Contains(s.Name)) names.Add(s.Name);
                text += SourcesKey + string.Join("|", names) + nl;
            }
            text += nl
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
        static void Finish(BackupRunner.Dest d, BackupJob job, string state, StateIndex newIdx, Marker m, Progress p, RunReport rep)
        {
            p.Text = L.T("Schreibe Stand …");
            DateTime asOf = DateTime.ParseExact(rep.Stamp, BackupRunner.StampFormat, CultureInfo.InvariantCulture);
            WriteMarker(d, job, rep.Stamp, asOf, m.Sources);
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

        // Kopiert Dateien in den Ordner ihrer Quelle am Ziel (je Quelle ein rclone copy mit Dateiliste; lokal/Netz mit Aufräumen
        // halber Dateien, I5) und holt danach Größe und Zeit aller dieser Pfade am Ziel (eine Abfrage). Fehler einzelner Dateien
        // zeigt das Ergebnis der Abfrage.
        static Dictionary<string, TargetEntry> Copy(BackupRunner.Dest d, Progress p, string state, BackupRunner.Scanned sc,
            List<IndexEntry> files, RunReport rep)
        {
            if (files.Count == 0) return new Dictionary<string, TargetEntry>(StringComparer.OrdinalIgnoreCase);
            string listPath = Path.Combine(state, BackupRunner.ListFile);
            p.Text = L.T("Übertrage Dateien …");
            // Gesamtmenge vor der ersten Übertragung: genau die Dateien, die als Listen an rclone gehen (je Quelle ein Aufruf)
            p.BeginAmounts(BackupRunner.SizeOf(files));
            foreach (var grp in BackupRunner.ByPrefix(files, n => n.Rel))
            {
                var src = sc.Sources.Find(x => x.Name == grp.Key);
                var lines = grp.Value.ConvertAll(n => BackupRunner.Strip(n.Rel));
                var args = new List<string> { "copy", src.Root, d.Fs.Address(src.Name) };
                args.AddRange(BackupRunner.PartialArgs(d));
                BackupRunner.Transfer(d, state, BackupRunner.PartialRules(src.Name, lines),
                    () => BackupRunner.Counted(p, BackupRunner.SizeOf(grp.Value), false, () => BackupRunner.RunWithList(d, p, listPath, lines, args, rep)));
            }
            p.EndAmounts(L.T("Lese den Stand am Ziel …"));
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
