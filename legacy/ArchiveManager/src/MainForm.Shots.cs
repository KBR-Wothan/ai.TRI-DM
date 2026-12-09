using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ToxArchiv
{
    /// <summary>Hauptfenster, Teil: Testmodi (Bildschirmfotos) des Bereichs „Sichern“ – nur mit data=&lt;Testordner&gt;.</summary>
    public partial class MainForm
    {
        // ---------- Testmodi des Bereichs „Sichern“ ----------

        /// <summary>
        /// Testmodi des Bereichs „Sichern“, nur mit data=&lt;Testordner&gt; (Program.IsBackupShot):
        ///   sichern           – Liste mit allen Zuständen aus dem vorbereiteten Verlauf. Damit auch „wartet“ zu sehen ist, hält der
        ///                       Testmodus die Benutzersperre (wie ein anderer Prozess) und reiht Probeläufe des letzten Auftrags
        ///                       mit mehreren Zielen ein; danach wird alles wieder abgebrochen (ohne Verlaufszeile).
        ///   sichern:probelauf – echter Probelauf des ersten Auftrags mit nur lokalen, vorhandenen Zielen; fotografiert das Fenster.
        ///   sichern:protokoll – öffnet das neueste Protokoll im Verlauf des ersten Ziels, das eines hat.
        ///   sichern:lauf      – Lauf über die Oberfläche mit diesem Auftrag: Probelauf, „Jetzt sichern“ mit „Abbrechen“ in der
        ///                       Statuszeile beim Übertragen, „Jetzt sichern“ (setzt fort), „Abgleichlauf“. Ergebnisse nach
        ///                       &lt;png&gt;.txt; Fotos &lt;png&gt; (am Ende) sowie …_probe.png, …_abgebrochen.png, …_laeuft.png.
        /// </summary>
        void ShotBackup(string mode)
        {
            ShowView(true, false);
            string stem = Path.ChangeExtension(ShotFile, null);
            Action<int, Action> after = (ms, a) =>
            {
                var tm = new System.Windows.Forms.Timer { Interval = ms };
                tm.Tick += delegate { tm.Stop(); tm.Dispose(); a(); };
                tm.Start();
            };
            Action finish = null;
            finish = delegate
            {
                if (IsDisposed) return;
                if (backupQueue.Busy) { backupQueue.CancelAll(); after(300, finish); return; }
                Close();
            };
            BackupJob local = backupView.TestJobs.FirstOrDefault(j => j.Targets.Count > 0 && j.Targets.All(x => x.Kind == TargetKind.Local && Directory.Exists(x.Path)));
            switch (mode)
            {
                case @"sichern":
                    {
                        IDisposable held = null;
                        try { held = RunLock.TryAcquire(); } catch (Exception) { }
                        // letzter Auftrag mit mehreren Zielen: für sein erstes Ziel Probelauf und Lauf einreihen (wartet auf die
                        // Sperre bzw. wartet), die übrigen Ziele behalten ihren Zustand
                        BackupJob waiting = backupView.TestJobs.LastOrDefault(j => j.Targets.Count > 1);
                        if (waiting != null && backupView.TestSelect(waiting.Name, waiting.Targets[0].Name))
                        {
                            backupView.TestRun(RunKind.DryRun);
                            backupView.TestRun(RunKind.Regular);
                        }
                        // ein Ziel mit Verlauf wählen (am liebsten eines mit Anmeldefehler), damit unten der Verlauf zu sehen ist
                        var withHistory = backupView.TestJobs.SelectMany(j => j.Targets.Select(x => new { j, x, h = RunHistory.Read(j.Id, x.Id) }))
                            .Where(a => a.h.Count > 1).ToList();
                        var pickT = withHistory.FirstOrDefault(a => a.h[a.h.Count - 1].Result == RunResult.AuthExpired) ?? withHistory.FirstOrDefault();
                        if (pickT != null) backupView.TestSelect(pickT.j.Name, pickT.x.Name);
                        after(1500, delegate
                        {
                            SaveShot(this, ShotFile);
                            backupQueue.CancelAll();
                            after(500, delegate { if (held != null) held.Dispose(); finish(); });
                        });
                        return;
                    }
                case @"sichern:probelauf":
                    if (local == null) { File.WriteAllText(ShotFile + @".txt", @"kein Auftrag mit nur lokalen, vorhandenen Zielen"); finish(); return; }
                    backupView.WindowOpened += f => { if (f is ProbeForm) after(800, delegate { SaveDialogShot(f, ShotFile); f.Close(); finish(); }); };
                    backupView.TestSelect(local.Name, null);
                    backupView.TestRun(RunKind.DryRun);
                    return;
                case @"sichern:protokoll":
                    backupView.WindowOpened += f => { if (f is LogForm) after(700, delegate { SaveDialogShot(f, ShotFile); f.Close(); finish(); }); };
                    foreach (var j in backupView.TestJobs)
                        foreach (var tg in j.Targets)
                            if (RunHistory.Read(j.Id, tg.Id).Any(e => e.LogPath != null && File.Exists(e.LogPath)) && backupView.TestSelect(j.Name, tg.Name) && backupView.TestOpenNewestLog())
                                return;
                    File.WriteAllText(ShotFile + @".txt", @"kein Protokoll im Verlauf des Testordners");
                    finish();
                    return;
                case @"sichern:lauf":
                    ShotBackupRun(local, stem, after, finish);
                    return;
                default:
                    File.WriteAllText(ShotFile + @".txt", @"unbekannter Modus: " + mode);
                    finish();
                    return;
            }
        }

        /// <summary>sichern:lauf – siehe ShotBackup. Jeder Schritt startet über denselben Weg wie der Knopf (BackupView.TestRun)
        /// und geht weiter, wenn die Warteschlange leer ist und ihre Ereignisse verarbeitet sind.</summary>
        void ShotBackupRun(BackupJob local, string stem, Action<int, Action> after, Action finish)
        {
            var log = new System.Text.StringBuilder();
            Action<string> say = s => log.AppendLine(DateTime.Now.ToString(@"HH:mm:ss.fff") + @"  " + s);
            Action write = () => File.WriteAllText(ShotFile + @".txt", log.ToString());
            if (local == null) { say(@"kein Auftrag mit nur lokalen, vorhandenen Zielen"); write(); finish(); return; }
            string jn = local.Name, tn = local.Targets[0].Name, target = local.Targets[0].Path;
            Func<string> files = () =>
            {
                int src = local.Sources.Sum(s => Directory.Exists(s.Path) ? Directory.EnumerateFiles(s.Path, @"*", SearchOption.AllDirectories).Count() : 0);
                string cur = Path.Combine(target, TargetLayout.Current);
                int dst = Directory.Exists(cur) ? Directory.EnumerateFiles(cur, @"*", SearchOption.AllDirectories).Count() : 0;
                return @"Quelle " + src + @" Dateien, Ziel/aktuell " + dst + @" Dateien";
            };
            RunReport rep = null;
            backupQueue.Finished += (it, r) => rep = r;   // Hintergrund-Thread; gelesen erst, wenn die Warteschlange leer ist
            Form probe = null;
            backupView.WindowOpened += f => { if (f is ProbeForm) probe = f; };
            Action<RunKind, Action, Action> step = (kind, onRunning, then) =>
            {
                rep = null;
                backupView.TestSelect(jn, null);
                say(@"Knopf: " + BackupStatus.KindText(kind));
                backupView.TestRun(kind);
                bool seen = false;
                var poll = new System.Windows.Forms.Timer { Interval = 50 };
                poll.Tick += delegate
                {
                    var cur = backupQueue.Current;
                    if (!seen && cur != null && cur.State == QueueState.Running) { seen = true; if (onRunning != null) onRunning(); }
                    if (backupQueue.Busy || rep == null) return;
                    poll.Stop(); poll.Dispose();
                    var r = rep;
                    // erst die schon eingereihten Ereignisse der Warteschlange verarbeiten lassen (Liste, Verlauf, Fenster)
                    BeginInvoke((Action)delegate
                    {
                        say(@"  Ergebnis " + r.Result + (r.Cancelled ? @" (abgebrochen)" : @"") + @", neu " + r.New + @", geändert " + r.Changed +
                            @", gelöscht " + r.Deleted + @", geplant " + r.Planned.Count + @", Fehler: " + string.Join(@" | ", r.Errors));
                        say(@"  Zustand in der Liste: Ziel " + backupView.TestStateText(jn, tn) + @" / Auftrag " + backupView.TestStateText(jn, null));
                        say(@"  Statuszeile: " + lblStatus.Text);
                        say(@"  " + files());
                        then();
                    });
                };
                poll.Start();
            };
            after(30 * 60 * 1000, delegate { say(@"Zeitüberschreitung"); write(); finish(); });
            say(@"Start: " + files());
            // 1. Probelauf: Fenster mit den geplanten Änderungen
            step(RunKind.DryRun, null, delegate
            {
                if (probe != null) { SaveDialogShot(probe, stem + @"_probe.png"); probe.Close(); say(@"  Fenster Probelauf fotografiert"); }
                else say(@"  FEHLER: kein Fenster Probelauf");
                // 2. Jetzt sichern, beim Übertragen „Abbrechen“ in der Statuszeile
                step(RunKind.Regular, delegate
                {
                    var item = backupQueue.Current;
                    // beim Übertragen zeigt rclone „… von … übertragen“
                    string sent = L.F("{0} von {1} übertragen", @"", @"").Trim();
                    sent = sent.Substring(sent.LastIndexOf(' ') + 1);
                    var w = new System.Windows.Forms.Timer { Interval = 20 };
                    int ticks = 0;
                    w.Tick += delegate
                    {
                        var p = backupQueue.Progress;
                        string text = p != null ? p.Text : null;
                        if (backupQueue.Current == null || !ReferenceEquals(backupQueue.Current, item)) { w.Stop(); w.Dispose(); say(@"  Lauf endete vor dem Abbrechen"); return; }
                        // mitten im Übertragen: sobald die ersten Dateien im Testziel unter „aktuell“ liegen
                        bool copying = text != null && text.EndsWith(sent);
                        string akt = Path.Combine(target, TargetLayout.Current);
                        bool some = copying && Directory.Exists(akt) && Directory.EnumerateFiles(akt, @"*", SearchOption.AllDirectories).Any();
                        if (!some && ++ticks < 1500) return;
                        w.Stop(); w.Dispose();
                        say(@"  Abbrechen (Statuszeile) bei: " + text + @" – Knopf aktiv: " + btnCancel.Enabled);
                        btnCancel.PerformClick();
                    };
                    w.Start();
                }, delegate
                {
                    SaveShot(this, stem + @"_abgebrochen.png");
                    // 3. Jetzt sichern: setzt fort
                    step(RunKind.Regular, delegate { after(300, delegate { SaveShot(this, stem + @"_laeuft.png"); say(@"  Foto während des Laufs"); }); }, delegate
                    {
                        // 4. Abgleichlauf
                        step(RunKind.Full, null, delegate
                        {
                            backupView.TestSelect(jn, tn);
                            after(500, delegate { SaveShot(this, ShotFile); write(); finish(); });
                        });
                    });
                });
            });
        }
    }
}
