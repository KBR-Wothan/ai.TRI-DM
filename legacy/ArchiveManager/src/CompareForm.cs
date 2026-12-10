using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ToxArchiv
{
    /// <summary>
    /// Vergleichsansicht Quelle ↔ Ziel (Spec 5.7): zwei Panels wie ein Dateimanager mit zwei Fenstern – links die Quellen des
    /// Auftrags, rechts der passende Teil am Ziel. Beide zeigen denselben Ordner, Zeile für Zeile nebeneinander, und wechseln
    /// gemeinsam. Nur Darstellung und Weiterleitung: Einlesen, Einteilen, Texte und „Kopie holen“ macht TargetCompare (im
    /// Hintergrund, mit Fortschritt und „Abbrechen“), „Abgleichlauf einreihen“ die Warteschlange, „Neu anmelden“ BackupView.
    /// Die Ansicht liest nur; sie hält die Benutzersperre nur, solange sie einliest oder holt.
    ///
    /// Tastatur: Pfeile, Enter öffnet einen Ordner („..“ geht hoch), Rücktaste geht eine Ebene höher, Tab wechselt das Panel,
    /// Leertaste/Einfg markiert, F5 „Kopie holen“, Strg+R neu einlesen. Mit der Maus: Doppelklick, Knöpfe.
    /// Threads: TargetCompare läuft per Task.Run; das Ergebnis kommt mit BeginInvoke zurück (geschlossenes Fenster: verworfen).
    /// </summary>
    public sealed class CompareForm : Form
    {
        // Auftrag und Ziel, wie zuletzt nachgeschlagen (I3: vor jedem Einlesen, Holen und Einreihen neu über die Ids)
        BackupJob job;
        BackupTarget target;
        readonly string jobId, targetId;
        readonly BackupQueue queue;
        /// <summary>Läuft im Bereich „Prüfen“ etwas? Dann wird kein Abgleichlauf eingereiht (wie bei den Knöpfen im Bereich „Sichern“).</summary>
        public Func<bool> CheckBusy;

        readonly DataGridView left = UiUtil.Grid(true), right = UiUtil.Grid(true);
        readonly Label lblHead = new Label(), lblCounts = new Label(), lblInfo = new Label(), lblOverlay = new Label();
        readonly Label lblLeft = new PathLabel(), lblRight = new PathLabel();
        readonly TableLayoutPanel overlay = new TableLayoutPanel();
        readonly FlowLayoutPanel overlayButtons = new FlowLayoutPanel();
        readonly SplitContainer split = new SplitContainer();
        readonly TextBox warnBox = new TextBox();
        readonly RadioButton rbDiff = new RadioButton(), rbAll = new RadioButton();
        readonly Button btnFetch, btnFull, btnReload, btnClose, btnCancel, btnRelogin, btnRetry;
        readonly ToolTip tip = UiUtil.Tip();
        readonly Timer ticker = new Timer { Interval = 250 };
        readonly Font boldFont;

        CompareResult result;
        string cur = "";
        // Zeilen beider Panels; null = „..“
        readonly List<CompareEntry> rows = new List<CompareEntry>();
        readonly HashSet<string> marked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Progress progress;          // Einlesen oder Holen läuft
        string overlayText;         // Text über dem Fortschritt
        DataGridView active;        // Panel, in dem zuletzt gearbeitet wurde
        bool syncing;
        static string lastFetchDir;

        // Spalten beider Panels
        const int CName = 0, CState = 1, CSize = 2, CTime = 3;

        /// <summary>Nur für Bildschirmfotos und den Testlauf: Einlesen fertig (auch gescheitert/abgebrochen); Kopie geholt;
        /// ein Meldungsfenster wird gleich modal gezeigt; Ordner statt der Ordnerauswahl.</summary>
        internal event Action Loaded;
        internal event Action<int, Exception> FetchDone;
        internal event Action<Form> DialogOpened;
        internal string TestFetchDir;

        public CompareForm(BackupJob job, BackupTarget t, BackupQueue q)
        {
            // auf einer Kopie; vor jeder Aktion schlägt die Ansicht den gespeicherten Auftrag neu nach (Lookup)
            jobId = job.Id;
            targetId = t.Id;
            this.job = job.Clone();
            target = this.job.Targets.Find(x => string.Equals(x.Id, t.Id, StringComparison.OrdinalIgnoreCase));
            if (target == null)
            {
                target = new BackupTarget { Id = t.Id, Name = t.Name, Path = t.Path, Kind = t.Kind, Remote = t.Remote, Mode = t.Mode };
                this.job.Targets.Add(target);
            }
            queue = q;

            Text = L.F("Vergleich: {0} → {1}", this.job.Name, target.Name);
            Font = new Font("Segoe UI", 9f);
            boldFont = new Font(Font, FontStyle.Bold);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            Size = new Size(1180, 700); MinimumSize = new Size(780, 440);
            KeyPreview = false;

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(10) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            // --- Kopf: Ablageart und Stand, „Neu einlesen“ ---
            var head = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 6) };
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            lblHead.AutoSize = true; lblHead.Font = boldFont; lblHead.Anchor = AnchorStyles.Left; lblHead.Margin = new Padding(0, 0, 6, 0);
            head.Controls.Add(lblHead, 0, 0);
            btnReload = UiUtil.Btn("Neu einlesen  (Strg+R)", delegate { Reload(); });
            UiUtil.Hint(tip, btnReload, "Liest Quellen und Ziel neu ein. Das Ergebnis ist eine Momentaufnahme; die Zeit steht links daneben.");
            head.Controls.Add(btnReload, 1, 0);
            root.Controls.Add(head, 0, 0);

            // --- zwei Panels; an ihrer Stelle bei Bedarf Fortschritt, Fehler oder „Keine Unterschiede“ ---
            var content = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            split.Dock = DockStyle.Fill; split.Orientation = Orientation.Vertical; split.SplitterWidth = 6;
            split.Panel1.Controls.Add(PanelBox(lblLeft, left));
            split.Panel2.Controls.Add(PanelBox(lblRight, right));
            split.SizeChanged += delegate
            {
                try { split.SplitterDistance = Math.Max(100, (split.Width - split.SplitterWidth) / 2); }
                catch (InvalidOperationException) { }
                catch (ArgumentException) { }   // noch ohne Breite
            };
            content.Controls.Add(split);

            overlay.Dock = DockStyle.Fill; overlay.ColumnCount = 1; overlay.RowCount = 4; overlay.Visible = false;
            overlay.BackColor = SystemColors.Window; overlay.BorderStyle = BorderStyle.FixedSingle;
            overlay.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            overlay.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            overlay.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            overlay.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            overlay.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            lblOverlay.AutoSize = true; lblOverlay.MaximumSize = new Size(760, 0); lblOverlay.Anchor = AnchorStyles.None;
            lblOverlay.TextAlign = ContentAlignment.MiddleCenter; lblOverlay.Font = new Font("Segoe UI", 10f); lblOverlay.Margin = new Padding(12);
            overlay.Controls.Add(lblOverlay, 0, 1);
            overlayButtons.AutoSize = true; overlayButtons.WrapContents = false; overlayButtons.Anchor = AnchorStyles.None;
            overlay.Controls.Add(overlayButtons, 0, 2);
            content.Controls.Add(overlay);
            root.Controls.Add(content, 0, 1);

            btnCancel = UiUtil.Btn("Abbrechen", delegate { var p = progress; if (p != null) { p.Cancel = true; btnCancel.Enabled = false; } });
            btnRelogin = UiUtil.Btn("Neu anmelden …", delegate { Relogin(); });
            btnRetry = UiUtil.Btn("Neu einlesen", delegate { Reload(); });

            // --- Hinweise (nicht lesbare Ordner, doppelte Namen am Ziel) ---
            warnBox.ReadOnly = true; warnBox.Multiline = true; warnBox.ScrollBars = ScrollBars.Vertical; warnBox.Dock = DockStyle.Fill;
            warnBox.Margin = new Padding(0, 6, 0, 0); warnBox.Visible = false; warnBox.BackColor = Color.FromArgb(255, 248, 230);
            root.Controls.Add(warnBox, 0, 2);

            // --- Filter und Zähler ---
            var filter = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
            rbDiff.Text = L.T("Nur Unterschiede"); rbDiff.AutoSize = true; rbDiff.Checked = true; rbDiff.Margin = new Padding(0, 3, 10, 0);
            rbAll.Text = L.T("Alle"); rbAll.AutoSize = true; rbAll.Margin = new Padding(0, 3, 24, 0);
            UiUtil.Hint(tip, rbDiff, "Zeigt nur, was nicht übereinstimmt (dazu Ausgeschlossenes und Nur-online-Dateien), und Ordner mit Unterschieden darunter.");
            UiUtil.Hint(tip, rbAll, "Zeigt alle Dateien und Ordner, auch die gleichen.");
            rbAll.CheckedChanged += delegate { FilterChanged(); };
            lblCounts.AutoSize = true; lblCounts.Margin = new Padding(0, 6, 0, 0);
            filter.Controls.Add(rbDiff); filter.Controls.Add(rbAll); filter.Controls.Add(lblCounts);
            root.Controls.Add(filter, 0, 3);

            // --- Knöpfe ---
            var buttons = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 0) };
            buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var lb = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            btnFetch = UiUtil.Btn("Kopie holen …  (F5)", delegate { Fetch(); });
            UiUtil.Hint(tip, btnFetch, "Kopiert die markierten Dateien und Ordner (sonst die gewählte Zeile) vom Ziel in einen Ordner Ihrer Wahl – nicht in eine Quelle und nicht ins Ziel. Die Ordnerstruktur ab dem aktuellen Ordner bleibt erhalten; vorhandene Dateien werden nie überschrieben.");
            btnFull = UiUtil.Btn("Abgleichlauf einreihen", delegate { EnqueueFull(); });
            UiUtil.Hint(tip, btnFull, "Die Ansicht ändert nichts. Wer das Ziel an die Quelle angleichen will, reiht hier einen Abgleichlauf für dieses Ziel in die Warteschlange ein.");
            lblInfo.AutoSize = true; lblInfo.Margin = new Padding(12, 9, 0, 0); lblInfo.ForeColor = SystemColors.GrayText;
            lb.Controls.Add(btnFetch); lb.Controls.Add(btnFull); lb.Controls.Add(lblInfo);
            btnClose = UiUtil.Btn("Schließen", delegate { Close(); });
            buttons.Controls.Add(lb, 0, 0);
            buttons.Controls.Add(btnClose, 1, 0);
            root.Controls.Add(buttons, 0, 4);

            Controls.Add(root);
            CancelButton = btnClose;

            SetupGrid(left, false);
            SetupGrid(right, true);
            active = left;
            ticker.Tick += delegate { var p = progress; if (p != null) lblOverlay.Text = overlayText + (string.IsNullOrEmpty(p.Text) ? "" : "\r\n\r\n" + p.Text); };
            FormClosing += delegate { var p = progress; if (p != null) p.Cancel = true; ticker.Stop(); };
            FormClosed += delegate { ticker.Dispose(); };
            ShowHead();
            UpdateButtons();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Reload();
        }

        // Kopfzeile eines Panels (Ort, gekürzt mit „…“, ganz im Tooltip) über der Liste
        static Control PanelBox(Label header, DataGridView grid)
        {
            var box = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty, Padding = Padding.Empty };
            box.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            box.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            box.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            header.AutoSize = false; header.Dock = DockStyle.Fill; header.Height = header.Font.Height + 8;
            header.TextAlign = ContentAlignment.MiddleLeft; header.Margin = new Padding(0, 0, 0, 2); header.Padding = new Padding(4, 0, 0, 0);
            header.BackColor = Color.FromArgb(238, 243, 249);
            box.Controls.Add(header, 0, 0);
            box.Controls.Add(grid, 0, 1);
            return box;
        }

        void SetupGrid(DataGridView g, bool targetSide)
        {
            g.ReadOnly = true; g.MultiSelect = false; g.StandardTab = true; g.Margin = Padding.Empty;
            var name = UiUtil.Col("Name", 260, true); name.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; name.MinimumWidth = 120;
            g.Columns.Add(name);
            g.Columns.Add(UiUtil.Col("Zustand", 150, true));
            var size = UiUtil.Col("Größe", 80, true); size.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            g.Columns.Add(size);
            g.Columns.Add(UiUtil.Col("Geändert", 118, true));
            foreach (DataGridViewColumn c in g.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            g.CellValueNeeded += (s, e) => e.Value = Value(e.RowIndex, e.ColumnIndex, targetSide);
            g.CellFormatting += (s, e) => Format(e, targetSide);
            g.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0) OpenRow(e.RowIndex); };
            // genaue Größe in Bytes (zwei verschiedene Dateien können gerundet gleich groß aussehen)
            g.CellToolTipTextNeeded += (s, e) =>
            {
                if (e.ColumnIndex != CSize || e.RowIndex < 0 || e.RowIndex >= rows.Count || rows[e.RowIndex] == null) return;
                var x = rows[e.RowIndex];
                if (!x.IsDir && (targetSide ? x.InTarget : x.InSource)) e.ToolTipText = L.F("{0} Bytes", (targetSide ? x.DstSize : x.SrcSize).ToString("N0"));
            };
            g.CurrentCellChanged += delegate { Sync(g); };
            g.Scroll += delegate { SyncScroll(g); };
            g.Enter += delegate { active = g; };
        }

        // ---------- Inhalt der Panels ----------

        object Value(int row, int col, bool targetSide)
        {
            if (row < 0 || row >= rows.Count) return null;
            var x = rows[row];
            if (x == null) return col == CName ? "   .." : "";
            bool there = targetSide ? x.InTarget : x.InSource;
            switch (col)
            {
                case CName: return there ? (x.IsDir ? "▸ " : "   ") + x.Name : "";
                case CState: return TargetCompare.StateText(x, targetSide);
                case CSize: return there && !x.IsDir ? Fmt.Size(targetSide ? x.DstSize : x.SrcSize) : "";
                case CTime: return there && !x.IsDir ? Time(targetSide ? x.DstTime : x.SrcTime) : "";
                default: return "";
            }
        }

        static string Time(long ft)
        {
            if (ft <= 0) return "";
            try { return DateTime.FromFileTimeUtc(ft).ToLocalTime().ToString("g"); }
            catch (ArgumentOutOfRangeException) { return ""; }
        }

        void Format(DataGridViewCellFormattingEventArgs e, bool targetSide)
        {
            if (e.RowIndex < 0 || e.RowIndex >= rows.Count) return;
            var x = rows[e.RowIndex];
            if (x == null) return;
            bool there = targetSide ? x.InTarget : x.InSource;
            // Lücke: hier gibt es den Eintrag nicht
            if (!there) e.CellStyle.BackColor = Color.FromArgb(242, 242, 242);
            if (marked.Contains(x.Rel))
            {
                e.CellStyle.BackColor = Color.FromArgb(255, 236, 179);
                e.CellStyle.SelectionBackColor = Color.FromArgb(214, 150, 20);
                e.CellStyle.Font = boldFont;
            }
            if (e.ColumnIndex == CState)
            {
                e.CellStyle.ForeColor = StateColor(x);
                e.CellStyle.SelectionForeColor = SystemColors.HighlightText;
            }
        }

        static Color StateColor(CompareEntry x)
        {
            switch (x.State)
            {
                case CompareState.Different:
                case CompareState.OnlySource:
                case CompareState.OnlyTarget: return Color.FromArgb(175, 70, 0);
                case CompareState.Same: return x.Diffs > 0 ? Color.FromArgb(175, 70, 0) : SystemColors.GrayText;
                default: return SystemColors.GrayText;
            }
        }

        CompareEntry Current()
        {
            var c = active.CurrentCell ?? left.CurrentCell;
            return c != null && c.RowIndex >= 0 && c.RowIndex < rows.Count ? rows[c.RowIndex] : null;
        }

        /// <summary>Zeilen des aktuellen Ordners neu aufbauen; select: Name der Zeile, die gewählt sein soll.</summary>
        void Fill(string select)
        {
            rows.Clear();
            if (result != null)
            {
                if (cur.Length > 0) rows.Add(null);
                foreach (var e in result.Dir(cur)) if (TargetCompare.Shown(e, rbAll.Checked)) rows.Add(e);
            }
            int pick = 0;
            for (int i = 0; i < rows.Count && select != null; i++)
                if (rows[i] != null && string.Equals(rows[i].Name, select, StringComparison.OrdinalIgnoreCase)) { pick = i; break; }
            syncing = true;
            try
            {
                foreach (var g in new[] { left, right })
                {
                    g.RowCount = 0;
                    g.RowCount = rows.Count;
                    if (rows.Count > 0) SetRow(g, pick);
                }
            }
            finally { syncing = false; }
            left.Invalidate(); right.Invalidate();

            string sp = TargetCompare.Place(job, target, cur, false), tp = TargetCompare.Place(job, target, cur, true);
            lblLeft.Text = L.F("Quelle: {0}", cur.Length == 0 ? L.T("(die Quellen des Auftrags)") : sp);
            lblRight.Text = L.F("Ziel: {0}", tp);
            tip.SetToolTip(lblLeft, cur.Length == 0 ? string.Join("\r\n", job.Sources.ConvertAll(s => s.Path)) : sp);
            tip.SetToolTip(lblRight, tp);

            // ganz ohne Unterschiede: das deutlich sagen (Spec 5.7)
            if (progress == null && result != null)
            {
                if (cur.Length == 0 && rows.Count == 0)
                    ShowOverlay(rbAll.Checked ? L.T("Keine Einträge – die Quellen sind leer und am Ziel liegt nichts.") : L.T("Keine Unterschiede – das Ziel passt zur Quelle."), Color.FromArgb(0, 110, 40));
                else HideOverlay();
            }
            ShowInfo();
        }

        static void SetRow(DataGridView g, int i)
        {
            try { g.CurrentCell = g.Rows[i].Cells[CName]; }
            catch (InvalidOperationException) { }
            catch (ArgumentOutOfRangeException) { }
        }

        // Beide Panels zeigen dieselbe Zeile …
        void Sync(DataGridView from)
        {
            if (syncing || from.CurrentCell == null) return;
            var to = from == left ? right : left;
            int i = from.CurrentCell.RowIndex;
            if (to.CurrentCell != null && to.CurrentCell.RowIndex == i) return;
            syncing = true;
            try { SetRow(to, i); }
            finally { syncing = false; }
            SyncScroll(from);
        }

        // … und dieselben Zeilen im sichtbaren Ausschnitt
        void SyncScroll(DataGridView from)
        {
            if (syncing) return;
            var to = from == left ? right : left;
            int top = from.FirstDisplayedScrollingRowIndex;
            if (top < 0 || top >= to.RowCount || to.FirstDisplayedScrollingRowIndex == top) return;
            syncing = true;
            try { to.FirstDisplayedScrollingRowIndex = top; }
            catch (InvalidOperationException) { }
            finally { syncing = false; }
        }

        // ---------- Bedienung ----------

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            DataGridView g = left.ContainsFocus ? left : right.ContainsFocus ? right : null;
            if (HandleKey(keyData, g)) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // F5 und Strg+R überall im Fenster, die übrigen Tasten in einem Panel
        bool HandleKey(Keys k, DataGridView g)
        {
            if (k == Keys.F5) { Fetch(); return true; }
            if (k == (Keys.Control | Keys.R)) { Reload(); return true; }
            if (g == null || progress != null && k != Keys.Tab) return false;
            switch (k)
            {
                case Keys.Enter:
                    if (g.CurrentCell != null) OpenRow(g.CurrentCell.RowIndex);
                    return true;
                case Keys.Back:
                    Up();
                    return true;
                case Keys.Tab:
                case Keys.Shift | Keys.Tab:
                    active = g == left ? right : left;
                    active.Focus();
                    return true;
                case Keys.Space:
                case Keys.Insert:
                    Mark(g);
                    return true;
            }
            return false;
        }

        void OpenRow(int i)
        {
            if (result == null || progress != null || i < 0 || i >= rows.Count) return;
            var x = rows[i];
            if (x == null) { Up(); return; }
            if (x.IsDir) Go(x.Rel, null);
        }

        void Up()
        {
            if (result == null || progress != null || cur.Length == 0) return;
            int k = cur.LastIndexOf('/');
            Go(k < 0 ? "" : cur.Substring(0, k), cur.Substring(k + 1));
        }

        void Go(string dir, string select)
        {
            cur = dir;
            marked.Clear();
            Fill(select);
        }

        // Leertaste/Einfg: Zeile markieren bzw. die Markierung aufheben, weiter zur nächsten
        void Mark(DataGridView g)
        {
            if (result == null || g.CurrentCell == null) return;
            int i = g.CurrentCell.RowIndex;
            if (i < 0 || i >= rows.Count) return;
            var x = rows[i];
            if (x != null && !marked.Remove(x.Rel)) marked.Add(x.Rel);
            left.InvalidateRow(i); right.InvalidateRow(i);
            if (i + 1 < rows.Count) SetRow(g, i + 1);
            ShowInfo();
        }

        void FilterChanged()
        {
            if (result == null) return;
            var c = Current();
            // „Nur Unterschiede“ in einem Ordner ohne Unterschiede: hinauf bis dorthin, wo es welche gibt
            while (cur.Length > 0 && !rbAll.Checked)
            {
                bool any = false;
                foreach (var e in result.Dir(cur)) if (TargetCompare.Shown(e, false)) { any = true; break; }
                if (any) break;
                int k = cur.LastIndexOf('/');
                c = result.Find(cur);
                cur = k < 0 ? "" : cur.Substring(0, k);
            }
            Fill(c != null ? c.Name : null);
        }

        void ShowInfo()
        {
            lblCounts.Text = result != null ? TargetCompare.Counts(result) : "";
            if (progress != null) return;
            lblInfo.Text = marked.Count == 0 ? (result != null ? L.T("Leertaste/Einfg markiert mehrere Einträge.") : "")
                : marked.Count == 1 ? L.T("1 Eintrag markiert") : L.F("{0} Einträge markiert", marked.Count);
        }

        void ShowHead()
        {
            string mode = BackupStatus.ModeText(target.Mode);
            lblHead.Text = result == null ? mode : mode + "   ·   " + L.F("Stand {0}", result.Taken.ToString("g"));
            Text = L.F("Vergleich: {0} → {1}", job.Name, target.Name) + (result == null ? "" : "  (" + L.F("Stand {0}", result.Taken.ToString("g")) + ")");
        }

        void ShowOverlay(string text, Color color, params Button[] buttons)
        {
            lblOverlay.Text = text;
            lblOverlay.ForeColor = color;
            overlayButtons.Controls.Clear();
            foreach (var b in buttons) { b.Enabled = true; overlayButtons.Controls.Add(b); }
            // statt der Panels (nicht darüber: übereinanderliegende Geschwister zeichnet DrawToBitmap in falscher Reihenfolge)
            overlay.Visible = true;
            split.Visible = false;
        }

        void HideOverlay()
        {
            split.Visible = true;
            overlay.Visible = false;
            overlayButtons.Controls.Clear();
        }

        void UpdateButtons()
        {
            bool idle = progress == null;
            btnFetch.Enabled = idle && result != null;
            btnReload.Enabled = idle;
        }

        // ---------- Einlesen ----------

        void Reload()
        {
            if (progress != null || IsDisposed) return;
            if (!Lookup("Vergleich")) return;
            var p = progress = new Progress();
            overlayText = L.T("Lese Quellen und Ziel …");
            ShowOverlay(overlayText, SystemColors.ControlText, btnCancel);
            ticker.Start();
            UpdateButtons();
            lblInfo.Text = "";
            Task.Run(() =>
            {
                CompareResult r = null;
                Exception err = null;
                try { r = TargetCompare.Run(job, target, p); }
                catch (Exception ex) { err = ex; }
                Post(() => OnLoaded(r, err));
            });
        }

        void OnLoaded(CompareResult r, Exception err)
        {
            ticker.Stop();
            progress = null;
            UpdateButtons();
            if (err is OperationCanceledException)
            {
                // abgebrochen: ein früheres Ergebnis bleibt stehen
                if (result != null) { Fill(SelectedName()); lblInfo.Text = L.T("Einlesen abgebrochen – gezeigt wird weiter der vorige Stand."); }
                else { ShowOverlay(L.T("Einlesen abgebrochen."), SystemColors.ControlText, btnRetry); }
            }
            else if (err != null)
            {
                result = null;
                cur = "";
                marked.Clear();
                Fill(null);
                var te = err as TargetException;
                bool login = te != null && te.Problem == RcloneProblem.AuthExpired && target.IsCloud;
                ShowOverlay("✖  " + err.Message, Color.FromArgb(185, 0, 0), login ? new[] { btnRelogin, btnRetry } : new[] { btnRetry });
                warnBox.Visible = false;
            }
            else
            {
                string keep = SelectedName();
                result = r;
                // der bisherige Ordner, sofern es ihn noch gibt (sonst der nächste darüber)
                while (cur.Length > 0 && !result.HasDir(cur)) { int k = cur.LastIndexOf('/'); keep = null; cur = k < 0 ? "" : cur.Substring(0, k); }
                marked.Clear();
                Fill(keep);
                warnBox.Text = result.Warnings.Count == 0 ? "" : "⚠  " + string.Join("\r\n⚠  ", result.Warnings);
                warnBox.Height = (Font.Height + 3) * Math.Min(Math.Max(result.Warnings.Count, 1), 3) + 8;
                warnBox.Visible = result.Warnings.Count > 0;
                if (!active.ContainsFocus) active.Focus();
            }
            ShowHead();
            ShowInfo();
            UpdateButtons();
            var h = Loaded;
            if (h != null) h();
        }

        string SelectedName()
        {
            var c = Current();
            return c != null ? c.Name : null;
        }

        void Post(Action a)
        {
            try { if (!IsDisposed && IsHandleCreated) BeginInvoke(a); }
            catch (InvalidOperationException) { }   // Fenster wird gerade geschlossen
        }

        // I3: Die Ansicht ist nicht modal – vor jedem Einlesen, Holen und Einreihen Auftrag und Ziel per Id neu nachschlagen
        // (TargetCompare.Stored): eine inzwischen hinzugefügte Quelle zählt, ein gelöschter Auftrag wird nicht wiederbelebt.
        // Gibt es sie nicht mehr: Hinweis, Fenster schließen. false = nicht weitermachen.
        bool Lookup(string caption)
        {
            BackupJob j;
            BackupTarget t;
            try { j = TargetCompare.Stored(jobId, targetId, out t); }
            catch (Exception ex)
            {
                UiUtil.Box(this, L.T("Die Aufträge sind nicht lesbar:") + "\r\n\r\n" + ex.Message, caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            if (j == null)
            {
                UiUtil.Box(this, L.T("Diesen Auftrag oder dieses Ziel gibt es nicht mehr – die Vergleichsansicht wird geschlossen."), caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
                Close();
                return false;
            }
            job = j;
            target = t;
            ShowHead();
            return true;
        }

        /// <summary>I3: Der Auftrag wurde im Bereich „Sichern“ bearbeitet oder gelöscht. Gibt es ihn oder dieses Ziel nicht mehr,
        /// schließt die Ansicht ohne Rückfrage; sonst liest sie neu ein (läuft gerade etwas, schlägt die nächste Aktion den
        /// Auftrag ohnehin neu nach).</summary>
        internal void JobChanged()
        {
            if (IsDisposed) return;
            BackupJob j;
            BackupTarget t;
            try { j = TargetCompare.Stored(jobId, targetId, out t); }
            catch (Exception) { return; }   // nicht lesbar: meldet die nächste Aktion
            if (j == null) { Close(); return; }
            if (progress == null) Reload();
        }

        // ---------- Kopie holen ----------

        void Fetch()
        {
            if (result == null || progress != null) return;
            if (!Lookup("Kopie holen")) return;
            var names = new List<string>();
            foreach (var e in result.Dir(cur)) if (marked.Contains(e.Rel)) names.Add(e.Name);
            if (names.Count == 0)
            {
                var c = Current();
                if (c != null) names.Add(c.Name);
            }
            if (names.Count == 0)
            {
                UiUtil.Box(this, L.T("Bitte zuerst eine Datei oder einen Ordner wählen (Leertaste oder Einfg markiert mehrere)."), "Kopie holen", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            int files; long bytes;
            result.Fetchable(cur, names, out files, out bytes);
            if (files == 0)
            {
                UiUtil.Box(this, L.T("Davon liegt nichts am Ziel. „Kopie holen“ holt nur Dateien, die es am Ziel gibt."), "Kopie holen", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string dir = TestFetchDir ?? AskDir(files, bytes);
            if (dir == null) return;
            string bad = TargetCompare.CheckFetchDir(job, target, dir);
            if (bad != null)
            {
                UiUtil.Box(this, bad, "Kopie holen", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var p = progress = new Progress();
            string baseRel = cur;
            overlayText = files == 1 ? L.F("Hole 1 Datei ({0}) nach {1} …", Fmt.Size(bytes), dir) : L.F("Hole {0} Dateien ({1}) nach {2} …", files.ToString("N0"), Fmt.Size(bytes), dir);
            ShowOverlay(overlayText, SystemColors.ControlText, btnCancel);
            ticker.Start();
            UpdateButtons();
            Task.Run(() =>
            {
                int n = 0;
                Exception err = null;
                try { n = TargetCompare.Fetch(job, target, baseRel, names, dir, p); }
                catch (Exception ex) { err = ex; }
                Post(() => OnFetched(n, dir, err));
            });
        }

        string AskDir(int files, long bytes)
        {
            using (var d = new FolderBrowserDialog())
            {
                d.Description = (files == 1 ? L.F("Ordner für die Kopie wählen (1 Datei, {0})", Fmt.Size(bytes)) : L.F("Ordner für die Kopien wählen ({0} Dateien, {1})", files.ToString("N0"), Fmt.Size(bytes)))
                    + " – " + L.T("nicht in einer Quelle und nicht im Ziel");
                d.UseDescriptionForTitle = true;
                d.ShowNewFolderButton = true;
                if (lastFetchDir != null) d.SelectedPath = lastFetchDir;
                return d.ShowDialog(this) == DialogResult.OK ? d.SelectedPath : null;
            }
        }

        void OnFetched(int n, string dir, Exception err)
        {
            ticker.Stop();
            progress = null;
            HideOverlay();
            Fill(SelectedName());
            UpdateButtons();
            var h = FetchDone;
            if (h != null) h(n, err);
            if (err is OperationCanceledException) { lblInfo.Text = L.T("„Kopie holen“ abgebrochen – es wurde nichts abgelegt."); return; }
            if (err != null)
            {
                var te = err as TargetException;
                if (te != null && te.Problem == RcloneProblem.AuthExpired && target.IsCloud)
                {
                    if (UiUtil.Box(this, err.Message + "\r\n\r\n" + L.T("Jetzt neu anmelden?"), "Kopie holen", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes) Relogin();
                    return;
                }
                // M1: Scheiterte erst das lokale Ablegen, liegen schon Dateien dort – das sagen, nicht „nichts abgelegt“
                var part = err as FetchIncompleteException;
                if (part != null && part.Placed > 0)
                {
                    lastFetchDir = dir;
                    UiUtil.Box(this, L.F("„Kopie holen“ ist unterwegs gescheitert. {0} Datei(en) liegen schon vollständig in {1}; die übrigen fehlen.", part.Placed.ToString("N0"), dir)
                        + "\r\n\r\n" + err.Message, "Kopie holen", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                UiUtil.Box(this, L.T("„Kopie holen“ ist gescheitert – es wurde nichts abgelegt.") + "\r\n\r\n" + err.Message, "Kopie holen", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            lastFetchDir = dir;
            marked.Clear();
            left.Invalidate(); right.Invalidate();
            ShowInfo();
            using (var f = new FetchDoneForm(n, dir))
            {
                var o = DialogOpened;
                if (o != null) o(f);
                f.ShowDialog(this);
            }
        }

        // ---------- Weiterleitung ----------

        void EnqueueFull()
        {
            if (CheckBusy != null && CheckBusy())
            {
                UiUtil.Box(this, BackupStatus.CheckRunningText, "Abgleichlauf", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            // der gespeicherte Auftrag, nicht der vom Öffnen (I3); gelöscht: nichts einreihen
            if (!Lookup("Abgleichlauf")) return;
            // Kopie einreihen: späteres Bearbeiten ändert keinen wartenden Lauf
            var copy = job.Clone();
            var t = copy.Targets.Find(x => string.Equals(x.Id, target.Id, StringComparison.OrdinalIgnoreCase));
            if (t == null) return;   // nie den ganzen Auftrag (target = null hieße: alle Ziele)
            int before = queue.Items.Count;
            queue.Enqueue(copy, t, RunKind.Full);
            lblInfo.Text = queue.Items.Count == before && queue.Busy ? L.T("Dieser Lauf läuft schon oder wartet bereits in der Warteschlange.")
                : L.T("Abgleichlauf eingereiht. Ist er fertig, zeigt „Neu einlesen“ den neuen Stand.");
        }

        void Relogin()
        {
            if (BackupStatus.BackupRunning(queue)) { BackupView.ShowBackupRunning(this, "Neu anmelden"); return; }
            if (BackupView.Relogin(this, target)) Reload();
        }

        // ---------- Testhaken (Bildschirmfotos, Testlauf mit Tasten) ----------

        /// <summary>Filter „Alle“ bzw. „Nur Unterschiede“.</summary>
        internal void TestShowAll(bool all) { if (all) rbAll.Checked = true; else rbDiff.Checked = true; }

        /// <summary>Öffnet Ordner mit Unterschieden, bis einer erreicht ist, der selbst eine abweichende Datei enthält.</summary>
        internal void TestOpenDiffFolder()
        {
            for (int guard = 0; result != null && guard < 50; guard++)
            {
                CompareEntry next = null;
                bool file = false;
                foreach (var e in result.Dir(cur))
                {
                    if (!e.IsDir && e.State != CompareState.Same) file = true;
                    if (e.IsDir && e.Diffs > 0 && next == null) next = e;
                }
                if (file || next == null) return;
                Go(next.Rel, null);
            }
        }

        /// <summary>Taste wie im Panel, in dem zuletzt gearbeitet wurde (Enter, Rücktaste, Tab, Leertaste, Einfg, F5, Strg+R).</summary>
        internal void TestKey(Keys k) { HandleKey(k, active); }

        /// <summary>Wählt die erste Zeile, auf die pick zutrifft (wie mit den Pfeiltasten).</summary>
        internal bool TestMoveTo(Func<CompareEntry, bool> pick)
        {
            for (int i = 0; i < rows.Count; i++)
                if (rows[i] != null && pick(rows[i])) { SetRow(active, i); return true; }
            return false;
        }

        /// <summary>Die gewählte Zeile (null bei „..“).</summary>
        internal CompareEntry TestCurrent { get { return Current(); } }

        /// <summary>Zustand für das Protokoll des Testlaufs.</summary>
        internal string TestState()
        {
            var c = Current();
            return @"Ordner """ + cur + @""", Zeilen " + rows.Count + @", gewählt " + (c == null ? @"(..)" : c.Name) + @" (links " + (left.CurrentCell != null ? left.CurrentCell.RowIndex : -1)
                + @", rechts " + (right.CurrentCell != null ? right.CurrentCell.RowIndex : -1) + @"), markiert " + marked.Count + @", Panel " + (active == left ? @"links" : @"rechts")
                + @", Kopf """ + lblHead.Text + @""", Zähler """ + lblCounts.Text + @""", Hinweis """ + lblInfo.Text + @"""" + (overlay.Visible ? @", Überlagerung """ + lblOverlay.Text + @"""" : @"");
        }
    }

    /// <summary>Kopfzeile eines Panels: ein langer Pfad wird in der Mitte gekürzt („C:\…\Verträge\2025“), damit der Ordner, um
    /// den es geht, lesbar bleibt (der ganze Pfad steht im Tooltip).</summary>
    sealed class PathLabel : Label
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            using (var b = new SolidBrush(BackColor)) e.Graphics.FillRectangle(b, ClientRectangle);
            var r = new Rectangle(Padding.Left, 0, Math.Max(0, Width - Padding.Horizontal), Height);
            TextRenderer.DrawText(e.Graphics, Text, Font, r, ForeColor, TextFormatFlags.PathEllipsis | TextFormatFlags.VerticalCenter
                | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }
    }

    /// <summary>Meldung nach „Kopie holen“: Anzahl, Ordner, „Im Explorer zeigen“. Nur Darstellung.</summary>
    sealed class FetchDoneForm : Form
    {
        public FetchDoneForm(int n, string dir)
        {
            Text = L.T("Kopie holen");
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog; MinimizeBox = false; MaximizeBox = false; ShowInTaskbar = false;
            AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;

            var root = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Padding = new Padding(14), Dock = DockStyle.Fill };
            var msg = new Label { AutoSize = true, MaximumSize = new Size(560, 0), Margin = new Padding(0, 0, 0, 12) };
            msg.Text = (n == 0 ? L.T("Am Ziel war davon nichts (mehr) zu finden – es wurde nichts abgelegt.")
                : n == 1 ? L.T("1 Datei vom Ziel geholt nach:") : L.F("{0} Dateien vom Ziel geholt nach:", n.ToString("N0")))
                + "\r\n" + dir + "\r\n\r\n" + L.T("Vorhandene Dateien wurden nicht überschrieben: Kopien mit schon vergebenem Namen tragen „ (2)“, „ (3)“ … im Namen.");
            root.Controls.Add(msg);
            var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            var ok = UiUtil.Btn("OK", delegate { Close(); });
            var show = UiUtil.Btn("Im Explorer zeigen", delegate
            {
                try { Process.Start(new ProcessStartInfo(@"explorer.exe", "\"" + dir + "\"") { UseShellExecute = false }); } catch (Exception) { }
                Close();
            });
            buttons.Controls.Add(ok); buttons.Controls.Add(show);
            root.Controls.Add(buttons);
            Controls.Add(root);
            AcceptButton = ok; CancelButton = ok;
        }
    }
}
