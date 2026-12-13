using System;
using System.Collections.Generic;
using System.IO;

namespace ToxArchiv
{
    /// <summary>Eine Sicherung läuft (BackupStatus.BackupRunning); Message ist BackupStatus.BackupRunningText.</summary>
    public sealed class BackupRunningException : InvalidOperationException
    {
        public BackupRunningException() : base(BackupStatus.BackupRunningText) { }
    }

    /// <summary>Zustand eines Ziels in der Auftragsliste: aus dem letzten echten Lauf (Verlauf) und der Warteschlange.</summary>
    /// <summary>Zustand eines Ziels. Nur verschlüsselte Ziele: SheetMissing (Notfallblatt nicht bestätigt), PasswordMissing
    /// (Kennwort fehlt oder passt nicht), RepoMismatch (Sicherung am Ziel fehlt oder ist eine andere).</summary>
    public enum TargetStatus { Never, Ok, Warnings, Failed, AuthExpired, AuthMissing, QuotaFull, Blocked, Unreachable, Running, Waiting, SheetMissing, PasswordMissing, RepoMismatch }

    /// <summary>
    /// Was der Bereich „Sichern“ anzeigt und tut, ohne Bezug zur Oberfläche (späterer Umzug in das gemeinsame Programm):
    /// Zustand je Ziel und Auftrag, Texte und Zeichen dazu, Zeilen für Verlauf und Statuszeile, Auftrag löschen. Farben und
    /// Darstellung bleiben im Fenster (BackupView).
    /// </summary>
    public static class BackupStatus
    {
        // ---------- Zustand ----------

        /// <summary>Zustand eines Ziels: läuft &gt; wartet &gt; Ergebnis des letzten echten Laufs (RunHistory.LastReal: weder
        /// Probelauf noch „läuft bereits“); ohne Lauf „noch nie gesichert“. Ein abgebrochener Lauf gilt als Warnung – nichts
        /// ist kaputt, der nächste Lauf setzt fort.</summary>
        public static TargetStatus Of(RunEntry lastReal, bool running, bool waiting)
        {
            if (running) return TargetStatus.Running;
            if (waiting) return TargetStatus.Waiting;
            if (lastReal == null) return TargetStatus.Never;
            return OfResult(lastReal.Result, lastReal.Cancelled);
        }

        /// <summary>Zustand einer Zielzeile: wie Of(lastReal, running, waiting); läuft oder wartet es, gilt das. Sonst, ohne auf
        /// den nächsten Lauf zu warten: Ein verschlüsseltes Ziel ohne bestätigtes Notfallblatt zeigt „Notfallblatt nicht
        /// bestätigt“, eines, dessen Kennwort auf diesem Rechner nicht entschlüsselbar ist (JobSecret.Lost), „Kennwort fehlt oder
        /// passt nicht“. Dazu Spec 5.2 „Anmeldedaten verloren“ (M3): Ist das Kennwort der Cloud-Konfiguration verloren
        /// (passwordLost, siehe LoginLost), zeigt jedes Cloud-Ziel „Anmeldung fehlt“ (mit „Neu anmelden“). Liest für
        /// verschlüsselte Ziele die Kennwortdatei des Auftrags (ohne restic-Aufruf).</summary>
        public static TargetStatus Of(BackupJob job, BackupTarget t, RunEntry lastReal, bool running, bool waiting, bool passwordLost)
        {
            // ein Lauf, der an einer inzwischen behobenen Voraussetzung scheiterte, sagt nichts mehr (Resolved)
            var s = Of(Resolved(job, t, lastReal) ? null : lastReal, running, waiting);
            if (s == TargetStatus.Running || s == TargetStatus.Waiting || t == null) return s;
            if (t.Mode == StoreMode.Encrypted)
            {
                if (!t.SheetConfirmed) return TargetStatus.SheetMissing;
                if (job != null && SecretLost(job.Id)) return TargetStatus.PasswordMissing;
            }
            if (passwordLost && t.IsCloud) return TargetStatus.AuthMissing;
            return s;
        }

        /// <summary>Scheiterte der Lauf e an einer Voraussetzung, die inzwischen behoben ist? Verschlüsseltes Ziel, und: „Notfallblatt
        /// nicht bestätigt“, jetzt ist es bestätigt; oder „Kennwort fehlt oder passt nicht“, jetzt ist ein Kennwort lesbar und
        /// wurde nach dem Ende dieses Laufs abgelegt („Kennwort eingeben …“). Ein solcher Lauf zählt für die Anzeige nicht
        /// (RunHistory.LastReal mit skip): Die Zeile zeigt den Lauf davor bzw. „noch nie gesichert“ und keinen veralteten Link.</summary>
        public static bool Resolved(BackupJob job, BackupTarget t, RunEntry e)
        {
            if (job == null || t == null || e == null || t.Mode != StoreMode.Encrypted) return false;
            if (e.Result == RunResult.SheetMissing) return t.SheetConfirmed;
            if (e.Result != RunResult.PasswordMissing) return false;
            try
            {
                DateTime? at = JobSecret.WrittenUtc(job.Id);
                return at.HasValue && at.Value > e.End.ToUniversalTime() && JobSecret.Read(job.Id) != null;
            }
            catch (Exception) { return false; }   // Lesefehler: nichts behaupten, der nächste Lauf meldet ihn
        }

