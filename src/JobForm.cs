using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace ToxArchiv
{
    /// <summary>
    /// Auftragsfenster (Neu / Bearbeiten): Name, Quellen (mit ihrem Ordnernamen am Ziel), Ziele (Ablageart, Cloud-Hinweis),
    /// Ausschlüsse und Optionen. Das Fenster arbeitet auf einer Kopie des Auftrags und ersetzt ihn erst bei „Speichern“ in der
    /// Auftragsliste (JobStore); Result ist dann der gespeicherte Auftrag, sonst null. Geprüft wird in JobCheck. Ort und
    /// Ablageart eines gespeicherten Ziels sind nicht änderbar, nur sein Name („Umbenennen“); ein anderer Ort ist ein neues
    /// Ziel. Quellen entstehen nur über BackupJob.AddSource (ihr Name bleibt danach fest). Verschlüsselte Ziele haben eigene
    /// Aktionen (Notfallblatt, Kennwort ändern/eingeben, Ort ändern; JobFormSecret.cs). Schließen ohne „Speichern“ fragt
    /// nach, wenn etwas geändert wurde.
    /// </summary>
    public sealed partial class JobForm : Form
    {
        BackupJob work;               // Kopie; das Original bleibt bis zum Speichern unberührt (nach „Kennwort ändern“ neu geladen)
        readonly bool isNew;
        readonly string storedName;   // Name des gespeicherten Auftrags (Angebot eines neuen Notfallblatts nach dem Umbenennen)
        bool dirty, filling;          // dirty: etwas am Auftrag geändert und noch nicht gespeichert
        /// <summary>Der gespeicherte Auftrag nach „Speichern“, sonst null.</summary>
        public BackupJob Result;
        /// <summary>Gespeichertes hat sich geändert, auch ohne „Speichern“ (Kennwort geändert oder eingegeben): Die Übersicht
        /// liest danach neu ein.</summary>
        public bool StoredChanged;
        /// <summary>Die Warteschlange des Bereichs „Sichern“ (für die Prüfung „Sicherung läuft?“ im Zielassistenten, M5); null
        /// = nur die Sperre anderer Prozesse.</summary>
        public BackupQueue Queue;

        readonly TextBox txtName = new TextBox(), txtExcl = new TextBox();
        readonly DataGridView gridSrc = UiUtil.Grid(false), gridTgt = UiUtil.Grid(false);
        readonly CheckBox cbJunk = new CheckBox(), cbOnline = new CheckBox(), cbHash = new CheckBox();
        readonly Label lblNoTime = new Label(), lblModeNote = new Label();
        Button btnRemoveSrc, btnRemoveTgt, btnRename;
        List<Account> accounts = new List<Account>();
        readonly ToolTip tip = UiUtil.Tip();

        const int TextWidth = 700;

        public JobForm(BackupJob job)
        {
            isNew = job == null;
            work = job == null ? new BackupJob() : job.Clone();
            storedName = isNew ? null : job.Name;
            Text = isNew ? L.T("Neuer Auftrag") : L.T("Auftrag bearbeiten");
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            ClientSize = new Size(760, 610);
            try { accounts = AccountStore.Load(); } catch (Exception) { }

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(12, 10, 12, 10) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            // Name
            var nameRow = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0, 0, 0, 8) };
            nameRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            nameRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var lblName = UiUtil.Lbl("Name:"); lblName.Margin = new Padding(0, 6, 8, 0);
            txtName.Dock = DockStyle.Fill; txtName.Margin = new Padding(0, 3, 0, 3);
            nameRow.Controls.Add(lblName, 0, 0); nameRow.Controls.Add(txtName, 1, 0);
            UiUtil.Hint(tip, txtName, "Der Name des Auftrags in der Liste. Er darf sich später ändern; die Sicherungen am Ziel bleiben dabei unberührt.");
            root.Controls.Add(nameRow);

            // Quellen
            var gbSrc = Group("Quellen");
            gridSrc.ReadOnly = true; gridSrc.MultiSelect = false; gridSrc.Height = 96;
            gridSrc.Columns.Add(UiUtil.Col("Ordner", 400, true));
            var colAt = UiUtil.Col("Ordner am Ziel", 200, true); colAt.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            gridSrc.Columns[0].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; gridSrc.Columns[0].FillWeight = 60;
            colAt.FillWeight = 40;
            gridSrc.Columns.Add(colAt);
            foreach (DataGridViewColumn c in gridSrc.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            gridSrc.SelectionChanged += delegate { UpdateButtons(); };
            var addSrc = UiUtil.Btn("Hinzufügen …", delegate { AddSource(); });
            UiUtil.Hint(tip, addSrc, "Fügt einen Ordner als Quelle hinzu. Er liegt am Ziel als Ordner mit demselben Namen.");
            btnRemoveSrc = UiUtil.Btn("Entfernen", delegate { RemoveSource(); });
            UiUtil.Hint(tip, btnRemoveSrc, "Nimmt die gewählte Quelle aus dem Auftrag. Was dann am Ziel mit ihren Dateien geschieht, sagt die Rückfrage.");
            gbSrc.Controls.Add(GridWithButtons(gridSrc, addSrc, btnRemoveSrc));
            root.Controls.Add(gbSrc);

            // Ziele
            var gbTgt = Group("Ziele");
            gridTgt.ReadOnly = true; gridTgt.MultiSelect = false; gridTgt.Height = 112;
            gridTgt.Columns.Add(UiUtil.Col("Name", 120, true));
            var colWhere = UiUtil.Col("Ort", 200, true); colWhere.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            gridTgt.Columns.Add(colWhere);
            gridTgt.Columns.Add(UiUtil.Col("Ablageart", 100, true));
            gridTgt.Columns.Add(UiUtil.Col("Hinweis", 160, true));
            foreach (DataGridViewColumn c in gridTgt.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            gridTgt.SelectionChanged += delegate { UpdateButtons(); };
            var addTgt = UiUtil.Btn("Ziel hinzufügen …", delegate { AddTarget(); });
            UiUtil.Hint(tip, addTgt, "Startet den Assistenten für ein neues Ziel: Festplatte, Netzordner, Dropbox, OneDrive oder Google Drive.");
            btnRemoveTgt = UiUtil.Btn("Entfernen", delegate { RemoveTarget(); });
            UiUtil.Hint(tip, btnRemoveTgt, "Nimmt das gewählte Ziel aus dem Auftrag. Die Dateien am Ziel selbst bleiben erhalten.");
            btnRename = UiUtil.Btn("Umbenennen …", delegate { RenameTarget(); });
            UiUtil.Hint(tip, btnRename, "Ändert nur den angezeigten Namen. Ort und Ablageart eines gespeicherten Ziels lassen sich nicht ändern – ein anderer Ort ist ein neues Ziel (entfernen und hinzufügen).");
            var tgtBox = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Dock = DockStyle.Fill, Margin = Padding.Empty };
            tgtBox.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            tgtBox.Controls.Add(GridWithButtons(gridTgt, addTgt, btnRemoveTgt, btnRename));
            tgtBox.Controls.Add(BuildEncryptedRow());   // nur bei einem gewählten verschlüsselten Ziel sichtbar
            lblModeNote.AutoSize = true; lblModeNote.MaximumSize = new Size(TextWidth, 0); lblModeNote.Margin = new Padding(0, 4, 0, 0);
            lblModeNote.ForeColor = SystemColors.GrayText;
            lblModeNote.Text = L.T("Die Ablageart eines Ziels lässt sich nicht ändern. Dafür ein neues Ziel anlegen und das alte entfernen.");
            tgtBox.Controls.Add(lblModeNote);
            gbTgt.Controls.Add(tgtBox);
            root.Controls.Add(gbTgt);

            // Hinweis: kein Ziel mit Zeitreise
            lblNoTime.AutoSize = true; lblNoTime.MaximumSize = new Size(TextWidth, 0); lblNoTime.Margin = new Padding(2, 6, 0, 4);
            lblNoTime.ForeColor = Color.FromArgb(160, 80, 0);
            lblNoTime.Text = "⚠ " + L.T("Kein Ziel mit Zeitreise: Der Auftrag hält keine älteren Fassungen vor. Was in der Quelle gelöscht oder beschädigt wird, ist nach dem nächsten Lauf auch am Ziel so.");
            root.Controls.Add(lblNoTime);

            // Ausschlüsse
            var lblExcl = new Label { AutoSize = true, Margin = new Padding(2, 6, 0, 2) };
            lblExcl.Text = L.T("Ausschlüsse (ein Muster je Zeile, * und ?):");
            root.Controls.Add(lblExcl);
            txtExcl.Multiline = true; txtExcl.ScrollBars = ScrollBars.Vertical; txtExcl.AcceptsReturn = true;
            txtExcl.Dock = DockStyle.Fill; txtExcl.Height = 70; txtExcl.Margin = new Padding(3, 0, 3, 6);
            UiUtil.Hint(tip, txtExcl, "Dateien und Ordner, die nicht gesichert werden. Ein Muster je Zeile; * steht für beliebig viele, ? für ein Zeichen, zum Beispiel *.tmp.");
            root.Controls.Add(txtExcl);

            // Optionen
            cbJunk.AutoSize = true; cbJunk.Text = L.T("Systemmüll auslassen (Thumbs.db, desktop.ini, ~$-Dateien …)");
            UiUtil.Hint(tip, cbJunk, "Lässt Dateien aus, die Windows und Office nur zwischenspeichern und die niemand braucht.");
            cbOnline.AutoSize = true; cbOnline.Text = L.T("Nur-online-Dateien herunterladen und sichern") + "  ⚠ " + L.T("kann viel Platz und Zeit kosten");
            UiUtil.Hint(tip, cbOnline, "Dateien, die ein Cloud-Ordner (z. B. OneDrive) nur als Platzhalter vorhält, werden dafür erst heruntergeladen. Ohne Haken werden sie übersprungen und am Ziel nicht gelöscht.");
            cbHash.AutoSize = true; cbHash.Text = L.T("Prüfsummen berechnen");
            UiUtil.Hint(tip, cbHash, "Erkennt auch Änderungen, bei denen Größe und Zeit gleich geblieben sind. Kostet beim Lesen etwas Zeit.");
            root.Controls.Add(cbJunk); root.Controls.Add(cbOnline); root.Controls.Add(cbHash);

            // Knöpfe
            var bottom = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 10, 0, 0) };
            var cancel = UiUtil.Btn("Abbrechen", delegate { Close(); });
            var save = UiUtil.Btn("Speichern", delegate { Save(); });
            save.Font = new Font(Font, FontStyle.Bold);
            bottom.Controls.Add(cancel); bottom.Controls.Add(save);
            root.Controls.Add(bottom);

            Controls.Add(root);
            AcceptButton = save; CancelButton = cancel;

            // jede Änderung an den Feldern zählt (Quellen und Ziele: MarkDirty in ihren Knöpfen)
            txtName.TextChanged += delegate { MarkDirty(); };
            txtExcl.TextChanged += delegate { MarkDirty(); };
            foreach (var cb in new[] { cbJunk, cbOnline, cbHash }) cb.CheckedChanged += delegate { MarkDirty(); };
            FormClosing += AskDiscard;
            Shown += delegate { Started(); };

            Fill();
        }

        void MarkDirty()
        {
            if (filling || dirty) return;
            dirty = true;
            UpdateEncrypted();   // „Kennwort ändern“ geht nur gespeichert
        }

        // X und „Abbrechen“: Änderungen nicht stillschweigend verwerfen
        void AskDiscard(object sender, FormClosingEventArgs e)
        {
            if (DialogResult == DialogResult.OK || !dirty) return;
            if (UiUtil.Box(this, L.T("Änderungen verwerfen?"), isNew ? "Neuer Auftrag" : "Auftrag bearbeiten", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) e.Cancel = true;
        }

        GroupBox Group(string title)
        {
            return new GroupBox { Text = L.T(title), Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8, 4, 8, 6), Margin = new Padding(0, 0, 0, 6) };
        }

        static Control GridWithButtons(DataGridView grid, params Button[] buttons)
        {
            var t = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Dock = DockStyle.Fill };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.Dock = DockStyle.Fill; grid.Margin = new Padding(0, 0, 6, 0);
            t.Controls.Add(grid, 0, 0);
            var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            foreach (var b in buttons) { b.Margin = new Padding(0, 0, 0, 4); b.AutoSize = true; col.Controls.Add(b); }
            t.Controls.Add(col, 1, 0);
            return t;
        }

        // ---------- Anzeige ----------

        void Fill()
        {
            filling = true;
            try
            {
                txtName.Text = work.Name;
                txtExcl.Text = string.Join("\r\n", work.Excludes);
                cbJunk.Checked = work.ExcludeJunk; cbOnline.Checked = work.DownloadOnline; cbHash.Checked = work.Hash;
            }
            finally { filling = false; }
            FillSources(); FillTargets();
        }

        void FillSources()
        {
            int sel = gridSrc.SelectedRows.Count > 0 ? gridSrc.SelectedRows[0].Index : -1;
            gridSrc.Rows.Clear();
            foreach (var s in work.Sources)
            {
                int r = gridSrc.Rows.Add(s.Path, "→ " + s.Name);
                gridSrc.Rows[r].Tag = s;
            }
            Reselect(gridSrc, sel);
            UpdateButtons();
        }

        void FillTargets()
        {
            int sel = gridTgt.SelectedRows.Count > 0 ? gridTgt.SelectedRows[0].Index : -1;
            gridTgt.Rows.Clear();
            foreach (var t in work.Targets)
            {
                int r = gridTgt.Rows.Add(t.Name, TargetSetup.Where(t, AccountName(t)), ModeText(t.Mode),
                    t.IsCloud ? "ⓘ " + L.T("Anbieter kann lesen") : "");
                gridTgt.Rows[r].Tag = t;
            }
            Reselect(gridTgt, sel);
            lblNoTime.Visible = !JobCheck.HasTimeTravel(work);
            cbHash.Text = L.T("Prüfsummen berechnen") + (work.HasEncrypted ? " " + L.T("(wirkt nicht bei verschlüsselten Zielen – dort wird immer der Inhalt verglichen)") : "");
            UpdateButtons();
        }

        static void Reselect(DataGridView g, int index)
        {
            if (g.Rows.Count == 0) return;
            if (index < 0 || index >= g.Rows.Count) index = g.Rows.Count - 1;
            g.ClearSelection();
            g.Rows[index].Selected = true;
        }

        static string ModeText(StoreMode m) { return BackupStatus.ModeText(m); }

        string AccountName(BackupTarget t)
        {
            if (!t.IsCloud) return null;
            foreach (var a in accounts)
                if (string.Equals(a.Remote, t.Remote, StringComparison.OrdinalIgnoreCase)) return a.Name;
            return null;
        }

        void UpdateButtons()
        {
            if (btnRemoveSrc == null || btnRemoveTgt == null || btnRename == null) return;
            btnRemoveSrc.Enabled = gridSrc.SelectedRows.Count > 0;
            btnRemoveTgt.Enabled = btnRename.Enabled = gridTgt.SelectedRows.Count > 0;
            UpdateEncrypted();
        }

        BackupTarget SelectedTarget()
        {
            return gridTgt.SelectedRows.Count > 0 ? gridTgt.SelectedRows[0].Tag as BackupTarget : null;
        }

        // ---------- Quellen ----------

        void AddSource()
        {
            using (var d = new FolderBrowserDialog())
            {
                d.Description = L.T("Quellordner wählen");
                d.UseDescriptionForTitle = true;
                d.ShowNewFolderButton = false;
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string p = d.SelectedPath;
                foreach (var s in work.Sources)
                    if (string.Equals((s.Path ?? "").TrimEnd('\\'), p.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    {
                        UiUtil.Box(this, L.F("Der Ordner „{0}“ ist schon eine Quelle dieses Auftrags.", p), "Quelle hinzufügen", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                work.AddSource(p);
                MarkDirty();
                FillSources();
                gridSrc.ClearSelection();
                gridSrc.Rows[gridSrc.Rows.Count - 1].Selected = true;
            }
        }

        void RemoveSource()
        {
            if (gridSrc.SelectedRows.Count == 0) return;
            var s = gridSrc.SelectedRows[0].Tag as BackupSource;
            if (s == null) return;
            string text = L.F("Quelle „{0}“ aus dem Auftrag entfernen?", s.Path) + RemoveNote(work);
            if (UiUtil.Box(this, text, "Quelle entfernen", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            work.Sources.Remove(s);
            MarkDirty();
            FillSources();
        }

        /// <summary>Hinweis beim Entfernen einer Quelle, je nach Ablageart der Ziele (Zeitreise: Dateien wandern nach
        /// „versionen“; Spiegel: der Ordner verschwindet aus dem Spiegel). Leer, wenn der Auftrag noch kein Ziel hat.</summary>
        internal static string RemoveNote(BackupJob job)
        {
            bool time = false, mirror = false, encrypted = false;
            foreach (var t in job.Targets)
            {
                switch (t.Mode)
                {
                    case StoreMode.TimeTravel: time = true; break;
                    case StoreMode.Mirror: mirror = true; break;
                    case StoreMode.Encrypted: encrypted = true; break;
                    default: throw new NotSupportedException("StoreMode " + t.Mode);
                }
            }
            string n = "";
            if (time) n += "\r\n\r\n" + L.T("Ihre Dateien werden beim nächsten Lauf am Ziel nach „versionen“ verschoben und bleiben dort erhalten.");
            if (mirror) n += "\r\n\r\n" + L.T("Ihr Ordner wird beim nächsten Lauf aus dem Spiegel entfernt.");
            if (encrypted) n += "\r\n\r\n" + L.T("In der verschlüsselten Sicherung fehlt der Ordner ab dem nächsten Lauf; frühere Stände enthalten ihn weiter.");
            return n;
        }

        // ---------- Ziele ----------

        void AddTarget()
        {
            ReadFields();   // der Assistent prüft Namen gegen die Ziele dieser Kopie
            using (var w = new TargetWizard(work) { Queue = Queue })
            {
                if (w.ShowDialog(this) != DialogResult.OK || w.Result == null) return;
                try { accounts = AccountStore.Load(); } catch (Exception) { }
                work.Targets.Add(w.Result);
                MarkDirty();
                FillTargets();
                gridTgt.ClearSelection();
                gridTgt.Rows[gridTgt.Rows.Count - 1].Selected = true;
            }
        }

        void RemoveTarget()
        {
            if (gridTgt.SelectedRows.Count == 0) return;
            var t = gridTgt.SelectedRows[0].Tag as BackupTarget;
            if (t == null) return;
            string text = L.F("Ziel „{0}“ aus dem Auftrag entfernen?", t.Name) + "\r\n\r\n" + BackupStatus.TargetRemoveNote(t);
            if (UiUtil.Box(this, text, "Ziel entfernen", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            work.Targets.Remove(t);
            MarkDirty();
            FillTargets();
        }

        void RenameTarget()
        {
            if (gridTgt.SelectedRows.Count == 0) return;
            var t = gridTgt.SelectedRows[0].Tag as BackupTarget;
            if (t == null) return;
            string v = Ask(L.T("Ziel umbenennen"), L.T("Neuer Name des Ziels:"), t.Name);
            if (v == null) return;
            v = v.Trim();
            string err = NameError(v, t);
            if (err != null) { UiUtil.Box(this, err, "Ziel umbenennen", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            if (t.Name == v) return;
            t.Name = v;   // nur der Name; Ort und Ablageart eines gespeicherten Ziels bleiben
            MarkDirty();
            FillTargets();
        }

        string NameError(string name, BackupTarget self)
        {
            if (name.Length == 0) return L.T("Bitte einen Namen eingeben.");
            foreach (var x in work.Targets)
                if (!ReferenceEquals(x, self) && string.Equals((x.Name ?? "").Trim(), name, StringComparison.CurrentCultureIgnoreCase))
                    return L.T("Diesen Namen hat schon ein anderes Ziel des Auftrags.");
            return null;
        }

        string Ask(string title, string label, string value)
        {
            using (var f = new Form())
            {
                f.Text = title; f.Font = Font; f.AutoScaleMode = AutoScaleMode.Dpi; f.StartPosition = FormStartPosition.CenterParent;
                f.FormBorderStyle = FormBorderStyle.FixedDialog; f.MaximizeBox = false; f.MinimizeBox = false; f.ShowInTaskbar = false;
                f.AutoSize = true; f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                var t = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Padding = new Padding(12) };
                var l = new Label { AutoSize = true, Text = label, Margin = new Padding(0, 0, 0, 6) };
                var box = new TextBox { Width = 360, Text = value, Margin = new Padding(0, 0, 0, 8) };
                var row = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
                var cancel = UiUtil.Btn("Abbrechen", null); cancel.DialogResult = DialogResult.Cancel;
                var ok = UiUtil.Btn("OK", null); ok.DialogResult = DialogResult.OK;
                row.Controls.Add(cancel); row.Controls.Add(ok);
                t.Controls.Add(l); t.Controls.Add(box); t.Controls.Add(row);
                f.Controls.Add(t);
                f.AcceptButton = ok; f.CancelButton = cancel;
                return f.ShowDialog(this) == DialogResult.OK ? box.Text : null;
            }
        }

        // ---------- Speichern ----------

        // Felder in die Kopie übernehmen (Quellen und Ziele pflegen die Knöpfe direkt)
        void ReadFields()
        {
            work.Name = txtName.Text.Trim();
            work.Excludes.Clear();
            foreach (string line in txtExcl.Text.Replace("\r\n", "\n").Split('\n'))
                if (line.Trim().Length > 0) work.Excludes.Add(line.Trim());
            work.ExcludeJunk = cbJunk.Checked; work.DownloadOnline = cbOnline.Checked; work.Hash = cbHash.Checked;
        }

        // Speichern (BackupStatus.SaveJob): prüfen, speichern, dann Kennwort und Verbindungen ablegen, die der Assistent
        // vorgemerkt hat. Ließ sich das nicht ablegen, ist der Auftrag trotzdem gespeichert: das sagt die Meldung, das Fenster
        // bleibt offen (ein zweites „Speichern“ versucht es erneut).
        void Save()
        {
            ReadFields();
            string err = BackupStatus.SaveJob(work, out bool saved);
            if (saved) StoredChanged = true;
            if (err != null)
            {
                UiUtil.Box(this, saved ? err + "\r\n\r\n" + L.T("Bitte erneut „Speichern“ wählen.") : err, "Auftrag speichern", MessageBoxButtons.OK,
                    saved ? MessageBoxIcon.Error : MessageBoxIcon.Warning);
                return;
            }
            dirty = false;
            OfferSheetAfterRename();
            Result = work;
            DialogResult = DialogResult.OK;
        }

        // ---------- Bildschirmfoto ----------

        /// <summary>Testmodus (nur mit data=&lt;Testordner&gt;): auftrag = erster Auftrag des Testordners (sonst ein Beispiel mit
        /// Zeitreise- und Spiegel-Ziel), auftrag:neu = leeres Fenster für einen neuen Auftrag, auftrag:verschluesselt = erster
        /// Auftrag mit verschlüsseltem Ziel (sonst ein Beispiel), dieses Ziel gewählt.</summary>
        internal static Form ForShot(string mode)
        {
            if (mode == @"auftrag:neu") return new JobForm(null);
            BackupJob job = null;
            if (mode == @"auftrag:verschluesselt")
            {
                try { job = JobStore.Load().Find(j => j.HasEncrypted); } catch (Exception) { }
                if (job == null)
                {
                    job = new BackupJob { Name = "Archiv" };
                    job.AddSource(@"D:\Archiv");
                    job.Targets.Add(new BackupTarget { Name = "NAS", Kind = TargetKind.Network, Path = @"\\nas\backup" });
                    job.Targets.Add(new BackupTarget { Name = "Tresor", Kind = TargetKind.Dropbox, Remote = "dropbox-shot", Path = "Tresor", Mode = StoreMode.Encrypted, SheetConfirmed = true });
                }
                return new JobForm(job) { StartTargetId = job.Targets.Find(t => t.Mode == StoreMode.Encrypted).Id };
            }
            try { var jobs = JobStore.Load(); if (jobs.Count > 0) job = jobs[0]; } catch (Exception) { }
            if (job == null)
            {
                job = new BackupJob { Name = "Archiv" };
                job.AddSource(@"D:\Archiv"); job.AddSource(@"D:\Fotos");
                job.Targets.Add(new BackupTarget { Name = "NAS", Kind = TargetKind.Network, Path = @"\\nas\backup" });
                job.Targets.Add(new BackupTarget { Name = "Dropbox", Kind = TargetKind.Dropbox, Remote = "dropbox-shot", Path = "Archiv" });
                job.Targets.Add(new BackupTarget { Name = "Team-Dropbox", Kind = TargetKind.Dropbox, Remote = "dropbox-shot", Path = "Lesekopie", Mode = StoreMode.Mirror });
                job.Excludes.Add("*.tmp");
            }
            return new JobForm(job);
        }
    }
}
