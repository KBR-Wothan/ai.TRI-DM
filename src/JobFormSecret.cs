using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ToxArchiv
{
    /// <summary>Womit das Auftragsfenster startet, wenn die Übersicht es auf einem Ziel öffnet.</summary>
    public enum JobStart { None, Sheet, EnterPassword }

    /// <summary>
    /// Auftragsfenster, Teil: Aktionen für ein gewähltes verschlüsseltes Ziel – „Notfallblatt …“, „Kennwort ändern …“,
    /// „Kennwort eingeben …“ (nur wenn das Kennwort auf diesem Rechner nicht lesbar ist), „Ort ändern …“. Was gerade geht,
    /// entscheidet BackupStatus.EncryptedActions; geprüft wird in TargetSetup (EnterPassword, MoveCheck) und PasswordChange,
    /// die Seiten für Ort, neues Kennwort und Notfallblatt kommen aus dem Zielassistenten (TargetWizardModes.cs). Länger
    /// dauernde Prüfungen laufen im Hintergrund mit Fortschritt und „Abbrechen“ (RunWork).
    /// </summary>
    public sealed partial class JobForm
    {
        /// <summary>Ziel, das beim Öffnen gewählt wird (Übersicht: „Notfallblatt bestätigen“, „Kennwort eingeben“), sonst null.</summary>
        public string StartTargetId;
        /// <summary>Aktion, die beim Öffnen für StartTargetId startet.</summary>
        public JobStart StartWith;

        Panel pnlEncrypted;
        Button btnSheet, btnChangePw, btnEnterPw, btnMove;
        readonly Label lblEncWhy = new Label();

        Control BuildEncryptedRow()
        {
            var box = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 0), Visible = false };
            box.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            var head = UiUtil.Lbl("Verschlüsseltes Ziel:");
            head.Margin = new Padding(0, 8, 6, 0);
            row.Controls.Add(head);
            btnSheet = EncButton(row, "Notfallblatt …", SheetAction, "Erzeugt ein neues Notfallblatt mit dem Kennwort und den Befehlen für alle verschlüsselten Ziele dieses Auftrags und fragt danach, ob es sicher abgelegt ist.");
            btnChangePw = EncButton(row, "Kennwort ändern …", ChangePassword, "Ändert das Kennwort an allen verschlüsselten Zielen dieses Auftrags. Danach gilt nur noch das neue; ein neues Notfallblatt ist nötig.");
            btnEnterPw = EncButton(row, "Kennwort eingeben …", EnterPassword, "Das Kennwort fehlt auf diesem Rechner, ist nicht lesbar oder passt nicht zur Sicherung (z. B. nach dem Umzug auf einen neuen Rechner): das Kennwort vom Notfallblatt eintragen. Es wird an den Zielen geprüft.");
            btnMove = EncButton(row, "Ort ändern …", MoveTarget, "Die Sicherung wurde an einen anderen Ort verschoben (anderes Laufwerk, anderer Ordner): den neuen Ort wählen. Dort muss genau diese Sicherung liegen.");
            box.Controls.Add(row);
            lblEncWhy.AutoSize = true; lblEncWhy.MaximumSize = new Size(TextWidth, 0); lblEncWhy.Margin = new Padding(0, 0, 0, 2);
            lblEncWhy.ForeColor = SystemColors.GrayText;
            box.Controls.Add(lblEncWhy);
            pnlEncrypted = box;
            return box;
        }

        Button EncButton(Control row, string text, Action click, string hint)
        {
            var b = UiUtil.Btn(text, delegate { click(); });
            b.Margin = new Padding(0, 3, 6, 3);
            UiUtil.Hint(tip, b, hint);
            row.Controls.Add(b);
            return b;
        }

        BackupStatus.EncryptedActionSet Actions(BackupTarget t)
        {
            return BackupStatus.EncryptedActions(work, t, dirty, Queue != null ? Queue.Items : null);
        }

        /// <summary>Zeile der verschlüsselten Aktionen: nur bei einem gewählten verschlüsselten Ziel; was nicht geht, ist
        /// gesperrt, der Grund steht darunter.</summary>
        void UpdateEncrypted()
        {
            if (pnlEncrypted == null) return;
            var t = SelectedTarget();
            var a = Actions(t);
            pnlEncrypted.Visible = a.Any;
            if (!a.Any) return;
            btnSheet.Enabled = a.Sheet;
            btnChangePw.Enabled = a.Change;
            btnEnterPw.Visible = a.ShowEnter;
            btnEnterPw.Enabled = a.Enter;
            btnMove.Enabled = a.Move;
            var why = new List<string>();
            // ein gemeinsamer Grund (Kennwort nicht lesbar) nur einmal
            foreach (var w in new[] { a.SheetWhy, a.ChangeWhy, a.MoveWhy })
                if (w != null && !why.Contains(w)) why.Add(w);
            lblEncWhy.Text = string.Join("\r\n", why);
            lblEncWhy.Visible = why.Count > 0;
        }

        // Beim Öffnen aus der Übersicht: das Ziel wählen und die Aktion starten
        void Started()
        {
            if (StartTargetId == null) return;
            for (int i = 0; i < gridTgt.Rows.Count; i++)
                if (gridTgt.Rows[i].Tag is BackupTarget t && string.Equals(t.Id, StartTargetId, StringComparison.OrdinalIgnoreCase))
                {
                    gridTgt.ClearSelection();
                    gridTgt.Rows[i].Selected = true;
                    gridTgt.CurrentCell = gridTgt.Rows[i].Cells[0];
                }
            var a = Actions(SelectedTarget());
            if (StartWith == JobStart.Sheet && a.Sheet) SheetAction();
            else if (StartWith == JobStart.EnterPassword && a.ShowEnter && a.Enter) EnterPassword();
        }

        void Refuse(string why, string caption)
        {
            if (!string.IsNullOrEmpty(why)) UiUtil.Box(this, why, caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // ---------- Notfallblatt ----------

        // Neues Blatt für alle verschlüsselten Ziele (Seite Notfallblatt des Assistenten); mit Haken gelten alle als bestätigt
        void SheetAction()
        {
            var t = SelectedTarget();
            var a = Actions(t);
            if (!a.Sheet) { Refuse(a.SheetWhy, "Notfallblatt"); return; }
            ReadFields();   // der Name, wie er gerade im Fenster steht
            if (TargetWizard.ConfirmSheet(this, work) != true) return;
            bool changed = false;
            foreach (var x in work.Targets)
                if (x.Mode == StoreMode.Encrypted && !x.SheetConfirmed) { x.SheetConfirmed = true; changed = true; }
            if (changed) { MarkDirty(); FillTargets(); }
        }

        // Nach dem Umbenennen (gespeichert): ein Blatt mit dem neuen Namen anbieten. Die Bestätigung bleibt – Kennwort und
        // Befehle des alten Blatts gelten weiter.
        void OfferSheetAfterRename()
        {
            if (isNew || storedName == null || storedName == work.Name || !work.HasEncrypted) return;
            if (UiUtil.Box(this, L.T("Notfallblatt mit dem neuen Namen erzeugen?"), "Auftrag speichern", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button1) != DialogResult.Yes) return;
            string pw;
            try { pw = TargetSetup.JobPassword(work); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { pw = null; }
            if (pw == null) { UiUtil.Box(this, L.T("Das Kennwort des Auftrags ist nicht lesbar."), "Notfallblatt", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            using (var d = new SaveFileDialog())
            {
                d.Title = L.T("Notfallblatt speichern");
                d.Filter = L.T("HTML-Seite") + @" (*.html)|*.html";
                d.DefaultExt = @"html";
                d.AddExtension = true;
                d.OverwritePrompt = true;
                d.FileName = TargetSetup.SheetFileName(work.Name);
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    List<Account> accs;
                    try { accs = AccountStore.Load(); } catch (Exception) { accs = new List<Account>(); }
                    EmergencySheet.Save(d.FileName, EmergencySheet.Html(TargetSetup.SheetJob(work), pw, accs, DateTime.Now));
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
                {
                    UiUtil.Box(this, L.T("Das Notfallblatt ließ sich nicht speichern:") + " " + ex.Message, "Notfallblatt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        // ---------- Kennwort ändern ----------

        // Nur gespeichert und ohne Lauf dieses Auftrags (EncryptedActions). Arbeitet auf dem gespeicherten Auftrag
        // (PasswordChange speichert selbst); danach das Fenster neu füllen und das neue Notfallblatt anbieten.
        void ChangePassword()
        {
            var a = Actions(SelectedTarget());
            if (!a.Change) { Refuse(a.ChangeWhy, "Kennwort ändern"); return; }
            string pw = TargetWizard.PickPassword(this, work);
            if (pw == null) return;
            string id = work.Id;
            RunWork(L.T("Kennwort ändern"), p => { PasswordChange.Run(id, pw, p); return true; }, out Exception ex);
            bool changed;
            try { changed = JobSecret.Read(id) == pw; } catch (Exception) { changed = false; }
            pw = null;
            if (changed) StoredChanged = true;
            if (!changed)
            {
                string msg = ex is OperationCanceledException ? L.T("Abgebrochen. Das Kennwort ist unverändert.") : ex != null ? ex.Message : L.T("Das Kennwort ist unverändert.");
                UiUtil.Box(this, msg, "Kennwort ändern", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            // das neue Kennwort gilt; ein Rest (alter Schlüssel nicht entfernt, Buchführung nicht gespeichert) steht in der Meldung
            string note = ex == null ? "" : "\r\n\r\n" + (ex is OperationCanceledException
                ? L.T("Das Entfernen des alten Kennworts an den Zielen wurde abgebrochen; das holt der nächste Lauf nach.") : ex.Message);
            Reload();
            UiUtil.Box(this, L.T("Das Kennwort ist geändert. Bitte jetzt das neue Notfallblatt speichern und bestätigen – das alte gilt nicht mehr.") + note,
                "Kennwort ändern", MessageBoxButtons.OK, MessageBoxIcon.Information);
            SheetAction();
        }

        // Das Fenster aus dem gespeicherten Auftrag neu füllen (nach „Kennwort ändern“, das den Auftrag selbst speichert)
        void Reload()
        {
            BackupJob stored = null;
            try { stored = JobStore.Load().Find(j => string.Equals(j.Id, work.Id, StringComparison.OrdinalIgnoreCase)); }
            catch (Exception ex) { UiUtil.Box(this, L.T("Die Aufträge sind nicht lesbar.") + "\r\n\r\n" + ex.Message, "Kennwort ändern", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            if (stored == null) return;
            work = stored.Clone();
            Fill();
            dirty = false;
            UpdateEncrypted();
        }

        // ---------- Kennwort eingeben ----------

        // Das Kennwort vom Notfallblatt: an den Zielen geprüft (TargetSetup.EnterPassword), erst dann abgelegt
        void EnterPassword()
        {
            var a = Actions(SelectedTarget());
            if (!a.ShowEnter || !a.Enter) return;
            string typed = AskPassword();
            if (typed == null) return;
            var job = work.Clone();
            string err = RunWork(L.T("Kennwort eingeben"), p => TargetSetup.EnterPassword(job, typed, p), out Exception ex);
            typed = null;
            if (ex != null) err = ex is OperationCanceledException ? L.T("Abgebrochen. Gespeichert wurde nichts.") : ex.Message;
            if (err != null) { UiUtil.Box(this, err, "Kennwort eingeben", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            StoredChanged = true;
            UpdateEncrypted();
            UiUtil.Box(this, L.T("Das Kennwort passt und ist auf diesem Rechner abgelegt."), "Kennwort eingeben", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // Eingabe des vorhandenen Kennworts (verdeckt, „Kennwort anzeigen“). Jedes Kennwort gilt – geprüft wird an den Zielen.
        string AskPassword()
        {
            using (var f = new Form())
            {
                f.Text = L.T("Kennwort eingeben"); f.Font = Font; f.AutoScaleMode = AutoScaleMode.Dpi; f.StartPosition = FormStartPosition.CenterParent;
                f.FormBorderStyle = FormBorderStyle.FixedDialog; f.MaximizeBox = false; f.MinimizeBox = false; f.ShowInTaskbar = false;
                f.AutoSize = true; f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                var t = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Padding = new Padding(12) };
                var l = new Label { AutoSize = true, MaximumSize = new Size(440, 0), Margin = new Padding(0, 0, 0, 8) };
                l.Text = L.T("Das Kennwort dieses Auftrags fehlt auf diesem Rechner, ist nicht lesbar oder passt nicht zur Sicherung, zum Beispiel nach dem Umzug auf einen neuen Rechner. Bitte das Kennwort vom Notfallblatt eintragen. Es wird an den Zielen geprüft und erst dann abgelegt.");
                var box = new TextBox { Width = 360, UseSystemPasswordChar = true, Margin = new Padding(0, 0, 0, 4) };
                var show = new CheckBox { AutoSize = true, Text = L.T("Kennwort anzeigen"), Margin = new Padding(0, 0, 0, 8) };
                show.CheckedChanged += delegate { box.UseSystemPasswordChar = !show.Checked; };
                var row = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
                var cancel = UiUtil.Btn("Abbrechen", null); cancel.DialogResult = DialogResult.Cancel;
                var ok = UiUtil.Btn("Prüfen und ablegen", null); ok.DialogResult = DialogResult.OK;
                row.Controls.Add(cancel); row.Controls.Add(ok);
                t.Controls.Add(l); t.Controls.Add(UiUtil.Lbl("Kennwort vom Notfallblatt:")); t.Controls.Add(box); t.Controls.Add(show); t.Controls.Add(row);
                f.Controls.Add(t);
                f.AcceptButton = ok; f.CancelButton = cancel;
                string typed = f.ShowDialog(this) == DialogResult.OK ? box.Text : null;
                box.Text = "";
                return string.IsNullOrEmpty(typed) ? null : typed;
            }
        }

        // ---------- Ort ändern ----------

        // Die Sicherung liegt jetzt woanders: neuen Ort wählen (Seiten des Assistenten), dort muss dieselbe Sicherung liegen
        // (TargetSetup.MoveCheck); dann gilt das Notfallblatt dieses Ziels als unbestätigt
        void MoveTarget()
        {
            var t = SelectedTarget();
            var a = Actions(t);
            if (!a.Move) { Refuse(a.MoveWhy, "Ort ändern"); return; }
            ReadFields();
            var place = TargetWizard.PickPlace(this, work, t, Queue);
            if (place == null) return;
            if (place.Kind == t.Kind && TargetSetup.SameTarget(t, place)) return;   // derselbe Ort: keine Änderung
            var job = work.Clone();
            var probe = job.Targets.Find(x => x.Id == t.Id);
            string err = RunWork(L.T("Ort ändern"), p => TargetSetup.MoveCheck(job, probe, place, p), out Exception ex);
            if (ex != null) err = ex is OperationCanceledException ? L.T("Abgebrochen.") : ex.Message;
            if (err != null) { UiUtil.Box(this, err, "Ort ändern", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            t.Kind = probe.Kind; t.Remote = probe.Remote; t.Path = probe.Path; t.SheetConfirmed = probe.SheetConfirmed;
            try { accounts = AccountStore.Load(); } catch (Exception) { }
            MarkDirty();
            FillTargets();
            if (UiUtil.Box(this, L.T("Der Ort ist geändert. Das Notfallblatt nennt noch den alten Ort; bis ein neues bestätigt ist, wird dieses Ziel nicht gesichert.") + "\r\n\r\n" +
                L.T("Jetzt ein neues Notfallblatt erzeugen?"), "Ort ändern", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                SheetAction();
        }

        // ---------- Arbeit im Hintergrund ----------

        /// <summary>Führt task im Hintergrund aus, während ein kleines Fenster Fortschritt (Progress.Text) und „Abbrechen“
        /// zeigt (setzt Progress.Cancel). error: die Ausnahme von task, sonst null.</summary>
        T RunWork<T>(string title, Func<Progress, T> task, out Exception error)
        {
            var p = new Progress();
            T result = default(T);
            Exception err = null;
            bool done = false;
            using (var f = new Form())
            using (var timer = new Timer { Interval = 200 })
            {
                f.Text = title; f.Font = Font; f.AutoScaleMode = AutoScaleMode.Dpi; f.StartPosition = FormStartPosition.CenterParent;
                f.FormBorderStyle = FormBorderStyle.FixedDialog; f.MaximizeBox = false; f.MinimizeBox = false; f.ShowInTaskbar = false;
                f.ControlBox = false; f.AutoSize = true; f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                var t = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Padding = new Padding(14) };
                var lbl = new Label { AutoSize = true, MinimumSize = new Size(420, 0), MaximumSize = new Size(420, 0), Text = title + @" …", Margin = new Padding(0, 0, 0, 8) };
                var bar = new ProgressBar { Style = ProgressBarStyle.Marquee, Width = 420, Height = 16, Margin = new Padding(0, 0, 0, 10) };
                var row = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
                var cancel = UiUtil.Btn("Abbrechen", null);
                cancel.Click += delegate { p.Cancel = true; cancel.Enabled = false; lbl.Text = L.T("Wird abgebrochen …"); };
                row.Controls.Add(cancel);
                t.Controls.Add(lbl); t.Controls.Add(bar); t.Controls.Add(row);
                f.Controls.Add(t);
                timer.Tick += delegate { if (!p.Cancel && !string.IsNullOrEmpty(p.Text)) lbl.Text = p.Text; };
                f.FormClosing += (s, e) => { if (!done) { e.Cancel = true; p.Cancel = true; } };
                f.Shown += delegate
                {
                    timer.Start();
                    Task.Run(() =>
                    {
                        try { result = task(p); }
                        catch (Exception ex) { err = ex; }
                        try { f.BeginInvoke((Action)delegate { timer.Stop(); done = true; f.DialogResult = DialogResult.OK; }); }
                        catch (InvalidOperationException) { }
                    });
                };
                f.ShowDialog(this);
            }
            error = err;
            return result;
        }
    }
}