        // Für die Anzeige gilt ein Lesefehler der Kennwortdatei nicht als Verlust – den meldet der nächste Lauf.
        static bool SecretLost(string jobId)
        {
            try { return JobSecret.Lost(jobId); }
            catch (Exception) { return false; }
        }

        /// <summary>Sind die Anmeldedaten der Cloud-Ziele verloren (RcloneConfig.PasswordLost: Konfiguration verschlüsselt,
        /// Kennwort fehlt oder ist nicht entschlüsselbar)? Ohne rclone-Aufruf. Für die Anzeige gilt ein Lesefehler nicht als
        /// Verlust – den meldet der nächste Lauf.</summary>
        public static bool LoginLost()
        {
            try { return RcloneConfig.PasswordLost(); }
            catch (Exception) { return false; }
        }

        static TargetStatus OfResult(RunResult r, bool cancelled)
        {
            if (cancelled) return TargetStatus.Warnings;
            switch (r)
            {
                case RunResult.Ok: return TargetStatus.Ok;
                case RunResult.Warnings: return TargetStatus.Warnings;
                case RunResult.TargetUnreachable: return TargetStatus.Unreachable;
                case RunResult.AuthExpired: return TargetStatus.AuthExpired;
                case RunResult.AuthMissing: return TargetStatus.AuthMissing;
                case RunResult.QuotaFull: return TargetStatus.QuotaFull;
                case RunResult.Blocked: return TargetStatus.Blocked;
                case RunResult.SheetMissing: return TargetStatus.SheetMissing;
                case RunResult.PasswordMissing: return TargetStatus.PasswordMissing;
                case RunResult.RepoMismatch: return TargetStatus.RepoMismatch;
                case RunResult.AlreadyRunning: return TargetStatus.Never;   // sagt nichts über das Ziel (LastReal überspringt es)
                default: return TargetStatus.Failed;
            }
        }

