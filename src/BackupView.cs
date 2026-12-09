using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ToxArchiv
{
    /// <summary>
    /// Bereich „Sichern“ im Hauptfenster: Auftragsliste zweistufig (Auftrag, darunter seine Ziele mit Art, Ort, Ablageart,
    /// Zustand, letztem Lauf und Dauer), Knöpfe für Aufträge und Läufe, Verlauf des gewählten Ziels mit „Protokoll“ und die
    /// Warteschlange (wartende Läufe entfernbar). Nur Darstellung und Weiterleitung: Zustände und Texte kommen aus
    /// BackupStatus, Läufe aus BackupQueue, Aufträge aus JobStore/JobForm, Anmeldungen aus LoginForm/AccountsForm.
    ///
    /// Threads: Die Warteschlange meldet Changed und Finished aus ihrem Hintergrund-Thread; beide werden hier mit
    /// BeginInvoke auf den Oberflächen-Thread gebracht. Eingereiht wird immer eine Kopie des Auftrags (BackupJob.Clone):
    /// Bearbeiten oder Löschen ändert dann keinen wartenden Lauf.
    /// Daten (Aufträge, Verlauf) werden erst gelesen, wenn der Bereich gezeigt wird (Activate) – ein Bildschirmfoto der
    /// Ansicht „Prüfen“ berührt den Datenordner so nie.
    /// </summary>
    public sealed class BackupView : UserControl
    {
        readonly BackupQueue queue;
        /// <summary>Läuft im Bereich „Prüfen“ gerade etwas? Dann startet hier kein Lauf (Meldung statt stiller Sperre).</summary>
        public Func<bool> CheckBusy;
        /// <summary>Text für die gemeinsame Statuszeile des Hauptfensters (z. B. das Ergebnis eines Laufs).</summary>
        public event Action<string> Status;
        /// <summary>Das Programm wird beendet: keine neuen Fenster mehr öffnen.</summary>
        public bool Closing;
        /// <summary>Nur für Bildschirmfotos und den Testlauf: ein Fenster (Probelauf, Protokoll) wurde geöffnet.</summary>
        internal event Action<Form> WindowOpened;

        readonly DataGridView grid = UiUtil.Grid(false), hist = UiUtil.Grid(false), qgrid = UiUtil.Grid(false);
        readonly GroupBox gbJobs = new GroupBox(), gbHist = new GroupBox(), gbQueue = new GroupBox();
        readonly Label lblHistEmpty = new Label(), lblQueueEmpty = new Label(), lblHint = new Label();
        readonly TableLayoutPanel body = new TableLayoutPanel(), hintPanel = new TableLayoutPanel();
        readonly ToolTip tip = UiUtil.Tip();
        Button btnNew, btnEdit, btnDelete, btnRun, btnDry, btnFull, btnOpen, btnAccounts, btnRemove;
        readonly Font bold;

        List<BackupJob> jobs = new List<BackupJob>();
        List<Account> accounts = new List<Account>();
        /// <summary>Letzter echter Lauf je Auftrag|Ziel (RunHistory.LastReal).</summary>
        readonly Dictionary<string, RunEntry> last = new Dictionary<string, RunEntry>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> collapsed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool filling;
        /// <summary>Die Liste wird gezeigt (nicht der Hinweis statt der Liste).</summary>
        bool listShown;

        // Spalten der Auftragsliste
        const int CName = 0, CKind = 1, CWhere = 2, CMode = 3, CState = 4, CLast = 5, CDur = 6, CAction = 7;
        // Spalten des Verlaufs
        const int HTime = 0, HTarget = 1, HKind = 2, HResult = 3, HCounts = 4, HDur = 5, HLog = 6;

        sealed class Row
        {
            public BackupJob Job;
            public BackupTarget Target;   // null: Auftragszeile
            public TargetStatus Status;
        }

        sealed class HistRow
        {
            public BackupTarget Target;
            public RunEntry Entry;
        }

        public BackupView(BackupQueue queue)
        {
            this.queue = queue;
            Font = new Font("Segoe UI", 9f);
            bold = new Font(Font, FontStyle.Bold);
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;

            body.Dock = DockStyle.Fill; body.ColumnCount = 1; body.RowCount = 3; body.Margin = Padding.Empty; body.Padding = Padding.Empty;
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 42));

            // --- Aufträge und Ziele ---
            gbJobs.Text = L.T("Aufträge"); gbJobs.Dock = DockStyle.Fill; gbJobs.Padding = new Padding(6, 4, 6, 6); gbJobs.Margin = new Padding(0, 0, 0, 4);
            grid.ReadOnly = true; grid.MultiSelect = false;
            grid.Columns.Add(UiUtil.Col("Auftrag / Ziel", 230, true));
            grid.Columns.Add(UiUtil.Col("Art", 90, true));
            var colWhere = UiUtil.Col("Ort", 260, true); colWhere.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; colWhere.MinimumWidth = 120;
            grid.Columns.Add(colWhere);
            grid.Columns.Add(UiUtil.Col("Ablageart", 100, true));
            grid.Columns.Add(UiUtil.Col("Zustand", 210, true));
            grid.Columns.Add(UiUtil.Col("Letzter Lauf", 120, true));
            grid.Columns.Add(UiUtil.Col("Dauer", 80, true));
            var colAct = new DataGridViewLinkColumn { HeaderText = "", Width = 110, ReadOnly = true, TrackVisitedState = false, SortMode = DataGridViewColumnSortMode.NotSortable };
            grid.Columns.Add(colAct);
            foreach (DataGridViewColumn c in grid.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            grid.Columns[CName].ToolTipText = L.T("Aufträge mit ihren Zielen. Das Dreieck vor einem Auftrag klappt seine Ziele zu oder auf.");
            grid.Columns[CState].ToolTipText = L.T("Ergebnis des letzten Laufs (ohne Probeläufe) oder „läuft“/„wartet“. Die Auftragszeile zeigt den schlechtesten Zustand ihrer Ziele.");
            grid.SelectionChanged += delegate { if (!filling) { FillHistory(); UpdateButtons(); } };
            grid.CellMouseClick += OnGridClick;
            grid.CellContentClick += OnActionClick;
            grid.CellDoubleClick += delegate (object s, DataGridViewCellEventArgs e) { var r = RowAt(e.RowIndex); if (r != null && r.Target == null) Toggle(r.Job); };
            grid.KeyDown += OnGridKey;
            gbJobs.Controls.Add(grid);
            body.Controls.Add(gbJobs, 0, 0);

            // --- Knöpfe ---
            var buttons = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 4) };
            buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            // ohne Umbruch: ein umbrechendes FlowLayoutPanel meldet in einer Zeile mit automatischer Höhe zu viel Höhe
            var left = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            btnNew = Btn(left, "Neu …", NewJob, "Legt einen neuen Auftrag an: Quellen, Ziele, Ausschlüsse.");
            btnEdit = Btn(left, "Bearbeiten …", EditJob, "Öffnet den gewählten Auftrag zum Bearbeiten (bei einer Zielzeile ihren Auftrag).");
            btnDelete = Btn(left, "Löschen", DeleteJob, "Löscht den gewählten Auftrag (bei einer Zielzeile ihren ganzen Auftrag) samt seinem lokalen Zustand. Die Sicherungen an den Zielen bleiben erhalten.");
            AddGap(left);
            btnRun = Btn(left, "Jetzt sichern", delegate { Run(RunKind.Regular); }, "Sichert jetzt: auf einer Auftragszeile alle Ziele nacheinander, auf einer Zielzeile nur dieses Ziel. Der Lauf kommt in die Warteschlange.");
            btnRun.Font = bold;
            btnDry = Btn(left, "Probelauf", delegate { Run(RunKind.DryRun); }, "Zeigt, was ein Lauf ändern würde – neu, geändert, gelöscht –, ohne etwas zu ändern.");
            btnFull = Btn(left, "Abgleichlauf", delegate { Run(RunKind.Full); }, "Vergleicht das Ziel vollständig mit der Quelle und bringt Abweichungen am Ziel in Ordnung. Dauert länger als ein normaler Lauf.");
            AddGap(left);
            btnOpen = Btn(left, "Ziel öffnen", OpenTarget, "Lokale und Netz-Ziele im Explorer (mit Zeitreise im Ordner „aktuell“), Cloud-Ziele auf der Webseite des Anbieters.");
            var right = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            btnAccounts = Btn(right, "Verbundene Konten …", OpenAccounts, "Zeigt die Cloud-Konten mit den Zielen, die sie nutzen: neu anmelden oder abmelden.");
            buttons.Controls.Add(left, 0, 0); buttons.Controls.Add(right, 1, 0);
            body.Controls.Add(buttons, 0, 1);

            // --- Verlauf und Warteschlange ---
            var bottom = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = Padding.Empty };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
            bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            gbHist.Text = L.T("Verlauf"); gbHist.Dock = DockStyle.Fill; gbHist.Padding = new Padding(6, 4, 6, 6); gbHist.Margin = new Padding(0, 0, 4, 0);
            hist.ReadOnly = true; hist.MultiSelect = false;
            hist.Columns.Add(UiUtil.Col("Zeit", 115, true));
            hist.Columns.Add(UiUtil.Col("Ziel", 110, true));
            hist.Columns.Add(UiUtil.Col("Art", 90, true));
            hist.Columns.Add(UiUtil.Col("Ergebnis", 185, true));
            var colCounts = UiUtil.Col("Änderungen", 220, true); colCounts.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; colCounts.MinimumWidth = 100;
            hist.Columns.Add(colCounts);
            hist.Columns.Add(UiUtil.Col("Dauer", 70, true));
            hist.Columns.Add(new DataGridViewLinkColumn { HeaderText = "", Width = 80, ReadOnly = true, TrackVisitedState = false, SortMode = DataGridViewColumnSortMode.NotSortable });
            foreach (DataGridViewColumn c in hist.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            hist.CellContentClick += delegate (object s, DataGridViewCellEventArgs e) { if (e.ColumnIndex == HLog) OpenLog(e.RowIndex); };
            hist.CellDoubleClick += delegate (object s, DataGridViewCellEventArgs e) { OpenLog(e.RowIndex); };
            Overlay(gbHist, hist, lblHistEmpty);
            bottom.Controls.Add(gbHist, 0, 0);

            gbQueue.Text = L.T("Warteschlange"); gbQueue.Dock = DockStyle.Fill; gbQueue.Padding = new Padding(6, 4, 6, 6); gbQueue.Margin = new Padding(4, 0, 0, 0);
            qgrid.ReadOnly = true; qgrid.MultiSelect = false;
            var colQ = UiUtil.Col("Auftrag → Ziel", 180, true); colQ.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            qgrid.Columns.Add(colQ);
            qgrid.Columns.Add(UiUtil.Col("Art", 85, true));
            qgrid.Columns.Add(UiUtil.Col("Zustand", 150, true));
            foreach (DataGridViewColumn c in qgrid.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            qgrid.SelectionChanged += delegate { UpdateButtons(); };
            var qbox = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty, Padding = Padding.Empty };
            qbox.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            qbox.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            qbox.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var qlist = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            Overlay(qlist, qgrid, lblQueueEmpty);
            qbox.Controls.Add(qlist, 0, 0);
            var qbtn = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 4, 0, 0) };
            btnRemove = Btn(qbtn, "Aus der Warteschlange nehmen", RemoveQueued, "Nimmt den gewählten wartenden Lauf aus der Warteschlange. Den laufenden bricht „Abbrechen“ in der Statuszeile ab.");
            qbox.Controls.Add(qbtn, 0, 1);
            gbQueue.Controls.Add(qbox);
            bottom.Controls.Add(gbQueue, 1, 0);
            body.Controls.Add(bottom, 0, 2);

            // --- Hinweis statt Liste (rclone fehlt, Aufträge nicht lesbar) ---
            hintPanel.Dock = DockStyle.Fill; hintPanel.ColumnCount = 1; hintPanel.Padding = new Padding(24, 30, 24, 24); hintPanel.Visible = false;
            hintPanel.BackColor = Color.FromArgb(238, 243, 249);
            hintPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            hintPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            hintPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            hintPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            lblHint.AutoSize = true; lblHint.MaximumSize = new Size(900, 0); lblHint.Font = new Font("Segoe UI", 10.5f); lblHint.Margin = new Padding(0, 0, 0, 14);
            hintPanel.Controls.Add(lblHint, 0, 0);
            var retry = UiUtil.Btn("Erneut prüfen", delegate { Activate(); });
            UiUtil.Hint(tip, retry, "Liest Aufträge und Verlauf neu ein und prüft wieder, ob rclone vorhanden ist.");
            hintPanel.Controls.Add(retry, 0, 1);

            Controls.Add(body);
            Controls.Add(hintPanel);

            queue.Changed += () => Post(OnQueueChanged);
            queue.Finished += (it, rep) => Post(() => OnFinished(it, rep));
            UpdateButtons();
        }

        Button Btn(Control parent, string text, Action click, string hint)
        {
            var b = UiUtil.Btn(text, delegate { click(); });
            UiUtil.Hint(tip, b, hint);
            parent.Controls.Add(b);
            return b;
        }

        static void AddGap(Control parent)
        {
            parent.Controls.Add(new Label { Width = 14, Height = 4, Margin = Padding.Empty });
        }

        /// <summary>Liste mit einem Hinweis an ihrer Stelle, solange sie leer ist.</summary>
        static void Overlay(Control host, DataGridView g, Label empty)
        {
            empty.Dock = DockStyle.Fill; empty.TextAlign = ContentAlignment.MiddleCenter; empty.ForeColor = SystemColors.GrayText;
            empty.BackColor = SystemColors.Window; empty.BorderStyle = BorderStyle.FixedSingle;
            host.Controls.Add(g);
            host.Controls.Add(empty);
            empty.BringToFront();
        }

        // Ereignisse der Warteschlange kommen aus ihrem Hintergrund-Thread
        void Post(Action a)
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); }
            catch (InvalidOperationException) { }   // Fenster wird gerade geschlossen
        }

        // ---------- Laden ----------

        /// <summary>Den Bereich zeigen: Aufträge, Konten und Verlauf neu lesen (auch was --cli job inzwischen gelaufen ist).</summary>
        public void Activate()
        {
            if (!File.Exists(BackupPaths.Rclone))
            {
                ShowHint(L.T("Für die Sicherung fehlt rclone.") + "\r\n\r\n" +
                    L.F("Das Programm überträgt alle Dateien mit rclone und erwartet es hier: {0}", BackupPaths.Rclone) + "\r\n\r\n" +
                    L.T("Bitte das Programmpaket vollständig entpacken – der Ordner „tools“ mit rclone.exe gehört neben das Programm. Die Prüf-Funktionen unter „Prüfen“ arbeiten ohne rclone."));
                return;
            }
            try { jobs = JobStore.Load(); }
            catch (Exception ex)
            {
                ShowHint(L.T("Die Aufträge sind nicht lesbar.") + "\r\n\r\n" + Path.Combine(BackupPaths.DataDir, @"jobs.json") + "\r\n" + ex.Message + "\r\n\r\n" +
                    L.T("Solange die Datei nicht lesbar ist, zeigt und ändert das Programm keine Aufträge. Eine Sicherungskopie der Datei hilft weiter."));
                return;
            }
            try { accounts = AccountStore.Load(); } catch (Exception) { accounts = new List<Account>(); }
            last.Clear();
            foreach (var j in jobs)
                foreach (var t in j.Targets)
                    last[Key(j.Id, t.Id)] = RunHistory.LastReal(j.Id, t.Id);
            hintPanel.Visible = false;
            body.Visible = true;
            listShown = true;
            FillGrid();
            FillQueue();
        }

        void ShowHint(string text)
        {
            jobs = new List<BackupJob>();
            lblHint.Text = text;
            listShown = false;
            body.Visible = false;
            hintPanel.Visible = true;
            UpdateButtons();
        }

        static string Key(string jobId, string targetId) { return jobId + "|" + targetId; }

        RunEntry Last(BackupJob j, BackupTarget t)
        {
            RunEntry e;
            return last.TryGetValue(Key(j.Id, t.Id), out e) ? e : null;
        }

        // ---------- Auftragsliste ----------

        Row RowAt(int index) { return index >= 0 && index < grid.Rows.Count ? grid.Rows[index].Tag as Row : null; }

        Row Selected() { return grid.SelectedRows.Count > 0 ? grid.SelectedRows[0].Tag as Row : null; }

        void FillGrid() { FillGrid(null, null); }

        /// <summary>Baut die Liste neu auf; die Auswahl bleibt (oder wird auf jobId/targetId gesetzt).</summary>
        void FillGrid(string jobId, string targetId)
        {
            var sel = Selected();
            if (jobId == null && sel != null) { jobId = sel.Job.Id; targetId = sel.Target != null ? sel.Target.Id : null; }
            int top = grid.FirstDisplayedScrollingRowIndex;
            filling = true;
            try
            {
                grid.Rows.Clear();
                var items = queue.Items;
                foreach (var j in jobs)
                {
                    int jr = grid.Rows.Add();
                    var jrow = new Row { Job = j };
                    grid.Rows[jr].Tag = jrow;
                    grid.Rows[jr].DefaultCellStyle.Font = bold;
                    grid.Rows[jr].DefaultCellStyle.BackColor = Color.FromArgb(238, 243, 249);
                    if (collapsed.Contains(j.Id)) continue;
                    foreach (var t in j.Targets)
                    {
                        int tr = grid.Rows.Add();
                        grid.Rows[tr].Tag = new Row { Job = j, Target = t };
                        grid.Rows[tr].Cells[CName].Style.Padding = new Padding(22, 0, 0, 0);
                    }
                }
                UpdateStates(items);
                // Auswahl wiederherstellen
                int pick = -1;
                for (int i = 0; i < grid.Rows.Count && jobId != null; i++)
                {
                    var r = RowAt(i);
                    if (!string.Equals(r.Job.Id, jobId, StringComparison.OrdinalIgnoreCase)) continue;
                    if (pick < 0) pick = i;   // Auftragszeile, falls das Ziel zugeklappt oder weg ist
                    if (targetId != null && r.Target != null && string.Equals(r.Target.Id, targetId, StringComparison.OrdinalIgnoreCase)) { pick = i; break; }
                }
                if (pick < 0 && grid.Rows.Count > 0) pick = 0;
                grid.ClearSelection();
                if (pick >= 0)
                {
                    grid.Rows[pick].Selected = true;
                    grid.CurrentCell = grid.Rows[pick].Cells[CName];
                }
                try { if (top >= 0 && top < grid.Rows.Count) grid.FirstDisplayedScrollingRowIndex = top; }
                catch (InvalidOperationException) { }   // Liste (noch) ohne Höhe
            }
            finally { filling = false; }
            gbJobs.Text = jobs.Count == 0 ? L.T("Aufträge – noch keiner angelegt: „Neu …“") : L.T("Aufträge");
            FillHistory();
            UpdateButtons();
        }

        /// <summary>Zustände, letzter Lauf und Dauer aller Zeilen auffrischen (ohne die Liste neu aufzubauen).</summary>
        void UpdateStates(IReadOnlyList<QueueItem> items)
        {
            foreach (DataGridViewRow gr in grid.Rows)
            {
                var r = gr.Tag as Row;
                if (r == null || r.Target != null) continue;
                var list = new List<TargetStatus>();
                DateTime? newest = null;
                bool onlyCancelled = true;   // alle Warnungen stammen von abgebrochenen Läufen
                foreach (var t in r.Job.Targets)
                {
                    bool running, waiting;
                    BackupStatus.QueueFlags(items, r.Job.Id, t.Id, out running, out waiting);
                    var e = Last(r.Job, t);
                    var s = BackupStatus.Of(e, running, waiting);
                    list.Add(s);
                    if (s == TargetStatus.Warnings && !e.Cancelled) onlyCancelled = false;
                    if (e != null && (newest == null || e.Start > newest.Value)) newest = e.Start;
                }
                r.Status = BackupStatus.Worst(list);
                string glyph = r.Job.Targets.Count == 0 ? "   " : collapsed.Contains(r.Job.Id) ? "▸ " : "▾ ";
                gr.Cells[CName].Value = glyph + r.Job.Name;
                gr.Cells[CWhere].Value = r.Job.Targets.Count == 0 ? L.T("noch kein Ziel") : r.Job.Targets.Count == 1 ? L.T("1 Ziel") : L.F("{0} Ziele", r.Job.Targets.Count);
                SetState(gr, r.Status, r.Status == TargetStatus.Warnings && onlyCancelled ? BackupStatus.CancelledText : BackupStatus.JobText(r.Status));
                gr.Cells[CLast].Value = newest.HasValue ? newest.Value.ToString("g") : "";
                gr.Cells[CDur].Value = "";
                gr.Cells[CAction].Value = null;
            }
            foreach (DataGridViewRow gr in grid.Rows)
            {
                var r = gr.Tag as Row;
                if (r == null || r.Target == null) continue;
                var t = r.Target;
                bool running, waiting;
                BackupStatus.QueueFlags(items, r.Job.Id, t.Id, out running, out waiting);
                var e = Last(r.Job, t);
                r.Status = BackupStatus.Of(e, running, waiting);
                gr.Cells[CName].Value = t.Name;
                gr.Cells[CKind].Value = BackupStatus.KindShort(t.Kind);
                gr.Cells[CWhere].Value = TargetSetup.Where(t, AccountName(t));
                gr.Cells[CMode].Value = BackupStatus.ModeText(t.Mode);
                SetState(gr, r.Status, BackupStatus.TargetText(r.Status, e));
                gr.Cells[CLast].Value = e != null ? e.Start.ToString("g") : "";
                gr.Cells[CDur].Value = e != null && e.End >= e.Start ? BackupStatus.Duration(e.End - e.Start) : "";
                gr.Cells[CAction].Value = t.IsCloud && BackupStatus.NeedsLogin(r.Status) ? L.T("Neu anmelden …") : null;
            }
        }

        static void SetState(DataGridViewRow gr, TargetStatus s, string text)
        {
            var c = gr.Cells[CState];
            c.Value = BackupStatus.Symbol(s) + "  " + text;
            c.Style.ForeColor = StateColor(s);
            c.Style.SelectionForeColor = SystemColors.HighlightText;
        }

        /// <summary>Farbe eines Zustands (nur Darstellung).</summary>
        static Color StateColor(TargetStatus s)
        {
            switch (s)
            {
                case TargetStatus.Ok: return Color.FromArgb(0, 120, 40);
                case TargetStatus.Warnings: return Color.FromArgb(165, 90, 0);
                case TargetStatus.Never: return SystemColors.GrayText;
                case TargetStatus.Running: return Color.FromArgb(0, 70, 140);
                case TargetStatus.Waiting: return Color.FromArgb(80, 90, 130);
                default: return Color.FromArgb(185, 0, 0);
            }
        }

        string AccountName(BackupTarget t)
        {
            if (!t.IsCloud) return null;
            foreach (var a in accounts)
                if (string.Equals(a.Remote, t.Remote, StringComparison.OrdinalIgnoreCase)) return a.Name;
            return null;
        }

        void Toggle(BackupJob j)
        {
            if (j.Targets.Count == 0) return;
            if (!collapsed.Remove(j.Id)) collapsed.Add(j.Id);
            FillGrid(j.Id, null);
        }

        // Klick auf das Dreieck einer Auftragszeile klappt sie auf oder zu
        void OnGridClick(object s, DataGridViewCellMouseEventArgs e)
        {
            if (e.ColumnIndex != CName || e.Button != MouseButtons.Left) return;
            var r = RowAt(e.RowIndex);
            if (r != null && r.Target == null && e.X < 22) Toggle(r.Job);
        }

        void OnGridKey(object s, KeyEventArgs e)
        {
            var r = Selected();
            if (r == null || r.Target != null) return;
            bool closed = collapsed.Contains(r.Job.Id);
            if ((e.KeyCode == Keys.Left && !closed) || (e.KeyCode == Keys.Right && closed)) { Toggle(r.Job); e.Handled = true; }
        }

        void UpdateButtons()
        {
            if (btnRemove == null) return;
            bool list = listShown;
            var r = list ? Selected() : null;
            btnNew.Enabled = list;
            btnEdit.Enabled = btnDelete.Enabled = r != null;
            btnRun.Enabled = btnDry.Enabled = btnFull.Enabled = r != null && r.Job.Targets.Count > 0;
            btnOpen.Enabled = OpenableTarget(r) != null;
            var q = qgrid.SelectedRows.Count > 0 ? qgrid.SelectedRows[0].Tag as QueueItem : null;
            btnRemove.Enabled = q != null && q.State != QueueState.Running;
        }

        static BackupTarget OpenableTarget(Row r)
        {
            if (r == null) return null;
            if (r.Target != null) return r.Target;
            return r.Job.Targets.Count == 1 ? r.Job.Targets[0] : null;
        }

        // ---------- Verlauf ----------

        void FillHistory()
        {
            var r = Selected();
            hist.Rows.Clear();
            if (r == null)
            {
                gbHist.Text = L.T("Verlauf");
                lblHistEmpty.Text = jobs.Count == 0 ? "" : L.T("Ein Ziel wählen, um seine Läufe zu sehen.");
                lblHistEmpty.Visible = true;
                return;
            }
            var targets = r.Target != null ? new List<BackupTarget> { r.Target } : r.Job.Targets;
            gbHist.Text = r.Target != null ? L.F("Verlauf: {0} → {1}", r.Job.Name, r.Target.Name) : L.F("Verlauf: {0} (alle Ziele)", r.Job.Name);
            hist.Columns[HTarget].Visible = r.Target == null;
            var rows = new List<HistRow>();
            foreach (var t in targets)
                foreach (var e in RunHistory.Read(r.Job.Id, t.Id)) rows.Add(new HistRow { Target = t, Entry = e });
            rows = rows.OrderByDescending(x => x.Entry.Start).Take(200).ToList();
            foreach (var h in rows)
            {
                var e = h.Entry;
                var st = e.Result == RunResult.AlreadyRunning ? TargetStatus.Never : BackupStatus.Of(e, false, false);
                string res = e.Result == RunResult.AlreadyRunning ? BackupLog.ResultText(e.Result) : BackupStatus.TargetText(st, e);
                int i = hist.Rows.Add(e.Start.ToString("g"), h.Target.Name, BackupStatus.KindText(e.Kind),
                    BackupStatus.Symbol(st) + "  " + res, BackupStatus.Counts(e),
                    e.End >= e.Start ? BackupStatus.Duration(e.End - e.Start) : "",
                    string.IsNullOrEmpty(e.LogPath) ? null : L.T("Protokoll …"));
                hist.Rows[i].Tag = h;
                hist.Rows[i].Cells[HResult].Style.ForeColor = StateColor(st);
                hist.Rows[i].Cells[HResult].Style.SelectionForeColor = SystemColors.HighlightText;
                if (e.Kind == RunKind.DryRun) hist.Rows[i].DefaultCellStyle.ForeColor = SystemColors.GrayText;
            }
            lblHistEmpty.Text = r.Job.Targets.Count == 0 ? L.T("Der Auftrag hat noch kein Ziel.") : L.T("Noch keine Läufe.");
            lblHistEmpty.Visible = hist.Rows.Count == 0;
            hist.ClearSelection();
        }

        void OpenLog(int rowIndex)
        {
            if (rowIndex < 0 || rowIndex >= hist.Rows.Count) return;
            var h = hist.Rows[rowIndex].Tag as HistRow;
            if (h == null) return;
            if (string.IsNullOrEmpty(h.Entry.LogPath) || !File.Exists(h.Entry.LogPath))
            {
                UiUtil.Box(FindForm(), L.T("Zu diesem Lauf gibt es kein Protokoll mehr.") + (string.IsNullOrEmpty(h.Entry.LogPath) ? "" : "\r\n\r\n" + h.Entry.LogPath),
                    "Verlauf", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var r = Selected();
            string title = L.F("Protokoll: {0} → {1}", r != null ? r.Job.Name : "", h.Target.Name) + " · " + h.Entry.Start.ToString("g");
            ShowWindow(new LogForm(title, h.Entry.LogPath));
        }

        /// <summary>Fenster ohne Sperre des Hauptfensters (Probelauf, Protokoll): man kann daneben weiterarbeiten.</summary>
        void ShowWindow(Form f)
        {
            if (Closing) { f.Dispose(); return; }
            f.StartPosition = FormStartPosition.CenterParent;
            var owner = FindForm();
            f.FormClosed += delegate { f.Dispose(); };
            if (owner != null)
            {
                f.StartPosition = FormStartPosition.Manual;
                f.Location = new Point(owner.Left + Math.Max(0, (owner.Width - f.Width) / 2), owner.Top + Math.Max(0, (owner.Height - f.Height) / 2));
                f.Show(owner);
            }
            else f.Show();
            var h = WindowOpened;
            if (h != null) h(f);
        }

        // ---------- Warteschlange ----------

        void OnQueueChanged()
        {
            if (IsDisposed) return;
            var items = queue.Items;
            if (listShown) UpdateStates(items);
            FillQueue(items);
            UpdateButtons();
        }

        void FillQueue() { FillQueue(queue.Items); }

        void FillQueue(IReadOnlyList<QueueItem> items)
        {
            var sel = qgrid.SelectedRows.Count > 0 ? qgrid.SelectedRows[0].Tag as QueueItem : null;
            qgrid.Rows.Clear();
            foreach (var it in items)
            {
                string state = it.State == QueueState.Running ? BackupStatus.Text(TargetStatus.Running)
                    : it.State == QueueState.WaitingForOther ? L.T("wartet auf anderen Lauf") : BackupStatus.Text(TargetStatus.Waiting);
                int i = qgrid.Rows.Add(L.F("{0} → {1}", it.JobName, it.TargetName), BackupStatus.KindText(it.Kind), state);
                qgrid.Rows[i].Tag = it;
                if (it.State == QueueState.Running) qgrid.Rows[i].DefaultCellStyle.Font = bold;
            }
            qgrid.ClearSelection();
            for (int i = 0; i < qgrid.Rows.Count && sel != null; i++)
                if (ReferenceEquals(qgrid.Rows[i].Tag, sel)) qgrid.Rows[i].Selected = true;
            lblQueueEmpty.Text = L.T("Keine Läufe in der Warteschlange.");
            lblQueueEmpty.Visible = qgrid.Rows.Count == 0;
            gbQueue.Text = items.Count == 0 ? L.T("Warteschlange") : L.F("Warteschlange ({0})", items.Count);
        }

        void RemoveQueued()
        {
            var q = qgrid.SelectedRows.Count > 0 ? qgrid.SelectedRows[0].Tag as QueueItem : null;
            if (q == null) return;
            if (!queue.Remove(q))
                UiUtil.Box(FindForm(), L.T("Dieser Lauf hat schon begonnen. Abbrechen lässt er sich mit „Abbrechen“ in der Statuszeile."),
                    "Warteschlange", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        void OnFinished(QueueItem it, RunReport rep)
        {
            if (IsDisposed) return;
            // Zustand und Verlauf dieses Ziels neu lesen (der Lauf hat eine Zeile angehängt)
            last[Key(it.JobId, it.TargetId)] = RunHistory.LastReal(it.JobId, it.TargetId);
            if (listShown) { UpdateStates(queue.Items); FillHistory(); }
            var h = Status;
            if (h != null) h(BackupStatus.Finished(rep, it.Kind));
            // Probelauf: die geplanten Änderungen zeigen (ein abgebrochener braucht kein Fenster)
            if (it.Kind == RunKind.DryRun && !rep.Cancelled && !Closing) ShowWindow(new ProbeForm(rep));
        }

        // ---------- Läufe ----------

        void Run(RunKind kind)
        {
            var r = Selected();
            if (r == null) return;
            if (CheckBusy != null && CheckBusy())
            {
                UiUtil.Box(FindForm(), "Eine Prüfung läuft – bitte warten oder abbrechen.", "Sichern", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (r.Job.Targets.Count == 0)
            {
                UiUtil.Box(FindForm(), "Der Auftrag hat noch kein Ziel. Ziele fügt „Bearbeiten …“ hinzu.", "Sichern", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            // Kopie einreihen: späteres Bearbeiten oder Löschen ändert keinen wartenden Lauf
            var copy = r.Job.Clone();
            BackupTarget t = r.Target == null ? null : copy.Targets.Find(x => string.Equals(x.Id, r.Target.Id, StringComparison.OrdinalIgnoreCase));
            int before = queue.Items.Count;
            queue.Enqueue(copy, t, kind);
            if (queue.Items.Count == before && queue.Busy)
            {
                var h = Status;
                if (h != null) h(L.T("Dieser Lauf läuft schon oder wartet bereits in der Warteschlange."));
            }
        }

        // ---------- Aufträge ----------

        void NewJob()
        {
            using (var f = new JobForm(null))
            {
                if (f.ShowDialog(FindForm()) != DialogResult.OK || f.Result == null) return;
                Activate();
                FillGrid(f.Result.Id, null);
            }
        }

        void EditJob()
        {
            var r = Selected();
            if (r == null) return;
            string keepTarget = r.Target != null ? r.Target.Id : null;
            using (var f = new JobForm(r.Job))
            {
                if (f.ShowDialog(FindForm()) != DialogResult.OK) return;
                Activate();
                FillGrid(r.Job.Id, keepTarget);
            }
        }

        void DeleteJob()
        {
            var r = Selected();
            if (r == null) return;
            var j = r.Job;
            // Ein Lauf dieses Auftrags läuft gerade: nicht löschen (sein Zustand ist in Gebrauch)
            if (queue.Items.Any(i => SameJob(i, j) && i.State == QueueState.Running))
            {
                UiUtil.Box(FindForm(), L.F("Ein Lauf des Auftrags „{0}“ läuft gerade. Bitte warten oder in der Statuszeile abbrechen, dann erneut löschen.", j.Name),
                    "Auftrag löschen", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            // Ein anderer Prozess (z. B. --cli job) hält die Sperre, während hier kein Lauf läuft (sonst ist es unsere)
            var cur = queue.Current;
            if ((cur == null || cur.State != QueueState.Running) && RunLock.IsHeld())
            {
                UiUtil.Box(FindForm(), "Gerade läuft eine Sicherung außerhalb dieses Fensters (z. B. über die Kommandozeile). Bitte später erneut versuchen.",
                    "Auftrag löschen", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string where = Places(j);
            string ask = L.F("Auftrag „{0}“ löschen?", j.Name) + "\r\n\r\n" +
                (j.Targets.Count == 0 ? L.T("Der Auftrag hat kein Ziel.") : L.T("Seine Ziele:") + "\r\n" + where) + "\r\n\r\n" +
                L.T("Gelöscht werden nur der Auftrag und sein lokaler Zustand (Stände und Verlauf). Die Sicherungen an den Zielen bleiben erhalten.");
            if (UiUtil.Box(FindForm(), ask, "Auftrag löschen", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            // wartende Läufe dieses Auftrags zuerst aus der Warteschlange nehmen
            foreach (var i in queue.Items.Where(x => SameJob(x, j)).ToList())
                if (!queue.Remove(i))
                {
                    UiUtil.Box(FindForm(), L.F("Ein Lauf des Auftrags „{0}“ hat gerade begonnen. Bitte warten oder in der Statuszeile abbrechen, dann erneut löschen.", j.Name),
                        "Auftrag löschen", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
            string err = BackupStatus.DeleteJob(j.Id);
            Activate();
            if (err != null)
            {
                UiUtil.Box(FindForm(), err, "Auftrag löschen", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (j.Targets.Count == 0) return;
            UiUtil.Box(FindForm(), L.F("Der Auftrag „{0}“ ist gelöscht.", j.Name) + "\r\n\r\n" +
                L.T("Die Sicherungen bleiben an den Zielen erhalten:") + "\r\n" + where + "\r\n\r\n" +
                L.T("Diese Zielordner bleiben an den gelöschten Auftrag gebunden. Für einen neuen Auftrag bitte jeweils einen eigenen, neuen Zielordner wählen."),
                "Auftrag löschen", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        static bool SameJob(QueueItem i, BackupJob j) { return string.Equals(i.JobId, j.Id, StringComparison.OrdinalIgnoreCase); }

        string Places(BackupJob j)
        {
            return string.Join("\r\n", j.Targets.Select(t => "• " + t.Name + " – " + TargetSetup.Where(t, AccountName(t))));
        }

        // ---------- Ziel öffnen, Konten ----------

        void OpenTarget()
        {
            var t = OpenableTarget(Selected());
            if (t == null) return;
            if (t.IsCloud)
            {
                string url = TargetSetup.WebUrl(t);
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
                catch (Exception ex) { UiUtil.Box(FindForm(), L.T("Die Webseite des Anbieters ließ sich nicht öffnen:") + "\r\n" + url + "\r\n\r\n" + ex.Message, "Ziel öffnen", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                return;
            }
            // Zeitreise: „aktuell“ zeigen (daneben „versionen“); Spiegel: der Zielordner, darin die erste Quelle
            string root = t.Path ?? "";
            var job = Selected().Job;
            string inner = t.Mode == StoreMode.Mirror
                ? (job.Sources.Count > 0 ? Path.Combine(root, job.Sources[0].Name ?? "") : root)
                : Path.Combine(root, TargetLayout.Current);
            var status = Status;
            if (status != null) status(L.F("Öffne {0} …", root));
            // ein nicht verbundenes Netzlaufwerk kann lange brauchen: nicht im Oberflächen-Thread prüfen
            Task.Run(() =>
            {
                string open = null;
                try { open = Directory.Exists(inner) ? inner : Directory.Exists(root) ? root : null; } catch (Exception) { }
                Post(() =>
                {
                    if (open == null)
                    {
                        UiUtil.Box(FindForm(), L.F("Der Zielordner ist nicht erreichbar oder noch nicht angelegt: {0}", root), "Ziel öffnen", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    if (open == root)
                    {
                        try { Process.Start(new ProcessStartInfo(@"explorer.exe", "\"" + root + "\"") { UseShellExecute = false }); } catch (Exception) { }
                    }
                    else UiUtil.ShowInExplorer(open);
                    if (status != null) status(L.T("Bereit"));
                });
            });
        }

        void OpenAccounts()
        {
            // eine Anmeldung, die gerade ein Lauf erneuert, nicht gleichzeitig ändern
            if (queue.Busy)
            {
                UiUtil.Box(FindForm(), "Eine Sicherung läuft – bitte warten oder abbrechen.", "Verbundene Konten", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (var f = new AccountsForm()) f.ShowDialog(FindForm());
            Activate();
        }

        // „Neu anmelden“ in einer Zielzeile mit abgelaufener oder fehlender Anmeldung
        void OnActionClick(object s, DataGridViewCellEventArgs e)
        {
            if (e.ColumnIndex != CAction) return;
            var r = RowAt(e.RowIndex);
            if (r == null || r.Target == null || !r.Target.IsCloud || !BackupStatus.NeedsLogin(r.Status)) return;
            if (queue.Busy)
            {
                UiUtil.Box(FindForm(), "Eine Sicherung läuft – bitte warten oder abbrechen.", "Neu anmelden", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var t = r.Target;
            Account a = null;
            try { a = AccountStore.Load().Find(x => string.Equals(x.Remote, t.Remote, StringComparison.OrdinalIgnoreCase)); } catch (Exception) { }
            // ohne Eintrag in der Kontenliste (z. B. Datenordner teilweise zurückgesetzt): aus dem Ziel bilden
            if (a == null) a = new Account { Remote = t.Remote, Kind = t.Kind, Name = string.IsNullOrWhiteSpace(t.Name) ? TargetSetup.KindText(t.Kind) : t.Name };
            if (!LoginForm.Relogin(FindForm(), a)) return;
            Activate();
            var h = Status;
            if (h != null) h(L.F("Bei {0} neu angemeldet. Der nächste Lauf nutzt die neue Anmeldung.", TargetSetup.KindText(t.Kind)));
        }

        // ---------- Testhaken (Bildschirmfotos, Testlauf über die Oberfläche) ----------

        /// <summary>Wählt die Zeile eines Auftrags (targetName null) oder eines seiner Ziele; false, wenn es sie nicht gibt.</summary>
        internal bool TestSelect(string jobName, string targetName)
        {
            for (int i = 0; i < grid.Rows.Count; i++)
            {
                var r = RowAt(i);
                if (r == null || r.Job.Name != jobName) continue;
                if (targetName == null ? r.Target != null : r.Target == null || r.Target.Name != targetName) continue;
                grid.ClearSelection();
                grid.Rows[i].Selected = true;
                grid.CurrentCell = grid.Rows[i].Cells[CName];
                // die Auftragszeile oben zeigen
                for (int k = i; k >= 0; k--)
                    if (RowAt(k).Target == null) { try { grid.FirstDisplayedScrollingRowIndex = k; } catch (InvalidOperationException) { } break; }
                return true;
            }
            return false;
        }

        /// <summary>Wie ein Klick auf „Jetzt sichern“, „Probelauf“ bzw. „Abgleichlauf“.</summary>
        internal void TestRun(RunKind kind) { Run(kind); }

        /// <summary>Öffnet das Protokoll des neuesten Laufs im Verlauf, der eines hat; false, wenn keiner.</summary>
        internal bool TestOpenNewestLog()
        {
            for (int i = 0; i < hist.Rows.Count; i++)
            {
                var h = hist.Rows[i].Tag as HistRow;
                if (h != null && !string.IsNullOrEmpty(h.Entry.LogPath) && File.Exists(h.Entry.LogPath)) { OpenLog(i); return true; }
            }
            return false;
        }

        internal IEnumerable<BackupJob> TestJobs { get { return jobs; } }

        /// <summary>Text der Zustandsspalte einer Zeile (für das Protokoll des Testlaufs).</summary>
        internal string TestStateText(string jobName, string targetName)
        {
            for (int i = 0; i < grid.Rows.Count; i++)
            {
                var r = RowAt(i);
                if (r != null && r.Job.Name == jobName && (targetName == null ? r.Target == null : r.Target != null && r.Target.Name == targetName))
                    return Convert.ToString(grid.Rows[i].Cells[CState].Value);
            }
            return null;
        }
    }

    /// <summary>Umschaltung [ Prüfen | Sichern ] oben im Hauptfenster (zwei gleich breite Schaltflächen).</summary>
    internal sealed class ViewSwitch : FlowLayoutPanel
    {
        readonly RadioButton check = new RadioButton(), backup = new RadioButton();
        static readonly Color Blue = Color.FromArgb(0, 70, 140);
        /// <summary>Vom Nutzer umgeschaltet; true = „Sichern“.</summary>
        public event Action<bool> Switched;
        bool setting;

        public ViewSwitch(ToolTip tip)
        {
            AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink; WrapContents = false;
            Margin = new Padding(0, 0, 0, 6); Padding = Padding.Empty;
            var f = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            check.Text = L.T("Prüfen"); backup.Text = L.T("Sichern");
            int w = Math.Max(TextRenderer.MeasureText(check.Text, f).Width, TextRenderer.MeasureText(backup.Text, f).Width) + 44;
            foreach (var rb in new[] { check, backup })
            {
                rb.Appearance = Appearance.Button;
                rb.FlatStyle = FlatStyle.Flat;
                rb.FlatAppearance.BorderColor = Blue;
                rb.FlatAppearance.CheckedBackColor = Blue;
                rb.FlatAppearance.MouseOverBackColor = Color.FromArgb(220, 232, 245);
                rb.Font = f;
                rb.AutoSize = false;
                rb.Size = new Size(w, f.Height + 12);
                rb.TextAlign = ContentAlignment.MiddleCenter;
                rb.Margin = Padding.Empty;
                rb.Cursor = Cursors.Hand;
                rb.CheckedChanged += delegate { Recolor(); if (!setting && rb.Checked) { var h = Switched; if (h != null) h(rb == backup); } };
                Controls.Add(rb);
            }
            UiUtil.Hint(tip, check, "Ordner auf Archivprobleme prüfen und bereinigen – die bisherigen Bereiche ① bis ③.");
            UiUtil.Hint(tip, backup, "Aufträge sichern: Ziele, Läufe, Verlauf und Warteschlange.");
            check.Checked = true;
            Recolor();
        }

        /// <summary>Ist „Sichern“ gewählt? Setzen löst Switched nicht aus.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Backup
        {
            get { return backup.Checked; }
            set { setting = true; try { (value ? backup : check).Checked = true; } finally { setting = false; } Recolor(); }
        }

        void Recolor()
        {
            foreach (var rb in new[] { check, backup })
            {
                rb.ForeColor = rb.Checked ? Color.White : Blue;
                rb.BackColor = rb.Checked ? Blue : Color.White;
            }
        }
    }
}
