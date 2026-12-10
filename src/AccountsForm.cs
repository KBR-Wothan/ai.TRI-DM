using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace ToxArchiv
{
    /// <summary>
    /// „Verbundene Konten“: jedes Cloud-Konto mit den Zielen, die es nutzen (über alle Aufträge). „Abmelden“ nur für Konten
    /// ohne Ziel (löscht die gespeicherte Anmeldung: RcloneConfig.Delete und Eintrag in konten.json), „Neu anmelden …“ für
    /// jedes Konto. Ziele und Aufträge bleiben dabei unberührt.
    /// </summary>
    public sealed class AccountsForm : Form
    {
        readonly DataGridView grid = UiUtil.Grid(false);
        readonly Label lblState = new Label();
        Button btnLogout, btnRelogin;
        List<Account> accounts = new List<Account>();
        List<BackupJob> jobs;          // null: Aufträge nicht lesbar – dann wird nichts abgemeldet
        bool busy;

        public AccountsForm()
        {
            Text = L.T("Verbundene Konten");
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false; MaximizeBox = false; ShowInTaskbar = false;
            Size = new Size(820, 440); MinimumSize = new Size(620, 320);
            var tip = UiUtil.Tip();

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(10) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var head = new Label { AutoSize = true, MaximumSize = new Size(780, 0), Margin = new Padding(0, 0, 0, 8) };
            head.Text = L.T("Jedes Konto ist eine gespeicherte Anmeldung bei einem Anbieter und lässt sich für mehrere Ziele nutzen. Entfernt man ein Ziel oder löscht einen Auftrag, bleibt die Anmeldung erhalten.");
            root.Controls.Add(head, 0, 0);

            grid.ReadOnly = true;
            grid.MultiSelect = false;
            grid.Columns.Add(UiUtil.Col("Konto", 180, true));
            grid.Columns.Add(UiUtil.Col("Anbieter", 110, true));
            var used = UiUtil.Col("Genutzt von", 400, true);
            used.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            grid.Columns.Add(used);
            foreach (DataGridViewColumn c in grid.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            grid.SelectionChanged += delegate { UpdateButtons(); };
            root.Controls.Add(grid, 0, 1);

            lblState.AutoSize = true; lblState.MaximumSize = new Size(780, 0); lblState.Margin = new Padding(0, 6, 0, 0);
            root.Controls.Add(lblState, 0, 2);

            var note = new Label { AutoSize = true, MaximumSize = new Size(780, 0), Margin = new Padding(0, 6, 0, 0), ForeColor = SystemColors.GrayText };
            note.Text = L.T("„Abmelden“ löscht die auf diesem Rechner gespeicherte Anmeldung. Den Zugriff zusätzlich beim Anbieter entziehen: in den Einstellungen Ihres Kontos unter den verbundenen Apps (rclone).");
            root.Controls.Add(note, 0, 3);

            var bottom = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
            btnRelogin = UiUtil.Btn("Neu anmelden …", delegate { Relogin(); });
            UiUtil.Hint(tip, btnRelogin, "Meldet das gewählte Konto im Browser erneut an, z. B. wenn die Anmeldung abgelaufen ist oder entzogen wurde. Ziele und Sicherungen bleiben unverändert.");
            btnLogout = UiUtil.Btn("Abmelden", delegate { Logout(); });
            UiUtil.Hint(tip, btnLogout, "Löscht die gespeicherte Anmeldung des gewählten Kontos. Nur für Konten, die kein Ziel mehr nutzt.");
            var close = UiUtil.Btn("Schließen", delegate { Close(); });
            close.Anchor = AnchorStyles.Right;
            bottom.Controls.Add(btnRelogin); bottom.Controls.Add(btnLogout);
            var right = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
            right.Controls.Add(close);
            var row = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.Controls.Add(bottom, 0, 0); row.Controls.Add(right, 1, 0);
            root.Controls.Add(row, 0, 4);
            Controls.Add(root);
            CancelButton = close;
            FormClosing += (s, e) => { if (busy) e.Cancel = true; };

            Fill(null);
        }

        // Konten und Aufträge neu lesen; select: Remote, das danach gewählt sein soll
        void Fill(string select)
        {
            string error = null;
            try { accounts = AccountStore.Load(); }
            catch (Exception ex) { accounts = new List<Account>(); error = L.T("Die Kontenliste ist nicht lesbar:") + " " + ex.Message; }
            try { jobs = JobStore.Load(); }
            catch (Exception ex) { jobs = null; error = L.T("Die Aufträge sind nicht lesbar – abmelden ist deshalb nicht möglich:") + " " + ex.Message; }
            grid.Rows.Clear();
            foreach (var a in accounts)
            {
                var use = jobs == null ? null : TargetSetup.UsedBy(a, jobs);
                string usedText = use == null ? "?" : use.Count == 0 ? "– " + L.T("kein Ziel") : string.Join(", ", use);
                int r = grid.Rows.Add(a.Name, TargetSetup.KindText(a.Kind), usedText);
                grid.Rows[r].Tag = a;
                if (select != null && string.Equals(a.Remote, select, StringComparison.OrdinalIgnoreCase)) grid.Rows[r].Selected = true;
            }
            if (select == null && grid.Rows.Count > 0) grid.Rows[0].Selected = true;
            if (error != null) { lblState.Text = error; lblState.ForeColor = Color.Firebrick; }
            UpdateButtons();
            if (accounts.Count == 0 && error == null)
            {
                lblState.ForeColor = SystemColors.ControlText;
                lblState.Text = L.T("Noch kein Konto verbunden. Ein Konto entsteht beim Hinzufügen eines Ziels bei Dropbox, OneDrive oder Google Drive.");
            }
        }

        Account Selected()
        {
            return grid.SelectedRows.Count > 0 ? grid.SelectedRows[0].Tag as Account : null;
        }

        void UpdateButtons()
        {
            var a = Selected();
            int n = a != null && jobs != null ? TargetSetup.UsedBy(a, jobs).Count : -1;
            btnRelogin.Enabled = a != null && !busy;
            btnLogout.Enabled = a != null && n == 0 && !busy;
            if (a == null || jobs == null) return;
            lblState.ForeColor = SystemColors.ControlText;
            lblState.Text = n == 0 ? L.F("„{0}“ nutzt kein Ziel und lässt sich abmelden.", a.Name)
                : L.F("„{0}“ wird von {1} Ziel(en) genutzt. Zum Abmelden erst diese Ziele aus ihren Aufträgen entfernen.", a.Name, n);
        }

        void Relogin()
        {
            var a = Selected();
            if (a == null) return;
            // während das Fenster offen ist, kann ein anderer Prozess (--cli job) begonnen haben (M5)
            if (BackupStatus.BackupRunning(null)) { BackupView.ShowBackupRunning(this, "Neu anmelden"); return; }
            if (LoginForm.Relogin(this, a)) Fill(a.Remote);
        }

        void Logout()
        {
            var a = Selected();
            if (a == null || jobs == null || TargetSetup.UsedBy(a, jobs).Count > 0) return;
            if (UiUtil.Box(this, L.F("Konto „{0}“ ({1}) abmelden?", a.Name, TargetSetup.KindText(a.Kind)) + "\r\n\r\n" +
                L.T("Die gespeicherte Anmeldung wird gelöscht. Den Zugriff können Sie zusätzlich beim Anbieter entziehen."),
                "Verbundene Konten", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            busy = true;
            UseWaitCursor = true;
            UpdateButtons();
            var used = jobs;
            System.Threading.Tasks.Task.Run(() =>
            {
                Exception err = null;
                try { TargetSetup.SignOut(a, used); }   // Remote und Eintrag in konten.json (rclone: im Hintergrund)
                catch (Exception ex) { err = ex; }
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        busy = false;
                        UseWaitCursor = false;
                        if (err != null)
                        {
                            UiUtil.Box(this, L.T("Das Konto ließ sich nicht abmelden:") + "\r\n" + err.Message, "Verbundene Konten", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }
                        Fill(null);
                    });
                }
                catch (InvalidOperationException) { }
            });
        }
    }
}