        /// <summary>Läuft bzw. wartet in der Warteschlange ein Lauf für dieses Ziel? Warten auf einen anderen Prozess zählt als
        /// „wartet“.</summary>
        public static void QueueFlags(IEnumerable<QueueItem> items, string jobId, string targetId, out bool running, out bool waiting)
        {
            running = waiting = false;
            if (items == null) return;
            foreach (var it in items)
            {
                if (!string.Equals(it.JobId, jobId, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(it.TargetId, targetId, StringComparison.OrdinalIgnoreCase)) continue;
                if (it.State == QueueState.Running) running = true; else waiting = true;
            }
        }

        /// <summary>Rangfolge für die Auftragszeile: läuft &gt; wartet &gt; Anmeldung abgelaufen = Anmeldung fehlt = Speicher voll =
        /// gesperrt = Notfallblatt nicht bestätigt = Kennwort fehlt = Sicherung am Ziel fehlt = Fehler &gt; nicht erreichbar &gt;
        /// Warnungen &gt; noch nie &gt; in Ordnung.</summary>
        public static int Rank(TargetStatus s)
        {
            switch (s)
            {
                case TargetStatus.Running: return 7;
                case TargetStatus.Waiting: return 6;
                case TargetStatus.AuthExpired:
                case TargetStatus.AuthMissing:
                case TargetStatus.QuotaFull:
                case TargetStatus.Blocked:
                case TargetStatus.SheetMissing:
                case TargetStatus.PasswordMissing:
                case TargetStatus.RepoMismatch:
                case TargetStatus.Failed: return 5;
                case TargetStatus.Unreachable: return 4;
                case TargetStatus.Warnings: return 3;
                case TargetStatus.Never: return 2;
                default: return 1;   // Ok
            }
        }

        /// <summary>Der schlechteste Zustand (bei gleichem Rang der erste); ohne Ziele „noch nie gesichert“.</summary>
        public static TargetStatus Worst(IEnumerable<TargetStatus> s)
        {
            bool any = false;
            var worst = TargetStatus.Never;
            if (s != null)
                foreach (var x in s)
                {
                    if (!any || Rank(x) > Rank(worst)) worst = x;
                    any = true;
                }
            return worst;
        }

        /// <summary>Hilft „Neu anmelden“?</summary>
        public static bool NeedsLogin(TargetStatus s) { return s == TargetStatus.AuthExpired || s == TargetStatus.AuthMissing; }

        /// <summary>Fehlerzustände (Zeichen ✖).</summary>
        public static bool IsError(TargetStatus s)
        {
            return s == TargetStatus.Failed || s == TargetStatus.AuthExpired || s == TargetStatus.AuthMissing ||
                s == TargetStatus.QuotaFull || s == TargetStatus.Blocked || s == TargetStatus.Unreachable ||
                s == TargetStatus.SheetMissing || s == TargetStatus.PasswordMissing || s == TargetStatus.RepoMismatch;
        }

        // ---------- Texte und Zeichen ----------

        public static string Symbol(TargetStatus s)
        {
            switch (s)
            {
                case TargetStatus.Ok: return @"✔";
                case TargetStatus.Warnings: return @"⚠";
                case TargetStatus.Never: return @"–";
                case TargetStatus.Running: return @"▶";
                case TargetStatus.Waiting: return @"◷";
                default: return @"✖";
            }
        }

        /// <summary>Allgemeiner Text des Zustands (jeder Zustand hat einen eigenen).</summary>
        public static string Text(TargetStatus s)
        {
            switch (s)
            {
                case TargetStatus.Never: return L.T("noch nie gesichert");
                case TargetStatus.Ok: return L.T("in Ordnung");
                case TargetStatus.Warnings: return L.T("Warnungen");
                case TargetStatus.AuthExpired: return L.T("Anmeldung abgelaufen");
                case TargetStatus.AuthMissing: return L.T("Anmeldung fehlt");
                case TargetStatus.QuotaFull: return L.T("Speicher beim Anbieter voll");
                case TargetStatus.Blocked: return L.T("vom Unternehmen gesperrt");
                case TargetStatus.Unreachable: return L.T("Ziel nicht erreichbar");
                case TargetStatus.SheetMissing: return L.T("Notfallblatt nicht bestätigt");
                case TargetStatus.PasswordMissing: return L.T("Kennwort fehlt oder passt nicht");
                case TargetStatus.RepoMismatch: return L.T("Sicherung am Ziel fehlt oder ist eine andere");
                case TargetStatus.Running: return L.T("läuft");
                case TargetStatus.Waiting: return L.T("wartet");
                default: return L.T("Fehler");
            }
        }

        /// <summary>Text für einen abgebrochenen Lauf (statt „Fehler“).</summary>
        public static string CancelledText { get { return L.T("abgebrochen"); } }

        /// <summary>Text einer Zielzeile: wie Text, genauer bei Warnungen (Anzahl) und bei einem abgebrochenen Lauf.</summary>
        public static string TargetText(TargetStatus s, RunEntry lastReal)
        {
            if (s == TargetStatus.Warnings && lastReal != null)
            {
                if (lastReal.Cancelled) return CancelledText;
                if (lastReal.Warnings == 1) return L.T("1 Warnung");
                if (lastReal.Warnings > 1) return L.F("{0} Warnungen", lastReal.Warnings.ToString("N0"));
            }
            return Text(s);
        }

        /// <summary>Text einer Auftragszeile zum schlechtesten Zustand: gleichrangige Fehler heißen dort zusammen „Fehler“.</summary>
        public static string JobText(TargetStatus worst)
        {
            if (Rank(worst) == Rank(TargetStatus.Failed)) return Text(TargetStatus.Failed);
            return Text(worst);
        }

        /// <summary>Zustand und Text einer Auftragszeile aus den Zuständen ihrer Ziele (states[i] gehört zu lastReal[i]): der
        /// schlechteste Zustand (Worst), Text wie JobText – aber „abgebrochen“, wenn alle Warnungen von abgebrochenen Läufen
        /// stammen. Ohne Ziele „noch nie gesichert“.</summary>
        public static TargetStatus JobState(IList<TargetStatus> states, IList<RunEntry> lastReal, out string text)
        {
            var worst = Worst(states);
            bool onlyCancelled = true;
            for (int i = 0; i < states.Count; i++)
            {
                var e = lastReal != null && i < lastReal.Count ? lastReal[i] : null;
                if (states[i] == TargetStatus.Warnings && (e == null || !e.Cancelled)) onlyCancelled = false;
            }
            text = worst == TargetStatus.Warnings && onlyCancelled ? CancelledText : JobText(worst);
            return worst;
        }

        /// <summary>Eine Zeile des Verlaufs, fertig zum Anzeigen.</summary>
        public sealed class HistoryLine
        {
            public TargetStatus State;
            public string Result, Changes, Kind, Duration;
        }

        /// <summary>Verlaufszeile eines Laufs: „läuft bereits“ ohne eigenen Zustand (Text aus dem Protokoll); ein abgebrochener
        /// Lauf „abgebrochen“ ohne Zähler (sie wären nur geplant, nicht erledigt); ein Probelauf mit „geplant:“ vor den Zählern.</summary>
        public static HistoryLine History(RunEntry e)
        {
            var h = new HistoryLine { Kind = KindText(e.Kind), Duration = e.End >= e.Start ? Duration(e.End - e.Start) : "" };
            if (e.Result == RunResult.AlreadyRunning)
            {
                h.State = TargetStatus.Never;
                h.Result = BackupLog.ResultText(e.Result);
                h.Changes = "";
                return h;
            }
            h.State = Of(e, false, false);
            h.Result = TargetText(h.State, e);
            if (e.Cancelled) h.Changes = L.T("nicht abgeschlossen – der nächste Lauf setzt fort");
            else if (e.Kind == RunKind.DryRun) h.Changes = L.T("geplant:") + @" " + Counts(e);
            else h.Changes = Counts(e);
            return h;
        }

        public static string KindText(RunKind k)
        {
            switch (k)
            {
                case RunKind.Full: return L.T("Abgleichlauf");
                case RunKind.DryRun: return L.T("Probelauf");
                default: return L.T("regulär");
            }
        }

        /// <summary>Kurzer Name der Zielart für die Liste.</summary>
        public static string KindShort(TargetKind k)
        {
            switch (k)
            {
                case TargetKind.Network: return L.T("Netz");
                case TargetKind.Local: return L.T("Lokal");
                default: return TargetSetup.KindText(k);
            }
        }

        public static string ModeText(StoreMode m)
        {
            switch (m)
            {
                case StoreMode.TimeTravel: return L.T("mit Zeitreise");
                case StoreMode.Mirror: return L.T("Spiegel");
                case StoreMode.Encrypted: return L.T("verschlüsselt");
                default: throw new NotSupportedException("StoreMode " + m);
            }
        }

        /// <summary>Ablageart einer Zielzeile in der Übersicht: wie ModeText, bei verschlüsselten Zielen mit den Ständen, wie
        /// sie der letzte erfolgreiche Lauf vorfand (ResticRunner.LastInfo, ohne restic-Aufruf): „verschlüsselt · 12 Stände,
        /// zuletzt 13.12.2026 09:30“; ohne bekannten Stand nur „verschlüsselt“.</summary>
        public static string ModeLine(BackupJob job, BackupTarget t)
        {
            string mode = ModeText(t.Mode);
            if (t.Mode != StoreMode.Encrypted || job == null) return mode;
            var info = ResticRunner.LastInfo(job.Id, t.Id);
            if (info == null || info.Snapshots <= 0) return mode;
            string last = info.Last.HasValue ? info.Last.Value.ToString("g") : "";
            if (info.Snapshots == 1)
                return last.Length == 0 ? L.F("{0} · 1 Stand", mode) : L.F("{0} · 1 Stand, zuletzt {1}", mode, last);
            string n = info.Snapshots.ToString("N0");
            return last.Length == 0 ? L.F("{0} · {1} Stände", mode, n) : L.F("{0} · {1} Stände, zuletzt {2}", mode, n, last);
        }

        /// <summary>Zähler eines Laufs, nur die von null verschiedenen: „128 neu, 3 geändert, 1 gelöscht, 2 Warnungen“; ohne
        /// Änderungen „keine Änderungen“. Für abgebrochene Läufe nicht verwenden (History, Finished): ihre Zähler sind geplant.</summary>
        public static string Counts(RunEntry e)
        {
            if (e == null) return "";
            return Counts(e.New, e.Changed, e.Deleted, e.Corrected, e.Skipped, e.Warnings, e.Errors);
        }

        public static string Counts(RunReport r)
        {
            if (r == null) return "";
            return Counts(r.New, r.Changed, r.Deleted, r.Corrected, r.Skipped, r.Warnings == null ? 0 : r.Warnings.Count, r.Errors == null ? 0 : r.Errors.Count);
        }

        /// <summary>Was ein Probelauf vorhat (nichts davon ist geschehen): „3.000 würden neu übertragen, 2 geänderte würden
        /// übertragen, 1 in der Quelle gelöscht“; ohne Änderungen „nichts zu übertragen“.</summary>
        public static string PlanText(int @new, int changed, int deleted)
        {
            var parts = new List<string>();
            if (@new == 1) parts.Add(L.T("1 Datei würde neu übertragen"));
            else if (@new > 1) parts.Add(L.F("{0} würden neu übertragen", @new.ToString("N0")));
            if (changed == 1) parts.Add(L.T("1 geänderte würde übertragen"));
            else if (changed > 1) parts.Add(L.F("{0} geänderte würden übertragen", changed.ToString("N0")));
            if (deleted > 0) parts.Add(L.F("{0} in der Quelle gelöscht", deleted.ToString("N0")));
            return parts.Count == 0 ? L.T("nichts zu übertragen") : string.Join(@", ", parts);
        }

        static string Counts(int @new, int changed, int deleted, int corrected, int skipped, int warnings, int errors)
        {
            var parts = new List<string>();
            if (@new > 0) parts.Add(L.F("{0} neu", @new.ToString("N0")));
            if (changed > 0) parts.Add(L.F("{0} geändert", changed.ToString("N0")));
            if (deleted > 0) parts.Add(L.F("{0} gelöscht", deleted.ToString("N0")));
            if (corrected > 0) parts.Add(L.F("{0} am Ziel korrigiert", corrected.ToString("N0")));
            if (skipped > 0) parts.Add(L.F("{0} übersprungen", skipped.ToString("N0")));
            if (warnings == 1) parts.Add(L.T("1 Warnung"));
            else if (warnings > 1) parts.Add(L.F("{0} Warnungen", warnings.ToString("N0")));
            if (errors == 1) parts.Add(L.T("1 Fehler"));
            else if (errors > 1) parts.Add(L.F("{0} Fehler", errors.ToString("N0")));
            return parts.Count == 0 ? L.T("keine Änderungen") : string.Join(@", ", parts);
        }

        /// <summary>Dauer eines Laufs: „&lt; 1 min“, „3 min“, „1 h 05 min“.</summary>
        public static string Duration(TimeSpan d)
        {
            if (d < TimeSpan.FromMinutes(1)) return L.T("< 1 min");
            if (d < TimeSpan.FromHours(1)) return L.F("{0} min", ((int)d.TotalMinutes).ToString());
            return L.F("{0} h {1} min", ((int)d.TotalHours).ToString(), d.Minutes.ToString(@"00"));
        }

        /// <summary>Statuszeile während eines Laufs (oder des Wartens darauf).</summary>
        public static string Progress(QueueItem it, string progressText, int waitingBehind)
        {
            if (it == null) return "";
            string what;
            if (it.State == QueueState.WaitingForOther)
                what = L.F("{0} → {1}: wartet auf einen anderen Lauf (z. B. über die Kommandozeile) …", it.JobName, it.TargetName);
            else if (it.State == QueueState.Waiting)
                what = L.F("{0} → {1}: wartet …", it.JobName, it.TargetName);
            else
            {
                string p = string.IsNullOrWhiteSpace(progressText) ? @"…" : progressText;
                switch (it.Kind)
                {
                    case RunKind.DryRun: what = L.F("Probelauf {0} → {1}: {2}", it.JobName, it.TargetName, p); break;
                    case RunKind.Full: what = L.F("Abgleichlauf {0} → {1}: {2}", it.JobName, it.TargetName, p); break;
                    default: what = L.F("Sichere {0} → {1}: {2}", it.JobName, it.TargetName, p); break;
                }
            }
            if (waitingBehind > 0) what += @" · " + L.F("{0} weitere in der Warteschlange", waitingBehind.ToString("N0"));
            return what;
        }

        /// <summary>Statuszeile nach einem Lauf.</summary>
        public static string Finished(RunReport r, RunKind kind)
        {
            if (r == null) return "";
            string head = kind == RunKind.Regular ? L.F("{0} → {1}", r.JobName, r.TargetName)
                : KindText(kind) + @" " + L.F("{0} → {1}", r.JobName, r.TargetName);
            if (r.Cancelled) return head + @": " + L.T("abgebrochen – der nächste Lauf setzt dort fort.");
            var s = OfResult(r.Result, false);
            // Probelauf: sagen, was geschähe – nicht „in Ordnung (3.000 neu)“, als wäre es übertragen
            if (kind == RunKind.DryRun && (r.Result == RunResult.Ok || r.Result == RunResult.Warnings))
            {
                int w = r.Warnings == null ? 0 : r.Warnings.Count;
                string warn = w == 0 ? "" : @" · " + (w == 1 ? L.T("1 Warnung") : L.F("{0} Warnungen", w.ToString("N0")));
                return head + @": " + PlanText(r.New, r.Changed, r.Deleted) + warn + @" – " + L.T("nichts wurde verändert.");
            }
            string text = s == TargetStatus.Never ? BackupLog.ResultText(r.Result) : Text(s);
            string first = r.Errors != null && r.Errors.Count > 0 && IsError(s) ? @" – " + r.Errors[0] : "";
            return head + @": " + Symbol(s) + @" " + text + first + @" (" + Counts(r) + @")";
        }

        /// <summary>Art einer Zeile aus RunReport.Planned („+ “ neu, „* “ geändert, „- “ gelöscht) und der Pfad dahinter.</summary>
        public static string PlannedKind(string line, out string rel)
        {
            line = line ?? "";
            rel = line.Length > 2 ? line.Substring(2) : "";
            switch (line.Length >= 2 && line[1] == ' ' ? line[0] : ' ')
            {
                case '+': return L.T("neu");
                case '*': return L.T("geändert");
                case '-': return L.T("gelöscht");
                default: rel = line; return "";
            }
        }

        // ---------- Gegenseitiger Ausschluss ----------

        /// <summary>Meldung, wenn eine Prüf-Funktion (oder Konten, Neu anmelden) während einer Sicherung starten soll.</summary>
        public static string BackupRunningText { get { return L.T("Eine Sicherung läuft – bitte warten oder abbrechen."); } }

        /// <summary>Meldung, wenn während einer Sicherung ein Konto angemeldet werden soll (neu oder „Neu anmelden“) – mit Grund.</summary>
        public static string LoginBlockedText { get { return L.T("Eine Sicherung läuft. Anmelden geht erst, wenn sie fertig ist oder abgebrochen wurde: Die Anmeldung ändert die gespeicherten Anmeldedaten, die die Sicherung gerade benutzt."); } }

        /// <summary>Meldung, wenn ein Lauf starten soll, während im Bereich „Prüfen“ etwas läuft.</summary>
        public static string CheckRunningText { get { return L.T("Eine Prüfung läuft – bitte warten oder abbrechen."); } }

        /// <summary>M5: Läuft eine Sicherung – in dieser Warteschlange (laufend oder wartend) oder in einem anderen Prozess
        /// (RunLock gehalten, z. B. --cli job)? Die eine Prüfung vor allem, was eine Anmeldung erneuern oder die gemeinsame
        /// rclone.conf schreiben kann (Verbundene Konten, Neu anmelden, ein neues Konto anmelden, Vergleichen): Zwei
        /// rclone-Prozesse dürfen dieselbe Anmeldung nicht gleichzeitig erneuern (Spec 5.1). Der Zielassistent listet, legt
        /// Ordner an und testet auf einer Kopie der Konfiguration (RcloneConfig.TempCopy) und braucht die Prüfung dafür nicht.
        /// queue null: nur die Sperre. Öffnet die Sperrdatei im Datenordner kurz.</summary>
        public static bool BackupRunning(BackupQueue queue)
        {
            return queue != null && queue.Busy || RunLock.IsHeld();
        }

        /// <summary>Wie BackupRunning, als Ausnahme (BackupRunningException) für Arbeit im Hintergrund.</summary>
        public static void RequireNoBackup(BackupQueue queue)
        {
            if (BackupRunning(queue)) throw new BackupRunningException();
        }

        // ---------- Ziel öffnen ----------

        /// <summary>Was „Ziel öffnen“ tut: Url (Cloud, Webseite des Anbieters) oder Path im Explorer – Select: darin markieren
        /// (Zeitreise „aktuell“, Spiegel der erste Quellordner) statt den Ordner selbst zu öffnen. Beides null: der
        /// Zielordner ist nicht erreichbar oder fehlt.</summary>
        public sealed class OpenPlan
        {
            public string Url, Path;
            public bool Select;
            /// <summary>Hinweis für die Statuszeile (verschlüsselt: im Ordner ist nichts lesbar), sonst null.</summary>
            public string Hint;
        }

        /// <summary>Entscheidet „Ziel öffnen“. dirExists fragt den Ordner ab – bei Netzpfaden langsam, also nicht im
        /// Oberflächen-Thread aufrufen (für Cloud-Ziele wird es nicht gefragt).</summary>
        public static OpenPlan OpenTarget(BackupJob job, BackupTarget t, Func<string, bool> dirExists)
        {
            var plan = new OpenPlan();
            if (t.IsCloud) { plan.Url = TargetSetup.WebUrl(t); return plan; }
            string root = t.Path ?? "";
            if (root.Length == 0) return plan;
            string inner;
            switch (t.Mode)
            {
                case StoreMode.Mirror:
                    inner = job != null && job.Sources.Count > 0 && !string.IsNullOrEmpty(job.Sources[0].Name) ? Path.Combine(root, job.Sources[0].Name) : null;
                    break;
                case StoreMode.TimeTravel: inner = Path.Combine(root, TargetLayout.Current); break;
                case StoreMode.Encrypted: inner = null; break;   // nur das Repository, darin nichts zum Ansehen
                default: throw new NotSupportedException("StoreMode " + t.Mode);
            }
            Func<string, bool> exists = p => { try { return dirExists(p); } catch (Exception) { return false; } };
            if (inner != null && exists(inner)) { plan.Path = inner; plan.Select = true; }
            else if (exists(root)) plan.Path = root;
            if (plan.Path != null && t.Mode == StoreMode.Encrypted) plan.Hint = L.T("Hier liegen nur verschlüsselte Datenblöcke.");
            return plan;
        }

        // ---------- Verschlüsselte Ziele im Auftragsfenster ----------

        /// <summary>Was das Auftragsfenster für ein verschlüsseltes Ziel anbietet: Notfallblatt, Kennwort ändern, Kennwort
        /// eingeben, Ort ändern – je möglich (true) oder warum nicht (…Why, sonst null). Any: Das Ziel ist verschlüsselt (sonst
        /// zeigt das Fenster keine dieser Aktionen). ShowEnter: „Kennwort eingeben …“ wird angeboten.</summary>
        public sealed class EncryptedActionSet
        {
            public bool Any, Sheet, Change, ShowEnter, Enter, Move;
            public string SheetWhy, ChangeWhy, MoveWhy;
        }

        /// <summary>
        /// Welche Aktionen für das verschlüsselte Ziel t des Auftrags job (die Kopie im Auftragsfenster) jetzt gehen.
        /// „Kennwort eingeben …“ nur, wenn das abgelegte Kennwort nicht lesbar ist (JobSecret.Lost) oder fehlt und keins
        /// vorgemerkt ist; solange sperrt es Notfallblatt, Kennwort ändern und Ort ändern (sie brauchen das Kennwort). „Kennwort
        /// ändern“ ist bei ungespeicherten Änderungen (dirty) gesperrt mit „Bitte zuerst speichern.“, sonst bei
        /// PasswordChange.Blocker mit dessen Text. „Ort ändern“ braucht eine gemerkte (oder vorgemerkte) Sicherung. Liest die
        /// Kennwortdatei und die Bindung (ohne restic-Aufruf).
        /// </summary>
        public static EncryptedActionSet EncryptedActions(BackupJob job, BackupTarget t, bool dirty, IEnumerable<QueueItem> queue)
        {
            var a = new EncryptedActionSet();
            if (job == null || t == null || t.Mode != StoreMode.Encrypted) return a;
            a.Any = true;
            // ein Lesen der Kennwortdatei je Aufruf (DPAPI)
            bool noPw, bound;
            try { noPw = string.IsNullOrEmpty(job.PendingPassword) && JobSecret.Read(job.Id) == null; }
            catch (Exception) { noPw = false; }   // Lesefehler: kein Verlust; die Aktion selbst meldet ihn
            try { bound = TargetSetup.HasBoundEncrypted(job); }
            catch (Exception) { bound = false; }
            string noPassword = L.T("Das Kennwort dieses Auftrags ist auf diesem Rechner nicht lesbar. Bitte zuerst „Kennwort eingeben …“ wählen.");

            // auch bei lesbarem, aber falschem Kennwort (der Lauf meldet „Kennwort fehlt oder passt nicht“): EnterPassword
            // prüft an jeder erreichbaren gemerkten Sicherung, bevor es etwas ablegt
            a.ShowEnter = noPw || bound;
            a.Enter = a.ShowEnter;

            if (noPw) a.SheetWhy = noPassword;
            a.Sheet = a.SheetWhy == null;

            if (dirty) a.ChangeWhy = L.T("Bitte zuerst speichern.");
            else if (noPw) a.ChangeWhy = noPassword;
            else a.ChangeWhy = PasswordChange.Blocker(job, queue);
            a.Change = a.ChangeWhy == null;

            if (noPw) a.MoveWhy = noPassword;
            else if (string.IsNullOrEmpty(t.PendingRepoId))
            {
                try
                {
                    if (TargetSetup.StoredBinding(job.Id, t.Id) == null)
                        a.MoveWhy = L.T("Dieses Ziel hat noch keine Sicherung. Für einen anderen Ort bitte das Ziel entfernen und neu anlegen.");
                }
                catch (Exception ex) when (ex is BindingDamagedException || ex is IOException || ex is UnauthorizedAccessException) { a.MoveWhy = ex.Message; }
            }
            a.Move = a.MoveWhy == null;
            return a;
        }

        /// <summary>Satz der Rückfrage „Ziel entfernen“: verschlüsselt bleibt die Sicherung liegen und ist nur mit dem
        /// Notfallblatt lesbar, sonst bleiben die Dateien am Ziel erhalten.</summary>
        public static string TargetRemoveNote(BackupTarget t)
        {
            switch (t.Mode)
            {
                case StoreMode.Encrypted: return L.T("Die Sicherung am Ziel bleibt liegen und ist nur noch mit dem Notfallblatt lesbar.");
                case StoreMode.TimeTravel:
                case StoreMode.Mirror: return L.T("Die Dateien am Ziel selbst bleiben erhalten.");
                default: throw new NotSupportedException("StoreMode " + t.Mode);
            }
        }

        /// <summary>Zusatz der Rückfrage „Auftrag löschen“, wenn er ein verschlüsseltes Ziel hat; sonst leer.</summary>
        public static string DeleteNote(BackupJob job)
        {
            return job.HasEncrypted ? L.T("Die Sicherung am Ziel bleibt liegen und ist nur noch mit dem Notfallblatt lesbar.") : "";
        }

        // ---------- Auftrag speichern ----------

        /// <summary>
        /// Speichert den Auftrag aus dem Auftragsfenster: Aufträge lesen, prüfen (JobCheck.Validate), zuerst ablegen, was der
        /// Assistent vorgemerkt hat (JobSecret.ApplyPending: Kennwort, Verbindungen zur Sicherung), dann ersetzen bzw. anfügen
        /// und speichern. Diese Reihenfolge, weil ein gespeichertes verschlüsseltes Ziel mit bestätigtem Notfallblatt ohne
        /// abgelegtes Kennwort nicht mehr zu retten wäre („Verwerfen“ nach einem Fehler); Kennwort und Bindung eines nicht
        /// gespeicherten Auftrags schaden dagegen nicht. Hat der Auftrag danach kein verschlüsseltes Ziel mehr, wird sein
        /// Kennwort entfernt (JobSecret.Delete). saved: jobs.json wurde geschrieben. Rückgabe: null oder die Meldung; scheitert
        /// das Ablegen oder das Speichern, bleiben die vorgemerkten Werte am Auftrag für einen neuen Versuch.
        /// </summary>
        public static string SaveJob(BackupJob job, out bool saved)
        {
            saved = false;
            List<BackupJob> jobs;
            try { jobs = JobStore.Load(); }
            catch (Exception ex) { return L.T("Die Aufträge sind nicht lesbar – gespeichert wird nichts:") + "\r\n\r\n" + ex.Message; }
            var problems = JobCheck.Validate(job, jobs);
            if (problems.Count > 0) return L.T("Der Auftrag lässt sich so nicht speichern:") + "\r\n\r\n• " + string.Join("\r\n• ", problems);
            var pending = Pending.Of(job);
            try { JobSecret.ApplyPending(job); }
            catch (Exception ex)
            {
                pending.Restore(job);
                return L.T("Das Kennwort oder die Verbindung zur Sicherung ließ sich nicht ablegen – der Auftrag ist nicht gespeichert:") + "\r\n\r\n" + ex.Message;
            }
            int at = jobs.FindIndex(j => string.Equals(j.Id, job.Id, StringComparison.OrdinalIgnoreCase));
            if (at >= 0) jobs[at] = job; else jobs.Add(job);
            try { JobStore.Save(jobs); }
            catch (Exception ex)
            {
                pending.Restore(job);
                return L.T("Der Auftrag konnte nicht gespeichert werden:") + "\r\n\r\n" + ex.Message;
            }
            saved = true;
            if (!job.HasEncrypted)
            {
                // kein verschlüsseltes Ziel mehr: das Kennwort braucht niemand (der Hinweis beim Entfernen sagt es)
                try { JobSecret.Delete(job.Id); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    return L.F("Der Auftrag ist gespeichert, sein nicht mehr gebrauchtes Kennwort ließ sich aber nicht entfernen: {0}", ex.Message);
                }
            }
            return null;
        }

        // Was der Assistent am Auftrag vorgemerkt hat (ApplyPending leert es): für einen neuen Versuch nach einem Fehler
        sealed class Pending
        {
            string password;
            readonly List<KeyValuePair<BackupTarget, string[]>> targets = new List<KeyValuePair<BackupTarget, string[]>>();

            public static Pending Of(BackupJob job)
            {
                var p = new Pending { password = job.PendingPassword };
                foreach (var t in job.Targets) p.targets.Add(new KeyValuePair<BackupTarget, string[]>(t, new[] { t.PendingRepoId, t.PendingTag }));
                return p;
            }

            public void Restore(BackupJob job)
            {
                job.PendingPassword = password;
                foreach (var kv in targets) { kv.Key.PendingRepoId = kv.Value[0]; kv.Key.PendingTag = kv.Value[1]; }
            }
        }

        // ---------- Auftrag löschen ----------

        /// <summary>Darf der Auftrag jetzt gelöscht werden? null = ja, sonst die Meldung. Nein, solange ein Lauf des Auftrags
        /// läuft, oder wenn ein anderer Prozess (z. B. --cli job) die Sperre hält, während in dieser Warteschlange kein Lauf
        /// läuft (lockHeld wird nur dann gefragt). Vor der Rückfrage und nach „Ja“ erneut aufrufen.</summary>
        public static string DeleteBlocker(IEnumerable<QueueItem> items, QueueItem current, BackupJob job, Func<bool> lockHeld)
        {
            if (items != null)
                foreach (var i in items)
                    if (i.State == QueueState.Running && string.Equals(i.JobId, job.Id, StringComparison.OrdinalIgnoreCase))
                        return L.F("Ein Lauf des Auftrags „{0}“ läuft gerade. Bitte warten oder in der Statuszeile abbrechen, dann erneut löschen.", job.Name);
            bool oursRunning = current != null && current.State == QueueState.Running;
            if (!oursRunning && lockHeld != null && lockHeld())
                return L.T("Gerade läuft eine Sicherung außerhalb dieses Fensters (z. B. über die Kommandozeile). Bitte später erneut versuchen.");
            return null;
        }

        /// <summary>Die Einträge der Warteschlange, die vor dem Löschen des Auftrags heraus müssen (alle des Auftrags; ein
        /// laufender lässt sich nicht entfernen – dann gilt DeleteBlocker).</summary>
        public static List<QueueItem> QueuedOf(IEnumerable<QueueItem> items, string jobId)
        {
            var l = new List<QueueItem>();
            if (items != null)
                foreach (var i in items)
                    if (string.Equals(i.JobId, jobId, StringComparison.OrdinalIgnoreCase)) l.Add(i);
            return l;
        }

        /// <summary>
        /// Löscht einen Auftrag: aus jobs.json, seinen lokalen Zustand &lt;DataDir&gt;\stand\&lt;Id&gt; (Stände, Verlauf) und sein
        /// Kennwort (JobSecret.Delete). Nichts an den Zielen – die Sicherungen bleiben dort (verschlüsselte nur noch mit dem
        /// Notfallblatt lesbar), die Zielordner bleiben an den gelöschten Auftrag gebunden; die Protokolle im Datenordner
        /// bleiben ebenfalls. Läufe des Auftrags dürfen dabei nicht laufen (prüft der Aufrufer an der Warteschlange).
        /// Rückgabe: null oder eine Meldung, warum nichts bzw. nicht alles gelöscht wurde.
        /// </summary>
        public static string DeleteJob(string jobId)
        {
            if (!IsPlainId(jobId)) return L.T("Die Kennung des Auftrags ist ungültig – gelöscht wird nichts.");
            List<BackupJob> jobs;
            try { jobs = JobStore.Load(); }
            catch (Exception ex) { return L.T("Die Aufträge sind nicht lesbar – gelöscht wird nichts:") + @" " + ex.Message; }
            if (jobs.RemoveAll(j => string.Equals(j.Id, jobId, StringComparison.OrdinalIgnoreCase)) == 0)
                return L.T("Diesen Auftrag gibt es nicht mehr.");
            try { JobStore.Save(jobs); }
            catch (Exception ex) { return L.T("Der Auftrag konnte nicht gelöscht werden:") + @" " + ex.Message; }
            string state = Path.Combine(BackupPaths.DataDir, @"stand", jobId);
            try { if (Directory.Exists(state)) Directory.Delete(state, true); }
            catch (Exception ex)
            {
                return L.F("Der Auftrag ist gelöscht, sein lokaler Zustand aber nicht vollständig: {0} ({1})", state, ex.Message);
            }
            try { JobSecret.Delete(jobId); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return L.F("Der Auftrag ist gelöscht, sein Kennwort aber nicht: {0}", ex.Message);
            }
            return null;
        }

        /// <summary>Eine Kennung, die als einzelner Ordnername taugt (nie „.“, „..“ oder ein Pfad).</summary>
        static bool IsPlainId(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || id != id.Trim() || id.Length > 64) return false;
            if (id == @"." || id == @"..") return false;
            return id.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && id.IndexOf('/') < 0 && id.IndexOf('\\') < 0 && id.IndexOf(':') < 0;
        }
    }
}
