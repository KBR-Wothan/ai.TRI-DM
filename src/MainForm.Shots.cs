using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ToxArchiv
{
    /// <summary>Hauptfenster, Teil: Testmodi (Bildschirmfotos) des Bereichs „Sichern“ und der Vergleichsansicht – nur mit
    /// data=&lt;Testordner&gt;.</summary>
    public partial class MainForm
    {
        // ---------- Testmodi des Bereichs „Sichern“ ----------

        /// <summary>
        /// Testmodi des Bereichs „Sichern“, nur mit data=&lt;Testordner&gt; (Program.IsBackupShot):
        ///   sichern           – Liste mit allen Zuständen aus dem vorbereiteten Verlauf. Damit auch „wartet“ zu sehen ist, hält der
        ///                       Testmodus die Benutzersperre (wie ein anderer Prozess) und reiht Probeläufe des letzten Auftrags
        ///                       mit mehreren Zielen ein; danach wird alles wieder abgebrochen (ohne Verlaufszeile).
        ///   sichern:verschluesselt – Liste mit dem ersten verschlüsselten Ziel gewählt (Zustände aus dem Testordner, z. B. in
        ///                       Ordnung, Notfallblatt nicht bestätigt, Kennwort fehlt); Zustandstexte nach &lt;png&gt;.txt.
        ///   sichern:probelauf – echter Probelauf des ersten Auftrags mit nur lokalen, vorhandenen Zielen; fotografiert das Fenster.
        ///   sichern:protokoll – öffnet das neueste Protokoll im Verlauf des ersten Ziels, das eines hat.
        ///   sichern:lauf      – Lauf über die Oberfläche mit diesem Auftrag: Probelauf, „Jetzt sichern“ mit „Abbrechen“ in der
        ///                       Statuszeile beim Übertragen, „Jetzt sichern“ (setzt fort), „Abgleichlauf“. Ergebnisse nach
        ///                       &lt;png&gt;.txt; Fotos &lt;png&gt; (am Ende) sowie …_probe.png, …_abgebrochen.png, …_laeuft.png.
        ///   vergleich         – „Vergleichen …“ auf dem ersten Ziel dieses Auftrags: nach dem Einlesen ein Foto der Wurzel
        ///                       (…_wurzel.png), dann hinein bis zum Ordner mit einer abweichenden Datei („Nur Unterschiede“).
        ///   vergleich:alle    – ebenso mit dem Filter „Alle“.
        ///   vergleich:tasten  – Bedienung mit den Tasten der Ansicht (Enter, Einfg, F5, Rücktaste, Tab, Strg+R; die Zeile wird
        ///                       wie mit den Pfeiltasten gewählt): holt die abweichende Datei in &lt;png&gt;-holen, wo schon eine
        ///                       gleichnamige liegt. Protokoll nach &lt;png&gt;.txt; Fotos &lt;png&gt;, …_markiert.png und
        ///                       …_geholt.png (Meldung).
        ///   vergleich:fehler  – „Vergleichen …“ auf dem ersten Cloud-Ziel (im Testordner ohne Anmeldung): Fehler im Fenster.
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
                case @"sichern:verschluesselt":
                    {
                        // erstes verschlüsseltes Ziel (am liebsten eines in Ordnung) wählen: Zeile mit Ständen, Hinweis statt
                        // „Vergleichen …“; die übrigen verschlüsselten Ziele zeigen ihre Zustände (Notfallblatt, Kennwort)
                        var enc = backupView.TestJobs.SelectMany(j => j.Targets.Where(x => x.Mode == StoreMode.Encrypted).Select(x => new { j, x })).ToList();
                        var pick = enc.FirstOrDefault(a => a.x.SheetConfirmed && !JobSecret.Lost(a.j.Id)) ?? enc.FirstOrDefault();
                        if (pick == null) { File.WriteAllText(ShotFile + @".txt", @"kein verschlüsseltes Ziel im Testordner"); finish(); return; }
                        backupView.TestSelect(pick.j.Name, pick.x.Name);
                        after(800, delegate
                        {
                            File.WriteAllText(ShotFile + @".txt", string.Join("\r\n", enc.Select(a => a.j.Name + @" → " + a.x.Name + @": " + backupView.TestStateText(a.j.Name, a.x.Name))));
                            SaveShot(this, ShotFile);
                            finish();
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
                case @"vergleich":
                case @"vergleich:alle":
                case @"vergleich:tasten":
                    ShotCompare(mode, local, local != null ? local.Targets[0] : null, stem, after, finish);
                    return;
                case @"vergleich:fehler":
                    {
                        // erstes Cloud-Ziel: im Testordner ohne Anmeldung → Fehler im Fenster mit „Neu anmelden …“
                        var cloud = backupView.TestJobs.SelectMany(j => j.Targets.Where(x => x.IsCloud).Select(x => new { j, x })).FirstOrDefault();
                        ShotCompare(mode, cloud != null ? cloud.j : null, cloud != null ? cloud.x : null, stem, after, finish);
                        return;
                    }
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
                    var w = new System.Windows.Forms.Timer { Interval = 20 };
                    int ticks = 0;
                    w.Tick += delegate
                    {
                        var p = backupQueue.Progress;
                        string text = p != null ? p.Text : null;
                        if (backupQueue.Current == null || !ReferenceEquals(backupQueue.Current, item)) { w.Stop(); w.Dispose(); say(@"  Lauf endete vor dem Abbrechen"); return; }
                        // mitten im Übertragen (der Lauf zeigt Mengen: „… von … übertragen (… %)“): sobald die ersten Dateien
                        // im Testziel unter „aktuell“ liegen
                        bool copying = p != null && p.Percent >= 0;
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

        /// <summary>vergleich, vergleich:alle, vergleich:tasten, vergleich:fehler – siehe ShotBackup. Öffnet die Ansicht über
        /// denselben Weg wie der Knopf (BackupView.TestCompare) auf dem Ziel tg des Auftrags local.</summary>
        void ShotCompare(string mode, BackupJob local, BackupTarget tg, string stem, Action<int, Action> after, Action finish)
        {
            var log = new System.Text.StringBuilder();
            Action<string> say = s => log.AppendLine(DateTime.Now.ToString(@"HH:mm:ss.fff") + @"  " + s);
            CompareForm cf = null;
            bool over = false;
            Action done = () =>
            {
                if (over) return;
                over = true;
                File.WriteAllText(ShotFile + @".txt", log.ToString());
                if (cf != null && !cf.IsDisposed) cf.Close();
                finish();
            };
            if (local == null || tg == null) { say(mode == @"vergleich:fehler" ? @"kein Cloud-Ziel im Testordner" : @"kein Auftrag mit nur lokalen, vorhandenen Zielen"); done(); return; }
            after(10 * 60 * 1000, delegate { say(@"Zeitüberschreitung"); done(); });
            backupView.WindowOpened += f =>
            {
                if (!(f is CompareForm) || cf != null) return;
                cf = (CompareForm)f;
                say(@"Fenster offen: " + cf.Text);
                bool first = true;
                cf.Loaded += delegate
                {
                    if (!first) return;
                    first = false;
                    say(@"Eingelesen: " + cf.TestState());
                    after(500, delegate
                    {
                        if (mode == @"vergleich:tasten") { ShotCompareKeys(cf, stem, say, after, done); return; }
                        if (mode == @"vergleich:fehler") { SaveDialogShot(cf, ShotFile); done(); return; }
                        if (mode == @"vergleich") SaveDialogShot(cf, stem + @"_wurzel.png");
                        if (mode == @"vergleich:alle") cf.TestShowAll(true);
                        cf.TestOpenDiffFolder();
                        say(@"Ordner mit Unterschied: " + cf.TestState());
                        after(500, delegate { SaveDialogShot(cf, ShotFile); done(); });
                    });
                };
            };
            if (!backupView.TestSelect(local.Name, tg.Name)) { say(@"Zielzeile nicht gefunden"); done(); return; }
            say(@"Knopf: Vergleichen …");
            backupView.TestCompare();
            if (cf == null) { say(@"FEHLER: kein Fenster geöffnet"); done(); }
        }

        /// <summary>vergleich:tasten: Ordner mit Enter öffnen bis zur abweichenden Datei, Einfg markiert sie, F5 holt sie in einen
        /// Ordner mit gleichnamiger Datei (Meldung fotografiert), Rücktaste, Tab, Strg+R liest neu ein.</summary>
        void ShotCompareKeys(CompareForm cf, string stem, Action<string> say, Action<int, Action> after, Action done)
        {
            for (int i = 0; i < 20; i++)
            {
                if (cf.TestMoveTo(e => !e.IsDir && e.State == CompareState.Different)) break;
                if (!cf.TestMoveTo(e => e.IsDir && e.Diffs > 0)) break;
                say(@"Pfeiltasten: " + cf.TestState());
                cf.TestKey(Keys.Enter);
                say(@"Enter: " + cf.TestState());
            }
            var file = cf.TestCurrent;
            if (file == null || file.IsDir) { say(@"FEHLER: keine abweichende Datei gefunden"); done(); return; }
            say(@"Pfeiltasten: " + cf.TestState());
            string holen = stem + @"-holen";
            if (Directory.Exists(holen)) Directory.Delete(holen, true);
            Directory.CreateDirectory(holen);
            File.WriteAllText(Path.Combine(holen, file.Name), @"liegt schon da");
            cf.TestKey(Keys.Insert);
            say(@"Einfg: " + cf.TestState());
            SaveDialogShot(cf, stem + @"_markiert.png");
            cf.TestFetchDir = holen;
            cf.FetchDone += (n, err) =>
            {
                say(@"F5 geholt: " + n + (err != null ? @" – Fehler: " + err.Message : @""));
                foreach (var f in Directory.GetFiles(holen, @"*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
                    say(@"  " + Path.GetFileName(f) + @" = " + new FileInfo(f).Length + @" Bytes" + (File.ReadAllText(f) == @"liegt schon da" ? @" (unverändert, lag schon da)" : @""));
                say(@"  Temporäre Ordner übrig: " + Directory.GetDirectories(holen).Length);
                if (err != null) after(300, done);
            };
            cf.DialogOpened += d =>
            {
                d.Shown += delegate { after(600, delegate { SaveDialogShot(d, stem + @"_geholt.png"); say(@"  Meldung fotografiert"); d.Close(); }); };
                d.FormClosed += delegate
                {
                    after(400, delegate
                    {
                        cf.TestKey(Keys.Back);
                        say(@"Rücktaste: " + cf.TestState());
                        cf.TestKey(Keys.Tab);
                        say(@"Tab: " + cf.TestState());
                        cf.Loaded += delegate
                        {
                            say(@"Strg+R eingelesen: " + cf.TestState());
                            after(500, delegate { SaveDialogShot(cf, ShotFile); done(); });
                        };
                        cf.TestKey(Keys.Control | Keys.R);
                    });
                };
            };
            cf.TestKey(Keys.F5);
        }
    }
}
